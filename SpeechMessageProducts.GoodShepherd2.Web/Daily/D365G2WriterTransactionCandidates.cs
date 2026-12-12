/*
檔案整體說明
目的與定位：G2-1 Prayer 與小組代登的【暫定】Dataverse 原子交易候選組裝器，供離線 adapter 與交易形狀測試使用。
主要功能與流程：只接受同一固定組織範圍的資料列候選及帶原 RowVersion 的權威 fencing Update，
依序將授權 fencing、業務 CAS／Create、稽核 Create 組成單一 ExecuteTransactionRequest。
Prayer 候選使用 CR-B-014 暫定 Submission OperationId 唯一列及 Contact Window CAS 列；
代登候選沿用 AttendanceWeeklyStore 的週列候選並要求 Channel、F6 Contact、角色、F8、目標 Contact／小組 fencing。
使用邊界與維護：此檔不連線、不讀取 metadata、不取得 lease、不執行交易，也沒有 Host 註冊；
目前 goodshepherd20 尚無 Prayer 兩表已發布結構，代登需由 writer 重驗十筆授權與稽核欄鍵後執行。
候選與 fencing 請求僅由呼叫端在一次操作內持有；呼叫端須先確認 fresh published schema 及同組織 owner，
交易結果未知只能另取新 lease 依原 OperationId／週鍵唯讀查回，禁止盲目重送。測試以合成 SDK request
驗交易順序、RowVersion 條件、穩定鍵及缺陷 fail-closed，不宣稱實機或 schema 核准。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using System.Globalization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>目前未核定的 Prayer 提交表及十分鐘 Contact Window 所需之純值候選。</summary>
/// <param name="Scope">固定 goodshepherd20 組織與已授權教會。</param>
/// <param name="ContactId">本次伺服器驗證的正式 Contact。</param>
/// <param name="Origin">Webhook 或 F6 LIFF 原操作來源。</param>
/// <param name="Body">有界代禱正文，只在本次交易請求生命週期內使用。</param>
/// <param name="SubmittedAtUtc">單一伺服器 UTC 時鐘快照。</param>
/// <param name="Generation">本次 Window 正 Int64 業務世代；初建必為 1，更新必為前一世代加一，wire value 為 String(19) 零補位十進位字串。</param>
/// <param name="PreviousGeneration">既有 Window 的正業務世代；null 僅代表唯一首筆建立，更新時不得超過 Int64 上限。</param>
internal sealed record D365PrayerTransactionValue(AttendanceScope Scope, Guid ContactId,
    PrayerSubmissionOrigin Origin, string Body, DateTimeOffset SubmittedAtUtc, long Generation,
    long? PreviousGeneration = null);

/// <summary>具型別標記的代登 fencing 候選；標記及 CAS 外形不證明資料來源或授權有效。</summary>
internal sealed record D365ProxyAuthorityFence(D365ProxyFenceKind Kind, UpdateRequest Request);

/// <summary>暫定代登交易所需的十個可撤權邊界。</summary>
internal enum D365ProxyFenceKind
{
    /// <summary>原 LIFF Channel 與目前 F6 actor 綁定。</summary>
    ChannelActorBinding,
    /// <summary>目前 actor 有效的小組長角色指派。</summary>
    GroupLeaderAssignment,
    /// <summary>同教會代登功能 F8 權限。</summary>
    ProxyFeaturePermission,
    /// <summary>目標 Contact 仍屬同教會且有效。</summary>
    MemberContactBinding,
    /// <summary>目標小組仍屬同教會且有效。</summary>
    PastoralGroupBinding,
    /// <summary>教會仍為啟用中的指定測試租戶及原配發。</summary>
    Tenant,
    /// <summary>名額仍連結原教會及原通道。</summary>
    ChannelSlot,
    /// <summary>部署的訊息通道仍限原產品。</summary>
    Channel,
    /// <summary>角色本身仍具小組長代碼及啟用狀態。</summary>
    LeaderRole,
    /// <summary>通訊群組連結的牧養節點仍啟用且同教會。</summary>
    PastoralNode
}

/// <summary>Prayer 提交時由正式 Host 取得 fence 所需的最小原始範圍，不包含正文或 mutable state。</summary>
internal sealed record D365PrayerAuthorityContext(AttendanceScope Scope, Guid ContactId,
    PrayerSubmissionOrigin Origin);

/// <summary>Prayer 提交時由正式 Host 交付的 F6／Channel fencing 候選。</summary>
internal sealed record D365PrayerAuthorityFence(D365PrayerFenceKind Kind, UpdateRequest Request);

/// <summary>組成代登候選時必須一併交給權威讀取器的伺服器操作上下文。</summary>
internal sealed record D365ProxyAuthorityContext(string ChannelId, Guid LeaderContactId, Guid GroupId,
    AttendanceRecord Attendance);

/// <summary>
/// 【暫定】Prayer 權威讀取器介面。正式 Host 必須以傳入的同一 Dataverse service 讀取當前 subject／Channel，
/// 逐項確認原事件來源仍綁定本次 Contact，並只回傳能在同一交易 CAS 的權威列；由測試站代登讀取器實作。
/// </summary>
internal interface ID365PrayerSubmissionAuthorityFenceReader
{
    /// <summary>在同組織借入 lease 內重新核對當前 subject 與 Channel；取消後不得回傳候選。</summary>
    IReadOnlyList<D365PrayerAuthorityFence> ReadFences(IOrganizationService service,
        D365PrayerAuthorityContext context, CancellationToken cancellationToken);
}

/// <summary>
/// 【暫定】Proxy 權威讀取器介面。正式 Host 必須以同一 Dataverse service 重新讀取 F6／Channel、角色、F8、
/// 目標 Contact 與小組，且證明所回傳的 RowVersion CAS 真正阻止查詢後撤權；由測試站代登讀取器實作。
/// </summary>
internal interface ID365ProxyAttendanceAuthorityFenceReader
{
    /// <summary>同一 lease 內重新驗明完整代登範圍；缺列、歧義、取消或未授權均拒絕回傳候選。</summary>
    IReadOnlyList<D365ProxyAuthorityFence> ReadFences(IOrganizationService service,
        D365ProxyAuthorityContext context, CancellationToken cancellationToken);
}

/// <summary>Prayer 原子交易所需的提交時身分核對欄位。</summary>
internal enum D365PrayerFenceKind
{
    /// <summary>Webhook Channel／LINE 主體或 F6 LIFF actor 的當前綁定。</summary>
    CurrentSubjectBinding,
    /// <summary>提交用原 Channel 仍為本操作允許的固定來源。</summary>
    CurrentChannelBinding,
    /// <summary>原教會仍為核定測試租戶且配發未變。</summary>
    Tenant,
    /// <summary>名額仍雙向指向原教會和訊息通道。</summary>
    ChannelSlot
}

/// <summary>建立 Prayer 雙列交易候選；任何形狀不符均在 Execute 前拒絕。</summary>
internal static class D365G2WriterTransactionCandidates
{
    private const string PrayerSubmissionTable = "new_gs2prayersubmission";
    private const string PrayerWindowTable = "new_gs2prayerwindow";
    private const string AttendanceTable = "new_present_record";
    private const string ProxyAuditTable = "new_gs2proxyattendanceaudit";
    private const string AttendanceSource = "new_source";
    private const int ProxySourceValue = 100000001;
    private static readonly D365ProxyFenceKind[] RequiredProxyFences = Enum.GetValues<D365ProxyFenceKind>();

    /// <summary>在業務查詢前先驗證原事件與所有授權列，避免缺少任一授權仍得知既有出席。</summary>
    internal static void EnsureProxyAuthority(D365ProxyAuthorityContext context,
        IReadOnlyList<D365ProxyAuthorityFence> fences)
    {
        ValidateProxyRecord(context.Attendance);
        ValidateProxyContext(context);
        _ = ValidateProxyFences(fences);
    }

    /// <summary>在其他業務列讀取前先拒絕缺漏或無 CAS 的 Prayer fence 候選。</summary>
    internal static void EnsurePrayerAuthorityFences(IReadOnlyList<D365PrayerAuthorityFence> authorityFences)
    {
        _ = ValidatePrayerFences(authorityFences);
    }

    /// <summary>在其他業務列讀取前先拒絕缺漏或無 CAS 的 Prayer fence 候選。</summary>
    internal static void EnsurePrayerAuthorityFences(IReadOnlyList<D365PrayerAuthorityFence> authorityFences)
    {
        _ = ValidatePrayerFences(authorityFences);
    }

    /// <summary>
    /// 組裝 Prayer Window CAS/Create 與 OperationId Submission Create 的單一候選交易。
    /// 本方法只檢查暫定 request 外形，不會證明 fence 來源／欄值有效，也不會讀 Published metadata 或執行 SDK。
    /// </summary>
    internal static ExecuteTransactionRequest BuildPrayer(
        D365PrayerTransactionValue value,
        IReadOnlyList<D365PrayerAuthorityFence> authorityFences,
        CreateRequest submissionCreate,
        OrganizationRequest windowMutation)
    {
        ValidatePrayerValue(value);
        var fenceRequests = ValidatePrayerFences(authorityFences);
        ValidatePrayerSubmission(value, submissionCreate);
        ValidatePrayerWindow(value, windowMutation);

        var requests = new OrganizationRequest[fenceRequests.Count + 2];
        for (var index = 0; index < fenceRequests.Count; index++)
            requests[index] = fenceRequests[index];
        requests[fenceRequests.Count] = windowMutation;
        requests[fenceRequests.Count + 1] = submissionCreate;
        var transactionRequests = new OrganizationRequestCollection();
        foreach (var request in requests)
            transactionRequests.Add(request);
        return new ExecuteTransactionRequest { Requests = transactionRequests, ReturnResponses = false };
    }

    /// <summary>
    /// 組裝代登 fencing 候選、週列 Create／CAS 與 proposed audit Create。週列 Create 必須標記 Proxy source。
    /// 已存在的聚會週列不會建立重複交易，呼叫端需先由代登 writer 完成同輪拒絕／重送分類。
    /// 此方法不驗證 fence 標籤所述事實，交由代登讀取器依本次 F6 身分檢查。
    /// </summary>
    internal static ExecuteTransactionRequest BuildProxyAttendance(
        D365ProxyAuthorityContext context,
        IReadOnlyList<D365ProxyAuthorityFence> authorityFences,
        OrganizationRequest attendanceMutation,
        CreateRequest auditCreate, Guid? verifiedExistingRowId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var record = context.Attendance;
        ValidateProxyRecord(record);
        ValidateProxyContext(context);
        var fenceRequests = ValidateProxyFences(authorityFences);
        ValidateAttendanceMutation(record, attendanceMutation, verifiedExistingRowId);
        ValidateProxyAudit(auditCreate, context);

        var requests = new OrganizationRequest[fenceRequests.Count + 2];
        for (var index = 0; index < fenceRequests.Count; index++)
            requests[index] = fenceRequests[index];
        requests[fenceRequests.Count] = attendanceMutation;
        requests[fenceRequests.Count + 1] = auditCreate;
        var transactionRequests = new OrganizationRequestCollection();
        foreach (var request in requests)
            transactionRequests.Add(request);
        return new ExecuteTransactionRequest { Requests = transactionRequests, ReturnResponses = false };
    }

    /// <summary>以固定組織、正式來源及有界正文驗證 Prayer 操作純值。</summary>
    private static void ValidatePrayerValue(D365PrayerTransactionValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Scope.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            value.Scope.ChurchId == Guid.Empty ||
            value.ContactId == Guid.Empty || value.Origin is null || value.Body is not { Length: > 0 and <= 2000 } body ||
            string.IsNullOrWhiteSpace(body) || body.Any(char.IsControl) || value.Generation <= 0 ||
            value.SubmittedAtUtc == default || value.SubmittedAtUtc.Offset != TimeSpan.Zero ||
            !IsNextGeneration(value.PreviousGeneration, value.Generation))
            throw InvalidCandidate();
        value.Origin.Validate(value.Scope.OrganizationId);
    }

    /// <summary>初次 Window 固定從 1 開始；每次成功 CAS 只允許遞增一且拒絕溢位。</summary>
    private static bool IsNextGeneration(long? previousGeneration, long generation)
    {
        if (previousGeneration is null)
            return generation == 1;
        return previousGeneration > 0 && previousGeneration < long.MaxValue &&
            generation == previousGeneration.Value + 1;
    }

    /// <summary>要求原始主體與 Channel 都提供 CAS 外形候選；不證明列身分、欄位內容或讀取時間。</summary>
    private static List<OrganizationRequest> ValidatePrayerFences(IReadOnlyList<D365PrayerAuthorityFence> fences)
    {
        if (fences is null || fences.Count != 4 || fences.Any(fence => fence is null) ||
            fences.Select(fence => fence.Kind).Distinct().Count() != 4 ||
            fences.Any(fence => !Enum.IsDefined(fence.Kind)))
            throw InvalidCandidate();

        var ordered = fences.OrderBy(fence => fence.Kind).ToArray();
        foreach (var fence in ordered)
            ValidateFenceUpdate(fence.Request);
        EnsureDistinctFenceRows(ordered.Select(fence => fence.Request));
        return ordered.Select(fence => (OrganizationRequest)fence.Request).ToList();
    }

    /// <summary>要求每種撤權邊界都有 CAS 外形候選；不證明候選的列身分、內容或讀取時間。</summary>
    private static List<OrganizationRequest> ValidateProxyFences(IReadOnlyList<D365ProxyAuthorityFence> fences)
    {
        if (fences is null || fences.Count != RequiredProxyFences.Length || fences.Any(fence => fence is null) ||
            fences.Select(fence => fence.Kind).Distinct().Count() != RequiredProxyFences.Length ||
            RequiredProxyFences.Any(required => !fences.Any(fence => fence.Kind == required)))
            throw InvalidCandidate();

        var ordered = fences.OrderBy(fence => fence.Kind).ToArray();
        foreach (var fence in ordered)
            ValidateFenceUpdate(fence.Request);
        EnsureDistinctFenceRows(ordered.Select(fence => fence.Request));
        return ordered.Select(fence => (OrganizationRequest)fence.Request).ToList();
    }

    /// <summary>只接受持有非空正式資料列版本的條件更新，不接受無條件 Update。</summary>
    private static void ValidateFenceUpdate(UpdateRequest? request)
    {
        if (request?.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
            request.Target is not { Id: var id, RowVersion.Length: > 0 } target || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(target.LogicalName) || target.Attributes.Count == 0)
            throw InvalidCandidate();
    }

    /// <summary>一個交易不能用同一個主體列冒充多種獨立授權 fencing。</summary>
    private static void EnsureDistinctFenceRows(IEnumerable<UpdateRequest> requests)
    {
        var identities = requests.Select(request => (request.Target.LogicalName, request.Target.Id)).ToArray();
        if (identities.Distinct().Count() != identities.Length)
            throw InvalidCandidate();
    }

    /// <summary>Submission 的 OperationId、正文與完整教會／Contact 範圍必須和本次值一致。</summary>
    private static void ValidatePrayerSubmission(D365PrayerTransactionValue value, CreateRequest request)
    {
        var row = request?.Target;
        if (row is not { LogicalName: PrayerSubmissionTable } ||
            row.Id != Guid.Empty ||
            row.GetAttributeValue<string>("new_operationid") != value.Origin.OperationId.ToString("D") ||
            row.GetAttributeValue<string>("new_name") != $"Gs2PrayerSubmission:{value.Origin.OperationId:N}" ||
            row.GetAttributeValue<string>("new_body") != value.Body ||
            row.GetAttributeValue<DateTime?>("new_submittedon") != value.SubmittedAtUtc.UtcDateTime ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != value.Scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var contact } ||
            contact != value.ContactId ||
            row.GetAttributeValue<string>("new_channelid") != value.Origin.ChannelId)
            throw InvalidCandidate();
    }

    /// <summary>Window 只保存範圍與正世代；提交本文留在原事件表，避免 audit=true 窗口列重複保存敏感正文。</summary>
    private static void ValidatePrayerWindow(D365PrayerTransactionValue value, OrganizationRequest mutation)
    {
        Entity? row = mutation switch
        {
            CreateRequest { Target.LogicalName: PrayerWindowTable } create => create.Target,
            UpdateRequest { Target.LogicalName: PrayerWindowTable,
                ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches,
                Target.RowVersion.Length: > 0 } update => update.Target,
            _ => null
        };
        if (row is null ||
            (mutation is CreateRequest) != (value.PreviousGeneration is null) ||
            mutation is CreateRequest && row.Id != Guid.Empty ||
            row.GetAttributeValue<string>("new_name") != $"Gs2PrayerWindow:{value.Scope.ChurchId:N}:{value.ContactId:N}" ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != value.Scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var contact } ||
            contact != value.ContactId ||
            row.Attributes.Count != 4 ||
            !row.Attributes.TryGetValue("new_generation", out var generationValue) ||
            generationValue is not string generation ||
            generation != value.Generation.ToString("D19", CultureInfo.InvariantCulture))
            throw InvalidCandidate();
    }

    /// <summary>代登只能延用由 Core 計算的正式小組出席鍵及 UTC 時間。</summary>
    private static void ValidateProxyRecord(AttendanceRecord record)
    {
        if (record is null || record.Scope.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            record.Scope.ChurchId == Guid.Empty || record.ContactId == Guid.Empty || record.GroupId is not { } group ||
            group == Guid.Empty || record.Meeting != AttendanceMeeting.SmallGroup || record.Id == Guid.Empty ||
            record.RecordedAtUtc == default || record.RecordedAtUtc.Offset != TimeSpan.Zero ||
            record.LocalSunday.Kind != DateTimeKind.Unspecified || record.LocalSunday.TimeOfDay != TimeSpan.Zero ||
            record.LocalSunday.DayOfWeek != DayOfWeek.Sunday ||
            record.Id != DeterministicGuid.Create("Gs2.CheckIn.Record.v1", record.Scope.OrganizationId,
                record.Scope.ChurchId, record.ContactId, (int)record.Meeting, record.LocalSunday))
            throw InvalidCandidate();
    }

    /// <summary>新週列使用確定性鍵。匯入舊列只採同次租約由週列規劃器驗證的原主鍵，且僅更新小組欄位。</summary>
    private static void ValidateAttendanceMutation(AttendanceRecord record, OrganizationRequest request, Guid? verifiedExistingRowId)
    {
        Entity? row = request switch
        {
            CreateRequest { Target.LogicalName: AttendanceTable } create => create.Target,
            UpdateRequest { Target.LogicalName: AttendanceTable,
                ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches,
                Target.RowVersion.Length: > 0 } update => update.Target,
            _ => null
        };
        var expectedId = DeterministicGuid.Create("Gs2.CheckIn.WeeklyAttendance.v1", record.Scope.OrganizationId,
            record.Scope.ChurchId, record.ContactId,
            record.LocalSunday.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        var expectedAt = record.RecordedAtUtc.UtcDateTime;
        expectedAt = new DateTime(expectedAt.Ticks - expectedAt.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var validCreate = request is CreateRequest && verifiedExistingRowId is null && row?.Id == expectedId &&
            row.GetAttributeValue<EntityReference>("new_contact_new_present_record") is
                { LogicalName: "contact", Id: var contact } && contact == record.ContactId &&
            row.GetAttributeValue<EntityReference>("new_list_new_present_record") is
                { LogicalName: "list", Id: var group } && group == record.GroupId &&
            row.GetAttributeValue<OptionSetValue>(AttendanceSource)?.Value == ProxySourceValue &&
            row.GetAttributeValue<string>("new_weekkey") == record.LocalSunday.ToString("yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture) &&
            row.GetAttributeValue<string>("new_dedupekey") == "gs2wk1-" + expectedId.ToString("N") &&
            row.GetAttributeValue<int?>("new_group_present_this_week") == 1 &&
            row.GetAttributeValue<DateTime?>("new_small_group_signing_time") == expectedAt;
        var validUpdate = request is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches } &&
            row is { RowVersion.Length: > 0, Attributes.Count: 2 } && row.Id != Guid.Empty &&
            row.Id == (verifiedExistingRowId ?? expectedId) &&
            row.GetAttributeValue<int?>("new_group_present_this_week") == 1 &&
            row.GetAttributeValue<DateTime?>("new_small_group_signing_time") == expectedAt;
        if (!validCreate && !validUpdate)
            throw InvalidCandidate();
    }

    /// <summary>伺服器部署 Channel、leader、group 與出席候選必須形成同一操作範圍。</summary>
    private static void ValidateProxyContext(D365ProxyAuthorityContext context)
    {
        if (context.ChannelId is not { Length: > 0 and <= 32 } channel || channel.Any(character => character is < '0' or > '9') ||
            context.LeaderContactId == Guid.Empty || context.GroupId == Guid.Empty ||
            context.Attendance.GroupId != context.GroupId)
            throw InvalidCandidate();
    }

    /// <summary>代登稽核候選必須綁定同一個週列與伺服器正式 Contact。</summary>
    private static void ValidateProxyAudit(CreateRequest request, D365ProxyAuthorityContext context)
    {
        var record = context.Attendance;
        var audit = request?.Target;
        if (audit is not { LogicalName: ProxyAuditTable, Id: var id } || id != Guid.Empty ||
            audit.GetAttributeValue<string>("new_name") != $"Gs2ProxyAttendance:{record.Id:N}" ||
            audit.GetAttributeValue<string>("new_operationid") != record.Id.ToString("D") ||
            audit.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != record.Scope.ChurchId ||
            audit.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var contact } ||
            contact != record.ContactId ||
            audit.GetAttributeValue<EntityReference>("new_leadercontactid") is not
                { LogicalName: "contact", Id: var leader } || leader != context.LeaderContactId ||
            audit.GetAttributeValue<EntityReference>("new_groupid") is not { LogicalName: "list", Id: var group } ||
            group != context.GroupId || audit.GetAttributeValue<string>("new_channelid") != context.ChannelId ||
            audit.GetAttributeValue<string>("new_weekkey") != record.LocalSunday.ToString("yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture))
            throw InvalidCandidate();
    }

    /// <summary>固定錯誤不回顯正文、Channel、Contact、教會或候選內容。</summary>
    private static InvalidOperationException InvalidCandidate() =>
        new("G2-1 暫定原子交易候選或權威 fencing 不完整。");
}
