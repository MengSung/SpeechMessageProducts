/*
檔案整體說明
目的與定位：部署 CLI 的導覽回歸試驗。使用記憶體 XML 及固定清冊，沒有實機、帳密或業務資料。
主要功能與流程：以相同顯示名但不同 ID 的舊項、碰撞、局部套用和異動注入，驗證只追加、重跑及拒絕覆寫。
另以合成 SDK 元件模擬草稿刪除、換圖、回執錯置與重複，以不同組織識別和取消驗證零寫入與歸還租約。
使用獨立暫存目錄核對協作鎖互斥與釋放，最後清除空目錄，記憶體組織只由該測試範圍持有及釋放。
使用邊界與維護：每案自行持有文件副本，不共用 SDK 或背景工作。透過正式組織關卡與精確原文斷言確認隔離，
無法在離線環境代替 D365 已發佈內容、登入身分或瀏覽器呈現的獨立驗收。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Xml.Linq;
using System.Xml;
using Microsoft.Xrm.Sdk;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>限定好牧人測試組織及部署模式，驗證誤傳參數不會成為其他組織的寫入入口。</summary>
public sealed class Gs2NavigationTests
{
    private const string Before = "<SiteMap>\r\n<Area Id='Workplace' Title='共用'/><Area Id='CS' Title='共用'/><Area Id='Settings'/><Area Id='HLP'/></SiteMap>";

    /// <summary>原有同名區域必須原字串保留。逐筆確認原生入口唯一、權限與圖示，第二次合併不再增加任何節點。</summary>
    [Fact]
    public void Append_KeepsAllOriginalBytesAndNativeRoutes()
    {
        var catalog = Gs2Navigation.Load();
        var after = Gs2Navigation.Merge(Before, catalog);
        Assert.StartsWith(Before[..^10], after, StringComparison.Ordinal);
        var areas = XElement.Parse(after).Elements("Area").Skip(4).ToArray();
        Assert.Equal(10, areas.Length);
        Assert.Equal(34, areas.Elements("Group").Count());
        var links = areas.Descendants("SubArea").ToArray();
        Assert.Equal(94, links.Length);
        Assert.Equal(94, links.Select(x => (string?)x.Attribute("Entity")).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(links, link =>
        {
            Assert.Null(link.Attribute("Url"));
            Assert.Equal("Write", (string?)link.Element("Privilege")?.Attribute("Privilege"));
            Assert.Equal("sitemap", (string?)link.Element("Privilege")?.Attribute("Entity"));
            Assert.Equal("$webresource:new_/icons/" + (string?)link.Attribute("Entity") + "_32.png", (string?)link.Attribute("Icon"));
        });
        Assert.Equal(after, Gs2Navigation.Merge(after, catalog));
    }

    /// <summary>插入部分新區、同實體舊捷徑、已變更的目標標題和外部實體宣告，均須停止而非移除或替換。</summary>
    [Fact]
    public void Conflict_RejectsPartialAndAlteredDeployments()
    {
        var catalog = Gs2Navigation.Load();
        var after = Gs2Navigation.Merge(Before, catalog);
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Merge(Before.Insert(9, "<Area Id='extra'/>"), catalog));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Merge(Before.Replace("Id='HLP'/>",
            "Id='HLP'><Group Id='GS2_CARE'/></Area>", StringComparison.Ordinal), catalog));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Merge(Before.Replace("Id='HLP'/>","Id='HLP'><Group><SubArea Entity='NEW_CARETASK'/></Group></Area>", StringComparison.Ordinal), catalog));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Merge(after.Replace("會友牧養","意外變動",StringComparison.Ordinal), catalog));
        Assert.Throws<XmlException>(() => Gs2Navigation.Merge("<!DOCTYPE x>" + Before, catalog));
        var copy = new XElement(catalog);
        var entries = copy.Descendants("Entry").Take(2).ToArray();
        entries[1].SetAttributeValue("entity", (string?)entries[0].Attribute("entity"));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Merge(Before, copy));
        Assert.Equal(after, Gs2Navigation.Merge(Before, catalog));
    }

    /// <summary>合成錯組織與未帶指紋的請求，兩者都必須在取得連線之前被拒絕。</summary>
    [Fact]
    public void Target_IsExplicitAndWriteIsKnown()
    {
        Assert.True(ProductionGuard.IsWrite(["gs2-navigation", "apply"]));
        Assert.False(ProductionGuard.IsWrite(["gs2-navigation", "plan"]));
        Assert.False(Gs2Navigation.Valid(["gs2-navigation","apply","--org","goodshepherd20"]));
        Assert.False(Gs2Navigation.Valid(["gs2-navigation","plan","--org","association"]));
        Assert.True(Gs2Navigation.Valid(["gs2-navigation","plan","--org","goodshepherd20"]));
        string[] apply = ["gs2-navigation", "apply", "--org", "goodshepherd20", "--sha256", new string('A', 64)];
        Assert.True(Gs2Navigation.Valid(apply));
        Assert.False(Gs2Navigation.Valid([.. apply, "--production"]));
        Assert.False(Gs2Navigation.Valid([.. apply[..^1], new string('a', 64)]));
        Assert.False(Gs2Navigation.Valid([.. apply[..^1], new string('F', 63)]));
        var catalog = OrganizationCatalog.Parse("""
            {"schemaVersion":1,"organizations":[{"name":"synthetic","host":"demo.invalid","kind":"production","switchState":"off","tierOverrides":[]}]}
            """);
        Assert.Throws<InvalidDataException>(() => ProductionGuard.Inspect(
            ["gs2-navigation", "apply", "--org", "synthetic", "--production"], catalog, default));
    }

    /// <summary>已取消時不可連線。同名組織的識別碼不同時只准一次核身，禁止任何寫入並歸還當次獨占租約。</summary>
    [Fact]
    public void Inspect_RejectsUnexpectedOrganizationAndDrainsLease()
    {
        using var database = new MemoryOrganization();
        var service = new Organizations.NamedRegistrationService(database, "goodshepherd20");
        var connector = new ProbeConnector(service);
        var catalog = OrganizationCatalog.LoadDefault();
        string[] args = ["gs2-navigation", "inspect", "--org", "goodshepherd20"];
        Assert.Throws<OperationCanceledException>(() => Gs2Navigation.Run(args, catalog, connector, TextWriter.Null, new CancellationToken(true)));
        Assert.Equal(0, connector.Calls);
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.Run(args, catalog, connector, TextWriter.Null, default));
        Assert.Equal(1, connector.Calls);
        Assert.Equal(1, service.IdentityReads);
        Assert.Equal(1, connector.Returns);
        Assert.Empty(database.Writes);
    }

    /// <summary>借用單案的核身替身，不讀取連線設定。測試結束由案例自行釋放資料庫，租約只紀錄是否確實歸還。</summary>
    private sealed class ProbeConnector(IOrganizationService service) : IOrganizationConnector
    {
        /// <summary>核對取消發生在 Connect 以前，錯誤組織不應反覆建立租約。</summary>
        internal int Calls { get; private set; }

        /// <summary>拒絕後應等於建立次數，避免連線仍由錯誤路徑持有。</summary>
        internal int Returns { get; private set; }

        /// <summary>只借出給固定測試名稱並建立全新歸還委派，絕不建立任何網路連線。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Calls++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>即使文字完全等於核定候選，刪除中、未知狀態與非預期版本也不可當作可以續發的草稿。</summary>
    [Fact]
    public void Draft_RejectsDeletedUnknownAndVersionDrift()
    {
        Assert.True(Gs2Navigation.ValidState(0, 0, true, true));
        Assert.True(Gs2Navigation.ValidState(0, 1, false, false));
        Assert.False(Gs2Navigation.ValidState(0, 0, true, false));
        Assert.False(Gs2Navigation.ValidState(0, 1, true, false));
        Assert.False(Gs2Navigation.ValidState(0, 2, false, false));
        Assert.False(Gs2Navigation.ValidState(0, 3, false, false));
        Assert.False(Gs2Navigation.ValidState(0, null, false, false));
        Assert.False(Gs2Navigation.ValidState(null, 1, false, false));
    }

    /// <summary>發布前後各按本批建立收據驗證。模擬刪除、內容替換、名稱互換、重複和漏列，失敗後原始收據仍可重驗。</summary>
    [Fact]
    public void ImageBatch_RequiresCompleteUnchangedReceipts()
    {
        byte[] bytes = [1, 2, 3];
        var id = Guid.NewGuid();
        var expected = new Dictionary<Guid, (string Name, string Hash)>
        {
            [id] = ("image.png", Convert.ToHexString(SHA256.HashData(bytes)))
        };
        var row = new Entity("webresource", id)
        {
            ["name"] = "image.png", ["content"] = Convert.ToBase64String(bytes),
            ["webresourcetype"] = new OptionSetValue(5), ["componentstate"] = new OptionSetValue(1)
        };
        Gs2Navigation.ValidateImages([row], expected, true);
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row], expected, false));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([], expected, true));
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row, row], expected, true));
        row["componentstate"] = new OptionSetValue(3);
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row], expected, true));
        row["componentstate"] = new OptionSetValue(0);
        row["content"] = "AQIE";
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row], expected, true));
        row["content"] = Convert.ToBase64String(bytes);
        row["name"] = "other.png";
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row], expected, true));
        row["name"] = "image.png";
        row.Id = Guid.NewGuid();
        Assert.Throws<InvalidDataException>(() => Gs2Navigation.ValidateImages([row], expected, true));
        row.Id = id;
        Gs2Navigation.ValidateImages([row], expected, false);
    }

    /// <summary>第一位寫入者仍在時拒絕第二次占用，離開作用域後可重新取得，不得在暫存目錄留下鎖或占用中的檔案。</summary>
    [Fact]
    public void CollaborationLock_RejectsConcurrentOwnerAndDrains()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            using (Gs2Navigation.Reserve(temp.FullName))
            {
                Assert.ThrowsAny<IOException>(() => { using var other = Gs2Navigation.Reserve(temp.FullName); });
            }
            using (Gs2Navigation.Reserve(temp.FullName)) { }
            Assert.Empty(temp.EnumerateFileSystemInfos());
        }
        finally { temp.Delete(); }
    }
}
