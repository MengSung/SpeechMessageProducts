/*
檔案整體說明
目的與定位：核對 G1-4 發布模板與規劃書 11.2 的實際資料形狀，保護所有角色與動作與對應來源的完整性。
主要功能與流程：載入已核對的原始 PNG 和熱區清冊，驗證每角色唯一、M0 與 S-M 沒有管理動作，
以及各行政版的管理中心熱區。另給一份錯誤清冊去驗證重疊熱區不會部分發布。
使用邊界與維護：每案借用唯讀版本化資產，暫存只使用單案記憶體串流並確定關閉；不進行 LINE、
D365 或手機驗收。真正圖面字樣和輸出影像由合成測試另驗證。
*/
using System.Text.Json.Nodes;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>驗證熱區目錄的角色分離、靜態來源追溯與整組拒絕語意。</summary>
public sealed class MenuTemplateCatalogTests
{
    private static readonly string[] DefaultPaths = ["/join", "/about-goodshepherd", "/faq", "/support"];
    private static readonly string[] SuspendedMemberPaths = ["/suspended", "/about/contact", "/faq"];
    /// <summary>載入真實目錄並驗證來源雜湊、11.2 角色、共用宮格權限分離與管理中心路徑。</summary>
    [Fact]
    public void Catalog_ApprovedSourcesAndActions_AreCompleteAndSeparated()
    {
        var folder = LocateDirectory();
        var catalog = MenuTemplateCatalog.Load(folder);
        Assert.Equal(12, catalog.Count);
        Assert.Equal(DefaultPaths,
            catalog[MenuRole.ChannelDefault].Areas.Select(area => area.Target));
        Assert.Equal(SuspendedMemberPaths,
            catalog[MenuRole.ServiceSuspendedMember].Areas.Select(area => area.Target));
        Assert.All(catalog[MenuRole.ServiceSuspendedMember].Areas, area => Assert.Equal("churchLiff", area.Action));
        Assert.Contains(catalog[MenuRole.ServiceSuspendedAdministrator].Areas,
            area => area.Action == "applyLiff" && area.Target == "/admin/card");
        foreach (var role in new[] { MenuRole.StaffAdministration, MenuRole.GroupLeaderAdministration,
                     MenuRole.TrialStaffAdministration, MenuRole.TrialGroupLeaderAdministration })
            Assert.Contains(catalog[role].Areas, area => area.Label == "管理中心" && area.Target == "/admin");
    }

    /// <summary>正確清冊插入重疊熱區後須整份拒絕，無法取得其中其他看來合法的角色。</summary>
    [Fact]
    public void Catalog_OverlappingAreas_RefusesEntireSnapshot()
    {
        var folder = LocateDirectory();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "templates.json")));
        var areas = manifest!["templates"]![0]!["areas"]!.AsArray();
        areas[1]!["bounds"] = areas[0]!["bounds"]!.DeepClone();
        using var invalid = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        Assert.Throws<InvalidDataException>(() => MenuTemplateCatalog.Load(folder, invalid));
    }

    private static string LocateDirectory()
    {
        var deployed = Path.Combine(AppContext.BaseDirectory, "Menus", "Templates");
        if (Directory.Exists(deployed)) return deployed;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "Menus", "Templates");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("The approved template folder was not found.");
    }
}
