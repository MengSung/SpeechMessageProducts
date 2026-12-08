/*
檔案整體說明
目的與定位：驗證 G2-1 LINE 回覆 owner 以原事件 token 單次 Reply，並提供三種伺服器端簽到動作。
主要功能與流程：用兩個合成 Channel 並行攔截未建立網路前的 HTTP 請求；檢查原 Channel 憑證、
原 token、固定主日／小組／禱告會 postback 及其文字。注入傳輸錯誤和呼叫前取消，檢查故障上送與零連線。
使用邊界與維護：測試個別擁有 credential、SocketsHttpHandler、Host lifetime 及合成 Reply token。
請求完成或失敗後即 Dispose transport；不連 LINE、不保存跨事件狀態、不執行推播或額度操作。
*/
using System.Collections.Concurrent;
using System.Text.Json;
using Line.Messaging;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>以合成 HTTP transport 驗證單次 Reply 與併行 Channel 隔離，不呼叫任何外部端點。</summary>
public sealed class CheckInLineReplySenderTests
{
    private static readonly string[] PromptLabels = ["主日出席", "小組出席", "禱告會出席"];
    private static readonly string[] PromptActions = ["action=attend-sunday", "action=attend-small-group", "action=attend-prayer"];
    /// <summary>宮格選項固定為三類；兩筆事件各用自己的憑證及原 token，傳輸故障原樣返回。</summary>
    [Fact]
    public async Task Reply_PromptHasThreeExplicitChoicesAndIsIsolatedPerChannel()
    {
        var sent = new ConcurrentQueue<(string? Authorization, string? Token, JsonElement Message)>();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var transport = LocalOnly();
        transport.ConnectCallback = async (context, ct) =>
        {
            var request = context.InitialRequestMessage!;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            sent.Enqueue((request.Headers.Authorization?.Parameter,
                json.RootElement.GetProperty("replyToken").GetString(), json.RootElement.GetProperty("messages")[0].Clone()));
            if (sent.Count == 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            throw new HttpRequestException("合成連線故障");
        };
        var sender = new CheckInLineReplySender(new Credentials(), new Lifetime(CancellationToken.None), transport);
        var first = sender.SendAsync(Envelope("1001", "reply-a"), new CheckInMember(Scope("church-a"), Guid.NewGuid(), Guid.NewGuid()),
            CheckInReply.Prompt, null, default).AsTask();
        var second = sender.SendAsync(Envelope("1002", "reply-b"), new CheckInMember(Scope("church-b"), Guid.NewGuid(), null),
            CheckInReply.Prompt, null, default).AsTask();

        await Assert.ThrowsAsync<HttpRequestException>(() => Task.WhenAll(first, second));
        Assert.Equal(2, sent.Count);
        foreach (var request in sent)
        {
            var expected = request.Authorization switch
            {
                "synthetic-1001" => "reply-a",
                "synthetic-1002" => "reply-b",
                _ => throw new Xunit.Sdk.XunitException("頻道憑證混用。")
            };
            Assert.Equal(expected, request.Token);
            Assert.Equal("請選擇聚會", request.Message.GetProperty("text").GetString());
            var items = request.Message.GetProperty("quickReply").GetProperty("items");
            Assert.Equal(3, items.GetArrayLength());
            Assert.Equal(PromptLabels,
                items.EnumerateArray().Select(item => item.GetProperty("action").GetProperty("label").GetString()));
            Assert.Equal(PromptActions,
                items.EnumerateArray().Select(item => item.GetProperty("action").GetProperty("data").GetString()));
        }
    }

    /// <summary>缺頻道憑證或 Host 已停止時在建網前拒絕 Reply，未知輸入不會建立外部傳輸工作。</summary>
    [Fact]
    public async Task Reply_MissingCredentialAndCancellationNeverConnect()
    {
        using var transport = LocalOnly();
        var connections = 0;
        transport.ConnectCallback = (_, _) =>
        {
            Interlocked.Increment(ref connections);
            throw new InvalidOperationException("不應建立連線");
        };
        var credentials = new Credentials();
        using var stopped = new CancellationTokenSource();
        var sender = new CheckInLineReplySender(credentials, new Lifetime(stopped.Token), transport);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendAsync(Envelope("1999", "missing"),
            new CheckInMember(Scope("church"), Guid.NewGuid(), null), CheckInReply.Recorded, null, default).AsTask());
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(Envelope("1001", "stopped"),
            new CheckInMember(Scope("church"), Guid.NewGuid(), null), CheckInReply.Recorded, null, default).AsTask());
        Assert.Equal(0, connections);
        Assert.Equal(1, credentials.Lookups);
    }

    /// <summary>已確認出席可附加有界經文，而其他 Reply 類別不可誤帶經文。</summary>
    [Fact]
    public async Task Reply_AttendanceIncludesValidatedVerse()
    {
        using var transport = LocalOnly();
        string? body = null;
        transport.ConnectCallback = async (context, ct) =>
        {
            var request = context.InitialRequestMessage!;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            body = json.RootElement.GetProperty("messages")[0].GetProperty("text").GetString();
            throw new HttpRequestException("合成傳輸故障");
        };
        var sender = new CheckInLineReplySender(new Credentials(), new Lifetime(CancellationToken.None), transport);
        var verse = new CheckInVerseReply(Guid.NewGuid(), "詩篇 23:1", "耶和華是我的牧者，我必不致缺乏。 ");

        await Assert.ThrowsAsync<HttpRequestException>(() => sender.SendAsync(Envelope("1001", "reply-verse"),
            new CheckInMember(Scope("church"), Guid.NewGuid(), null), CheckInReply.Recorded, verse, default).AsTask());

        Assert.True(body?.Contains("本週出席已記錄。", StringComparison.Ordinal));
        Assert.True(body?.Contains(verse.Text, StringComparison.Ordinal));
        Assert.True(body?.Contains(verse.Reference, StringComparison.Ordinal));
    }

    /// <summary>LINE 傳輸接點只在兩個授權 service 與 credential source 都有時註冊。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Composition_EnablesHandlerOnlyWithAuthorityWriterAndReplyOwner(
        bool hasAuthority, bool hasReply, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (hasAuthority)
        {
            builder.Services.AddScoped<ICheckInEventAuthority>(_ => throw new InvalidOperationException());
            builder.Services.AddScoped<IAttendanceWriter>(_ => throw new InvalidOperationException());
            builder.Services.AddSingleton<IChurchClock>(_ => throw new InvalidOperationException());
        }
        if (hasReply)
            builder.Services.AddSingleton<IChannelCredentialSource, Credentials>();

        LaneBComposition.AddLaneB(builder);
        Assert.Equal(expected, builder.Services.Any(item => item.ServiceType == typeof(IChurchMessageHandler) &&
            item.ImplementationType == typeof(CheckInHandler)));
        Assert.Equal(expected, builder.Services.Any(item => item.ServiceType == typeof(ICheckInReplySender)));
    }

    /// <summary>每次請求建立新 event snapshot；scope 不參與客戶端授權或 Channel 導流。</summary>
    private static WebhookEnvelope Envelope(string channel, string token)
    {
        using var doc = JsonDocument.Parse($$"""{"webhookEventId":"{{token}}","type":"postback","replyToken":"{{token}}"}""");
        return new WebhookEnvelope(channel, doc.RootElement);
    }

    /// <summary>只供斷言範圍物件非空，sender 不讀 Contact 或教會識別。</summary>
    private static SpeechMessageProducts.GoodShepherd.Core.CheckIn.AttendanceScope Scope(string church) =>
        new(Guid.NewGuid(), Guid.NewGuid());

    /// <summary>絕不連網的 owner，ConnectCallback 截取 request 後只注入故障或停止。</summary>
    private static SocketsHttpHandler LocalOnly() =>
        new() { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };

    /// <summary>當次 Reply 使用的合成 Channel token。</summary>
    private sealed class Credentials : IChannelCredentialSource
    {
        private int lookups;
        /// <summary>確認只有原事件查詢它的 Channel 一次。</summary>
        internal int Lookups => Volatile.Read(ref lookups);
        /// <summary>只提供兩個明確測試 Channel 的互不相同憑證。</summary>
        public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
        {
            Interlocked.Increment(ref lookups);
            credential = channelKey is "1001" or "1002" ? new LineChannelCredential("synthetic-" + channelKey) : null;
            return credential is not null;
        }
    }

    /// <summary>借用每個測試自己的停止訊號，sender 不擁有 Host lifetime。</summary>
    private sealed class Lifetime(CancellationToken stopping) : IHostApplicationLifetime
    {
        /// <summary>測試不需要 Host startup 階段。</summary>
        public CancellationToken ApplicationStarted => CancellationToken.None;
        /// <summary>使用案例可控的停止訊號。</summary>
        public CancellationToken ApplicationStopping => stopping;
        /// <summary>測試不需要 Host stopped 階段。</summary>
        public CancellationToken ApplicationStopped => CancellationToken.None;
        /// <summary>不建立背景 Host。</summary>
        public void StopApplication() => throw new NotSupportedException();
    }
}
