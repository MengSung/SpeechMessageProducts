/*
檔案整體說明

目的與定位：驗證 G1-4 Core 宮格服務首日契約，使用實際的純值請求與記憶體假服務，
不建立 Web Host、LINE client、D365 SDK、F4 排程器或外部連線。

主要功能與流程：以兩間合成教會、兩個 Channel 和固定伺服器請求鍵並行呼叫建立、換版、切換與清理，
再注入重送、相同鍵不同操作內容、預取消、容量耗盡與 Dispose 後呼叫等情境。斷言作業 ID
按 Channel 與教會範圍隔離、合法重送取得相同 ID、衝突 fail closed、取消不占用容量、容量不超限，
以及清理後不再接受操作。

保護契約與故障注入：Task.WhenAll 注入 A/B 同鍵併行與同鍵衝突；預取消權杖注入呼叫前取消；
容量設為一筆注入滿載；Dispose 注入生命週期終止。決定性斷言涵蓋 ID 對應、例外類型、
容量後續可用性與 disposed 狀態，不把記憶體假服務結果當成 F4、資料庫、LINE 或 D365 實機證據。

使用邊界與維護：每個測試獨自建立並 Dispose 假服務與取消來源；假服務只持有有界純值字典，
沒有背景 Task、計時器、訂閱、連線或取消註冊。測試等待所有並行 Task 結束後才 Dispose，
不留下跨案例、跨 Channel 或跨教會狀態。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.MenuSets;

/// <summary>以真實記憶體假服務驗證宮格操作隔離、重送與資源生命週期契約。</summary>
public sealed class MenuSetServiceTests
{
    /// <summary>相同伺服器請求鍵在不同教會不得共用作業 ID，同一教會的重送則取得原 ID。</summary>
    [Fact]
    public async Task TenantIsolation_MenuSets_ConcurrentAB()
    {
        using var service = new InMemoryMenuSetService();
        var operationKey = Guid.NewGuid();
        var channelId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var churchA = new MenuSetOperationRequest(channelId,
            Guid.Parse("11111111-1111-1111-1111-111111111111"), operationKey);
        var churchB = new MenuSetOperationRequest(channelId,
            Guid.Parse("22222222-2222-2222-2222-222222222222"), operationKey);

        var results = await Task.WhenAll(
            Task.Run(() => service.BuildForChurchAsync(churchA, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(churchB, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(churchA, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(churchB, CancellationToken.None)));

        Assert.NotEqual(results[0], results[1]);
        Assert.Equal(results[0], results[2]);
        Assert.Equal(results[1], results[3]);
    }

    /// <summary>同一教會在不同 Channel 使用相同請求鍵時，作業識別與重送狀態仍須分離。</summary>
    [Fact]
    public async Task TenantIsolation_MenuSets_ConcurrentChannels()
    {
        using var service = new InMemoryMenuSetService();
        var churchId = Guid.NewGuid();
        var operationKey = Guid.NewGuid();
        var channelA = new MenuSetOperationRequest(Guid.NewGuid(), churchId, operationKey);
        var channelB = new MenuSetOperationRequest(Guid.NewGuid(), churchId, operationKey);

        var results = await Task.WhenAll(
            Task.Run(() => service.BuildForChurchAsync(channelA, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(channelB, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(channelA, CancellationToken.None)),
            Task.Run(() => service.BuildForChurchAsync(channelB, CancellationToken.None)));

        Assert.NotEqual(results[0], results[1]);
        Assert.Equal(results[0], results[2]);
        Assert.Equal(results[1], results[3]);
    }

    /// <summary>同教會、同請求鍵與同意圖的併行重送只產生一個可重用作業 ID。</summary>
    [Fact]
    public async Task MenuOperation_ConcurrentRetry_ReturnsSameId()
    {
        using var service = new InMemoryMenuSetService();
        var request = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var results = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => service.BuildForChurchAsync(request, CancellationToken.None))));

        Assert.All(results, result => Assert.Equal(results[0], result));
    }

    /// <summary>同教會重用請求鍵但改成另一意圖必須拒絕，不可覆寫先前完整候選。</summary>
    [Fact]
    public async Task MenuOperation_ReusedKeyForDifferentIntent_FailsClosed()
    {
        using var service = new InMemoryMenuSetService();
        var churchId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var operationKey = Guid.NewGuid();
        var build = new MenuSetOperationRequest(channelId, churchId, operationKey);
        var swap = new MenuSetOperationRequest(channelId, churchId, operationKey);

        var originalId = await service.BuildForChurchAsync(build, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SwapForChurchAsync(swap, CancellationToken.None));
        Assert.Equal(originalId, await service.BuildForChurchAsync(build, CancellationToken.None));
    }

    /// <summary>同一教會的兩個 Contact 不可共用同一切換請求鍵或取得彼此作業結果。</summary>
    [Fact]
    public async Task TenantIsolation_MenuSwitch_DifferentContactsCannotShareRetryKey()
    {
        using var service = new InMemoryMenuSetService();
        var channelId = Guid.NewGuid();
        var churchId = Guid.NewGuid();
        var operationKey = Guid.NewGuid();
        var contactA = new MenuSetMemberSwitchRequest(channelId, churchId, Guid.NewGuid(), operationKey, MenuRole.Member);
        var contactB = new MenuSetMemberSwitchRequest(channelId, churchId, Guid.NewGuid(), operationKey, MenuRole.Member);

        var operationId = await service.SwitchMemberMenuAsync(contactA, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SwitchMemberMenuAsync(contactB, CancellationToken.None));
        Assert.Equal(operationId, await service.SwitchMemberMenuAsync(contactA, CancellationToken.None));
    }

    /// <summary>四種業務命令皆回傳非空作業 ID，且作業種類不互相覆寫。</summary>
    [Fact]
    public async Task MenuOperation_AllCommands_ReturnOperationIds()
    {
        using var service = new InMemoryMenuSetService();
        var churchId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var build = await service.BuildForChurchAsync(
            new MenuSetOperationRequest(channelId, churchId, Guid.NewGuid()), CancellationToken.None);
        var swap = await service.SwapForChurchAsync(
            new MenuSetOperationRequest(channelId, churchId, Guid.NewGuid()), CancellationToken.None);
        var memberSwitch = await service.SwitchMemberMenuAsync(
            new MenuSetMemberSwitchRequest(channelId, churchId, Guid.NewGuid(), Guid.NewGuid(), MenuRole.TrialStaffAdministration),
            CancellationToken.None);
        var cleanup = await service.CleanupChurchAsync(
            new MenuSetOperationRequest(channelId, churchId, Guid.NewGuid()), CancellationToken.None);

        Assert.DoesNotContain(Guid.Empty, new[] { build, swap, memberSwitch, cleanup });
        Assert.Equal(4, new[] { build, swap, memberSwitch, cleanup }.Distinct().Count());
    }

    /// <summary>預取消不得消耗唯一容量；相同容量可被後續有效請求使用。</summary>
    [Fact]
    public async Task MenuOperation_PreCancelledRequest_DoesNotConsumeCapacity()
    {
        using var service = new InMemoryMenuSetService(maxOperations: 1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelledRequest = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.BuildForChurchAsync(cancelledRequest, cancellation.Token));

        var accepted = await service.BuildForChurchAsync(
            new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);
        Assert.NotEqual(Guid.Empty, accepted);
    }

    /// <summary>達到假服務的固定容量時新作業 fail closed，已接受作業仍可重送讀回原 ID。</summary>
    [Fact]
    public async Task MenuOperation_CapacityReached_FailsClosed()
    {
        using var service = new InMemoryMenuSetService(maxOperations: 1);
        var first = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var overflow = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var accepted = await service.BuildForChurchAsync(first, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.BuildForChurchAsync(overflow, CancellationToken.None));
        Assert.Equal(accepted, await service.BuildForChurchAsync(first, CancellationToken.None));
    }

    /// <summary>Dispose 是唯一清理路徑，重複 Dispose 安全，之後的新操作必須拒絕。</summary>
    [Fact]
    public async Task MenuOperation_DisposedService_RejectsNewWork()
    {
        var service = new InMemoryMenuSetService();
        await service.BuildForChurchAsync(
            new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);

        service.Dispose();
        service.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.BuildForChurchAsync(
            new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None));
    }
}
