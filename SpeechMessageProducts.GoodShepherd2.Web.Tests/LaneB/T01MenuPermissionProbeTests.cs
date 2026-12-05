/*
檔案整體說明
目的與定位：驗證 G1-4 的 T01 單張宮格探測在寫入前持久保全意圖，且只清理由該次探測確認擁有的宮格。
主要功能與流程：以合成 LINE SDK 及 F4 預算注入額度耗盡、額度回覆遺失、建立與刪除回覆遺失、讀回逾時、錯誤宮格、基線漂移及額度申領跨 UTC 整點。
成功案例核對建立與刪除各一筆、結果前後一致。回覆及權威確認分開驗證，未知狀態保留原意圖且原目錄禁止重送。
使用邊界與維護：每案只持有合成服務、獨立暫存目錄及測試資料。外部連線均未開啟，
測試完成後由目錄擁有者清理證據，離線結果不能視為 T01 實機成功。
*/
using System.Text.Json;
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
    [InlineData("readback-timeout")]
    [InlineData("delete-timeout")]
    [InlineData("delete-budget")]
    [InlineData("budget-timeout")]
    [InlineData("budget-hour-rollover")]
    [InlineData("baseline-drift")]
    public async Task MenuLimit_Probe_OnlyCreatesAndDeletesOneOwnedMenu(string scenario)
    {
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var baseline = new MenuChannelBaseline(Guid.NewGuid(), channel, 1, 0, 0, new string('A', 64));
        using var root = new TestDirectory();
        var intent = Path.Combine(root.Path, "menu-probe-intent.json");
        var budgetConfirmed = Path.Combine(root.Path, "menu-probe-budget.json");
        var clock = new ProbeClock();
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-delete", default))
            .Returns(() =>
            {
                if (scenario == "budget-hour-rollover")
                    clock.AdvanceOneSecond();
                return Task.FromResult(scenario != "delete-budget");
            });
        var createBudget = budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-create", default));
        if (scenario == "budget-timeout")
            createBudget.ThrowsAsync(new TimeoutException("合成額度回覆遺失"));
        else
            createBudget.ReturnsAsync(true);
        var rate = new MenuBuildRateBudget(budget.Object);
        var line = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        var returned = Path.Combine(root.Path, "menu-probe-create-response.json");
        var confirmed = Path.Combine(root.Path, "menu-probe-created.json");
        var deleteResponse = Path.Combine(root.Path, "menu-probe-delete-response.json");
        var finished = Path.Combine(root.Path, "menu-probe-final.json");
        const string existing = "richmenu-existing";
        const string created = "richmenu-created";
        var before = new RichMenu { Name = "同 Channel 既有宮格" }.ToResponseRichMenu(existing);
        var provider = new List<ResponseRichMenu> { before };
        line.Setup(client => client.GetRichMenuListAsync()).Returns(() =>
            scenario == "readback-timeout" && provider.Count > 1
                ? Task.FromException<IList<ResponseRichMenu>>(new TimeoutException("合成建立後盤點逾時"))
                : Task.FromResult<IList<ResponseRichMenu>>(provider.ToArray()));
        line.Setup(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>())).Returns((RichMenu menu) =>
        {
            Assert.True(File.Exists(intent));
            Assert.True(File.Exists(budgetConfirmed));
            Assert.Contains(operation.ToString("N"), menu.Name, StringComparison.Ordinal);
            provider.Add(menu.ToResponseRichMenu(created));
            if (scenario == "create-timeout")
                return Task.FromException<string>(new TimeoutException("合成建立回覆遺失"));
            return Task.FromResult(scenario == "foreign-id" ? existing : created);
        });
        line.Setup(client => client.DeleteRichMenuAsync(created)).Returns(() =>
        {
            Assert.Equal(1, provider.RemoveAll(item => item.RichMenuId == created));
            return scenario == "delete-timeout"
                ? Task.FromException(new TimeoutException("合成刪除回覆遺失"))
                : Task.CompletedTask;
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

        Task Run() => T01MenuPermissionProbe.RunAsync(channel, operation, root.Path, line.Object, rate, Capture, default, clock);
        if (scenario == "matched")
            await Run();
        else if (scenario is "budget-timeout" or "create-timeout" or "readback-timeout" or "delete-timeout")
        {
            await Assert.ThrowsAsync<TimeoutException>(Run);
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
        }
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Run);

        var mayCreate = scenario is not ("delete-budget" or "budget-timeout" or "budget-hour-rollover");
        var creates = mayCreate ? Times.Once() : Times.Never();
        var deletes = scenario is "matched" or "baseline-drift" or "delete-timeout" ? Times.Once() : Times.Never();
        line.Verify(client => client.CreateRichMenuAsync(It.IsAny<RichMenu>()), creates);
        line.Verify(client => client.DeleteRichMenuAsync(created), deletes);
        line.Verify(client => client.DeleteRichMenuAsync(existing), Times.Never());
        using (var savedIntent = JsonDocument.Parse(File.ReadAllBytes(intent)))
        {
            Assert.Equal(operation, savedIntent.RootElement.GetProperty("OperationId").GetGuid());
            Assert.Equal(baseline.InventorySha256, savedIntent.RootElement.GetProperty("Baseline")
                .GetProperty("InventorySha256").GetString());
        }
        Assert.Equal(mayCreate, File.Exists(budgetConfirmed));
        budget.Verify(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-delete", default), Times.Once());
        budget.Verify(x => x.TryAcquireAsync("GoodShepherd2", channel.ToString("N"), "richmenu-create", default),
            scenario is "delete-budget" or "budget-hour-rollover" ? Times.Never() : Times.Once());
        if (scenario is "matched" or "baseline-drift" or "readback-timeout" or "delete-timeout" or "foreign-id")
        {
            using var receipt = JsonDocument.Parse(File.ReadAllBytes(returned));
            Assert.Equal(operation, receipt.RootElement.GetProperty("OperationId").GetGuid());
            Assert.Equal(scenario == "foreign-id" ? existing : created, receipt.RootElement.GetProperty("MenuId").GetString());
        }
        else
            Assert.False(File.Exists(returned));
        Assert.Equal(scenario is "matched" or "baseline-drift" or "delete-timeout", File.Exists(confirmed));
        Assert.Equal(scenario is "matched" or "baseline-drift", File.Exists(deleteResponse));
        Assert.Equal(scenario == "matched", File.Exists(finished));
    }

    /// <summary>單案時鐘可在刪除額度回傳時跨過整點。所有取樣由同一作業同步讀取，無計時器及共享狀態。</summary>
    private sealed class ProbeClock : TimeProvider
    {
        private DateTimeOffset utc = new(2026, 12, 5, 12, 59, 59, TimeSpan.Zero);

        /// <summary>交付本次額度作業的 UTC 時點。</summary>
        public override DateTimeOffset GetUtcNow() => utc;

        /// <summary>模擬刪除額度的回覆在下一個 UTC 小時才抵達。</summary>
        internal void AdvanceOneSecond() => utc = utc.AddSeconds(1);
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
