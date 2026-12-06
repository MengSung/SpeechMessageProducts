/*
檔案整體說明
目的與定位：將 G2-3 純關懷評估接到 F4 單教會期次。固定 handler 只接受原定的 UTC 瞬間，組織與教會來自
已重驗的 JobScope。工作缺少權威資料時讓 F4 保留失敗，不以記憶體替代來源或重新猜測期次。
主要功能與流程：依台北週一 06:00 所屬週取得有界完整快照。來源用 IAttendanceQuery 取得出席正證，
另核對該週權威回報、應出席成員與會期；未上傳仍分類為未知。先驗所有正式範圍、分區、序列唯一性及資料完整性，
各會友的不同聚會命中同原因時保留一個意圖，整批候選皆已確認才逐筆交 CareTaskService 的原子交易。
使用邊界與維護：準備資料的擁有者須自行重驗產品、教會及小組，歸還來源租約後才回不可變視圖；提交時權威
交易再重驗角色與現行範圍。每輪保留最多五百條序列的局部分類與候選，不保存個資文字、憑證、租約或上輪狀態。
無新 timer、排程、連線或工作佇列；各操作依序等待，取消先排空再交 F4，原例外保留且錯誤不顯示人員資訊。
寫入失敗前已提交的工作由同一業務鍵對帳，禁止改用新鍵。離線測試涵蓋原定期次、未知、去重、錯資料、取消及重送。
*/
using System.Text.Json;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>由單次工作 scope 借用的權威來源，負責組織、教會、受權小組與已發布週回報的來源重驗。</summary>
internal interface ICareDetectionSource
{
    /// <summary>
    /// 取得原定瞬間的完整可評估批次，在限制前取得額外資料訊號以明確標示截斷。
    /// 簽到正證使用 <see cref="IAttendanceQuery"/>；有出席回報或缺席結論要靠經確認的權威來源，成功零筆不可視為缺席。
    /// 禁止所有只有部分週或部分小組的回應被標成完整，不確定回空值，真實故障保留原例外。
    /// </summary>
    Task<CareDetectionBatch?> ReadAsync(AttendanceScope scope, DateTimeOffset scheduledForUtc, DateTime triggerWeek,
        int maximumSeries, CancellationToken ct);
}

/// <summary>同教會原定期次的分類批次。來源須先回收連線等資源並發布分離且在整個評估期間穩定的快照。</summary>
/// <param name="Scope">讀回後重新核對的部署組織與正式教會。</param>
/// <param name="ScheduledForUtc">同次證據的權威截止瞬間，後到的回報不得偷偷改變原期次。</param>
/// <param name="TriggerWeek">同 G2-1 的台北星期日正式週鍵。</param>
/// <param name="Candidates">該教會內完整、有界的單人聚會序列；每個序列一筆，週列由純核心逐列驗證。</param>
/// <param name="HasMore">只取得部分序列時必須為真，避免只對前若干人發布任務。</param>
internal sealed record CareDetectionBatch(AttendanceScope Scope, DateTimeOffset ScheduledForUtc, DateTime TriggerWeek,
    IReadOnlyList<CareDetectionCandidate> Candidates, bool HasMore);

/// <summary>選定的正式牧養小組及其對應的單人聚會快照，所有集合只供該次 F4 工作。</summary>
/// <param name="Subject">權威核對的組織、教會、小組及正式 Contact。</param>
/// <param name="Leader">權威核對的目前同組帶領者，原子寫入時尚須重驗。</param>
/// <param name="Attendance">同一人與聚會序列的十二週分類；主日或教會禱告會本身可沒有小組，但任務仍須明確小組。</param>
internal readonly record struct CareDetectionCandidate(CareTaskSubject Subject, CareWorker Leader, CareDetectionSnapshot Attendance);

/// <summary>固定的 F4 單教會偵測處理器，只保留 Host 提供的無使用者狀態依賴。</summary>
/// <param name="organizationId">部署驗證的固定 D365 組織，不能由工作 JSON 選擇。</param>
/// <param name="clock">借用的共用 UTC 與台北換週來源。</param>
/// <param name="source">單次 scope 的權威已發布回報及出席來源。</param>
/// <param name="careTasks">只交純值到權威原子交易的關懷任務服務。</param>
/// <param name="policy">已核定的產品設定，非工作 JSON 或自主預設。</param>
internal sealed class CareDetectionHandler(Guid organizationId, IChurchClock clock, ICareDetectionSource source,
    CareTaskService careTasks, CareDetectionPolicy policy) : IScheduledJobHandler
{
    /// <summary>供 Host 組合固定的工作名稱，必須與 F4 工作鍵使用的名稱相同。</summary>
    internal const string HandlerName = "care-detection";

    private const int MaximumSeries = 500;
    private const int MaximumPayloadLength = 128;
    private static readonly IReadOnlyList<CareDetectionReason> Reasons = Array.AsReadOnly(new[]
    {
        CareDetectionReason.ConsecutiveAbsences,
        CareDetectionReason.FrequencyDecline,
        CareDetectionReason.NewVisitorDidNotReturn
    });

    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ICareDetectionSource source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly CareTaskService careTasks = careTasks ?? throw new ArgumentNullException(nameof(careTasks));

    /// <summary>F4 固定路由使用的名稱，內容不能指定任意處理器。</summary>
    public string Name => HandlerName;

    /// <summary>使用這次原定期次讀取及評估一個教會，候選全數通過後依序等待正式寫入完成。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope is null || scope.Product != GoodShepherd2Product.Name ||
            organizationId == Guid.Empty || scope.OrganizationId != organizationId ||
            scope.TenantId is not { } churchId || churchId == Guid.Empty)
            throw new InvalidOperationException("關懷偵測的產品、部署或教會範圍無效。");

        var scheduled = ReadScheduledInstant(payloadJson);
        var triggerWeek = CareDetectionJob.GetTriggerWeek(clock, scheduled);
        if (!triggerWeek.HasValue || scheduled > clock.UtcNow)
            throw new InvalidOperationException("關懷偵測的原定工作期次無效。");

        var expectedScope = new AttendanceScope(organizationId, churchId);
        var batch = await source.ReadAsync(expectedScope, scheduled, triggerWeek.Value, MaximumSeries, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (batch is null || batch.Scope != expectedScope || batch.ScheduledForUtc.Offset != TimeSpan.Zero ||
            batch.ScheduledForUtc != scheduled || batch.TriggerWeek.Kind != DateTimeKind.Unspecified ||
            batch.TriggerWeek != triggerWeek.Value || batch.HasMore || batch.Candidates is null ||
            batch.Candidates.Count is < 0 or > MaximumSeries)
            throw new InvalidOperationException("關懷偵測的權威來源快照不完整或期次範圍無效。");

        var candidateCount = batch.Candidates.Count;
        var planned = new Dictionary<Guid, PlannedTask>(candidateCount);
        var series = new HashSet<CareDetectionSubject>(candidateCount);
        for (var i = 0; i < candidateCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = batch.Candidates[i];
            RequireAuthority(expectedScope, candidate);
            if (!series.Add(candidate.Attendance.Subject))
                throw new InvalidOperationException("關懷偵測的權威快照包含重複聚會序列。");

            var found = CareDetectionJob.Evaluate(candidate.Attendance.Subject, triggerWeek.Value, candidate.Attendance, policy);
            if (planned.TryGetValue(candidate.Subject.ContactId, out var earlier))
            {
                if (earlier.Subject != candidate.Subject || earlier.Leader != candidate.Leader)
                    throw new InvalidOperationException("關懷偵測的同一會友具有不一致的小組或指派。");
                found |= earlier.Reasons;
            }

            planned[candidate.Subject.ContactId] = new PlannedTask(candidate.Subject, candidate.Leader, found);
        }
        if (batch.Candidates.Count != candidateCount)
            throw new InvalidOperationException("關懷偵測的權威批次在評估期間改變。");

        // 只對完整批次產生寫入。不同聚會的原因併集仍各自沿固定業務鍵寫一次；重試由權威交易對帳。
        foreach (var candidate in planned.Values)
        {
            foreach (var reason in Reasons)
            {
                if ((candidate.Reasons & reason) == CareDetectionReason.None) continue;
                ct.ThrowIfCancellationRequested();
                var result = await careTasks.CreateDetectedAsync(candidate.Subject, reason, scheduled, candidate.Leader, ct)
                    .ConfigureAwait(false);
                if (result is not (CareMutationResult.Applied or CareMutationResult.AlreadyApplied or CareMutationResult.NoChange))
                    throw new InvalidOperationException("關懷偵測的任務建立須沿原業務鍵重驗。");
            }
        }
    }

    /// <summary>讀取固定單欄 JSON，拒絕額外欄、重複欄與曖昧主機當地時間。</summary>
    private static DateTimeOffset ReadScheduledInstant(string payloadJson)
    {
        if (payloadJson is not { Length: > 0 and <= MaximumPayloadLength })
            throw new InvalidOperationException("關懷偵測期次格式無效。");

        try
        {
            using var document = JsonDocument.Parse(payloadJson, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var properties = document.RootElement.EnumerateObject();
                if (properties.MoveNext())
                {
                    var property = properties.Current;
                    if (property.NameEquals("scheduledForUtc") && property.Value.ValueKind == JsonValueKind.String &&
                        property.Value.GetString() is { } value &&
                        (value.EndsWith('Z') || value.EndsWith("+00:00", StringComparison.Ordinal)) &&
                        property.Value.TryGetDateTimeOffset(out var scheduled) && scheduled.Offset == TimeSpan.Zero &&
                        !properties.MoveNext())
                        return scheduled;
                }
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("關懷偵測期次格式無效。", exception);
        }

        throw new InvalidOperationException("關懷偵測期次格式無效。");
    }

    /// <summary>限制從候選到聚會及受指派者只有同一正式牧養範圍，不輸出人員識別。</summary>
    private static void RequireAuthority(AttendanceScope scope, CareDetectionCandidate candidate)
    {
        var subject = candidate.Subject;
        var leader = candidate.Leader;
        if (subject.Scope != scope || subject.ContactId == Guid.Empty || subject.GroupId == Guid.Empty ||
            leader.Scope != scope || leader.GroupId != subject.GroupId || leader.ContactId == Guid.Empty ||
            leader.ContactId == subject.ContactId || leader.Role != CareWorkerRole.GroupLeader ||
            candidate.Attendance is not { Subject: var attending } || attending.Scope != scope ||
            attending.ContactId != subject.ContactId ||
            attending.Meeting == AttendanceMeeting.SmallGroup && attending.GroupId != subject.GroupId)
            throw new InvalidOperationException("關懷偵測的會友、聚會或指派來源不符合已驗範圍。");
    }

    /// <summary>預備待提交的原子任務參數與該人的原因併集，只在這次執行內存活。</summary>
    private readonly record struct PlannedTask(CareTaskSubject Subject, CareWorker Leader, CareDetectionReason Reasons);
}
