/*
檔案整體說明
目的與定位：離線驗證 F8 資料案例入場及 F12 清理前的前置條件。
主要功能與流程：在單案暫存目錄驗證專屬 D365 鎖，並以合成 SDK 列核對正式身分、精確完整集合及結果原因碼。
故障注入與斷言：錯包、舊鎖、缺列、外來主鍵、重複正式主鍵及分頁都要拒絕；同名不同主鍵仍可保留。拒絕後可獨占重開原鎖，證明沒有遺留控制代碼。精確原因碼斷言拒絕把入口失敗誤當資料層隔離成功。
使用邊界與維護：測試只建立自己擁有的暫存目錄，using 回收讀取租約，最後刪除該測試目錄。完全不載入組態秘密或建立遠端 SDK，成功結果僅代表離線守門。
*/
using System;
using System.IO;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>防護兩種入場依據：精確資源鎖及正式資料列識別集合。</summary>
public sealed class F8AccessLiveScopeTests
{
    /// <summary>F8 只借 D365 鎖；其他包的 SQL／LINE 鎖存在也不妨礙純 D365 作業。</summary>
    [Fact]
    public void D365Lock_RequiresOnlyF8AndReleasesHandle()
    {
        using var fixture = new LockFiles("lane=B wp=F8 start=2026-11-29T00:00:00.0000000+08:00");
        File.WriteAllText(Path.Combine(fixture.Root, "test-env-sql.lock"), "owned elsewhere");
        File.WriteAllText(Path.Combine(fixture.Root, "test-env-line.lock"), "owned elsewhere");
        using (F8AccessLiveScope.HoldLaneLock(fixture.Root))
        {
            if (OperatingSystem.IsWindows())
                Assert.Throws<IOException>(() => File.Open(fixture.Path, FileMode.Open, FileAccess.Write, FileShare.None));
        }
        using var exclusive = File.Open(fixture.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>錯包、重複欄位、舊鎖或不全的時間不能作為寫入授權或留下 handle。</summary>
    [Theory]
    [InlineData("lane=A wp=F8 start=2026-11-29T00:00:00.0000000+08:00", false)]
    [InlineData("lane=B wp=F7 start=2026-11-29T00:00:00.0000000+08:00", false)]
    [InlineData("lane=B lane=B wp=F8 start=2026-11-29T00:00:00.0000000+08:00", false)]
    [InlineData("lane=B wp=F8 start=2026-11-29", false)]
    [InlineData("lane=B wp=F8 start=2026-11-29T00:00:00.0000000+08:00", true)]
    public void D365Lock_AmbiguityIsRefused(string owner, bool legacy)
    {
        using var fixture = new LockFiles(owner);
        if (legacy) Directory.CreateDirectory(System.IO.Path.Combine(fixture.Root, "test-env.lock"));
        Assert.Throws<InvalidDataException>(() => F8AccessLiveScope.HoldLaneLock(fixture.Root));
        Assert.Equal(owner, File.ReadAllText(fixture.Path));
        using var exclusive = File.Open(fixture.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>資料層負向案例必須命中精確拒絕碼；相同拒絕旗標及空範圍不能掩蓋從未讀取資料的入口拒絕。</summary>
    [Theory]
    [InlineData("InvalidOwner", "InvalidScope")]
    [InlineData("InactiveActor", "InvalidOwner")]
    [InlineData("InvalidScope", "NoPermission")]
    public void Decision_DifferentDenialCannotSatisfyIsolation(string expected, string actual)
    {
        F8AccessLiveScope.RequireDecision(new AccessDecision(false, null, expected), null, expected);
        Assert.Throws<InvalidDataException>(() =>
            F8AccessLiveScope.RequireDecision(new AccessDecision(false, null, actual), null, expected));
    }

    /// <summary>精確拒絕碼不能抵銷錯誤的允許或範圍；合法對照必須同時具備允許旗標與正確範圍。</summary>
    [Fact]
    public void Decision_RequiresConsistentFlagScopeAndReason()
    {
        F8AccessLiveScope.RequireDecision(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"), ScopeLevel.Tenant, "Allowed");
        Assert.Throws<InvalidDataException>(() =>
            F8AccessLiveScope.RequireDecision(new AccessDecision(true, ScopeLevel.Self, "Allowed"), ScopeLevel.Tenant, "Allowed"));
        Assert.Throws<InvalidDataException>(() =>
            F8AccessLiveScope.RequireDecision(new AccessDecision(true, null, "InvalidOwner"), null, "InvalidOwner"));
        Assert.Throws<InvalidDataException>(() =>
            F8AccessLiveScope.RequireDecision(new AccessDecision(false, ScopeLevel.Tenant, "Allowed"), ScopeLevel.Tenant, "Allowed"));
    }

    /// <summary>兩筆名稱相同的正式 Contact 必須完整保留，只有精確主鍵集合可認定本輪擁有。</summary>
    [Fact]
    public void ExactCollection_KeepsSameNameDistinctIds()
    {
        var first = Contact(Guid.NewGuid());
        var second = Contact(Guid.NewGuid());
        var collection = new EntityCollection([first, second]);
        Assert.Equal(new[] { first, second }, F8AccessLiveScope.RequireRows(collection, "contact", 2));
        F8AccessLiveScope.RequireExactIds(collection.Entities, [first.Id, second.Id]);
    }

    /// <summary>以被截斷、外來或重複資料證明不會將不完整集合交給清理器。</summary>
    [Theory]
    [InlineData("page")]
    [InlineData("duplicate")]
    [InlineData("wrong-table")]
    [InlineData("wrong-primary-key")]
    [InlineData("over-limit")]
    [InlineData("wrong-roster")]
    [InlineData("missing-row")]
    [InlineData("duplicate-expected")]
    public void ExactCollection_ConflictsAndGapsAreRefused(string fault)
    {
        var first = Contact(Guid.NewGuid());
        var second = Contact(Guid.NewGuid());
        var collection = new EntityCollection([first, second]);
        Guid[] expected = [first.Id, second.Id];
        int maximum = 2;
        switch (fault)
        {
            case "page": collection.MoreRecords = true; break;
            case "duplicate": collection.Entities[1] = first; break;
            case "wrong-table": second.LogicalName = "account"; break;
            case "wrong-primary-key": second["contactid"] = Guid.NewGuid(); break;
            case "over-limit": maximum = 1; break;
            case "wrong-roster": expected[1] = Guid.NewGuid(); break;
            case "missing-row": collection.Entities.RemoveAt(1); break;
            case "duplicate-expected": expected[1] = expected[0]; collection.Entities.RemoveAt(1); break;
        }
        Assert.Throws<InvalidDataException>(() =>
            F8AccessLiveScope.RequireExactIds(F8AccessLiveScope.RequireRows(collection, "contact", maximum), expected));
    }

    /// <summary>建立兩筆都會使用的合成顯示資料，正式 ID 由個案分別提供。</summary>
    private static Entity Contact(Guid id) => new("contact", id) { ["contactid"] = id, ["lastname"] = "測試會友" };

    /// <summary>暫存根的唯一 owner，只建立純文字鎖並在各案例釋放控制代碼後刪除。</summary>
    private sealed class LockFiles : IDisposable
    {
        /// <summary>每個測試自有的隨機暫存位置。</summary>
        internal string Root { get; } = Directory.CreateTempSubdirectory("F8-scope-").FullName;

        /// <summary>與正式入口同名、只存在該次暫存根的模擬鎖。</summary>
        internal string Path { get; }

        /// <summary>以給定的合成擁有者設定測試鎖。</summary>
        internal LockFiles(string owner)
        {
            Path = System.IO.Path.Combine(Root, "test-env-d365.lock");
            File.WriteAllText(Path, owner);
        }

        /// <summary>只刪除本 fixture 建立的暫存根與受控內容。</summary>
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
