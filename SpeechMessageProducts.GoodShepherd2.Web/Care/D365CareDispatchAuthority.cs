/*
檔案整體說明
讀回派送列時先驗證局部選項碼，再以對應角色重查指派。未知碼在查詢受眾前拒絕。
目的與定位：G2-3 Care F5 派送的固定 goodshepherd20 唯讀 authority adapter，供 AddLaneB 的 F4 派送工作重驗原始通知意圖及當前收件權限。
主要功能與流程：先核對已發布 CareTask／CareLog 核心結構與 outbox 專用欄鍵，再依原教會與 canonical EventId 查唯一 durable outbox；接著用專用 Care operations 重驗 F8 與現任角色／任務，重讀目前 Channel 配發及 LIFF，最後在另一個短期 D365 lease 核對原 Contact 仍啟用、屬同教會且其 LINE userId 在教會內唯一。缺列回空，傳輸或投影不明拋出固定錯誤，絕不改用新事件、Channel 或備援收件人。
信任邊界與資源生命週期：組織只取自啟動部署，教會與事件只取自已驗 JobScope 和持久 outbox，Contact／LINE 主體從 D365 當次讀回；不保留 credential、租約或跨次快取。同步 SDK 由共用 lease helper 驗 WhoAmI、在返回前排空並 Dispose，非同步 F8 完成後才開始下一個同步讀取；取消不遺棄作用中的 SDK 呼叫。
失敗與驗證：任何 Published 欄型／鍵不符、權威缺件、跨教會、改派、停用、重複綁定或原路由變更均 fail closed。定向合成 SDK 測試只證候選查詢及容器隔離，不等同已發布 outbox 讀回、F4 durable owner 或 LiveGS2/F5 實機派送。
*/
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>固定部署的 Care F5 authority adapter；未知或未核定原通知權威時絕不回報查無事件或有效收件者。</summary>
internal sealed class D365CareDispatchAuthority : ICareDispatchAuthority
{
    private static readonly IReadOnlyList<string> AuthorityBlockers = Array.AsReadOnly(new[]
    {
        "尚無 Host 提供的 F8 現任關懷角色、Channel 配發、LIFF 或唯一 LINE 綁定權威。"
    });

    private readonly Func<CancellationToken, CareSchemaReadiness> readCapability;
    private readonly IDataverseConnectionManager? manager;
    private readonly ICareOperations? operations;
    private readonly MenuJobChannelAuthority? channels;
    private readonly LiffOptions? liff;

    /// <summary>建立只使用固定 goodshepherd20 部署及共用已發布 metadata gate 的 adapter。</summary>
    public D365CareDispatchAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
        this.manager = manager;
    }

    /// <summary>建立附有現行 F8、Channel 配發及固定 LIFF 啟動設定的唯讀派送來源。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，lease 只在同步 SDK 操作內借用。</param>
    /// <param name="deployment">固定 GoodShepherd2／goodshepherd20 部署快照。</param>
    /// <param name="operations">每次重驗收件者 F8 與目前任務指派的 owner。</param>
    /// <param name="channels">教會現行 Channel 配發的 authority。</param>
    /// <param name="liff">Host 啟動時固定的 LIFF 設定。</param>
    public D365CareDispatchAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
        ICareOperations? operations, MenuJobChannelAuthority? channels, LiffOptions? liff)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
        this.manager = manager;
        this.operations = operations;
        this.channels = channels;
        this.liff = liff;
    }

    /// <summary>建立可注入離線 gate 的內部測試實例。</summary>
    internal D365CareDispatchAuthority(Func<CancellationToken, CareSchemaReadiness> readCapability, Guid organizationId)
    {
        this.readCapability = readCapability ?? throw new ArgumentNullException(nameof(readCapability));
        if (organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷派送 adapter 只能使用固定 goodshepherd20 組織。");
        OrganizationId = organizationId;
    }

    /// <summary>唯讀 gate 的固定部署組織識別。</summary>
    internal Guid OrganizationId { get; }

    /// <summary>以原事件鍵確認權威結構；未知結果以明確例外保留，絕不偽裝成事件不存在。</summary>
    /// <param name="scope">F4 已驗證的固定組織及教會範圍。</param>
    /// <param name="eventId">原交易建立且重試必須沿用的事件識別。</param>
    /// <param name="ct">原 F4 取消訊號。</param>
    /// <returns>唯一原投遞事件經現任指派查核後的純值；不存在或已失效時回空。</returns>
    public ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope, eventId);
        EnsureDependencies(nameof(ReadReservedAsync), ct);
        var row = ReadOutbox(scope, eventId, ct);
        if (row is null) return ValueTask.FromResult<CareDispatchReservation?>(null);
        return ReadCurrentReservationAsync(scope, eventId, row, ct);
    }

    /// <summary>同輪重新核驗原事件、現任角色及唯一 LINE 綁定；缺權威時不產生派送綁定。</summary>
    /// <param name="reservation">上一階段權威讀回的原事件與原路由快照。</param>
    /// <param name="ct">原 F4 取消訊號。</param>
    /// <returns>原路由與現任角色、Channel 和唯一 LINE 綁定均相符時的本次純值。</returns>
    public async ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reservation.Scope.OrganizationId != OrganizationId || reservation.Scope.ChurchId == Guid.Empty ||
            reservation.Intent.Id == Guid.Empty || reservation.Intent.TaskId == Guid.Empty ||
            reservation.Intent.Recipient.Scope != reservation.Scope ||
            reservation.Intent.Recipient.ContactId == Guid.Empty)
            throw new ArgumentException("關懷派送原事件缺少固定組織或正式收件範圍。", nameof(reservation));

        EnsureDependencies(nameof(ResolveCurrentAsync), ct);
        var row = ReadOutbox(reservation.Scope, reservation.Intent.Id, ct);
        if (row is null) return null;
        var current = await ReadCurrentReservationAsync(reservation.Scope, reservation.Intent.Id, row, ct)
            .ConfigureAwait(false);
        if (current is not { } fresh || fresh != reservation) return null;

        var channel = channels!.ResolveCurrent(new JobScope(GoodShepherd2Product.Name, OrganizationId,
            reservation.Scope.ChurchId), ct);
        ct.ThrowIfCancellationRequested();
        if (channel is not { } currentChannel || currentChannel.MessagingKey != reservation.ChannelKey ||
            liff is not { IsConfigured: true } options || options.LiffId != reservation.LiffId)
            return null;

        var lineUserId = GoodShepherd2SchedulingCrmLease.Execute(manager!, OrganizationId,
            service => ReadUniqueLineBinding(service, reservation.Scope, reservation.Intent.Recipient.ContactId, ct), ct);
        ct.ThrowIfCancellationRequested();
        if (lineUserId is null) return null;

        var task = await ReadAssignedTaskAsync(reservation.Scope, reservation.Intent.TaskId,
            reservation.Intent.Recipient, ct).ConfigureAwait(false);
        if (task is not { } assigned) return null;
        return new CareDispatchBinding(reservation.Scope, reservation.Intent.Id,
            reservation.Intent.Recipient.ContactId, currentChannel.MessagingKey, lineUserId,
            new CareNotificationAssignment(assigned, reservation.Intent.Recipient, options.LiffId));
    }

    /// <summary>重驗 Published schema 後，以唯一原雙鍵讀取 outbox，拒絕不完整、重複或路由衝突。</summary>
    private Entity? ReadOutbox(AttendanceScope scope, Guid eventId, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager!, OrganizationId, service =>
        {
            var blockers = D365CareTaskTransactions.ReadCoreSchemaReadiness(service).ToList();
            blockers.AddRange(D365CareSchemaCapability.ReadOutboxSchemaBlockers(service));
            ct.ThrowIfCancellationRequested();
            if (blockers.Count != 0)
                throw new D365CareDispatchAuthorityUnavailableException(nameof(ReadReservedAsync), blockers);
            ct.ThrowIfCancellationRequested();

            var query = new QueryExpression(D365CareTransactionCandidates.OutboxTable)
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_caretaskid", "new_eventid",
                    "new_recipientcontactid", "new_channelkey", "new_liffid", "new_level", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
            query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventId.ToString("D"));
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
                throw new InvalidOperationException("關懷派送原事件鍵讀回不唯一或不完整。");
            var row = rows.Entities.SingleOrDefault();
            if (row is null) return null;
            if (row.LogicalName != D365CareTransactionCandidates.OutboxTable ||
                row.Id != D365CareTransactionCandidates.CreateOutboxId(scope, eventId) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("new_eventid") != eventId.ToString("D") ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var church } ||
                church != scope.ChurchId ||
                row.GetAttributeValue<EntityReference>("new_caretaskid") is not
                    { LogicalName: D365CareTransactionCandidates.TaskTable, Id: var taskId } || taskId == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_recipientcontactid") is not
                    { LogicalName: "contact", Id: var recipientId } || recipientId == Guid.Empty ||
                row.GetAttributeValue<string>("new_channelkey") is not { Length: >= 1 and <= 20 } channelKey ||
                channelKey.Any(character => character is < '0' or > '9') ||
                row.GetAttributeValue<string>("new_liffid") is not { Length: >= 3 and <= 128 } liffId ||
                liffId.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')) ||
                row.GetAttributeValue<OptionSetValue>("new_level") is null)
                throw new InvalidOperationException("關懷派送原事件欄位與固定候選不符。");
            return row;
        }, ct);

    /// <summary>將事件投影成目前仍有效的原始收件路由；結案、改派或層級變更回空。</summary>
    private async ValueTask<CareDispatchReservation?> ReadCurrentReservationAsync(AttendanceScope scope, Guid eventId,
        Entity row, CancellationToken ct)
    {
        var taskId = row.GetAttributeValue<EntityReference>("new_caretaskid")!.Id;
        var recipientId = row.GetAttributeValue<EntityReference>("new_recipientcontactid")!.Id;
        var level = CareDeliveryLevel.Decode(row.GetAttributeValue<OptionSetValue>("new_level")!.Value);
        var role = RoleFor(level);
        var tasks = await operations!.ReadAssignedAsync(new LiffActor(recipientId, scope.ChurchId,
            Array.Empty<string>()), 200, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (tasks is null) return null;
        var matches = tasks.Where(task => task.Id == taskId).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed ||
            matches[0].Level != level || matches[0].AssigneeContactId != recipientId || matches[0].GroupId == Guid.Empty)
            return null;
        var worker = new CareWorker(scope, matches[0].GroupId, recipientId, role);
        return new CareDispatchReservation(scope, new CareDeliveryIntent(eventId, taskId, level, worker),
            row.GetAttributeValue<string>("new_channelkey")!, row.GetAttributeValue<string>("new_liffid")!);
    }

    /// <summary>重新讀取同一任務與 F8 指派，確認小組、角色、層級及未結案狀態未變。</summary>
    private async ValueTask<CareTaskSnapshot?> ReadAssignedTaskAsync(AttendanceScope scope, Guid taskId,
        CareWorker recipient, CancellationToken ct)
    {
        var tasks = await operations!.ReadAssignedAsync(new LiffActor(recipient.ContactId, scope.ChurchId,
            Array.Empty<string>()), 200, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (tasks is null) return null;
        var matches = tasks.Where(task => task.Id == taskId).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].GroupId != recipient.GroupId ||
            matches[0].AssigneeContactId != recipient.ContactId || matches[0].Level != LevelFor(recipient.Role) ||
            matches[0].Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
            return null;
        return matches[0];
    }

    /// <summary>Contact 必須仍啟用、屬原教會且為該教會唯一有效 LINE 綁定。</summary>
    private static string? ReadUniqueLineBinding(IOrganizationService service, AttendanceScope scope, Guid contactId,
        CancellationToken ct)
    {
        var contact = service.Retrieve("contact", contactId,
            new ColumnSet("parentcustomerid", "new_lineid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact", Id: var id } || id != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: "account", Id: var church } || church != scope.ChurchId ||
            contact.GetAttributeValue<string>("new_lineid") is not { } lineUserId || !IsLineUserId(lineUserId))
            return null;

        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("contactid", "parentcustomerid", "new_lineid", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, lineUserId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return rows is { MoreRecords: false, Entities.Count: 1 } && rows.Entities[0].Id == contactId
            ? lineUserId : null;
    }

    /// <summary>LINE userId 必須為固定 U 前綴及 32 個小寫十六進位字元，拒絕非 ASCII 或不完整主體。</summary>
    private static bool IsLineUserId(string value)
    {
        if (value.Length != 33 || value[0] != 'U') return false;
        foreach (var character in value.AsSpan(1))
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    /// <summary>由事件封閉層級映射收件角色，未知值不回退為其他角色。</summary>
    private static CareWorkerRole RoleFor(CareEscalationLevel level) => level switch
    {
        CareEscalationLevel.Group => CareWorkerRole.GroupLeader,
        CareEscalationLevel.Area => CareWorkerRole.AreaLeader,
        CareEscalationLevel.Pastor => CareWorkerRole.Pastor,
        _ => throw new InvalidOperationException("關懷派送原層級無效。")
    };

    /// <summary>依正式角色反推該事件層級，拒絕未支援角色。</summary>
    private static CareEscalationLevel LevelFor(CareWorkerRole role) => role switch
    {
        CareWorkerRole.GroupLeader => CareEscalationLevel.Group,
        CareWorkerRole.AreaLeader => CareEscalationLevel.Area,
        CareWorkerRole.Pastor => CareEscalationLevel.Pastor,
        _ => throw new InvalidOperationException("關懷收件角色無效。")
    };

    /// <summary>讀取任何業務列前確認 schema gate 與 Host 所有權威來源齊備。</summary>
    private void EnsureDependencies(string operation, CancellationToken ct)
    {
        ThrowIfUnavailable(operation, ct);
        if (manager is null || operations is null || channels is null || liff is not { IsConfigured: true })
            throw new D365CareDispatchAuthorityUnavailableException(operation, AuthorityBlockers);
    }

    /// <summary>檢查唯讀發布 schema gate，結構未就緒時合併固定 Host 權威缺件。</summary>
    private void ThrowIfUnavailable(string operation, CancellationToken ct)
    {
        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        if (!readiness.SchemaReady)
            throw new D365CareDispatchAuthorityUnavailableException(operation,
                readiness.Blockers.Concat(AuthorityBlockers).Distinct(StringComparer.Ordinal));
    }

    /// <summary>拒絕空識別、錯組織或無效教會的原事件查詢。</summary>
    private void ValidateScope(AttendanceScope scope, Guid eventId)
    {
        if (scope.OrganizationId != OrganizationId || scope.ChurchId == Guid.Empty || eventId == Guid.Empty)
            throw new ArgumentException("關懷派送範圍或原事件識別無效。", nameof(scope));
    }

    /// <summary>建立固定 deployment 的共用發布結構 gate，不捕捉呼叫者身分或資料列狀態。</summary>
    private static Func<CancellationToken, CareSchemaReadiness> CreateCapabilityReader(
        IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        var organizationId = ValidateDeployment(deployment);
        return ct => D365CareSchemaCapability.ReadForDispatch(manager, organizationId, ct);
    }

    /// <summary>只允許固定產品與 goodshepherd20 組織設定。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name ||
            value.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("Care dispatch adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>Care dispatch 未能確認原事件或現行授權時的固定 fail-closed 結果。</summary>
/// <param name="operation">固定的 authority 介面操作名稱。</param>
/// <param name="blockers">結構差異與權威 owner 缺件，不包含資料列識別或 LINE 帳號。</param>
internal sealed class D365CareDispatchAuthorityUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"Care dispatch {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>供離線驗收使用的固定操作名稱。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含事件內容、收件者或 SDK 例外本文的不可變阻斷摘要。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
