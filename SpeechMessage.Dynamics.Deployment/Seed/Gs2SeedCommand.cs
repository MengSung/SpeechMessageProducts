/*
 * 檔案整體說明
 *
 * 目的與定位：G3-0 測試教會種子命令的離線入場驗證。只接受由部署工具
 * 已核對組織後取得的伺服器 account 純值，並委派既有 F12 測試代碼契約。
 * 主要功能與流程：比對組織、正式 account ID、產品、狀態及兩個核定旗標，再查詢
 * 固定版控位置的種子清冊能否進入驗證。欠缺 021 法定假別逐列清冊時擋住整批。
 * 信任邊界與生命週期：不持有 SDK client 或租約，沒有業務讀寫、背景工作、Session
 * 或跨租戶狀態。輸入 Entity 不保存，也不能使用客戶端組出的測試旗標代替已讀回資料。
 * 驗證：以合成同教會與其他組織、錯誤正式身分、停用及非測試旗標案例確認拒絕先於檔案讀取。
 */
using System;
using System.IO;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Seed;

/// <summary>測試教會種子的第一道純值守門，完整資料及發行授權齊備後才可接正式寫入。</summary>
internal static class Gs2SeedCommand
{
    /// <summary>
    /// 由已獨立核對服務端組織 GUID 的呼叫端傳入正式帳戶純值。
    /// 任何未知、缺失或不一致一律拒絕，沒有快取、查詢或授權替代來源。
    /// </summary>
    internal static void RequireTestChurch(string organization, Guid organizationId, Guid tenantId, Entity account)
    {
        if (organization != "goodshepherd20" || organizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            tenantId == Guid.Empty || account is not { LogicalName: "account" } || account.Id != tenantId ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            !TestTenantService.IsAllowedCode("GoodShepherd2", account.GetAttributeValue<string>("new_tenantcode")) ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001)
            throw new InvalidDataException("The G3 seed target is not the verified test church.");
    }

    /// <summary>
    /// 整批種子候選必須有固定三份權威清冊，先拒絕越界目標，再確認固定路徑。
    /// 檔名出現只允許後續進行清單驗證，任何條件都不代表已有寫入權或種子可以被套用。
    /// </summary>
    internal static void RequireSeedSources(string repositoryRoot, string organization, Guid organizationId, Guid tenantId, Entity account)
    {
        RequireTestChurch(organization, organizationId, tenantId, account);
        var directory = Path.Combine(repositoryRoot, "d365", "seed", "goodshepherd");
        string[] files = ["service-roles-61.json", "conflict-groups-5.json", "leave-types.json"];
        foreach (var file in files)
        {
            var path = Path.Combine(directory, file);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 1_048_576 })
                throw new InvalidDataException("The G3 authoritative seed file is unavailable: " + file);
        }
    }
}
