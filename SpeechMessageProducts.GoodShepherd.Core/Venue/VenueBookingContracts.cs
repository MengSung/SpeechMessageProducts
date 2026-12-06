/*
 * 檔案整體說明
 *
 * 目的與定位：定義 G3-2 場地與資源借用核心和權威資料層的雙目標契約。Web、F9 與 F4 僅傳遞已解析的範圍和固定領域值。
 *
 * 主要功能與流程：請求經政策與資料列識別驗證後才建立有界候選；權威在同一交易提交預約、全部半小時鎖與必要意圖。
 * 既存案件均以原教會、原案件及版本修改，並在同一交易清理原案鎖；簽核在交易內重查確切事件及同工當下授權。
 *
 * 使用邊界與維護：所有資料結構只保留已分離值，禁止提供連線、權杖、行事曆目的地、Session 或 HTTP 物件。
 * Store 擁有短命連線、逾時及跨程序原子性；發送方按持久化意圖重讀權威教會、場次與世代，再提交共用行事曆資料。
 * 傳輸結果不明時以原案件／請求鍵確認，實際交易與跨租戶邊界需另以資料庫讀回證明。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>由主機核實的教會和同工，來源屬於本次操作。資料識別不能憑空產生授權。</summary>
public readonly record struct VenueActor(Guid TenantId, Guid ContactId)
{
    /// <summary>避免診斷輸出包含可識別同工或教會的內容。</summary>
    public override string ToString() => nameof(VenueActor);
}

/// <summary>借用一項權威場地或資源的輸入，請求鍵只在已核實的教會與申請人內對應一次業務意圖。</summary>
public sealed record VenueBookingRequest(Guid RequestKey, Guid ResourceId, DateTimeOffset StartsAt, DateTimeOffset EndsAt)
{
    /// <summary>本次用途，以有界文字交權威保存，不能成為路由或收件者。</summary>
    public string? Purpose { get; init; }

    /// <summary>申請人數，權威以場地容許人數再次驗證。</summary>
    public int Attendance { get; init; } = 1;

    /// <summary>同一資源的借用數量，權威檢查上限，本工作包不做庫存扣減。</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>每週相同本地時段的總次數，包含第一次；預設一次並保存至原系列。</summary>
    public int WeeklyOccurrences { get; init; } = 1;

    /// <summary>用途屬於申請人領域，不在一般診斷中展開。</summary>
    public override string ToString() => nameof(VenueBookingRequest);
}

/// <summary>預約的本次操作投影。正式身份由資料列持有，申請原始時間與保留期限供決定排程。</summary>
public sealed record VenueBookingSnapshot(Guid TenantId, Guid BookingId, Guid ApplicantContactId, Guid RequestKey,
    Guid ResourceId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset CreatedAtUtc, DateTimeOffset HoldExpiresAtUtc,
    long Version, VenueBookingState State, Guid? ApprovalId, long? ApprovalVersion, int EscalationStage)
{
    /// <summary>權威保存的本案用途，只與完成本人查詢或簽核授權的消費端共用。</summary>
    public string? Purpose { get; init; }

    /// <summary>本案申請人數，用於相同請求鍵回讀時比對意圖。</summary>
    public int Attendance { get; init; } = 1;

    /// <summary>本案資源數量，用於重送校驗及有限資料投影。</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>已確認的系列週次，舊單筆資料轉接時應讀為 1。</summary>
    public int WeeklyOccurrences { get; init; } = 1;

    /// <summary>建單時的權威組織、教會、申請同工及場地時區。歷史列缺值只保留原意圖，派送前須補權威讀回。</summary>
    public CalendarScope? CalendarScope { get; init; }

    /// <summary>以每週相同臺北時間產生已驗單筆快照的有界場次。消費端以原案及場次序號維持穩定身分。</summary>
    public IReadOnlyList<VenueOccurrence> ReadOccurrences()
    {
        if (!SlotKey.IsValidSeries(StartsAt, EndsAt, WeeklyOccurrences) ||
            !SlotKey.TryNormalize(StartsAt, out var start) || !SlotKey.TryNormalize(EndsAt, out var end))
            throw new InvalidOperationException("The authoritative venue recurrence snapshot is invalid.");

        var occurrences = new VenueOccurrence[WeeklyOccurrences];
        for (var index = 0; index < occurrences.Length; index++)
        {
            occurrences[index] = new VenueOccurrence(index + 1, start.AddDays(7 * index), end.AddDays(7 * index));
        }
        return Array.AsReadOnly(occurrences);
    }

    /// <summary>上移時保留被撤下的初始 F9 識別，避免舊卡片被重新綁定為新世代。</summary>
    public Guid? SupersededApprovalId { get; init; }

    /// <summary>避免將申請內容及關聯識別傳入通用診斷。</summary>
    public override string ToString() => nameof(VenueBookingSnapshot);
}

/// <summary>單一原系列的一次場次，與正式 BookingId 一起構成行事曆投影鍵。</summary>
/// <param name="Ordinal">從 1 開始且與保存的週次一致，不能單獨作其他系列的身分。</param>
/// <param name="StartsAt">該次場地實際起點，未含前置緩衝。</param>
/// <param name="EndsAt">該次場地實際終點，未含收尾緩衝。</param>
public readonly record struct VenueOccurrence(int Ordinal, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>完整借用狀態；權威資料層對應既有 schema 狀態值，不使用 C# enum 序數作外部值。</summary>
public enum VenueBookingState
{
    /// <summary>等待當前簽核且期間保留原案時段。</summary>
    Pending,
    /// <summary>有權限的決定已核准，或適用權威免簽政策。</summary>
    Approved,
    /// <summary>已退回且同交易釋放原案時段。</summary>
    Rejected,
    /// <summary>本人已取消且同交易釋放原案時段。</summary>
    Cancelled,
    /// <summary>暫保留期限到達且原案時段已釋放。</summary>
    Expired,
    /// <summary>權威已撤銷，後續簽核與排程不得改寫。</summary>
    Revoked
}

/// <summary>替代時段等同於該資源、本次場長及緩衝的空檔建議，不能代替下一次權威提交檢查。</summary>
public sealed record VenueAlternative(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>場地申請結果分類，避免把暫時衝突或無效輸入曝出成其他申請人的內容。</summary>
public enum VenueBookingOutcome
{
    /// <summary>權威已將唯一案件及全部占用寫入同一交易。</summary>
    Created,
    /// <summary>同教會同申請人、同請求鍵與相同內容已存在，回傳該正式案件。</summary>
    Existing,
    /// <summary>時段已占用或權威交易競爭導致拒絕，沒有候選被部分發布。</summary>
    Conflict,
    /// <summary>輸入不符合時段或容量契約，或同鍵內容不一致。</summary>
    Invalid,
    /// <summary>場地不存在或目前同工沒有讀取並建立的合法範圍。</summary>
    NotFound
}

/// <summary>已授權本次申請的回應；只有 Created 或 Existing 附正式案件，只有衝突會附有界建議。</summary>
public sealed record VenueBookingResult(VenueBookingOutcome Outcome, VenueBookingSnapshot? Booking,
    IReadOnlyList<VenueAlternative> Alternatives);

/// <summary>從權威資源及已驗申請人推得本次政策，版本供同交易重驗配置及免簽授權。</summary>
public sealed record VenueResourcePolicy(Guid TenantId, Guid ResourceId, long Version, bool NeedsApproval, int HoldHours,
    int BeforeSlots, int AfterSlots, int MaximumAttendance, int MaximumQuantity, CalendarScope CalendarScope);

/// <summary>已由 F9 確認的精確決定，產品仍須核對同案事件與簽核版本。</summary>
public readonly record struct VenueApprovalEvent(Guid TenantId, Guid BookingId, Guid ApprovalId, Guid ApproverContactId,
    long ExpectedVersion, bool Approve)
{
    /// <summary>防止一般診斷展開可連回簽核人的識別。</summary>
    public override string ToString() => nameof(VenueApprovalEvent);
}

/// <summary>簽核、本人取消及排程原案 CAS 的封閉結果。</summary>
public enum VenueMutationOutcome
{
    /// <summary>唯讀預檢通過，即將進入權威決定序列。</summary>
    Ready,
    /// <summary>在目前版本上成功套用一次合法變更。</summary>
    Applied,
    /// <summary>同一 F9 決定已套用，重送不再次發出意圖。</summary>
    AlreadyProcessed,
    /// <summary>查不到相符的已驗租戶和案件或本人範圍。</summary>
    NotFound,
    /// <summary>事件、版本或競爭中的資料列已失效。</summary>
    Stale,
    /// <summary>原案已達保留期限，不能再簽核。</summary>
    Expired,
    /// <summary>簽核權限當下已失效，交易不得改變原案。</summary>
    Forbidden,
    /// <summary>呼叫識別或版本語意錯誤。</summary>
    Invalid,
    /// <summary>排程未到時間，或案件已不適用該排程。</summary>
    NotDue
}

/// <summary>一次合法資料變更的固定種類，用於 Store 必須執行的 CAS 與意圖驗證。</summary>
public enum VenueMutationKind
{
    /// <summary>以已驗 F9 事件的精確識別綁定當前待審案。</summary>
    BindApproval,
    /// <summary>確認本案仍待審且權威簽核人仍有效，保留已確定的時段。</summary>
    Approve,
    /// <summary>確認簽核人與事件後原子退回並釋放原案占用。</summary>
    Reject,
    /// <summary>本人取消同一版本的未結案預約，並釋放其占用。</summary>
    Cancel,
    /// <summary>達到期限才清除原保留，不能清除已核准案件。</summary>
    Expire,
    /// <summary>依原建立時間記錄 24 小時提醒，原簽核綁定維持有效。</summary>
    Remind,
    /// <summary>依原建立時間上移 48 小時簽核；若提醒未發出，同批記錄兩個不同種類意圖。</summary>
    Escalate,
    /// <summary>具該資源撤銷管理權的人移除原系列占用及行事曆。</summary>
    Revoke
}

/// <summary>有限的行事曆、簽核及排程意圖種類，沒有 URL、群組、收件人或其他呼叫者可填的目的地。</summary>
public enum VenueIntentKind
{
    /// <summary>用權威教會與原案重新查詢適用簽核人並建立 F9 卡片。</summary>
    OpenApproval,
    /// <summary>以原案時鐘排定 24 小時提醒。</summary>
    ScheduleReminder,
    /// <summary>以原案時鐘排定 48 小時上移。</summary>
    ScheduleEscalation,
    /// <summary>排定查驗原保留期限並釋放原案的工作。</summary>
    ScheduleExpiry,
    /// <summary>使用當下的同案授權目標發出提醒。</summary>
    RemindApprovers,
    /// <summary>重新查詢同教會行政／權威目標，透過新的 F9 卡片延續簽核。</summary>
    EscalateApproval,
    /// <summary>以教會、案件及場次序號建立核准系列；按案單版本阻擋較舊意圖。</summary>
    UpsertCalendar,
    /// <summary>以原案鍵及場次序號移除整個系列的行事曆項目，保留最新版本防止舊建立。</summary>
    RemoveCalendar
}

/// <summary>由狀態交易同時持久化的意圖，唯一鍵是教會、原案、種類及版本，消費端必須使用權威資料。</summary>
public readonly record struct VenueIntent(VenueIntentKind Kind, Guid TenantId, Guid BookingId, long Version)
{
    /// <summary>共用行事曆 writer 的同案唯讀場次。派送者取得同教會最新權威後逐一以同來源版本套用。</summary>
    /// <remarks>空集合代表本意圖沒有行事曆動作，或歷史原案待補權威範圍；不能以推測值新增事件。</remarks>
    public IReadOnlyList<CalendarEventChange> CalendarChanges { get; init; } = Array.Empty<CalendarEventChange>();
}

/// <summary>單次建立候選。全部鎖須同時寫成並驗證原政策，只有完整結果可以公開。</summary>
public sealed record VenueCreateCandidate(VenueBookingSnapshot Booking, VenueResourcePolicy Policy, IReadOnlyList<SlotKey> Slots,
    IReadOnlyList<VenueIntent> Intents);

/// <summary>權威建立回應，只傳回既有或新建的已確認正式列，衝突不透露相衝占用者。</summary>
public sealed record VenueStoreCreateResult(VenueBookingOutcome Outcome, VenueBookingSnapshot? Booking = null);

/// <summary>由原案推導的單次 CAS，包含呼叫當下的範圍及決定，以便權威交易重查身份、版本及租約時間。</summary>
public sealed record VenueMutation(VenueBookingSnapshot Expected, VenueBookingSnapshot Next, VenueMutationKind Kind,
    DateTimeOffset AtUtc, VenueActor? Actor, VenueApprovalEvent? Approval, IReadOnlyList<VenueIntent> Intents);

/// <summary>場地借用的權威資料層。單次 I/O 生命週期、查詢範圍、交易及錯誤由介面實作者擁有。</summary>
public interface IVenueBookingStore
{
    /// <summary>以已驗教會、同工與資源查同案政策，含權威免簽和緩衝；無權限或不存在時回傳空值。</summary>
    Task<VenueResourcePolicy?> ReadPolicyAsync(VenueActor actor, Guid resourceId, CancellationToken cancellationToken);

    /// <summary>使用同教會與本人限定的唯一請求鍵查原申請，用於重送或確認不明結果。</summary>
    Task<VenueBookingSnapshot?> ReadByRequestAsync(VenueActor actor, Guid requestKey, CancellationToken cancellationToken);

    /// <summary>只讀完整同教會案件鍵，不把外教會投影交回呼叫端。本人及簽核條件由使用路徑再次核驗。</summary>
    Task<VenueBookingSnapshot?> ReadAsync(Guid tenantId, Guid bookingId, CancellationToken cancellationToken);

    /// <summary>
    /// 交易中重驗教會、申請人、政策與全系列場次；一次提交預約、唯一請求鍵、所有格鎖與固定意圖。
    /// 跨程序唯一性依資料庫索引。遇到精確時段鍵衝突整批回滾並回 Conflict；原請求已提交只能回讀原案件。
    /// 未知結果由原請求鍵回讀或傳遞原故障，不能僅提交部分內容或重建新業務事件。
    /// </summary>
    Task<VenueStoreCreateResult> TryCreateAsync(VenueCreateCandidate candidate, CancellationToken cancellationToken);

    /// <summary>
    /// 再核對當下申請人同教會的資源存取，才讀有界半開區間的占用鍵。權威合併行事曆與有效鎖的每格占用狀態，
    /// 每格只出現一次。遇到預期權限拒絕回空值，表示不提供建議；成功的空集合才表示無占用。
    /// </summary>
    Task<IReadOnlyList<SlotKey>?> ReadOccupiedSlotsAsync(VenueActor actor, Guid resourceId, DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive, CancellationToken cancellationToken);

    /// <summary>核對當前精確 F9 事件與承辦人的即時授權，包含已結案原決定重送；交易執行時仍須再次檢查同案授權與版本。</summary>
    Task<bool> CanApproveAsync(VenueApprovalEvent approval, CancellationToken cancellationToken);

    /// <summary>重驗同教會、原資源與現行管理資格，適用原預約撤銷及同版本重送讀回。</summary>
    Task<bool> CanRevokeAsync(VenueActor actor, VenueBookingSnapshot booking, CancellationToken cancellationToken);

    /// <summary>
    /// 同一交易比對完整同教會、原案、版本、原狀態及時間；簽核須重查同案的事件識別、版本、已驗簽核人及現行權限，
    /// 本人取消重查本人，撤銷重查同資源管理授權，期限按權威資料列。只釋放原案的全系列鎖，狀態與意圖不得分批提交。
    /// </summary>
    Task<VenueMutationOutcome> TryMutateAsync(VenueMutation mutation, CancellationToken cancellationToken);
}
