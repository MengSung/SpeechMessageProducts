/*
檔案整體說明
目的與定位：G3-3 教會首次啟用排班時，從線 C 核對的內嵌 v2.1 種子建立基本職分與互斥群組。
主要功能與流程：完整解譯 61 職分與 5 群組，驗證正式 ASCII 代碼、數量、選項、唯一識別與有效群組成員。全部驗過
才交由 Host 的唯一正式交易擁有者，按組織、教會和代碼保存可重播的首次初始化。
使用邊界與維護：資料只有公版職分及來源，無個資、憑證、SDK 或跨教會訊息。檔案 stream 僅由一次載入持有，
解譯後必定 Dispose；資料不從外部路徑或使用者讀取。核心只借用單次權威交易並等待完成，未知交原教會原代碼讀回。
測試使用公開種子及合成交易，正式種子需等測試教會的 D365 讀回，不在本類別發布任何結構。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>一個公版職分及其已驗代碼，正式資料層以教會和代碼建立一次。</summary>
public sealed record ServiceRoleSeed(string Code, string Name, int Category, IReadOnlyList<string> Aliases,
    int MinimumCount, int MaximumCount, bool DefaultEnabled, string Description);

/// <summary>沿固定職分代碼引用的互斥群組，沒有任何會友或目前名單。</summary>
public sealed record ServiceConflictSeed(string Code, string Name, int Level, IReadOnlyList<string> RoleCodes, string Reason);

/// <summary>完整且不含租戶資料的初始化輸入，須由同一正式交易對應本教會。</summary>
public sealed record ServiceDefaultsSnapshot(IReadOnlyList<ServiceRoleSeed> Roles, IReadOnlyList<ServiceConflictSeed> Groups);

/// <summary>將已驗證公版初始化到同一正式教會，既有代碼依原資料讀回，並行不可重複建立。</summary>
public interface IServiceDefaultsStore
{
    /// <summary>在同一交易重驗教會授權，按正式教會及代碼核對和建立缺筆，未知時只沿相同範圍讀回。</summary>
    Task EnsureAsync(Guid organizationId, Guid churchId, ServiceDefaultsSnapshot seeds, CancellationToken ct);
}

/// <summary>內嵌種子載入與初始化的唯一入口，不選擇租戶或保存權威交易狀態。</summary>
public static class ServiceRoleDefaults
{
    private const string RoleResource = "GoodShepherd2.Service.Roles.v1.json";
    private const string GroupResource = "GoodShepherd2.Service.ConflictGroups.v1.json";

    /// <summary>完整核對既有公版資料後交同一受權教會，可在未知結果時沿原代碼重放。</summary>
    public static Task EnsureAsync(Guid organizationId, Guid churchId, IServiceDefaultsStore store, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organizationId == Guid.Empty || churchId == Guid.Empty)
            throw new ArgumentException("服事初始化缺少正式組織或教會。");
#if NETFRAMEWORK
        if (store is null) throw new ArgumentNullException(nameof(store));
#else
        ArgumentNullException.ThrowIfNull(store);
#endif
        return store.EnsureAsync(organizationId, churchId, ReadEmbedded(), ct);
    }

    /// <summary>只借用此組件的固定內嵌資源；所有內容驗完後歸還與檔案系統無關的串流。</summary>
    public static ServiceDefaultsSnapshot ReadEmbedded()
    {
        var assembly = typeof(ServiceRoleDefaults).Assembly;
        using var roles = assembly.GetManifestResourceStream(RoleResource)
            ?? throw new InvalidOperationException("缺已核對的服事職分內嵌種子。");
        using var groups = assembly.GetManifestResourceStream(GroupResource)
            ?? throw new InvalidOperationException("缺已核對的服事互斥群組內嵌種子。");
        using var roleDoc = JsonDocument.Parse(roles, new JsonDocumentOptions { MaxDepth = 6 });
        using var groupDoc = JsonDocument.Parse(groups, new JsonDocumentOptions { MaxDepth = 6 });
        return Prepare(roleDoc.RootElement, groupDoc.RootElement);
    }

    /// <summary>純驗證候選，群組不可引用缺失代碼，也不得將名稱相同的角色合併。</summary>
    private static ServiceDefaultsSnapshot Prepare(JsonElement roles, JsonElement groups)
    {
        var roleCount = Rows(roles, 61);
        var groupCount = Rows(groups, 5);
        var roleCodes = new HashSet<string>(StringComparer.Ordinal);
        var groupCodes = new HashSet<string>(StringComparer.Ordinal);
        var roleItems = new List<ServiceRoleSeed>();
        foreach (var row in roleCount.EnumerateArray())
        {
            var code = Code(row, "code");
            if (!roleCodes.Add(code)) throw new InvalidDataException("服事內嵌種子有重複職分代碼。");
            var minimum = row.GetProperty("minimumCount").GetInt32();
            var maximum = row.GetProperty("maximumCount").GetInt32();
            var category = row.GetProperty("category").GetInt32();
            if (minimum is < 0 or > 100 || maximum < minimum || maximum > 100 || category is < 100000000 or > 100000020)
                throw new InvalidDataException("服事內嵌職分的數量或分類無效。");
            var aliases = new List<string>();
            foreach (var alias in row.GetProperty("aliases").EnumerateArray())
                aliases.Add(Text(alias, 100));
            roleItems.Add(new ServiceRoleSeed(code, Text(row.GetProperty("name"), 100), category, aliases.AsReadOnly(),
                minimum, maximum, row.GetProperty("defaultEnabled").GetBoolean(), OptionalDescription(row)));
        }

        var groupItems = new List<ServiceConflictSeed>();
        foreach (var row in groupCount.EnumerateArray())
        {
            var code = Code(row, "code");
            var level = row.GetProperty("level").GetInt32();
            if (!groupCodes.Add(code) || level != 100000000)
                throw new InvalidDataException("服事互斥群組代碼或層級無效。");
            var members = new List<string>();
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in row.GetProperty("roleCodes").EnumerateArray())
            {
                var member = Text(id, 48);
                if (!roleCodes.Contains(member) || !unique.Add(member))
                    throw new InvalidDataException("服事互斥群組包含未知或重複職分。");
                members.Add(member);
            }
            if (members.Count < 2)
                throw new InvalidDataException("服事互斥群組至少需要兩種有效職分。");
            groupItems.Add(new ServiceConflictSeed(code, Text(row.GetProperty("name"), 100), level,
                members.AsReadOnly(), Text(row.GetProperty("reason"), 500)));
        }

        return new ServiceDefaultsSnapshot(roleItems.AsReadOnly(), groupItems.AsReadOnly());
    }

    /// <summary>核對固定種子版次與完整筆數。</summary>
    private static JsonElement Rows(JsonElement root, int expected)
    {
        var rows = root.GetProperty("rows");
        if (root.GetProperty("schemaVersion").GetInt32() != 1 || rows.GetArrayLength() != expected)
            throw new InvalidDataException("服事內嵌種子數量或版本錯誤。");
        return rows;
    }

    /// <summary>限定商業鍵的字元及最大長度，不做任何顯示名稱正規化。</summary>
    private static string Code(JsonElement row, string property)
    {
        var code = Text(row.GetProperty(property), 48);
        foreach (var value in code)
            if (value is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                throw new InvalidDataException("服事內嵌種子代碼含不允許字元。");
        return code;
    }

    /// <summary>核定公版有些職分沒有附說明。保留其空值，不以角色名合併或變造正式來源。</summary>
    private static string OptionalDescription(JsonElement row)
    {
        if (!row.TryGetProperty("description", out var description) || description.ValueKind == JsonValueKind.Null)
            return string.Empty;
        var value = description.GetString();
        return value is { Length: <= 500 }
            ? value : throw new InvalidDataException("服事內嵌種子選填說明無效。");
    }

    /// <summary>拒絕不完整或超限輸入，不拿未知顯示資料補種子。</summary>
    private static string Text(JsonElement element, int maximum)
    {
        var value = element.GetString();
        return !string.IsNullOrWhiteSpace(value) && value!.Length <= maximum
            ? value : throw new InvalidDataException("服事內嵌種子文字無效。");
    }
}
