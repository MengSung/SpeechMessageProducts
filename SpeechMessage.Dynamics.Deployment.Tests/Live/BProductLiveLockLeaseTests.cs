/*
檔案整體說明
目的與定位：線B F7／F9實機入口三資源鎖的離線防護，證明只有正確lane與工作包才能在讀取任何Secrets之前持有鎖。
主要功能與流程：每案只在自有Temp目錄寫合成鎖，呼叫正式同流程helper並以獨占重開證明D365→SQL→LINE三handle在成功、部分失敗及重複關閉後確定釋放。
故障注入與斷言：錯lane、錯wp、未知／重複token、非法時間、舊單鎖及超量文字必須拒絕；F7與F9互不借鎖，失敗不刪外部鎖、不改原bytes。
使用邊界與維護：無SDK、HTTP、金鑰或正式資源；單案owner只刪除自己建立且仍在Temp根內的目錄。測試不帶Live3P，不以離線handle結果宣稱實機已取得環境鎖。
*/
using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>三個鎖屬同一工作包，任何一個不符都不能讓helper返回成功租約。</summary>
public sealed class BProductLiveLockLeaseTests
{
    /// <summary>兩個合法工作包都要完整持有三handle，持有時不可覆寫；結束後可獨占開啟且原bytes不變。</summary>
    [Theory]
    [InlineData("F7")]
    [InlineData("F9")]
    public void ValidOwner_HoldsThreeInOrder_ThenReleasesAll(string package)
    {
        using var f = new Files(package);
        var before = f.Paths.Select(File.ReadAllBytes).ToArray();
        using (var lease = BProductLiveLockLease.AcquireFromDirectory(f.Root, package))
        {
            foreach (var path in f.Paths) Assert.Throws<IOException>(() => File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None));
            lease.Dispose(); lease.Dispose();
        }
        for (int i = 0; i < f.Paths.Length; i++)
        {
            Assert.Equal(before[i], File.ReadAllBytes(f.Paths[i]));
            using var exclusive = File.Open(f.Paths[i], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    /// <summary>第三把鎖owner不符時，已取得的D365／SQL必須回收且不改寫或刪除任何鎖。</summary>
    [Fact]
    public void ThirdLockWrongOwner_ReleasesEarlierHandlesWithoutMutation()
    {
        using var f = new Files("F9"); File.WriteAllText(f.Paths[2], Files.Text("F7"), new UTF8Encoding(false));
        var before = f.Paths.Select(File.ReadAllBytes).ToArray();
        Assert.Throws<InvalidDataException>(() => BProductLiveLockLease.AcquireFromDirectory(f.Root, "F9"));
        for (int i = 0; i < f.Paths.Length; i++)
        {
            Assert.Equal(before[i], File.ReadAllBytes(f.Paths[i]));
            using var exclusive = File.Open(f.Paths[i], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    /// <summary>鎖本文只是精確互斥協定，不接受同形、重複、未知欄、錯lane、錯包或無時區時間。</summary>
    [Theory]
    [InlineData("lane=A wp=F9 start=2026-11-29T00:00:00.0000000+08:00")]
    [InlineData("lane=B wp=F5 start=2026-11-29T00:00:00.0000000+08:00")]
    [InlineData("lane=B lane=B wp=F9 start=2026-11-29T00:00:00.0000000+08:00")]
    [InlineData("lane=B wp=F9 start=2026-11-29T00:00:00.0000000+08:00 extra=x")]
    [InlineData("lane=B wp=F9 start=2026-11-29 00:00")]
    public void AmbiguousText_RefusedBeforeResources(string text) => Assert.Throws<InvalidDataException>(() => BProductLiveLockLease.RequireOwner(text, "F9"));

    /// <summary>舊單鎖與無界檔案都不能放行；失敗後已開handle確定回收。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyOrOversizedFile_RefusesAndReleases(bool legacy)
    {
        using var f = new Files("F9");
        File.WriteAllText(legacy ? Path.Combine(f.Root, "test-env.lock") : f.Paths[1], legacy ? "legacy" : new string('x', 4097));
        Assert.Throws<InvalidDataException>(() => BProductLiveLockLease.AcquireFromDirectory(f.Root, "F9"));
        using var exclusive = File.Open(f.Paths[0], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>唯一Temp目錄owner，失敗路徑using仍清理；不觸碰ProgramData正式鎖。</summary>
    private sealed class Files : IDisposable
    {
        private static readonly string[] Resources = ["d365", "sql", "line"];
        /// <summary>只屬本案的隨機Temp根，正式ProgramData路徑不可注入此fixture。</summary>
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "b-live-lock-" + Guid.NewGuid().ToString("N"));
        /// <summary>固定順序三檔，所有handle由被測helper接管到Dispose。</summary>
        internal string[] Paths { get; }
        /// <summary>逐檔建立本案三資源，名稱及次序與正式helper一致，內容只有合成公開純值。</summary>
        internal Files(string package)
        {
            Directory.CreateDirectory(Root);
            Paths = Resources.Select(resource => Path.Combine(Root, "test-env-" + resource + ".lock")).ToArray();
            foreach (var path in Paths) File.WriteAllText(path, Text(package), new UTF8Encoding(false));
        }
        /// <summary>固定round-trip時間，未自行新增鎖到期規則。</summary>
        internal static string Text(string package) => "lane=B wp=" + package + " start=2026-11-29T00:00:00.0000000+08:00";
        /// <summary>只刪除本案確定的Temp子目錄，正式鎖從未被本fixture建立或刪除。</summary>
        public void Dispose() => Directory.Delete(Root, true);
    }
}
