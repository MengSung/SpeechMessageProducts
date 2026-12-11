/*
檔案整體說明
目的與定位：G2-2 完整週報快照的 Dataverse CAS adapter，實作 Core IWeeklySnapshotStore。
主要功能與流程：以固定 goodshepherd20 租約重新讀 Published metadata，核對 UserOwned、
Audit、RowVersion、快照欄型及 `(new_tenantid,new_weekkey)` Active key。查詢只接受一筆
同教會同週快照，將有界去個資投影序列化後整筆 Create，或以原列 RowVersion CAS 更新；
寫入後按同一原鍵讀回並重新驗證完整純值。
使用邊界與維護：SDK Entity 僅活在短期租約內，快照 JSON 只包含組織、教會、週鍵、版本、
牧養節點正式 ID／父 ID／名稱及去個資計數，不含 Contact、原始代禱或備註。沒有跨請求
快取。租約由共用 Dataverse owner 釋放；逾時或回覆不明時以新租約唯讀查同一原鍵，
禁止第二次盲寫。保留週數採 52 週【暫定 GS-D15】，到期只使用「待清理」狀態，不刪列。
失敗處理與驗證：缺表、欄、型別、RequiredLevel、Concurrency、Active key 或 rowversion
均在資料列存取前拒絕。重複原鍵、錯教會、錯週、格式錯誤、路徑 ID 衝突、版本跳號或
payload 超限皆不發布。合成 SDK 測試只證明離線 CAS／對帳契約，需另做 Published 讀回及
goodshepherd20 LiveGS2 才能標記已接 D365。
*/
#nullable enable
using System.Globalization;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>表示快照提交後仍無法確認，呼叫端必須沿同一教會與週鍵查回。</summary>
/// <param name="innerException">原 SDK 或回覆遺失例外，保留給共用診斷 owner。</param>
internal sealed class WeeklySnapshotReconciliationRequiredException(Exception innerException)
    : InvalidOperationException("週報快照提交結果不明；只可沿原教會與週鍵唯讀對帳。", innerException);

/// <summary>以 Published metadata gate 與 D365 RowVersion CAS 保存完整週報快照。</summary>
internal sealed class D365WeeklySnapshotStore : IWeeklySnapshotStore
{
    private const string Table = "new_gs2weeklysnapshot";
    private const string PrimaryId = "new_gs2weeklysnapshotid";
    private const string TenantField = "new_tenantid";
    private const string WeekField = "new_weekkey";
    private const string VersionField = "new_version";
    private const string PayloadField = "new_payload";
    private const string ExpiryField = "new_expiresweek";
    private const string RetentionField = "new_retentionstatus";
    private const string NameField = "new_name";
    private const string KeyName = "new_ak_gs2weeklysnapshot_tenant_week";
    private const int MaximumPayloadCharacters = 1_000_000;
    private const int RetentionWeeks = 52;
    private const int RetentionActive = 100000000;
    private const int RetentionPendingCleanup = 100000001;
    private readonly IDataverseConnectionManager manager;
    private readonly WeeklyDeployment deployment;

    /// <summary>固定商品與組織供 Host 注入，租約及 D365 SDK 不會由此物件持有。</summary>
    internal D365WeeklySnapshotStore(IDataverseConnectionManager manager, WeeklyDeployment deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(deployment);
        if (deployment.Organization != D365WeeklyDirectories.GoodShepherd20Organization)
            throw new InvalidOperationException("週報快照只允許固定 goodshepherd20 測試組織。");
        this.manager = manager;
        this.deployment = deployment;
    }

    /// <summary>核對 Published schema 後，讀取單一教會及台北週的已發布完整快照。</summary>
    public Task<WeeklySnapshot?> ReadAsync(WeeklyPeriod period, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePeriod(period);
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
            service => ReadWithinService(service, period, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    /// <summary>以唯一替代鍵與原 RowVersion 提交完整快照，競爭失敗回 false，未知結果只查原鍵。</summary>
    public Task<bool> TryPublishAsync(WeeklySnapshot candidate, long expectedVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePeriod(candidate.Period);
        if (candidate.Version <= 0 || expectedVersion < 0 || expectedVersion == long.MaxValue ||
            candidate.Version != expectedVersion + 1)
            throw new ArgumentException("週報快照候選版本必須沿上一版恰好遞增一。", nameof(candidate));

        var serialized = Serialize(candidate);
        try
        {
            return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
                service => PublishWithinService(service, candidate, expectedVersion, serialized, cancellationToken),
                cancellationToken));
        }
        catch (Exception exception) when (exception is TimeoutException or FaultException<OrganizationServiceFault>)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SnapshotRow? current;
            try
            {
                current = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
                    service => ReadRow(service, candidate.Period, cancellationToken), cancellationToken);
            }
            catch (Exception reconciliationException)
            {
                throw new WeeklySnapshotReconciliationRequiredException(reconciliationException);
            }

            if (current is not null && current.Version == candidate.Version &&
                string.Equals(current.Payload, serialized, StringComparison.Ordinal))
                return Task.FromResult(true);
            if (current is not null && current.Version != expectedVersion)
                return Task.FromResult(false);
            throw new WeeklySnapshotReconciliationRequiredException(exception);
        }
    }

    /// <summary>在同一次租約先驗已發布 schema、再核對教會並讀單一原鍵。</summary>
    private static WeeklySnapshot? ReadWithinService(IOrganizationService service, WeeklyPeriod period,
        CancellationToken cancellationToken)
    {
        ValidatePublishedSchema(service);
        VerifyChurch(service, period.Scope.ChurchId, cancellationToken);
        var row = ReadRow(service, period, cancellationToken);
        return row is null ? null : Deserialize(row, period);
    }

    /// <summary>對單一原鍵做 Create 或 CAS Update；不以 SDK 客戶端鎖代替 D365 唯一鍵。</summary>
    private static bool PublishWithinService(IOrganizationService service, WeeklySnapshot candidate, long expectedVersion,
        string payload, CancellationToken cancellationToken)
    {
        ValidatePublishedSchema(service);
        VerifyChurch(service, candidate.Period.Scope.ChurchId, cancellationToken);
        var current = ReadRow(service, candidate.Period, cancellationToken);
        if (current is null)
        {
            if (expectedVersion != 0)
                return false;
            cancellationToken.ThrowIfCancellationRequested();
            var request = new CreateRequest { Target = NewRow(candidate, payload) };
            service.Execute(request);
        }
        else
        {
            if (current.Version != expectedVersion || string.IsNullOrWhiteSpace(current.RowVersion))
                return false;
            var update = new Entity(Table, current.Id)
            {
                RowVersion = current.RowVersion,
                [VersionField] = FormatVersion(candidate.Version),
                [PayloadField] = payload,
                [ExpiryField] = ExpiryWeek(candidate.Period).ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                [RetentionField] = new OptionSetValue(RetentionActive)
            };
            cancellationToken.ThrowIfCancellationRequested();
            service.Execute(new UpdateRequest
            {
                Target = update,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        cancellationToken.ThrowIfCancellationRequested();
        var confirmed = ReadRow(service, candidate.Period, cancellationToken);
        if (confirmed is null || confirmed.Version != candidate.Version ||
            !string.Equals(confirmed.Payload, payload, StringComparison.Ordinal))
            throw new InvalidOperationException("週報快照寫入後沒有沿原替代鍵讀回完整候選。");
        return true;
    }

    /// <summary>查詢唯一的 tenant/week key；零筆為真空值，多筆、停用或錯範圍資料全部拒絕。</summary>
    private static SnapshotRow? ReadRow(IOrganizationService service, WeeklyPeriod period,
        CancellationToken cancellationToken)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(PrimaryId, NameField, TenantField, WeekField, VersionField, PayloadField,
                ExpiryField, RetentionField, "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition(TenantField, ConditionOperator.Equal, period.Scope.ChurchId);
        query.Criteria.AddCondition(WeekField, ConditionOperator.Equal, period.WeekKey);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw InvalidSnapshot();
        if (result.Entities.Count == 0)
            return null;
        var row = result.Entities[0];
        if (row is not { LogicalName: Table, Id: var id } || id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: "account", Id: var tenant } ||
            tenant != period.Scope.ChurchId || row.GetAttributeValue<string>(WeekField) != period.WeekKey ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<string>(NameField) is not { Length: > 0 and <= 100 } ||
            row.GetAttributeValue<string>(ExpiryField) is not { Length: 8 } ||
            row.GetAttributeValue<OptionSetValue>(RetentionField) is not { Value: RetentionActive or RetentionPendingCleanup } ||
            row.GetAttributeValue<string>(VersionField) is not { } versionText ||
            !TryParseVersion(versionText, out var version) || row.GetAttributeValue<string>(PayloadField) is not { } payload ||
            payload.Length is <= 0 or > MaximumPayloadCharacters || row.RowVersion is not { Length: > 0 })
            throw InvalidSnapshot();
        return new SnapshotRow(id, version, payload, row.RowVersion);
    }

    /// <summary>將完整候選轉為 operation-local JSON，不持有可變 Core 集合或 SDK Entity。</summary>
    private static string Serialize(WeeklySnapshot candidate)
    {
        var rows = candidate.Rows.Select(row => new SnapshotRowPayload(row.GroupId, row.AreaId,
            row.Present, row.Newcomers, row.LinkedAttendance,
            row.Path.Nodes.Select(node => new SnapshotNodePayload(node.Id, node.ParentId, node.Name)).ToArray())).ToArray();
        var payload = JsonSerializer.Serialize(new SnapshotPayload(1, candidate.Period.Scope.OrganizationId,
            candidate.Period.Scope.ChurchId, candidate.Period.WeekKey, candidate.Version, rows));
        if (payload.Length > MaximumPayloadCharacters)
            throw new InvalidOperationException("週報快照 JSON 超出 Published payload 欄位上限。");
        return payload;
    }

    /// <summary>先驗每一列的完整歷史節點路徑，再以樹快照重建 Core 不可變路徑。</summary>
    private static WeeklySnapshot Deserialize(SnapshotRow row, WeeklyPeriod period)
    {
        SnapshotPayload? payload;
        try { payload = JsonSerializer.Deserialize<SnapshotPayload>(row.Payload); }
        catch (JsonException exception) { throw new InvalidOperationException("週報快照 JSON 無法解析。", exception); }
        if (payload is not { SchemaVersion: 1 } || payload.OrganizationId != period.Scope.OrganizationId ||
            payload.ChurchId != period.Scope.ChurchId || payload.WeekKey != period.WeekKey || payload.Version != row.Version ||
            payload.Rows is null || payload.Rows.Length > WeeklySnapshot.MaximumGroups)
            throw InvalidSnapshot();

        var nodes = new Dictionary<Guid, PastoralNode>();
        foreach (var item in payload.Rows)
        {
            if (item is null || item.GroupId == Guid.Empty || item.AreaId == Guid.Empty || item.Nodes is not { Length: >= 2 and <= 4 })
                throw InvalidSnapshot();
            foreach (var node in item.Nodes)
            {
                if (node is null || node.Id == Guid.Empty || string.IsNullOrWhiteSpace(node.Name) || node.Name.Length > 100)
                    throw InvalidSnapshot();
                var candidate = new PastoralNode(node.Id, node.ParentId, node.Name);
                if (nodes.TryGetValue(node.Id, out var existing))
                {
                    if (existing.ParentId != candidate.ParentId || existing.Name != candidate.Name)
                        throw InvalidSnapshot();
                }
                else
                {
                    nodes.Add(node.Id, candidate);
                }
            }
        }

        PastoralTreeSnapshot tree;
        try { tree = new PastoralTreeSnapshot(period.Scope.OrganizationId, period.Scope.ChurchId, nodes.Values.ToArray()); }
        catch (ArgumentException exception) { throw new InvalidOperationException("週報快照牧養路徑無效。", exception); }
        var projected = new List<WeeklyRollupRow>(payload.Rows.Length);
        foreach (var item in payload.Rows)
        {
            var path = tree.FindPath(item.GroupId);
            if (path is null || path.Nodes[^2].Id != item.AreaId ||
                !PathMatches(path, item.Nodes))
                throw InvalidSnapshot();
            projected.Add(new WeeklyRollupRow(item.GroupId, item.AreaId, path, item.Present,
                item.Newcomers, item.LinkedAttendance));
        }
        return new WeeklySnapshot(period, row.Version, projected);
    }

    /// <summary>逐層比較正式 ID、父鍵及名稱，不能將相同名稱列折疊成同一個顯示節點。</summary>
    private static bool PathMatches(PastoralPathSnapshot path, IReadOnlyList<SnapshotNodePayload> nodes)
    {
        if (path.Nodes.Count != nodes.Count) return false;
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = path.Nodes[index];
            var stored = nodes[index];
            if (node.Id != stored.Id || node.ParentId != stored.ParentId || node.Name != stored.Name)
                return false;
        }
        return true;
    }

    /// <summary>建立新列時固定名稱、唯一 tenant/week、D19 版次及 52 週待清理標記。</summary>
    private static Entity NewRow(WeeklySnapshot candidate, string payload) => new(Table)
    {
        [NameField] = $"Gs2Weekly:{candidate.Period.Scope.ChurchId:N}:{candidate.Period.WeekKey}",
        [TenantField] = new EntityReference("account", candidate.Period.Scope.ChurchId),
        [WeekField] = candidate.Period.WeekKey,
        [VersionField] = FormatVersion(candidate.Version),
        [PayloadField] = payload,
        [ExpiryField] = ExpiryWeek(candidate.Period).ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        [RetentionField] = new OptionSetValue(RetentionActive)
    };

    /// <summary>於 52 個台北週後只進入待清理狀態，不在本 writer 執行刪除或匿名化。</summary>
    private static DateTime ExpiryWeek(WeeklyPeriod period) => period.LocalSunday.AddDays(RetentionWeeks * 7);

    /// <summary>固定 D19 格式，使 Dataverse String(19) 可依字串排序保留 Int64 版序。</summary>
    private static string FormatVersion(long version) => version.ToString("D19", CultureInfo.InvariantCulture);

    /// <summary>只接受正 Int64 的精確 D19 表示，不以寬鬆數字解析接納型別或寬度漂移。</summary>
    private static bool TryParseVersion(string value, out long version)
    {
        version = 0;
        return value.Length == 19 && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) &&
            version > 0 && FormatVersion(version) == value;
    }

    /// <summary>候選需屬固定組織並使用無時區的台北週日午夜鍵。</summary>
    private void ValidatePeriod(WeeklyPeriod period)
    {
        if (period.Scope.OrganizationId != deployment.Organization || period.Scope.ChurchId == Guid.Empty ||
            period.LocalSunday.Kind != DateTimeKind.Unspecified || period.LocalSunday.DayOfWeek != DayOfWeek.Sunday ||
            period.LocalSunday.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("週報快照範圍或台北週鍵無效。", nameof(period));
    }

    /// <summary>以同一已驗組織租約確認該 account 是啟用的 GoodShepherd2 測試教會。</summary>
    private static void VerifyChurch(IOrganizationService service, Guid churchId, CancellationToken cancellationToken)
    {
        var account = service.Retrieve("account", churchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        cancellationToken.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != churchId ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidSnapshot();
    }

    /// <summary>每次資料列操作前重讀並嚴格驗證 Published snapshot table、欄位與 Active key。</summary>
    private static void ValidatePublishedSchema(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = Table,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != Table || metadata.PrimaryIdAttribute != PrimaryId ||
            metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true || !HasBigInt(metadata, "versionnumber") ||
            !HasString(metadata, NameField, 100) || !HasLookup(metadata, TenantField, "account") ||
            !HasString(metadata, WeekField, 8) || !HasString(metadata, VersionField, 19) ||
            !HasMemo(metadata, PayloadField, MaximumPayloadCharacters) || !HasString(metadata, ExpiryField, 8) ||
            !HasPicklist(metadata, RetentionField) || !HasPrimaryId(metadata, PrimaryId) ||
            !HasRequired(metadata, NameField) || !HasRequired(metadata, TenantField) ||
            !HasRequired(metadata, WeekField) || !HasRequired(metadata, VersionField) ||
            !HasRequired(metadata, PayloadField) || !HasRequired(metadata, ExpiryField) ||
            !HasRequired(metadata, RetentionField) || !HasActiveKey(metadata, KeyName, [TenantField, WeekField]))
            throw new InvalidOperationException("週報快照 Published metadata 未符合唯一的 String(19) CAS 候選。");
    }

    /// <summary>欄型與 RequiredLevel 都以 Published metadata 精確判斷，不接受名稱相同但 wire shape 漂移。</summary>
    private static bool HasRequired(EntityMetadata metadata, string field) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field &&
            attribute.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired) == 1;

    /// <summary>主鍵需為該實體唯一的 UniqueIdentifier 欄位。</summary>
    private static bool HasPrimaryId(EntityMetadata metadata, string field) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field &&
            attribute.AttributeType == AttributeTypeCode.Uniqueidentifier) == 1;

    /// <summary>字串欄最大長度必須精確相符。</summary>
    private static bool HasString(EntityMetadata metadata, string field, int length) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field &&
            attribute is StringAttributeMetadata { MaxLength: var actual } && actual == length) == 1;

    /// <summary>Memo 欄的 Published 字元容量必須與快照 payload 上限完全相同。</summary>
    private static bool HasMemo(EntityMetadata metadata, string field, int length) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field &&
            attribute is MemoAttributeMetadata { MaxLength: var actual } && actual == length) == 1;

    /// <summary>Lookup 必須唯一指向 account，避免錯誤目標欄位被當成教會分區鍵。</summary>
    private static bool HasLookup(EntityMetadata metadata, string field, string target) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field &&
            attribute is LookupAttributeMetadata { Targets: { Length: 1 } targets } && targets[0] == target) == 1;

    /// <summary>versionnumber 必須仍為 Dataverse BigInt row version。</summary>
    private static bool HasBigInt(EntityMetadata metadata, string field) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field && attribute is BigIntAttributeMetadata) == 1;

    /// <summary>保留狀態只接受 Choice wire type。</summary>
    private static bool HasPicklist(EntityMetadata metadata, string field) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == field && attribute is PicklistAttributeMetadata) == 1;

    /// <summary>鍵名、欄位順序及 Active index 三者都必須符合目前候選。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string name, string[] attributes)
    {
        var matches = metadata.Keys?.Where(key => key.LogicalName == name).Take(2).ToArray();
        return matches is [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] &&
            actual.SequenceEqual(attributes, StringComparer.Ordinal);
    }

    /// <summary>不展開原始 JSON、教會 ID 或版本本文至一般例外訊息。</summary>
    private static InvalidOperationException InvalidSnapshot() => new("週報快照列不符合原教會、週鍵或完整 payload。");

    /// <summary>單次讀取後的分離純值，不保留 SDK 可變 Entity。</summary>
    private sealed record SnapshotRow(Guid Id, long Version, string Payload, string RowVersion);

    /// <summary>快照 payload 的版控封套，限同組織／教會／週鍵且不含回報原文。</summary>
    private sealed record SnapshotPayload(int SchemaVersion, Guid OrganizationId, Guid ChurchId, string WeekKey,
        long Version, SnapshotRowPayload[] Rows);

    /// <summary>單一小組的去個資計數與完整歷史牧養路徑。</summary>
    private sealed record SnapshotRowPayload(Guid GroupId, Guid AreaId, int? Present, int? Newcomers,
        int? LinkedAttendance, SnapshotNodePayload[] Nodes);

    /// <summary>以正式 ID、父 ID 及原顯示名稱保存一個牧養節點。</summary>
    private sealed record SnapshotNodePayload(Guid Id, Guid? ParentId, string Name);
}
