/*
檔案整體說明
目的與定位：驗證 G1-9 宮格及桌機佈告欄經教會 dispatcher 只走當次 Reply。
主要功能與流程：交付合成 Webhook、會友範圍及資料快照，核對三張 Flex 的教會與本人內容。
錯 Channel 回執、群組事件、非精確命令及重複欄位都驗證零回覆。
使用邊界與維護：各案例擁有自己的合成依賴及事件文件，完整等待 dispatcher 後才釋放。
沒有真實 LINE、D365、額度帳或背景資源。
*/
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>鎖定 Reply 唯一路徑及錯範圍時的零發送行為。</summary>
public sealed class BulletinReplyHandlerTests
{
    private const string Channel = "2012804957";
    private const string Subject = "U0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    /// <summary>宮格事件只對原 token 回一則三卡 Flex，且不交任何推播或額度依賴。</summary>
    [Fact]
    public Task Bulletin_UsesReply_NoQuotaCharge() =>
        RepliesOnceAsync("postback", """{"data":"action=bulletin"}""");

    /// <summary>兩個桌機精確關鍵字沿用同一份伺服器查詢與 Reply。</summary>
    [Theory]
    [InlineData("選單")]
    [InlineData("佈告欄")]
    public Task DesktopKeyword_OpensBulletin(string keyword) =>
        RepliesOnceAsync("message", JsonSerializer.Serialize(new { type = "text", text = keyword }));

    /// <summary>錯範圍、非精確命令與模糊資料不會叫用 Reply 依賴。</summary>
    [Theory]
    [InlineData("postback", """{"data":"action=bulletin&church=g999"}""", "user", false)]
    [InlineData("postback", """{"data":"action=bulletin","data":"action=bulletin"}""", "user", false)]
    [InlineData("message", """{"type":"text","text":"佈告欄設定"}""", "user", false)]
    [InlineData("message", """{"type":"text","text":"佈告欄"}""", "group", false)]
    [InlineData("message", """{"type":"text","text":"選單"}""", "user", true)]
    public async Task OutOfScope_DoesNotReply(string type, string detail, string sourceType, bool mismatchedReceipt)
    {
        var reader = new Reader(mismatchedReceipt ? Snapshot() with { ChannelKey = "999" } : null);
        var sender = new Sender();

        await new BulletinReplyHandler(reader, sender).HandleAsync(Envelope(type, detail, sourceType), default);
        Assert.Equal(0, sender.Count);
        Assert.Equal(mismatchedReceipt ? 1 : 0, reader.Count);
    }

    /// <summary>合成核定過渡來源。驗三類未提供的固定文案與查詢成功零筆的空狀態。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApprovedTransition_ReportsUnavailableSourcesAndOnlyActualEmpty(bool empty)
    {
        var view = Snapshot();
        var own = new MyNoticeRow(Guid.NewGuid(), view.Viewer.ChurchId, view.Viewer.ContactId,
            MyNoticeKind.ApprovalResult, "本人的會友審核", Now);
        var reader = new Reader(view with { Notices = empty ? [] : [own], RegistrationOnlyNotices = true });
        var sender = new Sender(message =>
        {
            var carousel = Assert.IsType<CarouselContainer>(message.Contents);
            Assert.Equal(3, carousel.Contents.Count);
            var texts = Assert.IsType<BoxComponent>(carousel.Contents[2].Body).Contents
                .OfType<TextComponent>().Select(part => part.Text).ToArray();
            Assert.Contains("報名繳費、服事回覆、請假簽核資料尚未提供", texts);
            Assert.Contains(empty ? "目前沒有通知" : own.Title, texts);
            if (!empty)
                Assert.DoesNotContain("目前沒有通知", texts);
        });
        await new BulletinReplyHandler(reader, sender).HandleAsync(
            Envelope("postback", """{"data":"action=bulletin"}""", "user"), default);
        Assert.Equal(1, sender.Count);
    }

    /// <summary>經正式 dispatcher 使用當次資料，核對摘要、行事曆及本人通知各出現一次。</summary>
    private static async Task RepliesOnceAsync(string type, string detail)
    {
        var reader = new Reader(Snapshot());
        var sender = new Sender(message =>
        {
            var carousel = Assert.IsType<CarouselContainer>(message.Contents);
            Assert.Equal(3, carousel.Contents.Count);
            var text = carousel.Contents.Select(bubble => Assert.IsType<BoxComponent>(bubble.Body)
                .Contents.OfType<TextComponent>().Select(part => part.Text).ToArray()).ToArray();
            Assert.Contains("本教會公告", text[0]);
            Assert.Contains("主日聚會", text[1]);
            Assert.Contains("我的服事", text[2]);
            Assert.DoesNotContain("他人事項", text[2]);
            Assert.DoesNotContain("他教會活動", text[1]);
        });
        var dispatcher = new ChurchMessageDispatcher([new BulletinReplyHandler(reader, sender)], []);
        await dispatcher.HandleAsync(Envelope(type, detail, "user"), default);
        Assert.Equal(1, reader.Count);
        Assert.Equal(1, sender.Count);
    }

    /// <summary>同次合成快照含其他會友及教會資料，驗證回覆會再次限定範圍。</summary>
    private static BulletinReplySnapshot Snapshot()
    {
        var viewer = new BulletinViewer(Guid.NewGuid(), Guid.NewGuid(), false, false, null);
        return new(Channel, Subject, viewer, Now, "2012804957-testApp",
            [new(Guid.NewGuid(), viewer.ChurchId, "本教會公告", BulletinStatus.Published, BulletinAudience.Everyone, null, Now, null)],
            [new(Guid.NewGuid(), viewer.ChurchId, "主日聚會", Now),
                new(Guid.NewGuid(), Guid.NewGuid(), "他教會活動", Now)],
            [new(Guid.NewGuid(), viewer.ChurchId, viewer.ContactId, MyNoticeKind.ServiceResponse, "我的服事", Now),
                new(Guid.NewGuid(), viewer.ChurchId, Guid.NewGuid(), MyNoticeKind.ServiceResponse, "他人事項", Now)]);
    }

    /// <summary>合成單筆已驗簽形狀，JSON 原文件由本方法釋放。</summary>
    private static WebhookEnvelope Envelope(string type, string detail, string sourceType)
    {
        using var document = JsonDocument.Parse(
            $$"""{"webhookEventId":"bulletin-01","type":"{{type}}","replyToken":"test-reply","source":{"type":"{{sourceType}}","userId":"{{Subject}}"},"{{type}}":{{detail}}}""");
        return new WebhookEnvelope(Channel, document.RootElement);
    }

    /// <summary>單一測試的純值讀取替身，沒有連線或可釋放資源。</summary>
    private sealed class Reader(BulletinReplySnapshot? value) : IBulletinReplyReader
    {
        /// <summary>本案查詢次數。</summary>
        internal int Count { get; private set; }

        /// <summary>回覆同一測試的合成快照，驗證只採用原事件的頻道及主體。</summary>
        public ValueTask<BulletinReplySnapshot?> ReadAsync(string channelKey, string subject, CancellationToken cancellationToken)
        {
            Assert.Equal(Channel, channelKey);
            Assert.Equal(Subject, subject);
            cancellationToken.ThrowIfCancellationRequested();
            Count++;
            return ValueTask.FromResult(value);
        }
    }

    /// <summary>單一測試的 Reply 替身，只在同步斷言期間使用回覆，不保存憑證或訊息。</summary>
    private sealed class Sender(Action<FlexMessage>? inspect = null) : IBulletinReplySender
    {
        /// <summary>本案傳送次數。</summary>
        internal int Count { get; private set; }

        /// <summary>核對當次原事件和訊息，沒有 HTTP 或佇列資源。</summary>
        public ValueTask ReplyAsync(string channelKey, string replyToken, FlexMessage message, CancellationToken cancellationToken)
        {
            Assert.Equal(Channel, channelKey);
            Assert.Equal("test-reply", replyToken);
            cancellationToken.ThrowIfCancellationRequested();
            Count++;
            Assert.NotNull(inspect);
            inspect(message);
            return ValueTask.CompletedTask;
        }
    }}
