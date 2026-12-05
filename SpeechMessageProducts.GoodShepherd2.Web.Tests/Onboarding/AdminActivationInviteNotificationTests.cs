/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 已配發後如何發出同案、同教會與同頻道的首次管理員邀請。
 * 主要流程：以合成 SDK 讀回正式名額、數字 Messaging Channel 與案件 Lookup。覆寫或部署組態提供公開 QR，
 * 使用真正發碼流程與 F5 轉接。組合缺 T00、持久服務或組織不符時維持停用。
 * 隔離與驗證：錯配的教會、頻道、QR 或案件不發碼；以 F5 查詢及發碼結果注入權威資料改派。
 * 發碼前改派須零發碼，發碼後改派須零推播。部署素材錯配時零帳戶讀回，非測試帳戶與錯誤 Lookup 零發碼。
 * 已接受的 F5 讀回須保有正式批次
 * 名稱及安全摘要。注入缺欄或格式不符時，檢查重送拒絕視為已交付、零再次發碼與推播、租約全部歸還。
 * 使用邊界與維護：測試資料限單案，立即等候所有工作，歸還 SDK 租約並釋放關閉輸出的診斷 owner。無遠端 D365 或 LINE。
 */
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessage.Scheduling;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護正式配發到 T00 的管理員邀請交付，不向外部發送測試訊息。</summary>
[Collection("F2Host")]
public sealed class AdminActivationInviteNotificationTests
{
    private const string Applicant = "U0123456789abcdef0123456789abcdef";
    private const string ChurchChannel = "4321";
    private const string PlatformChannel = "1234";

    /// <summary>真實 Host 只在核定來源與依賴齊備時註冊首次通知，包含稍後才組合的持久服務。建置與解析不連外。</summary>
    [Theory]
    [InlineData("injected")]
    [InlineData("missing")]
    [InlineData("configured")]
    [InlineData("configured-after-lanes")]
    [InlineData("missing-invite-store")]
    [InlineData("missing-binding-store")]
    [InlineData("missing-t00")]
    [InlineData("foreign-organization")]
    public async Task AdminInvite_HostRequiresPublishedDestinationReader(string setup)
    {
        bool injected = setup == "injected";
        bool lateServices = setup == "configured-after-lanes";
        bool expectNotifier = injected || setup == "configured" || lateServices;
        Guid organization = injected || setup == "foreign-organization"
            ? Guid.NewGuid() : D365TenantApplicationAccountLookup.TestOrganizationId;
        Guid church = Guid.NewGuid();
        var scope = new InviteScope(church, Guid.NewGuid());
        var invites = new Mock<IInviteCodeService>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(Program).Assembly.FullName
        });
        builder.WebHost.UseKestrel();
        builder.Services.AddLogging();
        builder.Services.AddSingleton(new HostingMeters());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        builder.Services.AddSingleton(manager.Object);
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["CrmConnection:ServerUrl"] = "https://goodshepherd20.example/XRMServices/2011/Organization.svc",
            ["CrmConnection:Username"] = "synthetic-service",
            ["CrmConnection:Password"] = "synthetic-password",
            ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20",
            ["ExceptionNotifications:WriteExceptionLog"] = "false",
            ["ExceptionNotifications:SendLine"] = "false",
            ["ConnectionStrings:Platform"] = "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true",
            ["Channels:OrganizationId"] = organization.ToString("D"),
            ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
            [VerificationHosting.PlatformAccountKey] = Guid.NewGuid().ToString("D"),
            ["ThreeProducts:Line:T00:ChannelId"] = PlatformChannel,
            ["ThreeProducts:Line:T00:ChannelSecret"] = "synthetic-webhook",
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-t00"
        };
        if (setup == "missing-t00")
        {
            settings.Remove("ThreeProducts:Line:T00:ChannelId");
            settings.Remove("ThreeProducts:Line:T00:ChannelSecret");
            settings.Remove("ThreeProducts:Line:T00:ChannelAccessToken");
        }
        if (!injected && setup != "missing")
        {
            const string section = "GoodShepherd2:Onboarding:AdminInviteQr:";
            settings[section + "ChannelId"] = ChurchChannel;
            settings[section + "OriginalUrl"] = "https://media.example/qr";
            settings[section + "PreviewUrl"] = "https://media.example/preview";
            settings[section + "FriendUrl"] = "https://lin.ee/Synthetic";
            settings["ChurchQrProfiles:FriendAddUrlByChannel:" + ChurchChannel] = "https://lin.ee/Synthetic";
        }
        builder.Configuration.AddInMemoryCollection(settings);
        if (injected)
        {
            builder.Services.AddSingleton<IAdminActivationInviteDestinationReader>(new DestinationReader(scope,
                new AdminActivationInviteDestination(Guid.NewGuid(), scope, ChurchChannel,
                    new AdminInviteQr(church, ChurchChannel, new Uri("https://media.example/qr"),
                        new Uri("https://media.example/preview")))));
        }
        if (setup != "missing")
        {
            if (lateServices)
            {
                // 與跨線組合等價：在最終容器設定階段才補上持久依賴，組合根仍走真實 Program。
                builder.Host.ConfigureContainer<IServiceCollection>((_, services) =>
                {
                    services.AddSingleton(invites.Object);
                    services.AddSingleton(Mock.Of<IAdminBindingStore>(MockBehavior.Strict));
                });
            }
            else
            {
                if (setup != "missing-invite-store") builder.Services.AddSingleton(invites.Object);
                if (!injected && setup != "missing-binding-store")
                    builder.Services.AddSingleton(Mock.Of<IAdminBindingStore>(MockBehavior.Strict));
            }
            builder.Services.AddSingleton(Mock.Of<IReviewStore>(MockBehavior.Strict));
            builder.Services.AddSingleton(Mock.Of<ITenantLifecycleService>(MockBehavior.Strict));
            builder.Services.AddSingleton(Mock.Of<IMenuSetService>(MockBehavior.Strict));
            builder.Services.AddSingleton(new ActivationService(Mock.Of<IActivationIntentStore>(MockBehavior.Strict),
                Mock.Of<IActivationPaymentGateway>(MockBehavior.Strict)));
            builder.Services.AddSingleton(new TrialExpiryJob(organization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance));
        }
        await using var host = Program.BuildApplication(builder);
        await using var hostScope = host.Services.CreateAsyncScope();
        var notifier = hostScope.ServiceProvider.GetService<IActivationInviteNotifier>();
        var callback = hostScope.ServiceProvider.GetService<ActivationCallbackHandler>();

        if (expectNotifier)
        {
            Assert.IsType<AdminActivationInviteNotification>(notifier);
            Assert.NotNull(callback);
            if (!injected)
                Assert.Single(hostScope.ServiceProvider.GetServices<IInvitePurposeHandler>(),
                    handler => handler.Purpose == InvitePurpose.Administrator);
            Assert.Same(notifier, hostScope.ServiceProvider.GetRequiredService<IActivationInviteNotifier>());
        }
        else
        {
            Assert.Null(notifier);
            Assert.Null(callback);
        }
        invites.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
        manager.VerifyNoOtherCalls();
    }

    /// <summary>用正式配發和帳戶案件在合成 SDK 跑完整交付；錯配素材或缺測試案件皆零發碼、零推播並歸還租約。</summary>
    [Theory]
    [InlineData("valid", true, true)]
    [InlineData("mismatched-public-friend", false, false)]
    [InlineData("mismatched-public-channel", false, false)]
    [InlineData("wrong-lookup-org", false, false)]
    [InlineData("wrong-lookup-account", false, true)]
    [InlineData("not-a-test-account", false, true)]
    [InlineData("lookup-not-an-application", false, true)]
    [InlineData("alternate-lookup-mismatch", false, true)]
    public async Task AdminInvite_ConfiguredImagesUseCurrentF3AndPublishedApplicationLookup(string fault, bool succeeds, bool readsAccount)
    {
        await using var fixture = new Fixture(fault, configuredDestination: true);
        fixture.AllowIssue();
        fixture.AllowDelivery();

        if (succeeds)
        {
            await fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None);
            fixture.Invites.Verify(service => service.IssueAsync(fixture.ExpectedIssue, CancellationToken.None), Times.Once);
            fixture.Gateway.Verify(gateway => gateway.SendAsync(
                It.Is<PushScope>(scope => scope.PlatformApplicationId == fixture.Application && scope.ChannelKey == PlatformChannel),
                It.Is<IReadOnlyList<string>>(users => users.Count == 1 && users[0] == Applicant),
                It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, It.IsAny<string>(), CancellationToken.None), Times.Once);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));
        }
        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        fixture.VerifyAccountLookup(readsAccount);
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>注入不完整、異教會或異頻道結果，並確認一定在邀請寫入前拒絕。</summary>
    [Theory]
    [InlineData("waiting")]
    [InlineData("foreign-slot")]
    [InlineData("foreign-lookup")]
    [InlineData("foreign-qr")]
    [InlineData("foreign-channel")]
    [InlineData("private-qr")]
    public async Task AdminInvite_UnsafeDestinationStopsBeforeIssuing(string fault)
    {
        await using var fixture = new Fixture(fault);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));

        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>已兌換後的配發重送只認原 F5 已接受紀錄，不能再呼叫發碼或發送。</summary>
    [Fact]
    public async Task AdminInvite_AcceptedDeliveryReplayDoesNotNeedTheCode()
    {
        await using var fixture = new Fixture();
        fixture.SetReceipt("accepted");

        await fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None);

        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>未知、多筆、錯配或缺少 F5 權威欄位的讀回皆拒絕，零發碼、零推播且租約全還。</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("other-recipient")]
    [InlineData("duplicate")]
    [InlineData("other-organization")]
    [InlineData("wrong-batch-name")]
    [InlineData("missing-operation-hash")]
    [InlineData("malformed-operation-hash")]
    [InlineData("missing-payload-hash")]
    [InlineData("malformed-payload-hash")]
    [InlineData("invalid-sender-note")]
    public async Task AdminInvite_UnconfirmedOrForeignReceiptDoesNotComplete(string fault)
    {
        await using var fixture = new Fixture();
        fixture.SetReceipt(fault);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));

        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>先模擬 F5 未確認，再沿用原發碼命令及原推播識別。只有權威申請人可收到圖片和邀請文字。</summary>
    [Fact]
    public async Task AdminInvite_DeliveryReplayUsesOriginalOperationAndApplicant()
    {
        await using var fixture = new Fixture();
        var records = new List<string>();
        fixture.AllowIssue();
        fixture.Gateway.Setup(gateway => gateway.SendAsync(
            It.Is<PushScope>(scope => scope.TenantId == fixture.Platform && scope.ChannelKey == PlatformChannel &&
                scope.PlatformApplicationId == fixture.Application && scope.Product == "GoodShepherd2"),
            It.Is<IReadOnlyList<string>>(recipients => recipients.Count == 1 && recipients[0] == Applicant),
            It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, It.IsAny<string>(), CancellationToken.None))
            .Returns((PushScope _, IReadOnlyList<string> _, IReadOnlyList<ISendMessage> messages,
                MessageCategory _, string operation, CancellationToken _) =>
            {
                Assert.Equal(fixture.Borrowed, fixture.Released);
                Assert.Collection(messages, message => Assert.IsType<ImageMessage>(message),
                    message => Assert.Contains("ABCD2345", Assert.IsType<TextMessage>(message).Text, StringComparison.Ordinal));
                records.Add(operation);
                return Task.FromResult(Outcome(records.Count == 2));
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));
        await fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None);

        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.Equal($"onboarding-admin-invite:{fixture.Activation.Slot.RequestId:N}", record));
        fixture.Invites.Verify(invites => invites.IssueAsync(fixture.ExpectedIssue, CancellationToken.None), Times.Exactly(2));
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>發布資料的兩個欄位即使同時宣稱異頻道，也不得越過 F3 的數字鍵、營運狀態或組織邊界。</summary>
    [Theory]
    [InlineData("foreign-messaging-key")]
    [InlineData("inactive-messaging-channel")]
    [InlineData("foreign-allocation-organization")]
    public async Task AdminInvite_MessagingAuthorityMismatchStopsBeforeIssuing(string fault)
    {
        await using var fixture = new Fixture(fault);
        fixture.AllowIssue();
        fixture.AllowDelivery();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));

        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>在第一次 F3 與案件查核後、查閱 F5 回執期間變更權威配發。三種變更均須在發碼前攔下，並歸還本輪所有租約。</summary>
    [Theory]
    [InlineData("slot")]
    [InlineData("case")]
    [InlineData("messaging-key")]
    public async Task AdminInvite_ScopeChangeDuringReceiptReadDoesNotIssue(string change)
    {
        await using var fixture = new Fixture();
        fixture.ChangeScopeDuringReceiptRead(change);
        fixture.AllowIssue();
        fixture.AllowDelivery();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));

        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>發碼時注入名額、案件或正式頻道資料異動。同一邀請只保留原作業，異動後零推播。</summary>
    [Theory]
    [InlineData("slot")]
    [InlineData("case")]
    [InlineData("messaging-key")]
    public async Task AdminInvite_ScopeChangeDuringIssueDoesNotSend(string change)
    {
        await using var fixture = new Fixture();
        fixture.AllowIssue(change);
        fixture.AllowDelivery();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Notification.SendAsync(fixture.Activation, CancellationToken.None));

        fixture.Invites.Verify(invites => invites.IssueAsync(fixture.ExpectedIssue, CancellationToken.None), Times.Once);
        fixture.Invites.VerifyNoOtherCalls();
        fixture.Gateway.VerifyNoOtherCalls();
        Assert.Equal(fixture.Borrowed, fixture.Released);
    }

    /// <summary>建立合成傳輸回執，保留正式結果型別而不建立真 HTTP。</summary>
    private static LinePushGatewayResult Outcome(bool accepted) =>
        (LinePushGatewayResult)typeof(LinePushGatewayResult)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke([accepted ? 1 : 0, !accepted, PushRejectedReason.None, Array.Empty<SendBatchSummary>()]);

    /// <summary>每案例獨佔合成 SDK、發碼及推播，只有本案例可注入資料異動。</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private const string AccountLogicalName = "account";
        private readonly ExceptionDiagnostics diagnostics = new(
            Path.Combine(Path.GetTempPath(), "gs2-admin-delivery-" + Guid.NewGuid().ToString("N")),
            outputOptions: new(false, false));
        private readonly Entity slot;
        private readonly Entity account;
        private readonly Entity messagingChannel;
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Guid organization;
        private readonly Guid church = Guid.NewGuid();
        private readonly Guid channel = Guid.NewGuid();

        /// <summary>當前申請案的正式識別。</summary>
        internal Guid Application { get; } = Guid.NewGuid();
        /// <summary>測試主機固定平台。</summary>
        internal Guid Platform { get; } = Guid.NewGuid();
        /// <summary>權威讀回的合成啟用結果。</summary>
        internal ActivationCallbackResult Activation { get; }
        /// <summary>唯一受允許的發碼命令。</summary>
        internal InviteIssueRequest ExpectedIssue { get; }
        /// <summary>只模擬已保存的邀請憑證。</summary>
        internal Mock<IInviteCodeService> Invites { get; } = new(MockBehavior.Strict);
        /// <summary>觀察送入 F5 的收件人、內容及鍵。</summary>
        internal Mock<ILinePushGateway> Gateway { get; } = new(MockBehavior.Strict);
        /// <summary>單案由開始查詢起累計的租約。</summary>
        internal int Borrowed { get; private set; }
        /// <summary>交付前或失敗回傳前已歸還的租約。</summary>
        internal int Released { get; private set; }
        /// <summary>以真已驗配發和 F5 轉接組成的交付層。</summary>
        internal AdminActivationInviteNotification Notification { get; }

        /// <summary>建立各案例獨立的權威資料投影。故障僅改當次讀回，所有尚未授權的寫入都使案例失敗。</summary>
        internal Fixture(string? fault = null, bool configuredDestination = false)
        {
            organization = configuredDestination ? D365TenantApplicationAccountLookup.TestOrganizationId : Guid.NewGuid();
            Guid request = Guid.NewGuid();
            Guid slotId = Guid.NewGuid();
            var paid = new ActivationIntent(Guid.NewGuid(), church, "synthetic-order", 1m, "TWD",
                ActivationPaymentStatus.Succeeded, "2", ActivationPaymentMethod.DirectPayment);
            Activation = fault == "waiting"
                ? new ActivationCallbackResult(paid, new ActivationSlotResult(request, null, null), TenantLifecycleStatus.PendingSlot, null)
                : new ActivationCallbackResult(paid, new ActivationSlotResult(request, slotId, channel), TenantLifecycleStatus.Active,
                    Guid.NewGuid());
            ExpectedIssue = new InviteIssueRequest(new InviteScope(church, channel), InvitePurpose.Administrator, request, null, null);
            slot = new Entity("new_channelslot", slotId)
            {
                ["new_tenant"] = new EntityReference("account", fault == "foreign-slot" ? Guid.NewGuid() : church),
                ["new_channel"] = new EntityReference("new_linechannel", channel),
                ["new_slotstatus"] = new OptionSetValue(100000001)
            };
            account = new Entity("account", fault == "foreign-lookup" ? Guid.NewGuid() : church)
            {
                ["new_applicationid"] = new EntityReference("new_tenantapplication", Application),
                ["new_product"] = "GoodShepherd2", ["statecode"] = new OptionSetValue(0),
                ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001)
            };
            messagingChannel = new Entity("new_linechannel", channel)
            {
                ["new_channelid"] = ChurchChannel,
                ["new_product"] = "GoodShepherd2",
                ["new_channeltype"] = new OptionSetValue(100000001),
                ["new_channelstatus"] = new OptionSetValue((int)(fault == "inactive-messaging-channel"
                    ? DirectoryChannelStatus.Disabled : DirectoryChannelStatus.Operating)),
                ["statecode"] = new OptionSetValue(0)
            };
            sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>()))
                .Returns(new WhoAmIResponse { Results = { ["OrganizationId"] =
                    fault == "foreign-allocation-organization" ? Guid.NewGuid() : organization } });
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns(new EntityCollection());
            sdk.Setup(service => service.Retrieve("new_channelslot", slotId, It.IsAny<ColumnSet>())).Returns(slot);
            sdk.Setup(service => service.Retrieve("new_linechannel", channel, It.IsAny<ColumnSet>()))
                .Returns((string _, Guid _, ColumnSet columns) =>
                {
                    Assert.False(columns.AllColumns);
                    Assert.Contains("new_channelid", columns.Columns);
                    return messagingChannel;
                });
            sdk.Setup(service => service.Execute(It.Is<RetrieveRequest>(r =>
                ((EntityReference)r.Target.KeyAttributes["new_applicationid"]).Id == Application)))
                .Returns(new RetrieveResponse { Results = { ["Entity"] = account } });
            if (configuredDestination)
            {
                var testAccount = new Entity(AccountLogicalName, fault == "wrong-lookup-account" ? Guid.NewGuid() : church)
                {
                    ["new_applicationid"] = new EntityReference(fault == "lookup-not-an-application" ? AccountLogicalName : "new_tenantapplication", Application),
                    ["new_product"] = "GoodShepherd2", ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(fault == "not-a-test-account" ? 100000000 : 100000001)
                };
                sdk.Setup(service => service.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>()))
                    .Returns(new RetrieveCurrentOrganizationResponse { Results = { ["Detail"] = new OrganizationDetail
                    {
                        UniqueName = "goodshepherd20", OrganizationId = fault == "wrong-lookup-org" ? Guid.NewGuid() : organization
                    } } });
                sdk.Setup(service => service.Retrieve(AccountLogicalName, church, It.IsAny<ColumnSet>())).Returns(testAccount);
                if (fault == "alternate-lookup-mismatch") account.Id = Guid.NewGuid();
            }
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(sdk.Object);
            lease.Setup(value => value.Dispose()).Callback(() => Released++);
            lease.Setup(value => value.MarkFaulted());
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(CancellationToken.None)).Returns(() =>
            {
                Borrowed++;
                return lease.Object;
            });
            var cases = new Mock<IReviewStore>(MockBehavior.Strict);
            cases.Setup(value => value.FindByIdAsync("GoodShepherd2", Application, CancellationToken.None))
                .ReturnsAsync(new TenantApplication(Application, "GoodShepherd2", Guid.NewGuid(), "GS-0001", "合成教會",
                    null, null, "12345678", null, "合成聯絡人", "0900000000", null, Applicant, ApplicationStatus.Approved,
                    new VerificationChecklist(), new ApplicationConsent("v1", new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc)),
                    OpenGuard.Create(ApplicationStatus.Approved, "GS-0001", "12345678", null), "7", reviewVersion: 1));
            string publishedMessagingKey = fault == "foreign-messaging-key" ? "5432" : ChurchChannel;
            IAdminActivationInviteDestinationReader publication = new DestinationReader(ExpectedIssue.Scope,
                new AdminActivationInviteDestination(Application,
                    fault == "foreign-channel" ? ExpectedIssue.Scope with { ChannelId = Guid.NewGuid() } : ExpectedIssue.Scope,
                    publishedMessagingKey, new AdminInviteQr(fault == "foreign-qr" ? Guid.NewGuid() : church, publishedMessagingKey,
                        new Uri(fault == "private-qr" ? "https://media.example/qr?q=private" : "https://media.example/qr"),
                        new Uri("https://media.example/preview"))));
            var accounts = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);
            if (configuredDestination)
            {
                var profiles = new ConfiguredChurchQrProfileProvider(Options.Create(new ChurchQrProfileOptions
                {
                    FriendAddUrlByChannel = new(StringComparer.Ordinal)
                    {
                        [ChurchChannel] = fault == "mismatched-public-friend" ? "https://lin.ee/Other" : "https://lin.ee/Synthetic"
                    }
                }));
                publication = new ConfiguredAdminInviteDestination(fault == "mismatched-public-channel" ? "5432" : ChurchChannel,
                    new Uri("https://media.example/qr"), new Uri("https://media.example/preview"), "https://lin.ee/Synthetic", profiles, accounts);
            }
            Notification = new AdminActivationInviteNotification(new AdminInviteFlow(Invites.Object), publication,
                new ActivationSlotRequest(manager.Object, diagnostics), accounts,
                cases.Object, new PlatformApplicationPush(Gateway.Object),
                new AdminInviteDeliveryReceipt(manager.Object, diagnostics, organization), organization, Platform, PlatformChannel);
        }

        /// <summary>錯組織或素材錯配不讀帳戶，通過前置後也只讀當案帳戶的一次最小投影。</summary>
        internal void VerifyAccountLookup(bool expected) => sdk.Verify(service => service.Retrieve(AccountLogicalName, church,
            It.Is<ColumnSet>(columns => !columns.AllColumns && columns.Columns.Count == 5 && columns.Columns.Contains("new_applicationid"))),
            expected ? Times.Once() : Times.Never());

        /// <summary>產生同案 F5 已接受紀錄，再按案例注入結果、範圍、筆數或不可變批次身分故障。</summary>
        internal void SetReceipt(string fault)
        {
            string correlation = $"platform:{Application:N}:onboarding-admin-invite:{Activation.Slot.RequestId:N}";
            string key = SendBatchKeys.Create("GoodShepherd2", PlatformChannel, Platform, correlation, 0);
            Guid recordId = Guid.NewGuid();
            var row = new Entity("new_sendrecord", recordId)
            {
                RowVersion = "1",
                ["new_sendrecordid"] = recordId,
                ["new_name"] = fault == "wrong-batch-name" ? "other-batch" : key,
                ["new_product"] = "GoodShepherd2",
                ["new_tenant"] = new EntityReference("account", Platform),
                ["new_channelkey"] = PlatformChannel,
                ["new_correlationid"] = correlation,
                ["new_batchkey"] = key,
                ["new_batchindex"] = 0,
                ["new_batchcount"] = 1,
                ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
                ["new_recipientcount"] = 1,
                ["new_messagecount"] = 2,
                ["new_retrykey"] = SendBatchKeys.RetryKey(key).ToString("D"),
                ["new_operationhash"] = fault == "malformed-operation-hash" ? new string('G', 64) : new string('a', 64),
                ["new_payloadhash"] = fault == "malformed-payload-hash" ? new string('F', 64) : new string('b', 64),
                ["new_sendernote"] = fault == "invalid-sender-note" ? "unexpected-sender-note" : "sender-name-contains-line",
                ["new_recipienthash"] = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                    new[] { fault == "other-recipient" ? "U11111111111111111111111111111111" : Applicant }))),
                ["new_result"] = new OptionSetValue((int)(fault == "unknown" ? SendRecordOutcome.Uncertain : SendRecordOutcome.Accepted)),
                ["new_attempts"] = 1
            };
            if (fault == "missing-operation-hash")
                row.Attributes.Remove("new_operationhash");
            if (fault == "missing-payload-hash")
                row.Attributes.Remove("new_payloadhash");
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
            {
                Assert.Equal("new_sendrecord", query.EntityName);
                Assert.Equal(2, query.TopCount);
                Assert.False(query.ColumnSet.AllColumns);
                Assert.Contains("new_name", query.ColumnSet.Columns);
                Assert.Contains("new_operationhash", query.ColumnSet.Columns);
                Assert.Contains("new_payloadhash", query.ColumnSet.Columns);
                Assert.Contains("new_sendernote", query.ColumnSet.Columns);
                var match = Assert.Single(query.Criteria.Conditions);
                Assert.Equal("new_batchkey", match.AttributeName);
                Assert.Equal(ConditionOperator.Equal, match.Operator);
                Assert.Equal(key, Assert.Single(match.Values));
                return new EntityCollection(fault == "duplicate" ? [row, row] : [row]);
            });
            if (fault == "other-organization")
                sdk.SetupSequence(service => service.Execute(It.IsAny<WhoAmIRequest>()))
                    .Returns(new WhoAmIResponse { Results = { ["OrganizationId"] = organization } })
                    .Returns(new WhoAmIResponse { Results = { ["OrganizationId"] = Guid.NewGuid() } });
        }

        /// <summary>在 F5 回執查詢返回查無時，讓權威名額、案件或頻道已改派，模擬慢讀期間的變更。</summary>
        internal void ChangeScopeDuringReceiptRead(string change) =>
            sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_sendrecord")))
                .Returns(() =>
                {
                    ChangeScope(change);
                    return new EntityCollection();
                });

        /// <summary>只改當案的 SDK 替身投影，讓下一次權威讀取觀察到邊界已變更。</summary>
        private void ChangeScope(string? change)
        {
            switch (change)
            {
                case "slot":
                    slot["new_tenant"] = new EntityReference("account", Guid.NewGuid());
                    break;
                case "case":
                    account.Id = Guid.NewGuid();
                    break;
                case "messaging-key":
                    messagingChannel["new_channelid"] = "5432";
                    break;
            }
        }

        /// <summary>以同一次保存結果交付發碼，亦可在完成前模擬 F3 名額轉移或案件改綁。</summary>
        internal void AllowIssue(string? changeAfterIssue = null)
        {
            var invite = new IssuedInvite(Guid.NewGuid(), "ABCD2345", DateTimeOffset.UnixEpoch);
            Invites.Setup(invites => invites.IssueAsync(ExpectedIssue, CancellationToken.None)).Returns(() =>
            {
                Assert.Equal(Borrowed, Released);
                ChangeScope(changeAfterIssue);
                return Task.FromResult(invite);
            });
        }

        /// <summary>讓遺漏權威查核的執行能收到合成接受回執，以區別錯誤拒絕與真的零推播。</summary>
        internal void AllowDelivery() =>
            Gateway.Setup(gateway => gateway.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, It.IsAny<string>(), CancellationToken.None))
                .ReturnsAsync(Outcome(true));

        /// <summary>測試結束時排空並釋放案例獨有的診斷物件。</summary>
        public ValueTask DisposeAsync() => diagnostics.DisposeAsync();
    }

    /// <summary>單一測試的 QR 發布讀回，不保留呼叫紀錄或持有外部資源。</summary>
    private sealed class DestinationReader(InviteScope expected, AdminActivationInviteDestination destination)
        : IAdminActivationInviteDestinationReader
    {
        /// <summary>驗證查詢只用已確認的正式教會及 Channel，回傳該案例的合成發布結果。</summary>
        public Task<AdminActivationInviteDestination?> FindAsync(InviteScope scope, string messagingKey, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(expected, scope);
            return Task.FromResult<AdminActivationInviteDestination?>(destination);
        }
    }
}
