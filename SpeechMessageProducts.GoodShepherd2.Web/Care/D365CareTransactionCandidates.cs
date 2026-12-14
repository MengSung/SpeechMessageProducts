/*
檔案整體說明
原派送意圖核對使用正式 Choice 編碼，避免錯將任務整數當成同一層級的有效回執。
目的與定位：G2-3 關懷任務之【暫定】原子交易候選組裝器，將 CareTask、CareLog、授權 fencing 與 F4 durable outbox
按單一 Dataverse ExecuteTransactionRequest 排列，供離線測試及日後核定後的資料 owner 重用。
主要功能與流程：新任務候選先放入 Contact 原小組、現任小組長與關懷功能權限的 RowVersion fencing，接續建立具正式業務鍵與
原小組快照的 CareTask，再建立沿原 Delivery EventId 去重的 outbox。結果候選先 fencing，接續對 CareTask 做
IfRowVersionMatches CAS，最後以同一 OperationId／穩定 CareLog 主鍵建立封閉結果碼稽核列。重播分類只比較同一操作鍵及
固定欄值，完全相同回 AlreadyApplied，內容不同回衝突；未知交易結果須由呼叫端取得新 lease 依原操作鍵唯讀查回。
使用邊界與維護：原小組與操作鍵已由 CR-B-015／012 讀回，`new_caredeliveryoutbox` 及 fence 實體／欄位仍為暫定提案，
本檔不讀 metadata、不借 SDK、不執行交易、不註冊 DI／F4，也不表示候選已發布。只有 authority owner 證明讀取與撤權都更新
同一 fence row，且新鮮 Published metadata 逐欄相符後，才可由獨立正式 owner 呼叫。每次候選只持有本次 request 的純值 Entity，
沒有快取、背景 task、租約或使用者狀態；候選在組裝完成後由單次呼叫擁有者釋放。合成測試以 fault injection 證明交易順序、
RowVersion CAS、原操作重播及 fence/outbox 失敗原子回滾，不代表 D365 transaction 行為或已發布 schema 實機驗收。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>每個不可互相替代的關懷授權邊界都需以權威 owner 讀取並在同一交易做 CAS fencing。</summary>
internal enum D365CareFenceKind
{
    /// <summary>任務對象目前仍屬原牧養節點及教會。</summary>
    ContactPastoralGroup,
    /// <summary>G2-2 本次週快照的版本仍與偵測來源相同。</summary>
    WeeklySnapshotVersion,
    /// <summary>初始小組長仍為同小組有效帶領者。</summary>
    GroupLeaderAssignment,
    /// <summary>目前 LIFF actor 仍綁定原 Channel 與 Contact。</summary>
    ActorChannelBinding,
    /// <summary>提交者仍有同教會關懷功能權限。</summary>
    CareFeaturePermission
}

/// <summary>由未來正式 authority reader 在同一 SDK service 讀回的 fence 更新候選；Kind 標籤本身不是授權證明。</summary>
/// <param name="Kind">本次 fence 所保護的獨立邊界。</param>
/// <param name="Request">具正式列 ID、原 RowVersion 及 fence epoch 的條件更新請求。</param>
internal sealed record D365CareAuthorityFence(D365CareFenceKind Kind, UpdateRequest Request);

/// <summary>新建關懷任務及其初次 F4 投遞所需的未核定純值路由候選。</summary>
/// <param name="Command">Core 產生的正式任務與唯一 Delivery 意圖。</param>
/// <param name="OriginalPastoralNodeId">建立時讀回並固定保存的牧養節點候選。</param>
/// <param name="ChannelKey">與原 Delivery 同交易保存的核定測試 Channel。</param>
/// <param name="LiffId">與原 Delivery 同交易保存的 LIFF app 識別。</param>
/// <param name="WeeklySnapshotVersion">G2-2 未核定的 `new_version` String(19)，固定寬度零補齊數字。</param>
internal sealed record D365CareCreateCandidate(CareTaskCreate Command, Guid OriginalPastoralNodeId,
    string ChannelKey, string LiffId, string WeeklySnapshotVersion);

/// <summary>以單一 OperationId 連結結果請求、CareLog 穩定 ID 及唯一鍵欄位的未核定候選。</summary>
/// <param name="Command">Core 已驗證的封閉結果碼及原任務 RowVersion。</param>
/// <param name="OperationId">由伺服器產生並於未知結果重查時沿用的原操作鍵。</param>
internal sealed record D365CareResultCandidate(CareResultWrite Command, Guid OperationId);

/// <summary>封閉的原操作重播分類，不將相同 ID 的不同內容當作既有成功。</summary>
internal enum D365CareReplayClassification
{
    /// <summary>原 OperationId 及所有核定欄值完全相同。</summary>
    AlreadyApplied,
    /// <summary>原 OperationId 已存在，但欄值不一致，須停止並診斷資料衝突。</summary>
    Conflict
}

/// <summary>未核定的關懷 transaction request 組裝器；只產生候選，不具資料庫或 D365 執行能力。</summary>
internal static class D365CareTransactionCandidates
{
    internal const string TaskTable = "new_caretask";
    internal const string CareLogTable = "new_carelog";
    internal const string OutboxTable = "new_caredeliveryoutbox";
    internal const string FenceTable = "new_gs2careauthorityfence";

    private static readonly D365CareFenceKind[] CreateFences =
    [D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.GroupLeaderAssignment, D365CareFenceKind.CareFeaturePermission, D365CareFenceKind.WeeklySnapshotVersion];
    private static readonly D365CareFenceKind[] ResultFences =
    [D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.ActorChannelBinding, D365CareFenceKind.CareFeaturePermission];

    /// <summary>組裝 fencing、CareTask Create 與同交易 F4 outbox Create 的唯一交易候選。</summary>
    /// <param name="candidate">任務、建案時原小組及原通知路由純值。</param>
    /// <param name="fences">由 authority reader 取得的完整 fencing request 集合。</param>
    /// <param name="taskCreate">含 CareTask 正式 ID 及 proposed 原小組 Lookup 的 Create。</param>
    /// <param name="outboxCreate">以原 EventId 為唯一鍵的 durable dispatch outbox Create。</param>
    /// <returns>同一 ExecuteTransactionRequest，順序為所有 fence、task Create、outbox Create。</returns>
    internal static ExecuteTransactionRequest BuildCreate(D365CareCreateCandidate candidate,
        IReadOnlyList<D365CareAuthorityFence> fences, CreateRequest taskCreate, CreateRequest outboxCreate)
    {
        ValidateCreateCandidate(candidate);
        var requests = ValidateFences(fences, CreateFences, candidate.Command.Key.Scope.ChurchId, candidate.WeeklySnapshotVersion);
        ValidateTaskCreate(candidate, taskCreate);
        ValidateOutbox(candidate, outboxCreate);
        requests.Add(taskCreate);
        requests.Add(outboxCreate);
        return Transaction(requests);
    }

    /// <summary>組裝 fencing、任務 RowVersion CAS 與原 OperationId CareLog Create 的原子結果交易。</summary>
    /// <param name="candidate">正式結果純值及穩定重播鍵。</param>
    /// <param name="fences">提交時重新讀取的同教會原小組、actor Channel 與功能權限 fences。</param>
    /// <param name="taskUpdate">帶原版次且只改封閉結果欄的 CareTask Update。</param>
    /// <param name="careLogCreate">OperationId Active alternate key 對應的稽核 Create。</param>
    /// <returns>單一 ExecuteTransactionRequest；任一 fence、CAS 或 log 衝突皆須整筆回滾。</returns>
    internal static ExecuteTransactionRequest BuildRecordResult(D365CareResultCandidate candidate,
        IReadOnlyList<D365CareAuthorityFence> fences, UpdateRequest taskUpdate, CreateRequest careLogCreate)
    {
        ValidateResultCandidate(candidate);
        var requests = ValidateFences(fences, ResultFences, candidate.Command.Expected.Key.Scope.ChurchId);
        ValidateTaskUpdate(candidate, taskUpdate);
        ValidateCareLog(candidate, careLogCreate);
        requests.Add(taskUpdate);
        requests.Add(careLogCreate);
        return Transaction(requests);
    }

    /// <summary>由正式範圍與原 EventId 產生穩定 F4 outbox 主鍵，重試不得產生新通知事件。</summary>
    internal static Guid CreateOutboxId(AttendanceScope scope, Guid eventId) =>
        DeterministicGuid.Create("Gs2.Care.Outbox.v1", scope.OrganizationId, scope.ChurchId, eventId);

    /// <summary>分類以原 OperationId 讀回的 CareLog；未知內容或重複唯一鍵不會被當成成功重播。</summary>
    internal static D365CareReplayClassification ClassifyReplay(D365CareResultCandidate candidate, Entity? existing)
    {
        ValidateResultCandidate(candidate);
        if (existing is not { LogicalName: CareLogTable, Id: var id } ||
            id != CreateCareLogId(candidate.Command.Expected.Id, candidate.OperationId) ||
            existing.GetAttributeValue<string>("new_operationid") != candidate.OperationId.ToString("D") ||
            existing.GetAttributeValue<EntityReference>("new_caretaskid") is not
                { LogicalName: TaskTable, Id: var taskId } || taskId != candidate.Command.Expected.Id ||
            existing.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenantId } || tenantId != candidate.Command.Expected.Key.Scope.ChurchId ||
            existing.GetAttributeValue<EntityReference>("new_actorcontactid") is not
                { LogicalName: "contact", Id: var actorId } || actorId != candidate.Command.Actor.ContactId ||
            existing.GetAttributeValue<OptionSetValue>("new_resultcode")?.Value != (int)candidate.Command.Code ||
            existing.GetAttributeValue<string>("new_name") != CareLogName(candidate.Command) ||
            existing.GetAttributeValue<DateTime?>("new_loggedon") is not { } recorded || recorded == default)
            return D365CareReplayClassification.Conflict;
        return D365CareReplayClassification.AlreadyApplied;
    }

    /// <summary>
    /// 【暫定】原操作與日誌主鍵維持獨立。以系統名稱保存原版次及結案意圖，避免以重試時鐘或後續任務狀態推算原決定。
    /// 舊列缺少這兩項時須另行對帳，不可聲稱相同重送。名稱只含固定格式識別與旗標，長度低於已發布上限一百。
    /// </summary>
    internal static string CareLogName(CareResultWrite command) =>
        FormattableString.Invariant($"Gs2Care:v1:{command.LogId:D}:{command.Expected.Version:D19}:{(command.Close ? 1 : 0)}");

    /// <summary>由任務正式 ID 與原 OperationId 產生固定 CareLog 主鍵，避免重試建立新稽核列。</summary>
    internal static Guid CreateCareLogId(Guid taskId, Guid operationId) =>
        DeterministicGuid.Create("Gs2.Care.Log.v1", taskId, operationId);

    /// <summary>驗證原任務小組、固定組織、七日期限及首層投遞純值。</summary>
    private static void ValidateCreateCandidate(D365CareCreateCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var command = candidate.Command;
        var key = command.Key;
        if (key.Scope.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization ||
            key.Scope.ChurchId == Guid.Empty || key.ContactId == Guid.Empty || key.Reason is < CareTaskReason.ConsecutiveAbsences or > CareTaskReason.NewVisitorDidNotReturn ||
            candidate.OriginalPastoralNodeId == Guid.Empty || !ValidWeeklySnapshotVersion(candidate.WeeklySnapshotVersion) || command.OpenedAtUtc.Offset != TimeSpan.Zero ||
            command.DueAtUtc != command.OpenedAtUtc.AddDays(7) || command.Delivery.TaskId != key.GetTaskId() ||
            command.Delivery.Id == Guid.Empty || command.Delivery.Level != CareEscalationLevel.Group ||
            command.Delivery.Recipient.Scope != key.Scope || command.Delivery.Recipient.GroupId == Guid.Empty ||
            command.Delivery.Recipient.ContactId == Guid.Empty || command.Delivery.Recipient.ContactId == key.ContactId ||
            command.Delivery.Recipient.Role != CareWorkerRole.GroupLeader || !ValidChannel(candidate.ChannelKey) || !ValidLiff(candidate.LiffId))
            throw InvalidCandidate();
    }

    /// <summary>結果候選必須把 OperationId、任務 ID、操作者及 UTC 時間固定在同一重播意圖。</summary>
    private static void ValidateResultCandidate(D365CareResultCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var command = candidate.Command;
        ValidateExpected(command.Expected);
        if (candidate.OperationId == Guid.Empty || candidate.OperationId != command.OperationId ||
            command.LogId != CreateCareLogId(command.Expected.Id, candidate.OperationId) ||
            command.Expected.Key.Scope.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization ||
            command.Actor.Scope != command.Expected.Key.Scope || command.Actor.GroupId != command.Expected.GroupId ||
            command.Actor.ContactId != command.Expected.AssigneeContactId || command.Actor.ContactId == Guid.Empty ||
            command.Actor.ContactId == command.Expected.Key.ContactId || command.Actor.Role != ExpectedRole(command.Expected.Level) ||
            command.Code is < CareResultCode.Contacted or > CareResultCode.Other || command.NowUtc.Offset != TimeSpan.Zero)
            throw InvalidCandidate();
    }

    /// <summary>要求每種撤權邊界恰一筆、資料列不同且 RowVersion 具體的 proposed fence 更新。</summary>
    private static List<OrganizationRequest> ValidateFences(IReadOnlyList<D365CareAuthorityFence> fences,
        D365CareFenceKind[] required, Guid churchId, string? weeklySnapshotVersion = null)
    {
        if (fences is null || fences.Count != required.Length)
            throw InvalidCandidate();
        if (fences.Any(fence => fence is null) ||
            fences.Select(fence => fence.Kind).Distinct().Count() != required.Length ||
            required.Any(kind => !fences.Any(fence => fence.Kind == kind)))
            throw InvalidCandidate();

        var ordered = fences.OrderBy(fence => fence.Kind).ToArray();
        foreach (var fence in ordered)
            ValidateFence(fence, churchId, weeklySnapshotVersion);
        var identities = ordered.Select(fence => (fence.Request.Target.LogicalName, fence.Request.Target.Id));
        if (identities.Distinct().Count() != ordered.Length)
            throw InvalidCandidate();
        return ordered.Select(fence => (OrganizationRequest)fence.Request).ToList();
    }

    /// <summary>每筆授權條件更新均須屬於原任務教會，並沿用權威讀取時的版本，避免異教會授權混入同一交易。</summary>
    private static void ValidateFence(D365CareAuthorityFence fence, Guid churchId, string? weeklySnapshotVersion)
    {
        var request = fence.Request;
        if (request?.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
            request.Target is not { LogicalName: FenceTable, Id: var id, RowVersion.Length: > 0 } target ||
            id == Guid.Empty || target.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenant } || tenant == Guid.Empty || tenant != churchId ||
            !target.Attributes.TryGetValue("new_fenceepoch", out var rawFenceEpoch) ||
            rawFenceEpoch is not string fenceEpoch || !TryReadPositiveD19(fenceEpoch, out _) ||
            target.GetAttributeValue<DateTime?>("new_lastvalidatedon") is null ||
            fence.Kind == D365CareFenceKind.WeeklySnapshotVersion &&
                target.GetAttributeValue<string>("new_sourceversion") != weeklySnapshotVersion ||
            fence.Kind != D365CareFenceKind.WeeklySnapshotVersion && target.Contains("new_sourceversion"))
            throw InvalidCandidate();
    }

    /// <summary>正 Int64 fence epoch 必須使用 invariant 固定 D19 字串，與 Dataverse RowVersion 分離。</summary>
    private static bool TryReadPositiveD19(string value, out long parsed)
    {
        parsed = 0;
        return value is { Length: 19 } && value.All(character => character is >= '0' and <= '9') &&
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed > 0;
    }

    /// <summary>任務建立核對穩定識別、原小組與已發布的整數層級，缺值不得視為小組層級零。</summary>
    private static void ValidateTaskCreate(D365CareCreateCandidate candidate, CreateRequest request)
    {
        var command = candidate.Command;
        var row = request?.Target;
        if (row is not { LogicalName: TaskTable, Id: var id } || id != command.Key.GetTaskId() ||
            row.GetAttributeValue<string>("new_name") != command.Key.GetTaskId().ToString("D") ||
            !MatchesLookup(row, "new_tenantid", "account", command.Key.Scope.ChurchId) ||
            !MatchesLookup(row, "new_contactid", "contact", command.Key.ContactId) ||
            !MatchesLookup(row, "new_assigneecontactid", "contact", command.Delivery.Recipient.ContactId) ||
            !MatchesLookup(row, "new_originalgroupid", "new_pastoralnode", candidate.OriginalPastoralNodeId) ||
            row.GetAttributeValue<OptionSetValue>("new_reason")?.Value != (int)command.Key.Reason ||
            row.GetAttributeValue<string>("new_triggerweek") != command.Key.GetStorageWeek() ||
            row.GetAttributeValue<DateTime?>("new_dueon") != command.DueAtUtc.UtcDateTime ||
            row.GetAttributeValue<OptionSetValue>("new_taskstatus")?.Value != (int)CareTaskStatus.Pending ||
            !row.Attributes.TryGetValue("new_escalationlevel", out var level) ||
            level is not int escalation || escalation != (int)CareEscalationLevel.Group)
            throw InvalidCandidate();
    }

    /// <summary>結果只允許更新原任務版次的結果與狀態，避免用新版本覆寫並行決定。</summary>
    private static void ValidateTaskUpdate(D365CareResultCandidate candidate, UpdateRequest request)
    {
        var expected = candidate.Command.Expected;
        var target = request?.Target;
        var expectedStatus = candidate.Command.Close ? CareTaskStatus.Closed : CareTaskStatus.InProgress;
        if (request?.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
            target is not { LogicalName: TaskTable, Id: var id, RowVersion.Length: > 0 } || id != expected.Id ||
            target.RowVersion != expected.Version.ToString(CultureInfo.InvariantCulture) ||
            target.GetAttributeValue<OptionSetValue>("new_resultcode")?.Value != (int)candidate.Command.Code ||
            target.GetAttributeValue<OptionSetValue>("new_taskstatus") is not { Value: var status } ||
            status != (int)expectedStatus)
            throw InvalidCandidate();
        if (target.Attributes.Keys.Any(field => field is not ("new_resultcode" or "new_taskstatus")))
            throw InvalidCandidate();
    }

    /// <summary>CareLog uses one canonical operation ID and stable task-operation primary ID for idempotency.</summary>
    private static void ValidateCareLog(D365CareResultCandidate candidate, CreateRequest request)
    {
        var command = candidate.Command;
        var row = request?.Target;
        var expectedLogId = CreateCareLogId(command.Expected.Id, candidate.OperationId);
        if (row is not { LogicalName: CareLogTable, Id: var id } || id != expectedLogId ||
            candidate.Command.LogId != expectedLogId || row.GetAttributeValue<string>("new_name") != CareLogName(command) ||
            !MatchesLookup(row, "new_tenantid", "account", command.Expected.Key.Scope.ChurchId) ||
            !MatchesLookup(row, "new_caretaskid", TaskTable, command.Expected.Id) ||
            !MatchesLookup(row, "new_actorcontactid", "contact", command.Actor.ContactId) ||
            row.GetAttributeValue<string>("new_operationid") != candidate.OperationId.ToString("D") ||
            row.GetAttributeValue<OptionSetValue>("new_resultcode")?.Value != (int)command.Code ||
            row.GetAttributeValue<DateTime?>("new_loggedon") != command.NowUtc.UtcDateTime)
            throw InvalidCandidate();
    }

    /// <summary>Outbox payload binds original event, task, recipient and fixed route; it has no user-authored content.</summary>
    private static void ValidateOutbox(D365CareCreateCandidate candidate, CreateRequest request)
    {
        var command = candidate.Command;
        var row = request?.Target;
        if (row is not { LogicalName: OutboxTable, Id: var id } || id != CreateOutboxId(command.Key.Scope, command.Delivery.Id) ||
            row.GetAttributeValue<string>("new_name") != $"Gs2CareDelivery:{command.Delivery.Id:N}" ||
            row.GetAttributeValue<string>("new_eventid") != command.Delivery.Id.ToString("D") ||
            !MatchesLookup(row, "new_tenantid", "account", command.Key.Scope.ChurchId) ||
            !MatchesLookup(row, "new_caretaskid", TaskTable, command.Delivery.TaskId) ||
            !MatchesLookup(row, "new_recipientcontactid", "contact", command.Delivery.Recipient.ContactId) ||
            row.GetAttributeValue<string>("new_channelkey") != candidate.ChannelKey ||
            row.GetAttributeValue<string>("new_liffid") != candidate.LiffId ||
            row.GetAttributeValue<OptionSetValue>("new_level")?.Value != CareDeliveryLevel.Encode(command.Delivery.Level))
            throw InvalidCandidate();
    }

    /// <summary>驗證 Core 快照外部可見的正式身份、期限及狀態不變條件。</summary>
    private static void ValidateExpected(CareTaskSnapshot expected)
    {
        var open = expected.Status is CareTaskStatus.Pending or CareTaskStatus.InProgress or CareTaskStatus.Escalated;
        if (expected.Id == Guid.Empty || expected.Id != expected.Key.GetTaskId() || expected.GroupId == Guid.Empty ||
            expected.AssigneeContactId == Guid.Empty || expected.AssigneeContactId == expected.Key.ContactId || expected.Version <= 0 ||
            expected.OpenedAtUtc == default || expected.Status is < CareTaskStatus.Pending or > CareTaskStatus.AutoClosed ||
            expected.Level is < CareEscalationLevel.Group or > CareEscalationLevel.Pastor ||
            open && expected.Level != CareEscalationLevel.Pastor && (!expected.DueAtUtc.HasValue || expected.DueAtUtc <= expected.OpenedAtUtc) ||
            expected.Level == CareEscalationLevel.Pastor && expected.DueAtUtc.HasValue)
            throw InvalidCandidate();
    }

    /// <summary>從有效原任務層級推導受指派角色，不以呼叫者提供的任何值選擇角色。</summary>
    private static CareWorkerRole ExpectedRole(CareEscalationLevel level) => level switch
    {
        CareEscalationLevel.Group => CareWorkerRole.GroupLeader,
        CareEscalationLevel.Area => CareWorkerRole.AreaLeader,
        CareEscalationLevel.Pastor => CareWorkerRole.Pastor,
        _ => throw InvalidCandidate()
    };

    /// <summary>組成 SDK ExecuteTransactionRequest；此候選不會呼叫 Execute。</summary>
    private static ExecuteTransactionRequest Transaction(IReadOnlyList<OrganizationRequest> requests)
    {
        var collection = new OrganizationRequestCollection();
        foreach (var request in requests)
            collection.Add(request);
        return new ExecuteTransactionRequest { Requests = collection, ReturnResponses = false };
    }

    /// <summary>比對 Lookup 的 logical name 及正式主鍵，防止不同目標表的同 GUID 混淆。</summary>
    private static bool MatchesLookup(Entity row, string field, string logicalName, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var actualName, Id: var actualId } &&
        actualName == logicalName && actualId == id;

    /// <summary>只接受正 Int64 的 19 位零補齊 G2-2 proposed snapshot version。</summary>
    private static bool ValidWeeklySnapshotVersion(string value) =>
        value is { Length: 19 } && value.All(character => character is >= '0' and <= '9') &&
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0 &&
        version.ToString("D19", CultureInfo.InvariantCulture) == value;

    /// <summary>限制 Channel 為固定數字識別，且不把 request 內容變成外部路由。</summary>
    private static bool ValidChannel(string? value) =>
        value is { Length: >= 1 and <= 20 } && value.All(character => character is >= '0' and <= '9');

    /// <summary>LIFF 識別只允許固定不透明字元集，不接受 URL 或 query 內容。</summary>
    private static bool ValidLiff(string? value) =>
        value is { Length: >= 3 and <= 128 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    /// <summary>固定錯誤不回顯教會、Contact、Channel、任務或交易資料列。</summary>
    private static InvalidOperationException InvalidCandidate() =>
        new("G2-3 暫定 Care 原子交易候選或 authority fencing 不完整。");
}
