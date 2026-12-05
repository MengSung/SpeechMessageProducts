/*
 * 檔案整體說明
 * 目的與定位：G1-2 簽章正確的測試回呼完成後，由 Review_SignedPostbackSimulation_Readback 驗證同案的 F9 決定、
 * 案件核准及 CX-001 以 C-041 建立的唯一帳戶。模擬封包須由受控測試流程在外部送入產品 Webhook。
 * 主要流程：讀取本輪案件、帳戶、營運人員及 UTC 起點，借 D365、LINE 鎖並在短期 SDK 租約內核對測試組織。
 * 依正式主鍵讀案、依 F9 完整鍵讀決定，再依案件 Lookup 讀回唯一測試帳戶。查無、重複或身分不符都拒絕確認。
 * 使用邊界與維護：不送出、重播或建造回呼、不變更帳戶或旗標，不讀 LINE 憑證、簽章、審核權杖或完整個資。
 * 只接受受限測試交接及線 A 的 g101–g199。保留、確認及清理由 F12 原清冊所有者負責。
 * 資源與驗證：同步 SDK 操作須在呼叫前後檢查取消，由租約等待傳輸結束後歸還。測試輸出僅有固定階段與結果。
 * 合成測試注入舊裁決、異案件、異操作人員及多筆帳戶，驗證拒絕及零寫入。實機仍須另保存原簽章事件與清理回執。
 */
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>只在指定 LiveGS2 工作包與持鎖條件下查核模擬核准的實機資料。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-2")]
public sealed class ReviewDecisionLiveTests(ITestOutputHelper output)
{
    /// <summary>讀回本輪原簽章事件完成後的三筆權威資料。此階段不持有或重送原事件。</summary>
    [Fact]
    public async Task Review_SignedPostbackSimulation_Readback()
    {
        var end = DateTime.UtcNow;
        var application = RequireId("GS2_G1_2_REVIEW_APPLICATION");
        var account = RequireId("GS2_G1_2_REVIEW_ACCOUNT");
        var actor = RequireId("GS2_G1_2_REVIEW_OPERATOR_CONTACT");
        string? code = Environment.GetEnvironmentVariable("GS2_G1_2_REVIEW_F12_CODE");
        if (!int.TryParse(Environment.GetEnvironmentVariable("GS2_G1_2_REVIEW_VERSION"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var version) || version is <= 0 or > 999_999_999 ||
            !DateTime.TryParseExact(Environment.GetEnvironmentVariable("GS2_G1_2_DECISION_STARTED_UTC"),
                "yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start) || start > end ||
            code is not { Length: 4 } || !code.StartsWith("g1", StringComparison.Ordinal) ||
            !char.IsAsciiDigit(code[2]) || !char.IsAsciiDigit(code[3]) || code == "g100")
            throw new InvalidOperationException("The G1-2 decision or F12 handoff is incomplete.");

        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        string locks = Path.Combine(common, "locks");
        using var d365Lock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-d365.lock"), "G1-2");
        using var lineLock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-line.lock"), "G1-2");
        var web = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        using var webOwner = (IDisposable)web;
        if (!Guid.TryParseExact(web[VerificationHosting.PlatformAccountKey], "D", out var platform) ||
            platform == Guid.Empty || platform == account)
            throw new InvalidOperationException("The fixed G1-2 test platform is invalid.");

        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var readback = new ReviewDecisionReadback(platform, application, account, actor, version, code, start, end);
        bool accepted;
        try
        {
            accepted = GoodShepherd2SchedulingCrmLease.Execute(
                services.GetRequiredService<IDataverseConnectionManager>(), D365TenantApplicationAccountLookup.TestOrganizationId,
                service => readback.Matches(service, deadline.Token), deadline.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // SDK 錯誤原文可能含個資，只輸出固定測試邊界與例外型別。
            throw new InvalidOperationException("G1-2 approval readback failed (" + exception.GetType().Name + ").");
        }
        Assert.True(accepted, "G1-2 did not confirm the same approved review, application, and F12 account.");
        output.WriteLine("G1-2 goodshepherd20: one matching approved F9 decision, application, and F12 account.");
    }

    /// <summary>只接收本輪受限交接的標準正式主鍵，不把輸入內容放入測試輸出。</summary>
    private static Guid RequireId(string key) =>
        Guid.TryParseExact(Environment.GetEnvironmentVariable(key), "D", out Guid id) && id != Guid.Empty
            ? id : throw new InvalidOperationException("A coordinated G1-2 record identity is missing.");
}

/// <summary>同案讀回判定只持有本輪純值。外部呼叫端擁有 SDK 租約與取消權杖。</summary>
internal sealed class ReviewDecisionReadback(Guid platform, Guid application, Guid account, Guid actor, int version,
    string code, DateTime start, DateTime end)
{
    private const string Application = "new_tenantapplication";
    private const string Approval = "new_approval";
    private const string Product = "GoodShepherd2";

    /// <summary>只在產品已核准且操作人員及版次吻合時查 F9，兩者皆確認後才按 Lookup 查唯一帳戶。</summary>
    internal bool Matches(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(Application, application,
            new ColumnSet("new_product", "new_reviewversion", "new_appstatus", "new_verifiedby", "new_verifiedon"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: Application } || row.Id != application ||
            row.GetAttributeValue<string>("new_product") != Product || row.GetAttributeValue<int?>("new_reviewversion") != version ||
            row.GetAttributeValue<OptionSetValue>("new_appstatus")?.Value != 100000003 ||
            !Guid.TryParseExact(row.GetAttributeValue<string>("new_verifiedby"), "D", out Guid reviewer) || reviewer != actor ||
            !InWindow(row, "new_verifiedon"))
            return false;

        string subject = application.ToString("N");
        string type = VerificationEventType.CreateReview(version);
        var approval = new QueryExpression(Approval)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_type", "new_subjectentity", "new_subjectid",
                "new_approverfeature", "new_status", "new_decidedby", "new_decidedat", "statecode")
        };
        approval.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, platform);
        approval.Criteria.AddCondition("new_type", ConditionOperator.Equal, type);
        approval.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, Application);
        approval.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, subject);
        var approvals = service.RetrieveMultiple(approval);
        ct.ThrowIfCancellationRequested();
        if (approvals is not { MoreRecords: false } || approvals.Entities.Count != 1 ||
            approvals.Entities[0] is not { LogicalName: Approval } decision || decision.Id == Guid.Empty ||
            !ReferenceEqualsId(decision, "new_tenantid", "account", platform) ||
            !ReferenceEqualsId(decision, "new_decidedby", "contact", actor) ||
            decision.GetAttributeValue<string>("new_type") != type ||
            decision.GetAttributeValue<string>("new_subjectentity") != Application ||
            decision.GetAttributeValue<string>("new_subjectid") != subject ||
            decision.GetAttributeValue<string>("new_approverfeature") != GoodShepherd2OnboardingFeatures.Review ||
            decision.GetAttributeValue<OptionSetValue>("new_status")?.Value != 100000001 ||
            decision.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || !InWindow(decision, "new_decidedat"))
            return false;

        var accounts = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_applicationid", "new_product", "new_tenantcode", "new_istenant", "new_istesttenant", "statecode")
        };
        accounts.Criteria.AddCondition("new_applicationid", ConditionOperator.Equal, application);
        var tenants = service.RetrieveMultiple(accounts);
        ct.ThrowIfCancellationRequested();
        return tenants is { MoreRecords: false } && tenants.Entities.Count == 1 &&
            tenants.Entities[0] is { LogicalName: "account" } tenant && tenant.Id == account &&
            ReferenceEqualsId(tenant, "new_applicationid", Application, application) &&
            tenant.GetAttributeValue<string>("new_product") == Product && tenant.GetAttributeValue<string>("new_tenantcode") == code &&
            tenant.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            tenant.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;
    }

    /// <summary>SDK 回傳的 UTC 欄位可標為 Utc 或 Unspecified，拒絕本機時區及本輪開始前的既有結果。</summary>
    private bool InWindow(Entity row, string name) =>
        row.GetAttributeValue<DateTime?>(name) is { } value && value.Kind != DateTimeKind.Local &&
        value >= start && value <= end;

    /// <summary>只接受正式主鍵 Lookup，缺少或含替代鍵的參照不當作本輪身分。</summary>
    private static bool ReferenceEqualsId(Entity row, string column, string entity, Guid id) =>
        row.GetAttributeValue<EntityReference>(column) is { } reference && reference.LogicalName == entity &&
        reference.Id == id && reference.KeyAttributes.Count == 0;
}

/// <summary>以嚴格 SDK 替身驗證唯讀操作。錯配在後續查詢前停止，所有案例皆零寫入。</summary>
public sealed class ReviewDecisionReadbackTests
{
    /// <summary>注入錯案、舊裁決、錯審核人及異代碼或重複帳戶，只有完整吻合的讀回可通過。</summary>
    [Theory]
    [InlineData("accepted", true)]
    [InlineData("old-case", false)]
    [InlineData("other-application", false)]
    [InlineData("other-operator", false)]
    [InlineData("old-decision", false)]
    [InlineData("duplicate-account", false)]
    [InlineData("other-account", false)]
    [InlineData("other-code", false)]
    [InlineData("not-test", false)]
    public void ReviewDecisionReadback_RequiresMatchingF9AndUniqueF12Account(string fault, bool expected)
    {
        var platform = Guid.NewGuid();
        var application = Guid.NewGuid();
        var account = Guid.NewGuid();
        var actor = Guid.NewGuid();
        const int version = 3;
        const string code = "g103";
        var start = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Retrieve("new_tenantapplication", application, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_tenantapplication", application)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_reviewversion"] = fault == "old-case" ? version - 1 : version,
                ["new_appstatus"] = new OptionSetValue(100000003),
                ["new_verifiedby"] = actor.ToString("D"),
                ["new_verifiedon"] = start.AddSeconds(2)
            });
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_approval")))
            .Returns((QueryExpression query) =>
            {
                Assert.Equal(2, query.TopCount);
                Assert.DoesNotContain("new_tokenhash", query.ColumnSet.Columns);
                Assert.Equal(4, query.Criteria.Conditions.Count);
                Assert.Contains(query.Criteria.Conditions, item => item.AttributeName == "new_subjectid" &&
                    Equals(Assert.Single(item.Values), application.ToString("N")));
                return new EntityCollection([new Entity("new_approval", Guid.NewGuid())
                {
                    ["new_tenantid"] = new EntityReference("account", platform),
                    ["new_type"] = "tenantapplication_v3",
                    ["new_subjectentity"] = "new_tenantapplication",
                    ["new_subjectid"] = (fault == "other-application" ? Guid.NewGuid() : application).ToString("N"),
                    ["new_approverfeature"] = "onboarding_review",
                    ["new_status"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0),
                    ["new_decidedby"] = new EntityReference("contact", fault == "other-operator" ? Guid.NewGuid() : actor),
                    ["new_decidedat"] = fault == "old-decision" ? start.AddSeconds(-1) : start.AddSeconds(1)
                }]);
            });
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "account")))
            .Returns((QueryExpression query) =>
            {
                Assert.Equal(2, query.TopCount);
                var match = Assert.Single(query.Criteria.Conditions);
                Assert.Equal("new_applicationid", match.AttributeName);
                Assert.Equal(application, Assert.Single(match.Values));
                var tenant = new Entity("account", fault == "other-account" ? Guid.NewGuid() : account)
                {
                    ["new_applicationid"] = new EntityReference("new_tenantapplication", application),
                    ["new_product"] = "GoodShepherd2",
                    ["new_tenantcode"] = fault == "other-code" ? "g104" : code,
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(fault == "not-test" ? 100000000 : 100000001),
                    ["statecode"] = new OptionSetValue(0)
                };
                return new EntityCollection(fault == "duplicate-account" ? [tenant, tenant] : [tenant]);
            });

        var check = new ReviewDecisionReadback(platform, application, account, actor, version, code, start, start.AddMinutes(1));
        Assert.Equal(expected, check.Matches(sdk.Object, CancellationToken.None));
        sdk.Verify(service => service.Retrieve("new_tenantapplication", application, It.IsAny<ColumnSet>()), Times.Once);
        sdk.Verify(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_approval")),
            fault == "old-case" ? Times.Never() : Times.Once());
        sdk.Verify(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "account")),
            fault is "old-case" or "other-application" or "other-operator" or "old-decision" ? Times.Never() : Times.Once());
        sdk.VerifyNoOtherCalls();
    }
}
