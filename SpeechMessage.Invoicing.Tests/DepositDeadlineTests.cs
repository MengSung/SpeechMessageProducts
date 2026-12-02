/*
檔案整體說明
目的與定位：驗證存證時間跨過 24／6 小時界線以及兩個排程執行者只會持久化一次紅燈。
主要功能與流程：以正常開立入口在 LocalDB 建立一張取得權威開立證據的發票，注入 UTC 掃描時刻，先驗證黃燈不告警，再同時讓兩個執行者掃描紅燈並比較穩定稽核事件。
使用邊界與維護：沒有外部通道、密鑰、LINE 或買受人資料；通道是合成假服務，兩次掃描各自擁有短 SQL 連線及交易。所有工作完成後由夾具排空及清掉合成庫。
*/
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.TestSupport;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>以真資料庫驗證紅燈去重及到期值與純規則一致。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>黃燈沒有警報，兩個紅燈掃描使用同一事件；落檔失敗後重試，兩個競爭者只交付一次。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Deadline_Yellow24h_Red6h_AlertOnce()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await StartSendAsync(fixture, FakeInvoiceScenario.Accepted);
        var scope = setup.Seller.Scope;
        var snapshot = await setup.Store.FindAsync(scope, setup.Operation.Invoice.InvoiceId, default);
        Assert.NotNull(snapshot);
        var due = Assert.IsType<DateTimeOffset>(snapshot.DepositDueAtUtc);
        Assert.Equal(DepositDeadlineGuard.DueAtUtc(Assert.IsType<DateTimeOffset>(snapshot.IssuedAtUtc)), due);

        var store = new SqlDepositDeadlineStore(fixture.ConnectionString);
        Assert.Empty(await store.CollectRedAsync(scope, due.AddHours(-24), default));
        Assert.Empty(await store.CollectRedAsync(scope with { Product = "OTHER" }, due.AddHours(-6), default));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<System.Collections.Immutable.ImmutableArray<InvoiceDeadlineIncident>> ScanAsync()
        {
            await start.Task;
            return await store.CollectRedAsync(scope, due.AddHours(-6), default);
        }

        var first = ScanAsync();
        var second = ScanAsync();
        start.SetResult();
        var scans = await Task.WhenAll(first, second);
        var incident = Assert.Single(scans[0]);
        Assert.Equal(incident, Assert.Single(scans[1]));
        Assert.NotEqual(Guid.Empty, incident.EventId);
        Assert.Equal(scope.SellerId, incident.SellerId);

        // 以檔案佔用日誌目錄的位置注入落檔故障，原事件仍然可重試。
        var blocked = Path.GetTempFileName();
        try
        {
            await using var diagnostics = new ExceptionDiagnostics(blocked, outputOptions: new(true, false));
            Assert.False(await store.PublishPendingAsync(scope, incident.EventId,
                pending => diagnostics.ReportInvoiceDeadline(pending.EventId, pending.SellerId, pending.OccurredAtUtc),
                default));
        }
        finally
        {
            File.Delete(blocked);
        }

        Assert.Equal(incident, Assert.Single(await store.CollectRedAsync(scope, due.AddHours(1), default)));
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            await using var diagnostics = new ExceptionDiagnostics(directory, outputOptions: new(true, false));
            Task<bool> PublishAsync() => store.PublishPendingAsync(scope, incident.EventId,
                pending => diagnostics.ReportInvoiceDeadline(pending.EventId, pending.SellerId, pending.OccurredAtUtc),
                default);
            Assert.Single((await Task.WhenAll(PublishAsync(), PublishAsync())).Where(accepted => accepted));
            var lines = await File.ReadAllLinesAsync(Path.Combine(directory, "Exception.log"));
            Assert.Contains(incident.EventId.ToString("N"), Assert.Single(lines), StringComparison.Ordinal);
            Assert.Empty(await store.CollectRedAsync(scope, due.AddHours(2), default));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
