/*
 * 檔案整體說明
 * 目的與定位：G3-4 解析線 C 提供的固定 GS-D8 假別範本，並把版本化暫定範本交權威側冪等保存。
 * 主要功能與流程：完整讀取並檢查 schema、GS-D8 v1/v2 來源版本、暫定狀態、員工資格、教會確認標記、正式代碼／版次與重複鍵，
 * 再以型別化規則傳給權威介面。現行 v1 全為暫定範本，權威可保存版本但不可將它們視為有效政策或可用選項。
 * 使用邊界與維護：只接受組件內固定名稱及明確支援的 v1／v2 來源外框。v2 法規數值只保留原始 provisional 規則，
 * 不由 parser 解釋或啟用。缺來源、資格不符、確認閘門不完整或重複鍵時拒絕整份清冊；不推定假別或政策。
 * 資源及驗證：一次資源流及 JSON 文件驗完即釋放，資料端接獨立快照，沒有背景工作或跨教會共享輸入。
 * 測試使用合成清冊驗缺件、版本、重複鍵及同案重送；實際 D365 僅由通過權威交易的 adapter 寫入。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>GS-D8 範本目前可解析的確認狀態；未經教會確認的列不得成為可用政策。</summary>
public enum LeaveTypeDefaultStatus
{
    /// <summary>型別由非 parser 呼叫端建立或未驗證，不能寫入權威資料層。</summary>
    Unverified = 0,

    /// <summary>範本要求教會確認，尚無法據以啟用或計算額度。</summary>
    PendingChurchConfirmation = 1,

    /// <summary>教會已透過獨立核定流程確認規則；固定 GS-D8 v1／v2 parser 不會自行產生此狀態。</summary>
    Confirmed = 2
}

/// <summary>將原始規則 JSON 解為不可變型別，避免消費端從未驗證字串推定適用範圍或生效狀態。</summary>
/// <param name="Status">範本目前的核定狀態。</param>
/// <param name="EmployeeOnly">是否只限具員工資格者。</param>
/// <param name="EligibilityField">員工資格由伺服器讀取的正式欄位名稱。</param>
/// <param name="EligibilityValue">欄位須符合的明確值。</param>
/// <param name="ChurchConfirmationRequired">啟用前是否必須取得教會確認。</param>
/// <param name="EntitlementValuesPendingConfirmation">是否尚未提供可用於額度計算的核定數值。</param>
public sealed record LeaveTypeDefaultRules(LeaveTypeDefaultStatus Status, bool EmployeeOnly, string EligibilityField,
    bool EligibilityValue, bool ChurchConfirmationRequired, bool EntitlementValuesPendingConfirmation)
{
    /// <summary>未經 parser 核驗的向後相容建構值，初始化入口必須拒絕此狀態。</summary>
    public static LeaveTypeDefaultRules Unverified { get; } = new(LeaveTypeDefaultStatus.Unverified,
        EmployeeOnly: false, EligibilityField: string.Empty, EligibilityValue: false,
        ChurchConfirmationRequired: false, EntitlementValuesPendingConfirmation: false);
}

/// <summary>權威同教會假別範本，保留固定來源值，並以型別規則描述其適用及啟用狀態。</summary>
/// <param name="Code">固定假別代碼，符合 new_leavetype 長度限制。</param>
/// <param name="Version">本次權威版本，與教會及代碼構成唯一鍵。</param>
/// <param name="Name">經核定的顯示名稱。</param>
/// <param name="EffectiveFrom">依來源解釋的教會日期，無 UTC 猜測。</param>
/// <param name="RulesJson">權威核定的規則，需由 adapter 解析並重驗其版本後再使用。</param>
public sealed record LeaveTypeDefault(string Code, int Version, string Name, DateTime EffectiveFrom, string RulesJson)
{
    /// <summary>由固定 GS-D8 parser 建立的規則投影；自行建構的型別預設為未驗證。</summary>
    public LeaveTypeDefaultRules Rules { get; init; } = LeaveTypeDefaultRules.Unverified;
}

/// <summary>GS-D8 版本化範本的唯一耐久 owner，保存時保留待確認狀態且不得自行啟用政策。</summary>
public interface ILeaveTypeDefaultAuthority
{
    /// <summary>
    /// 按教會、代碼、版次冪等建立或核對固定範本。待確認規則可被保存，但不可轉成已生效政策或選項。
    /// 不同內容的既有同鍵列必須拒絕；回覆遺失只讀原鍵，不另建第二份。
    /// </summary>
    Task EnsureInitializedAsync(LeaveActorScope actor, IReadOnlyList<LeaveTypeDefault> templates, CancellationToken cancellationToken);
}

/// <summary>一次經 F8 授權的明確初始化操作讀取固定清冊，保存暫定版次但不自動啟用假別。</summary>
public sealed class LeaveTypeDefaults(ILeaveTypeDefaultAuthority authority)
{
    private const string ResourceName = "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json";
    private const int MaximumBytes = 65_536;

    /// <summary>Host 啟動時只核對同一組件的固定資源是否存在，不讀任何教會資料。</summary>
    public static bool HasEmbeddedSource => typeof(LeaveTypeDefaults).Assembly.GetManifestResourceInfo(ResourceName) is not null;

    /// <summary>由固定主機的 F8 已驗管理流程呼叫；權威會再次核對租戶、F8 與同工。缺資源不進入資料層。</summary>
    public Task InitializeAsync(LeaveActorScope actor, CancellationToken cancellationToken)
    {
        actor.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = typeof(LeaveTypeDefaults).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The approved leave type defaults are unavailable.");
        if (stream.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("The approved leave type defaults exceed their bounds.");
        var buffer = new byte[checked((int)stream.Length)];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = stream.Read(buffer, count, buffer.Length - count);
            if (read == 0) throw new InvalidDataException("The approved leave type file was truncated.");
            count += read;
        }
        var templates = Parse(buffer);
        cancellationToken.ThrowIfCancellationRequested();
        if (templates.Count == 0 || templates.Any(template => template.Rules.Status == LeaveTypeDefaultStatus.Unverified))
            throw new InvalidOperationException("The leave type template contains an unverified rule.");

        return authority.EnsureInitializedAsync(actor, templates, cancellationToken);
    }

    /// <summary>完整核對固定版次與原列，供產品及線 C 離線檢查共用。傳入記憶體只在當次解析借用。</summary>
    public static IReadOnlyList<LeaveTypeDefault> Parse(ReadOnlyMemory<byte> source)
    {
        if (source.Length is <= 0 or > MaximumBytes) throw new InvalidDataException("The leave type defaults exceed their bounds.");
        using var document = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 12 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The leave type defaults root must be an object.");
        RequireUniqueProperties(root);
        RequireProperties(root, "schemaVersion", "source", "rows");
        var provenance = root.GetProperty("source");
        if (provenance.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The leave type defaults source must be an object.");
        RequireUniqueProperties(provenance);
        var templateVersion = provenance.TryGetProperty("templateVersion", out var templateVersionElement)
            ? templateVersionElement.GetInt32()
            : 0;
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            templateVersion is not (1 or 2) ||
            !HasSupportedProvenance(provenance, templateVersion))
            throw new InvalidDataException("The approved leave type defaults do not identify their source.");
        var rows = root.GetProperty("rows");
        if (rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The leave type defaults rows must be an array.");
        if (rows.GetArrayLength() is < 1 or > 64)
            throw new InvalidDataException("The leave type default count is invalid.");

        var templates = new List<LeaveTypeDefault>(rows.GetArrayLength());
        var keys = new HashSet<(string Code, int Version)>();
        foreach (var element in rows.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("A leave type default row must be an object.");
            RequireUniqueProperties(element);
            RequireProperties(element, "code", "version", "name", "effectiveFrom", "rules");
            var code = element.GetProperty("code").GetString();
            var name = element.GetProperty("name").GetString();
            var version = element.GetProperty("version").GetInt32();
            var effective = element.GetProperty("effectiveFrom").GetString();
            var rules = element.GetProperty("rules");
            if (rules.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("A leave type default rules value must be an object.");
            RequireUniquePropertiesRecursively(rules);
            if (templateVersion == 1)
                RequireProperties(rules, "status", "employeeOnly", "eligibilityField", "eligibilityValue",
                    "churchConfirmationRequired", "entitlementValues");
            else
                RequirePropertiesPresent(rules, "status", "employeeOnly", "eligibilityField", "eligibilityValue",
                    "churchConfirmationRequired", "entitlementUnit", "legalBasis");
            if (code is null || code.Length is < 1 or > 30 ||
                code.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) ||
                name is null || string.IsNullOrWhiteSpace(name) || name.Length > 100 || version <= 0 ||
                !DateTime.TryParseExact(effective, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                rules.GetProperty("status").GetString() != "provisional" ||
                !rules.GetProperty("employeeOnly").GetBoolean() ||
                rules.GetProperty("eligibilityField").GetString() != "new_isemployee" ||
                !rules.GetProperty("eligibilityValue").GetBoolean() ||
                !rules.GetProperty("churchConfirmationRequired").GetBoolean() ||
                (templateVersion == 2 && version != 2) ||
                (templateVersion == 1 && rules.GetProperty("entitlementValues").GetString() != "pending-church-confirmation") ||
                (templateVersion == 2 && !HasSupportedV2RulePayload(rules)) ||
                !keys.Add((code, version)))
                throw new InvalidDataException("A leave type default has an invalid or repeated key or shape.");
            var json = rules.GetRawText();
            if (json.Length > 2000)
                throw new InvalidDataException("The approved leave type rules are unavailable.");
            templates.Add(new LeaveTypeDefault(code, version, name, date, json)
            {
                Rules = new LeaveTypeDefaultRules(LeaveTypeDefaultStatus.PendingChurchConfirmation,
                    EmployeeOnly: true, EligibilityField: "new_isemployee", EligibilityValue: true,
                    ChurchConfirmationRequired: true, EntitlementValuesPendingConfirmation: true)
            });
        }
        return templates.AsReadOnly();
    }

    /// <summary>核對 v1 與 v2 各自固定來源外框，避免把其他清冊或已核定規則當成 GS-D8 暫定資料。</summary>
    private static bool HasSupportedProvenance(JsonElement provenance, int templateVersion)
    {
        if (provenance.ValueKind != JsonValueKind.Object)
            return false;

        if (templateVersion == 1)
        {
            RequireProperties(provenance, "document", "templateVersion", "status", "churchConfirmationRequired",
                "entitlementValues");
        }
        else
        {
            RequireProperties(provenance, "document", "templateVersion", "templateDate", "legalBaselineAsOf", "status",
                "churchConfirmationRequired", "entitlementValues", "eligibilityField", "eligibilityValue", "eligibilityPolicy");
        }

        if (string.IsNullOrWhiteSpace(provenance.GetProperty("document").GetString()) ||
            provenance.GetProperty("status").GetString() != "provisional" ||
            !provenance.GetProperty("churchConfirmationRequired").GetBoolean())
            return false;

        return templateVersion == 1
            ? provenance.GetProperty("entitlementValues").GetString() == "pending-church-confirmation"
            : provenance.GetProperty("document").GetString() ==
                "GS-D8 暫定版 v2；法規基準日 2026-12-11。數值是法定最低給假基準，僅供教會確認前的版本化範本，不是已生效的教會規則。" &&
                provenance.GetProperty("templateDate").GetString() == "2026-12-11" &&
                provenance.GetProperty("legalBaselineAsOf").GetString() == "2026-12-11" &&
                provenance.GetProperty("entitlementValues").GetString() == "statutory-minimums-filled-provisional" &&
                provenance.GetProperty("eligibilityField").GetString() == "new_isemployee" &&
                provenance.GetProperty("eligibilityValue").GetBoolean() &&
                !string.IsNullOrWhiteSpace(provenance.GetProperty("eligibilityPolicy").GetString());
    }

    /// <summary>只核對 v2 明確共通的暫定資格與法規來源形狀，不解讀或採用任何額度數值。</summary>
    private static bool HasSupportedV2RulePayload(JsonElement rules)
    {
        var unit = rules.GetProperty("entitlementUnit").GetString();
        var legalBasis = rules.GetProperty("legalBasis");
        return unit is "workday" or "calendarDay" &&
            legalBasis.ValueKind == JsonValueKind.Array && legalBasis.GetArrayLength() is > 0 and <= 8 &&
            legalBasis.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(item.GetString()) && item.GetString()!.Length <= 200);
    }

    /// <summary>遞迴拒絕規則物件和巢狀陣列中的重複欄名，保留原始規則前先確保解析無歧義。</summary>
    private static void RequireUniquePropertiesRecursively(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            RequireUniqueProperties(element);
            foreach (var property in element.EnumerateObject())
                RequireUniquePropertiesRecursively(property.Value);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                RequireUniquePropertiesRecursively(item);
        }
    }

    /// <summary>拒絕同物件的重複欄名，避免解析時悄悄選取最後一次出現的版本。</summary>
    private static void RequireUniqueProperties(JsonElement element)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!keys.Add(property.Name))
                throw new InvalidDataException("A leave type default has repeated fields.");
    }

    /// <summary>拒絕未知 JSON 欄位，避免未核准的規則或額度進入跨線權威介面。</summary>
    private static void RequireProperties(JsonElement element, params string[] expected)
    {
        var actual = new HashSet<string>(element.EnumerateObject().Select(property => property.Name), StringComparer.Ordinal);
        if (actual.Count != expected.Length || expected.Any(name => !actual.Contains(name)))
            throw new InvalidDataException("The leave type defaults contain an unsupported field shape.");
    }

    /// <summary>確認規則包含固定安全欄位；其餘 v2 欄位只保留於 provisional 原文，不作為已核定政策執行。</summary>
    private static void RequirePropertiesPresent(JsonElement element, params string[] required)
    {
        foreach (var name in required)
            if (!element.TryGetProperty(name, out _))
                throw new InvalidDataException("The leave type defaults contain an unsupported field shape.");
    }
}
