/*
檔案整體說明
目的與定位：保存目前 GoodShepherd2 Host 對音訊科技測試 OA T00 的有限啟動設定，供固定 Webhook 驗簽與 LINE RichMenu API 組合使用。
主要功能與流程：從受信任 Host IConfiguration 一次讀取 T00 Channel ID、Channel Secret、Channel Access Token；三值皆未設定時形成明確未配置快照，任一值存在但其餘缺漏或格式超限則拒絕啟動。類型提供不含秘密的 Channel ID，secret 僅由同一 Host 的 resolver 借用。
信任與隔離：request、網址及事件本文不能選取 Channel 或憑證。Channel Secret 與 Access Token 僅屬此產品 Host，不進 log、事件、Session、回應或共享跨產品目錄；LIFF Login Channel 另由申請 API 使用，不由 T00 設定推導。
資源與失敗：此 immutable Host snapshot 由 DI singleton 唯一持有，最長存活至 Host stop／Dispose；Dispose 丟棄秘密字串參照，CLR 字串不可保證原位清零。缺少整組設定可供未配置 Host 啟動並讓固定路由回 503，部分設定或格式錯誤 fail closed；本類別不建立連線、timer、queue、subscription 或背景工作。
維護與驗證：SpeechMessageOaWebhookConfigurationTests 以合成組態驗證全缺／全齊／部分缺漏及敏感值不輸出；Kestrel 整合測試驗證設定缺漏不讀本文、不落入 F3 頻道解析。離線結果不代表 LINE 實機驗收。
*/
using System;
using System.Threading;
using Microsoft.Extensions.Configuration;

namespace SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

/// <summary>一個 Host 專屬、以三欄完整性判斷啟用狀態的 T00 LINE 設定快照。</summary>
internal sealed class SpeechMessageOaWebhookConfiguration : IDisposable
{
    private string? channelSecret;
    private string? channelAccessToken;
    private int disposed;

    /// <summary>建立空白快照或完整 T00 設定；不接受部分憑證組合。</summary>
    /// <param name="channelId">LINE Messaging API Channel 的固定數字 ID；未配置時為 null。</param>
    /// <param name="channelSecret">原始本文 HMAC 驗簽秘密；只由單一 resolver 借用。</param>
    /// <param name="channelAccessToken">RichMenu API 的固定 T00 access token；不作為 Webhook 授權。</param>
    internal SpeechMessageOaWebhookConfiguration(string? channelId, string? channelSecret, string? channelAccessToken)
    {
        var supplied = (channelId is not null ? 1 : 0) + (channelSecret is not null ? 1 : 0) +
            (channelAccessToken is not null ? 1 : 0);
        if (supplied is not 0 and not 3)
            throw new InvalidOperationException("SpeechMessageOa T00 configuration is incomplete.");

        if (supplied == 0)
        {
            ChannelId = null;
            return;
        }

        if (!IsValidChannelId(channelId!) || !IsValidSecret(channelSecret!, 256) ||
            !IsValidSecret(channelAccessToken!, 4096))
            throw new InvalidOperationException("SpeechMessageOa T00 configuration is invalid.");

        ChannelId = channelId;
        this.channelSecret = channelSecret;
        this.channelAccessToken = channelAccessToken;
    }

    /// <summary>從本 Host 的設定來源建立一次性快照；輸出錯誤訊息不含設定值。</summary>
    /// <param name="configuration">由 GoodShepherd2 Host 擁有的合併設定。</param>
    /// <returns>三欄全缺時為未配置快照，完整且有效時為 T00 快照。</returns>
    internal static SpeechMessageOaWebhookConfiguration Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var channelId = configuration["ThreeProducts:Line:T00:ChannelId"];
        var channelSecret = configuration["ThreeProducts:Line:T00:ChannelSecret"];
        var channelAccessToken = configuration["ThreeProducts:Line:T00:ChannelAccessToken"];
        if (channelId is { Length: 0 }) channelId = null;
        if (channelSecret is { Length: 0 }) channelSecret = null;
        if (channelAccessToken is { Length: 0 }) channelAccessToken = null;
        return new SpeechMessageOaWebhookConfiguration(channelId, channelSecret, channelAccessToken);
    }

    /// <summary>固定 Channel ID；可見但不是授權資料，缺少整組設定時為 null。</summary>
    internal string? ChannelId { get; }

    /// <summary>T00 三欄皆有效時允許把 RichMenu handler 加入同一 Host。</summary>
    internal bool IsConfigured => Volatile.Read(ref disposed) == 0 && ChannelId is not null &&
        Volatile.Read(ref channelSecret) is not null && Volatile.Read(ref channelAccessToken) is not null;

    /// <summary>供 LINE SDK DI 組合在 Host 建置時讀取；不記錄或傳回呼叫端。</summary>
    internal string? ChannelAccessToken => IsConfigured ? Volatile.Read(ref channelAccessToken) : null;

    /// <summary>只供固定 T00 signature resolver 借用本 Host 的 Channel Secret。</summary>
    /// <param name="secret">設定有效時回傳的原始 secret；呼叫端不得保存或記錄。</param>
    /// <returns>設定仍有效且 Host 尚未 Dispose 時為 true。</returns>
    internal bool TryGetChannelSecret(out string? secret)
    {
        secret = IsConfigured ? Volatile.Read(ref channelSecret) : null;
        return secret is not null;
    }

    /// <summary>丟棄 Host 結束後的秘密參照；不宣稱 CLR string 可原位清除。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Interlocked.Exchange(ref channelSecret, null);
        Interlocked.Exchange(ref channelAccessToken, null);
    }

    /// <summary>Channel ID 僅接受有限 ASCII 數字，不把非公開格式或 caller 值當 Channel authority。</summary>
    private static bool IsValidChannelId(string value) => value.Length is >= 1 and <= 20 &&
        value.All(character => character is >= '0' and <= '9');

    /// <summary>秘密必須非空、長度受限且不含空白或控制碼，避免設定換行及過度保留。</summary>
    private static bool IsValidSecret(string value, int maximumLength) => value.Length is > 0 &&
        value.Length <= maximumLength && value.All(character => !char.IsControl(character) && !char.IsWhiteSpace(character));
}
