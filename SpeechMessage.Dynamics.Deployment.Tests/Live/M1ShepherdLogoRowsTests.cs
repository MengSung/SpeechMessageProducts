/*
檔案整體說明
目的與定位：用合成資料驗證 M1 甲、乙教會 Logo 更新和還原的正式列鍵邊界。
主要功能與流程：建立 F12 正式格式的測試清冊與合成 account 投影，驗證已確認 c001、c002 才能產生單欄條件更新；交換主鍵、圖片或代碼、版本與測試旗標錯誤、或目前圖示不是預期值時一律拒絕。
使用邊界與維護：不連 D365、IIS 或 LINE。每案只持有自己 GUID、合成資料及唯一暫存目錄；無共享狀態，退出時只清理當次目錄。編排案例另測第二筆失敗、重入只讀與拒絕冒用清冊。合成測試不代表圖片已公開或手機已顯示。
*/
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>測試固定 M1 教會範圍與精確 Logo 欄位，不使用產品環境。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdLogoRowsTests
{
    /// <summary>兩個代碼各以本輪正式主鍵取得精確單欄更新；現有版本必須傳給 SDK。</summary>
    [Theory]
    [InlineData("c001")]
    [InlineData("c002")]
    public void PublishAndClear_RequireExactAssetAndCurrentVersion(string code)
    {
        using var fixture = new Fixture(code);
        var publish = M1ShepherdLogoRows.Publish(fixture.Manifest, fixture.Account, fixture.Asset);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, publish.ConcurrencyBehavior);
        Assert.Equal(fixture.Account.Id, publish.Target.Id);
        Assert.Equal("17", publish.Target.RowVersion);
        Assert.Equal(fixture.Asset.Url.AbsoluteUri, Assert.Single(publish.Target.Attributes).Value);

        fixture.Account["new_logourl"] = fixture.Asset.Url.AbsoluteUri;
        fixture.Account.RowVersion = "18";
        M1ShepherdLogoRows.RequirePublished(fixture.Manifest, fixture.Account, fixture.Asset);
        var clear = M1ShepherdLogoRows.Clear(fixture.Manifest, fixture.Account, fixture.Asset);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, clear.ConcurrencyBehavior);
        Assert.Equal("18", clear.Target.RowVersion);
        Assert.Null(Assert.Single(clear.Target.Attributes).Value);
    }

    /// <summary>用第二租戶、其他包代碼、錯誤旗標、替換圖片或過期／缺漏版本注入，斷言無法建立寫入請求。</summary>
    [Theory]
    [InlineData("other-code")]
    [InlineData("wrong-row")]
    [InlineData("other-asset")]
    [InlineData("not-test")]
    [InlineData("wrong-current")]
    [InlineData("version")]
    [InlineData("unknown")]
    public void Publish_RejectsUnverifiedRowBeforeFormingRequest(string fault)
    {
        using var fixture = new Fixture(fault == "other-code" ? "c123" : "c001", confirmed: fault != "unknown");
        var asset = fixture.Asset;
        switch (fault)
        {
            case "wrong-row": fixture.Account["accountid"] = Guid.NewGuid(); break;
            case "other-asset": asset = Fixture.CreateAsset(Guid.NewGuid()); break;
            case "not-test": fixture.Account["new_istesttenant"] = new OptionSetValue(100000000); break;
            case "wrong-current": fixture.Account["new_logourl"] = asset.Url.AbsoluteUri; break;
            case "version": fixture.Account.RowVersion = "017"; break;
        }
        Assert.Throws<InvalidDataException>(() => M1ShepherdLogoRows.Publish(fixture.Manifest, fixture.Account, asset));
    }

    /// <summary>橋接只構成固定 M1 子程序輸入；別的租戶、未確認清冊與發佈／回收參數混用都拒絕，不啟動程序。</summary>
    [Theory]
    [InlineData("publish")]
    [InlineData("remove")]
    [InlineData("wrong-logo")]
    [InlineData("unconfirmed")]
    [InlineData("extraneous-source")]
    public void BridgeStart_UsesVerifiedTenantAndSingleOperation(string scenario)
    {
        using var fixture = new Fixture("c001", confirmed: scenario != "unconfirmed");
        var publish = scenario is "publish" or "wrong-logo" or "unconfirmed";
        var path = publish || scenario == "extraneous-source" ? Path.Combine(fixture.Root, "synthetic-file.png") : null;
        var asset = scenario == "wrong-logo" ? Fixture.CreateAsset(Guid.NewGuid()) : fixture.Asset;
        if (scenario is not ("publish" or "remove"))
        {
            Assert.Throws<InvalidDataException>(() => M1VmLogoBridge.BuildStart(fixture.Root, fixture.Manifest, asset, publish, path));
            return;
        }

        var start = M1VmLogoBridge.BuildStart(fixture.Root, fixture.Manifest, asset, publish, path);
        Assert.False(start.UseShellExecute);
        Assert.True(start.RedirectStandardOutput && start.RedirectStandardError && start.CreateNoWindow);
        Assert.Equal(fixture.Root, start.WorkingDirectory);
        Assert.Equal("M1", start.Environment["SPEECHMESSAGE_3P_LIVE_WP"]);
        Assert.Equal(fixture.Account.Id.ToString("N"), start.Environment["SPEECHMESSAGE_M1_LOGO_TENANT"]);
        Assert.Equal(publish ? "Publish" : "Remove", start.Environment["SPEECHMESSAGE_M1_LOGO_OPERATION"]);
        Assert.Equal(path ?? "", start.Environment["SPEECHMESSAGE_M1_LOGO_SOURCE"]);
    }

    /// <summary>兩教會 Logo 應各自有獨立意圖與完成收據；第二張的失敗不會重發第一張或冒稱整對已驗。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pair_PersistsIntentBeforePublishAndRecordsOnlyConfirmedResult(bool rejectSecond)
    {
        using var first = new Fixture("c001");
        using var second = new Fixture("c002");
        var run = Guid.NewGuid();
        var firstAsset = first.Asset;
        var secondAsset = Fixture.CreateAsset(second.Manifest.TenantId, "a" + firstAsset.Sha256[1..]);
        string[] seen = new string[2];
        int calls = 0;
        Task Publish(TestTenantManifest manifest, PublicAsset asset, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Single(Directory.GetFiles(first.Root, $"*-{manifest.Code}.logo-intent.json"));
            seen[calls++] = manifest.Code;
            if (rejectSecond && manifest.Code == "c002") throw new IOException("Synthetic public readback failure.");
            return Task.CompletedTask;
        }

        var action = () => M1ShepherdLogoRun.PublishPair(first.Root, run, Guid.NewGuid(), first.Manifest, firstAsset,
            second.Manifest, secondAsset, Publish, CancellationToken.None);
        if (rejectSecond) await Assert.ThrowsAsync<IOException>(action);
        else await action();
        Assert.Equal("c001,c002", string.Join(',', seen));
        Assert.Single(Directory.GetFiles(first.Root, "*-c001.logo-confirmed.json"));
        Assert.Equal(rejectSecond ? 0 : 1, Directory.GetFiles(first.Root, "*-c002.logo-confirmed.json").Length);
    }

    /// <summary>相同圖片摘要不能冒充甲乙兩張不同 Logo，拒絕必須在發布委派及落檔前完成。</summary>
    [Fact]
    public async Task Pair_DuplicateImageStopsBeforeBothWrites()
    {
        using var first = new Fixture("c001");
        using var second = new Fixture("c002");
        await Assert.ThrowsAsync<InvalidDataException>(() => M1ShepherdLogoRun.PublishPair(first.Root, Guid.NewGuid(), Guid.NewGuid(),
            first.Manifest, first.Asset, second.Manifest, second.Asset, (_, _, _) => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(first.Root, "*.logo-intent.json"));
    }

    /// <summary>有回收寫前證據但未完成時，續跑只查證不重送；回收順序與個別證據須固定。</summary>
    [Fact]
    public async Task Cleanup_ContinuesWithReadbackAfterInterruptedRemove()
    {
        using var first = new Fixture("c001");
        using var second = new Fixture("c002");
        var run = Guid.NewGuid();
        var org = Guid.NewGuid();
        var asset = Fixture.CreateAsset(second.Manifest.TenantId, "a" + first.Asset.Sha256[1..]);
        await M1ShepherdLogoRun.PublishPair(first.Root, run, org, first.Manifest, first.Asset, second.Manifest, asset,
            (_, _, _) => Task.CompletedTask, CancellationToken.None);

        var seen = new System.Collections.Generic.List<string>();
        bool interrupt = true;
        Task Remove(TestTenantManifest manifest, PublicAsset _, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Single(Directory.GetFiles(first.Root, $"*-{manifest.Code}.logo-remove-intent.json"));
            seen.Add("remove:" + manifest.Code);
            if (interrupt) throw new IOException("Synthetic result not yet available.");
            return Task.CompletedTask;
        }
        Task Verify(TestTenantManifest manifest, PublicAsset _, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            seen.Add("read:" + manifest.Code);
            return Task.CompletedTask;
        }

        Task Cleanup() => M1ShepherdLogoRun.CleanupPair(first.Root, run, org, first.Manifest, first.Asset,
            second.Manifest, asset, Remove, Verify, CancellationToken.None);
        await Assert.ThrowsAsync<IOException>(Cleanup);
        interrupt = false;
        await Cleanup();
        Assert.Equal("remove:c002,read:c002,remove:c001,read:c001", string.Join(',', seen));
        Assert.Equal(2, Directory.GetFiles(first.Root, "*.logo-removed.json").Length);
    }

    /// <summary>只擁有純合成投影、已知 URL 與當次 F12 清冊檔案；關閉時移除該測試獨占的根目錄。</summary>
    private sealed class Fixture : IDisposable
    {
        private const string Sha = "26a816e488ac33b21a573e486738e9dea4020ebb0ce93163a6903bdbbde6e856";
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("m1-shepherd-logo-");

        /// <summary>以真 F12 格式生成合成確認清冊，失敗時回收暫存根。</summary>
        internal Fixture(string code, bool confirmed = true)
        {
            try
            {
                var id = Guid.NewGuid();
                var original = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", code,
                    [new("account", id), new("new_slotrequest", Guid.NewGuid())]);
                original.Save(root.FullName);
                Manifest = confirmed ? original.RecordCreationOutcome(root.FullName, TestTenantCreationOutcome.Confirmed) : original;
                Account = new Entity("account", id)
                {
                    RowVersion = "17", ["accountid"] = id, ["new_tenantcode"] = code,
                    ["statecode"] = new OptionSetValue(0), ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001)
                };
                Asset = CreateAsset(id);
            }
            catch { root.Delete(recursive: true); throw; }
        }

        /// <summary>該測試持有的不可變租戶正式清冊。</summary>
        internal TestTenantManifest Manifest { get; }

        /// <summary>合成的服務端單列投影，刻意允許案例注入範圍與版本故障。</summary>
        internal Entity Account { get; }

        /// <summary>格式正確但未向任何網站發布的合成 Logo。</summary>
        internal PublicAsset Asset { get; }

        /// <summary>合成子程序規格使用的獨占暫存根，測試不在此執行腳本。</summary>
        internal string Root => root.FullName;

        /// <summary>依 F7 格式組合核定測試網址及純合成檔名；不執行 HTTP。</summary>
        internal static PublicAsset CreateAsset(Guid id, string sha = Sha) =>
            new(new Uri($"https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/{id:N}/{sha[..16]}-0123456789abcdef.png"), sha);

        /// <summary>只釋放測試擁有的暫存目錄，沒有 SDK、程序或背景工作需要排空。</summary>
        public void Dispose() => root.Delete(recursive: true);
    }
}
