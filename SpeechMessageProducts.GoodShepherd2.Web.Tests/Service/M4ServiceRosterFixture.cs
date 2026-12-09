/*
 * 檔案整體說明
 * 目的與定位：為 M4 步驟 5、6、9 共享同一套有限排班資料、權威讀取、原事件及派送回執。
 * 主要功能與流程：從產品公版資產映射本次職分與互斥群組，按產品 Core 的原狀態提交名額、
 * 原事件及唯一待派送。Dashboard 首讀時驗證同教會公版 defaults 初始化，再共用正式班表內容供催覆來源、D-3 與 D-1。
 * 使用邊界與維護：單案例以序列方式使用此 owner；沒有處理器、遠端連線、背景工作或共享快取。
 * 合成持久及傳輸保留原鍵，手動排空待派送並留下歷史回執。權限固定在合成甲管理員及同輪當前人員，
 * 另一教會帶同一識別仍無權。此架構只供測試，正式 F4、F5、D365 權限與原子性須實機讀回。
 */
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>單一案例擁有的伺服器權威形狀。只保存本回合有限的班表及通知純值。</summary>
internal sealed class M4ServiceRosterFixture : IClock, IServiceSlotStore, IServiceNotificationOwner,
    IServiceAdministrationAuthority, IServiceDefaultsStore
{
    private readonly Guid channel = Guid.NewGuid();
    private readonly DateTimeOffset serviceAt;
    private readonly Dictionary<string, Role> roles;
    private readonly Dictionary<Guid, ServicePlanningSlot> plans = new();
    private readonly Dictionary<Guid, ServiceSlotSnapshot> slots = new();
    private readonly Dictionary<Guid, ServiceInvitationReceipt> receipts = new();
    private readonly Dictionary<Guid, DateTimeOffset> issuedAt = new();
    private readonly Dictionary<Guid, ServiceInviteIntent> pendingDelivery = new();
    private readonly Dictionary<Guid, NoticeReceipt> notices = new();
    private readonly List<ServiceInviteIntent> invites = new();
    private readonly LiffOptions liff = new("222", "111", "synthetic-liff");
    private long scheduleVersion = 1;

    /// <summary>角色關聯來自產品內嵌版本，給合成班表相互一致的主鍵。資源讀取在產品內同步完成並釋放。</summary>
    internal M4ServiceRosterFixture(DateTimeOffset now, DateTimeOffset serviceAt)
    {
        UtcNow = now;
        this.serviceAt = serviceAt;
        var seeded = ServiceRoleDefaults.ReadEmbedded();
        var groups = seeded.Groups.ToDictionary(group => group.Code, _ => Guid.NewGuid(), StringComparer.Ordinal);
        roles = seeded.Roles.ToDictionary(role => role.Code, role => new Role(Guid.NewGuid(), role.Name,
            seeded.Groups.Where(group => group.RoleCodes.Contains(role.Code, StringComparer.Ordinal))
                .Select(group => groups[group.Code]).ToArray()), StringComparer.Ordinal);
        Admin = Person();
    }

    /// <summary>被真實流程共用的合成伺服器 UTC，沒有 timer 或本機牆上時間。</summary>
    public DateTimeOffset UtcNow { get; set; }
    /// <summary>本案回執識別。</summary>
    internal Guid RoundId { get; } = Guid.NewGuid();
    /// <summary>從出站到管理儀表板都引用此固定同班表識別。</summary>
    internal Guid ScheduleId { get; } = Guid.NewGuid();
    /// <summary>組織、教會及時區均從此固定權威取得。</summary>
    internal ServiceScheduleScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
    /// <summary>此輪唯一的已驗規劃管理員。</summary>
    internal CalendarScope Admin { get; }
    /// <summary>原交易的已提交邀請和回覆回執。</summary>
    internal IReadOnlyCollection<ServiceInvitationReceipt> Receipts => receipts.Values;
    /// <summary>已查回的原發送來源，不會被後來順位刪掉。</summary>
    internal IReadOnlyList<ServiceInviteIntent> Invites => invites;
    /// <summary>催覆和摘要的合成接受回執。</summary>
    internal IReadOnlyCollection<NoticeReceipt> Notices => notices.Values;
    /// <summary>只計當前待覆邀請與未排空出站。已確認送達的合成歷史保持可讀。</summary>
    internal int ActiveCount => pendingDelivery.Count + slots.Values.Count(slot => slot.Status == ServiceSlotStatus.AwaitingReply);

    private ServiceAdminScope AdminScope => new(Scope.OrganizationId, Scope.ChurchId, channel, Admin.ContactId, "111");

    /// <summary>給本案例的獨立合成 Contact，繫結同一產品教會與時區。</summary>
    internal CalendarScope Person() => new(Scope.OrganizationId, Scope.ChurchId, Guid.NewGuid(), Scope.IanaTimeZoneId);

    /// <summary>班表中的待驗職分與正式時段。角色群組來源是核定 v2.1 內嵌資產。</summary>
    internal ServicePlanningSlot Slot(string roleCode)
    {
        var role = roles[roleCode];
        return new ServicePlanningSlot(Scope.OrganizationId, Scope.ChurchId, Scope.IanaTimeZoneId, Guid.NewGuid(),
            role.Id, new ServiceTimeRange(serviceAt, serviceAt.AddHours(1)), role.Groups, 1);
    }

    /// <summary>從同一班表的已接受者列讀目前承諾，透過正式名額主鍵比對紅黃衝突。</summary>
    internal ServiceCandidate Candidate(CalendarScope person)
    {
        var assignments = slots.Values.Where(slot => slot.AcceptedContactId == person.ContactId)
            .Select(slot =>
            {
                var plan = plans[slot.Key.SlotId];
                return new ServiceAssignmentEvidence(plan.Id, plan.Id, plan.RoleId, person, plan.Time, plan.ConflictGroupIds);
            }).ToArray();
        return new ServiceCandidate(person, assignments, []);
    }

    /// <summary>接受產品規劃結果並凍結候選。未通過同組規則的預覽不會進入班表。</summary>
    internal void Stage(ServicePlanningSlot slot, ServiceCandidatePlan plan)
    {
        Assert.False(plan.IsGap);
        Assert.Empty(plan.Rejected);
        plans.Add(slot.Id, slot);
        var key = new ServiceSlotKey(Scope.OrganizationId, Scope.ChurchId, channel, slot.Id);
        slots.Add(slot.Id, ServiceSlotSnapshot.FromPlan(key, plan, slot.Time.StartsAtUtc, TimeSpan.FromDays(7)));
        scheduleVersion++;
    }

    /// <summary>只從原名額主鍵讀回當次快照。</summary>
    internal ServiceSlotSnapshot Read(Guid slot) => slots[slot];

    /// <summary>模擬工作拿到原版 outbox 回執後排空一筆待派送，歷史索引保留原人及邀請。</summary>
    internal void AcceptInviteDelivery(Guid invitationId)
    {
        Assert.True(pendingDelivery.Remove(invitationId, out var row));
        Assert.Equal(invitationId, row.InvitationId);
        Assert.True(UtcNow <= row.DispatchByUtc);
    }

    /// <summary>催覆使用目前仍待回覆且拿到原出站回執的邀請，不外掛新識別。</summary>
    internal ServiceReminderInvitation Reminder(Guid slotId)
    {
        var saved = slots[slotId];
        var invite = Assert.IsType<ActiveServiceInvitation>(saved.ActiveInvitation);
        Assert.DoesNotContain(invite.Invitation.Id, pendingDelivery.Keys);
        return new ServiceReminderInvitation(Admin with { ContactId = invite.RecipientContactId },
            invite.Invitation.Id, slotId, issuedAt[invite.Invitation.Id], invite.Invitation.RespondByUtc,
            saved.ServiceStartsAtUtc, saved.RowVersion, true, saved.Status == ServiceSlotStatus.AwaitingReply);
    }

    /// <summary>原事件回執只對相同班表的完整原名額鍵開放。</summary>
    public Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(receipts.TryGetValue(command.EventId, out var receipt) && receipt.Command.Key == command.Key
            ? receipt : null);
    }

    /// <summary>重驗原教會、Channel 及名額元件，錯範圍當查無處理。</summary>
    public Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(slots.TryGetValue(command.Key.SlotId, out var slot) && slot.Key == command.Key
            ? slot : null);
    }

    /// <summary>以目前原版、合成授權及原事件唯一性同時提交名額、回執和待派送。無外部副作用。</summary>
    public Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var command = mutation.Command;
        var prior = slots[command.Key.SlotId];
        Assert.Equal(prior.Key, command.Key);
        Assert.Equal(prior.RowVersion, command.ExpectedRowVersion);
        Assert.Equal(prior.OrderedCandidates, mutation.Next.OrderedCandidates);
        Assert.True(command.Action switch
        {
            ServiceInvitationAction.Open => command.ActorContactId == Admin.ContactId,
            ServiceInvitationAction.Expire => command.ActorContactId == Guid.Empty,
            _ => command.ActorContactId == prior.ActiveInvitation?.RecipientContactId
        });
        var next = mutation.Next;
        var committed = new ServiceSlotSnapshot(next.Key, next.OrderedCandidates, prior.RowVersion + 1,
            next.ServiceStartsAtUtc, next.ResponseWindow, next.Status, next.ActiveInvitation, next.AcceptedContactId, next.SkippedCount);
        receipts.Add(command.EventId, new ServiceInvitationReceipt(command, committed.RowVersion, committed.Status));
        if (mutation.Outbox is { } invite)
        {
            invites.Add(invite);
            issuedAt.Add(invite.InvitationId, mutation.EvaluatedAtUtc);
            pendingDelivery.Add(invite.InvitationId, invite);
        }
        slots[prior.Key.SlotId] = committed;
        scheduleVersion++;
        return Task.FromResult(ServiceSlotCommitOutcome.Applied);
    }

    /// <summary>由班表已保存狀態建立同一原版的提醒／管理摘要來源。沒有補造所謂缺口。</summary>
    internal ServiceSummarySchedule Snapshot()
    {
        var allRows = slots.Values.Select(slot =>
        {
            var plan = plans[slot.Key.SlotId];
            var role = roles.Values.Single(role => role.Id == plan.RoleId);
            var status = slot.Status switch
            {
                ServiceSlotStatus.Accepted => ServiceRosterState.Accepted,
                ServiceSlotStatus.AwaitingReply => ServiceRosterState.Pending,
                ServiceSlotStatus.Gap => ServiceRosterState.Gap,
                _ => ServiceRosterState.Draft
            };
            return new ServiceRosterLine(Scope, ScheduleId, plan.Id, plan.RoleId, role.Name, status, slot.AcceptedContactId,
                slot.AcceptedContactId.HasValue ? $"合成同工 {slot.AcceptedContactId:N}" : null,
                slot.AcceptedContactId.HasValue ? serviceAt.AddMinutes(-30) : null);
        }).ToArray();
        return new ServiceSummarySchedule(Scope, ScheduleId, serviceAt, scheduleVersion, true, allRows, false);
    }

    /// <summary>原催覆／摘要的權威送出邊界，驗收只在原鍵第一筆留下合成接受，後續重查不擴大名單。</summary>
    public Task<ServiceNoticeOutcome> DeliverOrReadBackAsync(ServiceNotificationIntent intent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(Scope.OrganizationId, intent.Key.Person.OrganizationId);
        Assert.Equal(Scope.ChurchId, intent.Key.Person.ChurchId);
        Assert.Equal(UtcNow, intent.DueAtUtc);
        if (intent.Key.Kind is ServiceNoticeKind.FirstReminder or ServiceNoticeKind.SecondReminder)
        {
            var live = Assert.Single(slots.Values, slot => slot.ActiveInvitation?.Invitation.Id == intent.Key.SourceId);
            Assert.Equal(live.ActiveInvitation!.Value.RecipientContactId, intent.Key.Person.ContactId);
            Assert.Empty(intent.Roster);
        }
        else
        {
            Assert.Equal(ScheduleId, intent.Key.SourceId);
            Assert.True(intent.Key.Kind == ServiceNoticeKind.AdminSummary ? intent.Key.Person == Admin :
                slots.Values.Any(slot => slot.AcceptedContactId == intent.Key.Person.ContactId));
        }
        var id = intent.Key.GetEventId();
        if (notices.TryGetValue(id, out var saved))
        {
            Assert.Equal(saved.Intent.Key, intent.Key);
            Assert.Equal(saved.Intent.DueAtUtc, intent.DueAtUtc);
            Assert.Equal(saved.Intent.Roster, intent.Roster);
            notices[id] = saved with { Submissions = saved.Submissions + 1 };
        }
        else
        {
            notices.Add(id, new NoticeReceipt(intent, Guid.NewGuid(), 1));
        }
        return Task.FromResult(ServiceNoticeOutcome.Accepted);
    }

    /// <summary>直接呼叫產品儀表板，F6 一次性 Context 由本案例擁有，沒有瀏覽器或 HTTP 連線。</summary>
    internal Task<IResult> ReadDashboardAsync(CalendarScope actor, CancellationToken ct)
    {
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(actor.ContactId, actor.ChurchId, []);
        return ServiceDashboardEndpoints.ReadAsync(ScheduleId.ToString("D"), context, this,
            Scope.OrganizationId, liff, this);
    }

    /// <summary>只允許本輪已驗的合成管理員，不因 Contact ID 文字相同而放行別的教會。</summary>
    public Task<ServiceAdminScope?> AuthorizeAsync(LiffActor actor, ServiceAdminOperation operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<ServiceAdminScope?>(actor.ContactId == Admin.ContactId && actor.TenantId == Admin.ChurchId
            && operation == ServiceAdminOperation.ReadDashboard ? AdminScope : null);
    }

    /// <summary>用同一組名額投影產品管理端點完整快照；拒絕異範圍或未知班表。</summary>
    public Task<ServiceDashboardSnapshot?> ReadDashboardAsync(ServiceAdminScope scope, Guid scheduleId, int maximumRows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope != AdminScope || scheduleId != ScheduleId)
            return Task.FromResult<ServiceDashboardSnapshot?>(null);
        var model = Snapshot();
        Assert.True(model.Rows.Count <= maximumRows);
        var rows = model.Rows.Select(row => new ServiceDashboardSourceRow(scope, scheduleId, row.SlotId, row.RoleId,
            row.RoleName, row.State, slots[row.SlotId].RowVersion)).ToArray();
        return Task.FromResult<ServiceDashboardSnapshot?>(new(scope, scheduleId, model.SourceVersion, model.Published, true, rows));
    }

    /// <summary>模擬看板首讀的冪等初始化 store，只接受固定本輪教會與完整產品公版種子。</summary>
    public Task EnsureAsync(Guid organizationId, Guid churchId, ServiceDefaultsSnapshot seeds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(Scope.OrganizationId, organizationId);
        Assert.Equal(Scope.ChurchId, churchId);
        Assert.Equal(61, seeds.Roles.Count);
        Assert.Equal(5, seeds.Groups.Count);
        var roleCodes = roles.Keys.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(roleCodes, seeds.Roles.Select(role => role.Code).Order(StringComparer.Ordinal).ToArray());
        return Task.CompletedTask;
    }

    /// <summary>本案例以產品 Core 開啟邀請，保留 Web 發布的正式驗收範圍。</summary>
    public Task<ServicePublishOutcome> PublishAsync(ServiceAdminScope scope, ServicePublishCommand command, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>核定內嵌職分在本測試的正式形狀。</summary>
    private sealed record Role(Guid Id, string Name, IReadOnlyList<Guid> Groups);

    /// <summary>同一原鍵唯一的合成傳輸回執與重播入場數。</summary>
    internal sealed record NoticeReceipt(ServiceNotificationIntent Intent, Guid ReceiptId, int Submissions);
}
