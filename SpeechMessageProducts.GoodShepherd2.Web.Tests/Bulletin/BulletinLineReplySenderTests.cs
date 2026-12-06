/*
檔案整體說明
目的與定位：驗證 G1-9 佈告傳輸使用既有 LINE SDK，頻道認證與 reply token 各自屬於當次事件。
主要功能與流程：以兩筆合成請求並行，在 SocketsHttpHandler 連線前截取 SDK 準備的 HTTP，檢查固定 Reply
端點、正確認證及原事件回覆憑據，隨即注入傳輸故障。另驗缺憑證及呼叫前取消零傳輸。
使用邊界與維護：測試 owner 獨占 transport、合成憑證與並行屏障。沒有網路或真實憑證，兩個請求均等待
返回及釋放租約後才釋放 handler。這是 SDK 請求形狀與故障路徑證據，供應商回覆需另行驗收。
*/
using System.Collections.Concurrent;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>用有界合成傳輸驗證 Reply 錯誤與 A、B 事件隔離。</summary>
public sealed class BulletinLineReplySenderTests
{
    /// <summary>共用傳輸的兩個在途事件各帶自己的頻道與 reply token，錯誤原樣向上交付，不改走 Push。</summary>
    [Fact]
    public async Task ParallelReplies_UseOnlyOriginalChannelAndReplyToken()
    {
        var received = new ConcurrentQueue<(string Endpoint, string? Authorization, string? ReplyToken, int Messages)>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var transport = LocalOnly();
        transport.ConnectCallback = async (context, cancellationToken) =>
        {
            var http = context.InitialRequestMessage;
            using var json = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(cancellationToken));
            received.Enqueue((http.RequestUri!.AbsoluteUri, http.Headers.Authorization?.Parameter,
                json.RootElement.GetProperty("replyToken").GetString(), json.RootElement.GetProperty("messages").GetArrayLength()));
            if (received.Count == 2)
                ready.TrySetResult();

            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            throw new HttpRequestException("合成連線故障");
        };
        var credentialSource = new Credentials();
        using var lifetime = new CancellationTokenSource();
        var sender = new BulletinLineReplySender(credentialSource, new Lifetime(lifetime.Token), transport);
        var first = sender.ReplyAsync("1001", "reply-a", Message(), default).AsTask();
        var second = sender.ReplyAsync("1002", "reply-b", Message(), default).AsTask();
        await Assert.ThrowsAsync<HttpRequestException>(() => Task.WhenAll(first, second));

        Assert.True(first.IsFaulted);
        Assert.True(second.IsFaulted);
        Assert.Equal(2, received.Count);
        Assert.Contains(("https://api.line.me/v2/bot/message/reply", "synthetic-1001", "reply-a", 1), received);
        Assert.Contains(("https://api.line.me/v2/bot/message/reply", "synthetic-1002", "reply-b", 1), received);
    }

    /// <summary>未知 Channel 或排空後拒絕新傳輸；合成連線回呼不得被觸發。</summary>
    [Fact]
    public async Task MissingCredentialsAndStopping_DoNotConnect()
    {
        using var transport = LocalOnly();
        transport.ConnectCallback = (_, _) => throw new InvalidOperationException("不應觸發連線");
        using var stopping = new CancellationTokenSource();
        var credentials = new Credentials();
        var sender = new BulletinLineReplySender(credentials, new Lifetime(stopping.Token), transport);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.ReplyAsync("1999", "reply", Message(), default).AsTask());
        Assert.Contains("憑證", error.Message, StringComparison.Ordinal);
        stopping.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.ReplyAsync("1001", "reply", Message(), default).AsTask());
        Assert.Equal(1, credentials.Lookups);
    }

    /// <summary>組合根只有在讀取來源及頻道目錄都已註冊時才為佈告啟用 Reply 路徑。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Composition_RequiresReaderAndCredentialSource(bool hasReader, bool hasCredentials)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        using var configuration = builder.Configuration;
        configuration.Sources.Clear();
        if (hasReader)
            builder.Services.AddScoped<IBulletinReplyReader, NoMemberReader>();
        if (hasCredentials)
            builder.Services.AddSingleton<IChannelCredentialSource, Credentials>();

        LaneBComposition.AddLaneB(builder);
        Assert.Equal(hasReader && hasCredentials, builder.Services.Any(s =>
            s.ServiceType == typeof(IChurchMessageHandler) && s.ImplementationType == typeof(BulletinReplyHandler)));
        Assert.Equal(hasReader && hasCredentials, builder.Services.Any(s =>
            s.IsKeyedService && Equals(s.ServiceKey, BulletinLineReplySender.TransportKey)));
    }

    /// <summary>只用於驗證組合條件，不擁有任何資源且不返回會友。</summary>
    private sealed class NoMemberReader : IBulletinReplyReader
    {
        /// <summary>此替身沒有可提供的資料或外部讀取。</summary>
        public ValueTask<BulletinReplySnapshot?> ReadAsync(string channelKey, string subject, CancellationToken cancellationToken) =>
            ValueTask.FromResult<BulletinReplySnapshot?>(null);
    }

    /// <summary>測試一律攔截連線，測試擁有者在請求返回後才釋放傳輸。</summary>
    private static SocketsHttpHandler LocalOnly() =>
        new() { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };

    /// <summary>每次獨立建立一則 SDK Flex 訊息，避免可變容器跨事件共用。</summary>
    private static FlexMessage Message() => new("教會消息") { Contents = new CarouselContainer() };

    /// <summary>合成憑證來源，只接受兩個虛構頻道，無背景工作或資料連線。</summary>
    private sealed class Credentials : IChannelCredentialSource
    {
        private int lookups;

        /// <summary>本案合成來源查詢總數。</summary>
        internal int Lookups => Volatile.Read(ref lookups);

        /// <summary>回該頻道獨立合成憑證，未知頻道回空。</summary>
        public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
        {
            Interlocked.Increment(ref lookups);
            credential = channelKey is "1001" or "1002" ? new LineChannelCredential("synthetic-" + channelKey) : null;
            return credential is not null;
        }
    }

    /// <summary>只借用測試停止權杖，權杖擁有者由各案自行釋放。</summary>
    private sealed class Lifetime(CancellationToken stopping) : IHostApplicationLifetime
    {
        /// <summary>合成傳送不依賴 Host 啟動事件。</summary>
        public CancellationToken ApplicationStarted => CancellationToken.None;

        /// <summary>本案控制的停止訊號。</summary>
        public CancellationToken ApplicationStopping => stopping;

        /// <summary>合成傳送不依賴 Host 已停止事件。</summary>
        public CancellationToken ApplicationStopped => CancellationToken.None;

        /// <summary>本替身沒有可停止的 Host。</summary>
        public void StopApplication() => throw new NotSupportedException();
    }
}
