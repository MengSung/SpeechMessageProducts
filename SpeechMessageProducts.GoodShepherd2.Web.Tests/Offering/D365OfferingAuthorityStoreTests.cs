/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G2-6 Dataverse 奉獻權威候選的已發布 metadata、付款原單隔離及 lease 生命週期契約。
 * 測試僅使用合成 IOrganizationService，不連線 goodshepherd20、LINE 或銀行，也不把合成回執當作實機讀回。
 *
 * 主要流程：以 WhoAmI 合成回覆固定測試組織，注入缺少 CR-A-010 暫定意圖表及 Active key 的 metadata，
 * 再呼叫付款原單建立或 callback lookup；嚴格 SDK mock 會讓任何未預期的資料查詢或寫入立即失敗。
 *
 * 使用邊界與維護：新結構未發布或 metadata 不符時，資料列讀寫必須在同一短期 lease 內 fail closed；
 * 教會、Contact、商戶訂單號與結果都不能跨請求保存。合成服務只由測試 owner 持有，測試結束即驗證 lease Dispose。
 *
 * 故障注入與決定性斷言：注入缺表／缺 Active key，要求操作拒絕、沒有 ExecuteTransaction 或 CreateRequest，
 * 且 lease 僅釋放一次。通過只能證明 gate 的離線行為，不代表欄位已發布或 F8、付款及同交易已實機驗證。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>以合成 metadata 缺口證明奉獻付款資料端在資料存取前 fail closed。</summary>
public sealed class D365OfferingAuthorityStoreTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid ChurchId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ContactId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid CategoryId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    /// <summary>意圖旁表未發布或沒有 Active 唯一鍵時，不能先查寫資料列或發出建單交易。</summary>
    [Fact]
    public async Task PrepareCard_UnpublishedIntentSchema_FailsBeforeDataAccessAndReleasesLease()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var missingSchema = new EntityMetadata { LogicalName = "new_gs2offeringintent" };
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2offeringintent" =>
                    ReadMetadata(missingSchema),
                _ => throw new InvalidOperationException("Unexpected SDK request before the metadata gate.")
            });

        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);
        var candidate = new OfferingCardOrder(Guid.NewGuid(), ChurchId, ContactId, CategoryId, 1m, null,
            "JesusTest", "GS2O" + Guid.NewGuid().ToString("N"), OfferingCardState.Prepared, string.Empty);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.PrepareCardAsync(candidate, CancellationToken.None));

        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(ExecuteTransactionRequest) || request.GetType() == typeof(CreateRequest))), Times.Never);
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
    }

    /// <summary>匿名 callback 的原商戶鍵 lookup 遇到未發布 CR-A-010 時，metadata gate 後不得讀取或寫入意圖列。</summary>
    [Fact]
    public async Task CallbackLookup_UnpublishedIntentSchema_FailsBeforeRowAccessAndReleasesLease()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2offeringintent" =>
                    ReadMetadata(new EntityMetadata { LogicalName = "new_gs2offeringintent" }),
                _ => throw new InvalidOperationException("Unexpected SDK request before the metadata gate.")
            });

        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);
        var orderNumber = "GS2O" + Guid.NewGuid().ToString("N");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.FindCallbackOrderAsync("JesusTest", orderNumber, CancellationToken.None));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(ExecuteTransactionRequest) || request.GetType() == typeof(CreateRequest))), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
    }

    /// <summary>回傳固定測試組織身分，使測試不依賴目前工作站或 User Secrets。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = OrganizationId,
            ["UserId"] = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ["BusinessUnitId"] = Guid.Parse("22222222-2222-4222-8222-222222222222")
        }
    };

    /// <summary>建構 SDK RetrieveEntityResponse，與線上資料及部署工具完全隔離。</summary>
    private static RetrieveEntityResponse ReadMetadata(EntityMetadata metadata)
    {
        var response = new RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    /// <summary>租約 owner 由測試持有，故障後只標記一次並確定歸還，不關閉外借 SDK。</summary>
    private static Mock<IClientLease> Lease(IOrganizationService sdk)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        return lease;
    }
}
