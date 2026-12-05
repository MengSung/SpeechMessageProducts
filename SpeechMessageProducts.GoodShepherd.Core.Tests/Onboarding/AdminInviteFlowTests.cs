/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 初次管理員邀請以 F3 正式名額申請識別發碼及交付。
 * 主要流程：使用線 B 的本機邀請儲存，先模擬傳送結果未確認，再沿原名額申請續辦。
 * 故障與驗證：傳送重試使用同一邀請。若同一作業切換到異教會或異 Channel，儲存拒絕且不觸發交付。
 * 管理員用途另外以可控時間、跨範圍與同時兌換驗證一次性、十四天到期及同主體十五分鐘鎖定。
 * 缺教會、Channel 或名額申請識別時以嚴格替身證明零發碼。所有呼叫完整等待，測試結束處置邀請儲存。
 * 使用邊界與維護：全部識別及邀請碼由單一案例產生。沒有 D365、LINE 或跨案例資料。
 */
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Onboarding;

/// <summary>保護首次開通發碼與交付間的正式作業識別。</summary>
public sealed class AdminInviteFlowTests
{
    private static readonly DateTimeOffset TestTime = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
    private const string FirstSubject = "U0123456789abcdef0123456789abcdef";
    private const string SecondSubject = "U0123456789abcdef0123456789abcdee";

    /// <summary>由實際開通流程發碼，首次兌換成功。同事件可續辦，新事件及其他主體不能再次使用。</summary>
    [Fact]
    public async Task AdminInvite_SingleUse()
    {
        using var store = new InMemoryInviteCodeService(() => TestTime);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invite = await IssueFromActivationAsync(store, scope);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invite.Code);
        var first = Assert.IsType<InviteRedemption>(await store.RedeemAsync(request, default));
        Assert.Equal(invite.InviteId, first.InviteId);
        Assert.Equal(first, await store.RedeemAsync(request, default));
        Assert.Null(await store.RedeemAsync(request with { OperationId = Guid.NewGuid(), LineUserId = SecondSubject }, default));
    }

    /// <summary>假時鐘走到權威到期時間，原發碼作業的管理員邀請即不能兌換。</summary>
    [Fact]
    public async Task AdminInvite_Expired_Rejected()
    {
        var now = TestTime;
        using var store = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invite = await IssueFromActivationAsync(store, scope);
        Assert.Equal(TestTime.AddDays(14), invite.ExpiresAt);
        now = invite.ExpiresAt;
        Assert.Null(await store.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), invite.Code), default));
    }

    /// <summary>改教會或正式 Channel 均得到相同空回應。合法範圍仍可兌換原邀請。</summary>
    [Fact]
    public async Task AdminInvite_OtherChurchCode_Rejected()
    {
        using var store = new InMemoryInviteCodeService(() => TestTime);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invite = await IssueFromActivationAsync(store, scope);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invite.Code);
        Assert.Null(await store.RedeemAsync(request with { Scope = scope with { ChurchId = Guid.NewGuid() } }, default));
        Assert.Null(await store.RedeemAsync(request with { Scope = scope with { ChannelId = Guid.NewGuid() } }, default));
        Assert.Equal(invite.InviteId, (await store.RedeemAsync(request, default))?.InviteId);
    }

    /// <summary>五次錯碼鎖住同主體與 Channel。假時鐘核對十五分鐘前一瞬仍拒，達時間才接受本次有效碼。</summary>
    [Fact]
    public async Task AdminInvite_FiveFailures_Locked15Min()
    {
        var now = TestTime;
        using var store = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invite = await IssueFromActivationAsync(store, scope);
        for (int attempt = 0; attempt < 5; attempt++)
            Assert.Null(await store.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), "invalid!"), default));
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invite.Code);
        now = TestTime.AddMinutes(15).AddTicks(-1);
        Assert.Null(await store.RedeemAsync(request, default));
        now = TestTime.AddMinutes(15);
        Assert.Equal(invite.InviteId, (await store.RedeemAsync(request, default))?.InviteId);
    }

    /// <summary>兩個已驗主體同時兌換開通邀請，只有一份正式回執，全部工作等待完成才釋放邀請服務。</summary>
    [Fact]
    public async Task AdminInvite_ConcurrentRedeem_OneWins()
    {
        using var store = new InMemoryInviteCodeService(() => TestTime);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invite = await IssueFromActivationAsync(store, scope);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new[] { FirstSubject, SecondSubject }.Select(async subject =>
        {
            await ready.Task;
            return await store.RedeemAsync(new(scope, subject, Guid.NewGuid(), invite.Code), default);
        }).ToArray();
        ready.SetResult(true);
        var winner = Assert.Single((await Task.WhenAll(attempts)).OfType<InviteRedemption>());
        Assert.Equal(invite.InviteId, winner.InviteId);
        Assert.Equal(scope, winner.Scope);
        Assert.Equal(InvitePurpose.Administrator, winner.Purpose);
    }

    /// <summary>共用合成發碼透過真正開通流程拿到保存的原邀請，明碼維持在單一測試作用域。</summary>
    private static async Task<IssuedInvite> IssueFromActivationAsync(IInviteCodeService store, InviteScope scope)
    {
        IssuedInvite? issued = null;
        await new AdminInviteFlow(store).DeliverInitialAsync(scope, Guid.NewGuid(), (invite, _) =>
        {
            issued = invite;
            return Task.FromResult(true);
        }, default);
        return Assert.IsType<IssuedInvite>(issued);
    }

    /// <summary>交付未確認時重送沿用原邀請，且已確認的正式邀請只能被兌換一次。</summary>
    [Fact]
    public async Task AdminInvite_InitialDeliveryRetryReusesOriginalInvite()
    {
        using var store = new InMemoryInviteCodeService(static () => TestTime);
        var flow = new AdminInviteFlow(store);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        Guid allocation = Guid.NewGuid();
        IssuedInvite? first = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.DeliverInitialAsync(scope, allocation, (invite, _) =>
        {
            first = invite;
            return Task.FromResult(false);
        }, CancellationToken.None));

        await flow.DeliverInitialAsync(scope, allocation, (invite, _) =>
        {
            Assert.Equal(first, invite);
            return Task.FromResult(true);
        }, CancellationToken.None);

        Assert.NotNull(first);
        var redeem = new InviteRedeemRequest(scope, "U0123456789abcdef0123456789abcdef", Guid.NewGuid(), first!.Code);
        var receipt = await store.RedeemAsync(redeem, CancellationToken.None);
        Assert.NotNull(receipt);
        Assert.Equal(first.InviteId, receipt!.InviteId);
        Assert.Equal(InvitePurpose.Administrator, receipt.Purpose);
        Assert.Null(receipt.TargetContactId);
        Assert.Null(await store.RedeemAsync(redeem with { OperationId = Guid.NewGuid() }, CancellationToken.None));
    }

    /// <summary>同一 F3 作業識別不可在異教會或異 Channel 發碼，交付端不得被呼叫。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdminInvite_InitialReplayChangedScopeDoesNotDeliver(bool changeChurch)
    {
        using var store = new InMemoryInviteCodeService(static () => TestTime);
        var flow = new AdminInviteFlow(store);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        Guid allocation = Guid.NewGuid();
        await flow.DeliverInitialAsync(scope, allocation, static (_, _) => Task.FromResult(true), CancellationToken.None);
        var other = changeChurch ? scope with { ChurchId = Guid.NewGuid() } : scope with { ChannelId = Guid.NewGuid() };
        bool delivered = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.DeliverInitialAsync(other, allocation, (_, _) =>
        {
            delivered = true;
            return Task.FromResult(true);
        }, CancellationToken.None));
        Assert.False(delivered);
    }

    /// <summary>空範圍或空名額識別在任何依賴呼叫前拒絕，並保留已發生的呼叫端取消。</summary>
    [Theory]
    [InlineData("church")]
    [InlineData("channel")]
    [InlineData("allocation")]
    [InlineData("cancellation")]
    public async Task AdminInvite_InvalidAllocationDoesNotIssue(string fault)
    {
        var scope = new InviteScope(fault == "church" ? Guid.Empty : Guid.NewGuid(),
            fault == "channel" ? Guid.Empty : Guid.NewGuid());
        Guid allocation = fault == "allocation" ? Guid.Empty : Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var store = new NoCallsInviteStore();
        var flow = new AdminInviteFlow(store);

        if (fault == "cancellation")
        {
            cancellation.Cancel();
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                flow.DeliverInitialAsync(scope, allocation, UnexpectedDelivery, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
            await Assert.ThrowsAsync<ArgumentException>(() =>
                flow.DeliverInitialAsync(scope, allocation, UnexpectedDelivery, cancellation.Token));
    }

    /// <summary>拒絕案例不可進入交付，使用不同錯誤型別讓失敗直接呈現在測試。</summary>
    private static Task<bool> UnexpectedDelivery(IssuedInvite invite, CancellationToken ct) =>
        throw new NotSupportedException("Invalid scope must not reach delivery.");

    /// <summary>拒絕測試的嚴格儲存替身，沒有資料或需要處置的資源。</summary>
    private sealed class NoCallsInviteStore : IInviteCodeService
    {
        /// <summary>任何發碼呼叫都使測試失敗。</summary>
        public Task<IssuedInvite> IssueAsync(InviteIssueRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        /// <summary>流程不得消耗邀請。</summary>
        public Task<InviteRedemption?> RedeemAsync(InviteRedeemRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        /// <summary>交付未確認時保留原邀請供續辦，流程不得撤銷。</summary>
        public Task<bool> RevokeAsync(InviteScope scope, Guid inviteId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
