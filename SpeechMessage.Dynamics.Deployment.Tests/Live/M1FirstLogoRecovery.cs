/*
檔案整體說明
目的與定位：回復 M1 第一張公開 Logo 在本機函式載入即拒絕的原測試回合。
主要功能與流程：確認原回合只有四筆已確認 F12 資料與第一張 Logo 意圖。比對兩組原基線、四份清冊、實際現況及 c001／c002 空 Logo，並核對該文件的公開 404；再交既有 F12 清理及獨立雙基線查證，將原回合記為已回復的失敗，不記作驗收成功。
使用邊界與維護：呼叫端持原三資源鎖與已驗證的同輪 SQL 窗口，先唯讀驗實際 VM 同一檔案及租戶目錄皆不存在。沒有選取任意組織、租戶、Logo 刪除、審核或發送入口。未知結果不得重送。所有 SDK、HTTP、檔案讀者與期限只在這次借用或擁有，完成後依序釋放，不保留憑據或可變背景狀態。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只處理四租戶皆確認、第一張圖未發布的唯一中斷階段。</summary>
internal static class M1FirstLogoRecovery
{
    /// <summary>只接受 M1 計畫指定的固定代碼。</summary>
    private static readonly string[] Codes = ["c001", "c002", "b001", "b002"];

    /// <summary>第一張 Logo 收據欄位須完整並禁止未預期值的隱式投影。</summary>
    private static readonly JsonSerializerOptions ReceiptJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>驗證原階段完整檔集合。缺確認、重名、額外項目或後續寫入意圖都拒絕。</summary>
    internal static void RequirePhase(string root, Guid run, IEnumerable<string> names)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw Rejected();
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            run.ToString("N") + ".machine-intent.json",
            run.ToString("N") + ".baseline-before.json",
            M1TenantCleanupBinding.Name(root, run),
            $"{run:N}-c001.logo-intent.json"
        };
        foreach (var code in Codes)
        {
            expected.Add(M1TenantCleanupBinding.EntryName(root, run, code));
            expected.Add(M1TenantCleanupBinding.SubmissionName(root, run, code));
        }
        foreach (var name in names)
            if (!expected.Remove(name)) throw Rejected();
        if (expected.Count != 0) throw Rejected();
    }

    /// <summary>只接受原四筆清冊可解釋的組織、名額、申請與聯絡人增量；其他資料或宮格變動一律不回復。</summary>
    internal static void RequireCreationDelta(M1CleanupBaseline shepherdBefore, M1CleanupBaseline butlerBefore,
        M1CleanupBaseline shepherdNow, M1CleanupBaseline butlerNow)
    {
        M1CleanupBaseline.RequireRestored(shepherdBefore, butlerBefore, shepherdBefore, butlerBefore);
        if (shepherdBefore.AvailableSlots < 2 || butlerBefore.AvailableSlots < 2 ||
            shepherdNow != Expected(shepherdBefore, 1) || butlerNow != Expected(butlerBefore, 2)) throw Rejected();

        static M1CleanupBaseline Expected(M1CleanupBaseline original, int contacts) => original with
        {
            Accounts = original.Accounts + 2, Contacts = original.Contacts + contacts,
            SlotRequests = original.SlotRequests + 2, AvailableSlots = original.AvailableSlots - 2
        };
    }

    /// <summary>
    /// 借核定原窗口，先式樣、精確身分、四份已確認清冊及唯讀現況皆通過才執行 F12 回復。
    /// 首刪前落原意圖，原基線讀回完成才記復原；同回合有任何回復意圖時不得重送。
    /// </summary>
    internal static async Task RecoverAsync(string root, Guid run, M1MachineEnvironment environment,
        ExceptionDiagnostics diagnostics, F5PushLiveLockLease window, CancellationToken ct)
    {
        window.RequireActiveM1();
        ct.ThrowIfCancellationRequested();
        RequirePhase(root, run, ReadOriginalNames(root));
        var (shepherd, butler) = M1CleanupBaseline.LoadBefore(root, run);
        var artifactRoot = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts");
        var binding = M1TenantCleanupBinding.Verify(root, artifactRoot, run, shepherd, butler);
        if (binding.Entries.Length != 4 || binding.UnresolvedCodes.Count != 0 ||
            shepherd.OrganizationId != environment.ShepherdId || butler.OrganizationId != environment.ButlerId ||
            shepherd.Channel != environment.ShepherdChannel || butler.Channel != environment.ButlerChannel)
            throw Rejected();
        var original = M1MachineRun.RequireOriginalMachineIntent(root, run, shepherd, butler);
        var first = ReadChurch("c001");
        var second = ReadChurch("c002");
        var logo = ReadLogo(root, run, first.TenantId, shepherd.OrganizationId);
        using (var verified = M1ShepherdMachinePush.OpenVerified(environment.Connector, environment.Shepherd, shepherd.OrganizationId, ct))
        {
            var service = new ReadOnlyOrganizationService(verified.Service);
            M1ShepherdLogoRows.RequireCleared(first, M1ShepherdLogoRun.ReadAccount(service, first.TenantId, ct), logo);
            var secondRow = M1ShepherdLogoRun.ReadAccount(service, second.TenantId, ct);
            if (secondRow is not { LogicalName: "account" } || secondRow.Id != second.TenantId ||
                secondRow.GetAttributeValue<string>("new_tenantcode") != "c002" ||
                !string.IsNullOrEmpty(secondRow.GetAttributeValue<string>("new_logourl"))) throw Rejected();
        }
        using (var client = F7PublicLogoProbe.CreateClient())
        using (var response = await client.GetAsync(logo.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            if (response.StatusCode != HttpStatusCode.NotFound) throw Rejected();

        var shepherdNow = await M1CleanupBaseline.ReadAsync(environment.Shepherd, shepherd.OrganizationId, shepherd.Channel,
            environment.Connector, environment.ShepherdLine, ct).ConfigureAwait(false);
        var butlerNow = await M1CleanupBaseline.ReadAsync(environment.Butler, butler.OrganizationId, butler.Channel,
            environment.Connector, environment.ButlerLine, ct).ConfigureAwait(false);
        RequireCreationDelta(shepherd, butler, shepherdNow, butlerNow);
        window.RequireActiveM1();
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(root, $"{run:N}.first-logo-recovery-intent.json", original);
        await M1TenantSetup.CleanupF12Async(root, run, shepherd, butler, environment.Catalog, environment.Connector,
            environment.Settings, diagnostics, environment.ShepherdLine, environment.ButlerLine, window, ct).ConfigureAwait(false);
        _ = SchemaFiles.WriteNew(root, $"{run:N}.first-logo-recovery-confirmed.json", original);

        TestTenantManifest ReadChurch(string code) => TestTenantManifest.Load(artifactRoot, "goodshepherd20", code);
    }

    /// <summary>找出原 c001 的唯一精確公開網址，不從伺服器轉址或顯示資料猜目標。</summary>
    private static PublicAsset ReadLogo(string root, Guid run, Guid tenant, Guid organization)
    {
        var path = Path.Combine(root, $"{run:N}-c001.logo-intent.json");
        if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 2048) throw Rejected();
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 3, AllowDuplicateProperties = false });
        var receipt = document.RootElement.Deserialize<LogoReceipt>(ReceiptJson);
        if (receipt is null || receipt.Run != run || receipt.Organization != organization || receipt.Code != "c001" ||
            receipt.Tenant != tenant || !Uri.TryCreate(receipt.Url, UriKind.Absolute, out var url)) throw Rejected();
        var asset = new PublicAsset(url, receipt.Sha256);
        _ = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
        return asset;
    }

    /// <summary>逐個驗證本輪實際檔案，拒絕目錄、別名與不可查證項目，不使用任意遞迴。</summary>
    private static IEnumerable<string> ReadOriginalNames(string root)
    {
        SchemaDeploymentCli.EnsureNoLinks(root);
        foreach (var path in Directory.EnumerateFileSystemEntries(root))
        {
            if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
            yield return Path.GetFileName(path);
        }
    }

    /// <summary>固定分類，不回顯任何組織資料或憑據。</summary>
    private static InvalidDataException Rejected() => new("M1 first-logo recovery evidence or current scope was refused.");

    /// <summary>精確對照第一張圖的寫前收據欄位，不含會友或秘密。</summary>
    private sealed record LogoReceipt(Guid Run, Guid Organization, string Code, Guid Tenant, string Url, string Sha256);
}
