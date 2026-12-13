/*
檔案整體說明
目的與定位：G2-3 F4 後續工作來源在固定 goodshepherd20 組織與已驗教會範圍內，
沿耐久原事件重新查詢當前關懷任務、帶領節點與正式出席。
主要功能與流程：Host 注入的事件權威只可提供原交易所留事件／任務關聯；本來源再用已發布 CareTask 欄鍵守門、
現行 F8 與同教會 SDK 資料驗證任務。升級只沿直接父節點找下一角色，自動結案只交付同任務會友的正式出席，
實際結案與撤權競爭仍由 Core 交易重驗。缺少事件權威、結構或授權時拒絕，不以候選介面推定正式交易已接通。
使用邊界與維護：Dataverse client lease 由 GoodShepherd2SchedulingCrmLease 借用並於同步讀取結束時排空歸還，
此類別不持有或快取連線、個資、任務列或背景工作。事件權威及 F8 呼叫均完整等待並傳遞取消與未知失敗，
其自身資源由 Host 所有。每次 SDK 查詢固定一筆任務，沒有分頁或跨請求保留；離線合成測試核對原鍵、路徑、
取消與錯置資料，不代表 D365 欄鍵讀回、F4/F5 正式 owner 或 LiveGS2 驗收。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>由權威端關聯耐久原事件與原任務，指派者須為該任務當下的現任會友。</summary>
internal readonly record struct CareFollowUpOrigin(AttendanceScope Scope, Guid EventId, Guid TaskId, Guid Assignee);

/// <summary>
/// Host 提供原交易的耐久事件關聯。只有來源權威確認事件不存在、取消或已完成時才可回空，
/// 傳輸失敗、逾時、解析歧義及其他未知結果必須保留為例外，讓 F4 沿同一事件重試。
/// 介面本身不證明交易所有權，未接權威實作時不可註冊正式來源。
/// </summary>
internal interface ICareFollowUpEventAuthority
{
    /// <summary>回傳原排程層級與核定區長期限，重播不得以目前層級改寫原事件。</summary>
    Task<(CareFollowUpOrigin Origin, CareEscalationLevel Level, TimeSpan Window)?> ReadDueAsync(
        AttendanceScope scope, Guid eventId, CancellationToken ct);

    /// <summary>回傳原任務對應的正式出席及實際聚會時間，缺少實際時間須拒絕。</summary>
    Task<(CareFollowUpOrigin Origin, CareConfirmedAttendance Evidence)?> ReadAttendanceAsync(
        AttendanceScope scope, Guid eventId, CancellationToken ct);
}

/// <summary>
/// 每次由固定測試組織的事件權威、F8 與已發布 CareTask 結構重新建立單次工作。
/// 本來源不建立或處置 Host 依賴，正式註冊前必須先證明原交易權威與 F4 呼叫契約。
/// </summary>
internal sealed class D365CareFollowUpWorkSource(IDataverseConnectionManager manager, SchedulingOptions deployment,
    IAccessGroupSource groups, IAccessPolicy access, ICareFollowUpEventAuthority events) : ICareFollowUpWorkSource
{
    /// <summary>只處理原層級，升級完成後重送即結束，接手者須能在當前帶領節點讀取任務。</summary>
    public async Task<CareEscalationWork?> ReadEscalationAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        Validate(scope, eventId, ct);
        var due = await events.ReadDueAsync(scope, eventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (due is not { } work) return null;
        if (work.Level is not (CareEscalationLevel.Group or CareEscalationLevel.Area) || work.Window <= TimeSpan.Zero)
            throw Invalid();
        var (task, next) = await ReadAsync(scope, eventId, work.Origin, work.Level, ct).ConfigureAwait(false);
        if (task.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed || task.Level > work.Level) return null;
        if (task.Level != work.Level || next is not { } target || target.Contact == task.Key.ContactId ||
            target.Contact == task.AssigneeContactId) throw Invalid();
        var node = await AuthorizedNodeAsync(scope, target.Contact, ct).ConfigureAwait(false);
        if (node != target.Node) throw Invalid();
        var role = task.Level == CareEscalationLevel.Group ? CareWorkerRole.AreaLeader : CareWorkerRole.Pastor;
        return new CareEscalationWork(eventId, work.Level, task,
            new CareWorker(scope, task.GroupId, target.Contact, role), work.Window);
    }

    /// <summary>依照同一事件的任務與正式出席組合候選，實際聚會週鍵由 Core 的教會時鐘確認。</summary>
    public async Task<CareAutoCloseWork?> ReadAutoCloseAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        Validate(scope, eventId, ct);
        var attendance = await events.ReadAttendanceAsync(scope, eventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (attendance is not { } work) return null;
        var (task, _) = await ReadAsync(scope, eventId, work.Origin, null, ct).ConfigureAwait(false);
        if (task.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed) return null;
        return Close(work.Origin, task, work.Evidence);
    }

    /// <summary>先固定產品、部署與非空事件範圍，避免錯誤路由觸及任何業務資料。</summary>
    private void Validate(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != scope.OrganizationId ||
            scope.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization ||
            scope.ChurchId == Guid.Empty || eventId == Guid.Empty) throw Invalid();
    }

    /// <summary>確認原事件與指派範圍，僅在 SDK 租約內解析列及下一層路徑，離開前重驗現任節點。</summary>
    private async Task<(CareTaskSnapshot Task, (Guid Contact, Guid Node)? Next)> ReadAsync(
        AttendanceScope scope, Guid eventId, CareFollowUpOrigin origin, CareEscalationLevel? level, CancellationToken ct)
    {
        if (origin.Scope != scope || origin.EventId != eventId || origin.TaskId == Guid.Empty ||
            origin.Assignee == Guid.Empty) throw Invalid();
        var node = await AuthorizedNodeAsync(scope, origin.Assignee, ct).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId, service =>
        {
            if (D365CareTaskTransactions.ReadCoreSchemaReadiness(service).Count != 0) throw Invalid();
            ct.ThrowIfCancellationRequested();
            D365CareDetectionSource.VerifyChurch(service, scope.ChurchId, ct);
            var rows = service.RetrieveMultiple(D365CareAssignedReader.Query(scope, origin.Assignee, 1, origin.TaskId));
            var task = Project(rows, origin, node, ct);
            if (CurrentNode(service, new Actor(origin.Assignee, scope.ChurchId, GoodShepherd2Product.Name), ct) != node)
                throw Invalid();
            (Guid Contact, Guid Node)? next = task.Level == level &&
                task.Status is not (CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
                ? Next(rows.Entities[0], task.Level) : null;
            return (task, next);
        }, ct);
    }

    /// <summary>依當下節點請求 F8 讀取權，缺少帶領範圍或授權時交由 F4 保留失敗。</summary>
    private async Task<Guid> AuthorizedNodeAsync(AttendanceScope scope, Guid contact, CancellationToken ct)
    {
        var subject = new Actor(contact, scope.ChurchId, GoodShepherd2Product.Name);
        var node = GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId, service =>
        {
            D365CareDetectionSource.VerifyChurch(service, scope.ChurchId, ct);
            return CurrentNode(service, subject, ct);
        }, ct);
        var decision = await access.AuthorizeAsync(subject, "new_caretask", AccessOperation.Read,
            new DataScope(scope.ChurchId, null, node), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!decision.Allowed || decision.Scope is not (ScopeLevel.Group or ScopeLevel.Tenant)) throw Invalid();
        return node;
    }

    /// <summary>只接受同產品、教會與本人綁定的正式節點。</summary>
    private Guid CurrentNode(IOrganizationService service, Actor subject, CancellationToken ct)
    {
        var current = groups.Read(service, subject, ct);
        ct.ThrowIfCancellationRequested();
        if (current is null || current.MemberNodeId == Guid.Empty || current.ContactId != subject.ContactId ||
            current.TenantId != subject.TenantId || current.Product != subject.Product) throw Invalid();
        return current.MemberNodeId;
    }

    /// <summary>重用受指派清單的版本與完整路徑驗證，原事件存在時任務缺件須保留錯誤。</summary>
    internal static CareTaskSnapshot Project(EntityCollection rows, CareFollowUpOrigin origin, Guid node, CancellationToken ct)
    {
        var result = D365CareAssignedReader.Project(rows, origin.Scope, origin.Assignee, node, 1, ct, origin.TaskId);
        return result is { Count: 1 } ? result[0] : throw Invalid();
    }

    /// <summary>從已驗指派延伸一層，要求原父鍵完全吻合且牧者位於根節點，拒絕循環。</summary>
    internal static (Guid Contact, Guid Node) Next(Entity row, CareEscalationLevel level)
    {
        var (child, parent) = level switch
        {
            CareEscalationLevel.Group => ("original", "area"),
            CareEscalationLevel.Area => ("area", "pastor"),
            _ => throw Invalid()
        };
        object? Field(string alias, string field) =>
            row.GetAttributeValue<AliasedValue>(alias + "." + field) is { EntityLogicalName: "new_pastoralnode" } value &&
            value.AttributeLogicalName == field ? value.Value : null;

        if (Field(child, "new_parentnodeid") is not EntityReference { LogicalName: "new_pastoralnode" } link ||
            Field(parent, "new_pastoralnodeid") is not Guid id || id == Guid.Empty || link.Id != id ||
            Field(child, "new_pastoralnodeid") is not Guid current || id == current ||
            Field("original", "new_pastoralnodeid") is not Guid original || id == original ||
            level == CareEscalationLevel.Area && row.Contains("pastor.new_parentnodeid") ||
            Field(parent, "new_leadercontactid") is not EntityReference { LogicalName: "contact" } leader ||
            leader.Id == Guid.Empty) throw Invalid();
        return (leader.Id, id);
    }

/// <summary>正式出席的會友、範圍、聚會及時間須相符，保留實際聚會時間供 Core 驗週。</summary>
    internal static CareAutoCloseWork Close(CareFollowUpOrigin origin, CareTaskSnapshot task, CareConfirmedAttendance evidence)
    {
        var record = evidence.Record;
        if (origin.EventId == Guid.Empty || origin.TaskId == Guid.Empty || origin.Assignee == Guid.Empty ||
            task.Id != origin.TaskId || task.Id != task.Key.GetTaskId() || task.Key.Scope != origin.Scope ||
            task.AssigneeContactId != origin.Assignee ||
            record is null || record.Id == Guid.Empty || record.Scope != origin.Scope ||
            record.ContactId != task.Key.ContactId || evidence.OccurredAtUtc == default ||
            evidence.OccurredAtUtc > record.RecordedAtUtc ||
            !(record.Meeting is AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting && record.GroupId is null ||
              record.Meeting == AttendanceMeeting.SmallGroup && record.GroupId == task.GroupId)) throw Invalid();
        return new CareAutoCloseWork(origin.EventId, task, evidence);
    }

    /// <summary>使用固定訊息避免錯誤記錄洩漏會友、教會或任務資訊。</summary>
    private static InvalidOperationException Invalid() => new("關懷後續工作原事件、授權或資料關聯不完整。");
}
