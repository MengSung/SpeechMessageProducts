/*
 * 檔案整體說明
 * 目的與定位：驗證 C-029 核驗事件經正式 Host 組合根與線別 dispatcher 到達案件 CAS。
 * 主要功能與流程：以真實 HTTP Receiver、LINE 簽章、queue 與 dispatcher 送件，注入單案合成 Contact、去重、名單、案件與 LINE 回覆傳輸；斷言事件 ID 與明確核驗目標一起保存，並用回覆新卡片的簽章按鈕取消。
 * 使用邊界與維護：固定平台帳戶及頻道由 Host 設定提供，簽章金鑰在測試內即時產生。錯頻道、變造動作、撤權、舊卡及重送全部驗證寫入次數。注入停用、取消測試旗標或換成不同 ID 的平台帳戶，須在查詢 Contact 前拒絕。
 * 資源與驗證：SDK 租約透過合成計數核對歸還；事件 scope 與 127.0.0.1 Host 皆確定處置。測試不連 LINE 或 D365。
 */
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>用真實 Host 的 DI 及 dispatcher 核對核驗事件的權限、版本與寫入範圍。</summary>
[Collection("F2Host")]
public sealed class VerificationPostbackHostingTests
{
    private const string T00 = "2000000001";
    private const string ChannelSecret = "synthetic-verification-channel";
    private const string OperatorLineId = "U11111111111111111111111111111111";
    private const string Product = "GoodShepherd2";

    /// <summary>確認即時撤權、舊卡、變造及重送均不更新，依序設定與取消只各寫一次。</summary>
    [Fact]
    public async Task VerificationPostback_HostDispatch_RechecksOperatorAndWritesOnlyChangedTargets()
    {
        Guid platform = Guid.NewGuid();
        Guid contactId = Guid.NewGuid();
        TenantApplication current = CreateApplication(new VerificationChecklist(), "1");
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        bool allowed = true;
        var writes = new List<VerificationMutation>();
        roster.Setup(r => r.IsOperatorAsync(contactId, It.IsAny<CancellationToken>())).ReturnsAsync(() => allowed);
        store.Setup(s => s.FindByIdAsync(Product, current.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        store.Setup(s => s.TryUpdateVerificationAsync(It.IsAny<VerificationMutation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((VerificationMutation mutation, CancellationToken _) =>
            {
                Assert.Equal(current.Id, mutation.ApplicationId);
                Assert.Equal(current.Version, mutation.ExpectedVersion);
                writes.Add(mutation);
                current = CreateApplication(mutation.Checklist, (writes.Count + 1).ToString(CultureInfo.InvariantCulture), current.Id);
                return true;
            });

        var contact = new Entity("contact", contactId)
        {
            ["parentcustomerid"] = new EntityReference("account", platform),
            ["new_lineid"] = OperatorLineId,
            ["statecode"] = new OptionSetValue(0)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var activePlatform = new Entity("account", platform)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        Entity platformRow = activePlatform;
        sdk.Setup(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>())).Returns(() => platformRow);
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("contact", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                Equals(Assert.Single(condition.Values), platform));
            return new EntityCollection([contact]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(l => l.Service).Returns(sdk.Object);
        lease.Setup(l => l.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);

        var deduplicator = new Mock<IWebhookEventDeduplicator>(MockBehavior.Strict);
        var accepted = new ConcurrentDictionary<(string Channel, string EventId), byte>();
        deduplicator.Setup(d => d.TryRegisterAsync(It.IsAny<WebhookEnvelope>(), It.IsAny<CancellationToken>()))
            .Returns((WebhookEnvelope envelope, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (!accepted.TryAdd((envelope.ChannelId, envelope.WebhookEventId), 0))
                    return ValueTask.FromResult<IWebhookEventRegistration?>(null);

                var registration = new Mock<IWebhookEventRegistration>(MockBehavior.Strict);
                registration.Setup(r => r.CommitAsync(It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);
                registration.Setup(r => r.DisposeAsync()).Returns(ValueTask.CompletedTask);
                return ValueTask.FromResult<IWebhookEventRegistration?>(registration.Object);
            });
        var replies = new List<string>();
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(store.Object);
            services.AddSingleton(roster.Object);
            services.AddSingleton(manager.Object);
            services.AddSingleton(deduplicator.Object);
            services.PostConfigure<HttpClientFactoryOptions>("GoodShepherd2.VerificationReply", options =>
                options.HttpMessageHandlerBuilderActions.Add(builder =>
                {
                    builder.PrimaryHandler.Dispose();
                    builder.PrimaryHandler = new RecordingReplyTransport(replies);
                }));
        }, new Dictionary<string, string?>
        {
            ["ThreeProducts:Line:T00:ChannelId"] = T00,
            ["ThreeProducts:Line:T00:ChannelSecret"] = ChannelSecret,
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-verification-access",
            [VerificationHosting.PlatformAccountKey] = platform.ToString("D"),
            [VerificationHosting.SigningKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        await host.InitializeAsync();
        var signer = host.Services.GetRequiredService<VerificationPostbackSigner>();
        var action = new SignedVerificationAction(current.Id, 2, VerificationItem.IdentityAndName, true, 0);
        string set = signer.Sign(action);
        string stale = signer.Sign(action with { ReviewVersion = 1 });

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var handler = Assert.Single(scope.ServiceProvider.GetServices<IChurchMessageHandler>().OfType<VerificationPostbackHandler>());
            Assert.False(handler.CanHandle(CreateEnvelope("2000000002", "other-channel", set)));
        }
        await SendAsync(host, "altered", set[..^45] + "0" + set[^44..]);
        manager.Verify(m => m.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        platformRow = new Entity("account", platform)
        {
            ["statecode"] = new OptionSetValue(1),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001)
        };
        await SendAsync(host, "inactive-platform", set);
        platformRow["statecode"] = new OptionSetValue(0);
        platformRow["new_istesttenant"] = new OptionSetValue(100000000);
        await SendAsync(host, "non-test-platform", set);
        platformRow["new_istesttenant"] = new OptionSetValue(100000001);
        platformRow.Id = Guid.NewGuid();
        await SendAsync(host, "wrong-platform", set);
        sdk.Verify(s => s.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        roster.Verify(r => r.IsOperatorAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        store.Verify(s => s.FindByIdAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(writes);
        platformRow = activePlatform;
        await SendAsync(host, "stale", stale);
        allowed = false;
        await SendAsync(host, "revoked", set);
        Assert.Empty(writes);
        Assert.Empty(replies);
        allowed = true;
        await SendAsync(host, "line-event-set", set);
        string clear = ReadFirstAction(Assert.Single(replies), "line-event-set");
        Assert.True(signer.TryVerify(clear, out var clearAction));
        Assert.Equal(action with { Verified = false, ItemRevision = 1 }, clearAction);
        await SendAsync(host, "line-event-set", set);
        Assert.Single(replies);
        await SendAsync(host, "line-event-clear", clear);
        Assert.Equal(2, replies.Count);
        Assert.True(signer.TryVerify(ReadFirstAction(replies[1], "line-event-clear"), out var nextAction));
        Assert.Equal(action with { ItemRevision = 2 }, nextAction);
        await SendAsync(host, "line-event-set", set);
        await SendAsync(host, "line-event-clear", clear);
        Assert.Equal(2, replies.Count);

        Assert.Collection(writes,
            applied =>
            {
                Assert.True(applied.Checklist.IdentityAndNameVerified);
                Assert.Equal("line-event-set", applied.Checklist.IdentityAudit?.EventId);
                Assert.Equal(OperatorLineId, applied.Checklist.IdentityAudit?.OperatorLineUserId);
            },
            cancelled =>
            {
                Assert.False(cancelled.Checklist.IdentityAndNameVerified);
                Assert.Equal("line-event-clear", cancelled.Checklist.IdentityAudit?.EventId);
                Assert.Equal(2, cancelled.Checklist.IdentityAudit?.Revision);
            });
        roster.Verify(r => r.IsOperatorAsync(contactId, It.IsAny<CancellationToken>()), Times.Exactly(4));
        sdk.Verify(s => s.Retrieve("account", platform, It.IsAny<ColumnSet>()), Times.Exactly(7));
        lease.Verify(l => l.Dispose(), Times.Exactly(7));
        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.Equal(0, queue.GetSnapshot().Workers);
        Assert.Throws<ObjectDisposedException>(() => signer.Sign(action));
    }

    /// <summary>送出單筆有 LINE HMAC 的合成 Webhook，等待原生 queue 處理完畢後才安排下一筆。</summary>
    private static async Task SendAsync(GoodShepherd2TestHost host, string eventId, string data)
    {
        var envelope = CreateEnvelope(T00, eventId, data);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { events = new[] { envelope.Event } });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/speechmessage") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Line-Signature",
            Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ChannelSecret), body)));
        using var response = await host.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            var snapshot = queue.GetSnapshot();
            if (snapshot.Retained == 0 && snapshot.Buffered == 0 && snapshot.Active == 0 &&
                snapshot.Handoffs == 0 && snapshot.Scopes == 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
        throw new TimeoutException("Verification webhook queue did not return to baseline.");
    }

    /// <summary>建立合成事件並立即處置 JSON 文件，dispatcher 只收到 detached 快照。</summary>
    private static WebhookEnvelope CreateEnvelope(string channel, string eventId, string data)
    {
        using var body = JsonSerializer.SerializeToDocument(new
        {
            webhookEventId = eventId,
            type = "postback",
            replyToken = "synthetic-" + eventId,
            source = new { type = "user", userId = OperatorLineId },
            postback = new { data }
        });
        return new WebhookEnvelope(channel, body.RootElement);
    }

    /// <summary>從實際發出的 JSON 讀第一個按鈕，並核對回覆 token 屬於這一筆事件。</summary>
    private static string ReadFirstAction(string payload, string eventId)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal("synthetic-" + eventId, root.GetProperty("replyToken").GetString());
        var message = Assert.Single(root.GetProperty("messages").EnumerateArray());
        Assert.Equal("flex", message.GetProperty("type").GetString());
        var buttons = message.GetProperty("contents").GetProperty("footer").GetProperty("contents");
        Assert.Equal(3, buttons.GetArrayLength());
        return buttons[0].GetProperty("action").GetProperty("data").GetString()!;
    }

    /// <summary>用 Host 專屬的假 HTTP handler 代替外部 LINE。只保留本案例的合成回覆至斷言完成，handler 由 HttpClientFactory 管理。</summary>
    private sealed class RecordingReplyTransport(List<string> replies) : HttpMessageHandler
    {
        /// <summary>收錄 LINE Reply 的實際請求，其他目的地或方法一律使測試失敗。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.line.me/v2/bot/message/reply", request.RequestUri?.AbsoluteUri);
            Assert.Equal("synthetic-verification-access", request.Headers.Authorization?.Parameter);
            replies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    /// <summary>建立合成開通案，同案更新保留正式識別與建卡版本，只更新 checklist 及資料列版本。</summary>
    private static TenantApplication CreateApplication(VerificationChecklist checklist, string version, Guid? id = null)
    {
        const string number = "GS-2026-0001";
        const string taxId = "12345678";
        const ApplicationStatus status = ApplicationStatus.UnderReview;
        return new TenantApplication(id ?? Guid.NewGuid(), Product, Guid.NewGuid(), number,
            "合成教會", null, null, taxId, null, "合成申請人", "0900000000", null, OperatorLineId,
            status, checklist, new ApplicationConsent("v1", DateTime.UnixEpoch),
            OpenGuard.Create(status, number, taxId, null), version, reviewVersion: 2);
    }
}
