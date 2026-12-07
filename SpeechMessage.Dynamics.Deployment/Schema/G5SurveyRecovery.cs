/*
檔案整體說明
目的與定位：供部署工具對帳 goodshepherd20 第 13 階段首批中斷後留下的兩張問卷表外殼。
主要功能與流程：依固定首批標記、原始寫前指紋、精確剩餘計畫及雙來源證據重驗工作版與已發布狀態。
兩表完整 SDK 資料、正式主欄、型別、原生 UI、原有方案根及寫前既有表資料有任一不同即拒絕。
使用邊界與維護：固定組織及原批，不是通用續作機制。外層擁有同組織與測試環境鎖及單次 SDK 租約；
本檔借用同步讀取，僅保留當次有界快照及回執，不保存秘密、連線或業務列，也不建立背景工作。
續作標記非覆寫，首寫前取消或失敗會停止；寫入中斷後以同輪原件重新對帳，絕不重送。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>固定一次問卷中斷的續作證據與對帳規則。任何缺項或身分漂移都在第一筆續作送出前拒絕。</summary>
internal static class G5SurveyRecovery
{
    /// <summary>唯有固定 goodshepherd20 的專用套用命令可選此入口。</summary>
    internal const string Option = "13-survey-resume";
    /// <summary>初次送出標記的固定機器子目錄，續作只讀。</summary>
    internal const string FirstJournal = "g5-phase13-survey-first-goodshepherd20";
    /// <summary>續作另用獨立機器子目錄保存送出意圖，原件保持。</summary>
    internal const string ResumeJournal = "g5-phase13-survey-resume-goodshepherd20";
    /// <summary>雙來源驗證完成後精確 41 項計畫的語意指紋，禁止任意換 plan。</summary>
    internal const string RemainingSha256 = "310230B8DC8734861DDC109B9A360D4491C792621F37622DC0B1667CCB1F5659";
    /// <summary>固定兩來源回執的原始位元組雜湊，包含表、主欄、型別及 UI 身分。</summary>
    internal const string ReceiptSha256 = "0084C467A487D649BEF7820E3C46E9A32BFB93BFA804BB9C31C70FBFE58DFCA7";
    /// <summary>初次套用寫前既有發布目標的完整基準指紋，續作保留其所有值。</summary>
    internal const string OriginalWireSha256 = "18E6BD29004903ACD8F0BA0A547F1AFFCE510E036937CC082FD3EBBF9E9E11F1";
    private const string FirstMarkerSha256 = "0A00AE37078D29F02AAAB422C70E5A180E14FCD8EF05934B610F4FB37C54CD56";

    /// <summary>固定回執的一張外殼。其完整 SDK projection 雜湊同時約束已發布與工作版。</summary>
    internal sealed record Shell(string LogicalName, Guid EntityId, Guid PrimaryAttributeId, int ObjectTypeCode, string WireSha256)
    {
        /// <summary>轉為既有三表正規化使用的正式 owner，沒有暫存 GUID 或跨命令狀態。</summary>
        internal G4PlatformNativeAdditions.CreatedTable Owner => new(LogicalName, EntityId, ObjectTypeCode);
    }

    /// <summary>具名 UI 列以 ID、來源內的型別、所屬表與內容雜湊比較，不保留表單原文。</summary>
    internal sealed record UiRow(Guid Id, string Type, string Entity, string Hash);

    /// <summary>核定的雙來源回執，僅限本批已發布等值的兩張表。以固定原件雜湊鎖定所有欄位。</summary>
    internal sealed record Receipt(Guid OrganizationId, string FirstPlanSha256, string RemainingPlanSha256,
        string PublishedFingerprint, string WorkingFingerprint, IReadOnlyList<Shell> Tables,
        IReadOnlyList<UiRow> PublishedUi, IReadOnlyList<UiRow> WorkingUi, IReadOnlyList<Guid> PendingUi);

    /// <summary>操作區域的原始基準，SDK 連線與檔案串流由外層個別管理。</summary>
    internal sealed record Approval(SchemaSnapshot Before, SchemaPlan FirstPlan, Receipt Expected);

    /// <summary>同次驗證的 Core 根與 owner 清冊，供既有寫後差分守門保留原始識別。</summary>
    internal sealed record Confirmed(IReadOnlyList<Shell> Shells, IReadOnlyList<SchemaComponentState> Roots);

    /// <summary>
    /// 以受限目錄及原首批機器標記核對完全相同的回執。只讀，早於連線。需要另一個續作時須以新回執重審，
    /// 本入口並不覆寫標記、採用不同計畫或許可未知狀態。
    /// </summary>
    internal static Approval ReadApproval(string beforePath, SchemaPlan remaining, string shared, SchemaDefinition definition,
        OrganizationCatalog catalog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (remaining.Sha256 != RemainingSha256 ||
            remaining.Sha256 != SchemaFiles.HashValue(remaining with { Sha256 = "" }))
            throw new InvalidDataException("G5 survey recovery requires the exact residue plan.");
        var folder = Path.GetDirectoryName(beforePath)!;
        var firstPath = Path.Combine(folder, "survey-plan.json");
        var receiptPath = Path.Combine(folder, "phase13-residue-receipt.json");
        var marker = Path.Combine(shared, FirstJournal, "in-flight.json");
        SchemaDeploymentCli.EnsureNoLinks(firstPath);
        SchemaDeploymentCli.EnsureNoLinks(receiptPath);
        SchemaDeploymentCli.EnsureNoLinks(marker);
        UiMetadataBaselineFile.VerifySha256(marker, FirstMarkerSha256, ct);
        var receipt = SchemaFiles.ReadG5SurveyResidueReceipt(receiptPath);
        var first = SchemaFiles.ReadPlan(firstPath);
        var before = SchemaFiles.ReadBeforeSnapshot(beforePath);
        G5ProductPhase.RequireBaseline(before);
        SchemaPlanner.ValidatePlan(first, definition, before, catalog);
        G5ProductPhase.RequireFirstAdditions(first, before);
        if (receipt.OrganizationId != before.OrganizationId || receipt.FirstPlanSha256 != first.Sha256 ||
            receipt.RemainingPlanSha256 != remaining.Sha256 || receipt.WorkingFingerprint != remaining.Fingerprint ||
            receipt.PublishedFingerprint != receipt.WorkingFingerprint)
            throw new InvalidDataException("G5 survey recovery receipt is inconsistent with its original attempt.");
        G5ProductPhase.RequireResiduePlan(first, remaining, receipt.Tables.Select(table => table.Owner).ToArray());
        ct.ThrowIfCancellationRequested();
        return new(before, first, receipt);
    }

    /// <summary>
    /// 同一租約以本次工作版、重新取得的已發布版、兩表完整 SDK 純值及原生 UI 重驗。
    /// 所有檢查完成才交付清冊；線 C 外層鎖須涵蓋讀取、寫入、發布與最終讀回。
    /// </summary>
    internal static Confirmed ValidateReadback(IOrganizationService service, OrganizationDefinition target, SchemaDefinition definition,
        Approval approval, SchemaSnapshot working, CancellationToken ct)
    {
        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        var expected = approval.Expected;
        var owners = expected.Tables.Select(table => table.Owner).ToArray();
        RequireObservedMetadata(approval.Before, expected, working, published, ct);
        foreach (var shell in expected.Tables)
        {
            ct.ThrowIfCancellationRequested();
            var table = definition.Entities.Single(entity => entity.LogicalName == shell.LogicalName);
            var wire = UiMetadataPublicationGuard.Check(service, [shell.LogicalName], ct);
            UiMetadataPublicationGuard.RequireCreatedTable(wire, table, shell.EntityId, shell.PrimaryAttributeId);
            if (G4ProductPhase.ReadCreatedPlatformTable(wire, shell.LogicalName, shell.EntityId) != shell.Owner ||
                SchemaFiles.HashValue(wire.Values) != shell.WireSha256)
                throw new InvalidDataException("G5 survey recovery shell identity or wire metadata has changed.");
        }

        var ui = UiViewDeployment.ReadPublicationScope(service, expected.Tables.Select(table => table.LogicalName), ct);
        RequireUi(expected, ui, ct);
        return new(expected.Tables, owners.Select(owner => working.Components.Single(component =>
            component.Type == 1 && component.ObjectId == owner.EntityId && component.RootId is null)).ToArray());
    }

    /// <summary>前置都通過後落盤本次唯一的送出意圖。丟失回覆時保留檔案，後續呼叫不能重新建立。</summary>
    internal static void PersistAttempt(string directory, SchemaPlan remaining, SchemaPlan firstPlan)
    {
        SchemaDeploymentCli.EnsureNoLinks(directory);
        _ = SchemaFiles.WriteNew(directory, "in-flight.json", new
        {
            remaining.OrganizationId, PlanSha256 = remaining.Sha256, MetadataFingerprint = remaining.Fingerprint,
            OriginalPlanSha256 = firstPlan.Sha256, OriginalMetadataFingerprint = firstPlan.Fingerprint,
            OriginalReceiptSha256 = ReceiptSha256
        });
    }

    /// <summary>兩來源各自核對指紋。已發布版及工作版都從原基準逆轉兩張外殼所造成的原生增量。</summary>
    internal static void RequireObservedMetadata(SchemaSnapshot original, Receipt expected, SchemaSnapshot working,
        SchemaSnapshot published, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (working.OrganizationId != expected.OrganizationId || published.OrganizationId != expected.OrganizationId ||
            SchemaFiles.HashValue(working) != expected.WorkingFingerprint ||
            SchemaFiles.HashValue(published) != expected.PublishedFingerprint)
            throw new InvalidDataException("G5 survey recovery working or published metadata drifted.");
        var owners = expected.Tables.Select(table => table.Owner).ToArray();
        G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(original, published, owners, ct);
        G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(original, working, owners, ct);
    }

    /// <summary>兩來源各自比對全部具名 UI。僅接受原本的 20 列及零待發布，不從最新列重新定義基準。</summary>
    internal static void RequireUi(Receipt expected, UiViewScope current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (expected is not { PublishedUi.Count: 20, WorkingUi.Count: 20, PendingUi.Count: 0 } ||
            UiViewDeployment.Pending(current).Count != 0 ||
            !Matches(expected.PublishedUi, current.Published) || !Matches(expected.WorkingUi, current.Unpublished))
            throw new InvalidDataException("G5 survey recovery native UI changed after its receipt.");

        static bool Matches(IReadOnlyList<UiRow> rows, IReadOnlyList<UiViewState> values) =>
            rows.Select(row => row.Id).Distinct().Count() == 20 && values.Count == rows.Count &&
            rows.OrderBy(row => row.Id).SequenceEqual(values
                .Select(row => new UiRow(row.Id, row.Type, row.Entity, row.Hash)).OrderBy(row => row.Id));
    }

    /// <summary>續作不得替換或修改兩個已送 Core 根。原帳務及其餘根仍由共同差分守門逐列檢查。</summary>
    internal static void RequireOriginalRoots(Confirmed confirmed, SchemaSnapshot current)
    {
        foreach (var root in confirmed.Roots)
            if (current.Components.SingleOrDefault(component => component.Id == root.Id) != root)
                throw new InvalidDataException("G5 survey recovery replaced a previously accepted Core root.");
    }
}
