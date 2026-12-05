/*
檔案整體說明
目的與定位：C-012 的 F4 可選 Channel 操作閘門使用兩個真 LocalDB Host 驗證分散互斥、非重疊分區、
正常延期與取消排空。使用合成已授權 scope 模擬 dispatcher 標記，不連動任何真正租戶或 LINE。
主要功能與流程：Host A 在假時鐘下持有 Channel 工作，Host B 的同鍵取得逾時要轉成未來延期，
其他 Channel 或產品必須能同時開始。取消 A 後先等回呼 finally，佇列不留進行中工作，B 再取得同鍵。
錯誤的組織、未重驗的租戶與空 Channel 皆在 SQL 操作前拒絕。
使用邊界與維護：TCS、CTS 及回呼只屬單案且有有界等待，finally 取消再等待 A 完成；測試 SQL
隨機資料庫與 Host 依既有 fixture 逆序釋放，不讀秘密，不虛構 D365／LINE 實機。
*/
using Xunit;

namespace SpeechMessage.Scheduling.Tests;

/// <summary>驗證同 Channel 跨 Host 互斥，並保持其他 Channel 及部署產品可並行。</summary>
public sealed class ChannelJobGateSqlTests
{
    /// <summary>同鍵被占用時只能延期；異 Channel 與異產品仍成功，取消持有者後同鍵恢復。</summary>
    [Fact]
    public async Task ChannelGate_TwoHosts_DeferredThenCancellationDrainsAndReleases()
    {
        await using var database = await SchedulingDatabase.CreateAsync();
        var now = new DateTimeOffset(2037, 2, 1, 3, 59, 0, TimeSpan.Zero);
        var clock = new SchedulingClock(now);
        var organization = Guid.NewGuid();
        await using var first = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(),
            startServer: false, clock: clock, organization: organization);
        await using var second = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(),
            startServer: false, clock: clock, organization: organization);
        await using var otherProduct = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(),
            startServer: false, clock: clock, organization: organization, product: "GoodButler");

        var channel = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ownerCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var holding = first.RunChannelGateAsync(first.Scope(), channel, async token =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { drained.SetResult(); }
        }, cancellationToken: ownerCancellation.Token);

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var delay = await second.RunChannelGateAsync(second.Scope(), channel,
                _ => throw new InvalidOperationException("An overlapping callback started."));
            Assert.NotNull(delay);
            Assert.InRange(delay.Value, now.AddSeconds(10), now.AddMinutes(1));
            Assert.Null(await second.RunChannelGateAsync(second.Scope(), Guid.NewGuid(), _ => Task.CompletedTask));
            Assert.Null(await otherProduct.RunChannelGateAsync(otherProduct.Scope(), channel, _ => Task.CompletedTask));
        }
        finally
        {
            await ownerCancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => holding);
        }

        Assert.True(drained.Task.IsCompletedSuccessfully);
        Assert.Null(await second.RunChannelGateAsync(second.Scope(), channel, _ => Task.CompletedTask));
    }

    /// <summary>阻擋工作傳入不同租戶的範圍，以及相符工作但沒有正式 Channel 識別。</summary>
    [Fact]
    public async Task ChannelGate_RejectsUnverifiedScopeAndChannel()
    {
        await using var database = await SchedulingDatabase.CreateAsync();
        await using var host = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(), startServer: false);
        var scope = host.Scope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunChannelGateAsync(scope, Guid.NewGuid(),
            _ => throw new InvalidOperationException("An unverified callback started."), authorized: host.Scope()));
        await Assert.ThrowsAsync<ArgumentException>(() => host.RunChannelGateAsync(scope, Guid.Empty,
            _ => throw new InvalidOperationException("A callback with no channel started.")));
    }
}
