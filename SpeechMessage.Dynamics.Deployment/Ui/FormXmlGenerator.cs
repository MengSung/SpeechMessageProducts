/*
檔案整體說明

目的與定位：本檔是 SpeechMessage.Dynamics.Deployment 的純函式 FormXml 產生器，將已核定的新實體表單 manifest 與 schema 欄位定義轉成 D365 9.1 多分頁主表單 XML 候選。
主要功能與流程：先確認唯一目標為 new_ 新實體、LCID 有效、表單名稱合法、tab／section／欄位清單有序且身份唯一，並逐一核對欄位存在、處於作用階段及型別受支援；主要名稱欄必須是第一個控制項，各 section 依宣告欄數分列，所有標題和欄位標籤使用組織 LCID。
輸入輸出與依賴：呼叫端提供 SchemaDefinition、FormManifest 與目標組織語言 LCID；本檔只使用純資料與 System.Xml.Linq 建構 XML，回傳無宣告且序列化格式固定的 XML 字串，不呼叫 SDK、不讀寫組織或檔案。
使用邊界與不變條件：產生結果僅供新實體主表單使用；既有實體及不完整、未知、停用或重複欄位一律 fail closed。SchemaFiles 的完整組織與 layer 驗證仍是部署入口前置，本產生器另自行驗證會直接影響 XML 安全與正確性的必要條件。
生命週期與失敗處理：所有節點、欄位投影與字串均屬單次呼叫區域資料，沒有快取、連線、使用者狀態或持續資源；輸入失效、LCID 無效或輸出到達 1 MiB 讀取上限時丟出例外，不發布部分結果。
維護驗證：欄位控制項型別與 D365 FormXml 結構由 FormXmlGeneratorTests 的位元組穩定、拒絕矩陣、主要名稱欄與輸出大小斷言保護。離線測試不代表 D365 已建立或讀回；仍須執行 LiveGS2 實機驗收。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Ui;

/// <summary>依經驗證的 schema 與表單 manifest 建立供新 Dataverse 實體使用的有序分頁主表單 XML；本類別不執行 I/O 或部署。</summary>
internal static class FormXmlGenerator
{
    private const int MaximumFormXmlBytes = 1_048_576;
    private const int MaximumAttributes = 128;

    private const string TextControl = "{4273EDBD-AC1D-40D3-9FB2-095C621B552D}";
    private const string MemoControl = "{E0DECE4B-6FC8-4A8F-A065-082708572369}";
    private const string IntegerControl = "{C6D124CA-7EDA-4A60-AEA9-7FB8D318B68F}";
    private const string ChoiceControl = "{3EF39988-22BB-4F0B-BBBE-64B5A3748AEE}";
    private const string LookupControl = "{270BD3DB-D9AF-4782-9025-509E298DEC0A}";
    private const string DateTimeControl = "{5B773807-9FB2-42DB-97C3-7A91EFF8ADFF}";

    private static readonly Dictionary<string, string> ControlClassIds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["string"] = TextControl,
            ["memo"] = MemoControl,
            ["integer"] = IntegerControl,
            ["choice"] = ChoiceControl,
            ["lookup"] = LookupControl,
            ["datetime"] = DateTimeControl
        };

    /// <summary>
    /// 依 schema 的單一新實體與 manifest 欄位順序產生有界、可重複的 FormXml。
    /// 主要名稱欄位固定顯示在第一列，manifest 不得省略此正式欄位。
    /// </summary>
    /// <param name="schema">本次部署操作擁有的完整結構定義，實體及欄位身份必須唯一。</param>
    /// <param name="form">新實體表單候選，含 entity、name 與有序欄位邏輯名稱。</param>
    /// <param name="languageCode">目標 Dataverse 組織的有效語言 LCID。</param>
    /// <returns>無 XML 宣告、序列化格式固定且小於 1 MiB 的 FormXml 字串。</returns>
    /// <exception cref="ArgumentNullException">必要輸入為 null。</exception>
    /// <exception cref="InvalidDataException">表單目標、欄位、語言代碼或輸出不符合部署契約。</exception>
    internal static string Generate(SchemaDefinition schema, FormManifest form, int languageCode)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(form);

        if (languageCode is <= 0 or > 65535)
            throw new InvalidDataException("Invalid form language code.");
        try
        {
            _ = CultureInfo.GetCultureInfo(languageCode);
        }
        catch (CultureNotFoundException exception)
        {
            throw new InvalidDataException("Invalid form language code.", exception);
        }

        if (!IsValidLogicalName(form.Entity) || !IsValidLabel(form.Name)
            || form.Tabs is null || form.Tabs.Count is < 1 or > 8)
            throw new InvalidDataException("Invalid form manifest.");
        if (schema.ActivePhase is < 1 or > SchemaDefinition.MaximumPhase || schema.Entities is null || schema.Entities.Any(entity => entity is null))
            throw new InvalidDataException("Schema entity list is invalid.");

        var matchingEntities = schema.Entities.Where(entity => entity.LogicalName == form.Entity).ToArray();
        if (matchingEntities.Length != 1 || !matchingEntities[0].IsNew)
            throw new InvalidDataException("Form generation requires exactly one new schema entity.");

        var entity = matchingEntities[0];
        if (entity.Fields is null || !IsValidLogicalName(entity.PrimaryName))
            throw new InvalidDataException("Schema entity fields or primary name are invalid.");

        var availableFields = new Dictionary<string, SchemaField>(StringComparer.Ordinal);
        foreach (var field in entity.Fields)
        {
            if (field is null || !IsValidLogicalName(field.LogicalName)
                || !availableFields.TryAdd(field.LogicalName, field))
                throw new InvalidDataException("Schema contains an invalid or duplicate attribute.");
        }

        if (!availableFields.TryGetValue(entity.PrimaryName, out var primaryName)
            || primaryName.Type != "string" || primaryName.Phase > schema.ActivePhase)
            throw new InvalidDataException("Schema primary name attribute is unavailable.");

        var requestedFields = new List<SchemaField>();
        var requestedNames = new HashSet<string>(StringComparer.Ordinal);
        var tabNames = new HashSet<string>(StringComparer.Ordinal);
        var primaryNameIsFirst = false;
        foreach (var tab in form.Tabs)
        {
            if (tab is null || !IsValidFormElementName(tab.Name) || !IsValidLabel(tab.Label)
                || !tabNames.Add(tab.Name) || tab.Sections is null || tab.Sections.Count is < 1 or > 8)
                throw new InvalidDataException("Form tab manifest is invalid.");

            var sectionNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in tab.Sections)
            {
                if (section is null || !IsValidFormElementName(section.Name) || !IsValidLabel(section.Label)
                    || !sectionNames.Add(section.Name) || section.Columns is < 1 or > 4
                    || section.Attributes is null || section.Attributes.Count is < 1 or > 64)
                    throw new InvalidDataException("Form section manifest is invalid.");

                foreach (var attribute in section.Attributes)
                {
                    if (requestedFields.Count >= MaximumAttributes || !IsValidLogicalName(attribute)
                        || !requestedNames.Add(attribute) || !availableFields.TryGetValue(attribute, out var field)
                        || field.Phase > schema.ActivePhase || !ControlClassIds.ContainsKey(field.Type))
                        throw new InvalidDataException("Form manifest contains an unknown, inactive, duplicate, or unsupported attribute.");

                    if (requestedFields.Count == 0)
                        primaryNameIsFirst = attribute == entity.PrimaryName;
                    requestedFields.Add(field);
                }
            }
        }

        if (!primaryNameIsFirst || requestedFields.Count == 0)
            throw new InvalidDataException("Form manifest must place the new entity primary name first.");
        if (!IsValidLabel(primaryName.DisplayName) || requestedFields.Any(field => !IsValidLabel(field.DisplayName)))
            throw new InvalidDataException("Schema contains an invalid form attribute label.");

        var document = CreateDocument(form, availableFields, languageCode);
        var xml = document.ToString(SaveOptions.DisableFormatting);
        if (Encoding.UTF8.GetByteCount(xml) >= MaximumFormXmlBytes)
            throw new InvalidDataException("Generated form XML exceeds the supported size limit.");
        return xml;
    }

    /// <summary>以 manifest 順序建立 form/tab/section/row/cell/control 樹；所有文字由 XML API 逸出。</summary>
    private static XDocument CreateDocument(FormManifest form, IReadOnlyDictionary<string, SchemaField> fields, int languageCode)
    {
        var tabs = form.Tabs.Select(tab => new XElement("tab",
            new XAttribute("name", tab.Name),
            new XAttribute("id", StableElementId(form.Entity, "tab", tab.Name)),
            new XAttribute("IsUserDefined", "1"),
            new XAttribute("showlabel", "true"),
            CreateLabels(tab.Label, languageCode),
            new XElement("columns",
                new XElement("column",
                    new XAttribute("width", "100%"),
                    new XElement("sections", tab.Sections.Select(section =>
                        CreateSection(form.Entity, section, fields, languageCode)))))));

        return new XDocument(
            new XElement("form",
                new XAttribute("shownavigationbar", "true"),
                new XElement("tabs", tabs)));
    }

    /// <summary>依 section 宣告的欄數分組欄位，保留 manifest 的 tab、section 與控制項順序。</summary>
    private static XElement CreateSection(string entity, FormSectionManifest section,
        IReadOnlyDictionary<string, SchemaField> fields, int languageCode)
    {
        var rows = section.Attributes
            .Select(attribute => fields[attribute])
            .Chunk(section.Columns)
            .Select(rowFields => new XElement("row", rowFields.Select(field =>
                new XElement("cell",
                    new XAttribute("id", StableElementId(entity, "cell", field.LogicalName)),
                    new XAttribute("showlabel", "true"),
                    new XAttribute("locklevel", "0"),
                    CreateLabels(field.DisplayName, languageCode),
                    new XElement("control",
                        new XAttribute("id", field.LogicalName),
                        new XAttribute("classid", ControlClassIds[field.Type]),
                        new XAttribute("datafieldname", field.LogicalName))))));

        return new XElement("section",
            new XAttribute("name", section.Name),
            new XAttribute("id", StableElementId(entity, "section", section.Name)),
            new XAttribute("showlabel", "true"),
            new XAttribute("columns", section.Columns),
            new XAttribute("layout", "varwidth"),
            CreateLabels(section.Label, languageCode),
            new XElement("rows", rows));
    }

    /// <summary>以固定結構建立指定 LCID 的 label，並由 LINQ to XML 逸出繁中與特殊字元。</summary>
    private static XElement CreateLabels(string text, int languageCode) => new("labels",
        new XElement("label",
            new XAttribute("description", text),
            new XAttribute("languagecode", languageCode)));

    /// <summary>依 entity 與欄位穩定產生 cell GUID，避免相同部署重排或隨機改變 XML。</summary>
    private static string StableElementId(string entity, string elementType, string logicalName)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(entity + "." + elementType + "." + logicalName));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, guidBytes.Length).CopyTo(guidBytes);
        guidBytes[7] = (byte)((guidBytes[7] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return $"{{{new Guid(guidBytes).ToString().ToUpperInvariant()}}}";
    }

    /// <summary>邏輯身份僅接受 new_ 前綴與 D365 安全 ASCII 字元，不把外來文字放入控制項名稱。</summary>
    private static bool IsValidLogicalName(string? value) =>
        value is { Length: >= 6 and <= 100 } && value.StartsWith("new_", StringComparison.Ordinal)
        && value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    /// <summary>版面節點採用 schema loader 相同的 ASCII 小寫識別字規則。</summary>
    private static bool IsValidFormElementName(string? value) =>
        value is { Length: >= 1 and <= 64 } && value[0] is >= 'a' and <= 'z'
        && value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    /// <summary>label 有界且不含控制字元；實際 XML 逸出由 XElement 負責。</summary>
    private static bool IsValidLabel(string? value) =>
        value is { Length: > 0 and <= 200 } && !value.Any(char.IsControl);
}
