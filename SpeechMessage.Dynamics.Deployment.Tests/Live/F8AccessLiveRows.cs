/*
檔案整體說明
目的與定位：F8 實機測試的寫前能力閘與精確清理候選。僅支援該案例自有的角色權限、角色指派與稽核列，
不提供角色、會友、租戶或其他產品資料的一般刪除。
主要功能與流程：核對三張已發布表的主鍵欄名及樂觀併行能力；清理時逐一比對獨立確認的正式主鍵、
單筆完整 SDK 投影、角色與會友的同租戶關係，以及權限鍵或完整稽核快照。只用該列的版本建立條件刪除。
使用邊界與維護：編排者先核對測試組織、F12 租戶及寫前清冊，持組織鎖，在新鮮且各自 TopCount=2 的精確
查詢中投影必要欄位（目標含 versionnumber），獨占此次查詢結果直到返回。目標版本只保護目標列，
不鎖住父列；編排者須在同一受控寫入窗口驗證父列、送出及讀回，並負責 SDK 的取消、逾時、排空
與釋放。此檔不做 I/O 或保留 SDK 列、連線或可變共享狀態；呼叫端只可在該次作業持有已分離候選。
失敗與驗證：不明能力、缺列、多列、越界或資料失配都拒絕；日誌只可記固定失敗分類，不回顯資料，
不改用無條件刪除。合成 SDK 測試檢查負向路徑及候選是否攜帶原版本，不代表完成實機刪除。
*/
using System;
using System.Globalization;
using System.IO;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只在精確證明屬於本輪 F8 測試時形成清理候選，不直接執行寫入。</summary>
internal static class F8AccessLiveRows
{
    private const string PermissionTable = "new_rolepermission";
    private const string AssignmentTable = "new_roleassignment";
    private const string AuditTable = "new_auditentry";

    /// <summary>本輪稽核的預期持久快照，由編排者獨立指定，不能由待驗證的回傳列重建。</summary>
    /// <param name="Tenant">由 F12 與測試組織驗證的本輪租戶正式 Account 主鍵。</param>
    /// <param name="Event">本輪事先指定的事件鍵，與租戶組成唯一鍵，但不是稽核列 ID。</param>
    /// <param name="Actor">事先確認屬於租戶的操作者 Contact 正式主鍵，另核對當次父 lookup。</param>
    /// <param name="SubjectEntity">本輪測試所指定的受修改資料表，不得採用 SDK 待驗列提供的值。</param>
    /// <param name="Subject">本輪已知受修改資料的正式主鍵，並非事件鍵或稽核列 ID。</param>
    /// <param name="Field">本輪寫入時指定的欄位識別。</param>
    /// <param name="Before">預期已遮罩的持久前值或 null，不得傳入原始秘密。</param>
    /// <param name="After">預期已遮罩的持久後值或 null，不得傳入原始秘密。</param>
    /// <param name="Correlation">本輪事先指定的有界關聯碼，不含個資或憑證。</param>
    /// <param name="At">寫入時事先指定的時間點；比對使用 UTC 整秒，不受執行機器時區影響。</param>
    internal sealed record AuditSnapshot(Guid Tenant, Guid Event, Guid Actor, string SubjectEntity, Guid Subject,
        string Field, string? Before, string? After, string Correlation, DateTimeOffset At);

    /// <summary>
    /// 三張目標表都必須以本輪已驗組織、排除未發布設定的 metadata 回讀證明支援條件刪除。
    /// 編排者應在寫入前呼叫；欄位缺省或 false 皆不可用，也不可自行部署或改採不帶版本的清理。
    /// </summary>
    internal static void RequirePublishedDeleteSupport(EntityMetadata? permission, EntityMetadata? assignment, EntityMetadata? audit)
    {
        RequirePublished(permission, PermissionTable);
        RequirePublished(assignment, AssignmentTable);
        RequirePublished(audit, AuditTable);
    }

    /// <summary>
    /// 先核對角色正式主鍵及租戶，再確認權限的完整業務鍵與指定子列主鍵；不按顯示名稱刪除。
    /// 成功時只回傳附當次版本的 SDK 候選，不保留列或查詢物件。
    /// </summary>
    internal static DeleteRequest CreatePermissionDelete(EntityCollection? rows, EntityCollection? roles, Guid id, Guid tenant, Guid role,
        string feature, int operation, int scope)
    {
        RequireParentAccount(roles, "new_role", role, "new_tenantid", tenant);
        Entity row = RequireRow(rows, PermissionTable, id);
        if (!BoundedText(feature, 64) || operation is < 100000000 or > 100000003 || scope is < 100000000 or > 100000002 ||
            !ReferenceMatches(row, "new_roleid", "new_role", role) || !TextMatches(row, "new_feature", feature) ||
            !ChoiceMatches(row, "new_operation", operation) || !ChoiceMatches(row, "new_scope", scope))
            throw Rejected();
        return ConditionalDelete(row, PermissionTable, id);
    }

    /// <summary>
    /// 角色與會友必須各自有正式身分並回掛本輪租戶，指派列的兩端也必須同時匹配。
    /// 任一端未證明不會發布部分候選，故不能用來清理跨租戶指派。
    /// </summary>
    internal static DeleteRequest CreateAssignmentDelete(EntityCollection? rows, EntityCollection? roles, EntityCollection? contacts,
        Guid id, Guid tenant, Guid role, Guid contact)
    {
        RequireParentAccount(roles, "new_role", role, "new_tenantid", tenant);
        RequireParentAccount(contacts, "contact", contact, "parentcustomerid", tenant);
        Entity row = RequireRow(rows, AssignmentTable, id);
        if (!ReferenceMatches(row, "new_roleid", "new_role", role) || !ReferenceMatches(row, "new_contactid", "contact", contact))
            throw Rejected();
        return ConditionalDelete(row, AssignmentTable, id);
    }

    /// <summary>
    /// 以獨立正式稽核主鍵定位單筆資料，再核對完整事件鍵、操作者、主體、遮罩結果、關聯及 UTC 整秒。
    /// 必須投影所有稽核欄位；只有前後值可為 null，因 SDK 會省略 null 欄位。
    /// </summary>
    internal static DeleteRequest CreateAuditDelete(EntityCollection? rows, EntityCollection? contacts, Guid id, AuditSnapshot? expected)
    {
        if (expected is null || expected.Event == Guid.Empty || expected.Subject == Guid.Empty ||
            !BoundedText(expected.SubjectEntity, 128) || !BoundedText(expected.Field, 128) || !BoundedText(expected.Correlation, 128) ||
            expected.Before is { Length: 0 or > 4000 } || expected.After is { Length: 0 or > 4000 } ||
            expected.At.UtcDateTime.Year < 1753)
            throw Rejected();
        RequireParentAccount(contacts, "contact", expected.Actor, "parentcustomerid", expected.Tenant);
        Entity row = RequireRow(rows, AuditTable, id);
        if (!ReferenceMatches(row, "new_tenantid", "account", expected.Tenant) ||
            !ReferenceMatches(row, "new_actorcontactid", "contact", expected.Actor) ||
            !TextMatches(row, "new_name", "Audit") || !TextMatches(row, "new_eventid", expected.Event.ToString("D")) ||
            !TextMatches(row, "new_entity", expected.SubjectEntity) || !TextMatches(row, "new_recordid", expected.Subject.ToString("D")) ||
            !TextMatches(row, "new_field", expected.Field) || !TextMatches(row, "new_correlationid", expected.Correlation) ||
            !TextMatches(row, "new_before", expected.Before) || !TextMatches(row, "new_after", expected.After) ||
            !AuditTimeMatches(row, expected.At))
            throw Rejected();
        return ConditionalDelete(row, AuditTable, id);
    }

    /// <summary>對照固定 F8 表名與對應主鍵欄位；缺少明確支援值，整輪預檢失敗。</summary>
    private static void RequirePublished(EntityMetadata? metadata, string table)
    {
        if (metadata is null || metadata.LogicalName != table || metadata.PrimaryIdAttribute != table + "id" ||
            metadata.IsOptimisticConcurrencyEnabled is not true)
            throw new InvalidDataException("F8 live conditional delete capability is not proved.");
    }

    /// <summary>查詢結果須完整且唯一；主鍵欄位與 SDK 外層 Id 均須對應獨立預期的非空正式 GUID。</summary>
    private static Entity RequireRow(EntityCollection? rows, string table, Guid id)
    {
        if (id == Guid.Empty || rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
            (!string.IsNullOrEmpty(rows.EntityName) && rows.EntityName != table))
            throw Rejected();
        Entity row = rows.Entities[0];
        if (row is null || row.LogicalName != table || row.Id != id ||
            !row.Attributes.TryGetValue(table + "id", out object? primary) || primary is not Guid actual || actual != id)
            throw Rejected();
        return row;
    }

    /// <summary>角色或會友只作範圍證據；其正式父 lookup 必須指向先前已確認的本輪 Account。</summary>
    private static void RequireParentAccount(EntityCollection? rows, string table, Guid id, string field, Guid tenant)
    {
        if (!ReferenceMatches(RequireRow(rows, table, id), field, "account", tenant))
            throw Rejected();
    }

    /// <summary>以正式 Id 和 lookup 邏輯名比對，不接受顯示名稱、近似型別或空參考。</summary>
    private static bool ReferenceMatches(Entity row, string field, string target, Guid id) =>
        id != Guid.Empty && row.Attributes.TryGetValue(field, out object? actual) &&
        actual is EntityReference reference && reference.LogicalName == target && reference.Id == id;

    /// <summary>選項必須來自正確的 SDK 型別，避免把裸整數或缺少欄位解讀為權限。</summary>
    private static bool ChoiceMatches(Entity row, string field, int expected) =>
        row.Attributes.TryGetValue(field, out object? actual) && actual is OptionSetValue option && option.Value == expected;

    /// <summary>精確比較持久文字，不做文化或大小寫轉換；錯誤型別不得當成省略的 null。</summary>
    private static bool TextMatches(Entity row, string field, string? expected)
    {
        row.Attributes.TryGetValue(field, out object? actual);
        return actual switch
        {
            null => expected is null,
            string text => string.Equals(text, expected, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>只檢查編排者輸入的非空字串及 schema 容量，不將其視為租戶或列身分的證明。</summary>
    private static bool BoundedText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max;

    /// <summary>
    /// 先將預期時刻向下量化至 UTC 整秒。SDK 的 Unspecified ticks 可代表 UTC，但拒絕 Local 或亞秒讀回，
    /// 使清理不能掩蓋本輪要求驗證的持久時間精度回歸。
    /// </summary>
    private static bool AuditTimeMatches(Entity row, DateTimeOffset expected)
    {
        long ticks = expected.UtcTicks;
        long wholeSecond = ticks - ticks % TimeSpan.TicksPerSecond;
        return row.Attributes.TryGetValue("new_at", out object? actual) &&
            actual is DateTime time && time.Kind != DateTimeKind.Local && time.Ticks == wholeSecond;
    }

    /// <summary>只取正規正數 RowVersion 原文；不從其他欄位補值，也絕不退回無條件刪除。</summary>
    private static DeleteRequest ConditionalDelete(Entity row, string table, Guid id)
    {
        string? version = row.RowVersion;
        if (version is not { Length: >= 1 and <= 20 } || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) || parsed == 0)
            throw Rejected();

        return new DeleteRequest
        {
            Target = new EntityReference(table, id) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>固定分類協助停止及保留待核證據，例外不附帶任何實際列、版本或作用域值。</summary>
    private static InvalidDataException Rejected() => new("F8 live record ownership or row version is not proved.");
}
