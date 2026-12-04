/*
檔案整體說明
目的與定位：驗證 G1-7 首日共用契約的離線假服務，讓 G1-5 呼叫者可以依固定結果開發。
主要功能與流程：以合成範圍和可控時間，測試並行單次用碼、原事件續辦、失敗鎖定、
跨教會及 Channel 的拒絕、效期與撤銷。驗證依據是回執與正式識別，不讀假服務私有欄位。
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
    public async Task ConcurrentDistinctEvents_OneWins_AndOnlyOriginalCanResume()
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

    /// <summary>他教會、其他 Channel、逾期、撤銷都回同一空結果。取消不得耗用邀請，所有者可關閉。</summary>
    [Fact]
    public async Task ScopeExpiryRevocationAndCancellation_FailClosed()
    {
        var now = Start;
        using var service = new InMemoryInviteCodeService(() => now);
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var issue = new InviteIssueRequest(scope, InvitePurpose.MemberBinding, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var invitation = await service.IssueAsync(issue, default);
        var request = new InviteRedeemRequest(scope, FirstSubject, Guid.NewGuid(), invitation.Code);
        var foreignChurch = scope with { ChurchId = Guid.NewGuid() };
        Assert.Null(await service.RedeemAsync(request with { Scope = foreignChurch }, default));
        Assert.False(await service.RevokeAsync(foreignChurch, invitation.InviteId, default));
        Assert.Null(await service.RedeemAsync(request with { Scope = scope with { ChannelId = Guid.NewGuid() } }, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await service.RedeemAsync(request, cancelled.Token));
        Assert.True(await service.RevokeAsync(scope, invitation.InviteId, default));
        Assert.Null(await service.RedeemAsync(request, default));
        var expires = await service.IssueAsync(issue with { OperationId = Guid.NewGuid() }, default);
        now = expires.ExpiresAt;
        Assert.Null(await service.RedeemAsync(request with { Code = expires.Code }, default));
        Assert.False(await service.RevokeAsync(scope, expires.InviteId, default));
        service.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await service.IssueAsync(issue, default));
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
