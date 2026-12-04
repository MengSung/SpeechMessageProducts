/*
 * 檔案整體說明
 * 目的與定位：在離線測試中驗證 G1-1 實機驗收的組織及已發佈中繼資料前置條件、精確清理範圍與重複鍵故障復原。
 * 主要流程：以兩個合成申請人同時送件競爭替代鍵，驗證完整實機流程能排空操作、版本條件刪除及讀回歸零。另以 SDK 替身回傳重複關聯資料列，核對清理範圍、正式 ID 與版本。
 * 故障注入：錯誤組織不查中繼資料；缺同意時間、索引未 Active 或未啟用資料列版本條件時拒絕通過。混入陌生申請人、交叉配對或缺資料列版本時，確認第一筆也尚未刪除。首筆刪除逾時或版本競爭均保留原例外，停止使用該 SDK。
 * 使用邊界與維護：所有列均為單案合成值。並行案例有單案期限，供兩筆送件與併行閘門使用，等待兩筆結束才清理。測試核對每筆租約均歸還，沒有遠端連線或跨案例資料。
 * 連線前置另以合成組態驗證同組來源與完整測試網址，任何錯配皆在建立 SDK 前拒絕。實機驗收由獨立的 LiveGS2 測試提供。
 */
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以嚴格 SDK 替身驗證失效索引與混合資料列時的清理行為。</summary>
public sealed class ApplicationLiveCleanupTests
{
    private const string EntityName = "new_tenantapplication";
    private const string Applicant = "U0123456789abcdef0123456789abcdef";
    private const string SecondApplicant = "Uabcdef0123456789abcdef0123456789";
    private const string Registration = "GS2T-synthetic";
    private const string Alternative = "GS2X-synthetic";
    private const string TestOrganizationUrl = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";
    private static readonly Guid TestOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>完整專案設定直接使用同一組身分；整組缺席時只取固定測試網址下的部署設定。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiveConnection_UsesOneApprovedCredentialSource(bool hasProjectPair)
    {
        var product = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrmConnection:Username"] = hasProjectPair ? "synthetic-project-user" : null,
            ["CrmConnection:Password"] = hasProjectPair ? "synthetic-project-password" : null
        }).Build();
        using var productOwner = (IDisposable)product;
        var deployment = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Deployment:Organizations:goodshepherd20:OrganizationUrl"] = TestOrganizationUrl,
            ["Deployment:Organizations:goodshepherd20:Username"] = "synthetic-deployment-user",
            ["Deployment:Organizations:goodshepherd20:Password"] = "synthetic-deployment-password"
        }).Build();
        using var deploymentOwner = (IDisposable)deployment;
        var result = ApplicationD365LiveTests.CreateConnectionConfiguration(product, deployment);
        using var resultOwner = (IDisposable)result;
        Assert.Equal(TestOrganizationUrl, result["CrmConnection:ServerUrl"]);
        Assert.Equal(hasProjectPair ? "synthetic-project-user" : "synthetic-deployment-user",
            result["CrmConnection:Username"]);
        Assert.Equal(hasProjectPair ? "synthetic-project-password" : "synthetic-deployment-password",
            result["CrmConnection:Password"]);
    }

    /// <summary>專案只提供一欄、部署網址錯配或部署身分欄位不全時拒絕，不拼接不同來源的身分。</summary>
    [Theory]
    [InlineData("partial-project")]
    [InlineData("wrong-host")]
    [InlineData("wrong-port")]
    [InlineData("partial-deployment")]
    public void LiveConnection_RejectsIncompleteOrForeignSettings(string fault)
    {
        var product = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrmConnection:Username"] = fault == "partial-project" ? "synthetic-project-user" : null
        }).Build();
        using var productOwner = (IDisposable)product;
        string url = fault switch
        {
            "wrong-host" => "https://foreign.example/XRMServices/2011/Organization.svc",
            "wrong-port" => "https://goodshepherd20.speechmessage.com.tw:9443/XRMServices/2011/Organization.svc",
            _ => TestOrganizationUrl
        };
        var deployment = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Deployment:Organizations:goodshepherd20:OrganizationUrl"] = url,
            ["Deployment:Organizations:goodshepherd20:Username"] = "synthetic-deployment-user",
            ["Deployment:Organizations:goodshepherd20:Password"] = fault == "partial-deployment" ? null : "synthetic-password"
        }).Build();
        using var deploymentOwner = (IDisposable)deployment;

        Assert.Throws<InvalidOperationException>(() => ApplicationD365LiveTests.CreateConnectionConfiguration(product, deployment));
    }

    /// <summary>
    /// 執行實機案例的完整送件與清理流程，確認兩次競爭寫入分屬不同申請人。兩次預查均取得空快照後才繼續。
    /// 模擬提交後回覆遺失時保留原逾時，兩種路徑均須使用版本條件清理且歸還全部租約。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundTrip_ConcurrentCreates_AlwaysDrainsAndCleansUp(bool loseCreateResponse)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var bothReadOpenGuard = new Barrier(2);
        var gate = new object();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var timeout = new TimeoutException("Synthetic lost create response.");
        var competingApplicants = new List<string>();
        Entity? stored = null;
        int guardReads = 0, attempts = 0, deletes = 0, acquired = 0, released = 0, faulted = 0;
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            Assert.Equal(EntityName, query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_product" &&
                condition.Operator == ConditionOperator.Equal && condition.Values.SequenceEqual(["GoodShepherd2"]));
            var filter = Assert.Single(query.Criteria.Conditions, condition => condition.AttributeName != "new_product");
            Entity? snapshot;
            lock (gate) snapshot = stored;
            // 先擷取兩筆預查的結果，再放行兩個寫入者。重複鍵後的查詢不經此併行閘門。
            if (filter.AttributeName == "new_openguard" && Interlocked.Increment(ref guardReads) <= 2)
            {
                Assert.Null(snapshot);
                bothReadOpenGuard.SignalAndWait(deadline.Token);
            }
            Assert.True(filter.Operator is ConditionOperator.Equal or ConditionOperator.In);
            return snapshot is not null && filter.Values.Contains(snapshot.GetAttributeValue<string>(filter.AttributeName))
                ? new EntityCollection([snapshot]) : new EntityCollection();
        });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            lock (gate)
            {
                attempts++;
                if (attempts <= 2)
                    competingApplicants.Add(row.GetAttributeValue<string>("new_applicantlineid"));
                if (stored is not null)
                {
                    Assert.True(row["new_correlationid"].Equals(stored["new_correlationid"]) ||
                        row["new_openguard"].Equals(stored["new_openguard"]));
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060892) });
                }
                row.RowVersion = "42";
                stored = row;
                if (loseCreateResponse) throw timeout;
                return row.Id;
            }
        });
        sdk.Setup(service => service.Execute(It.IsAny<DeleteRequest>())).Returns((OrganizationRequest command) =>
        {
            var request = Assert.IsType<DeleteRequest>(command);
            lock (gate)
            {
                Assert.NotNull(stored);
                Assert.Equal(stored.Id, request.Target.Id);
                Assert.Equal(stored.RowVersion, request.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
                Assert.Equal(acquired, released + 1);
                stored = null;
                deletes++;
            }
            return new DeleteResponse();
        });
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref acquired);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(sdk.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => Interlocked.Increment(ref faulted));
            lease.Setup(value => value.Dispose()).Callback(() => Interlocked.Increment(ref released));
            return lease.Object;
        });

        var failure = await Record.ExceptionAsync(() => ApplicationD365LiveTests.RunRoundTripAsync(manager.Object, deadline.Token));

        if (loseCreateResponse) Assert.Same(timeout, failure);
        else Assert.Null(failure);
        Assert.Equal(loseCreateResponse ? 2 : 4, attempts);
        Assert.Equal(2, competingApplicants.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(loseCreateResponse ? 1 : 0, faulted);
        Assert.Equal(1, deletes);
        Assert.Null(stored);
        Assert.Equal(acquired, released);
    }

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
        Entity third = Candidate(other, SecondApplicant, Registration);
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

        ApplicationD365LiveTests.CleanupCandidates(sdk.Object, (correlation, Applicant), (other, SecondApplicant), Registration,
            Alternative, CancellationToken.None);

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Exactly(2));
        sdk.Verify(service => service.Execute(It.IsAny<DeleteRequest>()), Times.Exactly(3));
        sdk.Verify(service => service.Delete(EntityName, It.IsAny<Guid>()), Times.Never);
    }

    /// <summary>注入陌生申請人或另一筆合成申請人的身分。即使關聯在查詢範圍內，也須在刪除前拒絕整批。</summary>
    [Theory]
    [InlineData("Uffffffffffffffffffffffffffffffff")]
    [InlineData(Applicant)]
    public void Cleanup_MismatchedApplicant_RefusesAllDeletes(string unexpectedApplicant)
    {
        Guid correlation = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([Candidate(correlation, Applicant, Registration),
                Candidate(other, unexpectedApplicant, Registration)]));

        Assert.Throws<InvalidDataException>(() => ApplicationD365LiveTests.CleanupCandidates(sdk.Object,
            (correlation, Applicant), (other, SecondApplicant), Registration, Alternative, CancellationToken.None));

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
        Entity second = Candidate(other, SecondApplicant, Registration);
        second.RowVersion = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([first, second]));

        Assert.Throws<InvalidDataException>(() => ApplicationD365LiveTests.CleanupCandidates(
            sdk.Object, (correlation, Applicant), (other, SecondApplicant), Registration, Alternative, CancellationToken.None));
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
        Entity second = Candidate(other, SecondApplicant, Registration);
        Exception failure = timeout ? new TimeoutException("Synthetic delete timeout.") :
            new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060882) });
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(q => MatchesScope(q, correlation, other))))
            .Returns(new EntityCollection([first, second]));
        sdk.Setup(service => service.Execute(It.Is<DeleteRequest>(request => request.Target.Id == first.Id)))
            .Throws(failure);

        Assert.Same(failure, Record.Exception(() => ApplicationD365LiveTests.CleanupCandidates(
            sdk.Object, (correlation, Applicant), (other, SecondApplicant), Registration, Alternative, CancellationToken.None)));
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
