/*
檔案整體說明
目的與定位：驗證 G2-3 F5 派送資料 authority 在 outbox 與現任授權 owner 未核定時維持未知並停止，不會將未知事件當成已不存在。
主要功能與流程：以短生命週期的純記憶體 capability delegate 注入就緒、結構缺件、取消與故障，再透過原始 F4 event 呼叫
ICareDispatchAuthority。決定性斷言涵蓋 gate 呼叫次數、固定阻斷摘要、未產生 reservation／binding，以及錯範圍在 gate 前拒絕。
使用邊界與維護：測試不啟動 F4 worker、不建立 D365／LINE 連線、不送出訊息，也不表示已發布 outbox 或實機派送通過。
每個 fixture 只保存當次 delegate 與合成識別，不含共享 actor、背景 task、credential 或需要額外清理的連線資源。
*/
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護原通知事件及現行收件權威缺席時的 fail-closed 行為。</summary>
public sealed class D365CareDispatchAuthorityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid Church = Guid.NewGuid();
    private static readonly string[] MissingOutboxKeyBlockers = ["new_caredeliveryoutbox key 未 Active。"];

    /// <summary>schema 候選完整仍不能將無 durable owner 的原事件回成 null 或虛構 reservation。</summary>
    [Fact]
    public async Task ReadReservedAsync_ReadySchemaStillFailsClosedForMissingOutboxOwner()
    {
        var gateCalls = 0;
        var adapter = new D365CareDispatchAuthority(_ =>
        {
            gateCalls++;
            return Ready();
        }, Organization);

        var exception = await Assert.ThrowsAsync<D365CareDispatchAuthorityUnavailableException>(async () =>
            await adapter.ReadReservedAsync(Scope(), Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(1, gateCalls);
        Assert.Equal(nameof(adapter.ReadReservedAsync), exception.Operation);
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("outbox", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("LINE 綁定", StringComparison.Ordinal));
    }

    /// <summary>結構缺件與 authority 缺件同時保留在阻斷回執，不進入事件或收件者資料列查詢。</summary>
    [Fact]
    public async Task ResolveCurrentAsync_MissingSchemaFailsClosedWithoutReturningBinding()
    {
        var gateCalls = 0;
        var adapter = new D365CareDispatchAuthority(_ =>
        {
            gateCalls++;
            return new CareSchemaReadiness(false, Array.AsReadOnly(MissingOutboxKeyBlockers));
        }, Organization);
        var reservation = Reservation();

        var exception = await Assert.ThrowsAsync<D365CareDispatchAuthorityUnavailableException>(async () =>
            await adapter.ResolveCurrentAsync(reservation, CancellationToken.None));

        Assert.Equal(1, gateCalls);
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("未 Active", StringComparison.Ordinal));
        Assert.Contains(exception.Blockers, blocker => blocker.Contains("現任關懷角色", StringComparison.Ordinal));
    }

    /// <summary>原呼叫端 token 已取消時不借用 metadata gate，也不開始原事件查詢。</summary>
    [Fact]
    public async Task ReadReservedAsync_CancellationPrecedesCapabilityRead()
    {
        var gateCalls = 0;
        var adapter = new D365CareDispatchAuthority(_ =>
        {
            gateCalls++;
            return Ready();
        }, Organization);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await adapter.ReadReservedAsync(Scope(), Guid.NewGuid(), cancellation.Token));

        Assert.Equal(0, gateCalls);
    }

    /// <summary>跨組織或空事件在讀取 schema 前拒絕，不能由呼叫端選擇另一個組織。</summary>
    [Fact]
    public async Task ReadReservedAsync_InvalidScopeStopsBeforeCapabilityRead()
    {
        var gateCalls = 0;
        var adapter = new D365CareDispatchAuthority(_ =>
        {
            gateCalls++;
            return Ready();
        }, Organization);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await adapter.ReadReservedAsync(new AttendanceScope(Guid.NewGuid(), Church), Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(0, gateCalls);
    }

    /// <summary>原 metadata gate 的 transport fault 保持原型別及實例，不映射成無事件或已拒絕。</summary>
    [Fact]
    public async Task ReadReservedAsync_PreservesCapabilityFailure()
    {
        var failure = new InvalidOperationException("synthetic metadata transport failure");
        var adapter = new D365CareDispatchAuthority(_ => throw failure, Organization);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await adapter.ReadReservedAsync(Scope(), Guid.NewGuid(), CancellationToken.None));

        Assert.Same(failure, actual);
    }

    /// <summary>建立固定範圍與 group-level 原事件候選，僅供驗證 dispatch authority 拒絕而不送訊息。</summary>
    private static CareDispatchReservation Reservation()
    {
        var scope = Scope();
        var recipient = new CareWorker(scope, Guid.NewGuid(), Guid.NewGuid(), CareWorkerRole.GroupLeader);
        var eventId = Guid.NewGuid();
        var intent = new CareDeliveryIntent(eventId, Guid.NewGuid(), CareEscalationLevel.Group, recipient);
        return new CareDispatchReservation(scope, intent, "1234567890", "liff-test-123");
    }

    /// <summary>建立本測例獨有的組織與教會純值。</summary>
    private static AttendanceScope Scope() => new(Organization, Church);

    /// <summary>建立不包含 D365 連線的合成結構通過結果。</summary>
    private static CareSchemaReadiness Ready() => new(true, Array.Empty<string>());
}
