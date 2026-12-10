/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G3-0 測試教會種子清冊的嚴格解析及替代鍵投影。
 * 測試範圍：讀取版控服務角色、互斥群組與假別 JSON，確認每筆資料的正式識別、教會隔離、
 * 數量及跨清冊關聯完整，並驗證最小人數與版本化暫定規則的欄位投影。
 * 故障注入與斷言：在單次暫存根複製清冊後，注入重複職分代碼或移除假別教會確認閘門，
 * 斷言解析器在產生候選前拒絕整份資料；正向案例精確核對 61／5／20／9 筆及替代鍵關聯。
 * 生命週期與隔離：只使用本機固定清冊與單次記憶體 Entity，沒有網路、D365、SQL、背景工作或共享狀態；
 * 每個案例獨占建立暫存目錄，並在 finally 遞迴刪除，不保留跨案例資料。
 * 驗證限制：此合成資料測試不代表測試教會已載入種子，也不證明正式 Alternate Key 已 Active。
 */
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Seed;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證 G3-0 種子清冊轉為具教會隔離替代鍵的候選資料列。</summary>
public sealed class Gs2SeedCommandTests
{
    /// <summary>固定清冊解析為 61 服事、5 互斥群組、20 關聯及 9 暫定假別列。</summary>
    [Fact]
    public void PrepareRows_ProjectsCompleteScopedSeedSet()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var tenant = Guid.NewGuid();
        var rows = Gs2SeedCommand.PrepareRows(root, tenant);

        Assert.Equal(95, rows.Count);
        Assert.Equal(61, rows.Count(row => row.LogicalName == "new_servicerole"));
        Assert.Equal(5, rows.Count(row => row.LogicalName == "new_conflictgroup"));
        Assert.Equal(20, rows.Count(row => row.LogicalName == "new_conflictmember"));
        Assert.Equal(9, rows.Count(row => row.LogicalName == "new_leavetype"));
        Assert.All(rows.Where(row => row.LogicalName is "new_servicerole" or "new_conflictgroup" or "new_leavetype"),
            row => Assert.Equal(tenant, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id));
        var serviceRole = rows.Single(row => row.LogicalName == "new_servicerole" && row.GetAttributeValue<string>("new_code") == "worship-chair");
        Assert.Equal(1, serviceRole.GetAttributeValue<int>("new_requiredcount"));
        var leaveType = rows.Single(row => row.LogicalName == "new_leavetype" && row.GetAttributeValue<string>("new_code") == "annual-leave");
        Assert.Equal(2, leaveType.GetAttributeValue<int>("new_version"));
        Assert.Contains("\"status\":\"provisional\"", leaveType.GetAttributeValue<string>("new_rules"), StringComparison.Ordinal);
        Assert.True(leaveType.GetAttributeValue<string>("new_rules")!.Length <= 2000);
        Assert.All(rows.Where(row => row.LogicalName == "new_conflictmember"), row =>
        {
            Assert.Equal(tenant, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
            Assert.NotEmpty(row.GetAttributeValue<EntityReference>("new_conflictgroupid")?.KeyAttributes ?? []);
            Assert.NotEmpty(row.GetAttributeValue<EntityReference>("new_serviceroleid")?.KeyAttributes ?? []);
        });
        Assert.All(rows, row => Assert.NotEmpty(row.KeyAttributes));
    }

    /// <summary>清冊必須是封閉集合，重複服事代碼或不存在的互斥成員均不得產生部分候選。</summary>
    [Fact]
    public void PrepareRows_RejectsDuplicateOrDanglingSeedIdentity()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var folder = Directory.CreateTempSubdirectory("gs2-seed-invalid-");
        try
        {
            CopySources(root, folder.FullName);
            var roles = Path.Combine(folder.FullName, "d365", "seed", "goodshepherd", "service-roles-61.json");
            var text = File.ReadAllText(roles);
            var duplicate = text.Replace("\"code\":\"speaker\"", "\"code\":\"worship-chair\"", StringComparison.Ordinal);
            File.WriteAllText(roles, duplicate);

            Assert.Throws<InvalidDataException>(() => Gs2SeedCommand.PrepareRows(folder.FullName, Guid.NewGuid()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>假別規則缺少暫定及教會確認閘門時，必須在產生任何候選前整批拒絕。</summary>
    [Fact]
    public void PrepareRows_RejectsLeaveRuleWithoutConfirmationGate()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var folder = Directory.CreateTempSubdirectory("gs2-seed-leave-invalid-");
        try
        {
            CopySources(root, folder.FullName);
            var path = Path.Combine(folder.FullName, "d365", "seed", "goodshepherd", "leave-types.json");
            var text = File.ReadAllText(path);
            var invalid = text.Replace("\"churchConfirmationRequired\": true", "\"churchConfirmationRequired\": false", StringComparison.Ordinal);
            Assert.NotEqual(text, invalid);
            File.WriteAllText(path, invalid);

            Assert.Throws<InvalidDataException>(() => Gs2SeedCommand.PrepareRows(folder.FullName, Guid.NewGuid()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>只複製三份固定版控 JSON 到此測試唯一擁有的暫存根。</summary>
    private static void CopySources(string repositoryRoot, string temporaryRoot)
    {
        var source = Path.Combine(repositoryRoot, "d365", "seed", "goodshepherd");
        var destination = Directory.CreateDirectory(Path.Combine(temporaryRoot, "d365", "seed", "goodshepherd"));
        foreach (var name in new[] { "service-roles-61.json", "conflict-groups-5.json", "leave-types.json" })
            File.Copy(Path.Combine(source, name), Path.Combine(destination.FullName, name));
    }
}
