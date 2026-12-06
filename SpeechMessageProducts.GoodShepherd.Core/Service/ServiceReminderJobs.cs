/*
檔案整體說明
目的與定位：G3-3 已核實邀請的第 3、6 日催覆計算，提交同一個原 invitation 給目前權威 owner。
主要功能與流程：把伺服器讀回的 UTC 邀請時點和到期／服事開始瞬間換算至已驗教會時區。
可用時間不足七日才把 3/7、6/7 的絕對偏移等比壓縮，將結果轉回 UTC 並只保留到硬期限之前；
本輪先備使用交接指定的等比方案，與 v1.2 所載「每日」敘述不同。
使用邊界與維護：同一 invitation、員工、教會、組織及催覆期只產一鍵；owner 逐次重驗目前仍待回覆並已授權。
第一次發送及未知對帳只交 IServiceNotificationOwner 同一入口，worker 必須依正式原事件回讀，禁止在 F4/F5 外
保存收件人、換鍵、擴收件人或自建 queue。取消交付交易入口；沒有 timer 或跨呼叫狀態。
雙目標測試覆蓋 DST、期限、同鍵與跨教會，結果為合成通知計畫而非 LINE 實際發送。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>第 3／6 日提醒或 D-3／D-1 摘要的固定伺服器通知用途。</summary>
public enum ServiceNoticeKind
{
    /// <summary>目前原待覆邀請的第三日催覆。</summary>
    FirstReminder = 1,
    /// <summary>目前原待覆邀請的第六日催覆。</summary>
    SecondReminder = 2,
    /// <summary>班表日前第三日的管理員摘要。</summary>
    AdminSummary = 3,
    /// <summary>班表日前一日已接受同工的完整 roster。</summary>
    AcceptedRoster = 4
}

/// <summary>單一正式原作業的投遞業務鍵，含完整教會、Contact、邀請／名額及用途。</summary>
/// <param name="Person">已驗證的組織、教會、個人與時區。</param>
/// <param name="SourceId">正式 invitation ID 或排班／名額 ID。</param>
/// <param name="Kind">固定通知目的。</param>
public readonly record struct ServiceNotificationKey(CalendarScope Person, Guid SourceId, ServiceNoticeKind Kind)
{
    /// <summary>正式通知儲存使用的確定 UUID；同人同事件同類重播不可換鍵擴展。</summary>
    public Guid GetEventId()
    {
        Person.Validate();
        if (SourceId == Guid.Empty || Kind is < ServiceNoticeKind.FirstReminder or > ServiceNoticeKind.AcceptedRoster)
            throw new ArgumentException("服事通知缺正式人員、來源或用途。");
        return DeterministicGuid.Create("Gs2.Service.Notification.v1", Person.OrganizationId, Person.ChurchId,
            Person.ContactId, SourceId, (int)Kind);
    }
}

/// <summary>權威通知 owner 在送出前再次授權的純值意圖。排班顯示名單由呼叫端按核准受眾投影。</summary>
/// <param name="Key">原業務事件及已驗證本人。</param>
/// <param name="DueAtUtc">原排程的 UTC 瞬間。</param>
/// <param name="Roster">管理摘要或已接受完整名單；普通催覆保持空。</param>
public sealed record ServiceNotificationIntent(ServiceNotificationKey Key, DateTimeOffset DueAtUtc,
    IReadOnlyList<ServiceRosterLine> Roster)
{
    /// <summary>只輸出型別摘要，避免展開名單。</summary>
    public override string ToString() => nameof(ServiceNotificationIntent);
}

/// <summary>F4/F5 唯一交付邊界，以完整原事件重驗，目前只接受同操作鍵查回或新提交。</summary>
public interface IServiceNotificationOwner
{
    /// <summary>重讀正式教會、個人或管理員權限及原作業，再原子保留／送出或查回。不明只能沿相同 Key 查證。</summary>
    Task<ServiceNoticeOutcome> DeliverOrReadBackAsync(ServiceNotificationIntent intent, CancellationToken cancellationToken);
}

/// <summary>既有原業務事件派送／查回的封閉結果。</summary>
public enum ServiceNoticeOutcome
{
    /// <summary>同原事件已確定接受。</summary>
    Accepted = 1,
    /// <summary>已知尚未投遞或權限被撤回。</summary>
    NoWork = 2,
    /// <summary>原提交結果不明，只能沿同一 key 續查。</summary>
    ReconciliationRequired = 3
}

/// <summary>由權威接受流程提供的一次 invitation 快照，不能由 HTTP／排程本文自行組裝。</summary>
/// <param name="Person">當時及當下皆需重驗的正式受邀者。</param>
/// <param name="InvitationId">已派送原邀請正式列主鍵。</param>
/// <param name="SlotId">邀請所屬正式名額，與候選順位無關。</param>
/// <param name="IssuedAtUtc">服務端首次接受邀請意圖的 UTC 瞬間。</param>
/// <param name="ExpiresAtUtc">同一邀請的正式回覆期限。</param>
/// <param name="ServiceStartsAtUtc">該正式名額的 UTC 服事起點。</param>
/// <param name="SourceVersion">邀請的正式來源版本。</param>
/// <param name="Authorized">讀取時受權同工與租戶都已核對；送出前 owner 仍須重驗。</param>
/// <param name="IsCurrentPending">同一原邀請目前仍待回覆。</param>
public sealed record ServiceReminderInvitation(CalendarScope Person, Guid InvitationId, Guid SlotId,
    DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc, DateTimeOffset ServiceStartsAtUtc,
    long SourceVersion, bool Authorized, bool IsCurrentPending)
{
    /// <summary>一般診斷摘要不包含受邀人與原名額。</summary>
    public override string ToString() => nameof(ServiceReminderInvitation);
}

/// <summary>以已驗邀請快照和明確 UTC 時鐘算兩期催覆；時間及執行結果都交原通知 owner。</summary>
public static class ServiceReminderJobs
{
    /// <summary>回傳最多兩個提醒鍵，依當地牆上時間計算，短期限以 3/7、6/7 的有效窗口精確等比壓縮。</summary>
    public static IReadOnlyList<ServiceNotificationIntent> Plan(ServiceReminderInvitation invitation, IChurchClock clock,
        CancellationToken cancellationToken)
    {
#if NETFRAMEWORK
        if (invitation is null) throw new ArgumentNullException(nameof(invitation));
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(clock);
#endif
        cancellationToken.ThrowIfCancellationRequested();
        invitation.Person.Validate();
        if (invitation.InvitationId == Guid.Empty || invitation.SlotId == Guid.Empty || invitation.SourceVersion <= 0 ||
            invitation.IssuedAtUtc.Offset != TimeSpan.Zero || invitation.ExpiresAtUtc.Offset != TimeSpan.Zero ||
            invitation.ServiceStartsAtUtc.Offset != TimeSpan.Zero || invitation.IssuedAtUtc == default ||
            invitation.ExpiresAtUtc <= invitation.IssuedAtUtc || invitation.ServiceStartsAtUtc <= invitation.IssuedAtUtc)
            throw new ArgumentException("服事 invitation 時間、本人或正式識別無效。", nameof(invitation));
        if (!invitation.Authorized || !invitation.IsCurrentPending)
            return Array.Empty<ServiceNotificationIntent>();

        var localIssued = clock.ToChurchTime(invitation.IssuedAtUtc.UtcDateTime, invitation.Person.IanaTimeZoneId);
        var localSevenDays = ToUtc(localIssued.AddDays(7), invitation.Person.IanaTimeZoneId, clock);
        var hardEnd = HardDeadline(invitation);
        var compressed = hardEnd < localSevenDays;
        var availableTicks = (hardEnd - invitation.IssuedAtUtc).Ticks;
        var plans = new List<ServiceNotificationIntent>(2);
        Add(ServiceNoticeKind.FirstReminder, 3);
        Add(ServiceNoticeKind.SecondReminder, 6);
        return Array.AsReadOnly(plans.ToArray());

        void Add(ServiceNoticeKind kind, int day)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var instant = compressed
                ? invitation.IssuedAtUtc.AddTicks(availableTicks * day / 7)
                : ToUtc(localIssued.AddDays(day), invitation.Person.IanaTimeZoneId, clock);
            if (instant <= invitation.IssuedAtUtc || instant >= hardEnd ||
                plans.Count > 0 && plans[plans.Count - 1].DueAtUtc == instant)
                return;
            var key = new ServiceNotificationKey(invitation.Person, invitation.InvitationId, kind);
            plans.Add(new ServiceNotificationIntent(key, instant, Array.Empty<ServiceRosterLine>()));
        }
    }

    /// <summary>工作只在原 UTC 時點到達時交原事件 owner；結果未知不生成另一個收件鍵。</summary>
    public static async Task<ServiceNoticeOutcome> DispatchAsync(ServiceReminderInvitation invitation, ServiceNoticeKind kind,
        IChurchClock clock, IServiceNotificationOwner owner, CancellationToken cancellationToken)
    {
#if NETFRAMEWORK
        if (clock is null) throw new ArgumentNullException(nameof(clock));
        if (owner is null) throw new ArgumentNullException(nameof(owner));
#else
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(owner);
#endif
        cancellationToken.ThrowIfCancellationRequested();
        var plans = Plan(invitation, clock, cancellationToken);
        var now = clock.UtcNow;
        if (now >= HardDeadline(invitation)) return ServiceNoticeOutcome.NoWork;

        foreach (var plan in plans)
        {
            if (plan.Key.Kind != kind || now < plan.DueAtUtc) continue;
            cancellationToken.ThrowIfCancellationRequested();
            return await owner.DeliverOrReadBackAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        return ServiceNoticeOutcome.NoWork;
    }

    /// <summary>已確認的 UTC 回覆期限與服事開始時點取較早值，避免晚到工作產生新派送。</summary>
    private static DateTimeOffset HardDeadline(ServiceReminderInvitation invitation) =>
        invitation.ExpiresAtUtc <= invitation.ServiceStartsAtUtc ? invitation.ExpiresAtUtc : invitation.ServiceStartsAtUtc;

    /// <summary>用共用時鐘驗教會牆上時間，DST 模糊或無效時不猜測 UTC。</summary>
    private static DateTimeOffset ToUtc(DateTime wallTime, string timeZone, IChurchClock clock)
    {
        var utc = clock.ToUtc(new LocalDateTimeOfChurch(wallTime, timeZone));
        if (utc.Kind != DateTimeKind.Utc) throw new InvalidOperationException("教會時鐘未回 UTC。");
        return new DateTimeOffset(utc);
    }
}
