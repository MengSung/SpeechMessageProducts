/*
檔案整體說明
目的與定位：在 G5-0 凍結可重播的結構定義索引，向 G5-2 傳遞各階段的正式 metadata 內容
及可重產 SHA-256；此清冊產生器不取得任何組織連線，不可作發布或身分授權。
主要功能與流程：從受信任載入器組成有序定義，逐階段輸出實體、欄、索引、檢視、表單、
選項值與 XML 模板摘要。phase 9 綁定與邀請緊接試用欄，階段 12 的平台與生命週期各用自己的正式定義。
使用邊界與維護：借用單次命令內的有界純值，輸出為無租約的字串；不讀業務列、認證、
秘密或真實回覆。沒有快取、背景工作、SQL 或寫入行為。呼叫端負責重播前的固定測試
複本核對與原始證據留存，不能從合成快照得出實機已部署。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Ui;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>組合此基底已提供的各期正式清單，並在同一份快照執行不可跳期的純值重播。</summary>
internal static class G5ReplayChecklist
{
    /// <summary>從規劃工具的作用域載入器產生清冊，兩份 G4 定義使用同一指定的測試複本。</summary>
    internal static string Render(string repositoryRoot) => Render(repositoryRoot,
        SchemaFiles.LoadG4PlatformPhase(repositoryRoot, G2KeyColumnPhase.Organization),
        SchemaFiles.LoadG4LifecyclePhase(repositoryRoot, G2KeyColumnPhase.Organization));

    /// <summary>明示輸入缺少時仍可盤點有資料的階段，但報表必須標出 G4 缺項。</summary>
    /// <param name="repositoryRoot">由 Host 選定的受信任工作樹。</param>
    /// <param name="platform">G4-0 核定平台七表及其公用檢視的純值。空值表示未取得。</param>
    /// <param name="lifecycle">G4-0 好牧人既有生命週期欄的純值。空值表示未取得。</param>
    internal static string Render(string repositoryRoot, SchemaDefinition? platform, SchemaDefinition? lifecycle)
    {
        var stages = ReadStages(repositoryRoot, platform, lifecycle);
        var text = new StringBuilder();
        foreach (var (title, definition) in stages)
        {
            text.Append("### ").Append(title).Append("\r\n\r\n");
            if (definition is null)
            {
                text.Append("G4-0 階段 12 尚未整合。本段無核定的元件明細及 SHA-256。\r\n\r\n");
                continue;
            }

            text.Append("結構定義 SHA-256 `").Append(SchemaFiles.Hash(definition)).Append("`。\r\n\r\n")
                .Append("| 實體 | 欄位及選項 | 替代索引鍵 |\r\n|---|---|---|\r\n");
            foreach (var entity in definition.Entities.OrderBy(entity => entity.LogicalName, StringComparer.Ordinal))
            {
                var activeFields = entity.Fields.Where(field => field.Phase <= definition.ActivePhase)
                    .OrderBy(field => field.LogicalName, StringComparer.Ordinal).Select(DescribeField);
                var keys = entity.Keys.OrderBy(key => key.LogicalName, StringComparer.Ordinal)
                    .Select(key => "`" + key.LogicalName + "`（" + string.Join("＋", key.Attributes) + "）");
                text.Append("| `").Append(entity.LogicalName).Append("` ").Append(Escape(entity.DisplayName)).Append(' ')
                    .Append(entity.IsNew ? entity.OwnershipType : "既有表增補").Append(" | ")
                    .Append(string.Join("、", activeFields)).Append(" | ").Append(string.Join("、", keys)).Append(" |\r\n");
            }

            text.Append("\r\n");
            foreach (var view in definition.Views.OrderBy(view => view.Entity, StringComparer.Ordinal).ThenBy(view => view.Name, StringComparer.Ordinal))
            {
                var xml = ViewDefinitions.Generate(definition, view);
                text.Append("- 檢視 `").Append(view.Entity).Append("` ").Append(Escape(view.Name))
                    .Append("，欄位 ").Append(string.Join("、", view.Columns))
                    .Append("。FetchXml／LayoutXml SHA-256 `").Append(Hash(xml.FetchXml)).Append("`／`")
                    .Append(Hash(xml.LayoutXml)).Append("`。\r\n");
            }
            foreach (var form in definition.Forms.OrderBy(form => form.Entity, StringComparer.Ordinal).ThenBy(form => form.Name, StringComparer.Ordinal))
            {
                var xml = FormXmlGenerator.Generate(definition, form, 1028);
                text.Append("- 主表單 `").Append(form.Entity).Append("` ").Append(Escape(form.Name))
                    .Append("，欄位 ").Append(string.Join("、", form.Tabs.SelectMany(tab => tab.Sections)
                        .SelectMany(section => section.Attributes)))
                    .Append("。LCID 1028 FormXml SHA-256 `").Append(Hash(xml)).Append("`。\r\n");
            }
            if (definition.Views.Count == 0 && definition.Forms.Count == 0)
                text.Append("本階段沒有宣告新增檢視或主表單。\r\n");
            text.Append("\r\n");
        }
        return text.ToString();
    }

    /// <summary>用固定測試複本的兩份正式 G4 定義，重播此基底已提供的各階段純值結構。</summary>
    internal static IReadOnlyList<SchemaPlan> ReplayMetadata(string repositoryRoot, SchemaSnapshot snapshot) =>
        ReplayMetadata(repositoryRoot,
            SchemaFiles.LoadG4PlatformPhase(repositoryRoot, G2KeyColumnPhase.Organization),
            SchemaFiles.LoadG4LifecyclePhase(repositoryRoot, G2KeyColumnPhase.Organization), snapshot);

    /// <summary>在同一固定複本的唯讀 metadata 逐階段執行規劃器，指出首個有差異或缺少 Active 鍵的階段。</summary>
    /// <param name="repositoryRoot">由 Host 選定的受信任工作樹。</param>
    /// <param name="platform">固定測試複本的 G4-0 平台定義，空值不得通過。</param>
    /// <param name="lifecycle">好牧人產品的 G4-0 生命週期定義，空值不得通過。</param>
    /// <param name="snapshot">同一個已驗測試複本的有界唯讀 metadata 快照。</param>
    /// <returns>已提供階段的計畫指紋。UI 真正發布須由部署 verify 擷取。</returns>
    internal static IReadOnlyList<SchemaPlan> ReplayMetadata(string repositoryRoot, SchemaDefinition? platform,
        SchemaDefinition? lifecycle, SchemaSnapshot snapshot)
    {
        if (platform is null || lifecycle is null)
            throw new InvalidDataException("Structure replay requires both integrated G4 scope definitions.");

        var stages = ReadStages(repositoryRoot, platform, lifecycle);
        var plans = new List<SchemaPlan>(stages.Length);
        foreach (var (title, definition) in stages)
        {
            SchemaPlan plan;
            try { plan = SchemaPlanner.Create(definition!, snapshot, DateTimeOffset.UnixEpoch); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException("Structure replay rejected " + title + ".", error);
            }
            if (plan.Operations.Count != 0 || plan.PendingKeys.Count != 0)
                throw new InvalidDataException("Structure replay has schema differences or inactive alternate keys in " + title + ".");
            plans.Add(plan);
        }
        return plans.AsReadOnly();
    }

    /// <summary>以正式階段順序重用各期載入器，保留已有 schema、UI 與範圍檢查。</summary>
    private static (string Title, SchemaDefinition? Definition)[] ReadStages(string root,
        SchemaDefinition? platform, SchemaDefinition? lifecycle)
    {
        if (platform is not null && platform.PhaseScope != G4ProductPhase.PlatformScope)
            throw new InvalidDataException("Billing stage does not describe the approved G4 platform scope.");
        if (lifecycle is not null && lifecycle.PhaseScope != G4ProductPhase.LifecycleScope)
            throw new InvalidDataException("Billing stage does not describe the approved G4 lifecycle scope.");
        if (platform is not null) G4ProductPhase.RequirePlatformScope(platform);
        if (lifecycle is not null) G4ProductPhase.RequireLifecycleScope(lifecycle);
        var first = SchemaFiles.LoadForOrganization(root, G2KeyColumnPhase.Organization);
        var second = SchemaFiles.LoadG1SecondBatch(root);
        var trial = G1SecondBatch.ExtendTrialStage(second);
        return
        [
            ("G1-0b 第 9 階段", first),
            ("G1-0b 第 9 階段第二批", second),
            ("G1 試用階段欄", trial),
            ("G1 第 9 階段綁定與邀請", G1BindingInvitePhase.Extend(trial)),
            ("G2-0 第 10 階段六欄先行", G2KeyColumnPhase.Create()),
            ("G2-0 第 10 階段產品批次", SchemaFiles.LoadG2ProductPhase(root)),
            ("G3-0 第 11 階段", SchemaFiles.LoadG3ProductPhase(root)),
            ("G4-0 第 12 階段平台帳務", platform),
            ("G4-0 第 12 階段生命週期選項", lifecycle),
            ("G5-0 第 13 階段", SchemaFiles.LoadG5ProductPhase(root))
        ];
    }

    /// <summary>清冊中的欄名、明確限制與選項碼保留正式定義，也不納入實際資料。</summary>
    private static string DescribeField(SchemaField field)
    {
        var details = new List<string> { field.Type };
        if (field.MaxLength != 0) details.Add(field.MaxLength.ToString(CultureInfo.InvariantCulture));
        if (field.Minimum is int minimum && field.Maximum is int maximum)
            details.Add(FormattableString.Invariant($"{minimum}–{maximum}"));
        if (field.Target.Length != 0) details.Add(field.Target);
        if (field.Behavior.Length != 0) details.Add(field.Behavior + "/" + field.Format);
        if (field.Required) details.Add("必填");
        if (field.Secured) details.Add("欄位安全");
        if (field.RequiresAudit) details.Add("欄位稽核");
        if (field.Options.Count != 0)
            details.Add(string.Join("／", field.Options.Select(option =>
                option.Value.ToString(CultureInfo.InvariantCulture) + " " + Escape(option.Label))));
        return "`" + field.LogicalName + "`（" + string.Join("，", details) + "）";
    }

    /// <summary>固定模板 SHA-256 取標準 UTF-8，與實機識別綁定另由 UI 工具核對。</summary>
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>正規化靜態清冊標籤中的表管線，不將 label 誤用為欄位身分。</summary>
    private static string Escape(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);
}
