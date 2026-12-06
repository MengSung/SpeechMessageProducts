/*
檔案整體說明
目的與定位：G3-3 核心以同一凍結名單實作首邀、同工接受／拒絕及原邀請到期後遞補。
主要功能與流程：用同一教會 UTC 時鐘判斷期限，依名額當下狀態逐次產生唯一邀請及出站意圖。
管理員件給首位，婉拒和到期後只能給原名單下一名。出站意圖帶決定或到期起算的一分鐘期限。
使用邊界與維護：Host 於已驗原教會與 Channel 組命令；SlotConcurrency 借持久端重驗權限和紅燈、
以原版條件一次提交或用原事件讀回。正式送出時點由 F4／F5 受控派送與供應商回執證明。
本檔只借用由 Host 管理的持久端及時鐘，在各次呼叫中暫存命令、UTC 與同槽狀態；不連外，
不快取人員、不建立 timer、queue 或工作，亦不負責排空 SDK。合成測試驗入列時限及續作。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>用同一原名額排序及交易邊界實作首邀、接受、婉拒與逾時。</summary>
public sealed class InvitationFlow
{
    private static readonly TimeSpan NextDispatchWindow = TimeSpan.FromMinutes(1);
    private readonly IChurchClock clock;
    private readonly SlotConcurrency concurrency;

    /// <summary>借用無狀態時鐘及 Host 擁有的單一持久交易 owner，不取得 SDK 或連線所有權。</summary>
    /// <param name="store">Host 建立並負責排空、關閉與 Dispose 的正式或合成同交易服務。</param>
    /// <param name="clock">可跨教會呼叫但不保存教會狀態的時鐘。</param>
    public InvitationFlow(IServiceSlotStore store, IChurchClock clock)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        concurrency = new SlotConcurrency(store ?? throw new ArgumentNullException(nameof(store)));
    }

    /// <summary>
    /// 只依原名額快照轉移一個狀態。持久端提交時須重驗 F8/F9 來源、目前接手權及 G3-1 日期，
    /// 所以此純編排器不以先前預覽取代權威權限與紅燈驗證。
    /// </summary>
    public Task<ServiceInvitationOutcome> ApplyAsync(ServiceInvitationCommand command, CancellationToken ct)
    {
        if (!command.IsValid) return Task.FromResult(ServiceInvitationOutcome.Rejected);
        return concurrency.ApplyAsync(command, slot => Decide(slot, command, clock.UtcNow.ToUniversalTime()), ct);
    }

    /// <summary>固定首順位、唯一接受、固定原名單及一分鐘內安排下一原順位。</summary>
    private static ServiceSlotMutation? Decide(ServiceSlotSnapshot slot, ServiceInvitationCommand command,
        DateTimeOffset now)
    {
        if (slot.Key != command.Key || slot.RowVersion != command.ExpectedRowVersion ||
            now.Offset != TimeSpan.Zero || slot.ServiceStartsAtUtc <= now)
            return null;

        switch (command.Action)
        {
            case ServiceInvitationAction.Open:
                if (slot.Status != ServiceSlotStatus.Planned)
                    return null;
                if (slot.OrderedCandidates.Count == 0)
                    return new ServiceSlotMutation(command, now, slot.WithState(ServiceSlotStatus.Gap, null, null, 0), null);
                return InviteNext(slot, command, now, slot.SkippedCount, now, slot.ResponseWindow);

            case ServiceInvitationAction.Accept:
                if (slot.Status != ServiceSlotStatus.AwaitingReply || slot.ActiveInvitation is not { } active ||
                    active.Invitation.Id != command.InvitationId || active.RecipientContactId != command.ActorContactId ||
                    active.Invitation.RespondByUtc <= now)
                    return null;
                var accepted = slot.WithState(ServiceSlotStatus.Accepted, null, active.RecipientContactId, slot.SkippedCount);
                return new ServiceSlotMutation(command, now, accepted, null);

            case ServiceInvitationAction.Decline:
            case ServiceInvitationAction.Expire:
                if (slot.Status != ServiceSlotStatus.AwaitingReply || slot.ActiveInvitation is not { } pending ||
                    pending.Invitation.Id != command.InvitationId ||
                    (command.Action == ServiceInvitationAction.Decline
                        ? pending.RecipientContactId != command.ActorContactId || pending.Invitation.RespondByUtc <= now
                        : pending.Invitation.RespondByUtc > now))
                    return null;
                var nextIndex = slot.SkippedCount + 1;
                var deadline = (command.Action == ServiceInvitationAction.Expire
                    ? pending.Invitation.RespondByUtc
                    : now).Add(NextDispatchWindow);
                return nextIndex >= slot.OrderedCandidates.Count
                    ? new ServiceSlotMutation(command, now,
                        slot.WithState(ServiceSlotStatus.Gap, null, null, nextIndex), null)
                    : InviteNext(slot, command, now, nextIndex, deadline, slot.ResponseWindow);

            default:
                return null;
        }
    }

    /// <summary>只以快照中的唯一下一順位建立一個邀請及出站值，不讀取目錄或追加候選。</summary>
    private static ServiceSlotMutation InviteNext(ServiceSlotSnapshot slot, ServiceInvitationCommand command,
        DateTimeOffset now, int nextIndex, DateTimeOffset dispatchBy, TimeSpan responseWindow)
    {
        var rank = nextIndex + 1;
        var invitationId = DeterministicGuid.Create(
            "Gs2.Service.Invitation.v1", slot.Key.OrganizationId, slot.Key.ChurchId, slot.Key.ChannelId,
            slot.Key.SlotId, rank, command.EventId);
        var respondBy = slot.ServiceStartsAtUtc < now.Add(responseWindow)
            ? slot.ServiceStartsAtUtc
            : now.Add(responseWindow);
        var invitation = new VolunteerServiceInvitation(invitationId, respondBy);
        var active = new ActiveServiceInvitation(rank, slot.OrderedCandidates[nextIndex], invitation);
        var next = slot.WithState(ServiceSlotStatus.AwaitingReply, active, null, nextIndex);
        var intent = new ServiceInviteIntent(slot.Key, command.EventId, invitation,
            active.RecipientContactId, dispatchBy);
        return new ServiceSlotMutation(command, now, next, intent);
    }
}
