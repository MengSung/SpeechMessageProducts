/*
 * 檔案整體說明
 * 目的與定位：M4 腳本 5、6、9 同一班表的離線彩排，透過實際 G3-3 規劃、邀請、催覆及摘要，讀回原名額。
 * 主要功能與流程：以核定內嵌職分與互斥分組，先核對同人同時段的紅燈及黃燈，固定另外三位候選順位，
 * 下一順位僅於第 3、6 天收到兩期原提醒。候選耗盡直接從其原名額讀回缺口，再以同班表做 D-3、D-1 投影。
 * 使用邊界與維護：只借單案合成資料層、F8 受眾、F4 時計與 F5 接受帳。重送同一原鍵，外來角色不得取得清冊。
 * 歸還未完成工作後活動回基線，已完成純值由 TRX 保存。沒有真實 SDK、SQL、LINE、Browser 或背景工作。
 */
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>用真實產品狀態與讀取接點證明同一班表的原候選、缺口及受眾分流。</summary>
public sealed class M4ServiceRosterRehearsalTests
{
    private static readonly DateTimeOffset Issued = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ServiceAt = new(2026, 12, 13, 2, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan SendAt = TimeSpan.FromHours(9);
    private readonly ITestOutputHelper output;

    /// <summary>以 TRX 保存唯一合成回合、版次與原通知鍵。</summary>
    public M4ServiceRosterRehearsalTests(ITestOutputHelper output) => this.output = output;

    /// <summary>班表以原凍結人選耗盡至缺口。相同時段紅燈不提交，黃燈可接受，摘要只交正確受眾。</summary>
    [Fact]
    public async Task M4_OneRoster_OriginalCandidateRemindersGapConflictAndScopedSummaries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var fixture = new M4ServiceRosterFixture(Issued, ServiceAt);
        var clock = new ChurchClock(fixture);
        var planner = new CandidatePlanner(new ConflictChecker(clock));
        var flow = new InvitationFlow(fixture, clock);
        int activityBaseline = fixture.ActiveCount;

        var prior = fixture.Slot("worship-chair");
        var sameGroup = fixture.Slot("speaker");
        var crossGroup = fixture.Slot("pianist");
        var other = fixture.Slot("keyboard");
        var vacancy = fixture.Slot("usher");
        var sharedVolunteer = fixture.Person();
        var independent = fixture.Person();
        await OpenAndAcceptAsync(prior, sharedVolunteer);
        await OpenAndAcceptAsync(other, independent);

        var acceptedBeforeRed = fixture.Snapshot().Rows.ToArray();
        var writesBeforeRed = fixture.Receipts.Count;
        var red = planner.Plan(sameGroup, [fixture.Candidate(sharedVolunteer)], ct);
        Assert.True(red.IsGap);
        Assert.Equal(ServiceHardConflict.SameGroupOverlap, Assert.Single(red.Rejected).Reasons);
        Assert.Equal(sharedVolunteer.ContactId, red.Rejected[0].ContactId);
        Assert.Equal(acceptedBeforeRed, fixture.Snapshot().Rows);
        Assert.Equal(writesBeforeRed, fixture.Receipts.Count);
        Assert.DoesNotContain(fixture.Snapshot().Rows, row => row.SlotId == sameGroup.Id);

        var yellow = planner.Plan(crossGroup, [fixture.Candidate(sharedVolunteer)], ct);
        Assert.False(yellow.IsGap);
        Assert.True(Assert.Single(yellow.Ranked).HasCrossGroupOverlap);
        Assert.Empty(yellow.Rejected);
        await OpenAndAcceptAsync(crossGroup, sharedVolunteer, yellow);
        Assert.Equal(sharedVolunteer.ContactId, fixture.Read(crossGroup.Id).AcceptedContactId);

        var first = fixture.Person();
        var second = fixture.Person();
        var third = fixture.Person();
        var neverSelected = fixture.Person();
        var fixedOrder = new[] { first.ContactId, second.ContactId, third.ContactId };
        var plan = planner.Plan(vacancy, [fixture.Candidate(first), fixture.Candidate(second), fixture.Candidate(third)], ct);
        Assert.Equal(fixedOrder, plan.Ranked.Select(item => item.ContactId));
        fixture.Stage(vacancy, plan);
        var primary = await ApplyAsync(vacancy.Id, ServiceInvitationAction.Open, fixture.Admin.ContactId);
        Assert.Equal(first.ContactId, primary.ActiveInvitation!.Value.RecipientContactId);

        var afterDecline = await ApplyAsync(vacancy.Id, ServiceInvitationAction.Decline, first.ContactId);
        var originalPending = fixture.Reminder(vacancy.Id);
        Assert.Equal(second, originalPending.Person);
        Assert.Equal(originalPending.InvitationId, afterDecline.ActiveInvitation!.Value.Invitation.Id);
        Assert.Equal(fixedOrder, afterDecline.OrderedCandidates);
        // 新目錄人員可被另一個預覽納入。已發布的原名額必須保留原名單。
        var externalPreview = planner.Plan(vacancy,
            [fixture.Candidate(neverSelected), fixture.Candidate(third), fixture.Candidate(first)], ct);
        Assert.Equal(neverSelected.ContactId, externalPreview.Ranked[0].ContactId);
        Assert.Equal(fixedOrder, fixture.Read(vacancy.Id).OrderedCandidates);

        var reminders = ServiceReminderJobs.Plan(originalPending, clock, ct);
        Assert.Equal(2, reminders.Count);
        Assert.Equal(Issued.AddDays(3), reminders[0].DueAtUtc);
        Assert.Equal(Issued.AddDays(6), reminders[1].DueAtUtc);
        foreach (var reminder in reminders)
        {
            fixture.UtcNow = reminder.DueAtUtc.AddSeconds(-1);
            Assert.Equal(ServiceNoticeOutcome.NoWork,
                await ServiceReminderJobs.DispatchAsync(fixture.Reminder(vacancy.Id), reminder.Key.Kind, clock, fixture, ct));
            fixture.UtcNow = reminder.DueAtUtc;
            for (var replay = 0; replay < 2; replay++)
                Assert.Equal(ServiceNoticeOutcome.Accepted, await ServiceReminderJobs.DispatchAsync(
                    fixture.Reminder(vacancy.Id), reminder.Key.Kind, clock, fixture, ct));
        }
        Assert.Equal(2, fixture.Notices.Count);
        Assert.All(fixture.Notices, accepted =>
        {
            Assert.Equal(originalPending.InvitationId, accepted.Intent.Key.SourceId);
            Assert.Equal(second, accepted.Intent.Key.Person);
            Assert.Equal(2, accepted.Submissions);
            Assert.Empty(accepted.Intent.Roster);
        });

        fixture.UtcNow = originalPending.ExpiresAtUtc;
        Assert.Equal(ServiceNoticeOutcome.NoWork,
            await ServiceReminderJobs.DispatchAsync(originalPending, ServiceNoticeKind.SecondReminder, clock, fixture, ct));
        var afterExpiry = await ApplyAsync(vacancy.Id, ServiceInvitationAction.Expire, Guid.Empty);
        Assert.Equal(third.ContactId, afterExpiry.ActiveInvitation!.Value.RecipientContactId);
        var gap = await ApplyAsync(vacancy.Id, ServiceInvitationAction.Decline, third.ContactId);
        Assert.Equal(ServiceSlotStatus.Gap, gap.Status);
        Assert.Equal(fixedOrder.Length, gap.SkippedCount);
        Assert.Equal(fixedOrder, gap.OrderedCandidates);
        Assert.Null(gap.ActiveInvitation);
        Assert.Equal(fixedOrder, fixture.Invites.Where(intent => intent.Key.SlotId == vacancy.Id).Select(intent => intent.RecipientContactId));
        Assert.DoesNotContain(fixture.Invites, intent => intent.RecipientContactId == neverSelected.ContactId);

        var view = Assert.IsType<ServiceDashboardView>(
            Assert.IsAssignableFrom<IValueHttpResult>(await fixture.ReadDashboardAsync(fixture.Admin, ct)).Value);
        Assert.Equal(fixture.ScheduleId, view.ScheduleId);
        Assert.Equal(ServiceRosterState.Gap, Assert.Single(view.Slots, row => row.Id == vacancy.Id).State);
        var foreignAdmin = fixture.Admin with { ChurchId = Guid.NewGuid() };
        var foreignView = await fixture.ReadDashboardAsync(foreignAdmin, ct);
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(foreignView).StatusCode);

        var finalSchedule = fixture.Snapshot();
        var admin = new ServiceSummaryAudience(fixture.Admin, false, true);
        var accepted = new ServiceSummaryAudience(sharedVolunteer, true, false);
        var otherAccepted = new ServiceSummaryAudience(independent, true, false);
        var pending = new ServiceSummaryAudience(second, false, false);
        var rejected = new ServiceSummaryAudience(neverSelected, false, false);
        var adminNotice = Assert.IsType<ServiceNotificationIntent>(Summary(admin, ServiceNoticeKind.AdminSummary));
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero), adminNotice.DueAtUtc);
        Assert.Equal(vacancy.Id, adminNotice.Roster[0].SlotId);
        Assert.Equal(ServiceRosterState.Gap, adminNotice.Roster[0].State);
        Assert.Equal(4, adminNotice.Roster.Count);
        Assert.Null(Summary(accepted, ServiceNoticeKind.AdminSummary));
        Assert.Null(Summary(pending, ServiceNoticeKind.AdminSummary));
        Assert.Null(Summary(admin, ServiceNoticeKind.AcceptedRoster));
        Assert.Null(Summary(pending, ServiceNoticeKind.AcceptedRoster));
        Assert.Null(Summary(rejected with { IsAcceptedForSchedule = true }, ServiceNoticeKind.AcceptedRoster));
        Assert.Throws<ArgumentException>(() => Summary(admin with { Person = foreignAdmin }, ServiceNoticeKind.AdminSummary));

        var workerNotice = Assert.IsType<ServiceNotificationIntent>(Summary(accepted, ServiceNoticeKind.AcceptedRoster));
        var independentNotice = Assert.IsType<ServiceNotificationIntent>(Summary(otherAccepted, ServiceNoticeKind.AcceptedRoster));
        foreach (var notice in new[] { workerNotice, independentNotice })
        {
            Assert.Equal(new DateTimeOffset(2026, 12, 12, 1, 0, 0, TimeSpan.Zero), notice.DueAtUtc);
            Assert.Equal(fixture.ScheduleId, notice.Key.SourceId);
            Assert.All(notice.Roster, row => Assert.Equal(ServiceRosterState.Accepted, row.State));
            Assert.Equal(3, notice.Roster.Count);
            Assert.DoesNotContain(notice.Roster, row => row.SlotId == vacancy.Id || row.SlotId == sameGroup.Id);
            Assert.Equal(new[] { prior.Id, crossGroup.Id, other.Id }.Order(), notice.Roster.Select(row => row.SlotId).Order());
        }
        Assert.Equal(2, workerNotice.Roster.Count(row => row.IsOwnAssignment));
        Assert.Equal(1, independentNotice.Roster.Count(row => row.IsOwnAssignment));

        foreach (var notice in new[] { adminNotice, workerNotice, independentNotice })
        {
            fixture.UtcNow = notice.DueAtUtc;
            Assert.Equal(ServiceNoticeOutcome.Accepted, await fixture.DeliverOrReadBackAsync(notice, ct));
            var audience = notice.Key.Kind == ServiceNoticeKind.AdminSummary ? admin :
                notice.Key.Person == accepted.Person ? accepted : otherAccepted;
            var repeated = Assert.IsType<ServiceNotificationIntent>(Summary(audience, notice.Key.Kind));
            Assert.Equal(notice.Key, repeated.Key);
            Assert.Equal(ServiceNoticeOutcome.Accepted, await fixture.DeliverOrReadBackAsync(repeated, ct));
        }
        Assert.Equal(5, fixture.Notices.Count);
        Assert.All(fixture.Notices, item => Assert.Equal(2, item.Submissions));
        Assert.Equal(activityBaseline, fixture.ActiveCount);

        output.WriteLine(JsonSerializer.Serialize(new
        {
            fixture.RoundId, fixture.ScheduleId, fixture.Scope.ChurchId, originalSlot = vacancy.Id, gap.RowVersion,
            firstInvite = primary.ActiveInvitation.Value.Invitation.Id, secondInvite = originalPending.InvitationId,
            thirdInvite = afterExpiry.ActiveInvitation.Value.Invitation.Id, ordered = fixedOrder, redSlot = sameGroup.Id,
            yellowAcceptedSlot = crossGroup.Id, activityBaseline, finalActivity = fixture.ActiveCount,
            notices = fixture.Notices.Select(receipt => new { eventId = receipt.Intent.Key.GetEventId(), receipt.ReceiptId,
                receipt.Intent.Key.SourceId, receipt.Intent.Key.Kind, receipt.Intent.DueAtUtc,
                recipient = receipt.Intent.Key.Person.ContactId, roster = receipt.Intent.Roster.Select(row => row.SlotId) })
        }));

        ServiceNotificationIntent? Summary(ServiceSummaryAudience audience, ServiceNoticeKind kind) =>
            ServiceSummaryJobs.Plan(fixture.Snapshot(), audience, kind, SendAt, clock, ct);

        async Task<ServiceSlotSnapshot> ApplyAsync(Guid slotId, ServiceInvitationAction action, Guid actor)
        {
            var before = fixture.Read(slotId);
            var command = new ServiceInvitationCommand(before.Key, Guid.NewGuid(), before.RowVersion, action,
                actor, before.ActiveInvitation?.Invitation.Id ?? Guid.Empty);
            Assert.Equal(ServiceInvitationOutcome.Applied, await flow.ApplyAsync(command, ct));
            var after = fixture.Read(slotId);
            Assert.Equal(ServiceInvitationOutcome.Replayed, await flow.ApplyAsync(command, ct));
            Assert.Same(after, fixture.Read(slotId));
            if (after.ActiveInvitation is { } active && active.Invitation.Id != before.ActiveInvitation?.Invitation.Id)
                fixture.AcceptInviteDelivery(active.Invitation.Id);
            return after;
        }

        async Task OpenAndAcceptAsync(ServicePlanningSlot slot, CalendarScope person,
            ServiceCandidatePlan? resolved = null)
        {
            fixture.Stage(slot, resolved ?? planner.Plan(slot, [fixture.Candidate(person)], ct));
            await ApplyAsync(slot.Id, ServiceInvitationAction.Open, fixture.Admin.ContactId);
            Assert.Equal(ServiceSlotStatus.Accepted, (await ApplyAsync(slot.Id, ServiceInvitationAction.Accept, person.ContactId)).Status);
        }
    }
}
