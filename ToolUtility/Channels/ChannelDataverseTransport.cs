/*
檔案整體說明
目的與定位：供 F3 Channel 目錄與已提交診斷接收器借用同一組最小 SDK 操作。支援取消型 Async2 與 OnPremises IFD 的可中斷傳輸。
主要功能與流程：判斷既有獨占租約內的 SDK 型別，將 Execute、RetrieveMultiple、Retrieve 交給受支援的傳輸；未知服務與 AD 不進行組織查詢。上層每次先以 WhoAmI 驗組織，才能讀寫產品資料。
使用邊界與維護：每個 wrapper 只由當次已取得的租約使用，沒有連線工廠、快取、憑證或自有背景工作。取消及未知傳輸狀態由上層淘汰租約；IFD Task 等 WCF 請求真正完成及取消註冊釋放後才返回。wrapper 不得 Dispose 借用的 SDK。
驗證方式：以既有 Async2 合成測試保留欄位、版本與例外契約；F3 另驗型別真實的 IFD 替身、取消排空、正常歸還，以及測試環境的組織身分與驗簽。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;

namespace ToolUtilityNameSpace.Channels;

/// <summary>將狹窄的 F3 SDK 操作轉送給已借用的服務，不擴張為通用 Async2 或延長租約。</summary>
internal sealed class ChannelDataverseTransport(IOrganizationService service)
{
    /// <summary>傳送一個組織 SDK 訊息，取消時等待傳輸排空，由上層保持命令及租約所有權。</summary>
    internal Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken token) => service switch
    {
        IOrganizationServiceAsync2 sdk => sdk.ExecuteAsync(request, token),
        OnPremiseClient ifd => ifd.RunInterruptibleFederatedAsync(client => client.Execute(request), token),
        _ => throw Unsupported()
    };

    /// <summary>讀取一次已由呼叫端限制的查詢頁，不緩存 SDK 或跨請求重用結果。</summary>
    internal Task<EntityCollection> RetrieveMultipleAsync(QueryBase query, CancellationToken token) => service switch
    {
        IOrganizationServiceAsync2 sdk => sdk.RetrieveMultipleAsync(query, token),
        OnPremiseClient ifd => ifd.RunInterruptibleFederatedAsync(client => client.RetrieveMultiple(query), token),
        _ => throw Unsupported()
    };

    /// <summary>依正式主鍵與指定欄位讀回一筆，呼叫端仍須檢查組織、欄位與版本。</summary>
    internal Task<Entity> RetrieveAsync(string entity, Guid id, ColumnSet columns, CancellationToken token) => service switch
    {
        IOrganizationServiceAsync2 sdk => sdk.RetrieveAsync(entity, id, columns, token),
        OnPremiseClient ifd => ifd.RunInterruptibleFederatedAsync(client => client.Retrieve(entity, id, columns), token),
        _ => throw Unsupported()
    };

    /// <summary>固定錯誤避免在故障路徑揭露實際服務、端點或租約內容。</summary>
    private static InvalidOperationException Unsupported() => new("F3 requires cancellation-aware Dataverse transport.");
}
