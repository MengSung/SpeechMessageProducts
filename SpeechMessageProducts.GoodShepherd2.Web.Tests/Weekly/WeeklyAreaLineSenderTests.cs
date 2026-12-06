/*
檔案整體說明
目的與定位：以真實線 C 週報 sender 驗證區長通知交接 F5 的事件識別、收件人與產品範圍。
主要功能與流程：固定一組合成通知，注入現行權威資料、撤權及不一致的區長或路由。
測試檢查合法事件只傳一位收件人與本區摘要，拒絕越界資料，並保留 gateway 原例外。
使用邊界與維護：權威與 gateway 都是本次測試的替身，資料不出測試方法，也不連外。
測試等待所有呼叫並釋放取消控制項，收件人、教會及 Channel 都使用合成值。
*/
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護 G2-2 業務事件到 F5 入口的路由及失敗語意。</summary>
public sealed class WeeklyAreaLineSenderTests
{
    /// <summary>交出經即時重驗的固定事件與一位收件人，再次呼叫時的撤權必須攔截，不能沿用上一筆綁定。</summary>
    [Fact]
    public async Task Weekly_AreaSender_HandsOffScopedEventAndRechecksRevokedRecipient()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();

        var failure = await Assert.ThrowsAsync<TimeoutException>(
            () => fixture.Sender.SendOnceAsync(fixture.Notice, cancellation.Token));
        Assert.Same(fixture.GatewayFailure, failure);
        var sent = Assert.Single(fixture.Pushes);
        Assert.Equal(fixture.Recipient.Scope, sent.Scope);
        Assert.Equal("17", sent.Scope.ChannelKey);
        Assert.Equal(fixture.Notice.Period.Scope.ChurchId, sent.Scope.TenantId);
        Assert.Equal("U00000000000000000000000000000001", sent.Recipient);
        Assert.Equal(MessageCategory.Operational, sent.Category);
        Assert.Equal("1234567890ab4def8123456789abcdef", sent.EventId);
        Assert.Equal("本區週報 20261206\n已回報 2 組，未知 1 組\n已回報出席 11 人，新朋友 5 人", sent.Body);
        Assert.Equal(cancellation.Token, sent.CancellationToken);

        fixture.ResolvedRecipient = null;
        await fixture.Sender.SendOnceAsync(fixture.Notice, cancellation.Token);
        Assert.Single(fixture.Pushes);
        Assert.Collection(fixture.Requests,
            first => Assert.Equal((fixture.Notice.Recipient, cancellation.Token), first),
            second => Assert.Equal((fixture.Notice.Recipient, cancellation.Token), second));
    }

    /// <summary>權威來源若回傳他區、他身分、他產品、他教會或平台案件路由，F5 不得收到通知。</summary>
    [Theory]
    [InlineData("區域")]
    [InlineData("聯絡人")]
    [InlineData("產品")]
    [InlineData("教會")]
    [InlineData("平台案件")]
    [InlineData("空的 LINE 識別")]
    public async Task Weekly_AreaSender_RejectsMisdirectedAuthorityBeforeF5(string mismatch)
    {
        var fixture = new Fixture();
        var recipient = fixture.Recipient;
        fixture.ResolvedRecipient = mismatch switch
        {
            "區域" => recipient with { Leader = recipient.Leader with { AreaId = Guid.NewGuid() } },
            "聯絡人" => recipient with { Leader = recipient.Leader with { ContactId = Guid.NewGuid() } },
            "產品" => recipient with { Scope = recipient.Scope with { Product = "OtherProduct" } },
            "教會" => recipient with { Scope = recipient.Scope with { TenantId = Guid.NewGuid() } },
            "平台案件" => recipient with { Scope = recipient.Scope with { PlatformApplicationId = Guid.NewGuid() } },
            "空的 LINE 識別" => recipient with { UserId = " " },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Sender.SendOnceAsync(fixture.Notice, CancellationToken.None));
        Assert.Equal((fixture.Notice.Recipient, CancellationToken.None), Assert.Single(fixture.Requests));
        Assert.Empty(fixture.Pushes);
    }

    /// <summary>整案來自另一個部署組織時，連權威身分查詢都不能啟動。</summary>
    [Fact]
    public async Task Weekly_AreaSender_ForeignDeploymentNeverLooksUpRecipient()
    {
        var fixture = new Fixture();
        var scope = fixture.Notice.Period.Scope with { OrganizationId = Guid.NewGuid() };
        var notice = fixture.Notice with
        {
            Period = fixture.Notice.Period with { Scope = scope },
            Recipient = fixture.Notice.Recipient with { Scope = scope }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Sender.SendOnceAsync(notice, CancellationToken.None));
        Assert.Empty(fixture.Requests);
        Assert.Empty(fixture.Pushes);
    }

    /// <summary>單次測試持有權威請求及 F5 交接純值。捕捉後回傳合成逾時，不打開資料庫或傳輸。</summary>
    private sealed class Fixture : IWeeklyAreaRecipientAuthority, ILinePushGateway
    {
        /// <summary>固定真實 sender 的部署邊界與一筆可辨識的合成通知。</summary>
        internal Fixture()
        {
            var scope = new WeeklyScope(Guid.NewGuid(), Guid.NewGuid());
            var period = new WeeklyPeriod(scope, new DateTime(2026, 12, 6));
            var leader = new WeeklyAreaLeader(scope, Guid.NewGuid(), Guid.NewGuid());
            Notice = new WeeklyAreaNotice(Guid.Parse("12345678-90ab-4def-8123-456789abcdef"),
                period, leader, new WeeklyTotals(2, 1, 11, 5, 7));
            Recipient = new WeeklyLineRecipient(leader,
                new PushScope(GoodShepherd2Product.Name, "17", scope.ChurchId, "合成教會", null),
                "U00000000000000000000000000000001");
            ResolvedRecipient = Recipient;
            Sender = new WeeklyAreaLineSender(new WeeklyDeployment(scope.OrganizationId), this, this);
        }

        internal WeeklyAreaLineSender Sender { get; }
        internal WeeklyAreaNotice Notice { get; }
        internal WeeklyLineRecipient Recipient { get; }

        /// <summary>每次查詢時讀取的權威結果，空值代表當下無有效綁定或角色。</summary>
        internal WeeklyLineRecipient? ResolvedRecipient { get; set; }
        internal TimeoutException GatewayFailure { get; } = new("合成的 F5 逾時。");
        internal List<(WeeklyAreaLeader Leader, CancellationToken CancellationToken)> Requests { get; } = [];
        internal List<Push> Pushes { get; } = [];

        /// <summary>紀錄此次權威查詢，供測試確認同份事件重送時重新核對。</summary>
        public Task<WeeklyLineRecipient?> ResolveAsync(WeeklyAreaLeader leader, CancellationToken cancellationToken)
        {
            Requests.Add((leader, cancellationToken));
            return Task.FromResult(ResolvedRecipient);
        }

        /// <summary>只捕捉單一收件人及文字，交接已驗證後回傳可辨識的逾時原例外。</summary>
        public Task<LinePushGatewayResult> SendAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
            IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken ct)
        {
            var text = Assert.IsType<TextMessage>(Assert.Single(messages));
            Pushes.Add(new Push(scope, Assert.Single(recipientUserIds), text.Text, category, correlationId, ct));
            return Task.FromException<LinePushGatewayResult>(GatewayFailure);
        }
    }

    /// <summary>保存 F5 邊界的一次呼叫供本測試斷言，只有合成的路由、本文和取消訊號。</summary>
    private sealed record Push(PushScope Scope, string Recipient, string Body, MessageCategory Category,
        string EventId, CancellationToken CancellationToken);
}
