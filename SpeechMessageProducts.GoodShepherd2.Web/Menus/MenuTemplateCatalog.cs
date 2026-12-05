/*
檔案整體說明
目的與定位：從受信任部署目錄載入好牧人 2.0 宮格來源、SHA-256 與規劃書 11.2 的熱區清冊。
動作以具名固定路由、postback 與 alias 槽位表示，呼叫端再從權威資料綁定 LIFF 與教會識別。
主要功能與流程：先讀取有界清冊、核對尺寸、全部角色／識別、來源雜湊與熱區相交；成功才回傳整份
不可變快照。常態、試用、Channel 預設與暫停的樣式位置都來自清冊，原始影像不就地修改。
使用邊界與維護：只讀部署管理者控制的目錄與有限安全檔名，禁止 reparse point 及路徑跳脫。檔案
stream 由讀取方法確定關閉，快照只保留小型部署純值，無教會名稱、使用者、權杖、連線、快取計時器
或可處置資源。組成 SDK 動作時仍須按伺服器授權範圍選定 Channel，模板不構成權限。讀取錯誤立即
拋出，拒絕部分發布；由實際清冊、原圖雜湊、角色．熱區與錯誤清冊測試驗證。
*/
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SixLabors.ImageSharp;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>唯讀熱區；固定目標不是來自瀏覽器的 URI，轉成 LINE 動作前須綁定核對的部署範圍。</summary>
/// <param name="Bounds">熱區精確畫布像素。</param>
/// <param name="Label">與圖面對應的顯示文字。</param>
/// <param name="Action">固定動作種類。</param>
/// <param name="Target">依種類區別的相對路徑、postback 或 alias 槽位，不存使用者身分。</param>
internal sealed record MenuTemplateArea(Rectangle Bounds, string Label, string Action, string Target);

/// <summary>已確認來源內容與全部熱區的固定單一模板。</summary>
/// <param name="Id">伺服器持有且跨重啟穩定的模板 ID。</param>
/// <param name="Role">規劃書定義的角色。</param>
/// <param name="Version">部署模板版本，與換版操作使用的內容版本不同。</param>
/// <param name="SourceFile">已定位的部署唯讀原始 PNG 路徑，呼叫端只能借用讀取。</param>
/// <param name="ChatBarText">LINE 收合時的短標籤。</param>
/// <param name="Style">固定合成樣式鍵。</param>
/// <param name="Areas">橫跨此模板的重要區域，完整核對後唯讀發布。</param>
internal sealed record MenuTemplate(Guid Id, MenuRole Role, string Version, string SourceFile,
    string ChatBarText, string Style, IReadOnlyList<MenuTemplateArea> Areas);

/// <summary>主機部署期間的固定目錄，僅保留資料純值，所有流都在載入時釋放。</summary>
internal sealed class MenuTemplateCatalog
{
    private const int Width = 2500;
    private const int Height = 1686;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 10,
        RespectRequiredConstructorParameters = true
    };
    private readonly FrozenDictionary<MenuRole, MenuTemplate> entries;

    private MenuTemplateCatalog(Dictionary<MenuRole, MenuTemplate> entries) => this.entries = entries.ToFrozenDictionary();

    /// <summary>完整且不重複的既定宮格角色數量。</summary>
    internal int Count => entries.Count;

    /// <summary>依規劃書角色取得同一次組裝的部署快照資料。</summary>
    internal MenuTemplate this[MenuRole role] => entries[role];

    /// <summary>以主機固定模板目錄載入整份目錄；來源驗證失敗時不回傳可用快照。</summary>
    internal static MenuTemplateCatalog Load(string directory)
    {
        RejectReparsePoint(directory);
        var manifestFile = Path.Combine(directory, "templates.json");
        RejectReparsePoint(manifestFile);
        using var stream = File.OpenRead(manifestFile);
        return Load(directory, stream);
    }

    /// <summary>借用單一可定位、有界來源驗證整份清冊，輸入串流由供應者關閉。</summary>
    internal static MenuTemplateCatalog Load(string directory, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanRead || stream.Length - stream.Position is < 1 or > 64 * 1024)
            throw InvalidCatalog();
        var raw = JsonSerializer.Deserialize<Manifest>(stream, JsonOptions);
        if (raw is null || raw.SchemaVersion != 1 || raw.Width != Width || raw.Height != Height ||
            raw.Templates is not { Length: 12 } || raw.Samples is not { Length: 8 })
            throw InvalidCatalog();

        var candidates = new Dictionary<MenuRole, MenuTemplate>(raw.Templates.Length);
        var ids = new HashSet<Guid>();
        var seenFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in raw.Templates)
        {
            if (entry is null || entry.Id == Guid.Empty || !ids.Add(entry.Id) || !Enum.IsDefined(entry.Role) ||
                !IsSafeText(entry.Version, 32) || !IsSafeText(entry.ChatBarText, 14) ||
                entry.Style is not ("registration" or "member" or "administration" or "trial" or
                    "channelDefault" or "suspendedAdministrator" or "suspendedMember") ||
                entry.Areas is not { Length: >= 1 and <= 20 })
                throw InvalidCatalog();

            var source = ResolveSource(directory, entry.SourcePng, entry.SourceSha256, seenFiles);
            var areas = new MenuTemplateArea[entry.Areas.Length];
            for (var index = 0; index < entry.Areas.Length; index++)
            {
                var area = ConvertArea(entry.Areas[index], entry.Role);
                for (var previous = 0; previous < index; previous++)
                    if (areas[previous].Bounds.IntersectsWith(area.Bounds))
                        throw InvalidCatalog();
                areas[index] = area;
            }

            if (!candidates.TryAdd(entry.Role, new MenuTemplate(entry.Id, entry.Role, entry.Version, source,
                    entry.ChatBarText, entry.Style, Array.AsReadOnly(areas))))
                throw InvalidCatalog();
        }

        var sampleDirectory = Path.Combine(directory, "Samples");
        RejectReparsePoint(sampleDirectory);
        var distinctSamples = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in raw.Samples)
        {
            if (sample?.File is not { } file || !file.StartsWith("Samples/", StringComparison.Ordinal) ||
                !distinctSamples.Add(file))
                throw InvalidCatalog();
            _ = ResolveSource(sampleDirectory, file["Samples/".Length..], sample.Sha256, seenFiles);
        }
        return new MenuTemplateCatalog(candidates);
    }

    private static MenuTemplateArea ConvertArea(AreaDto? row, MenuRole role)
    {
        if (row is not { Bounds: [var x, var y, var width, var height] } ||
            x < 0 || y < 0 || width < 1 || height < 1 || x + (long)width > Width || y + (long)height > Height ||
            !IsSafeText(row.Label, 20) || !IsSafeText(row.Target, 100))
            throw InvalidCatalog();

        var targetIsSafe = row.Action switch
        {
            "churchLiff" => role != MenuRole.ServiceSuspendedAdministrator && IsLiffPath(row.Target),
            "applyLiff" => role == MenuRole.ServiceSuspendedAdministrator && IsLiffPath(row.Target),
            "postback" => role is >= MenuRole.Member and <= MenuRole.GroupLeaderMemberService &&
                row.Target is "action=attend" or "action=bulletin",
            "switch" => row.Bounds[1] == 0 && role is >= MenuRole.StaffMemberService and <= MenuRole.TrialGroupLeaderAdministration &&
                row.Target is "staff-m" or "staff-a" or "lead-m" or "lead-a",
            _ => false
        };
        if (!targetIsSafe)
            throw InvalidCatalog();

        return new MenuTemplateArea(new Rectangle(x, y, width, height), row.Label, row.Action, row.Target);
    }

    private static bool IsSafeText(string value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    private static bool IsLiffPath(string path) => path.Length > 1 && path[0] == '/' &&
        path[1] != '/' && !path.Contains("//", StringComparison.Ordinal) &&
        path.All(value => char.IsAsciiLetterLower(value) || value is '/' or '-');

    private static string ResolveSource(string directory, string file, string sha,
        Dictionary<string, string> seenFiles)
    {
        if (!IsSafeText(file, 100) || !string.Equals(file, Path.GetFileName(file), StringComparison.Ordinal) ||
            !file.EndsWith(".png", StringComparison.Ordinal) || file.Contains(':', StringComparison.Ordinal) ||
            sha is not { Length: 64 } || sha.Any(value => !char.IsAsciiHexDigitLower(value)))
            throw InvalidCatalog();

        var path = Path.GetFullPath(Path.Combine(directory, file));
        if (seenFiles.TryGetValue(path, out var earlier))
        {
            if (!string.Equals(earlier, sha, StringComparison.Ordinal))
                throw InvalidCatalog();
            return path;
        }

        RejectReparsePoint(path);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > 1024 * 1024 ||
            !Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(sha, StringComparison.Ordinal))
            throw InvalidCatalog();
        seenFiles.Add(path, sha);
        return path;
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw InvalidCatalog();
    }

    private static InvalidDataException InvalidCatalog() =>
        new("The approved rich menu template catalog is incomplete or invalid.");

    /// <summary>有界 JSON 反序列化中間值，驗證後即銷毀且不向消費者公開。</summary>
    private sealed record Manifest(int SchemaVersion, int Width, int Height, EntryDto?[] Templates, SampleDto?[] Samples);

    /// <summary>未驗證的單筆模板資料，來源、欄位與完整熱區需比對後才能進入快照。</summary>
    private sealed record EntryDto(Guid Id, MenuRole Role, string Version, string SourcePng,
        string SourceSha256, string ChatBarText, string Style, AreaDto?[] Areas);

    /// <summary>尚未驗證的熱區，包含矩形與待核對動作。</summary>
    private sealed record AreaDto(int[] Bounds, string Label, string Action, string Target);

    /// <summary>唯讀合成驗收樣本位置與 SHA，載入時核對來源而不保留任何像素。</summary>
    private sealed record SampleDto(string File, string Sha256);
}
