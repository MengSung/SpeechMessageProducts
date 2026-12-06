/*
檔案整體說明
目的與定位：定義管理中心祝福設定的 HTTP 純值及版本化 JSON 投影。
主要功能與流程：分開出席回覆、生日推播和紀念日推播。校驗 HH:mm、身分門檻 10 至 80、
正整數或不限的次數上限。舊資料只有 enabled 時對應出席回覆，付費推播維持關閉。
使用邊界與維護：上游 Host 先核對教會和權限，並以資料庫版本交易保存。此檔只解析當次
設定，JSON 文件確定釋放。無 HTTP、SDK、背景工作或資料快取，也不執行任何推播。
*/
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>回傳已驗教會的不可變祝福設定。版本零表示尚未建立設定。</summary>
internal sealed record BlessingSettingsView(int Version, bool AttendanceReply, bool BirthdayPush, bool AnniversaryPush,
    string SendTime, int MinimumRoleLevel, int? MaximumCount)
{
    /// <summary>將持久化資料投影成表單值。缺值使用安全預設，型別或版本不一致則拒絕發出表單。</summary>
    internal static BlessingSettingsView FromStored(TenantSettingValue? current)
    {
        if (current is null)
            return new BlessingSettingsView(0, false, false, false, "08:00", 10, null);
        using var document = JsonDocument.Parse(current.Json, new JsonDocumentOptions
        { MaxDepth = 16, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (current.Key != SettingKeys.Blessing || root.GetProperty("version").GetInt32() != current.Version ||
            root.GetProperty("value") is not { ValueKind: JsonValueKind.Object } payload)
            throw new InvalidOperationException("祝福設定版本或結構無效。");

        var attendance = ReadBoolean(payload, "attendanceReply") ?? ReadBoolean(payload, "enabled") ?? false;
        var view = new BlessingSettingsView(current.Version, attendance,
            ReadBoolean(payload, "birthdayPush") ?? false, ReadBoolean(payload, "anniversaryPush") ?? false,
            payload.TryGetProperty("sendTime", out var time) ? time.GetString() ?? string.Empty : "08:00",
            payload.TryGetProperty("minimumRoleLevel", out var level) ? level.GetInt32() : 10,
            payload.TryGetProperty("maximumCount", out var count) && count.ValueKind != JsonValueKind.Null
                ? count.GetInt32() : null);
        if (!BlessingSettingsEdit.ValidValues(view.SendTime, view.MinimumRoleLevel, view.MaximumCount))
            throw new InvalidOperationException("已存祝福設定超出允許範圍。");
        return view;
    }

    /// <summary>只取明確布林欄位。缺少時由上層採相容預設，其他型別拒絕發布。</summary>
    private static bool? ReadBoolean(JsonElement payload, string key) =>
        payload.TryGetProperty(key, out var value) ? value.GetBoolean() : null;
}

/// <summary>當次表單的選項及預期版本。資料不包含教會、使用者或授權身分。</summary>
internal sealed record BlessingSettingsEdit(
    [property: JsonRequired] int ExpectedVersion,
    [property: JsonRequired] bool AttendanceReply,
    [property: JsonRequired] bool BirthdayPush,
    [property: JsonRequired] bool AnniversaryPush,
    [property: JsonRequired] string SendTime,
    [property: JsonRequired] int MinimumRoleLevel,
    [property: JsonRequired] int? MaximumCount)
{
    /// <summary>確認編輯版號及各型別規則，未知欄位由 HTTP JSON 解析器拒絕。</summary>
    internal bool IsValid() => ExpectedVersion >= 0 && ValidValues(SendTime, MinimumRoleLevel, MaximumCount);

    /// <summary>允許固定 24 小時制 HH:mm、10 至 80 的門檻與正整數上限，空上限代表不限。</summary>
    internal static bool ValidValues(string? sendTime, int roleLevel, int? maximumCount) =>
        sendTime is { Length: 5 } && TimeOnly.TryParseExact(sendTime, "HH:mm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
        roleLevel is >= 10 and <= 80 && maximumCount is not <= 0;

    /// <summary>合併已驗欄位至同版 JSON，保留額外資料及既有通用開關的相容值。</summary>
    internal string Merge(TenantSettingValue? current)
    {
        var payload = current is null ? new JsonObject() :
            JsonNode.Parse(current.Json, documentOptions:
                new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false })?["value"] as JsonObject
            ?? throw new InvalidOperationException("缺少已存祝福設定。");
        payload["enabled"] = AttendanceReply;
        payload["attendanceReply"] = AttendanceReply;
        payload["birthdayPush"] = BirthdayPush;
        payload["anniversaryPush"] = AnniversaryPush;
        payload["sendTime"] = SendTime;
        payload["minimumRoleLevel"] = MinimumRoleLevel;
        payload["maximumCount"] = MaximumCount;
        return payload.ToJsonString();
    }
}
