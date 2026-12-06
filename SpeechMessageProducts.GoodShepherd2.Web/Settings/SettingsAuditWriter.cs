/*
檔案整體說明

目的與定位：替 G1-6 設定變更建立既有 F8 稽核表的新增請求，交由設定儲存交易一併提交。
包含正式記錄及操作者身分、教會範圍、當次伺服器事件識別及原始時間。

主要功能與流程：由已通過教會範圍及版本驗證的前後設定產生稽核內容。設定 JSON 不直接
複製到稽核表。識別卡投影有界的公開名稱、主題色及格式有效的 F7 內容雜湊。
素材網址、換版作業與署名保存在各自的來源，稽核不複製。新版祝福卡投影明確開關、時間、門檻與上限。
牧養異動則保存四個層名或從根到異動節點的正式鍵與名稱，不複製帶領人的聯絡資料。
角色授予及停用保存正式指派與前後狀態。公告只保存正式公告及狀態選項，不複製內容。事件時間以 UTC 整秒儲存，對齊 F8 的 Dataverse 9.1 持久化精度。

使用邊界與維護：此類別只組裝交易成員，不連外、沒有可變共用狀態或資源所有權。暫存
JSON 文件在每次投影內 Dispose，任何欄位內容都不附於例外診斷。儲存層負責確認租戶、
聯絡人及事件識別，呼叫端負責 F8 權限與未知提交的後續查證。
*/
using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>建立可與教會設定共同提交的範圍限定稽核請求。</summary>
internal static class SettingsAuditWriter
{
    private static readonly SearchValues<char> ColorDigits = SearchValues.Create("0123456789ABCDEFabcdef");
    private static readonly SearchValues<char> DigestDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>建立前後稽核與固定關聯碼，事件 ID 在同一次業務操作中由伺服器保留。</summary>
    internal static CreateRequest Prepare(Actor actor, Guid eventId, DateTimeOffset at, Guid recordId,
        TenantSettingValue? before, TenantSettingValue after) =>
        PrepareEntry(actor, eventId, at, recordId, D365TenantSettingsStore.EntityName, after.Key,
            before is null ? null : Project(before), Project(after));

    /// <summary>保存節點新增或搬移的歷史路徑，不持有快照或複製無關節點。</summary>
    internal static CreateRequest PreparePastoralChange(Actor actor, Guid eventId, DateTimeOffset at, Guid recordId,
        PastoralPathSnapshot? before, PastoralPathSnapshot after) =>
        PrepareEntry(actor, eventId, at, recordId, D365PastoralTreeStore.EntityName,
            before is null ? "new_pastoralnode" : "new_parentnodeid",
            before is null ? null : JsonSerializer.Serialize(before.Nodes), JsonSerializer.Serialize(after.Nodes));

    /// <summary>建立角色停用的同筆稽核，只保留已查證的正式指派及啟用狀態前後值。</summary>
    internal static CreateRequest PrepareRoleRevocation(Actor actor, Guid eventId, DateTimeOffset at, Guid assignmentId) =>
        PrepareEntry(actor, eventId, at, assignmentId, D365RoleDirectory.AssignmentEntityName, "statecode", "0", "1");

    /// <summary>區分首次授予與重新啟用的前值，以正式指派主鍵關聯同一次交易的稽核。</summary>
    internal static CreateRequest PrepareRoleGrant(Actor actor, Guid eventId, DateTimeOffset at, Guid assignmentId, bool reactivate) =>
        PrepareEntry(actor, eventId, at, assignmentId, D365RoleDirectory.AssignmentEntityName, "statecode", reactivate ? "1" : null, "0");

    /// <summary>以原操作稽核公告建立或狀態變更。草稿建立的前值留空，稽核只含正式關聯及狀態。</summary>
    internal static CreateRequest PrepareBulletinStatus(Actor actor, Guid eventId, DateTimeOffset at, Guid bulletinId,
        string? before, string after) =>
        PrepareEntry(actor, eventId, at, bulletinId, "new_bulletin", "new_bulletinstatus", before, after, "教會公告異動");

    /// <summary>建立已由業務流程投影的稽核列，統一事件識別及 UTC 儲存精度。</summary>
    private static CreateRequest PrepareEntry(Actor actor, Guid eventId, DateTimeOffset at, Guid recordId,
        string entity, string field, string? before, string after, string title = "教會設定異動")
    {
        var utc = at.UtcDateTime;
        var second = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var eventKey = eventId.ToString("D");
        return new CreateRequest
        {
            Target = new Entity("new_auditentry")
            {
                ["new_name"] = title,
                ["new_entity"] = entity,
                ["new_recordid"] = recordId.ToString("D"),
                ["new_eventid"] = eventKey,
                ["new_correlationid"] = eventKey,
                ["new_field"] = field,
                ["new_before"] = before,
                ["new_after"] = after,
                ["new_actorcontactid"] = new EntityReference("contact", actor.ContactId),
                ["new_tenantid"] = new EntityReference("account", actor.TenantId),
                ["new_at"] = second
            }
        };
    }

    /// <summary>只投影伺服器知道的固定欄位與有界值，避免將任意來源字串複製至稽核。</summary>
    private static string Project(TenantSettingValue row)
    {
        var version = "v" + row.Version.ToString(CultureInfo.InvariantCulture);
        if (row.Key == SettingKeys.PastoralStructure)
            return JsonSerializer.Serialize(PastoralLayerNamesView.FromStored(row));
        if (row.Key is not (SettingKeys.Blessing or SettingKeys.ChurchIdentity))
            return version;

        using var document = JsonDocument.Parse(row.Json, new JsonDocumentOptions { MaxDepth = 16 });
        var value = document.RootElement.GetProperty("value");
        if (row.Key == SettingKeys.ChurchIdentity)
            return ProjectChurchIdentity(row.Version, value);

        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("enabled", out var enabled))
            return version;
        if (value.TryGetProperty("attendanceReply", out _))
            return JsonSerializer.Serialize(BlessingSettingsView.FromStored(row));
        return enabled.ValueKind switch
        {
            JsonValueKind.True => version + " enabled=true",
            JsonValueKind.False => version + " enabled=false",
            _ => version
        };
    }

    /// <summary>依固定欄位組成有界 JSON。舊版缺欄或值不合稽核格式時保留空值，不抄寫原始內容。</summary>
    private static string ProjectChurchIdentity(int version, JsonElement value)
    {
        var name = ReadText(value, "churchName", 128);
        var color = ReadText(value, "themeColor", 7);
        var logo = ReadText(value, "logoVersion", 64);
        return JsonSerializer.Serialize(new
        {
            version,
            churchName = name,
            themeColor = color is { Length: 7 } && color[0] == '#' &&
                !color.AsSpan(1).ContainsAnyExcept(ColorDigits) ? color.ToUpperInvariant() : null,
            logoVersion = logo is { Length: 64 } && !logo.AsSpan().ContainsAnyExcept(DigestDigits) ? logo : null
        });
    }

    /// <summary>只讀取固定欄位的非空文字，限制字串長度並排除控制字元，使稽核輸出維持有界。</summary>
    private static string? ReadText(JsonElement value, string key, int maximumLength)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var property) ||
            property.ValueKind != JsonValueKind.String)
            return null;

        var text = property.GetString();
        return !string.IsNullOrWhiteSpace(text) && text.Length <= maximumLength && !text.Any(char.IsControl) ? text : null;
    }
}
