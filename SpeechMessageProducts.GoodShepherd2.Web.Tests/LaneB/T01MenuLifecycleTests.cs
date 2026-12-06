/*
檔案整體說明
目的與定位：驗證 G1-4 的 T01 整組宮格驗收順序，以及正式工作返回後仍需通過權威狀態與容量讀回。
主要功能與流程：合成工作依序發布舊版、新版與已清理紀錄，並在切換點注入延期、錯組織或基線變動。
以命令識別、狀態及逐筆回執確認錯誤時不送下一個命令，且同一建立作業重送只保留原版。額外注入回執持久化失敗，驗證尚未送下一個命令與既有證據仍可交接。
使用邊界與維護：資料、工作及讀回都只存在單案的記憶體，無外部 SDK、憑證、背景工作或檔案。
各呼叫同步交付已完成的合成結果。測試只驗收讀回契約，不能用來表示 T01 現場已通過。
*/
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>保護測試教會從空帳到清理回原基線的單次驗收，錯誤作業不取得後續寫入。</summary>
public sealed class T01MenuLifecycleTests
{
    /// <summary>工作可在延期時成功返回。各階段須以自己的讀回為準，並驗證重送識別、換版及清理。</summary>
    [Theory]
    [InlineData("verified", 4)]
    [InlineData("build-deferred", 1)]
    [InlineData("replay-changed", 2)]
    [InlineData("swap-deferred", 3)]
    [InlineData("baseline-drift", 4)]
    [InlineData("missing-cleaned-row", 4)]
    [InlineData("wrong-channel", 0)]
    [InlineData("built-receipt-fails", 1)]
    [InlineData("swapped-receipt-fails", 3)]
    public async Task MenuBuild_LifecycleRequiresExactReadback(string scenario, int commandCount)
    {
        var scope = new JobScope(GoodShepherd2Product.Name, Guid.NewGuid(), Guid.NewGuid());
        var channel = new MenuJobChannel(Guid.NewGuid(), "1234");
        var build = Guid.NewGuid();
        var swap = Guid.NewGuid();
        var cleanup = Guid.NewGuid();
        var baseline = new MenuChannelBaseline(scope.OrganizationId, channel.Id, 1, 0, 0, new string('A', 64));
        var current = baseline;
        var original = MakeRow(build, "richmenu-original");
        var replacement = MakeRow(swap, "richmenu-replacement");
        var historical = MakeRow(Guid.NewGuid(), "richmenu-historical") with { State = D365MenuSetState.Cleaned };
        D365MenuSetRecord[] rows = [historical];
        var commands = new List<(string Operation, Guid Id)>();
        var receipts = new List<(string Phase, IReadOnlyList<D365MenuSetRecord> Rows)>();
        var preparations = 0;
        var handler = new SimulatedHandler(Execute);

        Task Run() => T01MenuLifecycle.RunAsync(handler, scope, channel, (build, swap, cleanup), [MenuRole.Member],
            ReadChurch, _ => Task.FromResult(current), Prepare, SaveReadback, default);
        if (scenario == "verified")
            await Run();
        else if (scenario.EndsWith("-receipt-fails", StringComparison.Ordinal))
            await Assert.ThrowsAsync<IOException>(Run);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Run);

        (string, Guid)[] expected = [("build", build), ("build", build), ("swap", swap), ("cleanup", cleanup)];
        Assert.Equal(expected.Take(commandCount), commands);
        Assert.Equal(commandCount >= 3 ? 1 : 0, preparations);
        string[] expectedPhases = scenario switch
        {
            "verified" => ["built", "swapped", "cleaned"],
            "baseline-drift" or "missing-cleaned-row" => ["built", "swapped"],
            "replay-changed" or "swap-deferred" or "swapped-receipt-fails" => ["built"],
            _ => []
        };
        Assert.Equal(expectedPhases, receipts.Select(receipt => receipt.Phase));
        var retired = original with { State = D365MenuSetState.Cleaned };
        foreach (var (phase, saved) in receipts)
        {
            D365MenuSetRecord[] expectedRows = phase switch
            {
                "built" => [original],
                "swapped" => [retired, replacement],
                _ => [retired, replacement with { State = D365MenuSetState.Cleaned }]
            };
            Assert.Equal(expectedRows.OrderBy(row => row.Id), saved.OrderBy(row => row.Id));
        }

        // 模擬受限回執先落盤才可推進。失敗先保留已交付資料，再停止後續寫入。
        void SaveReadback(string phase, IReadOnlyList<D365MenuSetRecord> saved)
        {
            if (scenario == phase + "-receipt-fails")
                throw new IOException("Synthetic receipt write failure.");
            receipts.Add((phase, saved));
        }

        D365MenuSetRecord MakeRow(Guid operation, string menu) =>
            new(Guid.NewGuid(), scope.TenantId!.Value, channel.Id, "②", operation.ToString("N"), menu, null,
                new string('0', 64), D365MenuSetState.Ready, null);

        MenuJobInventory ReadChurch(CancellationToken _) =>
            new(scenario == "wrong-channel" ? channel with { MessagingKey = "9999" } : channel, rows);

        Task Prepare(CancellationToken _)
        {
            preparations++;
            Assert.Equal(original, Assert.Single(rows, row => row.State == D365MenuSetState.Ready));
            return Task.CompletedTask;
        }

        Task Execute(JobScope actual, string payload, CancellationToken _)
        {
            Assert.Equal(scope, actual);
            var command = JsonSerializer.Deserialize<MenuSetJobPayload>(payload, JsonSerializerOptions.Web)!;
            Assert.Equal(1, command.Version);
            Assert.Equal(channel.Id.ToString("N"), command.ChannelId);
            commands.Add((command.Operation, Guid.ParseExact(command.IdempotencyKey, "N")));
            switch (command.Operation)
            {
                case "build" when scenario != "build-deferred":
                    rows = [historical, scenario == "replay-changed" && commands.Count == 2 ? original with { Id = Guid.NewGuid() } : original];
                    current = baseline with { MenuCount = 2, ActiveMenuCount = 1, InventorySha256 = new string('B', 64) };
                    break;
                case "swap" when scenario != "swap-deferred":
                    rows = [historical, original with { State = D365MenuSetState.Cleaned }, replacement];
                    current = current with { InventorySha256 = new string('C', 64) };
                    break;
                case "cleanup":
                    rows = [.. rows.Where(row => scenario != "missing-cleaned-row" || row.Id != replacement.Id)
                        .Select(row => row with { State = D365MenuSetState.Cleaned })];
                    current = scenario == "baseline-drift" ? baseline with { InventorySha256 = new string('D', 64) } : baseline;
                    break;
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>接收真正工作 payload 形狀並交給本案狀態模擬，無外部資源或延後工作。</summary>
    private sealed class SimulatedHandler(Func<JobScope, string, CancellationToken, Task> execute) : IScheduledJobHandler
    {
        /// <summary>代表正式 F4 handler 的固定註冊名稱。</summary>
        public string Name => MenuSetService.HandlerName;

        /// <summary>測試擁有其狀態，回傳代表本次模擬命令已排空。</summary>
        public Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken cancellationToken) =>
            execute(scope, payloadJson, cancellationToken);
    }
}
