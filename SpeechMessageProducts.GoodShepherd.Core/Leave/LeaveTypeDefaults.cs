/*
 * 檔案整體說明
 * 目的與定位：G3-4 第一次明確開啟差勤功能時，讀取線 C 核定的固定假別清冊並交權威側原子建立。
 * 主要功能與流程：完整讀取並檢查清冊版本、來源、欄位、正式代碼／版次與重複鍵後，以已驗操作者
 * 與教會送出有界不可變候選。資料端保留同教會代碼和版本原鍵，遇未知提交用同鍵讀回。
 * 使用邊界與維護：只接受組件內固定名稱的清冊。缺來源即拒絕啟用；沒有推定假別、法定天數或代入欄位。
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

/// <summary>權威同教會假別範本，保持來源規則原本語意，沒有 JSON DOM 或租約引用。</summary>
/// <param name="Code">固定假別代碼，符合 new_leavetype 長度限制。</param>
/// <param name="Version">本次權威版本，與教會及代碼構成唯一鍵。</param>
/// <param name="Name">經核定的顯示名稱。</param>
/// <param name="EffectiveFrom">依來源解釋的教會日期，無 UTC 猜測。</param>
/// <param name="RulesJson">權威核定的規則，需由 adapter 解析並重驗其版本後再使用。</param>
public sealed record LeaveTypeDefault(string Code, int Version, string Name, DateTime EffectiveFrom, string RulesJson);

/// <summary>第一次啟用的唯一耐久 owner，在同一交易檢查當次管理授權與是否已啟用。</summary>
public interface ILeaveTypeDefaultAuthority
{
    /// <summary>只在同教會第一次確認啟用時按教會、代碼、版次建立。資料衝突中止；回覆遺失只讀原結果。</summary>
    Task EnsureInitializedAsync(LeaveActorScope actor, IReadOnlyList<LeaveTypeDefault> templates, CancellationToken cancellationToken);
}

/// <summary>一次明確啟用時從固定清冊讀取，不在讀取頁面或背景自動啟用任何教會。</summary>
public sealed class LeaveTypeDefaults(ILeaveTypeDefaultAuthority authority)
{
    private const string ResourceName = "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json";
    private const int MaximumBytes = 65_536;

    /// <summary>Host 啟動時只核對同一組件的固定資源是否存在，不讀任何教會資料。</summary>
    public static bool HasEmbeddedSource => typeof(LeaveTypeDefaults).Assembly.GetManifestResourceInfo(ResourceName) is not null;

    /// <summary>由固定主機的已驗管理流程呼叫；輸入授權仍由交易檢查。缺資源無法進入資料層。</summary>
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
        return authority.EnsureInitializedAsync(actor, templates, cancellationToken);
    }

    /// <summary>完整核對固定版次與原列，供產品及線 C 離線檢查共用。傳入記憶體只在當次解析借用。</summary>
    public static IReadOnlyList<LeaveTypeDefault> Parse(ReadOnlyMemory<byte> source)
    {
        if (source.Length is <= 0 or > MaximumBytes) throw new InvalidDataException("The leave type defaults exceed their bounds.");
        using var document = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 12 });
        var root = document.RootElement;
        RequireUniqueProperties(root);
        var provenance = root.GetProperty("source");
        RequireUniqueProperties(provenance);
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            string.IsNullOrWhiteSpace(provenance.GetProperty("document").GetString()))
            throw new InvalidDataException("The approved leave type defaults do not identify their source.");
        var rows = root.GetProperty("rows");
        if (rows.GetArrayLength() is < 1 or > 64)
            throw new InvalidDataException("The leave type default count is invalid.");

        var templates = new List<LeaveTypeDefault>(rows.GetArrayLength());
        var keys = new HashSet<(string Code, int Version)>();
        foreach (var element in rows.EnumerateArray())
        {
            RequireUniqueProperties(element);
            var code = element.GetProperty("code").GetString();
            var name = element.GetProperty("name").GetString();
            var version = element.GetProperty("version").GetInt32();
            var effective = element.GetProperty("effectiveFrom").GetString();
            var rules = element.GetProperty("rules");
            if (code is null || code.Length is < 1 or > 30 ||
                code.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) ||
                name is null || string.IsNullOrWhiteSpace(name) || name.Length > 100 || version <= 0 ||
                !DateTime.TryParseExact(effective, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                rules.ValueKind != JsonValueKind.Object ||
                !keys.Add((code, version)))
                throw new InvalidDataException("A leave type default has an invalid or repeated key or shape.");
            var json = rules.GetRawText();
            if (json.Length > 2000 || !rules.EnumerateObject().Any())
                throw new InvalidDataException("The approved leave type rules are unavailable.");
            RequireUniqueProperties(rules);
            templates.Add(new LeaveTypeDefault(code, version, name, date, json));
        }
        return templates.AsReadOnly();
    }

    /// <summary>拒絕同物件的重複欄名，避免解析時悄悄選取最後一次出現的版本。</summary>
    private static void RequireUniqueProperties(JsonElement element)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!keys.Add(property.Name))
                throw new InvalidDataException("A leave type default has repeated fields.");
    }
}
