/*
檔案整體說明
目的與定位：G3-3 D-3 管理摘要和 D-1 已接受者完整名單的時點與受眾核心。
主要功能與流程：依正式發布班表的教會當地排定日期，將 D-3／D-1 和明確 Host 發送牆上時間轉 UTC。
D-3 只可交目前有權的排班管理者，依缺口在前列出完整 roster；D-1 只交正式已接受者及完整已接受名單，
本人名額置頂，兩份都核對整表，通知列重新投影為僅在當次可見的完整快照。
使用邊界與維護：host 提供每位目前受權對象的已讀快照，writer 按通知鍵、列版本、權限與 Channel 原子保存。
未知要沿相同本人、班表、用途鍵回讀，不能改投其他人或另一 Channel。Roster 純值最多二百列，離開方法後釋放；
每列顯示名稱最多一百字且不得含控制字元，避免通知內容無界膨脹或注入格式控制值；
沒有背景工作、隊列、憑證或長期名單快取。緩存與授權彼此獨立，正式宿主需重驗本次角色。
測試使用合成列驗證教會日界、缺口次序、本人欄標記及失敗關閉，不連 D365、F4 或 LINE。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>正式排班清冊的組織、教會及明確 IANA 時區。管理者與受邀者權限另依本次正式 Contact 驗證。</summary>
/// <param name="OrganizationId">部署驗證的唯一正式組織。</param>
/// <param name="ChurchId">部署驗證之組織內的正式教會。</param>
/// <param name="IanaTimeZoneId">Host 已核對的教會 IANA。</param>
public readonly record struct ServiceScheduleScope(Guid OrganizationId, Guid ChurchId, string IanaTimeZoneId)
{
    /// <summary>驗證不包含使用者屬性的排班基礎範圍及共用時區白名單。</summary>
    public void Validate()
    {
        if (OrganizationId == Guid.Empty || ChurchId == Guid.Empty)
            throw new ArgumentException("服事班表缺少正式組織或教會。");
        _ = new LocalDateTimeOfChurch(default, IanaTimeZoneId);
    }

    /// <summary>一般診斷不展開教會識別。</summary>
    public override string ToString() => nameof(ServiceScheduleScope);
}

/// <summary>摘要區分草稿、待回覆、已接受、遞補中、缺口、已完成與已取消。</summary>
public enum ServiceRosterState
{
    /// <summary>尚未正式發布的個別草稿名額，不進任一通知。</summary>
    Draft = 1,
    /// <summary>仍有正式邀請等待同工回覆。</summary>
    Pending = 2,
    /// <summary>同工正式接受本次邀請。</summary>
    Accepted = 3,
    /// <summary>名額正在依原核准順位遞補。</summary>
    Replacing = 4,
    /// <summary>正式候選已耗盡，管理摘要仍需顯示缺口。</summary>
    Gap = 5,
    /// <summary>服務已完成。</summary>
    Completed = 6,
    /// <summary>管理員取消名額。</summary>
    Cancelled = 7
}

/// <summary>單一班表的必要正式資料及整份名額列快照。</summary>
/// <param name="Scope">排班正式組織、教會與時區。</param>
/// <param name="ScheduleId">正式班表主鍵。</param>
/// <param name="ServiceStartsAtUtc">該班表的正式 UTC 服事時點。</param>
/// <param name="SourceVersion">正式行事曆或排班來源版本。</param>
/// <param name="Published">目前是否由管理員正式發布。</param>
/// <param name="Rows">排班端點一次讀取的同版完整名額清冊。</param>
/// <param name="HasMore">候選來源尚有後續資料時為真。</param>
public sealed record ServiceSummarySchedule(ServiceScheduleScope Scope, Guid ScheduleId,
    DateTimeOffset ServiceStartsAtUtc, long SourceVersion, bool Published,
    IReadOnlyList<ServiceRosterLine> Rows, bool HasMore);

/// <summary>權威名額驗證後的通知投影，額外標示本人項目，供原受眾使用。</summary>
/// <param name="Scope">原名額的已驗教會。</param>
/// <param name="ScheduleId">原班表正式識別。</param>
/// <param name="SlotId">原名額正式識別。</param>
/// <param name="RoleId">該名額的正式項目識別。</param>
/// <param name="RoleName">在原授權範圍的項目顯示名。</param>
/// <param name="State">原名額狀態。</param>
/// <param name="AcceptedContactId">已接受同工的正式 Contact，未接受不顯示人員。</param>
/// <param name="AcceptedName">於同一已授權受眾可公開的顯示名。</param>
/// <param name="ArrivalAtUtc">本人或清冊的正式 UTC 到場時間。</param>
public sealed record ServiceRosterLine(ServiceScheduleScope Scope, Guid ScheduleId, Guid SlotId, Guid RoleId,
    string RoleName, ServiceRosterState State, Guid? AcceptedContactId, string? AcceptedName,
    DateTimeOffset? ArrivalAtUtc)
{
    /// <summary>呈現本人名額的純值提示，不暴露排名。</summary>
    public bool IsOwnAssignment { get; init; }
    /// <summary>避免一般日誌展開服事項目或個人名稱。</summary>
    public override string ToString() => nameof(ServiceRosterLine);
}

/// <summary>讀取此班表通知所需的唯一受眾純值，兩種角色不可互相替代。</summary>
/// <param name="Person">正式組織、教會、當前登入同工與教會時區。</param>
/// <param name="IsAcceptedForSchedule">上游確認本人受眾後才可續查名額，仍須有實際符合的接受列。</param>
/// <param name="IsCurrentPlanner">本次是否為有權管理此班表的管理員。</param>
public readonly record struct ServiceSummaryAudience(CalendarScope Person, bool IsAcceptedForSchedule, bool IsCurrentPlanner);

/// <summary>只計算確定本地送達時間及本人通知候選，Host 與通知 owner 仍須持久原事件並重驗。</summary>
public static class ServiceSummaryJobs
{
    private const int MaximumSlots = 200;
    private const int MaximumDisplayNameLength = 100;

    /// <summary>教會本地 D-3 管理摘要或 D-1 本人 roster。每日送達時刻須從 Host 設定明確注入。</summary>
    public static ServiceNotificationIntent? Plan(ServiceSummarySchedule schedule, ServiceSummaryAudience audience,
        ServiceNoticeKind kind, TimeSpan localSendTime, IChurchClock clock, CancellationToken cancellationToken)
    {
#if NETFRAMEWORK
        if (schedule is null) throw new ArgumentNullException(nameof(schedule));
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(clock);
#endif
        cancellationToken.ThrowIfCancellationRequested();
        schedule.Scope.Validate();
        audience.Person.Validate();
        if (schedule.ScheduleId == Guid.Empty || schedule.SourceVersion <= 0 ||
            schedule.ServiceStartsAtUtc == default || schedule.ServiceStartsAtUtc.Offset != TimeSpan.Zero ||
            localSendTime < TimeSpan.Zero || localSendTime >= TimeSpan.FromDays(1) ||
            audience.Person.OrganizationId != schedule.Scope.OrganizationId ||
            audience.Person.ChurchId != schedule.Scope.ChurchId ||
            audience.Person.IanaTimeZoneId != schedule.Scope.IanaTimeZoneId)
            throw new ArgumentException("服事摘要的教會、時程或完整名額快照無效。", nameof(schedule));
        if (kind is not (ServiceNoticeKind.AdminSummary or ServiceNoticeKind.AcceptedRoster))
            throw new ArgumentException("服事摘要用途無效。");
        if (!schedule.Published) return null;
        if (schedule.HasMore || schedule.Rows is null || schedule.Rows.Count is < 0 or > MaximumSlots)
            throw new InvalidOperationException("服事完整名額清冊缺漏或超出上限。");

        var admin = kind == ServiceNoticeKind.AdminSummary && audience.IsCurrentPlanner;
        var acceptedOwner = kind == ServiceNoticeKind.AcceptedRoster && audience.IsAcceptedForSchedule;
        if (!admin && !acceptedOwner) return null;
        var serviceLocal = clock.ToChurchTime(schedule.ServiceStartsAtUtc.UtcDateTime, schedule.Scope.IanaTimeZoneId);
        var daysBefore = kind == ServiceNoticeKind.AdminSummary ? 3 : 1;
        var utc = clock.ToUtc(new LocalDateTimeOfChurch(
            serviceLocal.Date.AddDays(-daysBefore).Add(localSendTime), schedule.Scope.IanaTimeZoneId));
        if (utc.Kind != DateTimeKind.Utc) throw new InvalidOperationException("教會時鐘未回 UTC。");
        var due = new DateTimeOffset(utc);

        var roster = CopyAndValidate(schedule, audience, admin, cancellationToken);
        if (!admin && !roster.Any(row => row.IsOwnAssignment)) return null;

        return new ServiceNotificationIntent(
            new ServiceNotificationKey(audience.Person, schedule.ScheduleId, kind), due, Array.AsReadOnly(roster));
    }

    /// <summary>先驗整份 roster 主鍵及範圍，管理摘要缺口置前，接受者摘要只含本人授權的本人與其他已接受列。</summary>
    private static ServiceRosterLine[] CopyAndValidate(ServiceSummarySchedule schedule, ServiceSummaryAudience audience,
        bool includeGaps, CancellationToken ct)
    {
        var slots = new HashSet<Guid>();
        var own = new List<ServiceRosterLine>(schedule.Rows.Count);
        var other = new List<ServiceRosterLine>(schedule.Rows.Count);
        foreach (var row in schedule.Rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row is null || row.Scope != schedule.Scope || row.ScheduleId != schedule.ScheduleId ||
                row.SlotId == Guid.Empty || row.RoleId == Guid.Empty || !slots.Add(row.SlotId) ||
                string.IsNullOrWhiteSpace(row.RoleName) || row.RoleName.Length > 100 ||
                row.ArrivalAtUtc is { Offset: var offset } && offset != TimeSpan.Zero ||
                row.State is < ServiceRosterState.Draft or > ServiceRosterState.Cancelled)
                throw new InvalidOperationException("服事通知來源包含重複、不完整或跨教會名額。");

            var accepted = row.State == ServiceRosterState.Accepted;
            if (accepted != row.AcceptedContactId.HasValue || accepted != !string.IsNullOrWhiteSpace(row.AcceptedName) ||
                row.AcceptedContactId == Guid.Empty || row.AcceptedName is { Length: > MaximumDisplayNameLength } ||
                row.AcceptedName?.Any(char.IsControl) == true)
                throw new InvalidOperationException("服事通知已接受列缺少正式人員識別。");
            if (row.State is ServiceRosterState.Draft or ServiceRosterState.Cancelled or ServiceRosterState.Completed)
                continue;
            if (!includeGaps && !accepted) continue;

            var projected = new ServiceRosterLine(row.Scope, row.ScheduleId, row.SlotId, row.RoleId, row.RoleName,
                row.State, row.AcceptedContactId, row.AcceptedName, row.ArrivalAtUtc)
            {
                IsOwnAssignment = row.AcceptedContactId == audience.Person.ContactId
            };
            (projected.IsOwnAssignment ? own : other).Add(projected);
        }

        var roster = new List<ServiceRosterLine>(schedule.Rows.Count);
        if (includeGaps)
        {
            roster.AddRange(other.Where(row => row.State == ServiceRosterState.Gap).OrderBy(row => row.SlotId));
            roster.AddRange(own.Where(row => row.State != ServiceRosterState.Gap).OrderBy(row => row.SlotId));
            roster.AddRange(other.Where(row => row.State != ServiceRosterState.Gap).OrderBy(row => row.SlotId));
        }
        else
        {
            roster.AddRange(own.OrderBy(row => row.ArrivalAtUtc ?? DateTimeOffset.MaxValue).ThenBy(row => row.SlotId));
            roster.AddRange(other.OrderBy(row => row.SlotId));
        }
        if (slots.Count != schedule.Rows.Count)
            throw new InvalidOperationException("服事完整名額清冊在投影期間改變。");
        return roster.ToArray();
    }
}
