/*
 * 檔案整體說明
 *
 * 目的與定位：依 GS-D7 由同教會管理員手動登記颱風停班；精確歸零當日明細，退回已扣除的時數。
 * 主要功能與流程：在唯一教會與日期交易內檢查職能、既有回執、案單版本及原始分錄，將額度、日期撤回、
 * 稽核與 F5 通知意圖一起提交。未核准案的明細歸零但不憑空給予額度。
 * 使用邊界與維護：權威只讀取該教會及指定日期資料，管理員權限即時查驗。服務不擁有連線或背景傳輸。
 * 失敗與驗證：來源重複、原分錄不符或任一階段故障即整批回復；離線替身驗證回復、重送及時數相符。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>已提交的具名日期回執，重送回原收據並附重送標記。</summary>
/// <param name="LocalDate">停班的教會牆上日期。</param>
/// <param name="AffectedRequests">此日被調整的既有申請數。</param>
/// <param name="ReturnedMinutes">由已扣款案實際回補的分鐘。</param>
/// <param name="AlreadyRegistered">本次讀回既有交易結果。</param>
public readonly record struct TyphoonDayResult(DateTime LocalDate, int AffectedRequests, long ReturnedMinutes, bool AlreadyRegistered)
{
    /// <summary>換算供畫面顯示的退還時數，不作為入帳單位。</summary>
    public decimal ReturnedHours => ReturnedMinutes / 60m;
}

/// <summary>同教會 GS-D7 管理員的手動停班入口，不連氣象來源或發送通知。</summary>
public sealed class TyphoonDayService
{
    private const int MaximumCandidates = 1024;
    private readonly ILeaveAuthority authority;

    /// <summary>借用由主機提供的權威交易，呼叫一次即釋放操作所有資源。</summary>
    public TyphoonDayService(ILeaveAuthority authority) =>
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));

    /// <summary>依教會及牆上日期一次按權威結果登記停班，重送回舊案數與舊分鐘，無重複分錄或推播。</summary>
    public Task<TyphoonDayResult> RegisterAsync(LeaveActorScope actor, DateTime localDate, CancellationToken cancellationToken = default)
    {
        actor.Validate();
        if (!LeaveCalculator.IsLocalDate(localDate)) throw new LeaveRuleException(LeaveRuleFailure.InvalidInput);

        return authority.ExecuteAsync(actor.TenantId, transaction => Register(transaction, actor, localDate), cancellationToken);
    }

    /// <summary>先完整驗證受影響日期集合及原扣款，再提交每筆更正、原子日回執與同一稽核意圖。</summary>
    private static TyphoonDayResult Register(ILeaveTransaction transaction, LeaveActorScope actor, DateTime date)
    {
        LeaveRequestService.ValidateTransactionScope(transaction, actor.TenantId);
        if (!transaction.IsAttendanceEnabled() || !transaction.CanRegisterTyphoon(actor.ContactId))
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);

        if (transaction.FindTyphoonDay(date) is { } existing)
        {
            if (existing.LocalDate != date || existing.AffectedRequests is < 0 or > MaximumCandidates ||
                existing.ReturnedMinutes < 0 || existing.ReturnedMinutes > existing.AffectedRequests * 480L)
                throw new InvalidOperationException("The authority returned an invalid typhoon day.");
            return existing with { AlreadyRegistered = true };
        }

        var candidates = ReadCandidates(transaction, actor.TenantId, date);
        long returnedMinutes = 0;
        foreach (var candidate in candidates)
            returnedMinutes += Adjust(transaction, actor, candidate.Request, candidate.Day, candidate.DayIndex);

        var result = new TyphoonDayResult(date, candidates.Length, returnedMinutes, AlreadyRegistered: false);
        transaction.RegisterTyphoonDay(result);
        transaction.AppendAudit(new LeaveAuditEntry(DeterministicGuid.Create("goodshepherd.leave.typhoon.day", actor.TenantId, date),
            actor.TenantId, actor.ContactId, null, LeaveAuditKind.TyphoonRegistered, date));
        return result;
    }

    /// <summary>以正式 ID 驗證候選，只接受同教會待審或核准且包含指定正分鐘明細的請假案。</summary>
    private static (LeaveRequestSnapshot Request, LeaveRequestDay Day, int DayIndex)[] ReadCandidates(
        ILeaveTransaction transaction, Guid tenantId, DateTime date)
    {
        var rows = transaction.ReadTyphoonCandidates(date);
        if (rows is null || rows.Count > MaximumCandidates)
            throw new InvalidOperationException("The authority did not return a bounded typhoon result.");

        var identities = new HashSet<Guid>();
        var candidates = new (LeaveRequestSnapshot, LeaveRequestDay, int)[rows.Count];
        for (int index = 0; index < candidates.Length; index++)
        {
            var request = rows[index];
            if (request is null || request.TenantId != tenantId || !identities.Add(request.Id) ||
                request.Status == LeaveRequestStatus.Rejected)
                throw new InvalidOperationException("The authority returned invalid typhoon candidates.");

            int dayIndex = (date - request.StartsAtLocal.Date).Days;
            if (dayIndex < 0 || dayIndex >= request.Days.Count || request.Days[dayIndex].Minutes <= 0)
                throw new InvalidOperationException("The authority returned an invalid typhoon detail.");

            var day = request.Days[dayIndex];
            if (request.Status == LeaveRequestStatus.Approved)
            {
                var debit = LeaveLedgerService.ForRequestDay(request, day, LeaveLedgerKind.Use);
                if (transaction.FindLedgerEntry(debit.Id) != debit)
                    throw new InvalidOperationException("The original booked leave minutes could not be verified.");
            }
            candidates[index] = (request, day, dayIndex);
        }
        return candidates;
    }

    /// <summary>保留正式明細主鍵將指定日歸零。核准案精確退還原扣除、撤回指定日投影並保存通知。</summary>
    private static int Adjust(ILeaveTransaction transaction, LeaveActorScope actor, LeaveRequestSnapshot request,
        LeaveRequestDay day, int dayIndex)
    {
        var days = new LeaveRequestDay[request.Days.Count];
        for (int index = 0; index < days.Length; index++)
            days[index] = request.Days[index];
        days[dayIndex] = day with { Minutes = 0 };

        var updated = request.Next(request.Status, request.Stage, days);
        if (!transaction.TryUpdateRequest(updated, request.Version))
            throw new LeaveRuleException(LeaveRuleFailure.StaleDecision);

        int returned = 0;
        if (request.Status == LeaveRequestStatus.Approved)
        {
            transaction.AppendLedgerEntry(LeaveLedgerService.ForRequestDay(request, day, LeaveLedgerKind.Return));
            LeaveRequestService.StageDateProjection(transaction, updated, day, remove: true);
            returned = day.Minutes;
        }
        transaction.StageNotification(new LeaveNotificationIntent(
            DeterministicGuid.Create("goodshepherd.leave.typhoon.notice", request.TenantId, request.Id, day.Id),
            request.TenantId, request.Id, request.ApplicantContactId, LeaveNotificationKind.Typhoon, day.LocalDate, returned));
        transaction.AppendAudit(new LeaveAuditEntry(
            DeterministicGuid.Create("goodshepherd.leave.typhoon.adjustment", request.TenantId, request.Id, day.Id),
            actor.TenantId, actor.ContactId, request.Id, LeaveAuditKind.TyphoonAdjusted, day.LocalDate, returned));
        return returned;
    }
}
