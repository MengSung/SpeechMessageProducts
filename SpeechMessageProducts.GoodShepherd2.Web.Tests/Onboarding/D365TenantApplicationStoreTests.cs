/*
檔案整體說明
目的與定位：驗證 G1-1／G1-2 D365TenantApplicationStore 對 new_tenantapplication 的欄位映射、申請內容版本、核驗 audit、RowVersion CAS、替代鍵衝突分類與 SDK lease 生命週期。
主要流程：直接呼叫真實 adapter，底層只使用 strict 合成 IOrganizationService、IDataverseConnectionManager 與 IClientLease，不啟動第二套 DI 或真正 D365 連線；SDK Entity 的 RowVersion 必須精確投影為 Core CAS token，核驗 JSON 同時驗證舊格式讀取及新版完整 audit round-trip。
故障注入與決定性斷言：Create 成功驗正式欄位和值；已知 duplicate-key fault 透過兩個精確查詢分類；注入未知 fault 後驗原例外身分、MarkFaulted 和 Dispose 各一次；驗證更新 request 的 RowVersion、核驗／審核欄位與產品範圍，版本衝突不得寫入或標記成功。
資源與隔離：每案持有獨立 SDK mocks、lease 與 adapter；manager 不由 store 處置，lease 每次 operation 結束確定歸還。測試不連 D365、SQL、LINE 或金流，假層結果不代表 schema/alternate-key 實機 readback。
*/
using System;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護 D365 onboarding adapter 的 schema mapping、資料庫唯一鍵回讀及資源歸還契約。</summary>
public sealed class D365TenantApplicationStoreTests
{
    private static readonly DateTime ConsentTime = new(2026, 12, 4, 2, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ApplicationId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid CorrelationId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");

    /// <summary>正常 Create 寫入核定欄位與伺服器起始審核版本，並歸還唯一 lease 而不處置 manager。</summary>
    [Fact]
    public async Task CreateIfAbsent_MapsFieldsAndReleasesLease()
    {
        Entity? created = null;
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity entity) =>
        {
            created = entity;
            return entity.Id;
        });
        var owned = CreateStore(organization.Object);

        var result = await owned.Store.CreateIfAbsentAsync(CreateApplication(), CancellationToken.None);

        Assert.Equal(ApplicationStoreCreateDisposition.Created, result.Disposition);
        Assert.NotNull(created);
        Assert.Equal("new_tenantapplication", created!.LogicalName);
        Assert.Equal(ApplicationId, created.Id);
        Assert.Equal("GoodShepherd2", created.GetAttributeValue<string>("new_product"));
        Assert.Equal(CorrelationId.ToString("D"), created.GetAttributeValue<string>("new_correlationid"));
        Assert.Equal("GS2-20261204020000-AB12CD34", created.GetAttributeValue<string>("new_name"));
        Assert.Equal("恩典教會", created.GetAttributeValue<string>("new_orgname"));
        Assert.Equal("台北市中正區測試路 1 號", created.GetAttributeValue<string>("new_orgaddress"));
        Assert.Equal(120, created.GetAttributeValue<int>("new_estimatedmembercount"));
        Assert.Equal("12345678", created.GetAttributeValue<string>("new_taxid"));
        Assert.False(created.Attributes.ContainsKey("new_registrationno"));
        Assert.Equal("U_verified", created.GetAttributeValue<string>("new_applicantlineid"));
        Assert.Equal(100000001, created.GetAttributeValue<OptionSetValue>("new_appstatus").Value);
        Assert.Equal(ConsentTime, created.GetAttributeValue<DateTime>("new_consenton"));
        Assert.Equal("taxid:12345678", created.GetAttributeValue<string>("new_openguard"));
        Assert.Equal(1, created.GetAttributeValue<int>("new_reviewversion"));
        Assert.Equal(0, owned.Counts.Faulted);
        Assert.Equal(1, owned.Counts.Disposed);
        owned.Manager.Verify(manager => manager.Dispose(), Times.Never);
    }

    /// <summary>SDK 已確認 Create 後 caller token 才取消，不得把已提交 row 誤報成未寫入。</summary>
    [Fact]
    public async Task CreateIfAbsent_CallerCancelsAfterConfirmedCreate_ReturnsCommittedResult()
    {
        using var cancellation = new CancellationTokenSource();
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity entity) =>
        {
            cancellation.Cancel();
            return entity.Id;
        });
        var owned = CreateStore(organization.Object);

        var result = await owned.Store.CreateIfAbsentAsync(CreateApplication(), cancellation.Token);

        Assert.Equal(ApplicationStoreCreateDisposition.Created, result.Disposition);
        Assert.Equal(ApplicationId, result.Application.Id);
        Assert.Equal(0, owned.Counts.Faulted);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>舊案件在 CR-A-001 新增欄位前建立，readback 缺值仍能參與冪等與案件遮罩判斷。</summary>
    [Fact]
    public async Task FindByCorrelation_LegacyRowWithoutAddedFields_PreservesNulls()
    {
        var legacy = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        legacy.Attributes.Remove("new_orgaddress");
        legacy.Attributes.Remove("new_estimatedmembercount");
        legacy.Attributes.Remove("new_reviewversion");
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection([legacy]));
        var owned = CreateStore(organization.Object);

        var row = await owned.Store.FindByCorrelationIdAsync("GoodShepherd2", CorrelationId, CancellationToken.None);

        Assert.NotNull(row);
        Assert.Null(row!.OrganizationAddress);
        Assert.Null(row.EstimatedMemberCount);
        Assert.Null(row.ReviewVersion);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>申請讀取保留同意時間及 RowVersion，G1-2 的決定欄位尚未部署時也能查詢。</summary>
    [Fact]
    public async Task FindByCorrelation_ProjectsRowVersionForReviewCas()
    {
        var row = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        row.RowVersion = "7349281";
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase request) =>
            {
                var query = Assert.IsType<QueryExpression>(request);
                Assert.Contains("new_consenton", query.ColumnSet.Columns);
                Assert.DoesNotContain("new_verifiedby", query.ColumnSet.Columns);
                Assert.DoesNotContain("new_verifiedon", query.ColumnSet.Columns);
                Assert.DoesNotContain("new_rejectreason", query.ColumnSet.Columns);
                return new EntityCollection([row]);
            });
        var owned = CreateStore(organization.Object);

        TenantApplication? application = await owned.Store.FindByCorrelationIdAsync(
            "GoodShepherd2", CorrelationId, CancellationToken.None);

        Assert.NotNull(application);
        Assert.Equal("7349281", application!.Version);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>讀回伺服器審核內容版本及逐項核驗 audit，供已驗 F9 建卡與 CAS 重播判斷；不依賴 D365 網路。</summary>
    [Fact]
    public async Task FindById_ProjectsReviewVersionAndVerificationAudit()
    {
        var row = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        row.RowVersion = "7349282";
        row["new_verifychecklist"] = """{"identityAndNameVerified":true,"publicPhoneCallbackVerified":false,"authorizedRepresentativeDeclared":false,"identityAudit":{"eventId":"cccccccc-cccc-4ccc-8ccc-cccccccccccc","revision":1,"operatorLineUserId":"Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","recordedAtUtc":"2026-12-04T02:01:02+00:00"},"callbackAudit":null,"representativeAudit":null}""";
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase query) => new EntityCollection([row]));
        var owned = CreateStore(organization.Object);

        TenantApplication? application = await owned.Store.FindByIdAsync("GoodShepherd2", ApplicationId, CancellationToken.None);

        Assert.NotNull(application);
        Assert.Equal(1, application!.ReviewVersion);
        Assert.Equal("7349282", application.Version);
        Assert.True(application.VerificationChecklist.IdentityAndNameVerified);
        Assert.Equal("cccccccc-cccc-4ccc-8ccc-cccccccccccc", application.VerificationChecklist.IdentityAudit!.EventId);
        Assert.Equal(1, application.VerificationChecklist.IdentityAudit.Revision);
        Assert.Equal("Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", application.VerificationChecklist.IdentityAudit.OperatorLineUserId);
        Assert.Equal(new DateTimeOffset(ConsentTime.AddMinutes(1).AddSeconds(2)), application.VerificationChecklist.IdentityAudit.RecordedAtUtc);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>核驗 CAS 僅寫入伺服器候選及資料列 RowVersion，並保存 event ID、序號、核驗者與 UTC 時間。</summary>
    [Fact]
    public async Task TryUpdateVerification_UsesRowVersionAndPersistsAudit()
    {
        var row = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        row.RowVersion = "7349283";
        Entity? updated = null;
        UpdateRequest? updateRequest = null;
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection([row]));
        organization.Setup(service => service.Execute(It.Is<OrganizationRequest>(request => request is UpdateRequest)))
            .Returns((OrganizationRequest request) =>
            {
                var update = Assert.IsType<UpdateRequest>(request);
                updateRequest = update;
                updated = update.Target;
                return new UpdateResponse();
            });
        var owned = CreateStore(organization.Object);
        var audit = new VerificationAudit("dddddddd-dddd-4ddd-8ddd-dddddddddddd", 1,
            "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new DateTimeOffset(ConsentTime.AddMinutes(2)));
        var checklist = new VerificationChecklist(identityAndNameVerified: true, identityAudit: audit);
        var mutation = new VerificationMutation(ApplicationId, "7349283", 1,
            VerificationItem.IdentityAndName, 0, checklist);

        bool changed = await owned.Store.TryUpdateVerificationAsync(mutation, CancellationToken.None);

        Assert.True(changed);
        Assert.NotNull(updated);
        Assert.NotNull(updateRequest);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, updateRequest!.ConcurrencyBehavior);
        Assert.Equal("7349283", updated!.RowVersion);
        Assert.Equal(ApplicationId, updated.Id);
        Assert.False(updated.Attributes.ContainsKey("new_reviewversion"));
        Assert.Equal("{\"identityAndNameVerified\":true,\"publicPhoneCallbackVerified\":false,\"authorizedRepresentativeDeclared\":false,\"identityAudit\":{\"eventId\":\"dddddddd-dddd-4ddd-8ddd-dddddddddddd\",\"revision\":1,\"operatorLineUserId\":\"Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"recordedAtUtc\":\"2026-12-04T02:02:00+00:00\"},\"callbackAudit\":null,\"representativeAudit\":null}",
            updated.GetAttributeValue<string>("new_verifychecklist"));
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>核准 CAS 同時保存狀態、權威審核 audit、結案 guard 與 checklist，不改變建卡內容版本。</summary>
    [Fact]
    public async Task TryUpdateReview_PersistsReviewAuditAndClosedGuard()
    {
        var row = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        row.RowVersion = "7349284";
        row["new_verifychecklist"] = "{\"identityAndNameVerified\":true,\"publicPhoneCallbackVerified\":true,\"authorizedRepresentativeDeclared\":true}";
        Entity? updated = null;
        UpdateRequest? updateRequest = null;
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection([row]));
        organization.Setup(service => service.Execute(It.Is<OrganizationRequest>(request => request is UpdateRequest)))
            .Returns((OrganizationRequest request) =>
            {
                var update = Assert.IsType<UpdateRequest>(request);
                updateRequest = update;
                updated = update.Target;
                return new UpdateResponse();
            });
        var owned = CreateStore(organization.Object);
        var mutation = new ReviewMutation(ApplicationId, "7349284", ApplicationStatus.Submitted,
            ApplicationStatus.Approved, new VerificationChecklist(true, true, true), Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"),
            new DateTimeOffset(ConsentTime.AddMinutes(3)), null);

        bool changed = await owned.Store.TryUpdateReviewAsync(mutation, CancellationToken.None);

        Assert.True(changed);
        Assert.NotNull(updated);
        Assert.NotNull(updateRequest);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, updateRequest!.ConcurrencyBehavior);
        Assert.Equal("7349284", updated!.RowVersion);
        Assert.False(updated.Attributes.ContainsKey("new_reviewversion"));
        Assert.Equal(100000003, updated.GetAttributeValue<OptionSetValue>("new_appstatus").Value);
        Assert.Equal("taxid:12345678", updated.GetAttributeValue<string>("new_openguard"));
        Assert.Equal("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee", updated.GetAttributeValue<string>("new_verifiedby"));
        Assert.Equal(ConsentTime.AddMinutes(3), updated.GetAttributeValue<DateTime>("new_verifiedon"));
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>SDK RowVersion conflict是預期 CAS 失敗；不得把它標為成功或重送無條件更新。</summary>
    [Fact]
    public async Task TryUpdateVerification_RowVersionConflict_ReturnsFalseAndReleasesLease()
    {
        var row = CreateEntity(ApplicationId, CorrelationId.ToString("D"), "taxid:12345678");
        row.RowVersion = "7349285";
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection([row]));
        organization.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Throws(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147088254 }, "version mismatch"));
        var owned = CreateStore(organization.Object);
        var mutation = new VerificationMutation(ApplicationId, "7349284", 1, VerificationItem.IdentityAndName,
            0, new VerificationChecklist(true, identityAudit: new VerificationAudit("line-event", 1,
                "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new DateTimeOffset(ConsentTime))));

        bool changed = await owned.Store.TryUpdateVerificationAsync(mutation, CancellationToken.None);

        Assert.False(changed);
        Assert.Equal(0, owned.Counts.Faulted);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>duplicate error 只有精確讀回 openGuard row 才回傳衝突且保留完整內部案件供 Core 遮罩。</summary>
    [Fact]
    public async Task CreateIfAbsent_OpenGuardDuplicate_ReadsBackExactRow()
    {
        var existing = CreateEntity(Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc"),
            Guid.NewGuid().ToString("D"), "taxid:12345678", "GS2-20261204020000-XY98ZT76");
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.Create(It.IsAny<Entity>())).Throws(DuplicateKeyFault(unchecked((int)0x80060892)));
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var expression = Assert.IsType<QueryExpression>(query);
            return HasCondition(expression, "new_openguard", "taxid:12345678")
                ? new EntityCollection([existing])
                : new EntityCollection();
        });
        var owned = CreateStore(organization.Object);

        var result = await owned.Store.CreateIfAbsentAsync(CreateApplication(), CancellationToken.None);

        Assert.Equal(ApplicationStoreCreateDisposition.OpenGuardConflict, result.Disposition);
        Assert.Equal(existing.Id, result.Application.Id);
        Assert.Equal(0, owned.Counts.Faulted);
        Assert.Equal(1, owned.Counts.Disposed);
    }

    /// <summary>未知 SDK fault 保留原例外身分、標記 lease 不可重用並確定歸還。</summary>
    [Fact]
    public async Task CreateIfAbsent_UnknownFault_PreservesExceptionAndReleasesFaultedLease()
    {
        var fault = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040201) }, "synthetic fault");
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.Create(It.IsAny<Entity>())).Throws(fault);
        var owned = CreateStore(organization.Object);

        var actual = await Assert.ThrowsAsync<FaultException<OrganizationServiceFault>>(
            () => owned.Store.CreateIfAbsentAsync(CreateApplication(), CancellationToken.None));

        Assert.Same(fault, actual);
        Assert.Equal(1, owned.Counts.Faulted);
        Assert.Equal(1, owned.Counts.Disposed);
        organization.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
    }

    /// <summary>建立每案獨有的 manager/lease；測試結束由案例斷言 Dispose 次數。</summary>
    private static (D365TenantApplicationStore Store, Mock<IDataverseConnectionManager> Manager,
        LifecycleCounts Counts) CreateStore(IOrganizationService organization)
    {
        var counts = new LifecycleCounts();
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(organization);
        lease.Setup(value => value.MarkFaulted()).Callback(counts.MarkFaulted);
        lease.Setup(value => value.Dispose()).Callback(counts.MarkDisposed);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        return (new D365TenantApplicationStore(manager.Object), manager, counts);
    }

    /// <summary>由每一測試自行擁有的計數值追蹤 fault/Dispose，不依賴跨案例靜態狀態。</summary>
    private sealed class LifecycleCounts
    {
        private int faulted;
        private int disposed;
        /// <summary>本 lease 被標記不可重用次數。</summary>
        public int Faulted => Volatile.Read(ref faulted);
        /// <summary>本 lease 確定歸還次數。</summary>
        public int Disposed => Volatile.Read(ref disposed);
        /// <summary>Mock MarkFaulted callback。</summary>
        public void MarkFaulted() => Interlocked.Increment(ref faulted);
        /// <summary>Mock Dispose callback。</summary>
        public void MarkDisposed() => Interlocked.Increment(ref disposed);
    }

    /// <summary>建立合法 Core 純值候選。</summary>
    private static TenantApplication CreateApplication()
    {
        var guard = OpenGuard.ForOpenApplication("12345678", null);
        return new TenantApplication(ApplicationId, "GoodShepherd2", CorrelationId,
            "GS2-20261204020000-AB12CD34", "恩典教會", "台北市中正區測試路 1 號", 120, "12345678", null,
            "申請人甲", "0912345678", null, "U_verified", ApplicationStatus.Submitted,
            new VerificationChecklist(), new ApplicationConsent("v1", ConsentTime), guard, reviewVersion: 1);
    }

    /// <summary>建立型別與欄位固定的 fake SDK 投影。</summary>
    private static Entity CreateEntity(Guid id, string correlationId, string openGuard,
        string caseNumber = "GS2-20261204020000-AB12CD34") => new("new_tenantapplication", id)
    {
        ["new_product"] = "GoodShepherd2",
        ["new_correlationid"] = correlationId,
        ["new_name"] = caseNumber,
        ["new_orgname"] = "恩典教會",
        ["new_orgaddress"] = "台北市中正區測試路 1 號",
        ["new_estimatedmembercount"] = 120,
        ["new_taxid"] = "12345678",
        ["new_contactname"] = "申請人甲",
        ["new_contactphone"] = "0912345678",
        ["new_applicantlineid"] = "U_verified",
        ["new_appstatus"] = new OptionSetValue(100000001),
        ["new_reviewversion"] = 1,
        ["new_verifychecklist"] = "{\"identityAndNameVerified\":false,\"publicPhoneCallbackVerified\":false,\"authorizedRepresentativeDeclared\":false}",
        ["new_consentversion"] = "v1",
        ["new_consenton"] = ConsentTime,
        ["new_openguard"] = openGuard
    };

    /// <summary>只以 QueryExpression 固定條件確認 alternate-key 查詢命中，不讀顯示文字。</summary>
    private static bool HasCondition(QueryExpression query, string attribute, object value) =>
        query.Criteria.Conditions.Any(condition => condition.AttributeName == attribute &&
            condition.Operator == ConditionOperator.Equal && condition.Values.Count == 1 &&
            Equals(condition.Values[0], value));

    /// <summary>建立不含真實資料的 synthetic duplicate-key SDK fault。</summary>
    private static FaultException<OrganizationServiceFault> DuplicateKeyFault(int errorCode) =>
        new(new OrganizationServiceFault { ErrorCode = errorCode }, "synthetic duplicate fault");
}
