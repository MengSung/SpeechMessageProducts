/*
檔案整體說明

目的與定位：將 Host 部署的 Channel 加好友 URL 投影為一次性 Church QR profile，供 LIFF 驗證後的
ChurchQrEndpoint 使用。此 provider 不讀 D365，不推算 Basic ID，也不接受 request 提供目的網址。

主要功能與流程：以 endpoint 從 Host 的 LiffOptions 取得固定 Channel key，再從已驗證 LiffActor
取得 Church GUID；本類別只精確查找已通過啟動驗證的 channel-to-URL 設定，成功時將當次 Church
GUID 與 URL 包成不可變 profile，沒有對應設定便回 null。

信任邊界與生命週期：URL 屬部署者管理的公開設定，Options 由 Host DI 擁有並固定於主機生命週期；
provider 不保存 actor、Church 狀態、個人資料、token、圖片、快取或外部資源。每次呼叫只讀取單一
Channel map 項目，完全依序文字比對，不跨 Channel 使用預設值。部署缺 URL 時 endpoint 封閉拒絕，
不以數字 Channel ID 拼接未證實的 LINE 加好友 URL。
*/
using System;
using Microsoft.Extensions.Options;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>使用 Host 固定部署 URL 建立當次已驗證 Church scope 的純值 QR profile。</summary>
internal sealed class ConfiguredChurchQrProfileProvider : IChurchQrProfileProvider
{
    private readonly ChurchQrProfileOptions _options;

    /// <summary>借用由 Host 驗證及擁有的 Options snapshot；本類別不複製或延長 request 狀態。</summary>
    /// <param name="options">Host 生命週期內的教會 QR 部署設定。</param>
    /// <exception cref="ArgumentNullException">Options 依賴為 null。</exception>
    public ConfiguredChurchQrProfileProvider(IOptions<ChurchQrProfileOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    /// <summary>只按固定 Channel 設定取 URL，Church 識別沿用已驗證 actor，缺設定時回 null。</summary>
    /// <param name="channelKey">由 Host LiffOptions 提供的精確 Messaging Channel key。</param>
    /// <param name="churchId">由共用 LIFF filter 解析且已在本次呼叫授權的正式 Church GUID。</param>
    /// <returns>當前 Church／Channel 的一次性公開 profile；未部署 URL 時為 null。</returns>
    public ChurchQrProfile? Find(string channelKey, Guid churchId)
    {
        if (string.IsNullOrEmpty(channelKey) || churchId == Guid.Empty ||
            _options.FriendAddUrlByChannel is not { } profiles ||
            !profiles.TryGetValue(channelKey, out var friendAddUrl))
            return null;

        return new ChurchQrProfile(churchId, channelKey, friendAddUrl);
    }
}
