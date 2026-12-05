/*
檔案整體說明
目的與定位：描述已由 F7 發布的教會 Logo 與其 F4 換版意圖，供教會識別設定儲存及恢復排程。
主要功能與流程：核對 F7 HTTPS 路徑中的教會識別、完整內容雜湊與檔名前綴，在同一版本保留
原有品牌欄位並加上 Logo 與作業識別。Logo 提交接替較早的主題色意圖。後續從權威列讀回同一意圖，以既有 IMenuSetService
排入重新驗證過的 Channel，不因重試配置新作業識別。
C-036 回收盤點也借用同一解析器，只有三個素材欄皆未設定才接受現有設定沒有 Logo。
使用邊界與維護：F7 素材必須由受信任的發布流程取得。URL 格式核對不取代 F7 的來源信任，
權威列與 Channel 必須在 Host 驗證。JSON 只在本次操作解析，暫存文件確定釋放。此純值不
持有請求、SDK、串流或背景工作。失敗不回傳排程成功，未確認提交須先讀回。
*/
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using SpeechMessage.Assets;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>已核對教會路徑的素材與穩定換版意圖，只由 F7 結果或同教會權威設定建立。</summary>
internal sealed class ChurchLogoRevision
{
    /// <summary>設定列保存主題色換版的固定欄位，不接受 HTTP 本文指定作業。</summary>
    internal const string ThemeOperationField = "themeSwapOperationId";

    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");
    private readonly Guid _churchId;
    private readonly PublicAsset _asset;
    private readonly Guid _operationId;

    /// <summary>已核對教會與雜湊的 F7 公開網址，供同一設定交易同步推播來源欄位。</summary>
    internal string PublicUrl => _asset.Url.AbsoluteUri;

    /// <summary>已核對同教會路徑的素材描述，供宮格換版核對 F7 內容；此值不包含開啟的串流或憑證。</summary>
    internal PublicAsset Asset => _asset;

    /// <summary>判斷已提交的設定是否仍代表排入的原換版意圖，禁止晚到工作套用後來的素材。</summary>
    internal bool IsOperation(Guid operationId) => _operationId == operationId;

    /// <summary>保存已驗證的單次素材及換版識別，不取得串流或外部服務所有權。</summary>
    private ChurchLogoRevision(Guid churchId, PublicAsset asset, Guid operationId)
    {
        _churchId = churchId;
        _asset = asset;
        _operationId = operationId;
    }

    /// <summary>核對已發布素材的教會、雜湊及固定公開檔名，供同一設定交易準備候選。</summary>
    /// <param name="churchId">伺服器已授權的教會正式識別。</param>
    /// <param name="asset">由信任的 F7 發布入口回傳的素材。</param>
    /// <param name="operationId">伺服器配置且與設定一起提交的換版作業識別。</param>
    /// <returns>已驗證的 Logo 版本純值。</returns>
    internal static ChurchLogoRevision FromPublished(Guid churchId, PublicAsset asset, Guid operationId)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var uri = asset.Url;
        var hash = asset.Sha256;
        if (churchId == Guid.Empty || operationId == Guid.Empty || hash is not { Length: 64 } ||
            !IsLowerHex(hash) || uri is not { IsAbsoluteUri: true } || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsoluteUri.Length > 2000)
            throw new InvalidOperationException("教會 Logo 素材或換版識別無效。");

        var path = uri.AbsolutePath.AsSpan();
        var fileStart = path.LastIndexOf('/') + 1;
        var file = path[fileStart..];
        if (!path[..fileStart].EndsWith($"/{GoodShepherd2Product.Name}/{churchId:N}/", StringComparison.Ordinal) ||
            file.Length != 37 || !file[..16].SequenceEqual(hash.AsSpan(0, 16)) || file[16] != '-' ||
            !IsLowerHex(file.Slice(17, 16)) || !file.EndsWith(".png", StringComparison.Ordinal))
            throw new InvalidOperationException("教會 Logo 素材路徑與範圍或雜湊不符。");

        return new ChurchLogoRevision(churchId, asset, operationId);
    }

    /// <summary>在設定交易內合併素材與意圖，保持同版名稱、署名、主題色與其他欄位。</summary>
    /// <param name="current">交易在同一租約剛讀回的既有教會識別列。</param>
    /// <returns>只更動 Logo 欄位的完整候選 JSON。</returns>
    internal string Merge(TenantSettingValue? current)
    {
        if (current is null || current.ChurchId != _churchId || current.Key != SettingKeys.ChurchIdentity)
            throw new InvalidOperationException("上傳 Logo 前須已有同教會的識別設定。");

        var payload = JsonNode.Parse(current.Json, documentOptions:
            new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false })?["value"] as JsonObject
            ?? throw new InvalidOperationException("缺少已存教會識別資料。");
        payload["logoVersion"] = _asset.Sha256;
        payload["logoUrl"] = PublicUrl;
        payload["logoSwapOperationId"] = _operationId.ToString("N");
        payload.Remove(ThemeOperationField);
        return payload.ToJsonString();
    }

    /// <summary>從權威版本讀回同一個換版意圖，既有無意圖資料不會排程。</summary>
    /// <param name="organizationId">該次租約驗證的權威組織。</param>
    /// <param name="churchId">授權操作的教會正式識別。</param>
    /// <param name="current">已核對編輯版本的當前教會識別列。</param>
    /// <returns>可再次排入同次換版意圖的純值。</returns>
    internal static ChurchLogoRevision ReadCommitted(Guid organizationId, Guid churchId, TenantSettingValue current) =>
        ReadCommittedOrAbsent(organizationId, churchId, current)
        ?? throw new InvalidOperationException("此教會設定版本沒有可核對的 Logo 換版意圖。");

    /// <summary>讀取已確認設定版本的素材。完全未設定時回空，部分欄位遺失或格式異常立即拒絕。</summary>
    internal static ChurchLogoRevision? ReadCommittedOrAbsent(Guid organizationId, Guid churchId, TenantSettingValue current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (organizationId == Guid.Empty || current.OrganizationId != organizationId || current.ChurchId != churchId ||
            current.Key != SettingKeys.ChurchIdentity || current.Version <= 0 || current.Json.Length > 4000)
            throw new InvalidOperationException("教會 Logo 設定範圍或版本無效。");

        using var document = JsonDocument.Parse(current.Json,
            new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != current.Version ||
            !root.TryGetProperty("value", out var payload) || payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("此教會設定版本沒有可核對的 Logo 換版意圖。");
        if (IsUnset(payload, "logoVersion") && IsUnset(payload, "logoUrl") && IsUnset(payload, "logoSwapOperationId"))
            return null;
        if (!TryReadText(payload, "logoVersion", out var hash) ||
            !TryReadText(payload, "logoUrl", out var text) || !Uri.TryCreate(text, UriKind.Absolute, out var url) ||
            !TryReadText(payload, "logoSwapOperationId", out var operation) || !Guid.TryParseExact(operation, "N", out var id))
            throw new InvalidOperationException("此教會設定版本沒有可核對的 Logo 換版意圖。");

        return FromPublished(churchId, new PublicAsset(url, hash), id);
    }

    /// <summary>只讀取已提交識別列的主題色換版意圖。舊格式可省略，錯誤識別立即停止工作。</summary>
    internal static Guid? ReadThemeOperation(TenantSettingValue current)
    {
        if (current.Key != SettingKeys.ChurchIdentity || current.Version <= 0 || current.Json.Length > 4000)
            throw new InvalidOperationException("主題色換版設定或版本無效。");

        using var document = JsonDocument.Parse(current.Json,
            new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != current.Version ||
            !root.TryGetProperty("value", out var payload) || payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("主題色換版設定或版本無效。");
        if (IsUnset(payload, ThemeOperationField))
            return null;
        if (!TryReadText(payload, ThemeOperationField, out var text) ||
            !Guid.TryParseExact(text, "N", out var operationId) || operationId == Guid.Empty)
            throw new InvalidOperationException("主題色換版作業識別無效。");
        return operationId;
    }

    /// <summary>只將省略或明確的 JSON null 視為無素材；空字串與其他格式不得作為回收證據。</summary>
    private static bool IsUnset(JsonElement value, string name) =>
        !value.TryGetProperty(name, out var field) || field.ValueKind == JsonValueKind.Null;

    /// <summary>在完成權威 Channel 重驗後排程，F4 重送同一教會與 Channel 時使用相同作業 ID。</summary>
    /// <param name="menus">既有宮格排程介面，由 Host 擁有。</param>
    /// <param name="channelId">F3 再次核對歸屬過的目前 Channel。</param>
    /// <param name="cancellationToken">當次排程取消訊號。</param>
    /// <returns>F4 確認排入的作業識別。</returns>
    internal async Task<Guid> EnqueueAsync(IMenuSetService menus, Guid channelId, CancellationToken cancellationToken)
    {
        var request = new MenuSetOperationRequest(channelId, _churchId, _operationId);
        var result = await menus.SwapForChurchAsync(request, cancellationToken).ConfigureAwait(false);
        return result == _operationId
            ? result
            : throw new InvalidOperationException("宮格排程回傳的作業識別不符。");
    }

    /// <summary>只取預期欄位的 JSON 字串，不將其他型別強制轉為文字。</summary>
    private static bool TryReadText(JsonElement value, string name, out string text)
    {
        if (value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString() is { } result)
        {
            text = result;
            return true;
        }

        text = string.Empty;
        return false;
    }

    /// <summary>驗證 F7 小寫 ASCII 雜湊或檔名識別，無文化或路徑正規化。</summary>
    private static bool IsLowerHex(ReadOnlySpan<char> value) =>
        !value.ContainsAnyExcept(LowerHex);
}
