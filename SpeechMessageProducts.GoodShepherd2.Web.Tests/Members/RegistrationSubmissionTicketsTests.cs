/*
檔案整體說明
目的與定位：驗證 G1-7 送審票證只在原測試部署、原 LINE 主體及有效時間內交付正式教會與作業。
主要功能與流程：使用測試專屬的記憶體金鑰及時鐘，模擬原票證重送、竄改、換人、換組織及過期。
以回執保持原作業、失配沒有可用回執作為決定性斷言。
使用邊界與維護：全部身分及教會識別為合成資料，沒有外部依賴、背景程序、磁碟金鑰或跨案例狀態。
測試結束後丟棄票證及金鑰提供者，正式金鑰環及發票權威另由測試站驗收。
*/
using Microsoft.AspNetCore.DataProtection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護送審範圍及伺服器原作業 ID 的完整生命週期。</summary>
public sealed class RegistrationSubmissionTicketsTests
{
    private const string UserId = "U0123456789abcdef0123456789abcdef";
    private const string OtherId = "U0123456789abcdef0123456789abcdee";

    /// <summary>同票證回原作業。異人、異部署、過期、空值及竄改都沒有可用的正式識別。</summary>
    [Theory]
    [InlineData("same")]
    [InlineData("different-subject")]
    [InlineData("different-organization")]
    [InlineData("different-login")]
    [InlineData("different-messaging")]
    [InlineData("expired-grant")]
    [InlineData("expired-identity")]
    [InlineData("tampered")]
    [InlineData("oversized")]
    public void Read_RequiresOriginalDeploymentAndVerifiedSubject(string scenario)
    {
        var clock = new TestClock();
        var provider = new EphemeralDataProtectionProvider();
        var organization = Guid.NewGuid();
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var identity = new LiffIdentity(UserId, null, clock.GetUtcNow().AddMinutes(30));
        var issuer = new RegistrationSubmissionTickets(provider, organization, new LiffOptions("123", "456", ""), clock);
        var ticket = issuer.Issue(scope, identity);
        var first = issuer.Read(identity, ticket);
        Assert.Equal(scope, first!.Scope);
        Assert.NotEqual(Guid.Empty, first.OperationId);
        var consumer = new RegistrationSubmissionTickets(provider,
            scenario == "different-organization" ? Guid.NewGuid() : organization,
            new LiffOptions(scenario == "different-login" ? "124" : "123",
                scenario == "different-messaging" ? "457" : "456", ""), clock);
        if (scenario == "different-subject")
            identity = identity with { UserId = OtherId };
        if (scenario == "expired-grant")
            clock.UtcNow = clock.UtcNow.AddMinutes(15);
        if (scenario == "expired-identity")
            identity = identity with { ExpiresAt = clock.GetUtcNow() };
        if (scenario == "tampered")
            ticket = ticket[..8] + (ticket[8] == 'A' ? 'B' : 'A') + ticket[9..];
        if (scenario == "oversized")
            ticket = new string('A', 2049);

        var recovered = consumer.Read(identity, ticket);
        if (scenario == "same")
            Assert.Equal(first, recovered);
        else
            Assert.Null(recovered);
    }

    /// <summary>代註冊兌換回執只可由原 LINE 主體取得短期續作票證，並完整保留原邀請與 Webhook 作業鍵。</summary>
    [Fact]
    public void InviteTicket_RoundTripsOriginalProxyRedemptionAndRejectsDifferentSubject()
    {
        var clock = new TestClock();
        var provider = new EphemeralDataProtectionProvider();
        var organization = Guid.NewGuid();
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var redemption = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, UserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "01JGS2ProxyRedemption"
        };
        var identity = new LiffIdentity(UserId, null, clock.GetUtcNow().AddMinutes(20));
        var issuer = new RegistrationSubmissionTickets(provider, organization,
            new LiffOptions("123", "456", "123-456"), clock);
        var ticket = issuer.IssueInvite(redemption);
        var consumer = new RegistrationSubmissionTickets(provider, organization,
            new LiffOptions("123", "456", "123-456"), clock);

        Assert.Equal(redemption, consumer.ReadInvite(identity, ticket));
        Assert.Null(consumer.ReadInvite(identity with { UserId = OtherId }, ticket));
        clock.UtcNow = clock.UtcNow.AddMinutes(15);
        Assert.Null(consumer.ReadInvite(identity, ticket));
    }

    /// <summary>個案控制的 UTC 時鐘，沒有真實等待、計時器或取消登錄。</summary>
    private sealed class TestClock : TimeProvider
    {
        /// <summary>各案獨立推進的 UTC 時點，用以驗證到期整點。</summary>
        internal DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

        /// <summary>傳回目前案例的時間。</summary>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
