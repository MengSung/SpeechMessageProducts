/*
檔案整體說明
目的與定位：M1 四個原始 F12 清冊的單回合清理範圍證據，供租戶建立與清理協調器使用。
主要功能與流程：第一筆 F12 寫入前原子保存固定組織、產品、代碼、基線 ID 與 Channel 計畫。每筆 F12 交易送出前先綁定正式租戶 ID、列鍵及摘要，排空確認後另留收據。清理按固定順序重驗；程序中斷時只有與首寫前列鍵相符、且當前已確認的 F12 清冊可恢復。未決清冊獨立保留，不因此阻斷其他已確認清冊的精確清理，也不允許整輪結案。
使用邊界與維護：本檔只接受本計畫列明的 goodshepherd20／GoodShepherd2 c001、c002 與 construction／GoodButler b001、b002，不從收據反向擴大權限。收據僅寫入 repo 外證據根，不含手機、token、連線或資料列內容；不持有 SDK、LINE client 或其他網路資源。
失敗與驗證：錯誤回合、基線、組織、Channel、代碼、manifest、重複 ID、破損 JSON、連結或摘要不符都 fail closed；不覆寫既有證據。合成測試驗證完整與部分建立、晚取消恢復、清理重入及已完成項目跳過；離線通過不代表 D365 實機驗收。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定 M1 範圍的寫前計畫、逐租戶確認收據及可續清理目標。</summary>
internal static class M1TenantCleanupBinding
{
    /// <summary>唯一允許的 F12 建立順序；不從輸入清冊或外部呼叫端推導產品授權。</summary>
    private static readonly ScopeItem[] Scope =
    [
        new("goodshepherd20", "GoodShepherd2", "c001"),
        new("goodshepherd20", "GoodShepherd2", "c002"),
        new("construction", "GoodButler", "b001"),
        new("construction", "GoodButler", "b002")
    ];

    /// <summary>一份已確認且綁定本輪固定範圍的 F12 清理目標。</summary>
    internal sealed record Entry(Guid Run, string Organization, string Product, string Code, Guid TenantId, string KeysSha256,
        RowKey[] Keys);

    /// <summary>原始交易中的實體白名單與正式主鍵，供清冊不在時唯讀查證，不能用作推導新的清理範圍。</summary>
    internal sealed record RowKey(string Entity, Guid Id);

    /// <summary>本輪不可變正式鍵集合，另標出必須保留、不可執行 F12 清理的未決代碼。</summary>
    internal sealed record Recovery(Entry[] Entries, HashSet<string> UnresolvedCodes);

    /// <summary>檔名完全由非空回合鍵決定，並拒絕 reparse point。</summary>
    internal static string Name(string root, Guid run)
    {
        ValidateRootAndRun(root, run);
        var path = Path.Combine(root, run.ToString("N") + ".f12-cleanup-binding.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        return Path.GetFileName(path);
    }

    /// <summary>逐租戶收據路徑只接受本計畫固定的四個代碼。</summary>
    internal static string EntryName(string root, Guid run, string code)
        => EntryName(root, run, code, ".f12-cleanup-binding-");

    /// <summary>取得固定的首寫前證據位置；名稱與確認收據分開，兩者均不可覆寫。</summary>
    internal static string SubmissionName(string root, Guid run, string code)
        => EntryName(root, run, code, ".f12-create-submission-");

    /// <summary>檔案根由呼叫端指定，後綴只由本類別固定；拒絕連結及不在計畫內的代碼。</summary>
    private static string EntryName(string root, Guid run, string code, string suffix)
    {
        ValidateRootAndRun(root, run);
        if (!Scope.Any(item => item.Code == code)) throw Rejected();
        var path = Path.Combine(root, run.ToString("N") + suffix + code + ".json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        return Path.GetFileName(path);
    }

    /// <summary>
    /// 在第一筆 F12 寫入前保存固定清理計畫與兩組織原始身分。WriteNew 失敗時建立流程不得進入 F12。
    /// </summary>
    internal static void Prepare(string evidenceRoot, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        var plan = CreatePlan(run, shepherd, butler);
        _ = SchemaFiles.WriteNew(evidenceRoot, Name(evidenceRoot, run), plan);
    }

    /// <summary>
    /// F12 回報一筆租戶已確認後，持久化該筆正式 ID 與完整列鍵摘要；不檢查 caller token，避免取消吞掉唯一清理依據。
    /// </summary>
    internal static void Record(string evidenceRoot, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        TestTenantManifest manifest)
    {
        VerifyPlan(evidenceRoot, run, shepherd, butler);
        var entry = Describe(run, manifest);
        var submitted = Path.Combine(evidenceRoot, SubmissionName(evidenceRoot, run, entry.Code));
        if (Exists(submitted) && !SameKeys(Read<Entry>(submitted), entry)) throw Rejected();
        _ = SchemaFiles.WriteNew(evidenceRoot, EntryName(evidenceRoot, run, entry.Code), entry);
    }

    /// <summary>交易送出前只保存 F12 已落檔但尚無結果的正式鍵；收據不證明交易提交。</summary>
    internal static void RecordSubmission(string evidenceRoot, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        TestTenantManifest manifest)
    {
        VerifyPlan(evidenceRoot, run, shepherd, butler);
        var entry = Describe(run, manifest, TestTenantCreationOutcome.Unknown);
        _ = SchemaFiles.WriteNew(evidenceRoot, SubmissionName(evidenceRoot, run, entry.Code), entry);
    }

    /// <summary>
    /// 驗證本輪計畫及正式鍵，將人工對帳所需的未決清冊與可執行清理範圍分開；
    /// 既有確認收據與清冊不合時仍中止全部寫入，未決清冊則不交給 F12 或自行標記結果。
    /// </summary>
    internal static Recovery Verify(string evidenceRoot, string artifactRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler)
    {
        ValidateRootAndRun(evidenceRoot, run);
        if (!Path.IsPathFullyQualified(artifactRoot)) throw Rejected();
        VerifyPlan(evidenceRoot, run, shepherd, butler);
        var entries = new List<Entry>(Scope.Length);
        var unresolved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Scope)
        {
            var entryPath = Path.Combine(evidenceRoot, EntryName(evidenceRoot, run, item.Code));
            var submissionPath = Path.Combine(evidenceRoot, SubmissionName(evidenceRoot, run, item.Code));
            var manifestPath = ManifestPath(artifactRoot, item.Code);
            var confirmed = Exists(entryPath) ? Read<Entry>(entryPath) : null;
            var submitted = Exists(submissionPath) ? Read<Entry>(submissionPath) : null;
            if (confirmed is not null) VerifyEntry(confirmed, run, item);
            if (submitted is not null) VerifyEntry(submitted, run, item);
            if (confirmed is not null && submitted is not null && !SameKeys(confirmed, submitted)) throw Rejected();

            var entry = confirmed ?? submitted;
            if (Exists(manifestPath))
            {
                var manifest = TestTenantManifest.Load(artifactRoot, item.Organization, item.Code);
                if (manifest.CreationOutcome == TestTenantCreationOutcome.Confirmed)
                {
                    if (entry is null || !Matches(entry, manifest)) throw Rejected();
                    // 在進入清理之前恢復已確認證據，否則 F12 清掉清冊後會失去「曾確認」的依據。
                    if (confirmed is null)
                        _ = SchemaFiles.WriteNew(evidenceRoot, EntryName(evidenceRoot, run, item.Code), entry);
                }
                else
                {
                    if (confirmed is not null || manifest.Product != item.Product || (submitted is not null &&
                        !SameKeys(submitted, Describe(run, manifest, manifest.CreationOutcome)))) throw Rejected();
                    unresolved.Add(item.Code);
                }
            }
            else if (submitted is not null && confirmed is null)
            {
                // 單一送出前收據不能證明交通已排空；查無不能排除仍在進行的交易。
                unresolved.Add(item.Code);
            }
            if (entry is not null) entries.Add(entry);
        }

        if (entries.Select(entry => entry.Code).Distinct(StringComparer.Ordinal).Count() != entries.Count ||
            entries.Select(entry => (entry.Organization, entry.TenantId)).Distinct().Count() != entries.Count)
            throw Rejected();
        return new Recovery(entries.ToArray(), unresolved);
    }

    /// <summary>確認 artifact 仍在時，它必須與寫前 M1 收據的正式身分及列鍵摘要完全一致。</summary>
    internal static bool Matches(Entry entry, TestTenantManifest manifest)
        => SameKeys(entry, Describe(entry.Run, manifest));

    /// <summary>包含回合、產品、組織與正式列鍵的比較，不靠陣列參考相等或代碼推定。</summary>
    private static bool SameKeys(Entry entry, Entry current)
    {
        return entry.Run == current.Run && entry.Organization == current.Organization &&
            entry.Product == current.Product && entry.Code == current.Code &&
            entry.TenantId == current.TenantId && entry.KeysSha256 == current.KeysSha256 && entry.Keys.SequenceEqual(current.Keys);
    }

    /// <summary>重驗收據中的原始正式鍵、順序與摘要；破損或異常範圍不可拿來組合遠端查詢。</summary>
    private static void VerifyEntry(Entry entry, Guid run, ScopeItem scope)
    {
        if (entry.Run != run || entry.Organization != scope.Organization || entry.Product != scope.Product || entry.Code != scope.Code ||
            entry.Keys is not { Length: > 0 and <= 256 } || entry.Keys.Any(key => key is null)) throw Rejected();
        var canonical = TestTenantManifest.Create(scope.Organization, scope.Product, scope.Code,
            entry.Keys.Select(key => new TestTenantRecordId(key.Entity, key.Id)));
        if (entry.TenantId != canonical.TenantId || entry.KeysSha256 != HashKeys(entry.Keys) ||
            !entry.Keys.SequenceEqual(canonical.Records.Select(key => new RowKey(key.EntityLogicalName, key.Id)))) throw Rejected();
    }

    /// <summary>產生核定 scope 與兩組織基線身份的固定計畫。</summary>
    private static Plan CreatePlan(Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        if (run == Guid.Empty) throw Rejected();
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);
        return new Plan(run, shepherd.OrganizationId, shepherd.Channel, butler.OrganizationId, butler.Channel, Scope.ToArray());
    }

    /// <summary>重驗計畫內的雙組織、Channel 及固定清理範圍，讀取失敗時不採用任一清冊。</summary>
    private static void VerifyPlan(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        var actual = Read<Plan>(Path.Combine(root, Name(root, run)));
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(actual, SchemaFiles.Json),
            JsonSerializer.SerializeToElement(CreatePlan(run, shepherd, butler), SchemaFiles.Json))) throw Rejected();
    }

    /// <summary>由 confirmed F12 manifest 計算可比較的固定摘要；未知或其他 scope 不會成為清理目標。</summary>
    private static Entry Describe(Guid run, TestTenantManifest manifest,
        TestTenantCreationOutcome expectedOutcome = TestTenantCreationOutcome.Confirmed)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var scope = Scope.SingleOrDefault(item => item.Code == manifest.Code);
        if (run == Guid.Empty || scope is null || manifest.Organization != scope.Organization || manifest.Product != scope.Product ||
            manifest.CreationOutcome != expectedOutcome || manifest.TenantId == Guid.Empty)
            throw Rejected();

        var keys = manifest.Records.Select(row => new RowKey(row.EntityLogicalName, row.Id)).ToArray();
        return new Entry(run, scope.Organization, scope.Product, scope.Code, manifest.TenantId, HashKeys(keys), keys);
    }

    /// <summary>只使用已規範化且有界的正式列鍵計算摘要，不涉及手機或任何憑據。</summary>
    private static string HashKeys(RowKey[] keys) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(keys, SchemaFiles.Json)));

    /// <summary>依固定根目錄、公開代碼建立 F12 manifest 路徑，不接受呼叫端指定檔名。</summary>
    private static string ManifestPath(string artifactRoot, string code)
    {
        if (!Path.IsPathFullyQualified(artifactRoot) || !Scope.Any(item => item.Code == code)) throw Rejected();
        var path = Path.Combine(Path.GetFullPath(artifactRoot), "test-tenants", code + ".json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        return path;
    }

    /// <summary>嚴格讀取短 JSON 收據，拒絕缺欄、額外欄、重複欄、連結、截斷與超大檔案。</summary>
    private static T Read<T>(string path)
    {
        try
        {
            SchemaDeploymentCli.EnsureNoLinks(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 64 * 1024) throw Rejected();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 6, AllowDuplicateProperties = false });
            var value = document.RootElement.Deserialize<T>(SchemaFiles.Json) ?? throw Rejected();
            if (!JsonElement.DeepEquals(document.RootElement, JsonSerializer.SerializeToElement(value, SchemaFiles.Json))) throw Rejected();
            return value;
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException or NotSupportedException)
        {
            throw Rejected();
        }
    }

    /// <summary>固定格式檢查路徑而不把使用者資料帶入診斷。</summary>
    internal static bool Exists(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) throw Rejected();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>證據根及 run 必須是由呼叫端提供的絕對固定範圍，不接受路徑重解析。</summary>
    private static void ValidateRootAndRun(string root, Guid run)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw Rejected();
    }

    /// <summary>固定拒絕訊息；檔案內容、ID、組織與使用者值不回顯。</summary>
    private static InvalidDataException Rejected() => new("M1 F12 cleanup evidence is missing or does not match the original run.");

    /// <summary>寫前核定的兩個組織、Channel 與四個固定代碼。</summary>
    private sealed record Plan(Guid Run, Guid ShepherdId, string ShepherdChannel, Guid ButlerId, string ButlerChannel, ScopeItem[] Scopes);

    /// <summary>不可變的核定 F12 產品、組織與代碼項目。</summary>
    private sealed record ScopeItem(string Organization, string Product, string Code);
}
