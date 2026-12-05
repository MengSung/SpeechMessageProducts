/*
檔案整體說明

目的與定位：驗證 Church QR profile 的 Host 部署設定只允許固定 LINE 官方加好友 URL，且依精確
Channel key 產生當次 Church profile。測試只使用純 Options 與記憶體字典，不建 Web Host 或外部連線。

主要功能與流程：注入兩個合成 Channel URL，驗證各自 profile 不交叉；未設定 Channel 時回 null；
注入 HTTP、任意外部 host、query、fragment、userinfo 及非法 path，確認啟動驗證 fail closed。空 map
代表 QR 功能封閉停用，不推算 URL。

保護契約與故障注入：每案斷言設定格式與回傳 ChurchId／ChannelKey／URL；假造錯誤 URL 只能令設定
驗證失敗，不能交給 renderer。測試依賴均為不可變合成資料，不保留 request、stream、provider task
或共享快取，無外部資源需清理。離線 URL 格式檢查不代表該 LINE 帳號存在或實機 QR 可掃。

使用邊界與維護：URL 由部署設定提供並只允許 line.me／lin.ee 官方 HTTPS host；ChurchId 必須來自
已驗 LIFF actor，provider 不從 query 取得租戶。新增 host 或 path 形狀前須取得計畫依據並新增拒絕測試。
*/
using System;
using System.Collections.Generic;
using Microsoft.Extensions.Options;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>驗證 Church QR URL 的部署邊界及每個 Channel profile 的分區行為。</summary>
public sealed class ChurchQrProfileOptionsTests
{
    private const string FirstChannel = "2012804957";
    private const string SecondChannel = "2012804966";
    private const string FirstUrl = "https://line.me/R/ti/p/@goodshepherd-test";
    private const string SecondUrl = "https://lin.ee/Gs2Test";

    /// <summary>精確 Channel key 回傳自己的 URL 與當次已授權 Church GUID，不沿用另一個 Channel 設定。</summary>
    [Fact]
    public void ProfileProvider_UsesExactChannelKeyAndCurrentChurch()
    {
        var options = new ChurchQrProfileOptions
        {
            FriendAddUrlByChannel = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [FirstChannel] = FirstUrl,
                [SecondChannel] = SecondUrl
            }
        };
        Assert.True(options.IsValid());
        var provider = new ConfiguredChurchQrProfileProvider(Options.Create(options));
        var church = Guid.NewGuid();

        var first = provider.Find(FirstChannel, church);
        var second = provider.Find(SecondChannel, church);

        Assert.Equal(new ChurchQrProfile(church, FirstChannel, FirstUrl), first);
        Assert.Equal(new ChurchQrProfile(church, SecondChannel, SecondUrl), second);
        Assert.NotSame(first, second);
    }

    /// <summary>未配置的 Channel 及空 Church scope 一律沒有 profile，不建立預設或拼接網址。</summary>
    [Fact]
    public void ProfileProvider_MissingMappingOrChurch_ReturnsNull()
    {
        var options = new ChurchQrProfileOptions
        {
            FriendAddUrlByChannel = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [FirstChannel] = FirstUrl
            }
        };
        var provider = new ConfiguredChurchQrProfileProvider(Options.Create(options));

        Assert.Null(provider.Find(SecondChannel, Guid.NewGuid()));
        Assert.Null(provider.Find(FirstChannel, Guid.Empty));
        Assert.True(new ChurchQrProfileOptions().IsValid());
    }

    /// <summary>非 LINE HTTPS host、查詢、片段、userinfo 或任意 path 都不能成為部署 profile。</summary>
    [Theory]
    [InlineData("http://line.me/R/ti/p/@test")]
    [InlineData("https://evil.example/R/ti/p/@test")]
    [InlineData("https://line.me/R/ti/p/@test?next=https://evil.example")]
    [InlineData("https://line.me/R/ti/p/@test#fragment")]
    [InlineData("https://user@line.me/R/ti/p/@test")]
    [InlineData("https://line.me/not-an-add-friend-link")]
    public void ProfileOptions_InvalidFriendUrl_FailsClosed(string friendUrl)
    {
        var options = new ChurchQrProfileOptions
        {
            FriendAddUrlByChannel = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [FirstChannel] = friendUrl
            }
        };

        Assert.False(options.IsValid());
    }
}
