/*
檔案整體說明
目的與定位：供本人資料及教會公告共用正式小組的 Dataverse 歸屬查證。
主要功能與流程：從當次已驗會友的小組 Lookup 讀取啟用的名單及牧養節點，逐欄確認節點屬於已驗證的教會。
歸屬、狀態或型別未能證實時回空；資料服務故障沿原路徑傳回。輸出只有經驗證的小組主鍵。
使用邊界與維護：呼叫端先核對組織與會友，並持有單次 SDK 租約。同步查詢返回後檢查取消，
既不保留 SDK、查詢結果或跨請求快取，也不擁有背景工作；由呼叫端在發布結果前歸還租約。
本人資料與公告的合成測試分別核對有效小組、跨教會與停用條件，實機讀回需另驗。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>驗證同教會的正式小組歸屬，供已在當次租約核對會友的呼叫端使用。</summary>
internal static class D365PastoralGroupAuthority
{
    /// <summary>只以原會友的正式小組 Lookup 授權指定小組，啟用名單及節點歸屬缺一時不加資格。</summary>
    internal static Guid? ReadGroup(IOrganizationService service, EntityReference? reference, Guid church, CancellationToken ct)
    {
        if (reference is not { LogicalName: "list", Id: var groupId } || groupId == Guid.Empty)
            return null;

        var group = service.Retrieve("list", groupId, new ColumnSet("statecode", "new_pastoralnodeid"));
        ct.ThrowIfCancellationRequested();
        if (group is not { LogicalName: "list" } || group.Id != groupId ||
            group.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            group.GetAttributeValue<EntityReference>("new_pastoralnodeid") is not { LogicalName: "new_pastoralnode", Id: var nodeId } ||
            nodeId == Guid.Empty)
            return null;

        var node = service.Retrieve("new_pastoralnode", nodeId, new ColumnSet("statecode", "new_isactive", "new_tenantid"));
        ct.ThrowIfCancellationRequested();
        return node is { LogicalName: "new_pastoralnode" } && node.Id == nodeId &&
            node.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
            node.GetAttributeValue<OptionSetValue>("new_isactive") is { Value: 100000001 } &&
            node.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var owner } &&
            owner == church ? groupId : null;
    }
}
