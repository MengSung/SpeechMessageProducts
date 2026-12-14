/*
檔案整體說明
目的與定位：G3-3 服事管理端點的正式權威，僅接受固定 goodshepherd20 部署與當次已驗 LIFF 操作者。
主要功能與流程：管理看板初始化前查教會級 F8 與現行配發，端點負責在兩次授權之間等待公版種子確認。
同一次配發租約讀正式班表、名額與職分，檢查版本、正式主鍵及教會後，僅發布脫離 SDK 的有界快照。
使用邊界與維護：原邀請、收據與派送仍缺同交易權威，拒絕發布。SDK 故障交 Host，預期撤權回空。
資源由配發權威及 F8 各自持有，沿用其同步傳輸期限與故障租約清理，取消等候執行中呼叫返回。
本類僅保存部署與服務依賴，當次操作者與資料列在呼叫結束釋放。合成測試驗重複、漂移及超限拒絕。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>每次以 F8 教會級權限及當次配發重新界定資料範圍，禁止使用快取的角色碼授權。</summary>
internal sealed class D365ServiceAdministrationAuthority : IServiceAdministrationAuthority
{
    private const string Schedule = "new_serviceschedule";
    private const string Slot = "new_serviceslot";
    private const string Role = "new_servicerole";
    private readonly IAccessPolicy access;
    private readonly MenuJobChannelAuthority channels;
    private readonly LiffOptions liff;
    private readonly Guid organization;

    /// <summary>部署由組合根固定，管理員輸入無法指定產品、組織或公開 Channel。</summary>
    internal D365ServiceAdministrationAuthority(IAccessPolicy access, IDataverseConnectionManager manager,
        SchedulingOptions deployment, LiffOptions liff)
    {
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("服事管理部署不符。");
        this.access = access;
        this.liff = liff;
        organization = deployment.OrganizationId;
        channels = new MenuJobChannelAuthority(manager, deployment, liff);
    }

    /// <summary>看板可能觸發公版補列，三表必須均有教會級建立權。缺同交易發布權威時不簽發發布範圍。</summary>
    public async Task<ServiceAdminScope?> AuthorizeAsync(LiffActor actor, ServiceAdminOperation operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!liff.IsConfigured || operation != ServiceAdminOperation.ReadDashboard ||
            !await CanOpenAsync(actor.ContactId, actor.TenantId, ct).ConfigureAwait(false))
            return null;
        var channel = channels.ResolveCurrent(new JobScope(GoodShepherd2Product.Name, organization, actor.TenantId), ct);
        return channel is { } current && current.Id != Guid.Empty && current.MessagingKey == liff.MessagingChannelKey
            ? new ServiceAdminScope(organization, actor.TenantId, current.Id, actor.ContactId, current.MessagingKey)
            : null;
    }

    /// <summary>固定功能代碼逐項核對，不以小組範圍或單一資料表權限推論其他列的權限。</summary>
    private async Task<bool> CanOpenAsync(Guid contact, Guid tenant, CancellationToken ct)
    {
        var actor = new Actor(contact, tenant, GoodShepherd2Product.Name);
        var scope = new DataScope(tenant, null, null);
        foreach (var table in new[] { Schedule, Slot, Role, "new_conflictgroup", "new_conflictmember" })
        {
            ct.ThrowIfCancellationRequested();
            if (await access.AuthorizeAsync(actor, table, AccessOperation.Read, scope, ct).ConfigureAwait(false)
                is not { Allowed: true, Scope: ScopeLevel.Tenant }) return false;
            if (table != Schedule && table != Slot &&
                await access.AuthorizeAsync(actor, table, AccessOperation.Create, scope, ct).ConfigureAwait(false)
                is not { Allowed: true, Scope: ScopeLevel.Tenant }) return false;
        }
        ct.ThrowIfCancellationRequested();
        return true;
    }

    /// <summary>種子初始化後再查 F8，並在同一配發租約以原班表主鍵查詢；撤權或頻道轉屬回空。</summary>
    public async Task<ServiceDashboardSnapshot?> ReadDashboardAsync(ServiceAdminScope scope, Guid scheduleId,
        int maximumRows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.OrganizationId != organization || scope.ChurchId == Guid.Empty || scope.ContactId == Guid.Empty ||
            scope.ChannelId == Guid.Empty || !liff.IsConfigured || scope.ProviderChannelId != liff.MessagingChannelKey ||
            scheduleId == Guid.Empty || maximumRows is < 1 or > 200 ||
            !await CanOpenAsync(scope.ContactId, scope.ChurchId, ct).ConfigureAwait(false)) return null;
        return channels.WithCurrentChannel<ServiceDashboardSnapshot>(
            new JobScope(GoodShepherd2Product.Name, organization, scope.ChurchId), scope.ChannelId,
            (service, channel, token) => channel.MessagingKey == scope.ProviderChannelId
                ? Read(service, scope, scheduleId, maximumRows, token) : null, ct);
    }

    /// <summary>班表版本跨名額查詢前後必須相同。左聯結使缺職分或異教會資料可被整批拒絕。</summary>
    private static ServiceDashboardSnapshot? Read(IOrganizationService service, ServiceAdminScope scope,
        Guid scheduleId, int limit, CancellationToken ct)
    {
        var schedule = new QueryExpression(Schedule)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_schedulestatus", "versionnumber")
        };
        schedule.Criteria.AddCondition("new_servicescheduleid", ConditionOperator.Equal, scheduleId);
        schedule.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        schedule.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var header = Header();
        if (header is null) return null;
        var slots = new QueryExpression(Slot)
        {
            TopCount = limit + 1,
            ColumnSet = new ColumnSet("new_tenantid", "new_servicescheduleid", "new_serviceroleid",
                "new_slotstatus", "versionnumber")
        };
        slots.Criteria.AddCondition("new_servicescheduleid", ConditionOperator.Equal, scheduleId);
        slots.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        slots.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var role = slots.AddLink(Role, "new_serviceroleid", "new_serviceroleid", JoinOperator.LeftOuter);
        role.EntityAlias = "role";
        role.Columns = new ColumnSet("new_tenantid", "new_name");
        role.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        ct.ThrowIfCancellationRequested();
        var rows = Project(scope, scheduleId, service.RetrieveMultiple(slots), limit, ct);
        if (Header() != header) throw InvalidProjection();
        return new ServiceDashboardSnapshot(scope, scheduleId, header.Value.Version, header.Value.Published, true, rows);

        (long Version, bool Published)? Header()
        {
            ct.ThrowIfCancellationRequested();
            var data = service.RetrieveMultiple(schedule);
            if (data.MoreRecords || data.Entities.Count > 1) throw InvalidProjection();
            if (data.Entities.Count == 0) return null;
            var row = data.Entities[0];
            var version = row.GetAttributeValue<long>("versionnumber");
            if (row.LogicalName != Schedule || row.Id != scheduleId || version <= 0 ||
                !Matches(row, "new_tenantid", "account", scope.ChurchId)) throw InvalidProjection();
            return (version, row.GetAttributeValue<OptionSetValue>("new_schedulestatus")?.Value switch
            {
                100000000 => false,
                100000001 => true,
                _ => throw InvalidProjection()
            });
        }
    }

    /// <summary>依正式名額鍵驗重，受限列數內才配置不可變結果，任何錯列都不會公開部分資料。</summary>
    internal static IReadOnlyList<ServiceDashboardSourceRow> Project(ServiceAdminScope scope, Guid schedule,
        EntityCollection rows, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (limit is < 1 or > 200 || rows.MoreRecords || rows.Entities.Count > limit) throw InvalidProjection();
        var ids = new HashSet<Guid>();
        var result = new ServiceDashboardSourceRow[rows.Entities.Count];
        for (var i = 0; i < result.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows.Entities[i];
            var version = row.GetAttributeValue<long>("versionnumber");
            if (row.LogicalName != Slot || row.Id == Guid.Empty || !ids.Add(row.Id) || version <= 0 ||
                !Matches(row, "new_tenantid", "account", scope.ChurchId) ||
                !Matches(row, "new_servicescheduleid", Schedule, schedule) ||
                row.GetAttributeValue<EntityReference>("new_serviceroleid") is not { LogicalName: Role } role ||
                role.Id == Guid.Empty || row.GetAttributeValue<AliasedValue>("role.new_tenantid")?.Value
                    is not EntityReference { LogicalName: "account" } tenant || tenant.Id != scope.ChurchId ||
                row.GetAttributeValue<AliasedValue>("role.new_name")?.Value is not string name ||
                string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(char.IsControl) ||
                row.GetAttributeValue<OptionSetValue>("new_slotstatus") is not { Value: >= 100000000 and <= 100000006 } status)
                throw InvalidProjection();
            result[i] = new ServiceDashboardSourceRow(scope, schedule, row.Id, role.Id, name,
                (ServiceRosterState)(status.Value - 100000000 + 1), version);
        }
        return Array.AsReadOnly(result);
    }

    /// <summary>同時核對查閱目標與主鍵，拒絕只碰巧具有同一識別的其他表。</summary>
    private static bool Matches(Entity row, string field, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } value && value.LogicalName == table && value.Id == id;

    /// <summary>錯誤診斷只包含固定訊息，避免輸出來源資料。</summary>
    private static InvalidOperationException InvalidProjection() => new("服事管理班表範圍、版本或名額不完整。");

    /// <summary>CR-B-008 尚缺原事件、同交易邀請與派送權威，禁止直接更新班表或重送未確認事件。</summary>
    public Task<ServicePublishOutcome> PublishAsync(ServiceAdminScope scope, ServicePublishCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ServicePublishOutcome.Forbidden);
    }
}
