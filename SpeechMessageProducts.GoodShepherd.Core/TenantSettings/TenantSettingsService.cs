/*
檔案整體說明

目的與定位：執行好牧人 2.0 G1-6 的設定讀取投影，並在管理中心寫入前驗證教會設定。
以固定設定鍵對齊 new_tenantsetting 替代鍵，讓同一份權威設定可供署名、宮格與功能使用。

主要功能與流程：檢查完整組織、教會、設定鍵與儲存列版本。每列的 JSON 由版本及值
構成，須與儲存列版本一致。來源候選須完整、不得重複，否則不發布快照。寫入時比較
預期版本，從同範圍舊值準備下一版，並核對資料欄位的容量。教會識別卡在寫入與讀回
皆檢查顯示名稱及主題色。未設定顏色時，由品牌消費端沿用其預設。

使用邊界與維護：Host 負責 F8 權限、權威查詢、快照世代、原子版本比對與異動稽核。
服務不持有組織連線、使用者身分、快取或工作。每份暫存 JSON 文件限制為 4,000 字元
及 16 層，且在本次呼叫內釋放。異常只用固定診斷，不附來源內容或識別。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using SpeechMessageProducts.GoodShepherd.Core.Settings;

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>驗證 G1-6 教會設定快照及寫入候選的範圍、固定鍵與資料版本。</summary>
public static class TenantSettingsService
{
    private const int MaximumJsonLength = 4000;
    private const int MaximumStoredJsonDepth = 16;
    private const int MaximumChurchNameLength = 12;
    private const double MinimumWhiteTextContrast = 4.5;
    private static readonly JavaScriptEncoder SettingJsonEncoder = JavaScriptEncoder.Create(UnicodeRanges.All);

    /// <summary>以同一權威世代的完整資料產生可交給訊息與管理中心的不可變快照。</summary>
    /// <param name="organizationId">由伺服器解析的組織正式識別。</param>
    /// <param name="church">伺服器已授權讀取的教會。</param>
    /// <param name="snapshotVersion">權威來源確認的整份候選世代。列版本彼此獨立，不可拿最大列版本替代。</param>
    /// <param name="rows">同一權威世代下讀取的已知設定列，列出所有要交給此消費端的設定鍵。</param>
    /// <returns>包含必要的教會識別及可選功能設定的完整快照。</returns>
    /// <exception cref="ArgumentException">候選含範圍、鍵、JSON、版本衝突，或缺少必要識別。</exception>
    public static TenantSettingsSnapshot Project(Guid organizationId, AuthorizedChurch church, long snapshotVersion,
        IReadOnlyList<TenantSettingValue> rows)
    {
        ValidateScope(organizationId, church);
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(rows);
#else
        if (rows is null)
            throw new ArgumentNullException(nameof(rows));
#endif
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        string? churchName = null;
        string? logoVersion = null;
        string? signature = null;
        string? themeColor = null;
        foreach (var row in rows)
        {
            if (row is null)
                throw new ArgumentException("教會設定列缺少資料。", nameof(rows));
            RequireRow(organizationId, church.Id, row);
            using var document = Parse(row.Json);
            var value = ReadEnvelope(document.RootElement, row.Version);
            if (row.Key == SettingKeys.ChurchIdentity)
            {
                if (churchName is not null)
                    throw new ArgumentException("教會識別設定重複。", nameof(rows));
                churchName = ReadChurchName(value);
                logoVersion = ReadOptionalText(value, "logoVersion");
                signature = ReadOptionalText(value, "signature");
                themeColor = ReadThemeColor(value);
                continue;
            }

            if (defaults.ContainsKey(row.Key))
                throw new ArgumentException("功能設定識別重複。", nameof(rows));
            defaults.Add(row.Key, value.GetRawText());
        }

        if (churchName is null)
            throw new ArgumentException("候選缺少教會識別設定。", nameof(rows));
        return new TenantSettingsSnapshot(organizationId, church.Id, snapshotVersion, churchName, logoVersion, signature,
            defaults, themeColor);
    }

    /// <summary>核對已讀回的舊值及編輯版本，準備下一版資料供 Host 原子寫入。</summary>
    /// <param name="organizationId">由伺服器解析的組織正式識別。</param>
    /// <param name="church">伺服器已授權操作的教會。</param>
    /// <param name="key">伺服器核對的固定設定鍵。</param>
    /// <param name="payloadJson">經功能驗證而來的物件或陣列 JSON。</param>
    /// <param name="expectedVersion">編輯起點的列版本；初次建立使用 0。</param>
    /// <param name="current">從權威來源讀取的單筆現況，確認不存在才可使用空值。</param>
    /// <returns>下一版設定候選，應與同一舊列版本及稽核一起提交。</returns>
    /// <exception cref="ArgumentException">範圍、設定鍵或值無效。</exception>
    /// <exception cref="InvalidOperationException">預期版本不符或版本已耗盡。</exception>
    public static TenantSettingValue PrepareWrite(Guid organizationId, AuthorizedChurch church, string key,
        string payloadJson, int expectedVersion, TenantSettingValue? current)
    {
        ValidateScope(organizationId, church);
        if (!SettingKeys.IsSupported(key))
            throw new ArgumentException("教會設定鍵不在支援範圍。", nameof(key));

        if (current is not null)
        {
            RequireRow(organizationId, church.Id, current);
            if (!string.Equals(key, current.Key, StringComparison.Ordinal))
                throw new ArgumentException("現況不是同一筆教會設定。", nameof(current));
        }

        if (expectedVersion != (current?.Version ?? 0) || expectedVersion == int.MaxValue)
            throw new InvalidOperationException("教會設定版本不符或已耗盡。");
        if (current is not null)
        {
            using var existing = Parse(current.Json);
            ReadEnvelope(existing.RootElement, current.Version);
        }

        // 儲存時外層版本物件占一層，候選內容須預先保留該層。
        using var candidate = Parse(payloadJson, MaximumStoredJsonDepth - 1);
        var value = candidate.RootElement;
        ValidatePayload(value);
        if (key == SettingKeys.ChurchIdentity)
        {
            ReadChurchName(value);
            ReadOptionalText(value, "logoVersion");
            ReadOptionalText(value, "signature");
            ReadThemeColor(value);
        }

        var version = expectedVersion + 1;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = SettingJsonEncoder }))
        {
            // 保留中文為文字以降低欄位使用量，仍由編碼器跳脫 HTML 特殊字元。
            writer.WriteStartObject();
            writer.WriteNumber("version", version);
            writer.WritePropertyName("value");
            value.WriteTo(writer);
            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        if (json.Length > MaximumJsonLength)
            throw new ArgumentException("教會設定含版本後超過儲存欄位容量。", nameof(payloadJson));
        return new TenantSettingValue(organizationId, church.Id, key, version, json);
    }

    /// <summary>先確認呼叫端提供的是由伺服器建立的有效教會範圍。</summary>
    private static void ValidateScope(Guid organizationId, AuthorizedChurch church)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("缺少組織識別。", nameof(organizationId));
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(church);
#else
        if (church is null)
            throw new ArgumentNullException(nameof(church));
#endif
    }

    /// <summary>拒絕外部教會、未知代碼及無效儲存版本，確保不讀錯範圍資料。</summary>
    private static void RequireRow(Guid organizationId, Guid churchId, TenantSettingValue row)
    {
        if (row.OrganizationId != organizationId || row.ChurchId != churchId
            || !SettingKeys.IsSupported(row.Key) || row.Version <= 0)
            throw new ArgumentException("教會設定列範圍、設定鍵或版本無效。", nameof(row));
    }

    /// <summary>嚴格解析有界 JSON。回傳文件的釋放責任屬於同一次呼叫的使用者。</summary>
    private static JsonDocument Parse(string? json, int maximumDepth = MaximumStoredJsonDepth)
    {
        if (json is null || string.IsNullOrWhiteSpace(json) || json.Length > MaximumJsonLength)
            throw new ArgumentException("教會設定 JSON 缺值或超過欄位容量。", nameof(json));
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = maximumDepth });
        }
        catch (JsonException)
        {
            throw new ArgumentException("教會設定 JSON 格式無效。", nameof(json));
        }
    }

    /// <summary>確認僅含版本和值兩個欄位，且版本與權威列完全相同。</summary>
    private static JsonElement ReadEnvelope(JsonElement envelope, int rowVersion)
    {
        if (envelope.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("教會設定缺少帶版本的 JSON 物件。", nameof(envelope));
        var propertyCount = 0;
        foreach (var _ in envelope.EnumerateObject())
            propertyCount++;
        if (propertyCount != 2 || !envelope.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var parsedVersion)
            || parsedVersion != rowVersion || !envelope.TryGetProperty("value", out var value))
            throw new ArgumentException("教會設定列與 JSON 版本不一致或封裝欄位無效。", nameof(envelope));

        ValidatePayload(value);
        return value;
    }

    /// <summary>驗證有效設定值的容器型別，並循有界深度拒絕所有重複屬性。</summary>
    private static void ValidatePayload(JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            throw new ArgumentException("教會設定值須為 JSON 物件或陣列。", nameof(value));
        ValidateProperties(value);
    }

    /// <summary>比對每一層物件的鍵，避免以大小寫差異建立義意不明的重複設定。</summary>
    private static void ValidateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new ArgumentException("教會設定 JSON 含重複屬性。", nameof(element));
                ValidateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                ValidateProperties(item);
        }
    }

    /// <summary>讀出必填的教會名稱並套用規劃書展示字數上限。</summary>
    private static string ReadChurchName(JsonElement value)
    {
        var name = ReadOptionalText(value, "churchName");
        if (name is null || string.IsNullOrWhiteSpace(name)
            || new StringInfo(name).LengthInTextElements > MaximumChurchNameLength)
            throw new ArgumentException("教會名稱須為 1 至 12 個文字元素。", nameof(value));
        return name;
    }

    /// <summary>讀取不透明的 sRGB 主題色，依未四捨五入的結果核對白字 4.5:1 對比。</summary>
    /// <param name="value">已驗證結構及唯一屬性的教會識別設定。</param>
    /// <returns>大寫的 #RRGGBB 色碼，未設定時回傳空值。</returns>
    /// <exception cref="ArgumentException">色碼格式無效，或與白字對比不足。</exception>
    private static string? ReadThemeColor(JsonElement value)
    {
        var color = ReadOptionalText(value, "themeColor");
        if (color is null)
            return null;

        if (color.Length != 7 || color[0] != '#')
            throw new ArgumentException("教會主題色須使用不透明的 #RRGGBB 色碼。", nameof(value));
        // 一般數值解析可能忽略尾端 NUL，色碼的六個位置都必須是實際的十六進位字元。
        var rgb = 0;
        for (var index = 1; index < color.Length; index++)
        {
            var digit = color[index];
            if (!Uri.IsHexDigit(digit))
                throw new ArgumentException("教會主題色含非十六進位字元。", nameof(value));
            rgb = (rgb << 4) | Uri.FromHex(digit);
        }

        var red = (byte)(rgb >> 16);
        var green = (byte)((rgb >> 8) & 0xFF);
        var blue = (byte)(rgb & 0xFF);
        var luminance = 0.2126 * ToLinearSrgb(red) + 0.7152 * ToLinearSrgb(green) + 0.0722 * ToLinearSrgb(blue);
        if (1.05 / (luminance + 0.05) < MinimumWhiteTextContrast)
            throw new ArgumentException("教會主題色與白字的對比須達 4.5:1。", nameof(value));

        return color.ToUpperInvariant();
    }

    /// <summary>將一個 sRGB 色版值轉成計算相對亮度使用的線性分量。</summary>
    /// <param name="component">不透明 sRGB 色碼中的一個八位元分量。</param>
    /// <returns>介於 0 與 1 的線性 sRGB 分量。</returns>
    private static double ToLinearSrgb(byte component)
    {
        var value = component / 255d;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    /// <summary>擷取精確名稱的品牌文字，缺少欄位或空值可保留原本的未設定狀態。</summary>
    private static string? ReadOptionalText(JsonElement value, string propertyName)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("教會識別須為 JSON 物件。", nameof(value));
        if (!value.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind != JsonValueKind.String)
            throw new ArgumentException("教會識別欄位須為文字。", nameof(value));
        return property.GetString();
    }
}
