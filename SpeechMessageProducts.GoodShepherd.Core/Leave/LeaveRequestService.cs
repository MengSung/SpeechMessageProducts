/*
 * 檔案整體說明
 *
 * 目的與定位：實作 G3-4 請假申請、代理約束、員工範圍、F9 決定、額度扣款及線 B 投影。
 * 主要功能與流程：從伺服器身分衍生穩定案單鍵，交易內驗同工、主管權限、政策、時間、額度及日曆後提交完整快照。
 * 每個 F9 事件必須比對持久化身分、關卡與目前權限。終關才一次寫入版本、精確分錄與排班行事曆、通知等唯一意圖。
 * 使用邊界與維護：權威 owner 限單次教會交易，舊資料讀取仍須重新授權。本類不建立資源、不跨請求保存交易或輸入。
 * 失敗與驗證：代理衝突、舊版本、失敗或取消不得部分發布；重送查原鍵。雙框架以離線交易替身驗證併發與回復。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>以權威同教會交易協調請假單的業務流程，不直接呼叫網路或產生跨請求生命週期。</summary>
public sealed class LeaveRequestService
{
    private const int MaximumOverlapCandidates = 1024;
    private readonly ILeaveAuthority authority;
    private readonly LeaveCalculator calculator;

    /// <summary>注入同教會權威及純日曆計算器，連線與交易只由權威擁有。</summary>
    public LeaveRequestService(ILeaveAuthority authority, LeaveCalculator calculator)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.calculator = calculator ?? throw new ArgumentNullException(nameof(calculator));
    }

    /// <summary>提交具伺服器索引的申請；原案相同以已授權快照讀回，衝突或額度不足不留下部分資料。</summary>
    public Task<LeaveRequestSnapshot> SubmitAsync(LeaveActorScope actor, LeaveApplication application, CancellationToken cancellationToken = default)
    {
        actor.Validate();
        LeaveCalculator.ValidateInterval(application.StartsAtLocal, application.EndsAtLocal);
        if (!IsIdentifier(application.RequestKey, 128) || !IsIdentifier(application.LeaveTypeCode, 64) ||
            application.DeputyContactId == Guid.Empty || application.DeputyContactId == actor.ContactId)
            throw new LeaveRuleException(LeaveRuleFailure.InvalidInput);

        var requestId = DeterministicGuid.Create("goodshepherd.leave.request", actor.TenantId, actor.ContactId, application.RequestKey);
        return authority.ExecuteAsync(actor.TenantId, transaction => Submit(transaction, actor, application, requestId), cancellationToken);
    }

    /// <summary>以每次重新驗證的教會、員工資格與當案讀取權取回已提交完整案單；隱藏其他教會及未授權案的存在性。</summary>
    public Task<LeaveRequestSnapshot?> GetAsync(LeaveActorScope actor, Guid requestId, CancellationToken cancellationToken = default)
    {
        actor.Validate();
        if (requestId == Guid.Empty) throw new LeaveRuleException(LeaveRuleFailure.InvalidInput);

        return authority.ExecuteAsync<LeaveRequestSnapshot?>(actor.TenantId, transaction =>
        {
            ValidateTransactionScope(transaction, actor.TenantId);
            if (!transaction.IsAttendanceEnabled()) return null;
            var request = transaction.FindRequest(requestId);
            if (request is null) return null;
            ValidateRequestScope(request, actor.TenantId, requestId);
            return transaction.IsEmployee(request.ApplicantContactId) && transaction.CanReadRequest(actor.ContactId, request)
                ? request : null;
        }, cancellationToken);
    }

    /// <summary>查驗 F9 決定目前可接受或已提交，供 Web 預覽；決定時仍重驗權限、階段、原內容和版本。</summary>
    public Task<LeaveDecisionReadiness> ValidateDecisionAsync(LeaveActorScope actor, LeaveApprovalDecision decision,
        CancellationToken cancellationToken = default)
    {
        actor.Validate();
        ValidateDecision(decision);
        return authority.ExecuteAsync(actor.TenantId, transaction =>
            ReadDecision(transaction, actor, decision).Readiness, cancellationToken);
    }

    /// <summary>在權威交易套用已驗 F9 決定，CAS、收據、額度和所有續送意圖同批提交。</summary>
    public Task<LeaveRequestSnapshot> DecideAsync(LeaveActorScope actor, LeaveApprovalDecision decision,
        CancellationToken cancellationToken = default)
    {
        actor.Validate();
        ValidateDecision(decision);
        return authority.ExecuteAsync(actor.TenantId, transaction => Decide(transaction, actor, decision), cancellationToken);
    }

    /// <summary>檢查有界 ASCII 欄位，不接受空白、控制字元、大小寫規格外字元或格式化字元。</summary>
    internal static bool IsIdentifier(string? value, int maxLength)
    {
        if (value is null || value.Length == 0 || value.Length > maxLength) return false;
        foreach (var character in value)
        {
            if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
                return false;
        }
        return true;
    }

    /// <summary>核對權威組合的租戶範圍，避免讀寫另一租戶，不將回傳資料視為額外授權。</summary>
    internal static void ValidateTransactionScope(ILeaveTransaction transaction, Guid tenantId)
    {
        if (transaction.TenantId != tenantId)
            throw new InvalidOperationException("The leave authority returned an invalid transaction scope.");
    }

    /// <summary>核對資料來源傳回的當案正式身分及教會，若錯置即拒絕整批。</summary>
    internal static void ValidateRequestScope(LeaveRequestSnapshot request, Guid tenantId, Guid requestId)
    {
        if (request.TenantId != tenantId || request.Id != requestId)
            throw new InvalidOperationException("The leave authority returned an invalid request scope.");
    }

    /// <summary>在同教會操作內各自保存排班與行事曆的投影意圖，兩個消費集合使用不同正式意圖 ID。</summary>
    internal static void StageDateProjection(ILeaveTransaction transaction, LeaveRequestSnapshot request, LeaveRequestDay day, bool remove)
    {
        var blockedId = DeterministicGuid.Create("goodshepherd.leave.blocked-date", request.TenantId, request.Id, day.Id, remove);
        var eventId = DeterministicGuid.Create("goodshepherd.leave.calendar-date", request.TenantId, request.Id, day.Id, remove);
        var scope = request.CalendarScope;
        var source = new CalendarSource(CalendarSourceKind.ApprovedLeave, day.Id);
        var date = ChurchDate.FromDateOnly(day.LocalDate);
        var blocked = new BlockedDateChange(scope, source, date, date, request.Version, Active: !remove);

        // 投影只使用已提交的請假區間與原教會時區。私有事件不帶假別、原因或附件資訊。
        var starts = request.StartsAtLocal > day.LocalDate ? request.StartsAtLocal : day.LocalDate;
        var ends = request.EndsAtLocal.Date == day.LocalDate ? request.EndsAtLocal : day.LocalDate.AddDays(1);
        var status = remove ? CalendarEventStatus.Cancelled : CalendarEventStatus.Scheduled;
        var calendar = new CalendarEventChange(scope, source, CalendarEventType.Personal, CalendarAudience.Self, "請假",
            new LocalDateTimeOfChurch(starts, scope.IanaTimeZoneId), new LocalDateTimeOfChurch(ends, scope.IanaTimeZoneId),
            request.Version, status);
        var blockedIntent = new LeaveScheduleIntent<BlockedDateChange>(blockedId, request.Id, blocked);
        var calendarIntent = new LeaveScheduleIntent<CalendarEventChange>(eventId, request.Id, calendar);
        // 正式 D365 adapter 以同列雙子狀態降低終關操作數；舊資料端仍可逐列讀取，維持向後相容。
        if (transaction is ICombinedLeaveProjectionTransaction combined)
            combined.StageCombinedProjection(new CombinedLeaveProjectionIntent(blockedIntent, calendarIntent));
        else
        {
            transaction.StageBlockedDate(blockedIntent);
            transaction.StageCalendarEvent(calendarIntent);
        }
    }

    /// <summary>先驗本人與重送，再完整建立新案，先前撤銷的代理資格不會修改已成立的同案收據。</summary>
    private LeaveRequestSnapshot Submit(ILeaveTransaction transaction, LeaveActorScope actor, LeaveApplication application, Guid requestId)
    {
        ValidateTransactionScope(transaction, actor.TenantId);
        if (!transaction.IsAttendanceEnabled() || !transaction.IsEmployee(actor.ContactId))
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);

        var existing = transaction.FindRequest(requestId);
        if (existing is not null)
        {
            ValidateRequestScope(existing, actor.TenantId, requestId);
            if (existing.ApplicantContactId != actor.ContactId || existing.DeputyContactId != application.DeputyContactId ||
                !string.Equals(existing.LeaveTypeCode, application.LeaveTypeCode, StringComparison.Ordinal) ||
                existing.StartsAtLocal != application.StartsAtLocal || existing.EndsAtLocal != application.EndsAtLocal)
                throw new LeaveRuleException(LeaveRuleFailure.RequestKeyConflict);
            return existing;
        }

        if (!transaction.IsEmployee(application.DeputyContactId))
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);
        var policy = transaction.FindActiveLeaveType(application.LeaveTypeCode)
            ?? throw new LeaveRuleException(LeaveRuleFailure.Unavailable);
        policy.Validate();
        if (!string.Equals(policy.Code, application.LeaveTypeCode, StringComparison.Ordinal))
            throw new InvalidOperationException("The authority returned an invalid leave policy.");

        VerifyConflicts(transaction, actor, application);
        var calendar = transaction.ReadCalendar(actor.ContactId, application.StartsAtLocal, application.EndsAtLocal)
            ?? throw new LeaveRuleException(LeaveRuleFailure.CalendarUnavailable);
        var calculatedDays = calculator.Calculate(application.StartsAtLocal, application.EndsAtLocal, calendar);
        var days = new LeaveRequestDay[calculatedDays.Count];
        for (int index = 0; index < days.Length; index++)
        {
            var item = calculatedDays[index];
            var dayId = DeterministicGuid.Create("goodshepherd.leave.detail", actor.TenantId, requestId, item.LocalDate);
            days[index] = new LeaveRequestDay(dayId, item.LocalDate, item.Minutes);
        }

        var request = new LeaveRequestSnapshot(requestId, actor.TenantId, actor.ContactId, application.DeputyContactId,
            policy, application.StartsAtLocal, application.EndsAtLocal, LeaveRequestStatus.Pending, LeaveApprovalStage.Deputy, 1, days,
            transaction.ReadCalendarScope(actor.ContactId));
        if (request.TotalMinutes == 0 || request.TotalMinutes % policy.MinimumMinutes != 0)
            throw new LeaveRuleException(LeaveRuleFailure.InvalidDuration);

        VerifyBalance(transaction, request);
        transaction.CreateRequest(request);
        StageApproval(transaction, request);
        transaction.AppendAudit(new LeaveAuditEntry(DeterministicGuid.Create("goodshepherd.leave.submitted", request.Id),
            actor.TenantId, actor.ContactId, request.Id, LeaveAuditKind.Submitted));
        return request;
    }

    /// <summary>檢查同工自身請假重疊或代理人在相同時段請假，包括互為代理；資料錯置及重複正式 ID 都拒絕。</summary>
    private static void VerifyConflicts(ILeaveTransaction transaction, LeaveActorScope actor, LeaveApplication application)
    {
        var rows = transaction.ReadOverlappingRequests(actor.ContactId, application.DeputyContactId,
            application.StartsAtLocal, application.EndsAtLocal);
        if (rows is null || rows.Count > MaximumOverlapCandidates)
            throw new InvalidOperationException("The authority did not return a bounded overlap result.");

        var ids = new HashSet<Guid>();
        bool conflict = false;
        foreach (var row in rows)
        {
            if (row is null || row.TenantId != actor.TenantId || !ids.Add(row.Id) || row.Status == LeaveRequestStatus.Rejected ||
                row.StartsAtLocal >= application.EndsAtLocal || row.EndsAtLocal <= application.StartsAtLocal ||
                (row.ApplicantContactId != actor.ContactId && row.ApplicantContactId != application.DeputyContactId &&
                 row.DeputyContactId != actor.ContactId && row.DeputyContactId != application.DeputyContactId))
                throw new InvalidOperationException("The authority returned invalid overlap data.");

            conflict |= row.ApplicantContactId == actor.ContactId ||
                row.ApplicantContactId == application.DeputyContactId || row.DeputyContactId == actor.ContactId;
        }
        if (conflict) throw new LeaveRuleException(LeaveRuleFailure.Conflict);
    }

    /// <summary>有管理額度的假別在提交及最後核准前重驗同教會餘額，避免兩個待決案同時超額。</summary>
    private static void VerifyBalance(ILeaveTransaction transaction, LeaveRequestSnapshot request)
    {
        if (request.Policy.TracksBalance && request.TotalMinutes > 0 &&
            transaction.ReadBalanceMinutes(request.ApplicantContactId, request.LeaveTypeCode) < request.TotalMinutes)
            throw new LeaveRuleException(LeaveRuleFailure.InsufficientBalance);
    }

    /// <summary>判別 F9 決定的原始識別及版本，無效輸入不以猜測進入資料層。</summary>
    private static void ValidateDecision(LeaveApprovalDecision decision)
    {
        if (decision.RequestId == Guid.Empty || decision.ApprovalId == Guid.Empty || decision.ExpectedVersion <= 0)
            throw new LeaveRuleException(LeaveRuleFailure.InvalidInput);
    }

    /// <summary>同時檢查業務案單、F9 狀態、目前權限、原始收據及 CAS 版本。重送的不同決定一律拒絕。</summary>
    private static (LeaveRequestSnapshot Request, LeaveDecisionReadiness Readiness) ReadDecision(
        ILeaveTransaction transaction, LeaveActorScope actor, LeaveApprovalDecision decision)
    {
        ValidateTransactionScope(transaction, actor.TenantId);
        if (!transaction.IsAttendanceEnabled())
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);

        var request = transaction.FindRequest(decision.RequestId)
            ?? throw new LeaveRuleException(LeaveRuleFailure.Unavailable);
        ValidateRequestScope(request, actor.TenantId, decision.RequestId);
        if (!transaction.IsEmployee(request.ApplicantContactId) || request.ApplicantContactId == actor.ContactId)
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);

        var receipt = transaction.FindF9Decision(decision.ApprovalId);
        var stage = receipt?.Stage ?? request.Stage;
        if (stage == LeaveApprovalStage.Deputy && (request.DeputyContactId != actor.ContactId || !transaction.IsEmployee(actor.ContactId)) ||
            !transaction.CanApplyF9Decision(actor.ContactId, request, stage, decision))
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);

        if (receipt is { } applied)
        {
            if (applied.TenantId != actor.TenantId || applied.ContactId != actor.ContactId || applied.Decision != decision)
                throw new LeaveRuleException(LeaveRuleFailure.StaleDecision);
            return (request, LeaveDecisionReadiness.AlreadyApplied);
        }
        if (request.Status != LeaveRequestStatus.Pending || request.Version != decision.ExpectedVersion)
            throw new LeaveRuleException(LeaveRuleFailure.StaleDecision);
        return (request, LeaveDecisionReadiness.Ready);
    }

    /// <summary>以當前核准關卡重驗與 CAS，寫入原決定收據、終關或續關意圖，並保留原核准編號稽核。</summary>
    private static LeaveRequestSnapshot Decide(ILeaveTransaction transaction, LeaveActorScope actor, LeaveApprovalDecision decision)
    {
        var (request, readiness) = ReadDecision(transaction, actor, decision);
        if (readiness == LeaveDecisionReadiness.AlreadyApplied) return request;

        var nextStage = NextStage(request, decision.Approved);
        var status = nextStage != LeaveApprovalStage.Closed ? LeaveRequestStatus.Pending :
            decision.Approved ? LeaveRequestStatus.Approved : LeaveRequestStatus.Rejected;
        if (status == LeaveRequestStatus.Approved) VerifyBalance(transaction, request);

        var updated = request.Next(status, nextStage, request.Days);
        if (!transaction.TryUpdateRequest(updated, decision.ExpectedVersion))
            throw new LeaveRuleException(LeaveRuleFailure.StaleDecision);

        transaction.RecordF9Decision(new LeaveF9DecisionReceipt(actor.TenantId, actor.ContactId, request.Stage, decision));
        transaction.AppendAudit(new LeaveAuditEntry(DeterministicGuid.Create("goodshepherd.leave.decided", request.TenantId,
            decision.ApprovalId), actor.TenantId, actor.ContactId, request.Id, LeaveAuditKind.Decided));

        if (status == LeaveRequestStatus.Pending)
            StageApproval(transaction, updated);
        else
            StageClose(transaction, updated);

        return updated;
    }

    /// <summary>代理通過後交直屬主管，主管通過且達版本門檻才轉第二層，退回直接結案。</summary>
    private static LeaveApprovalStage NextStage(LeaveRequestSnapshot request, bool approved)
    {
        if (!approved) return LeaveApprovalStage.Closed;
        if (request.Stage == LeaveApprovalStage.Deputy) return LeaveApprovalStage.Supervisor;
        if (request.Stage == LeaveApprovalStage.Supervisor && request.Policy.SecondApprovalThresholdMinutes is int threshold &&
            request.TotalMinutes >= threshold)
            return LeaveApprovalStage.SecondApprover;
        return LeaveApprovalStage.Closed;
    }

    /// <summary>記錄同案同關唯一的建卡意圖；權威提交後再交 F9，沒有明文憑證或活躍卡片保存在核心。</summary>
    private static void StageApproval(ILeaveTransaction transaction, LeaveRequestSnapshot request)
    {
        var id = DeterministicGuid.Create("goodshepherd.leave.f9.stage", request.TenantId, request.Id, (int)request.Stage);
        transaction.StageApproval(new LeaveF9ApprovalIntent(id, request.TenantId, request.Id, request.Stage, request.Version));
    }

    /// <summary>核准才逐日扣款與封鎖服事，任一結案結果保存原申請人的同案唯一通知。</summary>
    private static void StageClose(ILeaveTransaction transaction, LeaveRequestSnapshot request)
    {
        bool approved = request.Status == LeaveRequestStatus.Approved;
        if (approved)
        {
            foreach (var day in request.Days)
            {
                if (day.Minutes == 0) continue;
                transaction.AppendLedgerEntry(LeaveLedgerService.ForRequestDay(request, day, LeaveLedgerKind.Use));
                StageDateProjection(transaction, request, day, remove: false);
            }
        }
        var id = DeterministicGuid.Create("goodshepherd.leave.closed", request.TenantId, request.Id);
        transaction.StageNotification(new LeaveNotificationIntent(id, request.TenantId, request.Id, request.ApplicantContactId,
            approved ? LeaveNotificationKind.Approved : LeaveNotificationKind.Rejected));
    }
}
