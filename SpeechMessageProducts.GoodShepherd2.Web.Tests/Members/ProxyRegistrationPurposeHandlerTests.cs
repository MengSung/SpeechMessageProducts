/*
檔案整體說明
目的與定位：驗證 G1-7 ProxyRegistration 邀請續作導引保留原已驗回執並限制於原 LINE 主體。
主要流程：使用記憶體 Data Protection 金鑰和假時鐘建立固定 LIFF 導引，從 fragment 取出密文後交由正式票證解析器還原原 InviteId、Channel、教會、OperationId 與 Webhook event id。
使用邊界與資源生命週期：案例使用合成範圍、身份與 Webhook 識別，不建立 SDK／LINE 傳輸、D365 資料或背景工作。Data Protection provider 僅屬案例，結束即釋放。
失敗與驗證：不同 LINE 主體、過期、錯誤用途及無效 LIFF 組態不得得到可用續作票證；本地結果不代表 D365 Published 欄鍵、LINE 發送或 LiveGS2 驗收。
*/
using Microsoft.AspNetCore.DataProtection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>確認 ProxyRegistration 導引密文保存同一邀請事件，不能被另一位 LIFF 使用者兌換。</summary>
public sealed class ProxyRegistrationPurposeHandlerTests
{
    private const string UserId = "U0123456789abcdef0123456789abcdef";
    private const string OtherUserId = "U0123456789abcdef0123456789abcdee";

    /// <summary>LIFF fragment 中的短期票證只可由原 LINE 主體還原完整邀請續作鍵。</summary>
    [Fact]
    public void CreateContinuationUrl_BindsOriginalRedemptionToSubjectAndShortExpiry()
    {
        var clock = new TestClock();
        var provider = new EphemeralDataProtectionProvider();
        var organization = Guid.NewGuid();
        var options = new LiffOptions("123", "456", "123-456");
        var identity = new LiffIdentity(UserId, null, clock.GetUtcNow().AddMinutes(20));
        var tickets = new RegistrationSubmissionTickets(provider, organization, options, clock);
        var handler = new ProxyRegistrationPurposeHandler(tickets, options);
        var redemption = new InviteRedemption(Guid.NewGuid(), new InviteScope(Guid.NewGuid(), Guid.NewGuid()),
            InvitePurpose.ProxyRegistration, UserId, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "01JGS2ProxyRedemption"
        };

        var url = handler.CreateContinuationUrl(redemption);
        var fragment = new Uri(url).Fragment;
        var ticket = fragment.StartsWith("#invite=", StringComparison.Ordinal) ? fragment[8..] : string.Empty;

        Assert.StartsWith("https://liff.line.me/123-456/register#invite=", url, StringComparison.Ordinal);
        Assert.Equal(redemption, tickets.ReadInvite(identity, ticket));
        Assert.Null(tickets.ReadInvite(identity with { UserId = OtherUserId }, ticket));
        clock.UtcNow = clock.UtcNow.AddMinutes(15);
        Assert.Null(tickets.ReadInvite(identity, ticket));
    }

    /// <summary>各測試獨立推進 UTC 時鐘，不使用延遲或背景資源。</summary>
    private sealed class TestClock : TimeProvider
    {
        /// <summary>本案例的受控 UTC 時刻。</summary>
        internal DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

        /// <summary>回傳受控時刻供票證期限核對。</summary>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
