/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G2-6 Dataverse 奉獻權威候選的已發布 metadata、付款原單隔離及 lease 生命週期契約。
 * 測試僅使用合成 IOrganizationService，不連線 goodshepherd20、LINE 或銀行，也不把合成回執當作實機讀回。
 *
 * 主要流程：以 WhoAmI 合成回覆固定測試組織，分別提供缺 CR-A-010 欄位／Active key／Lookup 雙端關聯的 metadata，
 * 以及完整候選 metadata／教會／Contact／類別／意圖列，驗證付款意圖建立、原單入帳、未知交易恢復、代登與年度收據。
 * 代登草稿測試也固定 Published Alternate Key 的 operation／tenant 欄序，並以錯序故障注入證明 gate 在資料讀取前拒絕漂移。
 * 嚴格 SDK mock 會檢查 Alternate Key、ExecuteTransaction、RowVersion、資源所有權與教會隔離查詢形狀。
 *
 * 使用邊界與維護：新結構未發布或 metadata 不符時，資料列讀寫必須在同一短期 lease 內 fail closed；
 * 教會、Contact、商戶訂單號與結果都不能跨請求保存。合成服務只由測試 owner 持有，測試結束即驗證 lease Dispose。
 *
 * 故障注入與決定性斷言：注入缺表／欄位／Active key／子端或目標端關聯投影，要求操作拒絕且不建立或讀取業務資料列；完整合成結構下，
 * 驗證固定原單鍵、同教會 Lookup、代登與 F8 同交易、撤權回滾、收據拒絕重複或跨教會。每案核對 lease 歸還。
 * 通過只能證明合成 SDK 流程，不代表欄位已發布或 F8、付款、收費交易及 LiveGS2 已實機驗證。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using System.ServiceModel;
using System.Security.Cryptography;
using System.Text;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>以合成 metadata 缺口證明奉獻付款資料端在資料存取前 fail closed。</summary>
public sealed class D365OfferingAuthorityStoreTests
{
    private const string IntentTableName = "new_gs2offeringintent";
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
        var draftId = Guid.NewGuid();
        var candidate = new OfferingCardOrder(draftId, ChurchId, ContactId, CategoryId, 1m, null,
            "JesusTest", "GS2O" + draftId.ToString("N"), OfferingCardState.Prepared, string.Empty);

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

    /// <summary>子端缺少 ManyToOne 投影時，即使 Lookup 欄型正確也不得讀取付款原單。</summary>
    [Fact]
    public async Task CallbackLookup_MissingChildRelationshipProjection_FailsBeforeRowAccess()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == IntentTableName =>
                    ReadMetadata(CreatePublishedIntentMetadata(includeRequiredFields: true, includeRelationships: false)),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                _ => throw new InvalidOperationException("Missing child relationship metadata must stop before row access.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var store = new D365OfferingAuthorityStore(manager.Object, Mock.Of<SpeechMessage.Access.IAccessPolicy>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.FindCallbackOrderAsync("JesusTest", "GS2O" + Guid.NewGuid().ToString("N"), CancellationToken.None));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
    }

    /// <summary>兩把 Active key 存在但 CR-A-010 欄位不完整時，禁止繼續教會讀取或意圖交易。</summary>
    [Fact]
    public async Task PrepareCard_ActiveKeysWithoutRequiredFields_FailsBeforeRowAccess()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2offeringintent" =>
                    ReadMetadata(CreatePublishedIntentMetadata(includeRequiredFields: false)),
                _ => throw new InvalidOperationException("A missing required field must stop before row access.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);
        var candidate = Candidate();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.PrepareCardAsync(candidate, CancellationToken.None));

        sdk.Verify(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()), Times.Never);
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(ExecuteTransactionRequest) || request.GetType() == typeof(CreateRequest))), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>完整候選結構下以同教會 Lookup 與 Alternate Key 建立唯一 Prepared 意圖並讀回原商戶單。</summary>
    [Fact]
    public async Task PrepareCard_PublishedCandidateSchema_CreatesTransactionAndReadsBackIntent()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var persisted = (Entity?)null;
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                ExecuteTransactionRequest transaction => CommitIntent(transaction, row => persisted = row),
                _ => throw new InvalidOperationException("Unexpected Dataverse request in the synthetic success path.")
            });
        sdk.Setup(service => service.Retrieve("contact", ContactId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("contact", ContactId)
            {
                ["parentcustomerid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("account", ChurchId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("account", ChurchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("new_offeringcategory", CategoryId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("new_offeringcategory", CategoryId)
            {
                ["new_accountid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns(() => persisted is null ? new EntityCollection() : new EntityCollection([persisted]));
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var candidate = Candidate();
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var saved = await store.PrepareCardAsync(candidate, CancellationToken.None);

        Assert.Equal(candidate.DraftId, saved.DraftId);
        Assert.Equal(candidate.OrderNumber, saved.OrderNumber);
        Assert.Equal(candidate.Amount, saved.Amount);
        Assert.Equal(64, Assert.IsType<string>(persisted!.GetAttributeValue<string>("new_businesskey")).Length);
        Assert.Equal(OfferingCardState.Prepared, saved.State);
        sdk.Verify(service => service.Execute(It.Is<ExecuteTransactionRequest>(request =>
            request.Requests.Count == 1 && request.Requests[0].GetType() == typeof(CreateRequest) &&
            ((CreateRequest)request.Requests[0]).Target.Id == candidate.DraftId)), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>交易已提交但回覆遺失時只依同一 business key 讀回原付款訂單，不重送 Create。</summary>
    [Fact]
    public async Task PrepareCard_LostCommitResponse_RecoversOriginalIntentWithoutSecondCreate()
    {
        var persisted = (Entity?)null;
        var candidate = Candidate();
        var sdk = PublishedIntentSdk(new Entity(IntentTableName, candidate.DraftId));
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase _) =>
                persisted is null ? new EntityCollection() : new EntityCollection([persisted]));
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                ExecuteTransactionRequest transaction => CommitThenLoseResponse(transaction, row => persisted = row),
                _ => throw new InvalidOperationException("Unexpected SDK request in the lost-response case.")
            });
        sdk.Setup(service => service.Retrieve("contact", ContactId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("contact", ContactId)
            {
                ["parentcustomerid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("account", ChurchId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("account", ChurchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("new_offeringcategory", CategoryId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("new_offeringcategory", CategoryId)
            {
                ["new_accountid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        var firstLease = Lease(sdk.Object);
        var recoveryLease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(firstLease.Object).Returns(recoveryLease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var saved = await store.PrepareCardAsync(candidate, CancellationToken.None);

        Assert.Equal(candidate.DraftId, saved.DraftId);
        Assert.Equal(candidate.OrderNumber, saved.OrderNumber);
        sdk.Verify(service => service.Execute(It.Is<ExecuteTransactionRequest>(_ => true)), Times.Once);
        firstLease.Verify(value => value.MarkFaulted(), Times.Once);
        firstLease.Verify(value => value.Dispose(), Times.Once);
        recoveryLease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>銀行原商戶鍵唯一定位 Unknown 意圖，回讀完整資料列且不建立奉獻收費。</summary>
    [Fact]
    public async Task CallbackLookup_PublishedIntentSchema_ReadsOriginalOrderByMerchantKey()
    {
        var candidate = Candidate() with { State = OfferingCardState.Unknown, Version = "21" };
        var row = PersistedIntent(candidate, 100000001, "21");
        var sdk = PublishedIntentSdk(row);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase query) =>
            {
                var expression = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(query);
                Assert.Equal("new_gs2offeringintent", expression.EntityName);
                Assert.Equal(2, expression.TopCount);
                Assert.Equal("new_merchantkey", Assert.Single(expression.Criteria.Conditions).AttributeName);
                return new EntityCollection([row]);
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var result = await store.FindCallbackOrderAsync("JesusTest", candidate.OrderNumber, CancellationToken.None);

        Assert.Equal(candidate.DraftId, result!.DraftId);
        Assert.Equal(ChurchId, result.ChurchId);
        Assert.Equal(ContactId, result.ContactId);
        Assert.Equal(OfferingCardState.Unknown, result.State);
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(ExecuteTransactionRequest) || request.GetType() == typeof(CreateRequest))), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>Prepared 原單以 RowVersion CAS 只取得一次銀行送出權，重播不再次更新。</summary>
    [Fact]
    public async Task TryBeginCard_PreparedIntent_UsesRowVersionCompareAndSet()
    {
        var candidate = Candidate();
        var current = PersistedIntent(candidate, 100000000, "31");
        var sdk = PublishedIntentSdk(current);
        sdk.Setup(service => service.Retrieve(IntentTableName, candidate.DraftId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(() => current);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                UpdateRequest update => ApplyDispatchCas(update, value => current = value),
                _ => throw new InvalidOperationException("Unexpected request in the synthetic dispatch CAS path.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var updated = await store.TryBeginCardAsync(candidate with { Version = "31" }, CancellationToken.None);

        Assert.Equal(OfferingCardState.Unknown, updated!.State);
        Assert.Equal("32", updated.Version);
        sdk.Verify(service => service.Execute(It.Is<UpdateRequest>(request =>
            request.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches &&
            request.Target.RowVersion == "31" &&
            request.Target.GetAttributeValue<OptionSetValue>("new_intentstatus")!.Value == 100000001)), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>另一程序先改付款狀態時 CAS 只回未取得送出權，不發出第二筆付款建立交易。</summary>
    [Fact]
    public async Task TryBeginCard_RowVersionConflict_ReturnsNoDispatchClaim()
    {
        var candidate = Candidate();
        var current = PersistedIntent(candidate, 100000000, "41");
        var sdk = PublishedIntentSdk(current);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                UpdateRequest => throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) }),
                _ => throw new InvalidOperationException("Unexpected SDK request in the CAS-conflict case.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var updated = await store.TryBeginCardAsync(candidate with { Version = "41" }, CancellationToken.None);

        Assert.Null(updated);
        sdk.Verify(service => service.Execute(It.Is<UpdateRequest>(request =>
            request.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches)), Times.Once);
        sdk.Verify(service => service.Execute(It.Is<ExecuteTransactionRequest>(_ => true)), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>付款意圖旁表缺少任何已發布必填欄位時，現行原案查找不可讀資料或返回空表單。</summary>
    [Fact]
    public async Task CurrentDraft_UnpublishedIntentSchema_FailsBeforeRowAccessAndReleasesLease()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == IntentTableName =>
                    ReadMetadata(CreatePublishedIntentMetadata(includeRequiredFields: false)),
                _ => throw new InvalidOperationException("An unpublished schema must block row queries.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.FindAsync(new OfferingActor(ChurchId, ContactId), CancellationToken.None));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
    }

    /// <summary>當前意圖依同一教會／會友下唯一前案鏈讀回末端，不按時間或顯示文字排序。</summary>
    [Fact]
    public async Task CurrentDraft_PublishedIntentChain_ReturnsUniqueLatestIntent()
    {
        var rootId = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff");
        var latest = Candidate();
        var root = ChainIntent(rootId, previousId: null, status: 100000002, version: "51");
        var child = ChainIntent(latest.DraftId, rootId, status: 100000000, version: "52");
        var sdk = PublishedIntentSdk(root);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase query) =>
            {
                var expression = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(query);
                Assert.Equal(500, expression.PageInfo.Count);
                Assert.Equal(ChurchId, Assert.Single(expression.Criteria.Conditions
                    .Where(condition => condition.AttributeName == "new_tenantid")).Values[0]);
                Assert.Equal(ContactId, Assert.Single(expression.Criteria.Conditions
                    .Where(condition => condition.AttributeName == "new_contactid")).Values[0]);
                return new EntityCollection([root, child]);
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var id = await store.FindAsync(new OfferingActor(ChurchId, ContactId), CancellationToken.None);

        Assert.Equal(latest.DraftId, id);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>代登草稿 schema 尚未完整發布時，不能依 operation ID 查詢或洩漏原代登資料。</summary>
    [Fact]
    public async Task CashDraft_UnpublishedSchema_FailsBeforeOperationLookup()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var metadata = new EntityMetadata
        {
            LogicalName = "new_gs2offeringcashdraft"
        };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_gs2offeringcashdraftid");
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), Array.Empty<AttributeMetadata>());
        SetMetadata(metadata, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest retrieve when retrieve.LogicalName == "new_gs2offeringcashdraft" =>
                    ReadMetadata(metadata),
                _ => throw new InvalidOperationException("Missing cash-draft schema must block operation lookup.")
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadAsync(new OfferingActor(ChurchId, ContactId), Guid.NewGuid(), CancellationToken.None));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
    }

    /// <summary>只接受 Published operation／tenant 欄序的 Active key，錯序時在讀取任何代登列前拒絕。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task CashDraft_PublishedAlternateKey_RequiresExactOperationThenTenantOrder(
        bool publishedOrderMatches, bool shouldRead)
    {
        var operationId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var actor = new OfferingActor(ChurchId, ContactId);
        var row = new Entity("new_gs2offeringcashdraft", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", ChurchId),
            ["new_actorcontactid"] = new EntityReference("contact", ContactId),
            ["new_donorcontactid"] = new EntityReference("contact", donorId),
            ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", CategoryId),
            ["new_operationid"] = operationId.ToString("D"),
            ["new_amount"] = 125,
            ["new_note"] = "合成代登",
            ["new_method"] = new OptionSetValue(100000000),
            ["statecode"] = new OptionSetValue(0)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2offeringcashdraft" =>
                    ReadMetadata(CreatePublishedCashDraftMetadata(publishedOrderMatches)),
                RetrieveEntityRequest metadata => ReadMetadata(CreateOfferingRelationshipMetadata(metadata.LogicalName)),
                _ => throw new InvalidOperationException("Unexpected SDK request in the cash-draft key-order test.")
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase input) =>
            {
                var query = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(input);
                Assert.Equal("new_gs2offeringcashdraft", query.EntityName);
                Assert.Equal(ChurchId, Assert.Single(query.Criteria.Conditions
                    .Where(condition => condition.AttributeName == "new_tenantid")).Values[0]);
                Assert.Equal(operationId.ToString("D"), Assert.Single(query.Criteria.Conditions
                    .Where(condition => condition.AttributeName == "new_operationid")).Values[0]);
                return new EntityCollection([row]);
            });
        sdk.Setup(service => service.Retrieve("account", ChurchId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("account", ChurchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("contact", It.IsAny<Guid>(),
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns((string _, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet _) => new Entity("contact", id)
            {
                ["parentcustomerid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("new_offeringcategory", CategoryId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("new_offeringcategory", CategoryId)
            {
                ["new_accountid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });

        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var store = new D365OfferingAuthorityStore(manager.Object, Mock.Of<IAccessPolicy>());

        if (shouldRead)
        {
            var result = await store.ReadAsync(actor, operationId, CancellationToken.None);
            Assert.Equal(new OfferingCashEntry(actor, operationId, donorId, CategoryId, 125m, "合成代登",
                OfferingMethod.Cash), result);
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Once);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.ReadAsync(actor, operationId, CancellationToken.None));
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()), Times.Never);
        }

        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Exactly(shouldRead ? 0 : 1));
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

    /// <summary>建立與 CR-A-010 暫定意圖旁表一致的合成 published metadata，不連線或讀取環境設定。</summary>
    private static EntityMetadata CreatePublishedIntentMetadata(bool includeRequiredFields, bool includeRelationships = true)
    {
        var entity = new EntityMetadata
        {
            LogicalName = "new_gs2offeringintent",
            OwnershipType = OwnershipTypes.UserOwned,
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        SetMetadata(entity, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(entity, nameof(EntityMetadata.PrimaryIdAttribute), "new_gs2offeringintentid");
        SetMetadata(entity, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        var businessKey = ActiveKey("new_ak_gs2offeringintent_business", "new_businesskey");
        var merchantKey = ActiveKey("new_ak_gs2offeringintent_merchant", "new_merchantkey");
        SetMetadata(entity, nameof(EntityMetadata.Keys), new[] { businessKey, merchantKey });
        if (!includeRequiredFields)
        {
            SetMetadata(entity, nameof(EntityMetadata.Attributes), Array.Empty<AttributeMetadata>());
            return entity;
        }

        AttributeMetadata[] attributes =
        [
            StringField("new_name", 100, required: true),
            LookupField("new_tenantid", "account", required: true),
            LookupField("new_contactid", "contact", required: true),
            LookupField("new_offeringcategoryid", "new_offeringcategory", required: true),
            LookupField("new_previousintentid", "new_gs2offeringintent", required: false),
            StringField("new_businesskey", 64, required: true),
            StringField("new_merchantkey", 128, required: true),
            StringField("new_merchantprofile", 64, required: true),
            StringField("new_merchantorderno", 40, required: true),
            new IntegerAttributeMetadata
            {
                LogicalName = "new_amount",
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
            },
            StringField("new_note", 120, required: false),
            IntentStatusField(),
            LookupField("new_feeid", "new_fee", required: false)
        ];
        SetMetadata(entity, nameof(EntityMetadata.Attributes), attributes);
        var intentRelationships = includeRelationships ? IntentRelationships() : [];
        SetMetadata(entity, nameof(EntityMetadata.ManyToOneRelationships), intentRelationships);
        SetMetadata(entity, nameof(EntityMetadata.OneToManyRelationships), intentRelationships
            .Where(relationship => relationship.ReferencedEntity == IntentTableName).ToArray());
        return entity;
    }

    /// <summary>建立只供合成 gate 測試使用的代登 Published metadata，可注入唯一鍵欄序錯誤。</summary>
    private static EntityMetadata CreatePublishedCashDraftMetadata(bool correctKeyOrder)
    {
        var entity = new EntityMetadata
        {
            LogicalName = "new_gs2offeringcashdraft",
            OwnershipType = OwnershipTypes.UserOwned,
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        SetMetadata(entity, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(entity, nameof(EntityMetadata.PrimaryIdAttribute), "new_gs2offeringcashdraftid");
        SetMetadata(entity, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        var key = ActiveKey("new_ak_gs2offeringcashdraft_operation", "new_operationid");
        key.KeyAttributes = correctKeyOrder
            ? ["new_operationid", "new_tenantid"]
            : ["new_tenantid", "new_operationid"];
        SetMetadata(entity, nameof(EntityMetadata.Keys), new[] { key });
        var method = Choice("new_method", 100000000, 100000001, 100000002, 100000003);
        method.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
        SetMetadata(entity, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            StringField("new_name", 100, true), StringField("new_operationid", 36, true),
            StringField("new_note", 120, false), LookupField("new_tenantid", "account", true),
            LookupField("new_actorcontactid", "contact", true), LookupField("new_donorcontactid", "contact", true),
            LookupField("new_offeringcategoryid", "new_offeringcategory", true), method,
            new IntegerAttributeMetadata
            {
                LogicalName = "new_amount",
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
            }
        });
        SetMetadata(entity, nameof(EntityMetadata.ManyToOneRelationships), CashDraftRelationships());
        return entity;
    }

    /// <summary>建立付款意圖與代登草稿共用目標實體的 Published 參照端關聯投影。</summary>
    private static EntityMetadata CreateOfferingRelationshipMetadata(string logicalName)
    {
        var primaryId = logicalName switch
        {
            "account" => "accountid",
            "contact" => "contactid",
            "new_offeringcategory" => "new_offeringcategoryid",
            "new_fee" => "new_feeid",
            IntentTableName => "new_gs2offeringintentid",
            _ => throw new InvalidOperationException("Unexpected offering relationship target.")
        };
        var relationships = IntentRelationships().Concat(CashDraftRelationships())
            .Where(relationship => relationship.ReferencedEntity == logicalName).ToArray();
        var metadata = new EntityMetadata { LogicalName = logicalName };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetMetadata(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
        return metadata;
    }

    /// <summary>付款意圖 Lookup 的子端關聯使用穩定合成 MetadataId，不代表任何 Published GUID。</summary>
    private static OneToManyRelationshipMetadata[] IntentRelationships() =>
    [
        OfferingRelationship(IntentTableName, "new_tenantid", "account", "accountid",
            "10111111-1111-4111-8111-111111111111"),
        OfferingRelationship(IntentTableName, "new_contactid", "contact", "contactid",
            "10222222-2222-4222-8222-222222222222"),
        OfferingRelationship(IntentTableName, "new_offeringcategoryid", "new_offeringcategory", "new_offeringcategoryid",
            "10333333-3333-4333-8333-333333333333"),
        OfferingRelationship(IntentTableName, "new_previousintentid", IntentTableName, "new_gs2offeringintentid",
            "10444444-4444-4444-8444-444444444444"),
        OfferingRelationship(IntentTableName, "new_feeid", "new_fee", "new_feeid",
            "10555555-5555-4555-8555-555555555555")
    ];

    /// <summary>現金代登 Lookup 的子端關聯使用獨立穩定合成身份供雙端一致性驗證。</summary>
    private static OneToManyRelationshipMetadata[] CashDraftRelationships() =>
    [
        OfferingRelationship("new_gs2offeringcashdraft", "new_tenantid", "account", "accountid",
            "20111111-1111-4111-8111-111111111111"),
        OfferingRelationship("new_gs2offeringcashdraft", "new_actorcontactid", "contact", "contactid",
            "20222222-2222-4222-8222-222222222222"),
        OfferingRelationship("new_gs2offeringcashdraft", "new_donorcontactid", "contact", "contactid",
            "20333333-3333-4333-8333-333333333333"),
        OfferingRelationship("new_gs2offeringcashdraft", "new_offeringcategoryid", "new_offeringcategory", "new_offeringcategoryid",
            "20444444-4444-4444-8444-444444444444")
    ];

    /// <summary>建立兩端共用的關聯識別，讓合成 SDK 測試能注入缺失、錯端點及 ID 漂移。</summary>
    private static OneToManyRelationshipMetadata OfferingRelationship(string child, string attribute, string parent,
        string parentId, string metadataId) => new()
    {
        MetadataId = Guid.Parse(metadataId),
        SchemaName = $"{parent}_{child}_{attribute}",
        ReferencingEntity = child,
        ReferencingAttribute = attribute,
        ReferencedEntity = parent,
        ReferencedAttribute = parentId
    };

    /// <summary>建立與指定唯一欄位相符且狀態明確為 Active 的合成 alternate key。</summary>
    private static EntityKeyMetadata ActiveKey(string logicalName, string field)
    {
        var key = new EntityKeyMetadata { LogicalName = logicalName, KeyAttributes = [field] };
        SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
        return key;
    }

    /// <summary>只在合成 SDK metadata fixture 設定 SDK 的唯讀 response 欄位。</summary>
    private static void SetMetadata(object target, string propertyName, object value) =>
        target.GetType().GetProperty(propertyName)!.SetValue(target, value);

    /// <summary>建立含精確 RequiredLevel 與最大長度的合成文字欄位 metadata。</summary>
    private static StringAttributeMetadata StringField(string name, int length, bool required) => new()
    {
        LogicalName = name,
        MaxLength = length,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(required
            ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)
    };

    /// <summary>建立含唯一 lookup 目標及精確 RequiredLevel 的合成 lookup metadata。</summary>
    private static LookupAttributeMetadata LookupField(string name, string target, bool required) => new()
    {
        LogicalName = name,
        Targets = [target],
        RequiredLevel = new AttributeRequiredLevelManagedProperty(required
            ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)
    };

    /// <summary>建立只含 CR-A-010 Prepared、Unknown、Paid 三個值的合成付款狀態選項。</summary>
    private static PicklistAttributeMetadata IntentStatusField()
    {
        var field = new PicklistAttributeMetadata
        {
            LogicalName = "new_intentstatus",
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired),
            OptionSet = new OptionSetMetadata()
        };
        field.OptionSet.Options.Add(new OptionMetadata(new Label("Prepared", 1028), 100000000));
        field.OptionSet.Options.Add(new OptionMetadata(new Label("Unknown", 1028), 100000001));
        field.OptionSet.Options.Add(new OptionMetadata(new Label("Paid", 1028), 100000002));
        return field;
    }

    /// <summary>固定輸入與同一 DraftId 產生 canonical 商戶單號，供資料端不變條件測試。</summary>
    private static OfferingCardOrder Candidate()
    {
        var id = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
        return new OfferingCardOrder(id, ChurchId, ContactId, CategoryId, 125m, "合成奉獻", "JesusTest",
            "GS2O" + id.ToString("N"), OfferingCardState.Prepared, string.Empty);
    }

    /// <summary>每次測試建立不共享的完整合成 intent row，保留正式 Primary ID 與 RowVersion。</summary>
    private static Entity PersistedIntent(OfferingCardOrder order, int status, string rowVersion) =>
        new("new_gs2offeringintent", order.DraftId)
        {
            RowVersion = rowVersion,
            ["new_name"] = "Gs2OfferingIntent:" + order.DraftId.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", order.ChurchId),
            ["new_contactid"] = new EntityReference("contact", order.ContactId),
            ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", order.CategoryId),
            ["new_businesskey"] = BusinessKey(order.ChurchId, order.ContactId, order.PreviousSettledDraftId),
            ["new_merchantkey"] = "JesusTest:" + order.OrderNumber,
            ["new_merchantprofile"] = order.MerchantProfile,
            ["new_merchantorderno"] = order.OrderNumber,
            ["new_amount"] = checked((int)order.Amount),
            ["new_note"] = order.Note,
            ["new_intentstatus"] = new OptionSetValue(status)
        };

    /// <summary>依正式付款前案鍵建立已付款根或待付款子列，供 current-chain 讀取契約測試。</summary>
    private static Entity ChainIntent(Guid id, Guid? previousId, int status, string version)
    {
        var order = new OfferingCardOrder(id, ChurchId, ContactId, CategoryId, 125m, "合成奉獻", "JesusTest",
            "GS2O" + id.ToString("N"), status switch
            {
                100000000 => OfferingCardState.Prepared,
                100000001 => OfferingCardState.Unknown,
                100000002 => OfferingCardState.Paid,
                _ => throw new ArgumentOutOfRangeException(nameof(status))
            }, version, previousId);
        var row = PersistedIntent(order, status, version);
        row["new_businesskey"] = BusinessKey(churchId: ChurchId, contactId: ContactId, previousId);
        if (status == 100000002) row["new_feeid"] = new EntityReference("new_fee", Guid.NewGuid());
        if (previousId is Guid previous)
            row["new_previousintentid"] = new EntityReference(IntentTableName, previous);
        return row;
    }

    /// <summary>使用 CR-A-010 伺服器冪等鍵的相同正規化計算合成資料列值。</summary>
    private static string BusinessKey(Guid churchId, Guid contactId, Guid? previousId)
    {
        var source = Encoding.ASCII.GetBytes($"{churchId:N}:{contactId:N}:{previousId?.ToString("N") ?? "first"}");
        return Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();
    }

    /// <summary>建立固定 WhoAmI 與 published intent schema 回應，所有其他未預期 SDK 呼叫仍失敗。</summary>
    private static Mock<IOrganizationService> PublishedIntentSdk(Entity row)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Retrieve(row.LogicalName, row.Id,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(row);
        var churchId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id ?? ChurchId;
        var contactId = row.GetAttributeValue<EntityReference>("new_contactid")?.Id ?? ContactId;
        var categoryId = row.GetAttributeValue<EntityReference>("new_offeringcategoryid")?.Id ?? CategoryId;
        sdk.Setup(service => service.Retrieve("contact", contactId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("contact", contactId)
            {
                ["parentcustomerid"] = new EntityReference("account", churchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("account", churchId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("account", churchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("new_offeringcategory", categoryId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("new_offeringcategory", categoryId)
            {
                ["new_accountid"] = new EntityReference("account", churchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                _ => throw new InvalidOperationException("Unexpected SDK request in the published metadata fixture.")
            });
        return sdk;
    }

    /// <summary>驗證 CAS request 只改 Prepared 狀態並模擬 Dataverse 版本遞增後的同一權威列。</summary>
    private static UpdateResponse ApplyDispatchCas(UpdateRequest request, Action<Entity> save)
    {
        Assert.Equal("31", request.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
        Assert.Equal(new OptionSetValue(100000001), request.Target["new_intentstatus"]);
        var row = new Entity(IntentTableName, request.Target.Id)
        {
            RowVersion = "32",
            ["new_name"] = "Gs2OfferingIntent:" + request.Target.Id.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", ChurchId),
            ["new_contactid"] = new EntityReference("contact", ContactId),
            ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", CategoryId),
            ["new_businesskey"] = BusinessKey(ChurchId, ContactId, previousId: null),
            ["new_merchantkey"] = "JesusTest:" + "GS2O" + request.Target.Id.ToString("N"),
            ["new_merchantprofile"] = "JesusTest",
            ["new_merchantorderno"] = "GS2O" + request.Target.Id.ToString("N"),
            ["new_amount"] = 125,
            ["new_note"] = "合成奉獻",
            ["new_intentstatus"] = new OptionSetValue(100000001)
        };
        save(row);
        return new UpdateResponse();
    }

    /// <summary>驗證同一交易只建立指定原意圖，並模擬 Dataverse 提交後的權威讀回列。</summary>
    private static ExecuteTransactionResponse CommitIntent(ExecuteTransactionRequest transaction,
        Action<Entity> save)
    {
        Assert.Single(transaction.Requests);
        var create = Assert.IsType<CreateRequest>(transaction.Requests[0]);
        Assert.Equal("new_gs2offeringintent", create.Target.LogicalName);
        Assert.Equal(ChurchId, Assert.IsType<EntityReference>(create.Target["new_tenantid"]).Id);
        Assert.Equal(ContactId, Assert.IsType<EntityReference>(create.Target["new_contactid"]).Id);
        Assert.Equal(CategoryId, Assert.IsType<EntityReference>(create.Target["new_offeringcategoryid"]).Id);
        Assert.Equal(new OptionSetValue(100000000), create.Target["new_intentstatus"]);
        var row = new Entity(create.Target.LogicalName, create.Target.Id)
        {
            RowVersion = "17",
            ["new_name"] = create.Target["new_name"],
            ["new_tenantid"] = create.Target["new_tenantid"],
            ["new_contactid"] = create.Target["new_contactid"],
            ["new_offeringcategoryid"] = create.Target["new_offeringcategoryid"],
            ["new_businesskey"] = create.Target["new_businesskey"],
            ["new_merchantkey"] = create.Target["new_merchantkey"],
            ["new_merchantprofile"] = create.Target["new_merchantprofile"],
            ["new_merchantorderno"] = create.Target["new_merchantorderno"],
            ["new_amount"] = create.Target["new_amount"],
            ["new_note"] = create.Target["new_note"],
            ["new_intentstatus"] = create.Target["new_intentstatus"]
        };
        save(row);
        return new ExecuteTransactionResponse();
    }

    /// <summary>模擬 Dataverse 已提交原交易後只遺失回覆，重試只可沿 Alternate Key 查回原列。</summary>
    private static ExecuteTransactionResponse CommitThenLoseResponse(ExecuteTransactionRequest transaction,
        Action<Entity> save)
    {
        _ = CommitIntent(transaction, save);
        throw new IOException("Synthetic response loss after transaction commit.");
    }

    /// <summary>
    /// 驗同一原單的三筆資料與原意圖 CAS 同交易提交。注入回覆遺失時只讀同一鍵，
    /// 重播與異教會不得新增列。租約由測試逐筆核對歸還。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmCard_OriginalOrderAndCas_AreAtomicAndRecoverSameRows(bool loseResponse)
    {
        var order = Candidate() with { State = OfferingCardState.Unknown, Version = "41" };
        var intent = PersistedIntent(order, 100000001, order.Version);
        var sdk = PublishedIntentSdk(intent);
        var currencyId = Guid.NewGuid();
        var ledger = new Dictionary<string, Entity>(StringComparer.Ordinal);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase input) =>
            {
                var query = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(input);
                Assert.Equal(2, query.TopCount);
                if (query.EntityName == "transactioncurrency")
                    return new EntityCollection([new Entity("transactioncurrency", currencyId)
                    {
                        ["isocurrencycode"] = "TWD",
                        ["statecode"] = new OptionSetValue(0)
                    }]);
                return query.EntityName == IntentTableName ? new EntityCollection([intent]) :
                    new EntityCollection([ledger[query.EntityName]]);
            });
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                ExecuteTransactionRequest write => CommitSettlement(write),
                _ => throw new InvalidOperationException("Unexpected synthetic settlement request.")
            });

        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var store = new D365OfferingAuthorityStore(manager.Object, Mock.Of<SpeechMessage.Access.IAccessPolicy>());
        var paidAt = new DateTimeOffset(2026, 12, 12, 2, 45, 0, TimeSpan.Zero);

        Assert.True(await store.TryConfirmCardAsync(order, paidAt, CancellationToken.None));
        Assert.False(await store.TryConfirmCardAsync(order, paidAt, CancellationToken.None));
        Assert.False(await store.TryConfirmCardAsync(order with { ChurchId = Guid.NewGuid() }, paidAt,
            CancellationToken.None));
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        Assert.Equal(3, ledger.Count);
        lease.Verify(value => value.Dispose(), Times.Exactly(loseResponse ? 4 : 3));
        lease.Verify(value => value.MarkFaulted(), Times.Exactly(loseResponse ? 1 : 0));

        ExecuteTransactionResponse CommitSettlement(ExecuteTransactionRequest request)
        {
            Assert.Equal(4, request.Requests.Count);
            var cas = Assert.IsType<UpdateRequest>(request.Requests[3]);
            Assert.Equal(order.Version, cas.Target.RowVersion);
            Assert.Equal(order.DraftId, cas.Target.Id);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, cas.ConcurrencyBehavior);
            foreach (var operation in request.Requests.Take(3))
            {
                var entity = Assert.IsType<CreateRequest>(operation).Target;
                Assert.Equal(order.OrderNumber, entity.GetAttributeValue<string>("new_merchantorderno"));
                Assert.Equal(currencyId, entity.GetAttributeValue<EntityReference>("transactioncurrencyid").Id);
                if (entity.LogicalName is "new_dedication" or "new_fee")
                {
                    var date = entity.LogicalName == "new_dedication"
                        ? entity.GetAttributeValue<DateTime>("new_dedication_date")
                        : entity.GetAttributeValue<DateTime>("new_pay_date");
                    Assert.Equal(DateTimeKind.Unspecified, date.Kind);
                    Assert.Equal(new DateTime(2026, 12, 12), date);
                }
                ledger.Add(entity.LogicalName, entity);
            }

            Assert.Equal(cas.Target.GetAttributeValue<EntityReference>("new_feeid").Id, ledger["new_fee"].Id);
            intent = PersistedIntent(order, 100000002, "42");
            intent["new_feeid"] = cas.Target["new_feeid"];
            if (loseResponse) throw new IOException("Synthetic reply loss after atomic settlement.");
            return new ExecuteTransactionResponse();
        }
    }

    /// <summary>收據讀取以同租戶原費用主鍵發布完整年度金額；異教會或重複主鍵必須拒絕而且歸還租約。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Receipts_OnlyCompleteSameChurchRowsArePublished(bool wrongChurch, bool duplicated)
    {
        var currencyId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var feeId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 12, 4, 0, 0, DateTimeKind.Utc);
        var row = ReconciledFee(feeId, bookingId, currencyId, wrongChurch ? Guid.NewGuid() : ChurchId, at);
        var sdk = PublishedIntentSdk(PersistedIntent(Candidate(), 100000001, "1"));
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadSettlementMetadata(metadata),
                _ => throw new InvalidOperationException("Receipt reads cannot write.")
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase input) =>
            {
                var query = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(input);
                if (query.EntityName == "transactioncurrency")
                    return new EntityCollection([new Entity("transactioncurrency", currencyId)
                    {
                        ["isocurrencycode"] = "TWD",
                        ["statecode"] = new OptionSetValue(0)
                    }]);
                Assert.Equal("new_fee", query.EntityName);
                Assert.Equal("new_feeid", Assert.Single(query.Orders).AttributeName);
                Assert.Contains(query.LinkEntities
                    .Single(link => link.EntityAlias == "donor").LinkCriteria.Conditions, condition =>
                        condition.AttributeName == "parentcustomerid" &&
                        condition.Values.SingleOrDefault() is Guid value && value == ChurchId);
                return new EntityCollection(duplicated ? [row, row] : [row]);
            });

        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(x => x.AuthorizeAsync(It.IsAny<SpeechMessage.Access.Actor>(), "offerings.statistics",
                SpeechMessage.Access.AccessOperation.Read, It.IsAny<SpeechMessage.Access.DataScope>(), CancellationToken.None))
            .ReturnsAsync(new SpeechMessage.Access.AccessDecision(true, SpeechMessage.Access.ScopeLevel.Tenant, "Allowed"));
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);
        var actor = new OfferingActor(ChurchId, ContactId);
        var from = new DateTimeOffset(2025, 12, 31, 16, 0, 0, TimeSpan.Zero);

        if (wrongChurch || duplicated)
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.ReadReconciledFeesAsync(actor, from, from.AddYears(1), CancellationToken.None));
        else
        {
            var result = Assert.Single(await store.ReadReconciledFeesAsync(actor, from, from.AddYears(1),
                CancellationToken.None));
            Assert.Equal(feeId, result.FeeId);
            Assert.Equal(125m, result.FeeAmount);
            Assert.Equal(at, result.ReconciledAt.UtcDateTime);
        }
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>核銷前置只讀回同教會正式 fee 主鍵及原 RowVersion，F8 不足時不得借用該版本。</summary>
    [Fact]
    public async Task FindFeeForReconciliation_ValidatesTenantAndReturnsExactRowVersion()
    {
        Guid currencyId = Guid.NewGuid();
        Guid bookingId = Guid.NewGuid();
        Guid feeId = Guid.NewGuid();
        var row = ReconciledFee(feeId, bookingId, currencyId, ChurchId, null);
        var sdk = PublishedIntentSdk(PersistedIntent(Candidate(), 100000001, "1"));
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadFinanceMetadata(metadata),
                _ => throw new InvalidOperationException("Fee lookup must be read-only.")
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase input) =>
            {
                var query = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(input);
                if (query.EntityName == "transactioncurrency")
                    return new EntityCollection([new Entity(query.EntityName, currencyId)
                    {
                        ["isocurrencycode"] = "TWD", ["statecode"] = new OptionSetValue(0)
                    }]);
                return new EntityCollection([row]);
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(x => x.AuthorizeAsync(It.IsAny<Actor>(), "offerings.reconcile", AccessOperation.Update,
                It.IsAny<DataScope>(), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var result = await store.FindFeeForReconciliationAsync(new OfferingActor(ChurchId, ContactId), feeId,
            CancellationToken.None);

        Assert.Equal(new OfferingFeeForReconciliation(feeId, ChurchId, false, "41"), result);
        Assert.Equal(2, policy.Invocations.Count(invocation =>
            invocation.Method.Name == nameof(IAccessPolicy.AuthorizeAsync)));
        lease.Verify(value => value.Dispose(), Times.Once);
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(ExecuteTransactionRequest) ||
            request.GetType() == typeof(CreateRequest) || request.GetType() == typeof(UpdateRequest))), Times.Never);
    }

    /// <summary>代登原草稿在同一交易建立三筆與唯一稽核；重送查回原費用，並行撤權使整批取消。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordCash_OriginalDraftAndGrantVersions_IssueOneAtomicBatch(bool revokeGrant)
    {
        var actor = new OfferingActor(ChurchId, ContactId);
        var entry = new OfferingCashEntry(actor, Guid.NewGuid(), ContactId, CategoryId, 125m, "合成備註",
            OfferingMethod.Cash);
        Guid currencyId = Guid.NewGuid();
        Guid grantId = Guid.NewGuid();
        Guid roleId = Guid.NewGuid();
        Guid permissionId = Guid.NewGuid();
        var storeRows = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var sdk = PublishedIntentSdk(PersistedIntent(Candidate(), 100000001, "1"));
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => ReadFinanceMetadata(metadata),
                ExecuteTransactionRequest transaction => CommitCash(transaction),
                _ => throw new InvalidOperationException("Unexpected cash operation.")
            });
        sdk.Setup(service => service.Retrieve("account", ChurchId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("account", ChurchId)
            {
                RowVersion = "21",
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("contact", ContactId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("contact", ContactId)
            {
                RowVersion = "22",
                ["parentcustomerid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.Retrieve("new_offeringcategory", CategoryId,
                It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>()))
            .Returns(new Entity("new_offeringcategory", CategoryId)
            {
                RowVersion = "23",
                ["new_accountid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
            .Returns((Microsoft.Xrm.Sdk.Query.QueryBase input) =>
            {
                var query = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(input);
                if (query.EntityName == "new_roleassignment")
                    return new EntityCollection([CashGrant(grantId, roleId, permissionId)]);
                if (query.EntityName == "new_gs2offeringcashdraft")
                    return new EntityCollection([new Entity(query.EntityName, Guid.NewGuid())
                    {
                        RowVersion = "24",
                        ["statecode"] = new OptionSetValue(0),
                        ["new_tenantid"] = new EntityReference("account", ChurchId),
                        ["new_actorcontactid"] = new EntityReference("contact", ContactId),
                        ["new_donorcontactid"] = new EntityReference("contact", ContactId),
                        ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", CategoryId),
                        ["new_operationid"] = entry.DelegationId.ToString("D"),
                        ["new_amount"] = (int)entry.Amount,
                        ["new_note"] = entry.Note,
                        ["new_method"] = new OptionSetValue(100000000)
                    }]);
                if (query.EntityName == "transactioncurrency")
                    return new EntityCollection([new Entity(query.EntityName, currencyId)
                    {
                        ["isocurrencycode"] = "TWD",
                        ["statecode"] = new OptionSetValue(0)
                    }]);
                if (!storeRows.TryGetValue(query.EntityName, out var saved)) return new EntityCollection();
                if (query.EntityName != "new_fee" || query.LinkEntities.Count == 0)
                    return new EntityCollection([saved]);

                var projected = ReconciledFee(saved.Id, storeRows["new_dedication_booking"].Id, currencyId, ChurchId, null);
                projected["new_merchantorderno"] = saved["new_merchantorderno"];
                return new EntityCollection([projected]);
            });
        var lease = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(x => x.AuthorizeAsync(It.IsAny<Actor>(), "offerings.cash", AccessOperation.Create,
                It.IsAny<DataScope>(), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var store = new D365OfferingAuthorityStore(manager.Object, policy.Object);

        var first = await store.RecordCashAsync(entry, CancellationToken.None);
        if (revokeGrant)
        {
            Assert.Null(first);
            Assert.Empty(storeRows);
        }
        else
        {
            Assert.NotNull(first);
            Assert.Equal(first, await store.RecordCashAsync(entry, CancellationToken.None));
            Assert.Equal(4, storeRows.Count);
            Assert.Equal(storeRows["new_fee"].Id, first);
        }
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Exactly(2));

        ExecuteTransactionResponse CommitCash(ExecuteTransactionRequest transaction)
        {
            var writes = transaction.Requests.OfType<UpdateRequest>().ToArray();
            Assert.Equal(7, writes.Length);
            Assert.All(writes, operation => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, operation.ConcurrencyBehavior));
            Assert.Equal("33", writes.Single(x => x.Target.Id == permissionId).Target.RowVersion);
            if (revokeGrant)
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) });
            var creates = transaction.Requests.OfType<CreateRequest>().ToArray();
            Assert.Equal(4, creates.Length);
            foreach (var create in creates)
            {
                if (create.Target.Id == Guid.Empty) create.Target.Id = Guid.NewGuid();
                storeRows.Add(create.Target.LogicalName, create.Target);
            }
            Guid eventId = DeterministicGuid.Create("gs2.offering.cash", ChurchId, entry.DelegationId);
            Assert.Equal(eventId.ToString("D"), storeRows["new_auditentry"].GetAttributeValue<string>("new_eventid"));
            return new ExecuteTransactionResponse();
        }
    }

    /// <summary>建立已驗關聯的授權證據，版本來自 SDK 父子 alias；提交階段可注入撤權版本衝突。</summary>
    private static Entity CashGrant(Guid assignmentId, Guid roleId, Guid permissionId) =>
        new("new_roleassignment", assignmentId)
        {
            RowVersion = "31",
            ["new_contactid"] = new EntityReference("contact", ContactId),
            ["new_roleid"] = new EntityReference("new_role", roleId),
            ["statecode"] = new OptionSetValue(0),
            ["role.new_roleid"] = new AliasedValue("new_role", "new_roleid", roleId),
            ["role.new_tenantid"] = new AliasedValue("new_role", "new_tenantid", new EntityReference("account", ChurchId)),
            ["role.statecode"] = new AliasedValue("new_role", "statecode", new OptionSetValue(0)),
            ["role.versionnumber"] = new AliasedValue("new_role", "versionnumber", 32L),
            ["permission.new_rolepermissionid"] = new AliasedValue("new_rolepermission", "new_rolepermissionid", permissionId),
            ["permission.new_roleid"] = new AliasedValue("new_rolepermission", "new_roleid", new EntityReference("new_role", roleId)),
            ["permission.statecode"] = new AliasedValue("new_rolepermission", "statecode", new OptionSetValue(0)),
            ["permission.versionnumber"] = new AliasedValue("new_rolepermission", "versionnumber", 33L),
            ["permission.new_feature"] = new AliasedValue("new_rolepermission", "new_feature", "offerings.cash"),
            ["permission.new_operation"] = new AliasedValue("new_rolepermission", "new_operation", new OptionSetValue(100000001)),
            ["permission.new_scope"] = new AliasedValue("new_rolepermission", "new_scope", new OptionSetValue(100000002))
        };

    /// <summary>用合成 Published metadata 交付財務守門所需欄位，不表示變更單已部署。</summary>
    private static RetrieveEntityResponse ReadFinanceMetadata(RetrieveEntityRequest request)
    {
        Assert.False(request.RetrieveAsIfPublished);
        if (request.EntityFilters.HasFlag(EntityFilters.Relationships) &&
            !request.EntityFilters.HasFlag(EntityFilters.Attributes) &&
            request.LogicalName is "account" or "contact" or "new_offeringcategory" or "new_fee")
            return ReadMetadata(CreateOfferingRelationshipMetadata(request.LogicalName));
        if (request.LogicalName is "new_dedication_booking" or "new_dedication" or "new_fee")
            return ReadSettlementMetadata(request);
        if (request.LogicalName == "new_gs2offeringcashdraft")
        {
            var cash = new EntityMetadata
            {
                LogicalName = request.LogicalName,
                OwnershipType = OwnershipTypes.UserOwned,
                IsAuditEnabled = new BooleanManagedProperty(true)
            };
            SetMetadata(cash, nameof(EntityMetadata.PrimaryIdAttribute), "new_gs2offeringcashdraftid");
            SetMetadata(cash, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
            SetMetadata(cash, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            var key = ActiveKey("new_ak_gs2offeringcashdraft_operation", "new_operationid");
            key.KeyAttributes = ["new_operationid", "new_tenantid"];
            SetMetadata(cash, nameof(EntityMetadata.Keys), new[] { key });
            var method = Choice("new_method", 100000000, 100000001, 100000002, 100000003);
            method.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
            SetMetadata(cash, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                StringField("new_name", 100, true), StringField("new_operationid", 36, true),
                StringField("new_note", 120, false), StringField("new_gs2offeringtouch", 36, false),
                LookupField("new_tenantid", "account", true), LookupField("new_actorcontactid", "contact", true),
                LookupField("new_donorcontactid", "contact", true),
                LookupField("new_offeringcategoryid", "new_offeringcategory", true), method,
                new IntegerAttributeMetadata
                {
                    LogicalName = "new_amount",
                    RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
                }
            });
            SetMetadata(cash, nameof(EntityMetadata.ManyToOneRelationships), CashDraftRelationships());
            return ReadMetadata(cash);
        }

        var schema = new EntityMetadata { LogicalName = request.LogicalName, OwnershipType = OwnershipTypes.OrganizationOwned };
        SetMetadata(schema, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        if (request.LogicalName == "new_auditentry")
        {
            SetMetadata(schema, nameof(EntityMetadata.PrimaryIdAttribute), "new_auditentryid");
            var key = ActiveKey("new_ak_auditevent", "new_eventid");
            key.KeyAttributes = ["new_eventid", "new_tenantid"];
            SetMetadata(schema, nameof(EntityMetadata.Keys), new[] { key });
            SetMetadata(schema, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                StringField("new_eventid", 36, true), StringField("new_recordid", 36, false),
                LookupField("new_actorcontactid", "contact", false), LookupField("new_tenantid", "account", true),
                LedgerDate("new_at", DateTimeFormat.DateAndTime)
            });
        }
        else
        {
            SetMetadata(schema, nameof(EntityMetadata.Attributes),
                new AttributeMetadata[] { StringField("new_gs2offeringtouch", 36, false) });
        }

        return ReadMetadata(schema);
    }

    /// <summary>產生含完整 SDK alias、精確費額及教會關聯的單次收據投影。</summary>
    private static Entity ReconciledFee(Guid feeId, Guid bookingId, Guid currencyId, Guid churchId, DateTime? at)
    {
        var contact = new EntityReference("contact", ContactId);
        var category = new EntityReference("new_offeringcategory", CategoryId);
        var tenant = new EntityReference("account", churchId);
        var row = new Entity("new_fee", feeId)
        {
            RowVersion = "41",
            ["new_contact_new_fee"] = contact,
            ["new_dedication_booking_new_fee"] = new EntityReference("new_dedication_booking", bookingId),
            ["new_offeringcategoryid"] = category,
            ["transactioncurrencyid"] = new EntityReference("transactioncurrency", currencyId),
            ["new_fee_really_paid"] = new Money(125m),
            ["booking.new_dedication_bookingid"] = new AliasedValue("new_dedication_booking", "new_dedication_bookingid", bookingId),
            ["booking.new_contact_new_dedication_booking"] = new AliasedValue("new_dedication_booking", "new_contact_new_dedication_booking", contact),
            ["booking.new_offeringcategoryid"] = new AliasedValue("new_dedication_booking", "new_offeringcategoryid", category),
            ["donor.contactid"] = new AliasedValue("contact", "contactid", ContactId),
            ["donor.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid", tenant),
            ["category.new_offeringcategoryid"] = new AliasedValue("new_offeringcategory", "new_offeringcategoryid", CategoryId),
            ["category.new_accountid"] = new AliasedValue("new_offeringcategory", "new_accountid", tenant),
            ["church.accountid"] = new AliasedValue("account", "accountid", churchId)
        };
        if (at is DateTime time)
        {
            row["booking.new_reconciledon"] = new AliasedValue("new_dedication_booking", "new_reconciledon", time);
            row["booking.new_reconciledbycontactid"] = new AliasedValue("new_dedication_booking", "new_reconciledbycontactid", contact);
        }
        return row;
    }

    /// <summary>用已發布的三表欄型與 Active 原單鍵模擬 Metadata API，拒絕工作中結構。</summary>
    private static RetrieveEntityResponse ReadSettlementMetadata(RetrieveEntityRequest request)
    {
        Assert.False(request.RetrieveAsIfPublished);
        if (request.EntityFilters.HasFlag(EntityFilters.Relationships) &&
            !request.EntityFilters.HasFlag(EntityFilters.Attributes) &&
            request.LogicalName is "account" or "contact" or "new_offeringcategory" or "new_fee")
            return ReadMetadata(CreateOfferingRelationshipMetadata(request.LogicalName));
        if (request.LogicalName == IntentTableName)
            return ReadMetadata(CreatePublishedIntentMetadata(includeRequiredFields: true));

        var table = request.LogicalName;
        var metadata = new EntityMetadata
        {
            LogicalName = table,
            OwnershipType = OwnershipTypes.UserOwned
        };
        SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), table + "id");
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        var fields = new List<AttributeMetadata>
        {
            StringField("new_merchantorderno", 40, required: false),
            LookupField("transactioncurrencyid", "transactioncurrency", required: false),
            StringField("new_gs2offeringtouch", 36, required: false)
        };
        var key = table switch
        {
            "new_dedication_booking" => "new_ak_dedicationbooking_orderno",
            "new_dedication" => "new_ak_dedication_orderno",
            "new_fee" => "new_ak_fee_orderno",
            _ => throw new InvalidOperationException("Unexpected ledger table.")
        };
        if (table == "new_dedication_booking")
        {
            fields.AddRange([LookupField("new_contact_new_dedication_booking", "contact", false),
                LookupField("new_offeringcategoryid", "new_offeringcategory", false),
                new MoneyAttributeMetadata { LogicalName = "new_dedication_amount" },
                new MoneyAttributeMetadata { LogicalName = "new_dedication_paid" },
                new MoneyAttributeMetadata { LogicalName = "new_not_yet_paid" },
                Choice("new_dedication_booking_status", 100000002),
                LookupField("new_reconciledbycontactid", "contact", false),
                LedgerDate("new_reconciledon", DateTimeFormat.DateAndTime),
                new MemoAttributeMetadata { LogicalName = "new_explain" }]);
        }
        else if (table == "new_dedication")
        {
            fields.AddRange([LookupField("new_contact_new_dedication", "contact", false),
                LookupField("new_dedication_booking_new_dedication", "new_dedication_booking", false),
                new MoneyAttributeMetadata { LogicalName = "new_dedication_amount" },
                LedgerDate("new_dedication_date", DateTimeFormat.DateOnly),
                Choice("new_pay_way", 100000000, 100000001),
                LookupField("new_reconciledbycontactid", "contact", false),
                LedgerDate("new_reconciledon", DateTimeFormat.DateAndTime)]);
        }
        else
        {
            fields.AddRange([LookupField("new_contact_new_fee", "contact", false),
                LookupField("new_dedication_booking_new_fee", "new_dedication_booking", false),
                LookupField("new_offeringcategoryid", "new_offeringcategory", false),
                new MoneyAttributeMetadata { LogicalName = "new_fee_shoud_pay" },
                new MoneyAttributeMetadata { LogicalName = "new_fee_really_paid" },
                LedgerDate("new_pay_date", DateTimeFormat.DateOnly),
                Choice("new_pay_status", 100000001, 100000003), Choice("new_pay_way", 100000000, 100000001),
                LookupField("new_keyin_contact_new_fee", "contact", false),
                Choice("new_paymentoutcome", 100000000)]);
        }
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), fields.ToArray());
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[] { ActiveKey(key, "new_merchantorderno") });
        return ReadMetadata(metadata);
    }

    /// <summary>產生只有測項所需選項值的合成 Choice，不向環境讀取字典。</summary>
    private static PicklistAttributeMetadata Choice(string name, params int[] values)
    {
        var field = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
        foreach (int value in values)
            field.OptionSet.Options.Add(new OptionMetadata(new Label("合成選項", 1028), value));
        return field;
    }

    /// <summary>對照已發布 UserLocal 舊欄時間與日期語意。</summary>
    private static DateTimeAttributeMetadata LedgerDate(string name, DateTimeFormat format) =>
        new() { LogicalName = name, Format = format, DateTimeBehavior = DateTimeBehavior.UserLocal };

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
