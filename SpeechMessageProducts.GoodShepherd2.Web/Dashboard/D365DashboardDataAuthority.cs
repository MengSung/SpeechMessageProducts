/*
檔案整體說明
目的與定位：G4-4 的 Dataverse 已發布營運快照資料端，供固定 goodshepherd20 Host 的每日 F4 工作與已授權讀取端點共用。
主要功能與流程：依固定組織、平台 Account 與 DataBindingId 讀取或以唯一 Active key 建立快照；更新只採 RowVersion CAS，
並於交易後依同一鍵讀回。排程以單一唯讀動作取得前後相同的共同來源 fence、固定格式 UTC 截止時間字串、可用名額及逐教會剩餘額度，
逐列核對測試教會旗標、slot owner／Channel Lookup 與已 Join 主鍵、產品及狀態，並拒絕錯誤部署綁定、分頁、缺列、重複正式識別與越界數值。來源端須在同一一致性邊界內產生兩組完整結果。
使用邊界與維護：每個方法只借用 Dataverse manager 的單次同步租約，所有 SDK 呼叫完成後立即歸還；不保存連線、快取、
請求身份或跨工作資料。固定部署識別取自 Host 組態並再驗證目前組織，不接受 HTTP 或 F4 payload 選擇。
失敗處理與驗證：快照表 I/O 前核對 Published entity、欄位、所有權、稽核、樂觀併行及唯一 Active key；缺項即停止。
讀取只回傳範圍相符的完整純值；較舊世代、同世代異值與 RowVersion 衝突均拒絕，不回退或覆蓋既有快照。
合成測試驗證組合解析、工作登記及來源回執驗證及取消後租約歸還；LiveGS2 必須等線 C 的 CR-A-017 完整 Published readback 與共同來源世代交接。
*/
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Dashboard;

/// <summary>Host 建置時凍結的營運平台 Account 與資料綁定識別，整個 Host 共用且不可熱重載。</summary>
/// <param name="PlatformAccountId">固定營運平台 Account 主鍵。</param>
/// <param name="DataBindingId">固定資料端綁定版本；改綁定必須重啟 Host 並讀取新快照。</param>
internal sealed record DashboardDataBinding(Guid PlatformAccountId, Guid DataBindingId);

/// <summary>以固定測試組織及營運 Account 儲存 G4-4 的已發布快照，不持有任何排程或請求狀態。</summary>
/// <param name="manager">Host 唯一擁有的 Dataverse 連線管理器；本類僅借用單次租約。</param>
/// <param name="schedule">Host 固定的產品與組織範圍。</param>
/// <param name="binding">組合根建置時凍結的營運平台 Account 與資料綁定識別。</param>
internal sealed class D365DashboardDataAuthority(
    IDataverseConnectionManager manager,
    SchedulingOptions schedule,
    DashboardDataBinding binding) : IDashboardDataAuthority
{
    private const string EntityName = "new_gs2operationssnapshot";
    private const string KeyName = "new_ak_gs2operationssnapshot_platform";
    private static readonly ColumnSet SnapshotColumns = new(
        "new_gs2operationssnapshotid", "new_name", "new_platformaccountid", "new_databindingid",
        "new_generation", "new_capturedon", "new_availableslots", "new_remainingquota", "versionnumber");

    /// <summary>
    /// 僅從核定測試組織的單一唯讀動作取得兩組同時點來源，逐列確認帳戶、slot owner 及 Channel 的主鍵關聯與測試範圍。動作缺席或回執不完整時讓排程失敗，
    /// 不能改用各自查詢的即時數字。SDK 租約只涵蓋同步讀取與純值複製，取消或錯誤均由本方法歸還。
    /// </summary>
    public Task<DashboardSourceBatch> ReadSourcesAsync(DashboardScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope);
        using var lease = manager.Acquire(ct);
        var service = lease.Service;
        VerifyOrganization(service);
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new OrganizationRequest("new_GS2ReadDashboardSources")
        {
            ["PlatformId"] = scope.PlatformAccountId.ToString("D"),
            ["DataBindingId"] = binding.DataBindingId.ToString("D")
        });
        ct.ThrowIfCancellationRequested();
        if (response?.Results is not { } result ||
            !result.TryGetValue("Complete", out var complete) || complete is not true ||
            !Matches(result, "OrganizationId", scope.OrganizationId) ||
            !Matches(result, "PlatformId", scope.PlatformAccountId) ||
            !Matches(result, "DataBindingId", binding.DataBindingId) ||
            !result.TryGetValue("FenceBefore", out var fenceBefore) ||
            !TryPositive(fenceBefore as string, out var generation) ||
            !result.TryGetValue("FenceAfter", out var fenceAfter) ||
            !TryPositive(fenceAfter as string, out var verifiedGeneration) || verifiedGeneration != generation ||
            !result.TryGetValue("CapturedAtUtc", out var time) || time is not string capturedText ||
            !DateTimeOffset.TryParseExact(capturedText, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var captured) || captured == default ||
            !string.Equals(capturedText, captured.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                CultureInfo.InvariantCulture), StringComparison.Ordinal))
            throw new InvalidOperationException("營運來源未能確認同一平台、綁定、世代與截止點。");

        var slots = ReadRows(result, scope, "Slots", "SlotCount", "new_channelslot", 1000, ct);
        var quotas = ReadRows(result, scope, "Quotas", "QuotaCount", "account", 20000, ct);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DashboardSourceBatch(scope, binding.DataBindingId, generation,
            captured, true, slots, quotas));
    }

    /// <summary>僅接受伺服器回傳的標準小寫 GUID，禁止用呼叫端的值補齊空白回執。</summary>
    private static bool Matches(ParameterCollection result, string name, Guid expected) =>
        result.TryGetValue(name, out var value) && TryReadCanonicalGuid(value as string, out var id) && id == expected;

    /// <summary>
    /// 每個可用名額以原槽主鍵計一份，額度則以原教會主鍵及扣除預留後的數值計算。逐組核對完整列數，
    /// 有界建立本次工作專用集合；錯誤時不交付部分資料，也不讓 SDK 可變物件離開租約。
    /// </summary>
    private static DashboardSourceRow[] ReadRows(ParameterCollection result, DashboardScope scope,
        string field, string countField, string entity, int maximum, CancellationToken ct)
    {
        if (!result.TryGetValue(countField, out var total) || total is not int count || count < 0 || count > maximum ||
            !result.TryGetValue(field, out var value) || value is not EntityCollection rows ||
            rows.MoreRecords || rows.Entities.Count != count)
            throw new InvalidOperationException("營運來源筆數或分頁未能確認完整。");

        var seen = new HashSet<Guid>();
        var projection = new DashboardSourceRow[count];
        for (int index = 0; index < count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows.Entities[index];
            if (row is null || row.LogicalName != entity || row.Id == Guid.Empty || !seen.Add(row.Id))
                throw new InvalidOperationException("營運來源主鍵重複或實體不符。");
            long amount = 1;
            if (entity == "account")
            {
                if (row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                    row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
                    row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
                    row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                    !row.Attributes.TryGetValue("Remaining", out var remaining) ||
                    !TryNonNegative(remaining as string, out amount) ||
                    amount > DashboardSnapshotJob.MaximumDisplayCount)
                    throw new InvalidOperationException("營運來源教會或剩餘額度未符合固定測試範圍。");
            }
            else if (!IsAvailableTestSlot(row))
                throw new InvalidOperationException("營運來源名額列不是有效測試教會的目前可用配發。");

            projection[index] = new DashboardSourceRow(row.Id, scope, amount);
        }
        return projection;
    }

    /// <summary>同一次來源動作回傳已 Join 的 owner 與 Channel 屬性，核對兩個 lookup 的主鍵，拒絕跨教會、跨產品或已撤銷配發。</summary>
    private static bool IsAvailableTestSlot(Entity row) =>
        row.GetAttributeValue<EntityReference>("new_tenant") is { LogicalName: "account" } tenant && tenant.Id != Guid.Empty &&
        row.GetAttributeValue<EntityReference>("new_channel") is { LogicalName: "new_linechannel" } channel && channel.Id != Guid.Empty &&
        row.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value == 100000001 &&
        row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
        AliasGuid(row, "tenant.accountid", "account", "accountid") == tenant.Id &&
        Alias<string>(row, "tenant.new_product", "account", "new_product") == GoodShepherd2Product.Name &&
        Alias<OptionSetValue>(row, "tenant.new_istenant", "account", "new_istenant")?.Value == 100000001 &&
        Alias<OptionSetValue>(row, "tenant.new_istesttenant", "account", "new_istesttenant")?.Value == 100000001 &&
        Alias<OptionSetValue>(row, "tenant.statecode", "account", "statecode")?.Value == 0 &&
        AliasGuid(row, "channel.new_linechannelid", "new_linechannel", "new_linechannelid") == channel.Id &&
        Alias<string>(row, "channel.new_product", "new_linechannel", "new_product") == GoodShepherd2Product.Name &&
        Alias<OptionSetValue>(row, "channel.statecode", "new_linechannel", "statecode")?.Value == 0 &&
        Alias<OptionSetValue>(row, "channel.new_channelstatus", "new_linechannel", "new_channelstatus")?.Value is
            (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full;

    /// <summary>只接受回執中實際 Join 的主鍵，不用名稱或另一筆查詢補齊資料列關聯。</summary>
    private static Guid AliasGuid(Entity row, string alias, string entity, string attribute) =>
        row.Attributes.TryGetValue(alias, out var value) && value is AliasedValue projected &&
        projected.EntityLogicalName == entity && projected.AttributeLogicalName == attribute && projected.Value is Guid id
            ? id : Guid.Empty;

    /// <summary>只讀取回傳項目本身的已 Join owner 欄位，拒絕補做第二次可能跨世代的來源查詢。</summary>
    private static T? Alias<T>(Entity row, string alias, string entity, string attribute) where T : class =>
        row.Attributes.TryGetValue(alias, out var value) && value is AliasedValue projected &&
        projected.EntityLogicalName == entity && projected.AttributeLogicalName == attribute
            ? projected.Value as T : null;

    /// <summary>只讀已發布快照，並以啟動時固定的 DataBindingId 排除舊綁定資料。</summary>
    /// <param name="scope">端點或 Host 產生的固定部署範圍。</param>
    /// <param name="ct">HTTP 取消訊號，於同步 SDK 邊界前後檢查。</param>
    /// <returns>範圍與版本相符的單一快照；缺席或舊綁定回 null。</returns>
    public Task<DashboardSnapshotReadback?> ReadLatestAsync(DashboardScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope);
        using var lease = manager.Acquire(ct);
        var service = lease.Service;
        VerifyOrganization(service);
        RequirePublishedShape(service);
        var bindingId = binding.DataBindingId;
        var rows = ReadByPlatform(service, scope.PlatformAccountId);
        ct.ThrowIfCancellationRequested();
        if (rows.Count == 0) return Task.FromResult<DashboardSnapshotReadback?>(null);
        var row = rows[0];
        if (row.Id == Guid.Empty || row.GetAttributeValue<EntityReference>("new_platformaccountid")?.Id != scope.PlatformAccountId ||
            !TryReadSnapshot(row, scope, out var snapshot) || snapshot.DataBindingId != bindingId)
            return Task.FromResult<DashboardSnapshotReadback?>(null);
        return Task.FromResult<DashboardSnapshotReadback?>(new DashboardSnapshotReadback(scope, bindingId, snapshot));
    }

    /// <summary>依平台唯一 Active key 建立或以 RowVersion 更新完整快照，提交後必須依原鍵完整讀回。</summary>
    /// <param name="snapshot">Core 已驗證的不可變完整投影。</param>
    /// <param name="ct">F4 工作取消訊號；傳輸結果未知時不換鍵重送。</param>
    public Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateScope(snapshot.Scope);
        Guid bindingId = binding.DataBindingId;
        if (snapshot.DataBindingId != bindingId || snapshot.Generation <= 0 ||
            snapshot.AvailableSlots is < 0 or > DashboardSnapshotJob.MaximumDisplayCount ||
            snapshot.RemainingMessageQuota is < 0 or > DashboardSnapshotJob.MaximumDisplayCount ||
            snapshot.CapturedAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("營運快照資料端版本、世代或數值範圍不符。");

        using var lease = manager.Acquire(ct);
        var service = lease.Service;
        VerifyOrganization(service);
        RequirePublishedShape(service);
        var rows = ReadByPlatform(service, snapshot.Scope.PlatformAccountId);
        if (rows.Count > 1) throw new InvalidOperationException("營運快照 Active key 回傳重複資料。");
        if (rows.Count == 1)
        {
            var current = rows[0];
            if (!TryReadSnapshot(current, snapshot.Scope, out var previous))
                throw new InvalidOperationException("既有營運快照無法完整驗證。");
            ValidateTransition(previous, snapshot);
            if (snapshot == previous) return Task.CompletedTask;
            if (string.IsNullOrWhiteSpace(current.RowVersion))
                throw new InvalidOperationException("營運快照缺少 RowVersion，拒絕無條件覆寫。");
            var update = CreateSnapshotRow(snapshot, current.Id);
            update.RowVersion = current.RowVersion;
            ct.ThrowIfCancellationRequested();
            service.Execute(new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }
        else
        {
            ct.ThrowIfCancellationRequested();
            service.Execute(new CreateRequest { Target = CreateSnapshotRow(snapshot, Guid.NewGuid()) });
        }

        ct.ThrowIfCancellationRequested();
        var committed = ReadByPlatform(service, snapshot.Scope.PlatformAccountId);
        if (committed.Count != 1 || !TryReadSnapshot(committed[0], snapshot.Scope, out var actual) || actual != snapshot)
            throw new InvalidOperationException("營運快照提交後未能按 Active key 完整讀回原世代。");
        return Task.CompletedTask;
    }

    /// <summary>只允許同一平台綁定內單調前進；舊 DataBindingId 必須先由明確核定流程處理，不能被新世代覆蓋。</summary>
    /// <param name="current">目前 Active key 指向的已發布快照。</param>
    /// <param name="next">本次排程候選快照。</param>
    internal static void ValidateTransition(DashboardSnapshot current, DashboardSnapshot next)
    {
        if (current.Scope != next.Scope || current.DataBindingId != next.DataBindingId)
            throw new InvalidOperationException("營運快照不可跨部署範圍或資料綁定覆寫。");
        if (next.Generation < current.Generation)
            throw new InvalidOperationException("舊營運快照世代不得覆寫最新值。");
        if (next.Generation == current.Generation && next != current)
            throw new InvalidOperationException("同一營運快照世代出現不同內容。");
    }

    /// <summary>只接受部署固定的 GoodShepherd2、goodshepherd20 與平台 Account，不信任任務 payload。</summary>
    private void ValidateScope(DashboardScope scope)
    {
        if (scope is null || binding.PlatformAccountId == Guid.Empty || binding.DataBindingId == Guid.Empty ||
            schedule.Product != GoodShepherd2Product.Name ||
            schedule.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.Product != schedule.Product || scope.OrganizationId != schedule.OrganizationId ||
            scope.PlatformAccountId != binding.PlatformAccountId)
            throw new InvalidOperationException("營運快照範圍不屬於固定 goodshepherd20 測試部署。");
    }

    /// <summary>執行組織身分核對，不以連線字串、部署名稱或 caller 值代替 WhoAmI。</summary>
    private void VerifyOrganization(IOrganizationService service)
    {
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse current ||
            current.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != schedule.OrganizationId)
            throw new InvalidOperationException("營運快照 Dataverse 組織與核定測試組織不符。");
    }

    /// <summary>逐次核對 Published entity、快照欄位、Audit、Concurrency 與 Active key，缺一即拒絕業務資料 I/O。</summary>
    private static void RequirePublishedShape(IOrganizationService service)
    {
        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) is RetrieveEntityResponse response ? response.EntityMetadata : null;
        if (metadata is null || metadata.LogicalName != EntityName || metadata.PrimaryIdAttribute != "new_gs2operationssnapshotid" ||
            metadata.PrimaryNameAttribute != "new_name" || metadata.OwnershipType != OwnershipTypes.OrganizationOwned ||
            metadata.IsAuditEnabled?.Value != true || metadata.IsOptimisticConcurrencyEnabled != true ||
            metadata.Attributes?.Count(field => field?.LogicalName == "new_platformaccountid" &&
                field is LookupAttributeMetadata lookup && lookup.Targets?.Contains("account", StringComparer.Ordinal) == true &&
                field.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired) != 1 ||
            metadata.Keys?.Count(key => key?.LogicalName == KeyName && key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes?.SequenceEqual(["new_platformaccountid"], StringComparer.Ordinal) == true) != 1)
            throw new InvalidOperationException("營運快照 Published metadata 尚未符合 CR-A-017。");

        RequireText(metadata, "new_name", 100);
        RequireGuidText(metadata, "new_databindingid", required: true);
        RequireText(metadata, "new_generation", 19);
        RequireText(metadata, "new_availableslots", 19);
        RequireText(metadata, "new_remainingquota", 19);
        if (metadata.Attributes?.Count(field => field?.LogicalName == "new_capturedon" &&
            field is DateTimeAttributeMetadata date && date.Format == DateTimeFormat.DateAndTime &&
            date.DateTimeBehavior?.Value == DateTimeBehavior.UserLocal &&
            field.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired) != 1)
            throw new InvalidOperationException("營運快照 UTC 時間欄位未發布或形狀不符。");
    }

    /// <summary>要求文字欄位長度與必填等級和 CR-A-017 相符。</summary>
    private static void RequireText(EntityMetadata metadata, string name, int length)
    {
        if (metadata.Attributes?.Count(field => field?.LogicalName == name && field is StringAttributeMetadata text &&
            text.MaxLength == length && field.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired) != 1)
            throw new InvalidOperationException($"營運快照欄位 {name} 尚未發布或形狀不符。");
    }

    /// <summary>GUID 欄固定保存 canonical D 字串，且 Published RequiredLevel 必須符合候選。</summary>
    private static void RequireGuidText(EntityMetadata metadata, string name, bool required)
    {
        if (metadata.Attributes?.Count(field => field?.LogicalName == name && field is StringAttributeMetadata text &&
            text.MaxLength == 36 && field.RequiredLevel?.Value ==
                (required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)) != 1)
            throw new InvalidOperationException($"營運快照 GUID 欄位 {name} 尚未發布或形狀不符。");
    }

    /// <summary>只透過 Active key 欄位查固定平台 Account，並封頂一列以上的衝突回應。</summary>
    private static List<Entity> ReadByPlatform(IOrganizationService service, Guid platformAccountId)
    {
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = SnapshotColumns,
            TopCount = 2,
            Criteria = { Conditions = { new ConditionExpression("new_platformaccountid", ConditionOperator.Equal, platformAccountId) } }
        };
        return service.RetrieveMultiple(query).Entities.Take(2).ToList();
    }

    /// <summary>依 CR-A-017 欄位契約建立不含來源或身份秘密的完整快照列。</summary>
    private static Entity CreateSnapshotRow(DashboardSnapshot snapshot, Guid id) => new(EntityName, id)
    {
        ["new_name"] = $"{snapshot.Scope.PlatformAccountId:N}-{snapshot.Generation:D19}",
        ["new_platformaccountid"] = new EntityReference("account", snapshot.Scope.PlatformAccountId),
        ["new_databindingid"] = snapshot.DataBindingId.ToString("D"),
        ["new_generation"] = snapshot.Generation.ToString("D19", CultureInfo.InvariantCulture),
        ["new_capturedon"] = snapshot.CapturedAtUtc.UtcDateTime,
        ["new_availableslots"] = snapshot.AvailableSlots.ToString("D19", CultureInfo.InvariantCulture),
        ["new_remainingquota"] = snapshot.RemainingMessageQuota.ToString("D19", CultureInfo.InvariantCulture)
    };

    /// <summary>拒絕缺欄、錯型、非正世代及非 canonical GUID 的已發布快照。</summary>
    private static bool TryReadSnapshot(Entity row, DashboardScope scope, out DashboardSnapshot snapshot)
    {
        snapshot = null!;
        var bindingText = row.GetAttributeValue<string>("new_databindingid");
        var generationText = row.GetAttributeValue<string>("new_generation");
        var slotsText = row.GetAttributeValue<string>("new_availableslots");
        var quotaText = row.GetAttributeValue<string>("new_remainingquota");
        var captured = row.GetAttributeValue<DateTime>("new_capturedon");
        if (row.Id == Guid.Empty || !row.Attributes.ContainsKey("new_capturedon") || captured == default ||
            row.GetAttributeValue<EntityReference>("new_platformaccountid")?.Id != scope.PlatformAccountId ||
            !TryReadCanonicalGuid(bindingText, out var binding) ||
            !TryPositive(generationText, out var generation) || !TryNonNegative(slotsText, out var slots) ||
            !TryNonNegative(quotaText, out var quota) ||
            slots > DashboardSnapshotJob.MaximumDisplayCount || quota > DashboardSnapshotJob.MaximumDisplayCount)
            return false;
        snapshot = new DashboardSnapshot(scope, binding, generation,
            new DateTimeOffset(DateTime.SpecifyKind(captured, DateTimeKind.Utc)), slots, quota);
        return true;
    }

    /// <summary>固定 19 位正 Int64 投影解析。</summary>
    private static bool TryPositive(string? value, out long result)
    {
        result = 0;
        return value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;
    }

    /// <summary>固定 19 位非負 Int64 投影解析。</summary>
    private static bool TryNonNegative(string? value, out long result)
    {
        result = 0;
        return value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= 0;
    }

    /// <summary>只接受小寫 canonical D GUID，避免相同識別以多種文字表示進入快照投影。</summary>
    private static bool TryReadCanonicalGuid(string? value, out Guid parsed)
    {
        parsed = Guid.Empty;
        return Guid.TryParseExact(value, "D", out parsed) && parsed != Guid.Empty &&
            string.Equals(value, parsed.ToString("D"), StringComparison.Ordinal);
    }
}
