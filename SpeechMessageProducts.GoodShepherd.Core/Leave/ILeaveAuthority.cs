/*
 * 檔案整體說明
 *
 * 目的與定位：GoodShepherd 差勤核心與授權儲存、F9、通知及線 B 排班行事曆之間的強型別交易契約。
 * 主要功能與流程：權威同一交易內查租戶即時授權、原始明細與額度，條件更新案單及寫入可續送的唯一意圖。
 * 使用邊界與維護：組合根固定產品及組織；每次操作獨占有界交易，僅接受已驗證的產品教會 ID，並在回呼結束後確定釋放。
 * 失敗與驗證：異動中止整批回復；遇序列化或未知提交以同一主鍵讀回。取消只在未提交時丟出，不保存回呼、憑證或使用者狀態。
 * 此檔只描述權威介面及純值，不連實機；離線測試以交易替身驗證回復、CAS 與重送意圖。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>每次操作唯一擁有交易及外部租約的權威邊界，正式組合根未提供合規 adapter 時應拒絕操作。</summary>
public interface ILeaveAuthority
{
    /// <summary>只在固定產品組織及指定教會解析。讀寫都在一次一致視圖，所有提交須驗版本、唯一鍵及競爭範圍。</summary>
    /// <remarks>
    /// 隔離必須涵蓋教會、代理雙方的重疊讀寫、特殊日讀寫及同人同假別餘額，避免查詢不存在到寫入間的競爭。
    /// 回呼僅在交易中同步存活，不能假造成功、留下部分候選或保留回呼。意圖與業務資料一併提交，外部 F4/F5/F9
    /// 或行事曆投影只在交易成功後續送。未知提交須以同鍵查證，取消不能掩蓋已確定寫入。
    /// </remarks>
    Task<T> ExecuteAsync<T>(Guid tenantId, Func<ILeaveTransaction, T> operation, CancellationToken cancellationToken);
}

/// <summary>可將同一天的停班與行事曆派送保存在同一筆 F4 outbox 的資料端擴充。缺少此能力時呼叫端維持既有雙列相容路徑。</summary>
public interface ICombinedLeaveProjectionTransaction
{
    /// <summary>以兩個獨立投遞狀態建立同列合併意圖，後續只能以同列 RowVersion CAS 更新其中一個子事件。</summary>
    void StageCombinedProjection(CombinedLeaveProjectionIntent intent);
}

/// <summary>同日雙投遞意圖，payload、事件識別與狀態在資料端各自隔離。</summary>
public readonly record struct CombinedLeaveProjectionIntent(
    LeaveScheduleIntent<BlockedDateChange> BlockedDate,
    LeaveScheduleIntent<CalendarEventChange> CalendarEvent);

/// <summary>受同一教會交易拘束的資料操作；不可跨請求或單獨存放引用。</summary>
public interface ILeaveTransaction
{
    /// <summary>回報目前交易核定的教會。核心會核對，不用輸入教會值重新導向交易。</summary>
    Guid TenantId { get; }

    /// <summary>即時查驗教會是否已確認啟用 GS-D8 差勤。</summary>
    bool IsAttendanceEnabled();

    /// <summary>在本教會查詢有效、具權威員工旗標的同工。外教會或已停用一律回否。</summary>
    bool IsEmployee(Guid contactId);

    /// <summary>在本教會即時驗證 GS-D7 管理員操作範圍與所屬關係。</summary>
    bool CanRegisterTyphoon(Guid contactId);

    /// <summary>根據目前隸屬及授權查驗可讀的既有案單，涵蓋本人及經核定的正確審核者。</summary>
    bool CanReadRequest(Guid contactId, LeaveRequestSnapshot request);

    /// <summary>重驗本教會、階段、F9 案單及決定值、組織隸屬和當前授權；涵蓋已提交的原決定重送。</summary>
    bool CanApplyF9Decision(Guid contactId, LeaveRequestSnapshot request, LeaveApprovalStage stage, LeaveApprovalDecision decision);

    /// <summary>以已驗員工取得可覆蓋請假區間的本教會與個人日曆，包含已登記 GS-D7 日期。</summary>
    LeaveCalendarSnapshot? ReadCalendar(Guid contactId, DateTime startsAtLocal, DateTime endsAtLocal);

    /// <summary>提交時讀取本組織、教會及有效同工的日曆範圍；來源未確認時拒絕，原案不補預設時區。</summary>
    CalendarScope ReadCalendarScope(Guid contactId);

    /// <summary>只回傳目前已由這間教會確認生效的版本化假別資料，缺件回空。</summary>
    LeaveTypePolicy? FindActiveLeaveType(string leaveTypeCode);

    /// <summary>從本租戶單案索引取得已驗證的完整結果，跨教會視同不存在。</summary>
    LeaveRequestSnapshot? FindRequest(Guid requestId);

    /// <summary>以同教會 ID 查申請人或代理相關未退回候選，需以序列化查詢保護重疊範圍免於競爭。</summary>
    IReadOnlyList<LeaveRequestSnapshot> ReadOverlappingRequests(Guid applicantContactId, Guid deputyContactId,
        DateTime startsAtLocal, DateTime endsAtLocal);

    /// <summary>查同教會在指定日期有正時數的待審或核准案單。必須回完整集合或明確失敗。</summary>
    IReadOnlyList<LeaveRequestSnapshot> ReadTyphoonCandidates(DateTime localDate);

    /// <summary>依教會同工與穩定假別代碼取得完整已提交額度聚合；範圍查詢與後續分錄一併序列化。</summary>
    long ReadBalanceMinutes(Guid contactId, string leaveTypeCode);

    /// <summary>以本教會正式分錄 ID 讀回原始資料，不用總額推測是否曾扣款。</summary>
    LeaveLedgerEntry? FindLedgerEntry(Guid entryId);

    /// <summary>依正式案單鍵原子新增，正常競爭由交易一致快照重讀同一鍵，未知提交不能換鍵建立。</summary>
    void CreateRequest(LeaveRequestSnapshot request);

    /// <summary>依本教會案單 ID 和權威原始版本做 CAS；若不同回否，呼叫端會中止整案交易。</summary>
    bool TryUpdateRequest(LeaveRequestSnapshot request, long expectedVersion);

    /// <summary>讀取本教會同 F9 正式決定 ID 的既有收據。讀回內容包含原始版本與決定值避免假重送。</summary>
    LeaveF9DecisionReceipt? FindF9Decision(Guid approvalId);

    /// <summary>在同一交易以唯一 F9 決定 ID 寫入結果收據，用於與下次重送逐值比對。</summary>
    void RecordF9Decision(LeaveF9DecisionReceipt receipt);

    /// <summary>暫存第一關或下一關的固定 F9 散發意圖，由提交後的 adapter 關聯 F9 產生的審核 ID。</summary>
    void StageApproval(LeaveF9ApprovalIntent intent);

    /// <summary>以正式明細衍生的唯一分錄 ID 新增逐筆額度，原分錄可永久以同一權威 ID 查驗。</summary>
    void AppendLedgerEntry(LeaveLedgerEntry entry);

    /// <summary>以同教會及日期讀取已登記回執，重送要傳回原案的數量與退還分鐘。</summary>
    TyphoonDayResult? FindTyphoonDay(DateTime localDate);

    /// <summary>用唯一教會與日期保存停班回執並更新本教會工作日覆蓋，和該日期調整一併提交。</summary>
    void RegisterTyphoonDay(TyphoonDayResult result);

    /// <summary>以唯一事件主鍵保存稽核意圖，避免重送增加重複事件。</summary>
    void AppendAudit(LeaveAuditEntry entry);

    /// <summary>與異動一起保存 F5 通知意圖，固定同教會及收件人；交易中不得直接呼叫 LINE。</summary>
    void StageNotification(LeaveNotificationIntent intent);

    /// <summary>與原案同交易保存 G3-1 無法服事日資料；提交後才交給共用 writer，未知提交沿原意圖讀回。</summary>
    void StageBlockedDate(LeaveScheduleIntent<BlockedDateChange> intent);

    /// <summary>與原案同交易保存 G3-1 私有日曆投影；持久派送前須重驗教會、正式明細、版本及受眾。</summary>
    void StageCalendarEvent(LeaveScheduleIntent<CalendarEventChange> intent);
}

/// <summary>F9 產品消費交易的不可變收據，精確比對原有值確定是否為同個事件重送。</summary>
/// <param name="TenantId">同案核定教會。</param>
/// <param name="ContactId">原決定的有效審核 Contact。</param>
/// <param name="Stage">原等待關卡。</param>
/// <param name="Decision">F9 ID、案單 ID、原始版本及決定值。</param>
public readonly record struct LeaveF9DecisionReceipt(Guid TenantId, Guid ContactId, LeaveApprovalStage Stage, LeaveApprovalDecision Decision);

/// <summary>共用 F9 建卡意圖，只包含解析待決關卡的穩定內部身分，不保存 token 或收件地址。</summary>
/// <param name="Id">意圖主鍵，由案單及關卡衍生。</param>
/// <param name="TenantId">案單核定教會。</param>
/// <param name="RequestId">案單資料庫 ID。</param>
/// <param name="Stage">基於權威配置要交付的待決關卡。</param>
/// <param name="RequestVersion">該關建立時的案單版本，用於續送關聯而非放棄後續 CAS。</param>
public readonly record struct LeaveF9ApprovalIntent(Guid Id, Guid TenantId, Guid RequestId, LeaveApprovalStage Stage, long RequestVersion);

/// <summary>同一差勤交易中可重播的投影意圖，內容沿用 G3-1 版本化純值。</summary>
/// <typeparam name="TChange">線 B writer 使用的核定非可變變更形狀。</typeparam>
/// <param name="Id">差勤 outbox 的唯一意圖主鍵，不作投影目標主鍵。</param>
/// <param name="RequestId">原請假單 ID，派送端用它核對核准或調整的正式明細。</param>
/// <param name="Change">固定教會、人員、明細、原時區、版本與撤除狀態的共用資料。</param>
public readonly record struct LeaveScheduleIntent<TChange>(Guid Id, Guid RequestId, TChange Change)
    where TChange : class;

/// <summary>供權威查證的業務稽核分類。</summary>
public enum LeaveAuditKind
{
    /// <summary>正式請假單成立。</summary>
    Submitted = 1,

    /// <summary>共同審核有效決定已套用。</summary>
    Decided,

    /// <summary>本教會指定日期正式登記停班。</summary>
    TyphoonRegistered,

    /// <summary>確認原扣除後，已退還指定日期實際扣除分鐘。</summary>
    TyphoonAdjusted
}

/// <summary>限正式識別及事件資料的稽核值，呼叫端不傳附件或憑證。</summary>
/// <param name="Id">同事件唯一稽核主鍵。</param>
/// <param name="TenantId">核定教會 ID。</param>
/// <param name="ActorContactId">通過即時授權的操作者 ID。</param>
/// <param name="RequestId">案單 ID，日期登記事件可為空。</param>
/// <param name="Kind">固定業務事件種類。</param>
/// <param name="LocalDate">停班調整日，非日期操作可為空。</param>
/// <param name="ReturnedMinutes">已正式退回的分鐘。</param>
public readonly record struct LeaveAuditEntry(Guid Id, Guid TenantId, Guid ActorContactId, Guid? RequestId,
    LeaveAuditKind Kind, DateTime? LocalDate = null, int ReturnedMinutes = 0);

/// <summary>交給 F5 通知消費端的固定業務事件分類。</summary>
public enum LeaveNotificationKind
{
    /// <summary>終關核准。</summary>
    Approved = 1,

    /// <summary>任一關拒絕或退回。</summary>
    Rejected,

    /// <summary>本教會停班且請假明細受影響。</summary>
    Typhoon
}

/// <summary>同一交易內可續送的通知，透過持久化唯一鍵去重。</summary>
/// <param name="Id">通知意圖唯一主鍵。</param>
/// <param name="TenantId">收件人所屬的權威教會。</param>
/// <param name="RequestId">正式案單 ID。</param>
/// <param name="ContactId">應收到通知的已驗申請者 ID。</param>
/// <param name="Kind">固定通知種類。</param>
/// <param name="LocalDate">指定停班日，終關通知可空。</param>
/// <param name="ReturnedMinutes">正式退還的分鐘，未入帳調整時為零。</param>
public readonly record struct LeaveNotificationIntent(Guid Id, Guid TenantId, Guid RequestId, Guid ContactId,
    LeaveNotificationKind Kind, DateTime? LocalDate = null, int ReturnedMinutes = 0);
