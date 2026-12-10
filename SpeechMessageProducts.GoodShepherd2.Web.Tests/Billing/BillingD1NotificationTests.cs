/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 D1 帳務通知離線回歸，保護每一筆已排程通知的教會、帳期及指定帳務聯絡人範圍。
 *
 * 主要功能與流程：測試在 F4 各自工作取得目前權威證據後才交 F5。以同 Channel 的兩教會並行、
 * 同聯絡人撤權和多種異常快照驗證拒絕，F5 為本案無網路替身。
 *
 * 使用邊界與維護：每個案例擁有合成授權來源與發送呼叫快照；每次 dispatcher 呼叫明確提供合成 F4 claim owner，沒有真實角色、金流、連線或會友。
 * 並行閘門於 finally 排空。卡片使用 SDK 真實模型，逐欄驗證公開署名、帳單月份及避免個資、金額和網址。
 */
using System.Reflection;
using System.Collections.Concurrent;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.Configuration;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以 D1 合成權威、F5 替身和 SDK Flex 分離驗證授權、內容及送出關聯。</summary>
public sealed class BillingD1NotificationTests
{
    private const string Product = "GoodShepherd2";
    private static readonly Guid TestOrganization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly DateTimeOffset Due = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>同 Channel 的兩個教會各等自己最新帳務聯絡人，撤權後重跑立即拒絕，不重用之前查到的綁定。</summary>
    [Fact]
    public async Task Billing_MessagesOnlyToBillingContacts()
    {
        var first = Notice.Create('a');
        var second = Notice.Create('b');
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        BillingD1RecipientProof? firstProof = first.Proof;
        var authority = new RecordingAuthority(async intent =>
        {
            if (intent == second.Intent)
                return second.Proof;
            if (intent != first.Intent)
                return null;
            entered.TrySetResult(true);
            await release.Task;
            return firstProof;
        });
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        MatchSend(gateway, first, CreateGatewayResult(1));
        MatchSend(gateway, second, CreateGatewayResult(1));
        var service = Dispatcher(authority, gateway.Object);
        var ct = CancellationToken.None;
        var f4Owner = Guid.NewGuid();
        var pending = service.DispatchAsync(first.Scope, first.Intent, f4Owner, ct);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, pending));
            Assert.Equal(BillingD1DeliveryOutcome.Accepted, await DispatchWithSyntheticOwner(service, second.Scope, second.Intent, ct));
        }
        finally
        {
            release.TrySetResult(true);
            await pending;
        }

        Assert.Equal(BillingD1DeliveryOutcome.Accepted, await pending);
        Assert.Contains(f4Owner, authority.LeaseOwners);
        firstProof = first.Proof with { Contact = first.Proof.Contact with { IsBillingContact = false } };
        Assert.Equal(BillingD1DeliveryOutcome.NotAuthorized, await DispatchWithSyntheticOwner(service, first.Scope, first.Intent, ct));
        gateway.Verify(f5 => f5.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, first.Intent.Id.ToString("N"), ct), Times.Once);
        gateway.Verify(f5 => f5.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, second.Intent.Id.ToString("N"), ct), Times.Once);
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>工作租戶、部署及到期時間不可信時直接返回。沒有 F5 或權威轉接亦不查個別收件人。</summary>
    [Fact]
    public async Task Billing_D1FailsClosedWithoutExactJobScopeAndAdapters()
    {
        var notice = Notice.Create('c');
        var authority = new RecordingAuthority(_ => throw new InvalidOperationException("Read not expected."));
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var ct = CancellationToken.None;
        var service = Dispatcher(authority, gateway.Object);
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope with { OrganizationId = Guid.NewGuid() }, notice.Intent, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope with { TenantId = Guid.NewGuid() }, notice.Intent, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope with { Product = "GoodGuild" }, notice.Intent, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope, notice.Intent with { Stage = BillingTimelineStage.Day5 }, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope, notice.Intent with { BillingContactId = Guid.Empty }, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Invalid, await DispatchWithSyntheticOwner(service,
            notice.Scope, notice.Intent with { Id = Guid.Empty }, ct));
        Assert.Equal(BillingD1DeliveryOutcome.NotDue, await Dispatcher(authority, gateway.Object, Due.AddTicks(-1))
            .DispatchAsync(notice.Scope, notice.Intent, Guid.NewGuid(), ct));
        Assert.Equal(BillingD1DeliveryOutcome.Unavailable, await DispatchWithSyntheticOwner(Dispatcher(authority, null), notice.Scope, notice.Intent, ct));
        Assert.Equal(BillingD1DeliveryOutcome.Unavailable, await DispatchWithSyntheticOwner(Dispatcher(null, gateway.Object), notice.Scope, notice.Intent, ct));
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>權威資料損壞或跨範圍時封閉，無法用其他帳單、聯絡人、商店或 Channel 代替。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("bill")]
    [InlineData("intent")]
    [InlineData("channel-key")]
    [InlineData("binding-version")]
    [InlineData("tenant")]
    [InlineData("contact")]
    [InlineData("merchant")]
    [InlineData("channel")]
    [InlineData("binding")]
    public async Task Billing_D1RejectsForeignOrMalformedAuthority(string scenario)
    {
        var notice = Notice.Create('d');
        var proof = notice.Proof;
        var altered = scenario switch
        {
            "organization" => proof with { OrganizationId = Guid.NewGuid() },
            "bill" => proof with { Bill = proof.Bill with { Id = Guid.NewGuid() } },
            "intent" => proof with { Intent = proof.Intent with { Id = Guid.NewGuid() } },
            "channel" => proof with { Intent = proof.Intent with { BillingChannelId = Guid.NewGuid() } },
            "binding-version" => proof with { Intent = proof.Intent with { BillingBindingVersion = "other-binding" } },
            "tenant" => proof with { Contact = proof.Contact with { TenantId = Guid.NewGuid() } },
            "contact" => proof with { Contact = proof.Contact with { ContactId = Guid.NewGuid() } },
            "merchant" => proof with { Bill = proof.Bill with { Scope = proof.Bill.Scope with { MerchantId = "OtherShop" } } },
            "channel-key" => proof with { ChannelKey = "12/34", ReservedChannelKey = "12/34" },
            _ => proof with { LineUserId = "unconfirmed-binding" }
        };

        var authority = new RecordingAuthority(_ => Task.FromResult<BillingD1RecipientProof?>(altered));
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Dispatcher(authority, gateway.Object)
            .DispatchAsync(notice.Scope, notice.Intent, Guid.NewGuid(), CancellationToken.None));
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>停用、撤權、未綁定或非測試教會沒有副作用，正式工作不回落到任何其他收件人。</summary>
    [Theory]
    [InlineData("inactive")]
    [InlineData("non-test")]
    [InlineData("missing")]
    [InlineData("reassigned-channel")]
    [InlineData("rebound-account")]
    [InlineData("expired-grant")]
    public async Task Billing_D1SkipsIneligibleContact(string scenario)
    {
        var notice = Notice.Create('e');
        var proof = notice.Proof;
        BillingD1RecipientProof? altered = scenario switch
        {
            "inactive" => proof with { Contact = proof.Contact with { IsActive = false } },
            "non-test" => proof with { IsTestTenant = false },
            "reassigned-channel" => proof with { ReservedChannelKey = "23456789" },
            "rebound-account" => proof with { ReservedBindingVersion = "different-binding" },
            "expired-grant" => proof with { AuthorizedUntilUtc = Due },
            _ => null
        };
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var authority = new RecordingAuthority(_ => Task.FromResult(altered));
        Assert.Equal(BillingD1DeliveryOutcome.NotAuthorized,
            await DispatchWithSyntheticOwner(Dispatcher(authority, gateway.Object), notice.Scope, notice.Intent, CancellationToken.None));
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>即使 F5 曾收到 request，尚待對帳的回執不能變成手機送達或執行新事件重送。</summary>
    [Fact]
    public async Task Billing_D1DoesNotClaimSuccessForUnknownF5Result()
    {
        var notice = Notice.Create('f');
        var authority = new RecordingAuthority(_ => Task.FromResult<BillingD1RecipientProof?>(notice.Proof));
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        MatchSend(gateway, notice, CreateGatewayResult(0, uncertain: true));

        Assert.Equal(BillingD1DeliveryOutcome.Uncertain, await Dispatcher(authority, gateway.Object)
            .DispatchAsync(notice.Scope, notice.Intent, Guid.NewGuid(), CancellationToken.None));
        gateway.VerifyAll();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>有界公開署名僅放卡片正文；Card 固定只含帳期與通用站內查看提示，無任何操作 URI。</summary>
    [Theory]
    [InlineData(null, "好牧人帳務中心")]
    [InlineData("  測試帳務中心  ", "測試帳務中心")]
    public void Billing_FlexUsesConfiguredPublicSignatureAndMinimalBody(string? signature, string expected)
    {
        var notice = Notice.Create('a');
        var builder = new BillingFlexBuilder(Settings(signature));
        var card = builder.Build(notice.Proof.Bill.Period);
        var bubble = Assert.IsType<BubbleContainer>(card.Contents);
        Assert.Null(bubble.Header);
        Assert.Null(bubble.Footer);
        Assert.Null(bubble.Hero);
        Assert.Null(card.QuickReply);
        Assert.Equal("月結帳單通知", card.AltText);
        var components = Assert.IsType<BoxComponent>(bubble.Body).Contents;
        var text = components.Select(item => Assert.IsType<TextComponent>(item)).ToArray();
        Assert.All(text, item => Assert.Null(item.Action));
        Assert.Collection(text,
            item => Assert.Equal("月結帳單已出帳", item.Text),
            item => Assert.Equal("帳務期間：2026 年 11 月", item.Text),
            item => Assert.Equal("請在帳務中心查看帳單。", item.Text),
            item => Assert.Equal(expected, item.Text));
        Assert.NotSame(card.Contents, builder.Build(notice.Proof.Bill.Period).Contents);
    }

    /// <summary>含可解析地址或控制字元的部署署名不能進入手機卡片。</summary>
    [Theory]
    [InlineData("https://example.test")]
    [InlineData("帳務中心\u0000")]
    [InlineData("\r\n")]
    public void Billing_FlexRejectsInvalidSignature(string signature) =>
        Assert.Throws<ArgumentException>(() => new BillingFlexBuilder(Settings(signature)));

    /// <summary>為每個測試建立自己的產品協調器與固定時計，不共享任何收件人狀態。</summary>
    private static BillingD1NotificationDispatcher Dispatcher(IBillingD1RecipientAuthority? authority, ILinePushGateway? gateway,
        DateTimeOffset? now = null) =>
        new(new SchedulingOptions(Product, TestOrganization,
                "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true"),
            new FixedClock(now ?? Due), new BillingFlexBuilder(Settings(null)), authority, gateway);

    /// <summary>每次離線送件都建立獨立合成 F4 claim owner，避免測試繞過正式 dispatcher 的 owner 參數契約。</summary>
    private static Task<BillingD1DeliveryOutcome> DispatchWithSyntheticOwner(BillingD1NotificationDispatcher dispatcher,
        JobScope scope, BillingJobIntent intent, CancellationToken cancellationToken) =>
        dispatcher.DispatchAsync(scope, intent, Guid.NewGuid(), cancellationToken);

    /// <summary>只讀合成署名設定，沒有其他來源或外部設定。</summary>
    private static IConfiguration Settings(string? signature) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["GoodShepherd2:Billing:SenderName"] = signature }).Build();

    /// <summary>本案 F5 嚴格核對退役之外的唯一原事件、產品與實際收件人，不模擬網路。</summary>
    private static void MatchSend(Mock<ILinePushGateway> gateway, Notice notice, LinePushGatewayResult result)
    {
        gateway.Setup(f5 => f5.SendAsync(
                new PushScope(Product, notice.Proof.ChannelKey, notice.Intent.Scope.TenantId, "", null),
                It.Is<IReadOnlyList<string>>(recipients => recipients.Count == 1 && recipients[0] == notice.Proof.LineUserId),
                It.Is<IReadOnlyList<ISendMessage>>(messages => messages.Count == 1 && messages[0] is FlexMessage),
                MessageCategory.Transactional, notice.Intent.Id.ToString("N"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
    }

    /// <summary>沿用 Web 測試建立無 I/O 的 F5 合成回執方式，不變更 F5 元件可見性。</summary>
    private static LinePushGatewayResult CreateGatewayResult(int accepted, bool uncertain = false) =>
        (LinePushGatewayResult)Assert.Single(typeof(LinePushGatewayResult).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic))
            .Invoke([accepted, uncertain, PushRejectedReason.None, Array.Empty<SendBatchSummary>()]);

    /// <summary>一次短期合成 resolve，沒有 resource ownership 或跨測試快照。</summary>
    private sealed class RecordingAuthority(Func<BillingJobIntent, Task<BillingD1RecipientProof?>> read) : IBillingD1RecipientAuthority
    {
        /// <summary>僅保存本案例驗證過的 F4 owner 純值，用來確認 dispatcher 沒有丟棄 claim fence。</summary>
        internal ConcurrentBag<Guid> LeaseOwners { get; } = [];

        /// <summary>只能傳入當次 F4 已驗組織。同一教會可在下一次讀回不同的當前聯絡人授權。</summary>
        public async Task<BillingD1DeliveryOutcome> WithCurrentRecipientAsync(JobScope scope, BillingJobIntent intent, Guid leaseOwner,
            Func<BillingD1RecipientProof, CancellationToken, Task<BillingD1DeliveryOutcome>> deliver, CancellationToken cancellationToken)
        {
            Assert.Equal(new JobScope(Product, TestOrganization, intent.Scope.TenantId), scope);
            Assert.NotEqual(Guid.Empty, leaseOwner);
            LeaseOwners.Add(leaseOwner);
            cancellationToken.ThrowIfCancellationRequested();
            var proof = await read(intent);
            return proof is null ? BillingD1DeliveryOutcome.NotAuthorized : await deliver(proof, cancellationToken);
        }
    }

    /// <summary>無 timer 的測試 UTC 時計，由案例持有純時間值。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>回傳本案例固定 UTC 用於控制到期邊界。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>每案獨自生成的 F4 工作與同一正式帳單／帳務聯絡人證據。</summary>
    private sealed record Notice(JobScope Scope, BillingJobIntent Intent, BillingD1RecipientProof Proof)
    {
        /// <summary>建立兩個教會可共用同一合成 Channel，但各有不同帳單、原事件及聯絡人。</summary>
        internal static Notice Create(char marker)
        {
            var tenant = Guid.NewGuid();
            var billId = Guid.NewGuid();
            var contact = Guid.NewGuid();
            var channel = Guid.NewGuid();
            var billScope = new BillingTenantScope(tenant, "Synthetic", "TestShop");
            var intent = new BillingJobIntent(Guid.NewGuid(), billScope, billId, BillingTimelineStage.Day1, Due, contact,
                channel, "binding-v1");
            var bill = new BillingD1BillReference(billId, billScope, new BillingMonth(2026, 11));
            return new Notice(new JobScope(Product, TestOrganization, tenant), intent,
                new BillingD1RecipientProof(TestOrganization, intent, bill, new BillingContact(tenant, contact, true, true),
                    "12345678", "U" + new string(marker, 32), true, "12345678", "binding-v1", "binding-v1", Due.AddSeconds(15)));
        }
    }
}
