/*
檔案整體說明
目的與定位：建立 F7 c123 測試租戶的 Logo 條件更新及 F5 發送紀錄條件清理。只構成請求，資料庫呼叫另由實機協調者負責。
主要功能與流程：候選組裝前，對照本輪 manifest、固定測試租戶旗標、URL、產品及發送關聯值。每個請求都使用讀回的正式版本，成功後由呼叫端用新租約驗證。
使用邊界與維護：外層先持環境鎖並驗證固定測試組織。輸入只借用本輪 Entity，回傳標準 SDK 請求；此檔不保存 Entity、SDK、連線、會友資料或背景工作。故障僅使用固定分類，不回顯租戶資料。合成驗證不能替代實機。
*/
using System;
using System.Globalization;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Assets;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保證只有屬於本輪 c123 的 Logo 更新與發送紀錄清理能形成 SDK 請求。</summary>
internal static class F7LogoLiveRows
{
    /// <summary>核對帳戶及 Logo 結果，原 Logo 只能為空，使用CAS寫入本輪確定的單一 URL。</summary>
    internal static UpdateRequest CreateLogoUpdate(Entity account, Guid tenant, PublicAsset asset)
    {
        RequireAccount(account, tenant);
        _ = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
        if (!string.IsNullOrEmpty(account.GetAttributeValue<string>("new_logourl"))) throw Rejected();
        return new UpdateRequest
        {
            Target = new Entity("account", tenant)
            {
                RowVersion = RequireVersion(account),
                ["new_logourl"] = asset.Url.AbsoluteUri
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>再次核對 c123 主鍵、狀態及剛確認的 Logo URL，不能依賴上一次本機候選。</summary>
    internal static void RequirePublishedAccount(Entity account, Guid tenant, PublicAsset asset)
    {
        RequireAccount(account, tenant);
        _ = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
        if (account.GetAttributeValue<string>("new_logourl") != asset.Url.AbsoluteUri) throw Rejected();
    }

    /// <summary>只清除本輪已讀回的 Logo，使用新的版本條件避免覆蓋其他流程後續寫入。</summary>
    internal static UpdateRequest CreateLogoClear(Entity account, Guid tenant, PublicAsset asset)
    {
        RequireAccount(account, tenant);
        _ = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
        if (account.GetAttributeValue<string>("new_logourl") != asset.Url.AbsoluteUri) throw Rejected();
        return new UpdateRequest
        {
            Target = new Entity("account", tenant)
            {
                RowVersion = RequireVersion(account),
                ["new_logourl"] = null
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>只允許本輪已確認接受或明確拒絕的 F5 批次。正式紀錄及關聯值相符時才產生條件刪除。</summary>
    internal static DeleteRequest CreateSendDelete(Entity row, Guid record, Guid tenant, Guid run,
        SendRecordOutcome expected = SendRecordOutcome.Accepted)
    {
        if (tenant == Guid.Empty || run == Guid.Empty || expected is not (SendRecordOutcome.Accepted or SendRecordOutcome.Rejected))
            throw Rejected();
        RequireIdentity(row, "new_sendrecord", record);
        if (row.GetAttributeValue<EntityReference>("new_tenant") is not { LogicalName: "account" } actual || actual.Id != tenant ||
            row.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            row.GetAttributeValue<string>("new_channelkey") != "2012804957" ||
            row.GetAttributeValue<string>("new_correlationid") != "f7-live-" + run.ToString("N") ||
            row.GetAttributeValue<OptionSetValue>("new_result")?.Value != (int)expected ||
            row.GetAttributeValue<int?>("new_recipientcount") != 1 || row.GetAttributeValue<int?>("new_messagecount") != 1)
            throw Rejected();
        return new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = RequireVersion(row) },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>核對 c123 代碼、活動狀態及兩個明確旗標，GUID須與本輪F12正式manifest相同。</summary>
    private static void RequireAccount(Entity row, Guid id)
    {
        RequireIdentity(row, "account", id);
        if (row.GetAttributeValue<string>("new_tenantcode") != "c123" ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001) throw Rejected();
    }

    /// <summary>必須同時有正式實體類型、服務回傳ID及權威欄位主鍵。</summary>
    private static void RequireIdentity(Entity? row, string type, Guid id)
    {
        if (id == Guid.Empty || row is null || row.Id != id || row.LogicalName != type ||
            row.GetAttributeValue<Guid>(type + "id") != id) throw Rejected();
    }

    /// <summary>只接受正整數版本，拒絕缺欄、負值、溢位與候選字串加工。</summary>
    private static string RequireVersion(Entity row)
    {
        string? version = row.RowVersion;
        if (version is not { Length: >= 1 and <= 20 } || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value) || value == 0)
            throw Rejected();
        return version;
    }

    /// <summary>固定安全分類，不回顯SDK物件、原始範圍或資料。</summary>
    private static InvalidDataException Rejected() => new("F7 live record ownership is not proved.");
}
