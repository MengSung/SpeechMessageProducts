/*
檔案整體說明
目的與定位：驗證 G1-7 首日共用契約的離線假服務，讓 G1-5 呼叫者可以依固定結果開發。
主要功能與流程：以合成範圍和可控時間，測試並行單次用碼、原事件續辦、失敗鎖定、
跨教會及 Channel 的拒絕、效期與撤銷，並核對管理員交接的七天單次效期與原作業續辦。驗證依據是回執與正式識別，不讀假服務私有欄位。
使用邊界與維護：每案唯一擁有假服務及時鐘。測試等候所有操作再 Dispose。
本測試無資源共用或外部連線，持久層的原子性與實機仍需各自驗證。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Invites;

/// <summary>鎖定共用邀請契約在單一離線服務實例的行為。</summary>
public sealed class InMemoryInviteCodeServiceTests
{
    private const string FirstSubject = "U0123456789abcdef0123456789abcdef";
    private const string OtherSubject = "U0123456789abcdef0123456789abcdee";
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

    /// <summary>不同事件並行只耗用一次，獲准的原事件可回讀，同一事件也不能耗用其他邀請。</summary>
    [Fact]
    public async Task Invite_ConcurrentRedeem_OneWins()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(new(scope, InvitePurpose.Administrator, Guid.NewGuid(), null, null), default);
        Assert.Matches("^[A-HJ-NP-Z2-9]{8}$", invitation.Code);
        Assert.Equal(Start.AddDays(14), invitation.ExpiresAt);
        Assert.DoesNotContain(invitation.Code, invitation.ToString(), StringComparison.Ordinal);
        var first = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);
        var other = first with { LineUserId = OtherSubject, OperationId = Guid.NewGuid() };
        var startSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<InviteRedemption?> RedeemAfterSignal(InviteRedeemRequest request)
        {
            await startSignal.Task;
            return await service.RedeemAsync(request, default);
        }
        var attempts = new[] { first, other }.Select(request => Task.Run(() => RedeemAfterSignal(request))).ToArray();
        startSignal.SetResult(true);
        var results = await Task.WhenAll(attempts);
        var success = Assert.Single(results.OfType<InviteRedemption>());
        Assert.Equal(invitation.InviteId, success.InviteId);
        Assert.Equal(InvitePurpose.Administrator, success.Purpose);
        var original = success.LineUserId == FirstSubject ? first : other;
        Assert.Equal(success, await service.RedeemAsync(original, default));
        Assert.Null(await service.RedeemAsync(original with { OperationId = Guid.NewGuid() }, default));
        var another = await service.IssueAsync(new(scope, InvitePurpose.ProxyRegistration, Guid.NewGuid(), null, null), default);
        Assert.Null(await service.RedeemAsync(original with { Code = another.Code }, default));
    }

    /// <summary>未綁定 Webhook 只帶已驗 Channel；服務須由唯一邀請碼讀回教會並拒絕錯 Channel 重放。</summary>
    [Fact]
    public async Task Invite_FirstWebhook_ResolvesChurchFromStoredCode()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var storedScope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(
            new(storedScope, InvitePurpose.Administrator, Guid.NewGuid(), null, null), default);
        var channelOnly = new InviteScope(Guid.Empty, storedScope.ChannelId);
        var request = new InviteRedeemRequest(channelOnly, FirstSubject, Guid.NewGuid(), invitation.Code);

        Assert.Null(await service.RedeemAsync(request with
        {
            Scope = channelOnly with { ChannelId = Guid.NewGuid() }
        }, default));
        var receipt = Assert.IsType<InviteRedemption>(await service.RedeemAsync(request, default));

        Assert.Equal(storedScope, receipt.Scope);
        Assert.Null(await service.RedeemAsync(request with { OperationId = Guid.NewGuid() }, default));
    }

    /// <summary>第五次失敗起鎖十五分鐘，同 Channel 其他主體與同主體其他 Channel 可獨立兌換。</summary>
    [Fact]
    public async Task FifthFailure_LocksOnlyThatChannelAndSubjectUntilDeadline()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var elsewhere = scope with { ChannelId = Guid.NewGuid() };
        var issue = new InviteIssueRequest(scope, InvitePurpose.Administrator, Guid.NewGuid(), null, null);
        var invitation = await service.IssueAsync(issue, default);
        var otherInvitation = await service.IssueAsync(issue with { OperationId = Guid.NewGuid() }, default);
        var elsewhereInvitation = await service.IssueAsync(issue with { Scope = elsewhere, OperationId = Guid.NewGuid() }, default);
        for (var i = 0; i < 5; i++)
            Assert.Null(await service.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), "invalid!"), default));

        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);
        now = Start.AddMinutes(15).AddTicks(-1);
        Assert.Null(await service.RedeemAsync(request, default));
        Assert.NotNull(await service.RedeemAsync(new(scope, OtherSubject, Guid.NewGuid(), otherInvitation.Code), default));
        Assert.NotNull(await service.RedeemAsync(new(elsewhere, FirstSubject, Guid.NewGuid(), elsewhereInvitation.Code), default));
        now = Start.AddMinutes(15);
        Assert.NotNull(await service.RedeemAsync(request, default));
    }

    /// <summary>原事件可重查同一回執。改用新事件或另一主體重放已耗用的碼，均須回同一拒絕結果。</summary>
    [Fact]
    public async Task Invite_Replay_Rejected()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(issue, default);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);

        var receipt = Assert.IsType<InviteRedemption>(await service.RedeemAsync(request, default));
        Assert.Equal(receipt, await service.RedeemAsync(request, default));
        Assert.Null(await service.RedeemAsync(request with { OperationId = Guid.NewGuid() }, default));
        Assert.Null(await service.RedeemAsync(request with { LineUserId = OtherSubject }, default));
    }

    /// <summary>有相同 Channel 仍須驗證教會。異教會或異 Channel 不能耗用、撤銷或查出邀請歸屬。</summary>
    [Fact]
    public async Task Invite_CrossTenant_Rejected()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(issue, default);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);
        var foreignChurch = scope with { ChurchId = Guid.NewGuid() };

        Assert.Null(await service.RedeemAsync(request with { Scope = foreignChurch }, default));
        Assert.False(await service.RevokeAsync(foreignChurch, invitation.InviteId, default));
        Assert.Null(await service.RedeemAsync(request with { Scope = scope with { ChannelId = Guid.NewGuid() } }, default));
        var receipt = Assert.IsType<InviteRedemption>(await service.RedeemAsync(request, default));
        Assert.Equal(invitation.InviteId, receipt.InviteId);
    }

    /// <summary>可控時鐘走到原到期時刻後，持有正確的碼與範圍仍無法兌換或撤銷。</summary>
    [Fact]
    public async Task Invite_Expired_Rejected()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(issue, default);
        now = invitation.ExpiresAt;

        Assert.Null(await service.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), invitation.Code), default));
        Assert.False(await service.RevokeAsync(scope, invitation.InviteId, default));
    }

    /// <summary>取消不耗用邀請，撤銷後拒絕兌換，所有者關閉後停止受理。資源由本案例釋放。</summary>
    [Fact]
    public async Task RevocationAndCancellation_FailClosed()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(issue, default);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await service.RedeemAsync(request, cancelled.Token));
        Assert.True(await service.RevokeAsync(scope, invitation.InviteId, default));
        Assert.Null(await service.RedeemAsync(request, default));
        service.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await service.IssueAsync(issue, default));
    }

    /// <summary>用可控時鐘驗證交接邀請在七天界線失效，一般管理員邀請仍可兌換。每案釋放自己的假服務。</summary>
    [Fact]
    public async Task AdministratorHandover_ExpiresAtSevenDays_StandardInviteStillRedeems()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issuer = Guid.NewGuid();
        var handover = InviteIssueRequest.ForAdministratorHandover(scope, Guid.NewGuid(), issuer);
        var invitation = await service.IssueAsync(handover, default);
        var ordinary = await service.IssueAsync(new(scope, InvitePurpose.Administrator, Guid.NewGuid(), issuer, null), default);

        Assert.Equal(Start.AddDays(7), invitation.ExpiresAt);
        Assert.Equal(Start.AddDays(14), ordinary.ExpiresAt);
        now = invitation.ExpiresAt;
        Assert.Null(await service.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), invitation.Code), default));
        Assert.NotNull(await service.RedeemAsync(new(scope, FirstSubject, Guid.NewGuid(), ordinary.Code), default));
    }

    /// <summary>模擬發碼回覆遺失及重放。原交接作業回同一邀請，改用一般發碼會拒絕。七天界線前仍只耗用一次。</summary>
    [Fact]
    public async Task AdministratorHandover_OriginalIssueAndRedemptionCanResumeWithoutReissuing()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issuer = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var issue = InviteIssueRequest.ForAdministratorHandover(scope, operation, issuer);
        var original = await service.IssueAsync(issue, default);
        now = Start.AddDays(7).AddTicks(-1);

        Assert.Equal(original, await service.IssueAsync(issue, default));
        var ordinary = new InviteIssueRequest(scope, InvitePurpose.Administrator, operation, issuer, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync(ordinary, default));

        var redemption = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), original.Code);
        var receipt = Assert.IsType<InviteRedemption>(await service.RedeemAsync(redemption, default));
        Assert.Equal(InvitePurpose.Administrator, receipt.Purpose);
        Assert.Equal(receipt, await service.RedeemAsync(redemption, default));
        Assert.Null(await service.RedeemAsync(redemption with { OperationId = Guid.NewGuid() }, default));
    }

    /// <summary>合成不完整發碼者及改寫用途的交接命令，確認兩者不得建立邀請或占用原作業識別。</summary>
    [Fact]
    public async Task AdministratorHandover_RequiresIssuerAndAdministratorPurpose()
    {
        using var service = new InMemoryInviteCodeService(() => Start);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var operation = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => InviteIssueRequest.ForAdministratorHandover(scope, operation, Guid.Empty));

        var request = InviteIssueRequest.ForAdministratorHandover(scope, operation, Guid.NewGuid());
        await Assert.ThrowsAsync<ArgumentException>(() => service.IssueAsync(request with { IssuerContactId = null }, default));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.IssueAsync(request with { Purpose = InvitePurpose.ProxyRegistration }, default));
        Assert.NotEqual(Guid.Empty, (await service.IssueAsync(request, default)).InviteId);
    }

    /// <summary>發碼回覆遺失可用原作業取回同碼。異範圍或已過期的原作業禁止重發。</summary>
    [Fact]
    public async Task OriginalIssueOperation_OnlyResumesTheSameActiveInvitation()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.Administrator, Guid.NewGuid(), null, null);
        var original = await service.IssueAsync(issue, default);
        now = Start.AddHours(1);
        Assert.Equal(original, await service.IssueAsync(issue, default));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.IssueAsync(issue with { Scope = scope with { ChurchId = Guid.NewGuid() } }, default));
        now = original.ExpiresAt;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await service.IssueAsync(issue, default));
    }
}
