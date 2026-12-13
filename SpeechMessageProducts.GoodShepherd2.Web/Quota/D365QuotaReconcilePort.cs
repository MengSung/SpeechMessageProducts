/*
檔案整體說明
目的與定位：G4-3 的 goodshepherd20 每日 LINE 用量對帳資料端，實作 Core 的 IQuotaReconcilePort，供唯一 F4 排程按固定產品及 Channel 呼叫。
主要流程：先驗證排程範圍及固定測試組織，核對 Published 欄鍵、Channel 與同月帳本；帳本彙總限該 Channel 目前配發給 GoodShepherd2 有效測試教會的列，逐筆驗證 Account 測試旗標及 `new_channelslot` 正向關聯。驗證成功並歸還 D365 lease 後，才從既有 F3 憑證目錄借用當次 Channel credential，以共用有界 LineChannelUsageReader 查 LINE 月用量。發布端以已讀回的 new_platformquotasnapshot Active key 做同日冪等 Create，完全相同重播成功，內容衝突拒絕覆寫。
信任邊界與生命週期：產品、組織及資料庫 Channel ID 由 Host／D365 權威決定，排程輸入只可指向既有產品目錄中的數字 Channel。同步 F3 credential lookup 由既有目錄以其十秒期限擁有，credential 只在本次用量查詢借用，不取出或記錄明文 token；HTTP request、response 與十五秒期限由 LineChannelUsageReader 擁有。D365 lease 由單次方法 using 歸還，SDK 同步呼叫返回後才可退出；失敗不轉成零用量，不跨次快取、重試或保留租戶資料。
失敗與驗證：缺少 Published 欄、Active key、正式 Channel、測試教會旗標、有效 Channel slot、唯一帳本鍵或完整 LINE 回應一律 fail closed；不得因 inner join、缺欄或不符旗標把帳目靜默排除。SDK 寫入結果未知時不重送，後續同日回合先查 Active key 再決定是否為原值重播。合成 SDK／HTTP 測試只能證明映射及冪等規則，不代表 D365 或 LINE 實機讀回。
*/
using System.Globalization;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Quota;

/// <summary>固定測試組織的對帳 adapter；只持有 Host 服務參照，不保存 Channel、credential 或帳本資料。</summary>
internal sealed class D365QuotaReconcilePort(
    Guid organizationId,
    IDataverseConnectionManager manager,
    IChannelCredentialSource credentials,
    LineChannelUsageReader usageReader) : IQuotaReconcilePort
{
    private const string Product = GoodShepherd2Product.Name;
    private const string Ledger = "new_quotaledger";
    private const string Snapshot = "new_platformquotasnapshot";
    private const int SettlementType = 100000001;
    private const int RefundType = 100000002;
    private const int MaximumLedgerRows = 20_000;
    private static readonly ColumnSet ChannelColumns = new("new_product", "new_channelid", "new_channelstatus", "statecode");
    private static readonly ColumnSet LedgerColumns = new("new_tenantid", "new_monthkey", "new_entrytype", "new_points",
        "new_retrykey", "new_eventkey", "new_operationhash", "new_channelid", "new_category", "new_reservationid");
    private static readonly ColumnSet SnapshotColumns = new("new_channelid", "new_snapshotdate", "new_lineusage",
        "new_ledgertotal", "new_diffbasispoints");

    /// <summary>讀取一個已由 F4 選定的 Channel 同月用量；任何來源不完整都保留為失敗而非數字零。</summary>
    /// <param name="scope">固定測試組織、產品、目錄中的數字 Channel 與台北取樣日。</param>
    /// <param name="ct">F4 單次工作取消訊號，所有 await 與 SDK 邊界前後都核對。</param>
    /// <returns>LINE 權威月用量與 D365 同 Channel、所有有效測試教會的已結算訊息數。</returns>
    public async Task<QuotaUsageReading> ReadAsync(QuotaChannelDay scope, CancellationToken ct)
    {
        ValidateScope(scope);
        ct.ThrowIfCancellationRequested();
        long accountedMessages;
        using (var lease = manager.Acquire(ct))
        {
            var service = lease.Service;
            VerifyOrganization(service);
            RequirePublishedQuotaSchema(service);
            var channelId = ReadActiveChannelId(service, scope.ChannelKey);
            accountedMessages = ReadAccountedMessages(service, scope, channelId, ct);
        }
        ct.ThrowIfCancellationRequested();

        if (!credentials.TryGetCredential(scope.ChannelKey, out var credential) || credential is null)
            throw new InvalidOperationException("額度對帳 Channel credential 尚未就緒。");
        long providerMessages = await usageReader.ReadAsync(credential, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new QuotaUsageReading(scope, accountedMessages, providerMessages);
    }

    /// <summary>以既有 Channel／DateOnly Active key 發布快照；原值重播安全，異值不得覆寫歷史。</summary>
    /// <param name="snapshot">Core 已計算的完整對帳純值，不含 credential 或可變集合。</param>
    /// <param name="ct">F4 單次工作取消訊號。</param>
    public Task PublishAsync(QuotaUsageSnapshot snapshot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateScope(snapshot.Scope);
        if (snapshot.AccountedMessages < 0 || snapshot.ProviderMessages < 0)
            throw new ArgumentOutOfRangeException(nameof(snapshot));

        using var lease = manager.Acquire(ct);
        var service = lease.Service;
        VerifyOrganization(service);
        RequirePublishedQuotaSchema(service);
        var channelId = ReadActiveChannelId(service, snapshot.Scope.ChannelKey);
        var diff = Math.Abs((decimal)snapshot.AccountedMessages - snapshot.ProviderMessages);
        var expectedAlert = diff * 100 > (decimal)snapshot.ProviderMessages * 3;
        if (snapshot.NeedsAlert != expectedAlert)
            throw new InvalidOperationException("額度對帳快照的差異判定與原數值不符。");

        int lineUsage = ToStoredInteger(snapshot.ProviderMessages);
        int ledgerTotal = ToStoredInteger(snapshot.AccountedMessages);
        int basisPoints = DifferenceBasisPoints(snapshot.AccountedMessages, snapshot.ProviderMessages);
        var date = DateOnly.FromDateTime(ParseTaipeiDay(snapshot.Scope.TaipeiDay));
        var existing = FindSnapshot(service, channelId, date);
        if (existing is not null)
        {
            if (!MatchesSnapshot(existing, channelId, date, lineUsage, ledgerTotal, basisPoints))
                throw new InvalidOperationException("同一 Channel／日期已存在不同額度對帳快照，拒絕覆寫。");
            return Task.CompletedTask;
        }

        ct.ThrowIfCancellationRequested();
        service.Execute(new CreateRequest
        {
            Target = new Entity(Snapshot, Guid.NewGuid())
            {
                ["new_name"] = $"{date:yyyy-MM-dd}-{channelId:N}",
                ["new_channelid"] = new EntityReference("new_linechannel", channelId),
                ["new_snapshotdate"] = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                ["new_lineusage"] = lineUsage,
                ["new_ledgertotal"] = ledgerTotal,
                ["new_diffbasispoints"] = basisPoints
            }
        });
        ct.ThrowIfCancellationRequested();

        var committed = FindSnapshot(service, channelId, date);
        if (committed is null || !MatchesSnapshot(committed, channelId, date, lineUsage, ledgerTotal, basisPoints))
            throw new InvalidOperationException("額度對帳快照未能按 Active key 讀回原值。");
        return Task.CompletedTask;
    }

    /// <summary>確認不可由排程 payload 覆寫的 goodshepherd20 部署身分。</summary>
    private void ValidateScope(QuotaChannelDay scope)
    {
        if (scope is null || organizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.OrganizationId != organizationId || scope.Product != Product || !IsChannel(scope.ChannelKey))
            throw new InvalidOperationException("額度對帳範圍不屬於固定 goodshepherd20 測試部署。");
        _ = ParseTaipeiDay(scope.TaipeiDay);
    }

    /// <summary>拒絕錯誤或多租戶 SDK，不以設定字串或 Host 名稱代替 WhoAmI。</summary>
    private void VerifyOrganization(IOrganizationService service)
    {
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse current ||
            current.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != organizationId)
            throw new InvalidOperationException("額度對帳 Dataverse 組織與核定測試組織不符。");
    }

    /// <summary>要求 G4-3 帳本與已存在平台快照的 Published shape／Active key 完整符合本次映射。</summary>
    private static void RequirePublishedQuotaSchema(IOrganizationService service)
    {
        var quota = D365QuotaSchemaCapability.Read(service, D365TenantApplicationAccountLookup.TestOrganizationId);
        if (!quota.LedgerReady)
            throw new InvalidOperationException("額度月列／帳本 Published metadata 未就緒。 " +
                string.Join("；", quota.LedgerBlockers));

        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = Snapshot,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) is RetrieveEntityResponse response ? response.EntityMetadata : null;
        if (metadata is null || metadata.LogicalName != Snapshot || metadata.PrimaryIdAttribute != "new_platformquotasnapshotid" ||
            metadata.PrimaryNameAttribute != "new_name" || metadata.OwnershipType != OwnershipTypes.OrganizationOwned ||
            metadata.IsAuditEnabled?.Value != false ||
            Field(metadata, "new_name") is not StringAttributeMetadata
            { MaxLength: 100, RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired } ||
            Field(metadata, "new_channelid") is not LookupAttributeMetadata
            { Targets: { Length: 1 } targets, RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired } ||
            targets[0] != "new_linechannel" ||
            Field(metadata, "new_snapshotdate") is not DateTimeAttributeMetadata
            { DateTimeBehavior.Value: "DateOnly", Format: DateTimeFormat.DateOnly,
                RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired } ||
            Field(metadata, "new_lineusage") is not IntegerAttributeMetadata lineUsage || !Optional(lineUsage) ||
            Field(metadata, "new_ledgertotal") is not IntegerAttributeMetadata ledgerTotal || !Optional(ledgerTotal) ||
            Field(metadata, "new_diffbasispoints") is not IntegerAttributeMetadata basisPoints || !Optional(basisPoints) ||
            !HasActiveKey(metadata, ["new_channelid", "new_snapshotdate"]))
            throw new InvalidOperationException("平台額度快照 Published 欄型或 Active key 不符。");
    }

    /// <summary>依官方數字 Channel key 唯一讀回目前服務中的正式資料庫主鍵。</summary>
    private static Guid ReadActiveChannelId(IOrganizationService service, string channelKey)
    {
        var query = new QueryExpression("new_linechannel") { ColumnSet = ChannelColumns, TopCount = 2 };
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelKey);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows is not { Count: 1 } || rows[0] is not { LogicalName: "new_linechannel", Id: var id } || id == Guid.Empty ||
            rows[0].GetAttributeValue<string>("new_product") != Product ||
            rows[0].GetAttributeValue<string>("new_channelid") != channelKey ||
            rows[0].GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value is not (100000001 or 100000002) ||
            rows[0].GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("額度對帳的正式 Channel 無法唯一驗證。");
        return id;
    }

    /// <summary>以有界同月 Channel 查詢核對每列正式範圍、測試教會及現行 slot 關聯，只有 settlement 點數計入已確認訊息。</summary>
    private static long ReadAccountedMessages(IOrganizationService service, QuotaChannelDay scope, Guid channelId, CancellationToken ct)
    {
        DateTime taipeiDay = ParseTaipeiDay(scope.TaipeiDay);
        string monthKey = string.Create(CultureInfo.InvariantCulture, $"{taipeiDay.Year:D4}-{taipeiDay.Month:D2}");
        var query = new QueryExpression(Ledger)
        {
            ColumnSet = LedgerColumns,
            TopCount = MaximumLedgerRows + 1
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.NotNull);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
        query.Criteria.AddCondition("new_monthkey", ConditionOperator.Equal, monthKey);
        var tenant = query.AddLink("account", "new_tenantid", "accountid", JoinOperator.LeftOuter);
        tenant.EntityAlias = "quota_tenant";
        tenant.Columns = new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode");
        var slot = query.AddLink("new_channelslot", "new_tenantid", "new_tenant", JoinOperator.LeftOuter);
        slot.EntityAlias = "quota_slot";
        slot.Columns = new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "statecode");
        slot.LinkCriteria.AddCondition("new_channel", ConditionOperator.Equal, channelId);
        slot.LinkCriteria.AddCondition("new_slotstatus", ConditionOperator.Equal, 100000001);
        slot.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumLedgerRows)
            throw new InvalidOperationException("額度對帳帳本超過有界讀取範圍。");

        long total = 0;
        var reservationPoints = new Dictionary<Guid, int>();
        var settlementIds = new HashSet<Guid>();
        var refundIds = new HashSet<Guid>();
        var settlementPoints = new Dictionary<Guid, int>();
        var refundPoints = new Dictionary<Guid, int>();
        var entryKeys = new HashSet<(int Type, string RetryKey)>();
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: Ledger } || row.Id == Guid.Empty ||
                Reference(row, "new_tenantid", "account") == Guid.Empty ||
                !IsValidTestTenantSlot(row, channelId) ||
                row.GetAttributeValue<string>("new_monthkey") != monthKey ||
                Reference(row, "new_channelid", "new_linechannel") != channelId ||
                row.GetAttributeValue<string>("new_eventkey") is not { Length: 64 } eventKey || !IsHash(eventKey) ||
                row.GetAttributeValue<string>("new_operationhash") is not { Length: 64 } operationHash || !IsHash(operationHash) ||
                row.GetAttributeValue<string>("new_retrykey") is not { Length: 36 } retryKey ||
                !Guid.TryParseExact(retryKey, "D", out Guid parsedRetry) || parsedRetry == Guid.Empty ||
                row.GetAttributeValue<int?>("new_points") is not int points ||
                row.GetAttributeValue<OptionSetValue>("new_category")?.Value is not (100000000 or 100000001))
                throw new InvalidOperationException("額度對帳帳本含無法確認的正式列。");

            int entryType = row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value ?? -1;
            if (!entryKeys.Add((entryType, retryKey)))
                throw new InvalidOperationException("額度對帳帳本重複了正式重試鍵與帳目類型。");
            var reservation = Reference(row, "new_reservationid", Ledger);
            if (entryType == 100000000)
            {
                if (points <= 0 || reservation != Guid.Empty || !reservationPoints.TryAdd(row.Id, points))
                    throw new InvalidOperationException("額度對帳預扣列關聯或點數無效。");
            }
            else if (entryType == SettlementType)
            {
                if (reservation == Guid.Empty || points < 0 || !settlementIds.Add(reservation) ||
                    !settlementPoints.TryAdd(reservation, points))
                    throw new InvalidOperationException("額度對帳結算重複或缺少原預扣。");
                total = checked(total + points);
            }
            else if (entryType == RefundType)
            {
                if (reservation == Guid.Empty || points < 0 || !refundIds.Add(reservation) ||
                    !refundPoints.TryAdd(reservation, points))
                    throw new InvalidOperationException("額度對帳退還重複或缺少原預扣。");
            }
            else if (entryType is not (100000003 or 100000004))
                throw new InvalidOperationException("額度對帳帳本含未知類型。");
        }

        foreach (Guid reservationId in settlementIds)
            if (!reservationPoints.TryGetValue(reservationId, out int reserved) || !refundPoints.TryGetValue(reservationId, out int refunded) ||
                (long)settlementPoints[reservationId] + refunded != reserved)
                throw new InvalidOperationException("額度對帳帳本的結算／退還與原預扣不符。");
        if (refundIds.Any(id => !settlementIds.Contains(id)))
            throw new InvalidOperationException("額度對帳帳本的退還找不到原結算。");
        return total;
    }

    /// <summary>按 Dataverse alternate key 唯一讀取當日快照，不把結果未知誤認為未建立。</summary>
    private static Entity? FindSnapshot(IOrganizationService service, Guid channelId, DateOnly date)
    {
        var query = new QueryExpression(Snapshot) { ColumnSet = SnapshotColumns, TopCount = 2 };
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
        query.Criteria.AddCondition("new_snapshotdate", ConditionOperator.On, date.ToDateTime(TimeOnly.MinValue));
        var rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("同 Channel／日期的額度快照不是唯一列。");
        return rows.Entities.SingleOrDefault();
    }

    /// <summary>讀回內容與原鍵完全一致才表示安全冪等；資料庫主鍵及 lookup target 亦須有效。</summary>
    private static bool MatchesSnapshot(Entity row, Guid channelId, DateOnly date, int lineUsage, int ledgerTotal, int basisPoints) =>
        row.LogicalName == Snapshot && row.Id != Guid.Empty &&
        Reference(row, "new_channelid", "new_linechannel") == channelId &&
        row.GetAttributeValue<DateTime?>("new_snapshotdate") is DateTime actualDate && DateOnly.FromDateTime(actualDate) == date &&
        row.GetAttributeValue<int?>("new_lineusage") == lineUsage &&
        row.GetAttributeValue<int?>("new_ledgertotal") == ledgerTotal &&
        row.GetAttributeValue<int?>("new_diffbasispoints") == basisPoints;

    /// <summary>欄位名稱重複或不存在即拒絕，不依賴非 Published metadata。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string name)
    {
        var matches = metadata.Attributes?.Where(field => field?.LogicalName == name).Take(2).ToArray();
        return matches is [var field] ? field : null;
    }

    /// <summary>Published 快照整數欄為選填；RequiredLevel 漂移時拒絕不完整寫入。</summary>
    private static bool Optional(AttributeMetadata field) => field.RequiredLevel?.Value == AttributeRequiredLevel.None;

    /// <summary>每筆帳本都須反向證明同產品、有效測試教會及目前指向本 Channel 的唯一可用配發列。</summary>
    internal static bool IsValidTestTenantSlot(Entity row, Guid channelId)
    {
        Guid tenantId = Reference(row, "new_tenantid", "account");
        return tenantId != Guid.Empty &&
            Alias<string>(row, "quota_tenant.new_product") == Product &&
            Alias<OptionSetValue>(row, "quota_tenant.new_istenant")?.Value == 100000001 &&
            Alias<OptionSetValue>(row, "quota_tenant.new_istesttenant")?.Value == 100000001 &&
            Alias<OptionSetValue>(row, "quota_tenant.statecode")?.Value == 0 &&
            Alias<EntityReference>(row, "quota_slot.new_tenant") is { LogicalName: "account", Id: var slotTenant } &&
            slotTenant == tenantId &&
            Alias<EntityReference>(row, "quota_slot.new_channel") is { LogicalName: "new_linechannel", Id: var slotChannel } &&
            slotChannel == channelId &&
            Alias<OptionSetValue>(row, "quota_slot.new_slotstatus")?.Value == 100000001 &&
            Alias<OptionSetValue>(row, "quota_slot.statecode")?.Value == 0;
    }

    /// <summary>要求單一 Active alternate key 並逐欄比對 Published 欄序。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string[] attributes)
    {
        var keys = metadata.Keys?.Where(key => key?.LogicalName == "new_ak_platformquotasnapshot").Take(2).ToArray();
        return keys is [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] &&
            actual.SequenceEqual(attributes, StringComparer.Ordinal);
    }

    /// <summary>只接受非空、固定數字型 Channel key。</summary>
    private static bool IsChannel(string value) => value is { Length: >= 1 and <= 20 } &&
        value.All(character => character is >= '0' and <= '9');

    /// <summary>確認 D365 保存的固定 GUID 重試鍵與事件摘要均為 canonical 格式。</summary>
    private static bool IsHash(string value) => value.Length == 64 && value.All(character =>
        character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>僅接受有效 Gregorian YYYYMMDD，不讓格式錯誤被 SDK 自動正規化。</summary>
    private static DateTime ParseTaipeiDay(int value)
    {
        int year = value / 10000;
        int month = value / 100 % 100;
        int day = value % 100;
        return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
    }

    /// <summary>平台表為 32-bit Whole Number；超出已發布欄型時拒絕，不截斷或回繞。</summary>
    private static int ToStoredInteger(long value) => value is >= 0 and <= int.MaxValue
        ? (int)value : throw new InvalidOperationException("額度對帳值超出 Published Whole Number 欄位範圍。");

    /// <summary>以四捨五入萬分比顯示差異；零用量卻帳本非零時使用上限值而非除零。</summary>
    private static int DifferenceBasisPoints(long accounted, long provider)
    {
        if (provider == 0) return accounted == 0 ? 0 : int.MaxValue;
        decimal value = Math.Abs((decimal)accounted - provider) * 10_000m / provider;
        return value >= int.MaxValue ? int.MaxValue : decimal.ToInt32(decimal.Round(value, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>只接受精確實體 target 的 EntityReference，不將別名或錯表 ID 當作正式關聯。</summary>
    private static Guid Reference(Entity row, string field, string target) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var logicalName, Id: var id } &&
        logicalName == target && id != Guid.Empty ? id : Guid.Empty;

    /// <summary>只有 SDK alias 仍指向預期 entity column 才接受 joined 欄位。</summary>
    private static T? Alias<T>(Entity row, string name) where T : class
    {
        int separator = name.IndexOf('.', StringComparison.Ordinal);
        string? expectedEntity = separator > 0
            ? name[..separator] switch
            {
                "quota_tenant" => "account",
                "quota_slot" => "new_channelslot",
                _ => null
            }
            : null;
        if (separator <= 0 || separator == name.Length - 1 ||
            expectedEntity is null ||
            !row.Attributes.TryGetValue(name, out var value) || value is not AliasedValue projected ||
            !string.Equals(projected.EntityLogicalName, expectedEntity, StringComparison.Ordinal) ||
            !string.Equals(projected.AttributeLogicalName, name[(separator + 1)..], StringComparison.Ordinal))
            return null;
        return projected.Value as T;
    }
}
