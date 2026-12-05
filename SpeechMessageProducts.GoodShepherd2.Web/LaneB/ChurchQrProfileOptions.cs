/*
檔案整體說明

目的與定位：承載線 B 由部署者管理的 LINE 官方帳號加好友 HTTPS URL，供 ChurchQrEndpoint 依
Host 固定 Messaging Channel 輸出 QR。URL 是公開目的地識別，不是 LINE 憑證；其設定來源為
`appsettings.GS2LaneB.json` 的公開預設或更高優先序部署設定。

主要功能與流程：以 Channel key 為精確字典鍵，檢查每個 URL 都是 HTTPS `line.me/R/ti/p/...`
或 `lin.ee/...`，不允許 user-info、query、fragment、控制字元、路徑穿越或任意 host。找不到
當前固定 Channel profile 時 provider 回 null，endpoint fail closed，不拼接 ChannelId 或使用
呼叫端傳入的 URL。

信任邊界與生命週期：設定是 Host 唯一擁有的固定快照，不含 userId、Church 個資、token 或 D365
資料；Provider 以已驗證 actor 的 ChurchId 建立當次不可變投影，沒有跨 request 租戶 cache。Options
集合只保存公開部署 URL，隨 Host DI 關閉釋放；修改設定須重啟。實機正確性仍須以 T01 實際 Basic ID
或 LINE 官方短連結讀回確認，這份設定不宣稱 LINE 帳號存在或可用。
*/
using System;
using System.Collections.Generic;
using LineMessagingProcessor.AspNetCore.Webhooks;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>Host 固定的 Channel 對應 LINE 加好友 URL；缺資料時允許封閉停用 QR 功能。</summary>
internal sealed class ChurchQrProfileOptions
{
    /// <summary>Church QR profile 在線 B 設定中的固定區段。</summary>
    public const string SectionName = "ChurchQrProfiles";

    /// <summary>以精確 LINE Messaging Channel key 對應該官方帳號的公開加好友網址。</summary>
    public Dictionary<string, string>? FriendAddUrlByChannel { get; set; } = new(StringComparer.Ordinal);

    /// <summary>檢查每個公開網址均符合線 B 允許的 LINE 官方 host 與 HTTPS 路徑契約。</summary>
    /// <returns>所有設定值格式正確或集合不存在時為 true；任一設定不安全時為 false。</returns>
    public bool IsValid()
    {
        if (FriendAddUrlByChannel is null)
            return true;
        foreach (var profile in FriendAddUrlByChannel)
        {
            if (!WebhookOptions.IsValidChannelId(profile.Key) ||
                !ChurchQrEndpoints.IsFriendAddUrl(profile.Value))
                return false;
        }

        return true;
    }
}
