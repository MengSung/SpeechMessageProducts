/*
檔案整體說明
目的與定位：G2-1 經文種子寫入的固定測試組織入口，將呼叫端持有的種子串流交給匯入器。
主要功能與流程：建構時要求固定 GoodShepherd2 產品與 goodshepherd20 組織；每次明確呼叫時，
借用既有 Dataverse manager 的短期租約，於執行前驗證實際 WhoAmI，再執行有界、冪等及逐列讀回的匯入。
本服務不在 Host 啟動時自動寫入，也不建立或發布 D365 結構。
使用邊界與維護：manager 及租約由 Host 擁有；傳入 Stream 由呼叫端持有且本類不關閉。
固定組織、輸入欄位、唯一鍵及部分建立後重跑由匯入器驗證。呼叫取消會在同步 SDK 返回後觀察，
故障交既有 Host 診斷，租約由共用 lease helper fault／Dispose。合成 SDK 測試不連接 D365 或 LINE。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;

/// <summary>只允許明確操作在 goodshepherd20 執行版本控管的經文種子匯入。</summary>
internal sealed class D365VerseSeedImportOperation
{
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>Host 建構時即驗固定產品及測試組織，不保留任何使用者或租約資料。</summary>
    internal D365VerseSeedImportOperation(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("經文種子匯入僅允許固定 GoodShepherd2 測試組織。");
    }

    /// <summary>借用一個固定組織租約完整匯入並讀回，租約在同步 SDK 全部返回後釋放。</summary>
    /// <param name="seedStream">呼叫端持有的固定 CUVt JSON 串流，本方法不關閉。</param>
    /// <param name="cancellationToken">沿用呼叫端取消訊號；同步 SDK 返回後再停止後續作業。</param>
    /// <returns>建立及原已存在相符的筆數摘要。</returns>
    internal VerseSeedImportResult Import(Stream seedStream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seedStream);
        cancellationToken.ThrowIfCancellationRequested();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => VerseSeedImporter.Import(service, seedStream), cancellationToken);
    }
}
