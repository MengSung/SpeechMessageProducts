/*
檔案整體說明
目的與定位：驗證 F4 menu-build 候選在 LINE 建立結果未知、工作重送和同 Channel 限額三種情況下可安全續跑。
主要功能與流程：每案使用自己的合成持久帳與供應商讀回替身。故障在模擬 LINE 已接受第一次建立後發生，第二次
執行須從同一候選的讀回 ID 繼續，不得重複建立。三間教會共用一個假時鐘預算，跨整點繼續並維持各自的七筆
宮格與原子發布快照。另驗證帳上已送出但供應商無法讀回時，整組不發布且不再建立。
使用邊界與維護：替身僅在單案保存有界純值，無計時器、Session、連線或需釋放的背景工作；所有工作皆 await。
本測試驗證流程契約，F4 SQL 跨程序與 UTC 延期由 Scheduling.Tests 負責，LINE／D365 實機另依計畫守門。
*/
using System.Collections.Concurrent;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以明確故障注入驗證建置重跑、正式 ID 隔離及同 Channel 時段限額。</summary>
public sealed class MenuBuildBatchTests
{
    /// <summary>LINE 已接受請求但回覆中斷，重跑必須採用權威讀回的 ID，且整組只發布完整快照。</summary>
    [Fact]
    public async Task MenuBuild_Rerun_NoDuplicate()
    {
        var rate = new HourlyBudget(100);
        var builder = new MenuBuildBatch(new MenuBuildRateBudget(rate));
        var candidate = Candidate(Guid.NewGuid());
        var store = new MenuBuildFixture(candidate) { FailAfterCreate = true };
        await Assert.ThrowsAsync<IOException>(() => builder.RunAsync(candidate, store, CancellationToken.None));
        Assert.Empty(store.Published);

        Assert.True(await builder.RunAsync(candidate, store, CancellationToken.None));
        Assert.True(await builder.RunAsync(candidate, store, CancellationToken.None));

        Assert.Equal(7, store.ProviderCount);
        Assert.Equal(7, store.CreateCalls);
        Assert.Equal(7, rate.UsedFor(candidate.ChannelId, 0));
        Assert.Equal(7, store.Published.Count);
        Assert.Equal(7, store.Published.Select(item => item.ProviderId).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>三個獨立教會同一 Channel 用掉共同時段額度，各自續跑七張且沒有跨教會發佈。</summary>
    [Fact]
    public async Task MenuBuild_ThreeChurches_RespectsHourlyLimit()
    {
        var rate = new HourlyBudget(10);
        var builder = new MenuBuildBatch(new MenuBuildRateBudget(rate));
        var channel = Guid.NewGuid();
        var candidates = Enumerable.Range(0, 3).Select(_ => Candidate(channel)).ToArray();
        var stores = candidates.Select(candidate => new MenuBuildFixture(candidate)).ToArray();

        var firstHour = await RunAllAsync();
        Assert.Contains(false, firstHour);
        Assert.Equal(10, rate.UsedFor(channel, 0));
        rate.AdvanceHour();
        var secondHour = await RunAllAsync();
        Assert.Contains(false, secondHour);
        Assert.Equal(10, rate.UsedFor(channel, 1));
        rate.AdvanceHour();
        Assert.All(await RunAllAsync(), result => Assert.True(result));
        Assert.Equal(1, rate.UsedFor(channel, 2));

        Assert.All(stores, store =>
        {
            Assert.Equal(7, store.ProviderCount);
            Assert.Equal(7, store.Published.Count);
        });
        Assert.Equal(21, stores.SelectMany(store => store.Published)
            .Select(item => item.ProviderId).Distinct(StringComparer.Ordinal).Count());
        return;

        Task<bool[]> RunAllAsync() => Task.WhenAll(candidates.Select((candidate, index) =>
            Task.Run(() => builder.RunAsync(candidate, stores[index], CancellationToken.None))));
    }

    /// <summary>帳上有未釐清的建立時不得重送，避免 LINE 已完成建立卻回覆不明造成重複。</summary>
    [Fact]
    public async Task MenuBuild_UnknownCreateWithoutReadback_StopsBeforeAnotherCreate()
    {
        var rate = new HourlyBudget(100);
        var builder = new MenuBuildBatch(new MenuBuildRateBudget(rate));
        var candidate = Candidate(Guid.NewGuid());
        var store = new MenuBuildFixture(candidate) { FailBeforeCreate = true };
        await Assert.ThrowsAsync<IOException>(() => builder.RunAsync(candidate, store, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => builder.RunAsync(candidate, store, CancellationToken.None));

        Assert.Equal(1, store.CreateCalls);
        Assert.Equal(1, rate.UsedFor(candidate.ChannelId, 0));
        Assert.Empty(store.Published);
    }

    private static MenuSetCandidate Candidate(Guid channel) =>
        MenuSetPlanner.BuildCandidate(channel, Guid.NewGuid(),
            Enumerable.Range(1, 7).Select(role => new MenuSetTemplateEntry(Guid.NewGuid(),
                (MenuRole)role, "Shared display label", null)), 12);

    /// <summary>單案合成 SQL 計數，故意按 Channel 及時段共享以驗證並行，沒有外部資源。</summary>
    private sealed class HourlyBudget(int limit) : IChannelRateBudget
    {
        private readonly object gate = new();
        private readonly Dictionary<(string Channel, int Hour), int> used = new();
        private int hour;
        internal void AdvanceHour() { lock (gate) hour++; }

        internal int UsedFor(Guid channel, int offset)
        {
            lock (gate) return used.GetValueOrDefault((channel.ToString("N"), offset));
        }

        public Task<bool> TryAcquireAsync(string product, string channelKey, string operation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(GoodShepherd2Product.Name, product);
            Assert.Equal("richmenu-create", operation);
            lock (gate)
            {
                var key = (channelKey, hour);
                var count = used.GetValueOrDefault(key);
                if (count == limit) return Task.FromResult(false);
                used[key] = count + 1;
                return Task.FromResult(true);
            }
        }
    }

    /// <summary>單教會合成帳與讀回；只在本測試存活，無處置資源且不依賴外部服務。</summary>
    private sealed class MenuBuildFixture(MenuSetCandidate candidate) : IMenuBuildRun
    {
        private readonly ConcurrentDictionary<Guid, string> provider = new();
        private readonly HashSet<Guid> started = new();
        public Guid ChannelId => candidate.ChannelId;
        public Guid ChurchId => candidate.ChurchId;
        internal bool FailAfterCreate { get; set; }
        internal bool FailBeforeCreate { get; set; }
        internal int CreateCalls { get; private set; }
        internal int ProviderCount => provider.Count;
        internal IReadOnlyList<MenuBuildReadyItem> Published { get; private set; } = [];

        public Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken) =>
            Task.FromResult(provider.TryGetValue(entry.TemplateId, out var id)
                ? new MenuBuildReadback(MenuBuildReadbackStatus.Found, id)
                : new MenuBuildReadback(started.Contains(entry.TemplateId)
                    ? MenuBuildReadbackStatus.Unknown : MenuBuildReadbackStatus.NeverAttempted, null));

        public Task MarkCreateAttemptedAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken)
        {
            Assert.True(started.Add(entry.TemplateId));
            return Task.CompletedTask;
        }

        public Task<string> CreateAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken)
        {
            CreateCalls++;
            if (FailBeforeCreate)
                throw new IOException("Injected failure before provider side effect.");
            Assert.Contains(entry.TemplateId, started);
            var id = "richmenu-" + Guid.NewGuid().ToString("N");
            Assert.True(provider.TryAdd(entry.TemplateId, id));
            if (FailAfterCreate)
            {
                FailAfterCreate = false;
                throw new IOException("Injected loss of response after create.");
            }
            return Task.FromResult(id);
        }

        public Task ConfirmReadyAsync(MenuSetTemplateEntry entry, string providerId, CancellationToken cancellationToken)
        {
            Assert.Equal(providerId, provider[entry.TemplateId]);
            return Task.CompletedTask;
        }

        public Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> ready, CancellationToken cancellationToken)
        {
            Assert.Equal(candidate.Entries.Select(entry => entry.TemplateId),
                ready.Select(item => item.TemplateId));
            Published = ready;
            return Task.CompletedTask;
        }
    }
}
