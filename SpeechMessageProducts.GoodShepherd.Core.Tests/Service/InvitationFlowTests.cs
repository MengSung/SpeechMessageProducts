/*
檔案整體說明
目的與定位：G3-3 對邀請、原事件讀回與名額並行的合成測試，保護原教會、原 Channel 與三人名單。
主要功能與流程：透過真實候選規劃與邀請核心，注入假 UTC 時鐘、錯身分、原版本並行與提交後回覆遺失。
以假持久端的封閉交易核對名額、稽核與單一通知意圖。測試會刻意控制兩個操作都讀到同一版本。
使用邊界與維護：每案擁有獨立假時鐘和記憶體交易槽。並行測試用兩個有限次數的讀取閘，呼叫全數等待回收。
不建立真實租約、連線或推播，不代表 D365 的持久 CAS 或供應商投遞已驗。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>保護交易界線內唯一名額與名單，並以固定 UTC 驗遞補時間。</summary>
public sealed class InvitationFlowTests
{
    /// <summary>管理員開啟後只建立首位意圖，重新開啟不再出現其他收件人。</summary>
    [Fact]
    public async Task Service_OnlyRank1Invited()
    {
        var rig = new Rig();
        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Open));
        var first = Assert.Single(rig.Store.Outbox);
        Assert.Equal(rig.Contacts[0], first.RecipientContactId);
        Assert.Equal(rig.Key, first.Key);
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.ApplyAsync(ServiceInvitationAction.Open));
        Assert.Single(rig.Store.Outbox);
    }

    /// <summary>婉拒或到期只遞補原次位，追蹤從決定或到期起算的六十秒上限。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Service_DeclineOrTimeout_NextRankWithin1Min(bool expired)
    {
        var rig = new Rig();
        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Open));
        var first = Assert.Single(rig.Store.Outbox);
        if (expired) rig.Clock.UtcNow = first.Invitation.RespondByUtc.AddSeconds(17);
        var start = expired ? first.Invitation.RespondByUtc : rig.Clock.UtcNow;

        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(expired ? ServiceInvitationAction.Expire : ServiceInvitationAction.Decline));

        var next = rig.Store.Outbox[1];
        Assert.Equal(rig.Contacts[1], next.RecipientContactId);
        Assert.Equal(start.AddMinutes(1), next.DispatchByUtc);
        Assert.InRange(rig.Clock.UtcNow, start, next.DispatchByUtc);
        Assert.NotEqual(first.Invitation.Id, next.Invitation.Id);
    }

    /// <summary>同工可見的邀請純值只含原邀請及回覆時間。</summary>
    [Fact]
    public async Task Service_RankNeverShownToVolunteer()
    {
        var rig = new Rig();
        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Open));
        var view = Assert.Single(rig.Store.Outbox).Invitation;
        var properties = view.GetType().GetProperties().Select(property => property.Name).ToArray();
        Assert.Equal(2, properties.Length);
        Assert.Contains(nameof(VolunteerServiceInvitation.Id), properties);
        Assert.Contains(nameof(VolunteerServiceInvitation.RespondByUtc), properties);
        Assert.Equal(nameof(VolunteerServiceInvitation), view.ToString());
    }

    /// <summary>兩個原事件讀到同版後並行接受，只有一筆決定和一筆原接受稽核成立。</summary>
    [Fact]
    public async Task Service_ConcurrentAccept_OneWins()
    {
        var rig = new Rig();
        await rig.ApplyAsync(ServiceInvitationAction.Open);
        var first = rig.Command(ServiceInvitationAction.Accept);
        var second = first with { EventId = Guid.NewGuid() };
        rig.Store.GateTwoReads();

        var outcomes = await Task.WhenAll(rig.Flow.ApplyAsync(first, default), rig.Flow.ApplyAsync(second, default));
        Assert.Contains(ServiceInvitationOutcome.Applied, outcomes);
        Assert.Contains(ServiceInvitationOutcome.Conflict, outcomes);
        Assert.Equal(2, outcomes.Length);
        Assert.Equal(rig.Contacts[0], rig.Store.Slot.AcceptedContactId);
        var appliedCommand = outcomes[0] == ServiceInvitationOutcome.Applied ? first : second;
        Assert.Equal(ServiceInvitationOutcome.Replayed, await rig.Flow.ApplyAsync(appliedCommand, default));
        Assert.Single(rig.Store.Receipts.Where(receipt => receipt.Command.Action == ServiceInvitationAction.Accept));
        Assert.Single(rig.Store.Outbox);
    }

    /// <summary>零名單或已有名單全數婉拒後，名額成為缺口且沒有外查或新增邀請。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Service_NoCandidates_BecomesGap(int count)
    {
        var rig = new Rig(count);
        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Open));
        for (var i = 0; i < count; i++)
        {
            Assert.Equal(rig.Contacts[i], rig.Store.Outbox[i].RecipientContactId);
            Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Decline));
        }
        Assert.Equal(ServiceSlotStatus.Gap, rig.Store.Slot.Status);
        Assert.Equal(count, rig.Store.Outbox.Count);
        Assert.Null(rig.Store.Slot.ActiveInvitation);
    }

    /// <summary>拒絕錯教會、錯 Channel、錯人、換邀請或已到期的回覆，不把舊邀請傳到新一位。</summary>
    [Fact]
    public async Task ScopeInviteAndTimeFencesFailClosed()
    {
        var rig = new Rig();
        await rig.ApplyAsync(ServiceInvitationAction.Open);
        var original = rig.Command(ServiceInvitationAction.Accept);
        var first = Assert.Single(rig.Store.Outbox);
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            original with { Key = original.Key with { ChurchId = Guid.NewGuid() } }, default));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            original with { Key = original.Key with { ChannelId = Guid.NewGuid() } }, default));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            original with { ActorContactId = rig.Contacts[1] }, default));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            original with { InvitationId = Guid.NewGuid() }, default));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.ApplyAsync(ServiceInvitationAction.Expire));
        rig.Clock.UtcNow = first.Invitation.RespondByUtc;
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(original, default));
        Assert.Equal(ServiceInvitationOutcome.Applied, await rig.ApplyAsync(ServiceInvitationAction.Expire));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            original with { ExpectedRowVersion = rig.Store.Slot.RowVersion }, default));
        Assert.Equal(rig.Contacts[1], rig.Store.Outbox[1].RecipientContactId);
    }

    /// <summary>提交後回覆遺失立即查原事件，無可證結果維持未知且只允許原事件復查。</summary>
    [Fact]
    public async Task UnknownCommitReadsTheOriginalEventAndNeverSendsAnotherIntent()
    {
        var rig = new Rig();
        await rig.ApplyAsync(ServiceInvitationAction.Open);
        var decline = rig.Command(ServiceInvitationAction.Decline);
        rig.Store.SimulateLostCommitResponse = true;
        rig.Store.DeferReceipt = true;

        Assert.Equal(ServiceInvitationOutcome.Unknown, await rig.Flow.ApplyAsync(decline, default));
        Assert.Equal(2, rig.Store.Outbox.Count);
        Assert.Equal(2, rig.Store.CommitAttempts);
        rig.Store.DeferReceipt = false;

        Assert.Equal(ServiceInvitationOutcome.Replayed, await rig.Flow.ApplyAsync(decline, default));
        Assert.Equal(ServiceInvitationOutcome.Rejected, await rig.Flow.ApplyAsync(
            decline with { Action = ServiceInvitationAction.Accept }, default));
        Assert.Equal(2, rig.Store.CommitAttempts);
        Assert.Equal(2, rig.Store.Outbox.Count);
    }

    /// <summary>每案以三個正式 Contact 和不共用的教會組成標準作業，不保留使用者物件。</summary>
    private sealed class Rig
    {
        /// <summary>固定台北服務測試的 UTC 起始，不受主機時區影響。</summary>
        internal ManualClock Clock { get; } = new();

        /// <summary>只有本案讀寫的站外合成交易。</summary>
        internal TestStore Store { get; }

        /// <summary>由個案持有的真實邀請服務。</summary>
        internal InvitationFlow Flow { get; }

        /// <summary>本案原組織、教會、Channel 與名額。</summary>
        internal ServiceSlotKey Key { get; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        /// <summary>按管理員原順序提供的正式人員。</summary>
        internal Guid[] Contacts { get; } = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

        private readonly Guid administrator = Guid.NewGuid();

        /// <summary>用真實規劃器建立當次唯讀名單，提供可驗的正式名額初版。</summary>
        internal Rig(int count = 3)
        {
            var clock = new ChurchClock(Clock);
            var start = Clock.UtcNow.AddDays(14);
            var slot = new ServicePlanningSlot(Key.OrganizationId, Key.ChurchId, "Asia/Taipei", Key.SlotId,
                Guid.NewGuid(), new ServiceTimeRange(start, start.AddHours(1)), [], 10);
            var selected = Contacts.Take(count)
                .Select(contact => new ServiceCandidate(new CalendarScope(Key.OrganizationId, Key.ChurchId, contact, "Asia/Taipei"), [], []))
                .ToArray();
            var plan = new CandidatePlanner(new ConflictChecker(clock)).Plan(slot, selected, default);
            Store = new TestStore(ServiceSlotSnapshot.FromPlan(Key, plan, start, TimeSpan.FromDays(7)));
            Flow = new InvitationFlow(Store, clock);
        }

        /// <summary>模擬已驗管理員或同工身分，排程到期沒有外部使用者。</summary>
        internal ServiceInvitationCommand Command(ServiceInvitationAction action)
        {
            var active = Store.Slot.ActiveInvitation;
            var actor = action switch
            {
                ServiceInvitationAction.Open => administrator,
                ServiceInvitationAction.Expire => Guid.Empty,
                _ => active?.RecipientContactId ?? Guid.Empty
            };
            return new ServiceInvitationCommand(Key, Guid.NewGuid(), Store.Slot.RowVersion, action, actor,
                action == ServiceInvitationAction.Open ? Guid.Empty : active?.Invitation.Id ?? Guid.Empty);
        }

        /// <summary>以各次取得的原命令觸發真實邀請服務。</summary>
        internal Task<ServiceInvitationOutcome> ApplyAsync(ServiceInvitationAction action) => Flow.ApplyAsync(Command(action), default);
    }

    /// <summary>測試自己擁有的純 UTC 時鐘，不啟動計時背景流程。</summary>
    private sealed class ManualClock : IClock
    {
        /// <summary>各案可直接調整，只由測試設定且在並行讀前固定。</summary>
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 1, 0, 0, TimeSpan.Zero);
    }

    /// <summary>合成持久端，以一個鎖同時提交名額、原事件和出站；其字典及閘只由單案擁有。</summary>
    private sealed class TestStore(ServiceSlotSnapshot initial) : IServiceSlotStore
    {
        private readonly object gate = new();
        private TaskCompletionSource<bool>? secondRead;
        private int remainingReaders;

        /// <summary>已提交的唯一名額快照，在工作排空後核對。</summary>
        internal ServiceSlotSnapshot Slot { get; private set; } = initial;

        /// <summary>同槽交易固定收到的出站紀錄。</summary>
        internal List<ServiceInviteIntent> Outbox { get; } = [];

        /// <summary>合成稽核，使用時所有併行工作均已等候。</summary>
        internal List<ServiceInvitationReceipt> Receipts { get; } = [];

        /// <summary>只計實際提交嘗試，回讀與拒絕不計。</summary>
        internal int CommitAttempts { get; private set; }

        /// <summary>寫入成功後回傳未知以模擬網路回覆遺失。</summary>
        internal bool SimulateLostCommitResponse { get; set; }

        /// <summary>測試可暫時隱藏新提交的原事件讀回，模擬即時權威確認中斷。</summary>
        internal bool DeferReceipt { get; set; }

        /// <summary>兩個工作必須讀到同一初版才放行，後續讀回直接完成。</summary>
        internal void GateTwoReads()
        {
            remainingReaders = 2;
            secondRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>同槽原事件讀回，其他組織、教會或 Channel 不得取到回執。</summary>
        public Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(DeferReceipt || command.Key != Slot.Key
                    ? null
                    : Receipts.Find(item => item.Command.EventId == command.EventId));
        }

        /// <summary>以取得時的快照模擬原版本，兩個測試工作就緒後連同閘一併排空。</summary>
        public async Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Task? pause = null;
            ServiceSlotSnapshot? result;
            lock (gate)
            {
                result = command.Key == Slot.Key ? Slot : null;
                if (remainingReaders > 0 && secondRead is not null)
                {
                    pause = secondRead.Task;
                    if (--remainingReaders == 0) secondRead.SetResult(true);
                }
            }
            if (pause is not null) await pause;
            return result;
        }

        /// <summary>原事件與同版只寫一次。刻意回覆未知時仍以同一稽核找回，不產生別的出站。</summary>
        public Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                CommitAttempts++;
                if (mutation.Command.ExpectedRowVersion != Slot.RowVersion)
                    return Task.FromResult(ServiceSlotCommitOutcome.Conflict);
                Slot = new ServiceSlotSnapshot(mutation.Next.Key, mutation.Next.OrderedCandidates,
                    Slot.RowVersion + 1, mutation.Next.ServiceStartsAtUtc, mutation.Next.ResponseWindow,
                    mutation.Next.Status, mutation.Next.ActiveInvitation, mutation.Next.AcceptedContactId,
                    mutation.Next.SkippedCount);
                Receipts.Add(new ServiceInvitationReceipt(mutation.Command, Slot.RowVersion, Slot.Status));
                if (mutation.Outbox is { } intent) Outbox.Add(intent);
                return Task.FromResult(SimulateLostCommitResponse ? ServiceSlotCommitOutcome.Unknown : ServiceSlotCommitOutcome.Applied);
            }
        }
    }
}
