/*
 * 檔案整體說明
 * 目的與定位：在離線測試中驗證 G1-1 實機驗收的組織及已發佈中繼資料前置條件、精確清理範圍與重複鍵故障復原。
 * 主要流程：SDK 替身回傳同關聯的不同資料列，核對查詢範圍、逐筆正式 ID 及版本條件刪除，最後確認歸零。
 * 故障注入：錯誤組織不查中繼資料；缺同意時間、索引未 Active 或未啟用資料列版本條件時拒絕通過。混入另一申請人或缺資料列版本時，確認第一筆也尚未刪除。首筆刪除逾時或版本競爭均保留原例外，停止使用該 SDK。
 * 使用邊界與維護：所有列均為單案合成值，SDK 只由測試借用，沒有遠端連線、背景工作、
 * 資料層快取或長期資源。實機驗收由獨立的 LiveGS2 測試提供。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以嚴格 SDK 替身驗證失效索引與混合資料列時的清理行為。</summary>
public sealed class ApplicationLiveCleanupTests
{
    private const string EntityName = "new_tenantapplication";
    private const string Applicant = "U0123456789abcdef0123456789abcdef";
    private const string Registration = "GS2T-synthetic";
    private const string Alternative = "GS2X-synthetic";
    private static readonly Guid TestOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>組織 ID 不符時只允許核身呼叫，禁止讀取中繼資料或進入送件驗證。</summary>
    [Fact]
    public void Preflight_DifferentOrganizationStopsBeforeMetadata()
    {
        var sdk = OrganizationSdk(Guid.NewGuid());

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ApplicationD365LiveTests.VerifyPublishedMetadata(
            sdk.Object, CancellationToken.None));

        sdk.Verify(service => service.Execute(It.IsAny<RetrieveEntityRequest>()), Times.Never);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>只讀已發布欄位與鍵，並確認清理可使用資料列版本條件。任一缺失都拒絕進入送件。</summary>
    [Theory]
    [InlineData(true, EntityKeyIndexStatus.Active, true, true)]
    [InlineData(false, EntityKeyIndexStatus.Active, true, false)]
    [InlineData(true, EntityKeyIndexStatus.Pending, true, false)]
    [InlineData(true, EntityKeyIndexStatus.Active, false, false)]
    [InlineData(true, EntityKeyIndexStatus.Active, null, false)]
    public void Preflight_RequiresConsentTimeActiveKeysAndConditionalCleanup(bool consentPresent,
        EntityKeyIndexStatus keyStatus, bool? optimisticConcurrency, bool ready)
    {
        var sdk = OrganizationSdk(TestOrganizationId);
        var metadata = new EntityMetadata { LogicalName = EntityName };
        SetMetadata(metadata, "IsOptimisticConcurrencyEnabled", optimisticConcurrency);
        var attributes = new List<AttributeMetadata>
        {
            new StringAttributeMetadata { LogicalName = "new_orgaddress" },
            new IntegerAttributeMetadata { LogicalName = "new_estimatedmembercount" },
            new IntegerAttributeMetadata { LogicalName = "new_reviewversion" }
        };
        if (consentPresent)
            attributes.Add(new DateTimeAttributeMetadata
            {
                LogicalName = "new_consenton", DateTimeBehavior = DateTimeBehavior.UserLocal, Format = DateTimeFormat.DateAndTime
            });
        SetMetadata(metadata, "Attributes", attributes.ToArray());
        SetMetadata(metadata, "Keys", new EntityKeyMetadata[]
        {
            Key("new_ak_tenantapplication_correlation", "new_correlationid", EntityKeyIndexStatus.Active),
            Key("new_ak_tenantapplication_openguard", "new_openguard", keyStatus)
        });
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request => request.LogicalName == EntityName &&
                !request.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });

        if (ready) ApplicationD365LiveTests.VerifyPublishedMetadata(sdk.Object, CancellationToken.None);
        else Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ApplicationD365LiveTests.VerifyPublishedMetadata(
            sdk.Object, CancellationToken.None));
        sdk.Verify(service => service.Execute(It.IsAny<RetrieveEntityRequest>()), Times.Once);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>建立只允許查本次合成組織身分的 SDK，真實驗收仍使用固定測試環境。</summary>
    private static Mock<IOrganizationService> OrganizationSdk(Guid organizationId)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>()))
            .Returns(new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { UniqueName = "goodshepherd20", OrganizationId = organizationId } }
            });
        return sdk;
    }

    /// <summary>依兩個核定欄位建立合成索引，狀態可由案例指定以重現未就緒。</summary>
    private static EntityKeyMetadata Key(string name, string secondaryField, EntityKeyIndexStatus status)
    {
        var key = new EntityKeyMetadata { LogicalName = name, KeyAttributes = ["new_product", secondaryField] };
        SetMetadata(key, "EntityKeyIndexStatus", status);
        return key;
    }

    /// <summary>設定正常由 SDK 資料層填入的唯讀屬性。套件契約若變動，測試須明確失敗。</summary>
    private static void SetMetadata<T>(object target, string propertyName, T value) =>
        (target.GetType().GetProperty(propertyName) ?? throw new InvalidOperationException("Synthetic metadata property is missing."))
        .SetValue(target, value);

    /// <summary>在同一關聯上注入兩個不同正式 ID，確認各刪除一次且讀回歸零。</summary>
    [Fact]
    public void Cleanup_DuplicateCorrelation_ClearsOnlyThisRun()
    {
        Guid correlation = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        Entity first = Candidate(correlation, Applicant, Registration);
        Entity duplicate = Candidate(correlation, Applicant, Alternative);
        Entity third = Candidate(other, Applicant, Registration);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var sequence = new MockSequence();
        sdk.InSequence(sequence).Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(
            q => MatchesScope(q, correlation, other)))).Returns(new EntityCollection([first, duplicate, third]));
        foreach (Entity row in new[] { first, duplicate, third })
            sdk.InSequence(sequence).Setup(service => service.Execute(It.Is<DeleteRequest>(request =>
                request.Target.Id == row.Id && request.Target.LogicalName == EntityName &&
                request.Target.RowVersion == row.RowVersion &&
                request.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches)))
                .Returns(new DeleteResponse());
        sdk.InSequence(sequence).Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(
            q => MatchesScope(q, correlation, other)))).Returns(new EntityCollection());

        ApplicationD365LiveTests.CleanupCandidates(sdk.Object, correlation, other, Applicant, Registration,
            Alternative, CancellationToken.None);

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Exactly(2));
        sdk.Verify(service => service.Execute(It.IsAny<DeleteRequest>()), Times.Exactly(3));
        sdk.Verify(service => service.Delete(EntityName, It.IsAny<Guid>()), Times.Never);
    }

    /// <summary>注入另一申請人，即使其關聯合乎查詢條件，仍在任何刪除前拒絕整批。</summary>
    [Fact]
    public void Cleanup_ForeignApplicant_RefusesAllDeletes()
    {
        Guid correlation = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([Candidate(correlation, Applicant, Registration),
                Candidate(other, "Uffffffffffffffffffffffffffffffff", Registration)]));

        Assert.Throws<InvalidDataException>(() => ApplicationD365LiveTests.CleanupCandidates(sdk.Object, correlation, other,
            Applicant, Registration, Alternative, CancellationToken.None));

        sdk.Verify(service => service.Delete(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never);
        sdk.Verify(service => service.Execute(It.IsAny<DeleteRequest>()), Times.Never);
    }

    /// <summary>第二筆沒有資料列版本，連第一筆也不得先刪。</summary>
    [Fact]
    public void Cleanup_MissingRowVersion_RefusesAllDeletes()
    {
        Guid correlation = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        Entity first = Candidate(correlation, Applicant, Registration);
        Entity second = Candidate(other, Applicant, Registration);
        second.RowVersion = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([first, second]));

        Assert.Throws<InvalidDataException>(() => ApplicationD365LiveTests.CleanupCandidates(
            sdk.Object, correlation, other, Applicant, Registration, Alternative, CancellationToken.None));
        sdk.Verify(service => service.Execute(It.IsAny<DeleteRequest>()), Times.Never);
        sdk.Verify(service => service.Delete(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never);
    }

    /// <summary>首筆刪除逾時或遭資料列版本競爭拒絕時，保留原例外且不使用 SDK 進行剩餘刪除。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleanup_DeleteFault_DoesNotReuseSdk(bool timeout)
    {
        Guid correlation = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        Entity first = Candidate(correlation, Applicant, Registration);
        Entity second = Candidate(other, Applicant, Registration);
        Exception failure = timeout ? new TimeoutException("Synthetic delete timeout.") :
            new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) });
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([first, second]));
        sdk.Setup(service => service.Execute(It.Is<DeleteRequest>(request => request.Target.Id == first.Id)))
            .Throws(failure);

        Assert.Same(failure, Record.Exception(() => ApplicationD365LiveTests.CleanupCandidates(
            sdk.Object, correlation, other, Applicant, Registration, Alternative, CancellationToken.None)));
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Once);
        sdk.Verify(service => service.Execute(It.Is<DeleteRequest>(request => request.Target.Id == second.Id)), Times.Never);
    }

    /// <summary>核對只查固定實體和產品、兩個預先簽發的關聯及所需欄位的有界查詢。</summary>
    private static bool MatchesScope(QueryExpression query, Guid correlation, Guid other) =>
        query.EntityName == EntityName && query.TopCount == 4 && query.Criteria.Conditions.Count == 2 &&
        query.Criteria.Conditions.Any(c => c.AttributeName == "new_product" && c.Operator == ConditionOperator.Equal &&
            c.Values.SequenceEqual(["GoodShepherd2"])) &&
        query.Criteria.Conditions.Any(c => c.AttributeName == "new_correlationid" && c.Operator == ConditionOperator.In &&
            c.Values.SequenceEqual([correlation.ToString("D"), other.ToString("D")]));

    /// <summary>建立具有獨立資料列 ID 的合成清理候選。</summary>
    private static Entity Candidate(Guid correlation, string applicant, string registration) =>
        new(EntityName, Guid.NewGuid())
        {
            RowVersion = "42",
            ["new_product"] = "GoodShepherd2",
            ["new_correlationid"] = correlation.ToString("D"),
            ["new_applicantlineid"] = applicant,
            ["new_registrationno"] = registration
        };
}
