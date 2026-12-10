/*
檔案整體說明

目的與定位：提供 G1-6 `IPastoralTreeReader` 的 Dataverse 資料端，讓已完成身分、用途及教會授權的呼叫端
讀取固定 goodshepherd20 部署內單一測試教會的牧養樹快照。

主要功能與流程：建構時固定產品與組織。每次讀取重新核對呼叫範圍、WhoAmI、教會啟用狀態、產品與測試旗標，
再重用 `D365PastoralTreeStore` 的世代核對、完整單頁讀取及正式節點 ID／父鏈驗證。只有整份資料通過檢查後才回傳 Core
不可變快照；相同名稱但不同資料庫 ID 的節點全部保留，部分頁、錯誤教會及無效拓撲均不發布。

使用邊界與維護：`IPastoralTreeReader` 呼叫者須先完成當次授權，本類別不以來自請求的教會 ID 代替權限檢查。
產品與組織僅由可信 Host 組態提供，且組織必須是核定的 goodshepherd20。讀取使用一次短期 SDK lease，
同步 SDK 返回後才釋放；不保存 Entity、連線、身分、快取或跨請求狀態，故教會資料不會跨租戶重用。

失敗處理與驗證：錯誤組織、停用或非測試教會、SDK 故障、取消、分頁未完整及牧養樹拓撲矛盾均中止整次讀取；
已借入的 lease 由共用租約 owner 在失敗時標記 fault 並確定歸還。合成 SDK 測試驗證範圍、同名 ID、完整快照及資源釋放，
其結果不代表 goodshepherd20 的欄鍵或實機資料已讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>從固定 goodshepherd20 測試部署讀取已授權教會的完整牧養樹純值快照。</summary>
internal sealed class D365PastoralTreeReader : IPastoralTreeReader
{
    private const int Yes = 100000001;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>建立只對核定 GoodShepherd2 測試組織服務的讀取器。</summary>
    /// <exception cref="InvalidOperationException">部署產品或組織不是核定測試範圍。</exception>
    internal D365PastoralTreeReader(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(deployment);
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("牧養樹讀取器必須固定於核定 goodshepherd20 測試組織。");
        this.manager = manager;
        this.deployment = deployment;
    }

    /// <summary>讀取經呼叫端授權的單一測試教會完整樹，只有全量驗證成功才發布快照。</summary>
    /// <param name="organizationId">呼叫端已驗證的組織識別，必須等於 Host 固定組織。</param>
    /// <param name="churchId">呼叫端已授權的正式教會識別。</param>
    /// <param name="cancellationToken">本次操作的呼叫端取消訊號。</param>
    /// <returns>完整牧養樹快照；教會有效但沒有節點時回傳空樹。</returns>
    public Task<PastoralTreeSnapshot?> ReadAsync(Guid organizationId, Guid churchId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (organizationId != deployment.OrganizationId || churchId == Guid.Empty)
            throw new ArgumentException("牧養樹讀取範圍與固定部署不符。", nameof(organizationId));

        var snapshot = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var church = service.Retrieve("account", churchId,
                new ColumnSet("statecode", "new_istenant", "new_istesttenant", "new_product"));
            cancellationToken.ThrowIfCancellationRequested();
            if (church is not { LogicalName: "account" } || church.Id != churchId ||
                church.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                church.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
                church.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
                church.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name)
                throw new InvalidOperationException("牧養樹教會不屬於啟用中的 GoodShepherd2 測試範圍。");

            return D365PastoralTreeStore.ReadSnapshot(service, organizationId, churchId, cancellationToken).Tree;
        }, cancellationToken);
        return Task.FromResult<PastoralTreeSnapshot?>(snapshot);
    }
}
