/*
檔案整體說明
目的與定位：FS 的離線檢視表產生器，將分層 schema 中已核准的 SchemaView 轉為公用
savedquery 所需的 FetchXml、LayoutXml 與 QueryType 純值候選。
主要流程：先以實體／欄位白名單核對檢視，再固定產生 QueryType 0 的公用檢視；grid
明列 D365 9.1 執行期必填的 icon 與 jump，jump 僅使用已核准的第一個顯示欄位。舊式 filter 欄位只產生 not-null 條件。typed conditions 在此重驗欄位型別、運算子及值後才序列化。
匯出 solution 的寬鬆 XSD 不能取代 savedquery Create 的執行期版面契約。特殊
QueryType 只能由既有資料庫元件更新，不能由本檔新建。所有 XML 均由 XDocument 建立，
不拼接未驗證的 XML 標記。
C-034 以兩個固定外連結顯示付款人教會，保留關聯缺漏的收費單，沒有授權判斷。
G3 固定以排班主鍵連結單筆父表，只篩本週日期；不投影父表的教會或任何人員資料。
信任邊界與生命週期：輸入是單次分層 parser 已驗證的純值，不包含業務資料、使用者輸入、
憑證或 SDK；輸出只存於呼叫端候選，沒有快取、背景工作或外部資源。
驗證方式：ViewDefinitionTests 驗證欄位白名單、FetchXml／LayoutXml 欄位及特殊檢視拒絕，
UiRuntimeLayoutContractTests 以獨立執行期子集重現缺必填屬性的 SDK 故障型別與錯碼；
這些離線結果不代表任何組織的 savedquery 已建立、啟用或發布。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>一次產生的公用檢視 XML 候選，不保存 SDK 或組織可變狀態。</summary>
internal sealed record GeneratedView(int QueryType, string FetchXml, string LayoutXml);

/// <summary>由分層 schema 產生安全、可重現的公用檢視定義。</summary>
internal static class ViewDefinitions
{
    /// <summary>驗證每個實體最多一個預設公用檢視。</summary>
    internal static bool ValidateDefaults(IReadOnlyList<SchemaView> views)
    {
        ArgumentNullException.ThrowIfNull(views);
        var defaults = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in views)
            if (view is null || view.IsDefault && !defaults.Add(view.Entity))
                throw new InvalidDataException("An entity has more than one default public view.");
        return true;
    }

    /// <summary>
    /// 產生 QueryType 0 的公用檢視；queryType 非零代表特殊檢視，只有既有 ID 更新路徑可用，
    /// 因此在產生新候選時直接拒絕。
    /// </summary>
    /// <param name="schema">已由 SchemaFiles.LoadForOrganization 驗證的組織 schema。</param>
    /// <param name="view">本次要產生的檢視純值。</param>
    /// <param name="queryType">D365 savedquery QueryType；新建只允許 0。</param>
    /// <param name="primaryId">正式 SDK metadata 的主鍵；純產生器測試未提供時使用標準邏輯主鍵名稱。</param>
    /// <param name="objectTypeCode">正式 SDK 物件類型；未提供的純 XML 模板省略，不硬編 account 代碼。</param>
    /// <returns>不含未驗證 XML 的純值檢視候選。</returns>
    internal static GeneratedView Generate(SchemaDefinition schema, SchemaView view, int queryType = 0,
        string? primaryId = null, int? objectTypeCode = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(view);
        if (queryType != 0)
            throw new InvalidDataException("Special savedquery types may only update an existing component.");

        var entity = schema.Entities.SingleOrDefault(candidate => candidate.LogicalName == view.Entity)
            ?? throw new InvalidDataException("View entity is not in the approved schema.");
        var fields = entity.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
        if (view.Columns is null || view.Columns.Count == 0 ||
            view.Columns.Any(column => !fields.Contains(column) && column is not ("createdon" or "modifiedon")) ||
            view.Columns.Distinct(StringComparer.Ordinal).Count() != view.Columns.Count ||
            view.Order is null || view.Order.Any(column => !fields.Contains(column) && column is not ("createdon" or "modifiedon")) ||
            view.Filter is null || view.Filter.Any(condition => !fields.Contains(condition) && condition is not ("createdon" or "modifiedon")))
            throw new InvalidDataException("View contains an unknown or invalid attribute.");

        SchemaFiles.ValidateViewConditions(view, entity, schema.ActivePhase);
        SchemaFiles.ValidateFeePayerChurchProjection(view, schema.ActivePhase);
        SchemaFiles.ValidateG3ServiceWeekProjection(schema, view);

        var fetchEntity = new XElement("entity", new XAttribute("name", entity.LogicalName));
        foreach (var column in view.Columns)
            fetchEntity.Add(new XElement("attribute", new XAttribute("name", column)));
        if (view.Filter.Count != 0)
        {
            var filter = new XElement("filter", new XAttribute("type", "and"));
            foreach (var attribute in view.Filter)
                filter.Add(new XElement("condition", new XAttribute("attribute", attribute), new XAttribute("operator", "not-null")));
            fetchEntity.Add(filter);
        }
        if (view.Conditions is { Count: > 0 })
        {
            var filter = new XElement("filter", new XAttribute("type", "and"));
            foreach (var condition in view.Conditions)
            {
                var element = new XElement("condition",
                    new XAttribute("attribute", condition.Attribute),
                    new XAttribute("operator", condition.Operator));
                if (condition.Operator == "in")
                    foreach (var value in condition.Values) element.Add(new XElement("value", value));
                else if (condition.Values.Count != 0)
                    element.Add(new XAttribute("value", condition.Values[0]));
                filter.Add(element);
            }
            fetchEntity.Add(filter);
        }
        foreach (var attribute in view.Order)
            fetchEntity.Add(new XElement("order", new XAttribute("attribute", attribute)));

        if (view.ShowFeePayerChurch)
        {
            // 付款人屬教會若取不到仍須保留根列，兩層都用外連且不加關聯過濾。
            fetchEntity.Add(new XElement("link-entity",
                new XAttribute("name", "contact"), new XAttribute("from", "contactid"),
                new XAttribute("to", "new_contact_new_fee"), new XAttribute("alias", "payer"),
                new XAttribute("link-type", "outer"),
                new XElement("link-entity",
                    new XAttribute("name", "account"), new XAttribute("from", "accountid"),
                    new XAttribute("to", "parentcustomerid"), new XAttribute("alias", "church"),
                    new XAttribute("link-type", "outer"),
                    new XElement("attribute", new XAttribute("name", "name")))));
        }

        if (view.ShowG3ServiceWeek)
            fetchEntity.Add(new XElement("link-entity",
                new XAttribute("name", "new_serviceschedule"), new XAttribute("from", "new_servicescheduleid"),
                new XAttribute("to", "new_servicescheduleid"), new XAttribute("alias", "schedule"),
                new XAttribute("link-type", "inner"),
                new XElement("attribute", new XAttribute("name", "new_servicedate")),
                new XElement("order", new XAttribute("attribute", "new_servicedate")),
                new XElement("filter", new XAttribute("type", "and"),
                    new XElement("condition", new XAttribute("attribute", "new_servicedate"), new XAttribute("operator", "this-week")))));

        var fetch = new XDocument(new XElement("fetch", fetchEntity));
        var row = new XElement("row", new XAttribute("name", "result"), new XAttribute("id", primaryId ?? entity.LogicalName + "id"));
        foreach (var column in view.Columns)
            row.Add(new XElement("cell", new XAttribute("name", column), new XAttribute("width", "150")));
        if (view.ShowFeePayerChurch)
            row.Add(new XElement("cell", new XAttribute("name", "church.name"), new XAttribute("width", "150")));
        if (view.ShowG3ServiceWeek)
            row.Add(new XElement("cell", new XAttribute("name", "schedule.new_servicedate"), new XAttribute("width", "150")));
        var layout = new XDocument(new XElement("grid",
            new XAttribute("name", "resultset"),
            objectTypeCode is { } code ? new XAttribute("object", code) : null,
            // runtime LayoutXmlValidator 要求兩者存在；不得依匯出 XSD 的 optional 誤判可省略。
            // Columns 已通過同組織白名單，取第一個顯示欄位不新增未核准的查詢欄或資料。
            new XAttribute("jump", view.Columns[0]),
            new XAttribute("select", "1"),
            new XAttribute("preview", "1"),
            new XAttribute("icon", "1"),
            row));
        return new GeneratedView(
            0,
            fetch.ToString(SaveOptions.DisableFormatting),
            layout.ToString(SaveOptions.DisableFormatting));
    }
}
