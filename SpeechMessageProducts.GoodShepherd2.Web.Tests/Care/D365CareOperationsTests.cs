/*
檔案整體說明
目的與定位：驗證 G2-3 LIFF 關懷資料 adapter 在結構或權威缺件時停止，保護清單與結果不能偽裝成空集合、拒絕或成功。
主要功能與流程：使用純記憶體 capability 委派注入結構通過、缺欄、取消及 metadata 故障，再呼叫 ICareOperations。
斷言確認每次最多進入一次唯讀 gate、阻斷資訊不含 actor 識別，取消與輸入錯誤在 gate 前停止。
使用邊界與維護：本測試不連接 D365、F4、SQL 或 LINE，也不代表已發布 metadata 或交易完成。每案建立獨立純值 actor
與 delegate，沒有共享登入狀態、連線、timer 或背景 task。故障注入使用原例外實例，明確驗證未知狀態不轉成業務結論。
*/
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護 Care LIFF adapter 在權威缺件、結構漂移及取消時不發布猜測清單或成功結果。</summary>
public sealed class D365CareOperationsTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid Church = Guid.NewGuid();
    private static readonly Guid Contact = Guid.NewGuid();
    private static readonly string[] MissingCareLogKeyBlockers = ["new_carelog Active key 缺失。"];

    /// <summary>候選結構通過但正式任務與角色 owner 缺席時，讀取拒絕而不回空集合。</summary>
    [Fact]
    public async Task ReadAssignedAsync_ReadySchemaStillFailsClosedForMissingAuthority()
    {
        var gateCalls = 0;
        var adapter = new D365CareOperations(_ =>
        {
            gateCalls++;
            return Ready();
        }, Organization);

        var exception = await Assert.ThrowsAsync<D365CareOperationsUnavailableException>(() =>
            adapter.ReadAssignedAsync(Actor(), 20, CancellationToken.None));

        Assert.Equal(1, gateCalls);
        Assert.Equal(nameof(adapter.ReadAssignedAsync), exception.Operation);
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("F6 actor", StringComparison.Ordinal));
        Assert.DoesNotContain(Contact.ToString(), exception.Message, StringComparison.Ordinal);
    }

    /// <summary>發布結構缺件時保留 gate 摘要及權威缺口，不能回報交易成功或版本衝突。</summary>
    [Fact]
    public async Task RecordResultAsync_MissingPublishedCapabilityFailsClosed()
    {
        var gateCalls = 0;
        var adapter = new D365CareOperations(_ =>
        {
            gateCalls++;
            return new CareSchemaReadiness(false, Array.AsReadOnly(MissingCareLogKeyBlockers));
        }, Organization);
        var decision = new CareOperationDecision(Guid.NewGuid(), 7, CareResultCode.Contacted, true, Guid.NewGuid());

        var exception = await Assert.ThrowsAsync<D365CareOperationsUnavailableException>(() =>
            adapter.RecordResultAsync(Actor(), decision, CancellationToken.None));

        Assert.Equal(1, gateCalls);
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("Active key", StringComparison.Ordinal));
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("同交易", StringComparison.Ordinal));
    }

    /// <summary>metadata transport 故障保留原例外實例，不轉成授權拒絕或無任務結果。</summary>
    [Fact]
    public async Task ReadAssignedAsync_PreservesCapabilityFailure()
    {
        var failure = new InvalidOperationException("synthetic metadata transport failure");
        var adapter = new D365CareOperations(_ => throw failure, Organization);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.ReadAssignedAsync(Actor(), 20, CancellationToken.None));

        Assert.Same(failure, actual);
    }

    /// <summary>原 HTTP token 已取消時不讀 capability，也不開始資料層工作。</summary>
    [Fact]
    public async Task ReadAssignedAsync_CancellationPrecedesCapabilityRead()
    {
        var gateCalls = 0;
        var adapter = new D365CareOperations(_ =>
        {
            gateCalls++;
            return Ready();
        }, Organization);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            adapter.ReadAssignedAsync(Actor(), 20, cancellation.Token));

        Assert.Equal(0, gateCalls);
    }

    /// <summary>adapter 拒絕非核定組織，避免把資料 owner 用於其他產品或租戶。</summary>
    [Fact]
    public void Constructor_RejectsOrganizationOutsideApprovedTestOrganization()
    {
        Assert.Throws<InvalidOperationException>(() => new D365CareOperations(_ => Ready(), Guid.NewGuid()));
    }

    /// <summary>建立不含 Dataverse SDK 的合成已就緒結果。</summary>
    private static CareSchemaReadiness Ready() => new(true, Array.Empty<string>());

    /// <summary>每案建立獨立的 F6 actor 快照，角色清單不共用可變狀態。</summary>
    private static LiffActor Actor() => new(Contact, Church, Array.Empty<string>());
}
