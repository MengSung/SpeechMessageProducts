/*
檔案整體說明
目的與定位：組合 M1 甲、乙測試教會的單欄 Logo 發布及清除要求，供驗收程序使用。
主要功能與流程：從已確認的 F12 清冊取得核定組織及正式租戶鍵，驗證服務端讀回的代碼、啟用與測試旗標、目前 Logo 值及資料版本，再用 F7 檢查核定站台的圖片網址與摘要。清除只接受本輪已發布的同一值；CAS 防止覆寫讀回後的變更。
使用邊界與維護：本檔不執行 SDK 或 HTTP、不擁有連線、無快取或背景作業。呼叫者須先持 M1 鎖且核對測試組織；合成測試驗證跨租戶、錯圖片、缺版本與非測試旗標都拒絕。公開讀回和清理由外層另外完成。
*/
using System;
using System.Globalization;
using System.IO;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>僅產生由同輪正式清冊、伺服器資料與核定 Logo 同時支持的 M1 資料列要求。</summary>
internal static class M1ShepherdLogoRows
{
    /// <summary>現有欄值必須為空；要求只改 Logo 欄並帶入觀察到的正式版本。</summary>
    internal static UpdateRequest Publish(TestTenantManifest manifest, Entity row, PublicAsset asset)
    {
        var version = RequireScope(manifest, row, asset);
        if (!string.IsNullOrEmpty(row.GetAttributeValue<string>("new_logourl"))) throw Rejected();
        return Update(manifest.TenantId, version, asset.Url.AbsoluteUri);
    }

    /// <summary>發布後由外層以獨立租約讀回；同一正式列及完整 URL 相符才承認該 Logo。</summary>
    internal static void RequirePublished(TestTenantManifest manifest, Entity row, PublicAsset asset)
    {
        _ = RequireScope(manifest, row, asset);
        if (row.GetAttributeValue<string>("new_logourl") != asset.Url.AbsoluteUri) throw Rejected();
    }

    /// <summary>僅清除這輪發布的值，已有其他更新時由比對或 SDK 版本檢查拒絕。</summary>
    internal static UpdateRequest Clear(TestTenantManifest manifest, Entity row, PublicAsset asset)
    {
        var version = RequireScope(manifest, row, asset);
        if (row.GetAttributeValue<string>("new_logourl") != asset.Url.AbsoluteUri) throw Rejected();
        return Update(manifest.TenantId, version, null);
    }

    /// <summary>同一正式測試列仍在，且欄值確實為空；不能以其他租戶的空值取代清除讀回。</summary>
    internal static void RequireCleared(TestTenantManifest manifest, Entity row, PublicAsset asset)
    {
        _ = RequireScope(manifest, row, asset);
        if (!string.IsNullOrEmpty(row.GetAttributeValue<string>("new_logourl"))) throw Rejected();
    }

    /// <summary>正式列鍵須與清冊完全相同，版本須為非零規範化整數；不從本地圖片推導租戶身分。</summary>
    private static string RequireScope(TestTenantManifest manifest, Entity row, PublicAsset asset)
    {
        if (manifest is not { Organization: "goodshepherd20", Product: "GoodShepherd2", Code: "c001" or "c002",
            CreationOutcome: TestTenantCreationOutcome.Confirmed } || manifest.TenantId == Guid.Empty ||
            row is not { LogicalName: "account" } || row.Id != manifest.TenantId ||
            row.GetAttributeValue<Guid>("accountid") != manifest.TenantId ||
            row.GetAttributeValue<string>("new_tenantcode") != manifest.Code ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            row.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
            throw Rejected();

        _ = F7PublicLogoProbe.RequirePublishedPath(asset, manifest.TenantId);
        return version;
    }

    /// <summary>只轉移正式 ID、版本和已驗證的公開 URL 或空值；不把完整讀回 Entity 交給寫入。</summary>
    private static UpdateRequest Update(Guid tenant, string version, string? url) => new()
    {
        Target = new Entity("account", tenant) { RowVersion = version, ["new_logourl"] = url },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
    };

    /// <summary>錯誤只提供穩定分類，不輸出其他租戶資料或 SDK 回應。</summary>
    private static InvalidDataException Rejected() => new("M1 Shepherd logo row ownership is not proved.");
}
