/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 開通訊息的教會 QR、邀請碼與範圍。
 * 主要流程：以合成教會及媒體識別建立 LINE 候選，檢查圖片、純文字及沒有快回動作。
 * 使用邊界與維護：測試借用離線合成 URL 與邀請碼，不讀秘密、不發送 LINE、不保存跨測試資料。
 * 失敗驗證：注入其他教會／Channel、非 HTTPS 與帶敏感欄位的媒體位置，以及不符合八碼形狀的輸入，禁止組裝外送候選。
 */
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護邀請訊息的內容契約與教會配發界線。</summary>
public sealed class AdminInviteMessageBuilderTests
{
    private const string Channel = "2000000001";
    private const string Code = "ACDE2345";
    private static readonly Uri Original = new("https://qr.example.invalid/church/test.png");
    private static readonly Uri Preview = new("https://qr.example.invalid/church/preview.jpg");

    /// <summary>只有 QR 媒體與純文字邀請碼，沒有加好友網址、按鈕或快回。</summary>
    [Fact]
    public void Build_ShowsQrAndCodeWithNoLinkAction()
    {
        Guid church = Guid.NewGuid();
        var qr = new AdminInviteQr(church, Channel, Original, Preview);

        var messages = AdminInviteMessageBuilder.Build(church, Channel, qr, Code);

        Assert.Collection(messages, item =>
        {
            var image = Assert.IsType<ImageMessage>(item);
            Assert.Equal(Original.AbsoluteUri, image.OriginalContentUrl);
            Assert.Equal(Preview.AbsoluteUri, image.PreviewImageUrl);
            Assert.Null(image.QuickReply);
        }, item =>
        {
            var text = Assert.IsType<TextMessage>(item);
            Assert.Contains(Code, text.Text, StringComparison.Ordinal);
            Assert.Contains("已加入", text.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("://", text.Text, StringComparison.Ordinal);
            Assert.Null(text.QuickReply);
        });
    }

    /// <summary>圖檔同時屬於同一教會與同一 Channel 才可組裝，任一範圍不符均拒絕。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Build_QrScopeMismatch_Rejects(bool wrongChurch, bool wrongChannel)
    {
        Guid church = Guid.NewGuid();
        var qr = new AdminInviteQr(wrongChurch ? Guid.NewGuid() : church,
            wrongChannel ? "2000000002" : Channel, Original, Preview);

        Assert.Throws<ArgumentException>(() => AdminInviteMessageBuilder.Build(church, Channel, qr, Code));
    }

    /// <summary>需要可公開讀取的有界 HTTPS 媒體位置，傳入認證資訊、查詢或片段一律拒絕。</summary>
    [Theory]
    [InlineData("http://qr.example.invalid/test.png")]
    [InlineData("https://user@qr.example.invalid/test.png")]
    [InlineData("https://qr.example.invalid/test.png?token=synthetic")]
    [InlineData("https://qr.example.invalid/test.png#private")]
    [InlineData("test.png")]
    public void Build_UnsafeMediaReference_Rejects(string location)
    {
        Guid church = Guid.NewGuid();
        var uri = new Uri(location, UriKind.RelativeOrAbsolute);
        Assert.Throws<ArgumentException>(() => AdminInviteMessageBuilder.Build(church, Channel,
            new AdminInviteQr(church, Channel, uri, Preview), Code));
        Assert.Throws<ArgumentException>(() => AdminInviteMessageBuilder.Build(church, Channel,
            new AdminInviteQr(church, Channel, Original, uri), Code));
    }

    /// <summary>拒絕過長、過短、含控制字元與非 ASCII 識別字元的邀請碼。</summary>
    [Theory]
    [InlineData("ACDE234")]
    [InlineData("ACDE23456")]
    [InlineData("ACDE234\n")]
    [InlineData("ＡCDE2345")]
    public void Build_InvalidCodeShape_Rejects(string code)
    {
        Guid church = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => AdminInviteMessageBuilder.Build(church, Channel,
            new AdminInviteQr(church, Channel, Original, Preview), code));
    }
}
