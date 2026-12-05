/*
檔案整體說明
目的與定位：驗證 G1-4 的 T01 單張宮格探測在寫入前持久保全意圖，且只清理由該次探測確認擁有的宮格。
主要功能與流程：以合成 LINE SDK 及 F4 預算注入額度耗盡、建立回覆遺失、回傳其他宮格以及基線漂移。
成功案例核對建立與刪除各一筆、結果前後一致。未知狀態保留原意圖，使用同一證據目錄重跑時不得重送建立。
使用邊界與維護：每案只持有合成服務、獨立暫存目錄及測試資料。外部連線均未開啟，
測試完成後由目錄擁有者清理證據，離線結果不能視為 T01 實機成功。
*/
using Line.Messaging;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>保護探測只進入受控範圍，不重送未知建立，也不刪除他人既有的宮格。</summary>
public sealed class T01MenuPermissionProbeTests
{
    /// <summary>注入已有資料、錯誤識別及額度耗盡。檔案收據證明建立前已保存，且錯誤後未回報基線恢復。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("create-timeout")]
    [InlineData("foreign-id")]
    [InlineData("delete-budget")]
    [InlineData("baseline-drift")]
    public async Task MenuLimit_Probe_OnlyCreatesAndDeletesOneOwnedMenu(string scenario)
    {
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var baseline = new MenuChannelBaseline(Guid.NewGuid(), channel, 1, 0, 0, new string('A', 64));
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-delete", default))
            .ReturnsAsync(scenario != "delete-budget");
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-create", default))
            .ReturnsAsync(true);
        var rate = new MenuBuildRateBudget(budget.Object);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        using var root = new TestDirectory();
        var intent = Path.Combine(root.Path, "menu-probe-intent.json");
        var finished = Path.Combine(root.Path, "menu-probe-final.json");
        const string existing = "richmenu-existing";
        const string created = "richmenu-created";
        var before = new RichMenu { Name = "同 Channel 既有宮格" }.ToResponseRichMenu(existing);
        var provider = new List<ResponseRichMenu> { before };
        line.Setup(client => client.GetRichMenuListAsync()).ReturnsAsync(() => provider.ToArray());
        line.Setup(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>())).Returns((RichMenu menu) =>
        {
            Assert.True(File.Exists(intent));
            Assert.Contains(operation.ToString("N"), menu.Name, StringComparison.Ordinal);
            provider.Add(menu.ToResponseRichMenu(created));
            if (scenario == "create-timeout")
                return Task.FromException<string>(new TimeoutException("合成建立回覆遺失"));
            return Task.FromResult(scenario == "foreign-id" ? existing : created);
        });
        line.Setup(client => client.DeleteRichMenuAsync(created)).Returns(() =>
        {
            Assert.Equal(1, provider.RemoveAll(item => item.RichMenuId == created));
            return Task.CompletedTask;
        });
        var captures = 0;
        Task<MenuChannelBaseline> Capture(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            captures++;
            return Task.FromResult(scenario == "baseline-drift" && captures > 1
                ? baseline with { InventorySha256 = new string('B', 64) }
                : baseline);
        }

        Task Run() => T01MenuPermissionProbe.RunAsync(channel, operation, root.Path, line.Object, rate, Capture, default);
        if (scenario == "matched")
            await Run();
        else if (scenario == "create-timeout")
        {
            await Assert.ThrowsAsync<TimeoutException>(Run);
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
        }
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Run);

        var creates = scenario == "delete-budget" ? Times.Never() : Times.Once();
        var deletes = scenario is "matched" or "baseline-drift" ? Times.Once() : Times.Never();
        line.Verify(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>()), creates);
        line.Verify(client => client.DeleteRichMenuAsync(created), deletes);
        line.Verify(client => client.DeleteRichMenuAsync(existing), Times.Never());
        Assert.Equal(scenario != "delete-budget", File.Exists(intent));
        Assert.Equal(scenario == "matched", File.Exists(finished));
    }

    /// <summary>擁有本測試專用且隨機命名的證據資料夾，在所有 SDK 工作返回後清除。</summary>
    private sealed class TestDirectory : IDisposable
    {
        /// <summary>防止不同測試的建立意圖或收據互相覆蓋。</summary>
        internal string Path { get; } = Directory.CreateTempSubdirectory("gs2-t01-menu-").FullName;

        /// <summary>目錄內容只包含本次合成證據，沒有其他測試或產品路徑。</summary>
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
