/*
檔案整體說明
目的與定位：驗證 G1-4 換版組合確實切換權威名單中的既有宮格連結，清理前再度讀回確認。
主要功能與流程：以合成兩版宮格帳、會員名單與 LINE 替身注入批次提交後逾時、重掛舊版、寫入前連結漂移、SDK HTTP 錯誤及取消。
斷言重試僅補未完成的連結。批次解除前允許唯讀盤點，遇舊版引用不得寫入清理，且取消會排空有界查詢。
使用邊界與維護：名單、替身和所有可變狀態只存在於單一測試。借用資源在測試返回前排空，
不連外部服務，不保存實際會員資訊。
*/
using System.Globalization;
using System.Net;
using Line.Messaging;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>保護切換與清理之間的 LINE 讀回和資源生命週期。</summary>
public sealed class MenuSwapSessionTests
{
    /// <summary>第一批已寫但回覆遺失時只補第二批。歷史查證期間重掛舊版時，D365 狀態、刪除額度及供應商宮格都保持原值。</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task MenuSwap_RecoversAppliedBatchAndRequiresFreshCleanupProof(bool restoreOldLink, bool hasHistoricalProof, bool relinkDuringHistory)
    {
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        const string oldMenu = "richmenu-old";
        const string newMenu = "richmenu-new";
        var first = "U" + new string('1', 32);
        var second = "U" + new string('2', 32);
        var current = new Dictionary<string, string> { [first] = oldMenu, [second] = oldMenu };
        var firstBuild = new Build(channel, church);
        var secondBuild = new Build(channel, church);
        var oldLedger = CreateLedger(before, oldMenu);
        var newLedger = CreateLedger(after, newMenu);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        line.Setup(x => x.GetRichMenuIdOfUserAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => current[id]);
        var batches = new List<string>();
        line.Setup(x => x.LinkRichMenuToUsersAsync(newMenu, It.IsAny<IList<string>>()))
            .Returns((string _, IList<string> ids) =>
            {
                var id = Assert.Single(ids);
                batches.Add(id);
                current[id] = newMenu;
                return batches.Count == 1
                    ? Task.FromException(new TimeoutException("合成 LINE 換版回覆遺失"))
                    : Task.CompletedTask;
            });

        await using (var attempt = new MenuSwapSession(firstBuild, before, after, oldLedger,
            newLedger, line.Object, ReadMembers, 1))
            await Assert.ThrowsAsync<TimeoutException>(() => attempt.SwitchAndConfirmMembersAsync(1, default));
        Assert.True(firstBuild.Disposed);
        await using var retry = new MenuSwapSession(secondBuild, before, after, oldLedger,
            newLedger, line.Object, ReadMembers, 1, hasHistoricalProof ? ConfirmHistory : null);
        await retry.SwitchAndConfirmMembersAsync(1, default);
        Assert.Equal(new[] { first, second }, batches);
        Assert.All(current.Values, id => Assert.Equal(newMenu, id));

        var existing = new List<ResponseRichMenu>
        {
            new RichMenu().ToResponseRichMenu(oldMenu),
            new RichMenu().ToResponseRichMenu(newMenu)
        };
        line.Setup(x => x.GetRichMenuListAsync()).ReturnsAsync(() => existing.ToList());
        line.Setup(x => x.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList { Aliases = [] });
        line.Setup(x => x.GetDefaultRichMenuIdAsync()).ReturnsAsync(newMenu);
        var budget = new Mock<SpeechMessage.Scheduling.IChannelRateBudget>(MockBehavior.Strict);
        var rate = new MenuBuildRateBudget(budget.Object);
        if (restoreOldLink || !hasHistoricalProof)
        {
            if (restoreOldLink)
                current[first] = oldMenu;
            await Assert.ThrowsAsync<InvalidOperationException>(() => retry.DeleteAndConfirmPreviousAsync(rate, 1, default));
            Assert.False(oldLedger.Pending);
            line.Verify(x => x.DeleteRichMenuAsync(It.IsAny<string>()), Times.Never);
            return;
        }

        line.Setup(x => x.GetRichMenuAsync(oldMenu)).ThrowsAsync(
            new HttpRequestException("合成舊版已不存在", null, HttpStatusCode.NotFound));
        line.Setup(x => x.DeleteRichMenuAsync(oldMenu)).Returns(() =>
        {
            Assert.True(oldLedger.Pending);
            Assert.Equal(1, existing.RemoveAll(menu => menu.RichMenuId == oldMenu));
            return Task.CompletedTask;
        });
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-delete", default))
            .ReturnsAsync(true);
        if (relinkDuringHistory)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => retry.DeleteAndConfirmPreviousAsync(rate, 1, default));
            Assert.False(oldLedger.Pending);
            Assert.False(oldLedger.Cleaned);
            Assert.Equal(2, existing.Count);
            budget.VerifyNoOtherCalls();
            line.Verify(x => x.DeleteRichMenuAsync(It.IsAny<string>()), Times.Never);
            return;
        }

        Assert.True(await retry.DeleteAndConfirmPreviousAsync(rate, 1, default));
        Assert.True(oldLedger.Cleaned);
        Assert.Equal(newMenu, Assert.Single(existing).RichMenuId);

        Task<IReadOnlyList<string>> ReadMembers(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<string>>([first, second]);
        }

        Task ConfirmHistory(IReadOnlySet<string> oldIds, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(oldMenu, Assert.Single(oldIds));
            if (relinkDuringHistory)
                current[first] = oldMenu;
            return Task.CompletedTask;
        }

        Ledger CreateLedger(Guid version, string menu) =>
            new(new(Guid.NewGuid(), church, channel, "②", version.ToString("N"), menu, null,
                new string('a', 64), D365MenuSetState.Ready, null));
    }

    /// <summary>注入準備後的連結變更，驗證只改仍屬原版的會員，且異版或解除連結時整個批次零寫入。</summary>
    [Theory]
    [InlineData("richmenu-old", true, true)]
    [InlineData("richmenu-new", true, false)]
    [InlineData("richmenu-other-church", false, false)]
    [InlineData(null, false, false)]
    public async Task MenuSwap_RechecksAssignmentImmediatelyBeforeBatch(string? next, bool succeeds, bool writes)
    {
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var user = "U" + new string('a', 32);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        var reads = 0;
        var applied = false;
        line.Setup(x => x.GetRichMenuIdOfUserAsync(user)).Returns(() =>
        {
            if (++reads == 1)
                return Task.FromResult("richmenu-old");
            if (applied)
                return Task.FromResult("richmenu-new");
            return next is null
                ? Task.FromException<string>(new LineResponseException("合成個人連結已解除") { StatusCode = HttpStatusCode.NotFound })
                : Task.FromResult(next);
        });
        line.Setup(x => x.LinkRichMenuToUsersAsync("richmenu-new", It.IsAny<IList<string>>())).Returns((string _, IList<string> batch) =>
        {
            Assert.Equal(user, Assert.Single(batch));
            Assert.Equal(2, reads);
            applied = true;
            return Task.CompletedTask;
        });
        await using var swap = new MenuSwapSession(new Build(channel, church), before, after,
            new Ledger(Row(before, "richmenu-old")), new Ledger(Row(after, "richmenu-new")),
            line.Object, _ => Task.FromResult<IReadOnlyList<string>>([user]), 1);

        if (succeeds)
            await swap.SwitchAndConfirmMembersAsync(1, default);
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwitchAndConfirmMembersAsync(1, default));
            var rate = new MenuBuildRateBudget(new Mock<SpeechMessage.Scheduling.IChannelRateBudget>(MockBehavior.Strict).Object);
            await Assert.ThrowsAsync<InvalidOperationException>(() => swap.DeleteAndConfirmPreviousAsync(rate, 1, default));
        }
        Assert.Equal(writes, applied);
        Assert.Equal(succeeds ? 3 : 2, reads);
        line.Verify(x => x.LinkRichMenuToUsersAsync(It.IsAny<string>(), It.IsAny<IList<string>>()), writes ? Times.Once() : Times.Never());

        D365MenuSetRecord Row(Guid version, string menu) =>
            new(Guid.NewGuid(), church, channel, "②", version.ToString("N"), menu, null,
                new string('a', 64), D365MenuSetState.Ready, null);
    }

    /// <summary>SDK 的個人宮格 404 代表無直接連結，403 則維持原錯誤。兩者皆不可寫入供應商資源。</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task MenuSwap_SdkAssignmentStatus_OnlyNotFoundCanProceed(HttpStatusCode status)
    {
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var user = "U" + new string('a', 32);
        var error = new LineResponseException("合成 LINE 查詢結果") { StatusCode = status };
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        line.Setup(client => client.GetRichMenuIdOfUserAsync(user)).ThrowsAsync(error);
        await using var swap = new MenuSwapSession(new Build(channel, church), before, after,
            new Ledger(Row(before, "richmenu-old")), new Ledger(Row(after, "richmenu-new")),
            line.Object, _ => Task.FromResult<IReadOnlyList<string>>([user]), 1);
        if (status == HttpStatusCode.NotFound)
            await swap.SwitchAndConfirmMembersAsync(1, default);
        else
            Assert.Same(error, await Assert.ThrowsAsync<LineResponseException>(() =>
                swap.SwitchAndConfirmMembersAsync(1, default)));
        line.Verify(client => client.GetRichMenuIdOfUserAsync(user),
            status == HttpStatusCode.NotFound ? Times.Exactly(2) : Times.Once());
        line.VerifyNoOtherCalls();

        D365MenuSetRecord Row(Guid version, string menu) =>
            new(Guid.NewGuid(), church, channel, "②", version.ToString("N"), menu, null,
                new string('a', 64), D365MenuSetState.Ready, null);
    }

    /// <summary>同一 LINE 識別重複時拒絕整組候選，避免以相同身份重複呼叫供應商。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MenuSwap_RejectsDuplicateRosterOrIncompleteCapacityBeforeProviderIo(int reservedQuantity)
    {
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var user = "U" + new string('a', 32);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        await using var swap = new MenuSwapSession(new Build(channel, church), before, after,
            new Ledger(Row(before, "richmenu-old")), new Ledger(Row(after, "richmenu-new")),
            line.Object, _ => Task.FromResult<IReadOnlyList<string>>(reservedQuantity == 1 ? [user, user] : [user]), 500);
        await Assert.ThrowsAsync<InvalidOperationException>(() => swap.SwitchAndConfirmMembersAsync(reservedQuantity, default));
        line.VerifyNoOtherCalls();

        D365MenuSetRecord Row(Guid version, string menu) =>
            new(Guid.NewGuid(), church, channel, "②", version.ToString("N"), menu, null,
                new string('a', 64), D365MenuSetState.Ready, null);
    }

    /// <summary>已發出的八路查詢在取消後仍由呼叫端等完，剩餘名單不會發出查詢或寫入。</summary>
    [Fact]
    public async Task MenuSwap_CancellationDrainsStartedProviderReads()
    {
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var roster = Enumerable.Range(1, 16)
            .Select(index => "U" + index.ToString("x32", CultureInfo.InvariantCulture)).ToArray();
        using var cancellation = new CancellationTokenSource();
        var atLimit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var started = 0;
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        line.Setup(x => x.GetRichMenuIdOfUserAsync(It.IsAny<string>())).Returns(async () =>
        {
            Interlocked.Increment(ref active);
            if (Interlocked.Increment(ref started) == 8)
                atLimit.TrySetResult();
            try
            {
                await release.Task;
                return "richmenu-old";
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        await using var swap = new MenuSwapSession(new Build(channel, church), before, after,
            new Ledger(Row(before, "richmenu-old")), new Ledger(Row(after, "richmenu-new")),
            line.Object, _ => Task.FromResult<IReadOnlyList<string>>(roster), 500);
        var operation = swap.SwitchAndConfirmMembersAsync(1, cancellation.Token);
        try
        {
            await atLimit.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            Assert.False(operation.IsCompleted);
            Assert.Equal(8, Volatile.Read(ref active));
        }
        finally
        {
            cancellation.Cancel();
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        }
        Assert.Equal(0, Volatile.Read(ref active));
        Assert.Equal(8, Volatile.Read(ref started));
        line.Verify(x => x.LinkRichMenuToUsersAsync(It.IsAny<string>(), It.IsAny<IList<string>>()), Times.Never);

        D365MenuSetRecord Row(Guid version, string menu) =>
            new(Guid.NewGuid(), church, channel, "②", version.ToString("N"), menu, null,
                new string('a', 64), D365MenuSetState.Ready, null);
    }

    /// <summary>替代已就緒的建置階段，只記錄當次換版是否已歸還建置 owner。</summary>
    private sealed class Build(Guid channel, Guid church) : IMenuBuildSession
    {
        /// <summary>本案使用一張已發布的宮格，供換版核對新版帳完整性。</summary>
        public MenuSetCandidate Candidate { get; } = MenuSetPlanner.BuildCandidate(channel, church,
            [new MenuSetTemplateEntry(Guid.NewGuid(), MenuRole.Member, "合成換版宮格", null)], 12);
        /// <summary>固定測試 Channel。</summary>
        public Guid ChannelId => channel;
        /// <summary>固定測試教會。</summary>
        public Guid ChurchId => church;
        /// <summary>驗證逾時離開時 owner 確定釋放。</summary>
        public bool Disposed { get; private set; }
        /// <summary>建置已在本案起點完成。</summary>
        public Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry entry, CancellationToken ct) => throw new NotSupportedException();
        /// <summary>切換不得建立新發起紀錄。</summary>
        public Task MarkCreateAttemptedAsync(MenuSetTemplateEntry entry, CancellationToken ct) => throw new NotSupportedException();
        /// <summary>切換不得建立新宮格。</summary>
        public Task<string> CreateAsync(MenuSetTemplateEntry entry, CancellationToken ct) => throw new NotSupportedException();
        /// <summary>圖片確認已在本案起點完成。</summary>
        public Task ConfirmReadyAsync(MenuSetTemplateEntry entry, string providerId, CancellationToken ct) => throw new NotSupportedException();
        /// <summary>發布已在本案起點完成。</summary>
        public Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> ready, CancellationToken ct) => throw new NotSupportedException();
        /// <summary>歸還替身所有權，無背景資源須另行歸還。</summary>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>合成單一版本的唯讀資料帳，供測試觀察清理是否開始。</summary>
    private sealed class Ledger(D365MenuSetRecord row) : IMenuCleanupLedger
    {
        /// <summary>清理工作是否曾提交待清理狀態。</summary>
        public bool Pending { get; private set; }
        /// <summary>確認供應商讀回舊版消失後才記錄完成。</summary>
        public bool Cleaned { get; private set; }
        /// <summary>交付固定範圍的已就緒合成版本。</summary>
        public IReadOnlyList<D365MenuSetRecord> Read(CancellationToken ct) => [row];
        /// <summary>此替身只代表固定有效範圍，保留呼叫端取消語意。</summary>
        public void VerifyChannel(CancellationToken ct) => ct.ThrowIfCancellationRequested();
        /// <summary>記錄清理階段是否跨過寫入門檻。</summary>
        public void MarkPending(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct) => Pending = true;
        /// <summary>供應商確定已清理時保留可供測試斷言的完成狀態。</summary>
        public void MarkCleaned(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct) => Cleaned = true;
    }
}
