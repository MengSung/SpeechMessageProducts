/*
檔案整體說明
目的與定位：離線演練 G1-9 佈告 webhook，驗收從 HTTP 入站簽章、佇列交接到原 Reply。
主要功能與流程：真實 Kestrel Host 透過 F3 解析合成密文及驗證原始 HMAC。合成去重資料層接受
第一個事件，重送回已提交。正式佇列與教會 dispatcher 執行實際佈告 handler，用當案的公告快照
和傳送替身確認同輪 token、單次 Reply、公告內容、G1 週曆提示、核定本人 F9 與三項未提供資料提示。另注入錯綁定及來源故障驗證零 Reply 與零推播。錯簽章先停止，沒有去重或公告讀取。
使用邊界與維護：資料、密文及金鑰限單一案例，不載入 User Secrets 或連接 D365、LINE、SQL。
每案的 fixture 唯一擁有 loopback Host 和佇列，使用有界等待取得回覆後 Stop 及 Dispose，
核對 listener、佇列與目錄租約均排空。HTTP request 及 response 各由自己的呼叫端確定釋放。
本案只驗 HTTP 到 Reply 的接線，正式 T01 公告發布及 D365 讀回另依實機清冊。
*/
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core.Gateway;
using LineMessagingProcessor.Core.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>透過正式 HTTP、F3、佇列及教會 dispatcher 驗證 G1-9 Reply 契約。</summary>
[Collection("F2Host")]
public sealed class BulletinWebhookIntegrationTests
{
    private const string Channel = "2012804957";
    private const string Subject = "U0123456789abcdef0123456789abcdef";
    private const string EventId = "synthetic-g19-bulletin-01";
    private const string ReplyToken = "synthetic-original-reply";
    private const string Secret = "synthetic-g19-channel-secret";
    private const string Title = "本教會已發布的合成公告";

    /// <summary>
    /// 無效簽章在交接前拒絕。有效且重送的同一事件經真實佇列只回一次，停止後所有資源排空。
    /// 核定過渡快照驗證三張卡、本人審核摘要、成功零筆與三項暫缺文案。
    /// 模擬錯綁定或權威來源故障後，原事件仍依既有 HTTP／去重契約進佇列，無資料送出。
    /// </summary>
    [Theory]
    [InlineData("own-registration")]
    [InlineData("empty-registration")]
    [InlineData("wrong-binding")]
    [InlineData("authority-failure")]
    public async Task BulletinWebhook_ValidSignature_DispatchesOriginalReplyOnce(string scenario)
    {
        var organization = Guid.NewGuid();
        var key = RandomNumberGenerator.GetBytes(64);
        ChannelDirectoryRecord row;
        string encodedKey;
        try
        {
            encodedKey = Convert.ToBase64String(key);
            row = new ChannelDirectoryRecord(Guid.NewGuid(), "GoodShepherd2", Channel, DirectoryChannelStatus.Operating,
                "1", new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
                ChannelTokenProtector.Protect("synthetic-g19-access-token", key), ChannelTokenProtector.Protect(Secret, key));
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        var source = new Mock<IChannelDirectorySource>(MockBehavior.Strict);
        var lease = new Mock<IChannelDirectorySourceLease>(MockBehavior.Strict);
        source.SetupGet(value => value.OrganizationId).Returns(organization);
        source.SetupGet(value => value.Product).Returns("GoodShepherd2");
        source.Setup(value => value.OpenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(lease.Object);
        var metadata = new ChannelDirectoryRecord(row.Id, row.Product, row.ChannelKey, row.Status, row.Revision, row.ModifiedOn);
        lease.Setup(value => value.ReadAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((bool includeCredentials, CancellationToken _) =>
                (IReadOnlyList<ChannelDirectoryRecord>)[includeCredentials ? row : metadata]);
        lease.Setup(value => value.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var claim = new Mock<IWebhookEventRegistration>(MockBehavior.Strict);
        claim.Setup(value => value.CommitAsync(It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);
        claim.Setup(value => value.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var dedup = new Mock<IWebhookEventDeduplicator>(MockBehavior.Strict);
        var claims = 0;
        dedup.Setup(value => value.TryRegisterAsync(
                It.Is<WebhookEnvelope>(envelope => envelope.ChannelId == Channel && envelope.WebhookEventId == EventId),
                It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromResult<IWebhookEventRegistration?>(
                Interlocked.Increment(ref claims) == 1 ? claim.Object : null));

        var viewer = new BulletinViewer(Guid.NewGuid(), Guid.NewGuid(), false, false, null);
        var now = new DateTimeOffset(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
        var ownNotice = new MyNoticeRow(Guid.NewGuid(), viewer.ChurchId, viewer.ContactId,
            MyNoticeKind.ApprovalResult, "本人會友註冊已核准", now);
        var snapshot = new BulletinReplySnapshot(Channel, Subject, viewer, now, null,
            [new(Guid.NewGuid(), viewer.ChurchId, Title, BulletinStatus.Published, BulletinAudience.Everyone, null, now, null)],
            [], scenario == "empty-registration" ? [] : [ownNotice], RegistrationOnlyNotices: true);
        if (scenario == "wrong-binding")
            snapshot = snapshot with { Subject = "U" + new string('b', 32) };
        var reader = new SnapshotSource(snapshot, scenario == "authority-failure");
        var expectsReply = scenario is "own-registration" or "empty-registration";
        var sender = new ReplyCapture();

        await using var host = new GoodShepherd2TestHost(services =>
        {
            // 完整 F3 Host 由正式 F5 擁有者註冊 Gateway，移除 fixture 預設發送替身以免重複註冊。
            services.RemoveAll<ILinePushGateway>();
            services.AddSingleton(source.Object);
            services.AddSingleton(dedup.Object);
            services.AddSingleton<IBulletinReplyReader>(reader);
            services.AddSingleton<IBulletinReplySender>(sender);
        }, new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization.ToString("D"),
            ["LineChannels:TokenKey"] = encodedKey
        });
        await host.InitializeAsync();

        using (var invalid = await SendAsync(host, "different-synthetic-secret"))
            Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        dedup.VerifyNoOtherCalls();
        Assert.Equal(0, reader.Reads);
        Assert.Equal(0, sender.Replies);

        using var valid = await SendAsync(host, Secret);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        await reader.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (expectsReply)
        {
            var message = await sender.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var carousel = Assert.IsType<CarouselContainer>(message.Contents);
            Assert.Equal(3, carousel.Contents.Count);
            Assert.Contains(Title, Assert.IsType<BoxComponent>(carousel.Contents[0].Body)
                .Contents.OfType<TextComponent>().Select(text => text.Text));
            Assert.Collection(Assert.IsType<BoxComponent>(carousel.Contents[1].Body).Contents.OfType<TextComponent>(),
                text => Assert.Equal("本週行事曆", text.Text),
                text => Assert.Equal("本週行事曆資料尚未提供", text.Text));
            var noticeText = scenario == "empty-registration" ? "目前沒有通知" : ownNotice.Title;
            Assert.Collection(Assert.IsType<BoxComponent>(carousel.Contents[2].Body).Contents.OfType<TextComponent>(),
                text => Assert.Equal("我的通知", text.Text),
                text => Assert.Equal(noticeText, text.Text),
                text => Assert.Equal("報名繳費、服事回覆、請假簽核資料尚未提供", text.Text));
        }
        using var replay = await SendAsync(host, Secret);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        var queue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        Assert.Equal(0, host.Meters.GetSnapshot().PushBatchesInflight);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        var stopped = queue.GetSnapshot();
        Assert.Equal((0, 0, 0, 0, 0, 0), (stopped.Retained, stopped.Buffered, stopped.Active,
            stopped.Handoffs, stopped.Scopes, stopped.Workers));
        Assert.Equal(0, host.ActiveLeases);
        Assert.Equal(0, host.LeaseAcquires);
        var acquired = source.Invocations.Count(call => call.Method.Name == nameof(IChannelDirectorySource.OpenAsync));
        Assert.True(acquired > 0);
        lease.Verify(value => value.DisposeAsync(), Times.Exactly(acquired));
        dedup.Verify(value => value.TryRegisterAsync(It.IsAny<WebhookEnvelope>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        claim.Verify(value => value.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        claim.Verify(value => value.DisposeAsync(), Times.Once);
        Assert.Equal(1, reader.Reads);
        Assert.Equal(expectsReply ? 1 : 0, sender.Replies);
    }

    /// <summary>同一個案例的公告快照來源，由 Host 借用，計數供 HTTP 與佇列停止後斷言。</summary>
    private sealed class SnapshotSource(BulletinReplySnapshot snapshot, bool fails) : IBulletinReplyReader
    {
        private int reads;

        /// <summary>案例截至當下已查詢的次數，跨佇列背景工作安全讀取。</summary>
        internal int Reads => Volatile.Read(ref reads);

        /// <summary>第一次權威查詢已執行，供拒絕案例等候佇列消費。</summary>
        internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>只接受同一驗簽事件，交付測試快照或注入固定權威來源故障。</summary>
        public ValueTask<BulletinReplySnapshot?> ReadAsync(string channelKey, string subject, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref reads);
            Assert.Equal(Channel, channelKey);
            Assert.Equal(Subject, subject);
            Completed.TrySetResult();
            if (fails)
                throw new InvalidOperationException("模擬原案權威來源不可用。");
            return ValueTask.FromResult<BulletinReplySnapshot?>(snapshot);
        }
    }

    /// <summary>由單案擁有的 Reply 替身，無 HTTP client、外部傳輸、計時器或共用狀態。</summary>
    private sealed class ReplyCapture : IBulletinReplySender
    {
        private int replies;

        /// <summary>案例截至當下已發送的次數，重送不可遺留第二筆。</summary>
        internal int Replies => Volatile.Read(ref replies);

        /// <summary>保存第一筆純合成訊息供測試限時取用，未填入時交測試逾時與 Host 排空。</summary>
        internal TaskCompletionSource<FlexMessage> Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>核對原 Channel 與事件 token，忽略供應商傳輸並交付本案的結果。</summary>
        public ValueTask ReplyAsync(string channelKey, string replyToken, FlexMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref replies);
            Assert.Equal(Channel, channelKey);
            Assert.Equal(ReplyToken, replyToken);
            Completed.SetResult(message);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>獨立簽署合成本機請求。HTTP request 由此方法擁有，回應由呼叫端釋放。</summary>
    private static async Task<HttpResponseMessage> SendAsync(GoodShepherd2TestHost host, string signatureSecret)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            events = new[]
            {
                new { webhookEventId = EventId, type = "postback", replyToken = ReplyToken,
                    source = new { type = "user", userId = Subject }, postback = new { data = "action=bulletin" } }
            }
        });
        var secret = Encoding.UTF8.GetBytes(signatureSecret);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/" + Channel)
            {
                Content = new ByteArrayContent(body)
            };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-Line-Signature", Convert.ToBase64String(HMACSHA256.HashData(secret, body)));
            return await host.SendAsync(request);
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }
}
