/*
 * 檔案整體說明
 * 目的與定位：界定 G2-0 產品結構批次的唯一測試複本、既有表範圍及部署前提。
 * 主要功能與流程：確認方案與固定組織身分，檢查已先建立的六個鍵欄和核定佈局依賴。
 * 正式欄位、鍵與檢視定義由 SchemaFiles 從固定產品清單解析。實際盤點沿用 LegacyKeyBackfill 的唯讀模式，
 * 規劃與套用都只在資料已具備唯一鍵資格時繼續。
 * 使用邊界與維護：僅借用命令的單次 SDK 租約，讀取上限及同步取消由既有盤點服務管理。
 * 只保留該次計數與中繼資料，沒有可變全域狀態、業務資料快取、背景工作或 SQL 入口。
 * 將錯誤交部署工具的共用診斷，透過合成及匯出測試核對範圍、鍵欄與只新增順序。
 */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Legacy;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>G2 產品批次的固定部署範圍及只讀先行條件。</summary>
internal static class G2ProductPhase
{
    /// <summary>明確選取完整 G2-0 清單的命令值，參與計畫結構雜湊。</summary>
    internal const string Option = "10";

    /// <summary>由唯讀匯出確認的測試複本正式 GUID，複本同名時仍需核對。</summary>
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>核定的五張新表，各依清單建立；未知新表不能進入本批次。</summary>
    internal static bool IsNewTable(string entity) => entity is
        "new_caretask" or "new_carelog" or "new_greetinglog" or "new_verse" or "new_gs2weeklysnapshot";

    /// <summary>G2-2 明列需要稽核的週報內容與提交時路徑欄位，其他欄位不得藉此放寬。</summary>
    internal static bool RequiresAuditField(string entity, string field) =>
        entity == "new_group_present_weekly_report" && field is
            "new_gs2presentcount" or "new_gs2newcomercount" or "new_gs2prayer" or "new_gs2notes" or
            "new_gs2expiresweek" or "new_gs2retentionstatus" or "new_nodepathsnapshot";

    /// <summary>前後兩次核定的 UI 流程共用同一方案；各階段只接受已知的其他階段根並保留其身分。</summary>
    internal static bool IsOtherUiPhase(SchemaDefinition definition, string entity) =>
        definition.PhaseScope switch
        {
            G5ProductPhase.Option => IsG1UiRoot(entity) || IsNewTable(entity) || entity == "new_fee" ||
                G3ProductPhase.IsViewRoot(entity) || G5ProductPhase.IsG4ViewRoot(entity),
            G3ProductPhase.Option => IsG1UiRoot(entity) || IsNewTable(entity) || entity == "new_fee",
            Option => IsG1UiRoot(entity) || G3ProductPhase.IsViewRoot(entity),
            G4ProductPhase.PlatformScope => IsG1UiRoot(entity) || IsNewTable(entity)
                || entity == "new_fee" || G3ProductPhase.IsViewRoot(entity),
            _ => definition.ActivePhase == 9 && (IsNewTable(entity) || entity == "new_fee" || G3ProductPhase.IsViewRoot(entity))
        };

    /// <summary>已核定的 G1 共用方案根，不允許任意既有表透過此條件進入方案。</summary>
    private static bool IsG1UiRoot(string entity) =>
        entity is "new_linechannel" or "new_tenantapplication" or "new_memberinvite" or "new_menuset"
            or "new_importjob" or "new_tenantsetting" or "new_pastoralnode" or "new_memberdraft" or "new_bulletin";

    /// <summary>核定的八張既有延伸表，account 和 contact 只提供查閱目標，沒有欄位可寫。</summary>
    internal static bool IsExistingExtension(string entity) => entity is
        "new_present_record" or "new_group_present_weekly_report" or "new_disciple_lessons" or "new_stor_lessons"
        or "new_registration_form" or "new_fee" or "new_dedication" or "new_dedication_booking";

    /// <summary>用完整目標結構快照核對同一複本及六個先行欄，避免在此批次順手新增缺失的鍵欄。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot)
    {
        if (snapshot.Organization != G2KeyColumnPhase.Organization || snapshot.OrganizationId != OrganizationId ||
            snapshot.Solutions.Count != 1)
            throw new InvalidDataException("G2 product phase requires the approved goodshepherd20 copy and solution.");
        foreach (var (table, _, field, _, length) in G2KeyColumnPhase.Columns)
        {
            var column = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == table)?
                .Fields.SingleOrDefault(item => item.LogicalName == field);
            if (column is not { Type: "string", Required: "None", Managed: false, Secured: false } ||
                column.MaxLength != length)
                throw new InvalidDataException($"G2 product phase requires the staged key field {table}.{field}.");
        }
        if (!snapshot.Entities.Any(entity => entity.LogicalName == "account") ||
            !snapshot.Entities.Any(entity => entity.LogicalName == "contact"))
            throw new InvalidDataException("G2 product phase requires the existing account and contact lookup targets.");
    }

    /// <summary>
    /// 規劃及套用前重新統計已發布的六欄。呼叫端獨占 SDK 租約並在套用時持鎖。
    /// 本方法只讀，任何缺欄、空值或衝突都停止，避免以結構命令自動回填資料。
    /// </summary>
    internal static void RequirePreparedRows(IOrganizationService service, CancellationToken cancellationToken)
    {
        var counts = LegacyKeyBackfill.Run(service, apply: false, cancellationToken);
        if (counts.Any(count => count.EmptyRows != 0 || count.Conflicts != 0))
            throw new InvalidDataException("G2 product phase requires all legacy key rows to be non-empty and conflict-free.");
    }
}
