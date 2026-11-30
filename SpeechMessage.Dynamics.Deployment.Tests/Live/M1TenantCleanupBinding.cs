/*
檔案整體說明
目的與定位：M1 四個原始 F12 清冊的單回合清理範圍證據。
主要流程：由建立順序保全每份清冊的規範化正式鍵摘要，清理前重驗核定兩組織及四份清冊。
使用邊界與維護：只用原驗收回合與指定本地證據根。沒有任何網路或產品資料寫入，且不保留手機、憑證、SDK 資源或資料列內容；現有 F12 守門仍須執行。回合、組織或清冊不符時拒絕，不會建立代用範圍。
資源與驗證：讀取上限明確，檔案與雜湊只活到每次驗證；作用域、跨回合、替換清冊與破損收據皆以合成離線案例驗證。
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

/// <summary>四個核定測試租戶的清理範圍收據。</summary>
internal static class M1TenantCleanupBinding
{
    /// <summary>固定四份 F12 清冊的讀取順序。產品與組織只接受核定範圍，不從清冊欄位推導權限。</summary>
    private static readonly (string Organization, string Product, string Code)[] Scope =
    [
        ("goodshepherd20", "GoodShepherd2", "c001"),
        ("goodshepherd20", "GoodShepherd2", "c002"),
        ("construction", "GoodButler", "b001"),
        ("construction", "GoodButler", "b002")
    ];

    /// <summary>檔名完全由本輪識別決定；拒絕重解析點與相對路徑，供建立前及收尾時一致定位。</summary>
    internal static string Name(string root, Guid run)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw Rejected();
        var name = run.ToString("N") + ".f12-cleanup-binding.json";
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(root, name));
        return name;
    }

    /// <summary>原子保存同輪已經完成配發讀回的四個清冊概要；任何已存在的證據保留，不能重寫補救。</summary>
    internal static void Save(string evidenceRoot, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        IReadOnlyList<TestTenantManifest> confirmed)
    {
        var name = Name(evidenceRoot, run);
        _ = SchemaFiles.WriteNew(evidenceRoot, name, Describe(run, shepherd, butler, confirmed));
    }

    /// <summary>正式 F12 清理入場前使用。逐一重驗四份已有清冊，且組織 ID 與 Channel 都與原回合相符。</summary>
    internal static TestTenantManifest[] Verify(string evidenceRoot, string artifactRoot, Guid run, M1CleanupBaseline shepherd,
        M1CleanupBaseline butler)
    {
        var path = Path.Combine(evidenceRoot, Name(evidenceRoot, run));
        if (!Path.IsPathFullyQualified(artifactRoot)) throw Rejected();
        JsonElement saved;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            saved = doc.RootElement.Clone();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw Rejected();
        }
        var current = Scope.Select(item => TestTenantManifest.Load(artifactRoot, item.Organization, item.Code)).ToArray();
        var expected = JsonSerializer.SerializeToElement(Describe(run, shepherd, butler, current), SchemaFiles.Json);
        if (!JsonElement.DeepEquals(saved, expected)) throw Rejected();
        return current;
    }

    /// <summary>固定格式取自 F12 已驗證、不重複且已排序的清冊。完整正式列鍵參與摘要，證據僅存租戶正式鍵及摘要。</summary>
    private static Receipt Describe(Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        IReadOnlyList<TestTenantManifest> manifests)
    {
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);
        if (manifests.Count != Scope.Length) throw Rejected();
        var evidence = new Item[Scope.Length];
        for (var index = 0; index < Scope.Length; index++)
        {
            var (organization, product, code) = Scope[index];
            var manifest = manifests[index];
            if (manifest.Organization != organization || manifest.Product != product || manifest.Code != code ||
                manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed)
                throw Rejected();

            var keys = JsonSerializer.SerializeToUtf8Bytes(
                manifest.Records.Select(row => new { Entity = row.EntityLogicalName, row.Id }), SchemaFiles.Json);
            evidence[index] = new Item(code, manifest.TenantId, Convert.ToHexString(SHA256.HashData(keys)));
        }

        if (evidence[0].Tenant == evidence[1].Tenant || evidence[2].Tenant == evidence[3].Tenant) throw Rejected();
        return new(run, shepherd.OrganizationId, shepherd.Channel, butler.OrganizationId, butler.Channel, evidence);
    }

    /// <summary>固定拒絕訊息，破損 JSON、錯回合或其他組織的資料不會成為清理指令。</summary>
    private static InvalidDataException Rejected() => new("M1 F12 cleanup evidence is missing or does not match the original run.");

    /// <summary>單一清冊中的原租戶正式鍵與全部 F12 正式列鍵摘要，僅供重驗目前本地清冊。</summary>
    private sealed record Item(string Code, Guid Tenant, string KeysSha256);

    /// <summary>只保全公開測試 Channel、核定組織與四份原清冊概要，不持有使用者或網路資源。</summary>
    private sealed record Receipt(Guid Run, Guid ShepherdId, string ShepherdChannel, Guid ButlerId, string ButlerChannel, Item[] Manifests);
}
