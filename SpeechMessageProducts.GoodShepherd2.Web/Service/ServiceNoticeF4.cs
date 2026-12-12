/*
檔案整體說明
目的與定位：G3-3 服事的 F4 催覆與摘要接線。呼叫端有正式通知意圖後，按原通知識別登記一次性工作。
主要功能與流程：每次執行先按教會及原工作讀回權威證據。兩期催覆沿原邀請，兩種摘要沿正式班表及本人受眾。
比對 Core 重新計算的組織、教會、受眾、來源、用途與原 UTC 時點，再借唯一通知 owner 交付。先前結果未知時另走原通知唯讀對帳。
使用邊界與維護：只在固定 goodshepherd20，工作本文只有原工作識別，不保存或信任其中的收件人、原案內容或權限。
排程、通知、資料來源與時鐘由 Host 擁有且只借當次 scope；同步等候所有非同步依賴完成，取消交原 token。
本檔無快取、連線、計時器、背景狀態或名單留存。組合與合成工作測試驗證注入依賴、範圍與未知對帳，不證明實機送達。
*/
using System.Text.Json;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>權威工作來源以 F4 的教會、用途和正式工作讀回原通知。只有確認撤回或不存在時才能回空。</summary>
internal interface IServiceNoticeWorkSource
{
    /// <summary>讀同一耐久作業與當前受眾，無法確定時交原例外；取消後不留背景 SDK 請求。</summary>
    ValueTask<ServiceNoticeWork?> ReadAsync(JobScope scope, Guid workId, ServiceNoticeKind kind, CancellationToken ct);

    /// <summary>只按正式原通知鍵讀回先前傳輸結果。不可建立意圖、占用額度或呼叫 LINE 發送。</summary>
    ValueTask<ServiceNoticeOutcome> ReconcileAsync(JobScope scope, Guid workId, ServiceNotificationKey key, CancellationToken ct);
}

/// <summary>操作內已驗原通知範圍、UTC 時點及來源資料。通知結果未知時不需重建班表內容。</summary>
internal sealed record ServiceNoticeWork(Guid Id, ServiceNotificationKey Key, DateTimeOffset DueAtUtc,
    bool ReconciliationRequired, ServiceReminderInvitation? Invitation = null, ServiceSummarySchedule? Schedule = null,
    ServiceSummaryAudience? Audience = null, TimeSpan? LocalSendTime = null)
{
    /// <summary>常規診斷不展開工作、人員、授權結果或名單。</summary>
    public override string ToString() => nameof(ServiceNoticeWork);
}

/// <summary>以固定工作名登記本教會原通知工作。呼叫端先持久保存已驗方案及 F5 續作資訊。</summary>
internal sealed class ServiceNoticeSchedule(IJobScheduler scheduler)
{
    /// <summary>同教會同用途同原工作只保留相同鍵。排程與重排沿用同一耐久工作主鍵。</summary>
    internal Task ScheduleAsync(JobScope scope, Guid workId, ServiceNoticeKind kind, DateTimeOffset dueAtUtc,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = ServiceNoticeJob.RequireChurch(scope);
        if (workId == Guid.Empty || dueAtUtc == default || dueAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("服事通知缺正式工作或 UTC 時點。");
        var key = new JobKey(scope.Product, ServiceNoticeJob.HandlerName(kind), $"{church:N}.{workId:N}");
        return scheduler.ScheduleAsync(key, dueAtUtc, scope, JsonSerializer.Serialize(workId), ct);
    }
}

/// <summary>由 scoped Host 擁有的定用途工作；只有同權威原工作和原通知完全吻合才允許交付。</summary>
internal sealed class ServiceNoticeJob(ServiceNoticeKind kind, IServiceNoticeWorkSource source,
    IServiceNotificationOwner owner, IChurchClock clock) : IScheduledJobHandler
{
    internal static readonly Guid ApprovedOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>固定 F4 工作名稱，未知用途在組裝前拒絕。</summary>
    public string Name => HandlerName(kind);

    /// <summary>已過期或撤權的工作不再送出。先前傳輸未知則在任何時點都只查原鍵。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = RequireChurch(scope);
        if (payloadJson is not { Length: 38 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 36), "D", out Guid workId) || workId == Guid.Empty ||
            !string.Equals(payloadJson, JsonSerializer.Serialize(workId), StringComparison.Ordinal))
            throw new InvalidOperationException("服事通知缺有效原 F4 工作識別。");

        var work = await source.ReadAsync(scope, workId, kind, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (work is null)
            return;
        if (work.Id != workId || work.Key.Kind != kind || work.Key.Person.OrganizationId != scope.OrganizationId ||
            work.Key.Person.ChurchId != church || work.DueAtUtc == default || work.DueAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("服事通知權威讀回與原工作範圍不符。");
        _ = work.Key.GetEventId();

        var outcome = work.ReconciliationRequired
            ? await source.ReconcileAsync(scope, workId, work.Key, ct).ConfigureAwait(false)
            : await DeliverAsync(work, ct).ConfigureAwait(false);
        if (outcome is not (ServiceNoticeOutcome.Accepted or ServiceNoticeOutcome.NoWork))
            throw new InvalidOperationException("服事通知須沿原工作及原通知鍵繼續對帳。");
    }

    /// <summary>依當前權威資料重算原通知。不同本人、來源或時點全部拒絕。交付前 owner 再驗原權限。</summary>
    private async Task<ServiceNoticeOutcome> DeliverAsync(ServiceNoticeWork work, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (now < work.DueAtUtc)
            throw new InvalidOperationException("服事通知早於原核定 UTC 時點。");

        ServiceNotificationIntent? intent;
        if (kind is ServiceNoticeKind.FirstReminder or ServiceNoticeKind.SecondReminder)
        {
            var invitation = work.Invitation ?? throw new InvalidOperationException("服事通知缺原邀請。");
            if (invitation.Person != work.Key.Person || invitation.InvitationId != work.Key.SourceId)
                throw new InvalidOperationException("服事催覆不是同一原邀請或受邀者。");
            if (now >= invitation.ExpiresAtUtc || now >= invitation.ServiceStartsAtUtc)
                return ServiceNoticeOutcome.NoWork;
            intent = ServiceReminderJobs.Plan(invitation, clock, ct).SingleOrDefault(plan => plan.Key.Kind == kind);
        }
        else
        {
            var schedule = work.Schedule ?? throw new InvalidOperationException("服事摘要缺正式班表。");
            var audience = work.Audience ?? throw new InvalidOperationException("服事摘要缺已驗受眾。");
            var sendAt = work.LocalSendTime ?? throw new InvalidOperationException("服事摘要缺正式本地送達時刻。");
            if (audience.Person != work.Key.Person || schedule.ScheduleId != work.Key.SourceId)
                throw new InvalidOperationException("服事摘要不是同一原班表或受眾。");
            if (now >= schedule.ServiceStartsAtUtc)
                return ServiceNoticeOutcome.NoWork;
            intent = ServiceSummaryJobs.Plan(schedule, audience, kind, sendAt, clock, ct);
        }

        if (intent is null)
            return ServiceNoticeOutcome.NoWork;
        if (intent.Key != work.Key || intent.DueAtUtc != work.DueAtUtc)
            throw new InvalidOperationException("服事通知重算後與原通知鍵或時點不符。");
        ct.ThrowIfCancellationRequested();
        return await owner.DeliverOrReadBackAsync(intent, ct).ConfigureAwait(false);
    }

    /// <summary>限制所有權威資料讀取於固定 GoodShepherd2 測試組織與非空正式教會。</summary>
    internal static Guid RequireChurch(JobScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != ApprovedOrganizationId ||
            scope.TenantId is not { } church || church == Guid.Empty)
            throw new InvalidOperationException("服事通知超出固定測試組織及教會。");
        return church;
    }

    /// <summary>具名工作涵蓋兩期催覆、管理摘要與已接受者清冊。路由不接受本文指定名稱。</summary>
    internal static string HandlerName(ServiceNoticeKind kind) => kind switch
    {
        ServiceNoticeKind.FirstReminder => "service-first-reminder",
        ServiceNoticeKind.SecondReminder => "service-second-reminder",
        ServiceNoticeKind.AdminSummary => "service-admin-summary",
        ServiceNoticeKind.AcceptedRoster => "service-accepted-roster",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
