/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G3-4 D365 差勤 authority 的固定 goodshepherd20 連線邊界與 Published schema 先行閘門。
 * 主要流程：使用嚴格 IOrganizationService、固定 WhoAmI、合成 metadata、短期 Dataverse lease 與取消 token，
 * 驅動真實 D365LeaveAuthority，並直接驗證 Lookup 雙端關聯投影及交易容量邊界；保護 schema 不符、預先取消與超限 request 的拒絕時序。
 * 使用邊界與不變條件：不連線 D365、不讀 User Secrets／機器環境、不呼叫 F9／F4／F5；所有 ExecuteTransaction 僅交給合成 SDK mock，
 * 不提交真實資料。測試組織識別只使用 goodshepherd20 核定常數。
 * 故障注入與資源生命週期：錯誤 Account ownership、多目標 Lookup、缺失／重複／端點或正式關聯 ID 不符／級聯漂移 metadata 使 gate 拒絕；
 * 預先取消必須在 Acquire 前退出。
 * 每例自行擁有 strict SDK、lease 與 manager，決定性斷言涵蓋 callback 零次、MarkFaulted／Dispose 次數及零業務 I/O。
 * 這些離線案例不代表 CR-A-012 Published readback、D365 transaction 上限或 LiveGS2 已完成。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>驗證 G3-4 authority 在任何差勤資料 I/O 前先核對組織及 Published schema。</summary>
public sealed class D365LeaveAuthorityTests
{
    private static readonly Guid TenantId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ExpectedUserId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ExpectedBusinessUnitId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    /// <summary>Account metadata 型別不符時，差勤 callback 與業務列查詢都不得執行，且失敗 lease 恰好歸還。</summary>
    [Fact]
    public async Task ExecuteAsync_InvalidFirstPublishedEntity_FailsBeforeTenantReadAndCallback()
    {
        int callbackCalls = 0;
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>()))
            .Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata => AccountMetadata(metadata.LogicalName),
                _ => throw new InvalidOperationException("Unexpected organization service request.")
            });
        var (manager, lease) = CreateManager(service.Object);
        var authority = CreateAuthority(manager.Object);

        await Assert.ThrowsAsync<LeavePersistenceContractException>(() => authority.ExecuteAsync(
            TenantId, transaction => { callbackCalls++; return transaction.TenantId; }, CancellationToken.None));

        Assert.Equal(0, callbackCalls);
        service.Verify(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        service.Verify(value => value.Execute(It.Is<ExecuteTransactionRequest>(request => request.Requests.Count > 0)), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>呼叫端已取消時，在建立 CRM lease 前退出且不呼叫 callback 或 SDK。</summary>
    [Fact]
    public async Task ExecuteAsync_PreCanceled_DoesNotAcquireLeaseOrCallSdk()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var (manager, lease) = CreateManager(service.Object);
        var authority = CreateAuthority(manager.Object);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        int callbackCalls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => authority.ExecuteAsync(
            TenantId, _ => { callbackCalls++; return 1; }, cancellation.Token));

        Assert.Equal(0, callbackCalls);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        service.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Never);
    }

    /// <summary>超過核定上限的交易必須在 IOrganizationService.Execute 前被拒絕，且不可拆分後提交。</summary>
    [Theory]
    [InlineData(901)]
    [InlineData(1116)]
    public void ExecuteBoundedTransaction_Over900_RejectsBeforeSdkCall(int requestCount)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var requests = CreateCreateRequests(requestCount);

        Assert.Throws<LeavePersistenceContractException>(() =>
            D365LeaveAuthority.ExecuteBoundedTransaction(service.Object, requests));

        service.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Never);
    }

    /// <summary>恰好 900 個 request 保持為唯一一筆原子交易，且只呼叫合成 SDK 一次。</summary>
    [Fact]
    public void ExecuteBoundedTransaction_At900_SubmitsExactlyOneAtomicRequest()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.Is<ExecuteTransactionRequest>(request =>
                request.Requests.Count == 900 && request.ReturnResponses == false)))
            .Returns(new ExecuteTransactionResponse());
        var requests = CreateCreateRequests(900);

        D365LeaveAuthority.ExecuteBoundedTransaction(service.Object, requests);

        service.Verify(value => value.Execute(It.Is<ExecuteTransactionRequest>(request =>
            request.Requests.Count == 900 && request.ReturnResponses == false)), Times.Once);
    }

    /// <summary>建立逐一擁有的合成 Create request，僅供容量守門測試且不接觸外部服務。</summary>
    private static OrganizationRequestCollection CreateCreateRequests(int count)
    {
        var requests = new OrganizationRequestCollection();
        for (var index = 0; index < count; index++)
            requests.Add(new CreateRequest { Target = new Entity("account") { ["name"] = $"合成-{index}" } });
        return requests;
    }

    /// <summary>子端 ManyToOne 與參照端 OneToMany 同時具有相同正式關聯身份時才接受明訂刪除限制。</summary>
    [Fact]
    public void RequireLookupRelationship_ValidDualEndpointAndDeleteRestriction_Accepts()
    {
        var relationship = Relationship(CascadeType.Restrict);
        var parent = ReferenceEntity([relationship]);
        var child = ReferencingEntity([Relationship(CascadeType.Restrict)]);

        D365LeaveSchema.RequireLookupRelationship(child, parent, "new_tenantid", CascadeType.Restrict);
    }

    /// <summary>差勤 Lookup 必須只有核定目標，不能因另含第二個實體目標而繞過關聯端點檢查。</summary>
    [Fact]
    public void RequireLookup_MultipleTargets_Rejects()
    {
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookup(
            LookupEntity("account", "contact"), "new_tenantid", "account", required: true));
        D365LeaveSchema.RequireLookup(LookupEntity("account"), "new_tenantid", "account", required: true);
    }

    /// <summary>缺任一端、重複、雙端身份／端點漂移或明訂刪除限制不符皆 fail closed。</summary>
    [Fact]
    public void RequireLookupRelationship_UnverifiedOrDriftedRelationship_Rejects()
    {
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict)]), ReferenceEntity([]), "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict)]),
            ReferenceEntity([Relationship(CascadeType.Restrict), Relationship(CascadeType.Restrict)]),
            "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict, referencedAttribute: "name")]),
            ReferenceEntity([Relationship(CascadeType.Restrict, referencedAttribute: "name")]),
            "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict, referencedEntity: "contact")]),
            ReferenceEntity([Relationship(CascadeType.Restrict, referencedEntity: "contact")]),
            "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict, relationshipId: Guid.Empty)]),
            ReferenceEntity([Relationship(CascadeType.Restrict, relationshipId: Guid.Empty)]),
            "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([]), ReferenceEntity([Relationship(CascadeType.Restrict)]),
            "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Restrict, relationshipId: Guid.Parse("44444444-4444-4444-8444-444444444444"))]),
            ReferenceEntity([Relationship(CascadeType.Restrict)]), "new_tenantid", CascadeType.Restrict));
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireLookupRelationship(
            ReferencingEntity([Relationship(CascadeType.Cascade)]), ReferenceEntity([Relationship(CascadeType.Cascade)]),
            "new_tenantid", CascadeType.Restrict));
    }

    /// <summary>只建立使用 synthetic service 的 authority，管理器與服務生命週期由單一測試案例擁有。</summary>
    private static D365LeaveAuthority CreateAuthority(IDataverseConnectionManager manager)
    {
        var deployment = new SchedulingOptions("GoodShepherd2", D365TenantApplicationAccountLookup.TestOrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        return new D365LeaveAuthority(manager, deployment, Mock.Of<IAccessPolicy>(MockBehavior.Strict), TimeProvider.System);
    }

    /// <summary>建立單一嚴格 lease，測試能分辨成功歸還及故障後歸還。</summary>
    private static (Mock<IDataverseConnectionManager> Manager, Mock<IClientLease> Lease) CreateManager(
        IOrganizationService service)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(service);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        return (manager, lease);
    }

    /// <summary>回傳完全符合固定測試組織的 WhoAmI 身分，避免 metadata 故障案例提前停在身分驗證。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
            ["UserId"] = ExpectedUserId,
            ["BusinessUnitId"] = ExpectedBusinessUnitId
        }
    };

    /// <summary>提供符合 Primary 欄名但錯誤 Ownership 的 Account metadata，精確注入第一個 schema gate 故障。</summary>
    private static RetrieveEntityResponse AccountMetadata(string logicalName)
    {
        var metadata = new EntityMetadata
        {
            LogicalName = logicalName,
            OwnershipType = OwnershipTypes.OrganizationOwned,
            IsAuditEnabled = new BooleanManagedProperty(false)
        };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), logicalName == "account" ? "accountid" : logicalName + "id");
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute), logicalName == "account" ? "name" : "new_name");
        SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        var response = new RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    /// <summary>SDK 以 getter-only metadata 屬性表達欄位定義，測試僅對合成物件寫入指定值。</summary>
    private static void SetMetadata(object target, string propertyName, object value) =>
        target.GetType().GetProperty(propertyName)!.SetValue(target, value);

    /// <summary>建立只含 Account 主鍵及參照端關聯的合成 metadata，不讀取其他組織或業務資料。</summary>
    private static EntityMetadata ReferenceEntity(OneToManyRelationshipMetadata[] relationships)
    {
        var metadata = new EntityMetadata { LogicalName = "account" };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "accountid");
        SetMetadata(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
        return metadata;
    }

    /// <summary>建立子實體 ManyToOne 投影，供雙端關聯缺失與身份漂移故障注入。</summary>
    private static EntityMetadata ReferencingEntity(OneToManyRelationshipMetadata[] relationships)
    {
        var metadata = new EntityMetadata { LogicalName = "new_leaveattachment" };
        SetMetadata(metadata, nameof(EntityMetadata.ManyToOneRelationships), relationships);
        return metadata;
    }

    /// <summary>建立具有明確必填等級與指定目標集合的合成 Lookup 欄位。</summary>
    private static EntityMetadata LookupEntity(params string[] targets)
    {
        var lookup = new LookupAttributeMetadata
        {
            LogicalName = "new_tenantid",
            Targets = targets,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };
        var metadata = new EntityMetadata { LogicalName = "new_leaveattachment" };
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[] { lookup });
        return metadata;
    }

    /// <summary>建立具正式關聯身份的合成一對多 metadata，供級聯／雙端故障向量使用。</summary>
    private static OneToManyRelationshipMetadata Relationship(CascadeType delete,
        string referencedAttribute = "accountid", string referencedEntity = "account", Guid? relationshipId = null) => new()
    {
        MetadataId = relationshipId ?? Guid.Parse("33333333-3333-4333-8333-333333333333"),
        SchemaName = "account_new_leaveattachment_new_tenantid",
        ReferencingEntity = "new_leaveattachment",
        ReferencingAttribute = "new_tenantid",
        ReferencedEntity = referencedEntity,
        ReferencedAttribute = referencedAttribute,
        CascadeConfiguration = new CascadeConfiguration { Delete = delete }
    };
}
