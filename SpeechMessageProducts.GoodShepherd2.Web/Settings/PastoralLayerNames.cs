/*
檔案整體說明
目的與定位：定義 G1-6 自訂牧養層名的 HTTP 純值與已存設定的投影。
主要功能與流程：四個位置各有選填名稱，空白保留其位置並由介面採預設名稱。舊的單一
layerName 對應第一層，寫入時只合併已驗名稱，保留其餘同版設定。
使用邊界與維護：組織及教會由 Host 核對，版本由共用牧養設定列的交易保護。本檔只在
當次操作解析 JSON，暫存文件確定釋放。無 SDK、HTTP、共用快取或背景工作。
*/
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>已核對同教會與來源版本的層名，依根層到第四層順序呈現。</summary>
internal sealed record PastoralLayerNamesView(int Version, IReadOnlyList<string?> LayerNames)
{
    /// <summary>保留缺列、舊版單欄及各層空白的意義，拒絕不完整或不合規的新版陣列。</summary>
    internal static PastoralLayerNamesView FromStored(TenantSettingValue? current)
    {
        var names = new string?[PastoralLayerNamesEdit.LevelCount];
        if (current is null)
            return new PastoralLayerNamesView(0, Array.AsReadOnly(names));
        using var document = JsonDocument.Parse(current.Json,
            new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (current.Key != SettingKeys.PastoralStructure || root.GetProperty("version").GetInt32() != current.Version ||
            root.GetProperty("value") is not { ValueKind: JsonValueKind.Object } payload)
            throw new InvalidOperationException("牧養層名版本或結構無效。");

        if (payload.TryGetProperty("layerNames", out var array))
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != names.Length)
                throw new InvalidOperationException("牧養層名必須包含四個固定位置。");
            for (var index = 0; index < names.Length; index++)
                names[index] = array[index].GetString();
        }
        else if (payload.TryGetProperty("layerName", out var legacy))
            names[0] = legacy.GetString();

        if (!names.All(PastoralLayerNamesEdit.IsValidName))
            throw new InvalidOperationException("已存牧養層名超出允許範圍。");
        return new PastoralLayerNamesView(current.Version, Array.AsReadOnly(names));
    }
}

/// <summary>管理者送出的四個固定位置及原版本，沒有權威教會或節點身分。</summary>
internal sealed record PastoralLayerNamesEdit(
    [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] string?[] LayerNames)
{
    /// <summary>與牧養樹相同的四層邊界，名稱只是文字標籤。</summary>
    internal const int LevelCount = 4;

    /// <summary>在借用組織資源前核對版號、位置與名稱界限。</summary>
    internal bool IsValid() => ExpectedVersion >= 0 && LayerNames is { Length: LevelCount } && LayerNames.All(IsValidName);

    /// <summary>限制每一層可保存的顯示文字，跳脫後的整份稽核仍維持有界。</summary>
    internal static bool IsValidName(string? name) => name is null || (name.Length <= 100 && !name.Any(char.IsControl));

    /// <summary>在經版本比對的原設定內只替換四個層名，空白正規化為空值。</summary>
    internal string Merge(TenantSettingValue? current)
    {
        var payload = current is null ? new JsonObject() :
            JsonNode.Parse(current.Json, documentOptions:
                new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false })?["value"] as JsonObject
            ?? throw new InvalidOperationException("缺少已存牧養設定。");
        var names = new JsonArray();
        foreach (var name in LayerNames)
            names.Add(string.IsNullOrWhiteSpace(name) ? null : name.Trim());
        payload["layerNames"] = names;
        if (payload.ContainsKey("layerName"))
            payload["layerName"] = names[0]?.DeepClone();
        return payload.ToJsonString();
    }
}
