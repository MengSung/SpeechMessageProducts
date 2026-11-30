/*
檔案整體說明
目的與定位：管理 M1 甲乙教會的兩張合成 Logo，銜接 F12 清冊、F7 公開圖片與核定測試 D365。
主要功能與流程：先從獨立合成圖片產生兩張不同 Logo；兩份已確認的同輪正式租戶、網址及摘要都驗證後，逐張保存不可覆寫的意圖。檔案經 VM 橋接發布並由公開 HTTP 核對，再以精確版本條件更新 account Logo，獨立讀回後保存確認證據。清理反序處理已知所有權的圖片，沿用原證據並讀回 account 欄位及 HTTP 404；回應不明時只做唯讀驗證。
使用邊界與維護：實機呼叫只在核定測試組織，必須借用有效 M1 鎖。每次 HTTP、SDK 及本機影像均由單次 owner 關閉，不保留會友資料、憑據或可變背景工作。回應不明時保留寫前證據，不重做。離線測試使用合成清冊與受控委派，不能充當外部發布或手機結果。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單回合保留兩張 Logo 的發佈意圖與獨立讀回，不執行 LINE 發送。</summary>
internal static class M1ShepherdLogoRun
{
    private static readonly Uri AssetsUrl = new("https://gs2-test.speechmessage.com.tw/assets/");

    /// <summary>核對範圍及兩圖相異，再依固定順序寫前證據與逐張獨立驗收。</summary>
    internal static async Task PublishPair(string root, Guid run, Guid organization, TestTenantManifest first, PublicAsset firstAsset,
        TestTenantManifest second, PublicAsset secondAsset, Func<TestTenantManifest, PublicAsset, CancellationToken, Task> publish,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ct.ThrowIfCancellationRequested();
        var assets = DescribePair(root, run, organization, first, firstAsset, second, secondAsset);
        foreach (var entry in assets)
        {
            var intent = Path.Combine(root, Name(entry, "intent"));
            var confirmed = Path.Combine(root, Name(entry, "confirmed"));
            if (M1TenantCleanupBinding.Exists(intent) || M1TenantCleanupBinding.Exists(confirmed)) throw Rejected();
        }
        await PublishOne(first, firstAsset, assets[0]).ConfigureAwait(false);
        await PublishOne(second, secondAsset, assets[1]).ConfigureAwait(false);

        async Task PublishOne(TestTenantManifest manifest, PublicAsset asset, Receipt entry)
        {
            ct.ThrowIfCancellationRequested();
            _ = SchemaFiles.WriteNew(root, Name(entry, "intent"), entry);
            await publish(manifest, asset, ct).ConfigureAwait(false);
            _ = SchemaFiles.WriteNew(root, Name(entry, "confirmed"), entry);
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>以產品的圖片儲存與 M1 實機橋接發佈兩圖，不改 F7 註冊或借用線 B 的鎖。</summary>
    internal static async Task<(PublicAsset First, PublicAsset Second)> PublishLiveAsync(string evidenceRoot, Guid run,
        OrganizationDefinition target, Guid organization, IOrganizationConnector connector, F5PushLiveLockLease window,
        TestTenantManifest first, TestTenantManifest second, CancellationToken ct)
    {
        window.RequireActiveM1();
        ct.ThrowIfCancellationRequested();
        RequireTenant(first, "c001");
        RequireTenant(second, "c002");
        if (first.TenantId == second.TenantId) throw Rejected();
        using (var verified = M1ShepherdMachinePush.OpenVerified(connector, target, organization, ct)) { }
        var repository = DeploymentCli.FindRepositoryRoot();
        using var fixture = new FixtureRoot();
        await using var store = new FileSystemPublicAssetStore(new AssetOptions(fixture.Path, AssetsUrl));
        var firstAsset = await PrepareLogo(store, first.TenantId, new Rgba32(30, 96, 161, 255), ct).ConfigureAwait(false);
        var secondAsset = await PrepareLogo(store, second.TenantId, new Rgba32(132, 62, 34, 255), ct).ConfigureAwait(false);
        using var client = F7PublicLogoProbe.CreateClient();
        await PublishPair(evidenceRoot, run, organization, first, firstAsset, second, secondAsset, PublishOne, ct)
            .ConfigureAwait(false);
        return (firstAsset, secondAsset);

        async Task PublishOne(TestTenantManifest manifest, PublicAsset asset, CancellationToken token)
        {
            var file = F7PublicLogoProbe.RequirePublishedPath(asset, manifest.TenantId);
            var source = Path.Combine(fixture.Path, "GoodShepherd2", manifest.TenantId.ToString("N"), file);
            await M1VmLogoBridge.RunAsync(repository, manifest, asset, publish: true, source, window, token).ConfigureAwait(false);
            // 已確認的檔案結果必須保全，不能因呼叫者晚到取消而漏掉後續對帳所需的證據。
            using (var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            {
                await F7PublicLogoProbe.VerifyAsync(client, asset, manifest.TenantId, readDeadline.Token).ConfigureAwait(false);
                var fileReceipt = new Receipt(run, organization, manifest.Code, manifest.TenantId, asset.Url.AbsoluteUri, asset.Sha256);
                _ = SchemaFiles.WriteNew(evidenceRoot, Name(fileReceipt, "file"), fileReceipt);
            }
            window.RequireActiveM1();
            using (var write = M1ShepherdMachinePush.OpenVerified(connector, target, organization, token))
            {
                var request = M1ShepherdLogoRows.Publish(manifest, ReadAccount(new ReadOnlyOrganizationService(write.Service), manifest.TenantId, token), asset);
                token.ThrowIfCancellationRequested();
                if (write.Service.Execute(request) is not UpdateResponse) throw Rejected();
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var verify = M1ShepherdMachinePush.OpenVerified(connector, target, organization, deadline.Token);
            M1ShepherdLogoRows.RequirePublished(manifest,
                ReadAccount(new ReadOnlyOrganizationService(verify.Service), manifest.TenantId, deadline.Token), asset);
        }
    }

    /// <summary>只讀出本輪精確 account 所需的正式列鍵、旗標、目前欄位值及版本。</summary>
    internal static Entity ReadAccount(ReadOnlyOrganizationService service, Guid tenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("account", tenant, new ColumnSet("accountid", "new_tenantcode", "statecode",
            "new_istenant", "new_istesttenant", "new_logourl", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        return row;
    }

    /// <summary>同輪清理先重驗兩份意圖與已知範圍，反序只對可證明本輪所有權的檔案發出一次移除。</summary>
    internal static async Task CleanupPair(string root, Guid run, Guid organization, TestTenantManifest first, PublicAsset firstAsset,
        TestTenantManifest second, PublicAsset secondAsset, Func<TestTenantManifest, PublicAsset, CancellationToken, Task> remove,
        Func<TestTenantManifest, PublicAsset, CancellationToken, Task> requireGone, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(requireGone);
        ct.ThrowIfCancellationRequested();
        var entries = DescribePair(root, run, organization, first, firstAsset, second, secondAsset);
        var firstState = ReadState(root, entries[0]);
        var secondState = ReadState(root, entries[1]);
        await RemoveOne(second, secondAsset, entries[1], secondState).ConfigureAwait(false);
        await RemoveOne(first, firstAsset, entries[0], firstState).ConfigureAwait(false);
        if (firstState is CleanupState.Unknown || secondState is CleanupState.Unknown) throw Rejected();

        async Task RemoveOne(TestTenantManifest manifest, PublicAsset asset, Receipt entry, CleanupState state)
        {
            if (state is CleanupState.NotStarted or CleanupState.Unknown) return;
            ct.ThrowIfCancellationRequested();
            if (state == CleanupState.Known)
            {
                _ = SchemaFiles.WriteNew(root, Name(entry, "remove-intent"), entry);
                await remove(manifest, asset, ct).ConfigureAwait(false);
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await requireGone(manifest, asset, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (state != CleanupState.Removed) _ = SchemaFiles.WriteNew(root, Name(entry, "removed"), entry);
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>只移除與原回合及租戶主鍵對應的圖片；清除 account 與公開檔後，各以獨立唯讀操作確認。</summary>
    internal static async Task CleanupLiveAsync(string root, Guid run, OrganizationDefinition target, Guid organization,
        IOrganizationConnector connector, F5PushLiveLockLease window, TestTenantManifest first, PublicAsset firstAsset,
        TestTenantManifest second, PublicAsset secondAsset, CancellationToken ct)
    {
        window.RequireActiveM1();
        var repository = DeploymentCli.FindRepositoryRoot();
        using var client = F7PublicLogoProbe.CreateClient();
        await CleanupPair(root, run, organization, first, firstAsset, second, secondAsset, Remove, VerifyGone, ct).ConfigureAwait(false);

        async Task Remove(TestTenantManifest manifest, PublicAsset asset, CancellationToken token)
        {
            window.RequireActiveM1();
            using (var write = M1ShepherdMachinePush.OpenVerified(connector, target, organization, token))
            {
                var row = ReadAccount(new ReadOnlyOrganizationService(write.Service), manifest.TenantId, token);
                if (string.IsNullOrEmpty(row.GetAttributeValue<string>("new_logourl")))
                    M1ShepherdLogoRows.RequireCleared(manifest, row, asset);
                else
                {
                    var clear = M1ShepherdLogoRows.Clear(manifest, row, asset);
                    token.ThrowIfCancellationRequested();
                    if (write.Service.Execute(clear) is not UpdateResponse) throw Rejected();
                }
            }
            RequireAccountCleared(manifest, asset, token);
            await M1VmLogoBridge.RunAsync(repository, manifest, asset, publish: false, png: null, window, token).ConfigureAwait(false);
        }

        async Task VerifyGone(TestTenantManifest manifest, PublicAsset asset, CancellationToken token)
        {
            window.RequireActiveM1();
            RequireAccountCleared(manifest, asset, token);
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (reply.StatusCode != HttpStatusCode.NotFound || reply.RequestMessage?.RequestUri is Uri actual && actual != asset.Url)
                throw Rejected();
        }

        void RequireAccountCleared(TestTenantManifest manifest, PublicAsset asset, CancellationToken token)
        {
            using var verify = M1ShepherdMachinePush.OpenVerified(connector, target, organization, token);
            M1ShepherdLogoRows.RequireCleared(manifest,
                ReadAccount(new ReadOnlyOrganizationService(verify.Service), manifest.TenantId, token), asset);
        }
    }

    /// <summary>每張圖的檔案、資料列及移除證據只接受同一不可變收據；不從檔名或成功狀態反推所有權。</summary>
    private static CleanupState ReadState(string root, Receipt expected)
    {
        var intent = HasReceipt("intent");
        var known = HasReceipt("file") | HasReceipt("confirmed");
        var remove = HasReceipt("remove-intent");
        var removed = HasReceipt("removed");
        if ((known && !intent) || (remove && !known) || (removed && !remove)) throw Rejected();
        return removed ? CleanupState.Removed : remove ? CleanupState.RemovePending : known ? CleanupState.Known :
            intent ? CleanupState.Unknown : CleanupState.NotStarted;

        bool HasReceipt(string stage)
        {
            var path = Path.Combine(root, Name(expected, stage));
            if (!M1TenantCleanupBinding.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
            if (!JsonElement.DeepEquals(json.RootElement, JsonSerializer.SerializeToElement(expected, SchemaFiles.Json))) throw Rejected();
            return true;
        }
    }

    /// <summary>區分未開始、外部結果未知、已證明可移除、已送出需查證與完成。</summary>
    private enum CleanupState { NotStarted, Unknown, Known, RemovePending, Removed }

    /// <summary>在無外部寫入的暫存圖片根使用產品儲存，將合成圖的編碼與圖片資源交由既有 owner 釋放。</summary>
    private static async Task<PublicAsset> PrepareLogo(FileSystemPublicAssetStore store, Guid tenant, Rgba32 color, CancellationToken ct)
    {
        using var source = new MemoryStream();
        using (var logo = new Image<Rgba32>(257, 143, color)) await logo.SaveAsPngAsync(source, ct).ConfigureAwait(false);
        source.Position = 0;
        return await store.PutTenantLogoAsync(new AssetScope("GoodShepherd2", tenant), source, ct).ConfigureAwait(false);
    }

    /// <summary>兩份已確認清冊與圖片必須各自匹配；驗證完兩份才允許第一筆外部操作。</summary>
    private static Receipt[] DescribePair(string root, Guid run, Guid organization, TestTenantManifest first, PublicAsset firstAsset,
        TestTenantManifest second, PublicAsset secondAsset)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty || organization == Guid.Empty) throw Rejected();
        RequireTenant(first, "c001");
        RequireTenant(second, "c002");
        if (first.TenantId == second.TenantId || firstAsset.Sha256 == secondAsset.Sha256) throw Rejected();
        _ = F7PublicLogoProbe.RequirePublishedPath(firstAsset, first.TenantId);
        _ = F7PublicLogoProbe.RequirePublishedPath(secondAsset, second.TenantId);
        return [new(run, organization, first.Code, first.TenantId, firstAsset.Url.AbsoluteUri, firstAsset.Sha256),
            new(run, organization, second.Code, second.TenantId, secondAsset.Url.AbsoluteUri, secondAsset.Sha256)];
    }

    /// <summary>固定產品、測試組織及本計畫的代碼，只有已確認 F12 清冊可取正式租戶 ID。</summary>
    private static void RequireTenant(TestTenantManifest manifest, string expected)
    {
        if (manifest is not { Organization: "goodshepherd20", Product: "GoodShepherd2", CreationOutcome: TestTenantCreationOutcome.Confirmed } ||
            manifest.Code != expected || manifest.TenantId == Guid.Empty) throw Rejected();
    }

    /// <summary>固定名稱只包含當次回合及已核定代碼，階段由本類別選定。</summary>
    private static string Name(Receipt entry, string stage) => $"{entry.Run:N}-{entry.Code}.logo-{stage}.json";

    /// <summary>僅保留公開圖片、正式租戶及本輪操作範圍，無來源位元組或秘密。</summary>
    private sealed record Receipt(Guid Run, Guid Organization, string Code, Guid Tenant, string Url, string Sha256);

    /// <summary>產生與清除均限本次系統暫存根；未曾把 VM 目錄、使用者路徑或 SDK 資源交給此 owner。</summary>
    private sealed class FixtureRoot : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("speechmessage-m1-logos-");

        /// <summary>本輪唯一合成圖片根，用完後從本機移除。</summary>
        internal string Path => directory.FullName;

        /// <summary>子程序與圖檔 owner 均排空後才回收本輪暫存資料。</summary>
        public void Dispose() => directory.Delete(recursive: true);
    }

    /// <summary>不輸出外部回應或路徑，保留操作意圖供核對。</summary>
    private static InvalidDataException Rejected() => new("M1 Shepherd logo run was not confirmed.");
}
