/*
檔案整體說明
目的與定位：驗證 G1-4 的 LINE 盤點與權威宮格帳完全一致才可產生容量初始化資料。
主要功能與流程：以合成 ILineMessagingClient 提供同名但不同正式 ID 的宮格及 alias，分別注入無主資源、
異 Channel、重複正式身分、錯指 alias、未就緒資料及讀取取消，驗證整批拒絕與正確分組。
使用邊界與維護：本案只使用純值資料與單次 Moq 替身，不持有憑證、HTTP、SQL 或 D365 租約。以固定回應
驗證唯一准許的 LINE 讀取操作；測試資源於當案結束後不保留，結果不代表 T01 已盤點。
*/
using Line.Messaging;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>使用真核對程式及合成 LINE 回應，確認宮格和 alias 都以正式識別核對。</summary>
public sealed class MenuInventoryReconcilerTests
{
    /// <summary>只有完整一致的 LINE 與 D365 資料能產出容量候選，錯誤案例都在初始化前停止。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("unknown-menu")]
    [InlineData("cross-channel")]
    [InlineData("duplicate-menu")]
    [InlineData("duplicate-d365-id")]
    [InlineData("duplicate-role")]
    [InlineData("duplicate-role-across-operations")]
    [InlineData("wrong-alias-target")]
    [InlineData("unknown-alias")]
    [InlineData("pending")]
    public async Task Reconcile_MatchesFullChannelByStableIdentities(string scenario)
    {
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var first = new D365MenuSetRecord(Guid.NewGuid(), church, channel, "⑤", "v7", "richmenu-one", "church-staff-m",
            null, D365MenuSetState.Ready, null);
        var second = first with { Id = Guid.NewGuid(), RoleCode = "⑥", RichMenuId = "richmenu-two", AliasId = null };
        second = scenario switch
        {
            "duplicate-d365-id" => second with { Id = first.Id },
            "duplicate-role" or "duplicate-role-across-operations" => second with { RoleCode = first.RoleCode },
            "cross-channel" => second with { ChannelId = Guid.NewGuid() },
            "pending" => second with { State = D365MenuSetState.Creating },
            _ => second
        };
        List<ResponseRichMenu> menus = [Menu("richmenu-one"), Menu("richmenu-two"), Menu("richmenu-shared")];
        if (scenario == "unknown-menu") menus.Add(Menu("richmenu-orphan"));
        if (scenario == "duplicate-menu") menus.Add(Menu("richmenu-one"));
        List<RichMenuAlias> aliases =
        [
            Alias("church-staff-m", scenario == "wrong-alias-target" ? "richmenu-two" : "richmenu-one"),
            Alias("shared-home", "richmenu-shared")
        ];
        if (scenario == "unknown-alias") aliases.Add(Alias("unexpected", "richmenu-two"));

        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        line.Setup(item => item.GetRichMenuListAsync()).ReturnsAsync(menus);
        line.Setup(item => item.GetRichMenuAliasListAsync()).ReturnsAsync(new RichMenuAliasList { Aliases = aliases });
        MenuInventoryBinding[] rows =
        [
            new(first, operation),
            new(second, scenario == "duplicate-role-across-operations" ? Guid.NewGuid() : operation)
        ];
        SystemMenuInventoryEntry[] shared = [new("richmenu-shared", "shared-home")];

        if (scenario == "matched")
        {
            var candidate = await MenuInventoryReconciler.ReadAsync(channel, line.Object, rows, shared, CancellationToken.None);
            Assert.Equal(new MenuCapacityInventoryItem(church, operation, 2), Assert.Single(candidate));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => MenuInventoryReconciler.ReadAsync(channel, line.Object, rows, shared, CancellationToken.None));
        }
        line.Verify(item => item.GetRichMenuListAsync(), Times.AtMostOnce);
        line.Verify(item => item.GetRichMenuAliasListAsync(), Times.AtMostOnce);
        line.VerifyNoOtherCalls();
    }

    /// <summary>LINE SDK 回傳前即使收到取消也要完整等候。取消後禁止再讀 alias 或發布候選。</summary>
    [Fact]
    public async Task Reconcile_CancellationDrainsProviderReadAndNeverReadsAliases()
    {
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        var pending = new TaskCompletionSource<IList<ResponseRichMenu>>(TaskCreationOptions.RunContinuationsAsynchronously);
        line.Setup(item => item.GetRichMenuListAsync()).Returns(pending.Task);
        using var cancellation = new CancellationTokenSource();
        var work = MenuInventoryReconciler.ReadAsync(Guid.NewGuid(), line.Object, [], [], cancellation.Token);
        await cancellation.CancelAsync();
        Assert.False(work.IsCompleted);
        pending.SetResult([]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => work);
        line.Verify(item => item.GetRichMenuListAsync(), Times.Once);
        line.VerifyNoOtherCalls();
    }

    /// <summary>故意讓所有合成宮格使用同一顯示名稱，以證明核對以正式 ID 為準。</summary>
    private static ResponseRichMenu Menu(string id) => new(id, new RichMenu { Name = "合成宮格" });

    /// <summary>只建構合成 alias 定義，沒有外部 I/O 或真實帳號。</summary>
    private static RichMenuAlias Alias(string name, string target) =>
        new() { RichMenuAliasId = name, RichMenuId = target };
}
