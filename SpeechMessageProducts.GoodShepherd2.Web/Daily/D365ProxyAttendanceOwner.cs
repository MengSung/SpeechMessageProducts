/*
檔案整體說明
目的與定位：G2-1 代登資料擁有者，實作 LIFF 小組名單、同組代登及 Core `IProxyAttendanceWriter`。
主要功能與流程：僅接受固定 goodshepherd20 部署；從當次 F6 actor 重新讀取教會、啟用的 `small-group-leader` 角色與正式小組，要求專用 F8 功能權限後，才投影同一小組有界會友名單或提交原週鍵。寫入前再次讀回操作者與目標小組，再交 D365 週列寫入器以 Proxy 首建來源執行 CAS 與原鍵讀回。
使用邊界與維護：actor、教會、小組、聯絡人、SDK 與查詢結果只在單次方法呼叫存活，不跨請求快取。D365 lease 由共用固定組織 helper 唯一取得並歸還。拒絕不含識別資料；提交未知保留原意圖並回 reconciliation，禁止換鍵重送。F8 功能碼固定為 `gs2.daily.proxy-attendance`，必須在測試教會配置給具 `small-group-leader` 角色者。合成 SDK 測試保護範圍、角色、授權、重複 ID 與提交來源，LiveGS2 另驗實際欄鍵與讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Collections.ObjectModel;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>G2-1 小組代登的讀寫 owner；HTTP 端不能指定教會、小組、操作者角色或業務唯一鍵。</summary>
internal sealed class D365ProxyAttendanceOwner(IDataverseConnectionManager manager, SchedulingOptions deployment,
    IChurchClock clock, IAccessPolicy access, ID365AttendanceSourceWriter attendance) :
    IDailyProxyAttendance, IProxyAttendanceWriter
{
    /// <summary>F8 中代登功能的固定伺服器代碼，未知或未設定權限時拒絕。</summary>
    internal const string Feature = "gs2.daily.proxy-attendance";
    private const string GroupLeaderRole = "small-group-leader";
    private const int MaximumMembers = 5000;
    private readonly Guid organizationId = ValidateDeployment(deployment);

    /// <summary>讀取當前小組名單，僅在角色與 F8 權限同時有效時發布有界的正式 Contact 快照。</summary>
    public async Task<IReadOnlyList<DailyProxyMember>?> ReadAsync(LiffActor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor is null || actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty)
            return null;

        var identity = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var groupId = ReadLeaderGroup(identity, ct);
        if (groupId is null || !await HasPermissionAsync(identity, ct).ConfigureAwait(false))
            return null;

        return GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, service =>
        {
            ct.ThrowIfCancellationRequested();
            if (ReadLeaderGroup(service, identity, ct) != groupId)
                return null;
            return ReadMembers(service, identity, groupId.Value, ct);
        }, ct);
    }

    /// <summary>驗證同教會目標與兩週補登窗，再交 Core ProxyAttendanceService 建立原始小組週鍵。</summary>
    public async Task<DailyProxyResult> SubmitAsync(LiffActor actor, Guid member, DateTime week, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor is null || actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty || member == Guid.Empty ||
            week.Kind != DateTimeKind.Unspecified || week.TimeOfDay != TimeSpan.Zero || week.DayOfWeek != DayOfWeek.Sunday)
            return DailyProxyResult.Forbidden;

        var identity = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var groupId = ReadLeaderGroup(identity, ct);
        if (groupId is null || !await HasPermissionAsync(identity, ct).ConfigureAwait(false))
            return DailyProxyResult.Forbidden;

        var validMember = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, service =>
            ReadLeaderGroup(service, identity, ct) == groupId && IsActiveMemberOfGroup(service, identity.TenantId,
                member, groupId.Value, ct), ct);
        if (!validMember)
            return DailyProxyResult.Forbidden;

        var now = clock.UtcNow.ToUniversalTime();
        var currentDate = clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date;
        var currentWeek = currentDate.AddDays(1 - ((int)currentDate.DayOfWeek + 1) % 7);
        var difference = (currentWeek - week).TotalDays;
        if (difference is < 0 or > 14)
            return DailyProxyResult.OutsideWindow;

        try
        {
            var recorded = await new ProxyAttendanceService(clock, this).TryBackfillAsync(
                new AttendanceScope(organizationId, identity.TenantId), identity.ContactId, member, groupId.Value, week, ct)
                .ConfigureAwait(false);
            if (recorded)
                return DailyProxyResult.RecordedOrExisting;

            var afterAttempt = clock.UtcNow.ToUniversalTime();
            var afterDate = clock.ToChurchTime(afterAttempt.UtcDateTime, "Asia/Taipei").Date;
            var afterWeek = afterDate.AddDays(1 - ((int)afterDate.DayOfWeek + 1) % 7);
            return (afterWeek - week).TotalDays is < 0 or > 14
                ? DailyProxyResult.OutsideWindow
                : DailyProxyResult.RecordedOrExisting;
        }
        catch (ProxyAttendanceDeniedException)
        {
            return DailyProxyResult.Forbidden;
        }
        catch (AttendanceWriteReconciliationRequiredException)
        {
            return DailyProxyResult.ReconciliationRequired;
        }
    }

    /// <summary>Core 寫入器入口再次核對 leader 角色、F8 權限及目標小組，然後用同一週列契約標記 Proxy 首建來源。</summary>
    public async Task<bool> TryRecordAsync(Guid leaderId, AttendanceRecord record, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (leaderId == Guid.Empty || record is null || record.Scope.OrganizationId != organizationId ||
            record.Meeting != AttendanceMeeting.SmallGroup || record.GroupId is not { } groupId || groupId == Guid.Empty)
            throw new ProxyAttendanceDeniedException();

        var leader = new Actor(leaderId, record.Scope.ChurchId, GoodShepherd2Product.Name);
        if (ReadLeaderGroup(leader, ct) != groupId || !await HasPermissionAsync(leader, ct).ConfigureAwait(false))
            throw new ProxyAttendanceDeniedException();

        var stillAuthorized = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, service =>
            ReadLeaderGroup(service, leader, ct) == groupId &&
            IsActiveMemberOfGroup(service, record.Scope.ChurchId, record.ContactId, groupId, ct), ct);
        if (!stillAuthorized)
            throw new ProxyAttendanceDeniedException();

        return await attendance.TryRecordAsync(record, D365AttendanceSource.Proxy, ct).ConfigureAwait(false);
    }

    /// <summary>使用共用 F8 即時授權，要求明確教會級功能權限並由本 owner 限制到操作者自己的小組。</summary>
    private async Task<bool> HasPermissionAsync(Actor actor, CancellationToken ct) =>
        await access.AuthorizeAsync(actor, Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false) is
            { Allowed: true, Scope: ScopeLevel.Tenant };

    /// <summary>在固定組織 lease 內驗證本人帳戶、小組長角色及目前正式小組。</summary>
    private Guid? ReadLeaderGroup(Actor actor, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            service => ReadLeaderGroup(service, actor, ct), ct);

    /// <summary>角色資格與小組歸屬在每次資料操作重讀，不採用 LIFF 角色快照作為寫入權限。</summary>
    private static Guid? ReadLeaderGroup(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        var roles = D365RoleDirectory.ReadActiveMenuRoles(service, actor, GroupLeaderRole, ct);
        if (!roles.GroupLeader)
            return null;

        var contact = service.Retrieve("contact", actor.ContactId,
            new ColumnSet("parentcustomerid", "new_cell_list_contact", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
            church != actor.TenantId || contact.GetAttributeValue<EntityReference>("new_cell_list_contact") is not
                { LogicalName: "list", Id: var groupId } || groupId == Guid.Empty ||
            D365PastoralGroupAuthority.ReadGroup(service, new EntityReference("list", groupId), church, ct) != groupId)
            return null;

        return groupId;
    }

    /// <summary>讀取同教會同正式小組的有限 Contact 快照，先驗唯一正式主鍵後才發布姓名與 ID。</summary>
    private static ReadOnlyCollection<DailyProxyMember>? ReadMembers(IOrganizationService service, Actor actor,
        Guid groupId, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = MaximumMembers + 1,
            ColumnSet = new ColumnSet("parentcustomerid", "new_cell_list_contact", "statecode", "fullname")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, actor.TenantId);
        query.Criteria.AddCondition("new_cell_list_contact", ConditionOperator.Equal, groupId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("contactid", ConditionOperator.NotEqual, actor.ContactId);
        query.AddOrder("contactid", OrderType.Ascending);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumMembers)
            throw InvalidDirectory();

        var ids = new HashSet<Guid>();
        var members = new List<DailyProxyMember>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
                church != actor.TenantId || row.GetAttributeValue<EntityReference>("new_cell_list_contact") is not
                    { LogicalName: "list", Id: var group } || group != groupId ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("fullname") is not { Length: > 0 and <= 200 } name ||
                string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
                throw InvalidDirectory();
            members.Add(new DailyProxyMember(row.Id, name));
        }
        return members.AsReadOnly();
    }

    /// <summary>只在完整主鍵、教會、啟用狀態及目前小組均吻合時接受目標 Contact。</summary>
    private static bool IsActiveMemberOfGroup(IOrganizationService service, Guid church, Guid contactId,
        Guid groupId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", contactId,
            new ColumnSet("parentcustomerid", "new_cell_list_contact", "statecode"));
        ct.ThrowIfCancellationRequested();
        return contact is { LogicalName: "contact" } && contact.Id == contactId &&
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is { LogicalName: "account", Id: var owner } &&
            owner == church && contact.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
            contact.GetAttributeValue<EntityReference>("new_cell_list_contact") is
                { LogicalName: "list", Id: var currentGroup } && currentGroup == groupId &&
            D365PastoralGroupAuthority.ReadGroup(service, new EntityReference("list", groupId), church, ct) == groupId;
    }

    /// <summary>固定測試環境白名單，不能由 endpoint 或資料列路由覆寫。</summary>
    private static Guid ValidateDeployment(SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("代登資料擁有者僅能使用固定 goodshepherd20 測試組織。");
        return deployment.OrganizationId;
    }

    /// <summary>錯誤訊息不輸出教會、會友、週鍵或查詢本文。</summary>
    private static InvalidOperationException InvalidDirectory() => new("小組代登名單或範圍讀回不完整。");
}

/// <summary>同教會小組或 F8 權限失效時的固定拒絕，內容不含主體或 Contact 識別。</summary>
internal sealed class ProxyAttendanceDeniedException() : Exception("小組代登授權或範圍已失效。");
