/*
 * 檔案整體說明
可用 G1-1-D365 單獨選取資料列驗收，避免同包其他外部流程。D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
 * 目的與定位：提供 G1-1 的 LiveGS2 申請驗收，使用真正 Core 送件服務與 D365 資料存取。
 * 主要流程：驗線 A 鎖憑據、固定測試組織名稱與 ID、已發布欄位、兩個 Active 鍵與資料列版本條件。
 * 兩個合成申請人以不同關聯及同一登記號並行送件，工作都結束後才讀回勝出列、同意時間及初始核驗狀態。
 * 另確認落敗申請人只取得案件末四碼，且用勝出關聯查詢仍收不到案件。
 * 並分別直接挑戰兩種唯一鍵。送件工作共用單案期限與有界連線池，全部完成後才開始清理。
 * 再核對正式 ID、合成識別與資料列版本，以版本條件清理全部本次候選。併發改動使清理停止並保留故障。
 * 使用邊界與維護：固定測試網址，從產品 User Secrets 借用完整身分。兩欄都缺席時只讀取網址完全相符的 goodshepherd20 部署身分；部分設定則拒絕。帳密只在本次驗收組態的生命週期內使用，不輸出帳密或資料列內容。
 * 測試僅寫入業務測試列。中繼資料只讀，結構交線 C。鎖、設定、容器與 SDK 租約由單案依序處置。
 * 故障與驗證：缺欄或索引未 Active 時拒絕寫入；即使建立回覆遺失，仍按預先產生的關聯識別清理。
 * 真實失敗交共用診斷並關閉 LINE；清理使用獨立取消期限，測試輸出只列失敗階段及型別。
 */
using System.Runtime.ExceptionServices;
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>在授權的好牧人測試組織驗證申請寫入、雙鍵拒絕與清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-1")]
[Trait("WP", "G1-1-D365")]
public sealed class ApplicationD365LiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string Organization = "goodshepherd20";
    private const string EntityName = "new_tenantapplication";
    private const string ServiceUrl = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";
    private const string DeploymentPrefix = "Deployment:Organizations:goodshepherd20:";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>並行送件只允許一筆開通案，再直接挑戰兩個唯一鍵並在原組織驗證清理歸零。</summary>
    [Fact]
    public async Task Application_D365_CreateReadbackCleanup()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resourceLock = G1ApplicationLiveLock.OpenD365("G1-1", "G1-1-D365");
        string logs = Path.Combine(common, "evidence", "gs2", "G1-1", Guid.NewGuid().ToString("N"), "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logs,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        string stage = "configuration";
        try
        {
            var configuration = OpenConnectionConfiguration();
            using var configurationOwner = (IDisposable)configuration;
            stage = "connect";
            await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
            var manager = services.GetRequiredService<IDataverseConnectionManager>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            stage = "published-metadata";
            using (IClientLease lease = manager.Acquire(deadline.Token))
            {
                try { VerifyPublishedMetadata(lease.Service, deadline.Token); }
                catch
                {
                    lease.MarkFaulted();
                    throw;
                }
            }

            stage = "row-roundtrip";
            await RunRoundTripAsync(manager, deadline.Token);
            output.WriteLine("G1-1 goodshepherd20 verified: 2 concurrent applicants, 1 open case, cross-applicant read rejected, consent timestamp, 2 active keys, 2 rejected duplicate writes, 0 remaining test applications.");
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "G1-1.Live.Application." + stage, notify: false);
            throw new InvalidOperationException("G1-1 D365 acceptance failed at " + stage + " (" + exception.GetType().Name + ").");
        }
    }

    /// <summary>提供線 A 的 goodshepherd20 驗收組態，只有產品兩欄皆空才借部署設定，且不重新載入。</summary>
    internal static IConfigurationRoot OpenConnectionConfiguration()
    {
        var product = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        using var productOwner = (IDisposable)product;
        if (!string.IsNullOrWhiteSpace(product["CrmConnection:Username"]) ||
            !string.IsNullOrWhiteSpace(product["CrmConnection:Password"]))
            return CreateConnectionConfiguration(product, deployment: null);

        var deployment = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.Dynamics.Deployment.P0", reloadOnChange: false).Build();
        using var deploymentOwner = (IDisposable)deployment;
        return CreateConnectionConfiguration(product, deployment);
    }

    /// <summary>驗證完整成對身分後建立僅供本次驗收的組態；即使指定其他 URL 也無法改變固定的服務端及後續組織查核。</summary>
    internal static IConfigurationRoot CreateConnectionConfiguration(IConfiguration product, IConfiguration? deployment)
    {
        string? username = product["CrmConnection:Username"];
        string? password = product["CrmConnection:Password"];
        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password))
        {
            if (deployment is null ||
                !string.Equals(deployment[DeploymentPrefix + "OrganizationUrl"], ServiceUrl, StringComparison.Ordinal))
                throw new InvalidOperationException("G1-1 test organization configuration is missing or invalid.");

            username = deployment[DeploymentPrefix + "Username"];
            password = deployment[DeploymentPrefix + "Password"];
        }

        if (!ValidCredential(username) || !ValidCredential(password))
            throw new InvalidOperationException("G1-1 test credentials are incomplete or invalid.");

        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrmConnection:ServerUrl"] = ServiceUrl,
            ["CrmConnection:Username"] = username,
            ["CrmConnection:Password"] = password,
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["Dataverse:Pool:MinSize"] = "1",
            ["Dataverse:Pool:MaxN"] = "2"
        }).Build();
    }

    /// <summary>驗證設定欄位有內容且長度有界，排除控制字元，失敗時只回固定訊息。</summary>
    private static bool ValidCredential(string? value) =>
        value is { Length: > 0 and <= 4096 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    /// <summary>先核對組織、已發布欄位及兩個完整替代鍵。正式資料表須啟用版本條件，否則無法安全清理，禁止執行送件。</summary>
    internal static void VerifyPublishedMetadata(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = Assert.IsType<RetrieveCurrentOrganizationResponse>(sdk.Execute(new RetrieveCurrentOrganizationRequest()));
        Assert.Equal(Organization, organization.Detail?.UniqueName);
        Assert.Equal(OrganizationId, organization.Detail?.OrganizationId);

        ct.ThrowIfCancellationRequested();
        var response = Assert.IsType<RetrieveEntityResponse>(sdk.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName, EntityFilters = EntityFilters.All, RetrieveAsIfPublished = false
        }));
        ct.ThrowIfCancellationRequested();
        EntityMetadata entity = response.EntityMetadata;
        Assert.Equal(EntityName, entity.LogicalName);
        Assert.True(entity.IsOptimisticConcurrencyEnabled is true, "G1-1 cleanup requires conditional deletes.");
        Assert.IsType<StringAttributeMetadata>(Assert.Single(entity.Attributes, a => a.LogicalName == "new_orgaddress"));
        Assert.IsType<IntegerAttributeMetadata>(Assert.Single(entity.Attributes, a => a.LogicalName == "new_estimatedmembercount"));
        Assert.IsType<IntegerAttributeMetadata>(Assert.Single(entity.Attributes, a => a.LogicalName == "new_reviewversion"));
        var consent = Assert.IsType<DateTimeAttributeMetadata>(Assert.Single(entity.Attributes, a => a.LogicalName == "new_consenton"));
        Assert.Equal(DateTimeBehavior.UserLocal.Value, consent.DateTimeBehavior?.Value);
        Assert.Equal(DateTimeFormat.DateAndTime, consent.Format);
        VerifyKey(entity, "new_ak_tenantapplication_correlation", "new_correlationid");
        VerifyKey(entity, "new_ak_tenantapplication_openguard", "new_openguard");
    }

    /// <summary>必須是實際 Active 的兩欄鍵，避免以名稱相同但組成不同的索引冒充證據。</summary>
    private static void VerifyKey(EntityMetadata entity, string keyName, string secondaryField)
    {
        var key = Assert.Single(entity.Keys, item => item.LogicalName == keyName);
        Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
        Assert.Equal(new[] { secondaryField, "new_product" }, key.KeyAttributes.Order(StringComparer.Ordinal));
    }

    /// <summary>兩個獨立的合成申請人並行走 Core，驗證回應隔離後直接挑戰兩個鍵，以免預查掩蓋索引缺陷。</summary>
    internal static async Task RunRoundTripAsync(IDataverseConnectionManager manager, CancellationToken ct)
    {
        string tag = Guid.NewGuid().ToString("N");
        string registration = "GS2T-" + tag;
        string alternative = "GS2X-" + tag;
        var store = new D365TenantApplicationStore(manager);
        var clock = new TestValues(tag);
        var apply = new ApplyService(store, clock, clock, clock, Product, "live-g1");
        var first = (Correlation: apply.IssueCorrelationId(), Applicant: "U" + Guid.NewGuid().ToString("N"));
        var second = (Correlation: apply.IssueCorrelationId(), Applicant: "U" + Guid.NewGuid().ToString("N"));
        var submission = new ApplicationSubmission("GS2 G1-1 驗收", "合成測試地址", 9, null, registration,
            "合成測試聯絡人", "0000000000", null, consentAccepted: true);
        Exception? primary = null;
        Exception? cleanupFailure = null;
        try
        {
            using var start = new Barrier(2);
            var submissions = new[] { first, second }.Select(attempt => Task.Run(async () =>
            {
                start.SignalAndWait(ct);
                return await apply.ApplyAsync(attempt.Applicant, attempt.Correlation, submission, ct);
            }, ct)).ToArray();
            // 即使一筆失敗，也先等兩筆完成，避免清理同時遇到尚在寫入的請求。
            var results = await Task.WhenAll(submissions);
            var created = Assert.Single(results, result => result.Outcome == ApplyOutcome.Created);
            var conflict = Assert.Single(results, result => result.Outcome == ApplyOutcome.ExistingOpenApplication);
            Assert.Contains(created.CorrelationId, new[] { first.Correlation, second.Correlation });
            bool firstWon = created.CorrelationId == first.Correlation;
            var winner = firstWon ? first : second;
            var loser = firstWon ? second : first;
            Assert.Equal(loser.Correlation, conflict.CorrelationId);
            Assert.NotNull(created.CaseNumber);
            Assert.Null(conflict.CaseNumber);
            Assert.Equal(created.CaseNumber[^4..], conflict.MaskedCaseSuffix);
            var replay = await apply.ApplyAsync(winner.Applicant, winner.Correlation, submission, ct);
            Assert.Equal(ApplyOutcome.AlreadySubmitted, replay.Outcome);
            Assert.Equal(created.CaseNumber, replay.CaseNumber);

            var crossRead = await apply.FindExistingAsync(loser.Applicant, winner.Correlation, ct);
            Assert.Equal(ApplyOutcome.NoExistingApplication, crossRead.Outcome);
            Assert.Null(crossRead.CaseNumber);
            Assert.Null(crossRead.MaskedCaseSuffix);
            Assert.Null(await store.FindByCorrelationIdAsync(Product, loser.Correlation, ct));
            var row = await store.FindByCorrelationIdAsync(Product, winner.Correlation, ct);
            Assert.NotNull(row);
            Assert.Equal(winner.Applicant, row.ApplicantLineUserId);
            Assert.Equal(ApplicationStatus.Submitted, row.Status);
            Assert.Equal("live-g1", row.Consent.Version);
            Assert.Equal(clock.UtcNow, row.Consent.AcceptedOnUtc);
            Assert.Equal(1, row.ReviewVersion);
            Assert.Equal(submission.EstimatedMemberCount, row.EstimatedMemberCount);
            Assert.Equal(submission.OrganizationAddress, row.OrganizationAddress);
            Assert.All(row.VerificationChecklist.Items, value => Assert.False(value));

            var duplicateCorrelation = CopyForKeyTest(row, winner, alternative);
            var correlationResult = await store.CreateIfAbsentAsync(duplicateCorrelation, ct);
            Assert.Equal(ApplicationStoreCreateDisposition.CorrelationConflict, correlationResult.Disposition);
            Assert.Equal(row.Id, correlationResult.Application.Id);

            var duplicateOpenGuard = CopyForKeyTest(row, loser, registration);
            var guardResult = await store.CreateIfAbsentAsync(duplicateOpenGuard, ct);
            Assert.Equal(ApplicationStoreCreateDisposition.OpenGuardConflict, guardResult.Disposition);
            Assert.Equal(row.Id, guardResult.Application.Id);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            // 遠端取消或回覆遺失也須清理。每筆只能使用本輪配對的合成身分、關聯與隨機登記號。
            try
            {
                CleanupRound(manager, first, second, registration, alternative);
            }
            catch (Exception cleanupException)
            {
                cleanupFailure = cleanupException;
            }
        }
        if (primary is not null && cleanupFailure is not null)
            throw new AggregateException("G1-1 application verification and cleanup failed.", primary, cleanupFailure);
        if ((primary ?? cleanupFailure) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>替換合成候選主鍵、申請人與鍵欄位，使每筆候選只命中欲驗證的一個備用鍵。</summary>
    private static TenantApplication CopyForKeyTest(TenantApplication row,
        (Guid Correlation, string Applicant) attempt, string registration) =>
        new(Guid.NewGuid(), Product, attempt.Correlation, row.CaseNumber, row.OrganizationName, row.OrganizationAddress,
            row.EstimatedMemberCount, null, registration, row.ContactName, row.ContactPhone, row.ContactEmail,
            attempt.Applicant, row.Status, row.VerificationChecklist, row.Consent,
            OpenGuard.ForOpenApplication(null, registration), reviewVersion: 1);

    /// <summary>以獨立期限借用清理租約，清理失敗後先淘汰該連線再歸還資源。</summary>
    internal static void CleanupRound(IDataverseConnectionManager manager,
        (Guid Correlation, string Applicant) first, (Guid Correlation, string Applicant) second,
        string registration, string alternative)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var lease = manager.Acquire(cleanup.Token);
        try { CleanupCandidates(lease.Service, first, second, registration, alternative, cleanup.Token); }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    /// <summary>
    /// 精確查詢兩個合成關聯，即使同一關聯已重複也可逐筆清理。整批候選在刪除前先核對 ID、產品、
    /// 合成申請人與關聯的配對、立案字號及資料列版本，任一異常停止。版本條件保護讀回後已變更的列。
    /// 刪除故障保留原例外，交上層淘汰狀態未明的連線。
    /// </summary>
    internal static void CleanupCandidates(IOrganizationService sdk,
        (Guid Correlation, string Applicant) first, (Guid Correlation, string Applicant) second,
        string registration, string alternative, CancellationToken ct)
    {
        string firstCorrelation = first.Correlation.ToString("D");
        string secondCorrelation = second.Correlation.ToString("D");
        var query = new QueryExpression(EntityName)
        {
            TopCount = 4,
            ColumnSet = new ColumnSet("new_product", "new_correlationid", "new_applicantlineid", "new_registrationno", "versionnumber"),
        };
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        query.Criteria.AddCondition("new_correlationid", ConditionOperator.In, firstCorrelation, secondCorrelation);
        ct.ThrowIfCancellationRequested();
        EntityCollection rows = sdk.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 3 || rows.Entities.Select(row => row.Id).Distinct().Count() != rows.Entities.Count)
            throw new InvalidDataException("G1-1 cleanup candidates have invalid cardinality.");

        foreach (Entity row in rows.Entities)
        {
            string? rowCorrelation = row.GetAttributeValue<string>("new_correlationid");
            string? rowRegistration = row.GetAttributeValue<string>("new_registrationno");
            string? rowApplicant = row.GetAttributeValue<string>("new_applicantlineid");
            bool matchesAttempt = (rowCorrelation == firstCorrelation && rowApplicant == first.Applicant) ||
                                  (rowCorrelation == secondCorrelation && rowApplicant == second.Applicant);
            if (row.Id == Guid.Empty || row.LogicalName != EntityName || row.GetAttributeValue<string>("new_product") != Product ||
                !matchesAttempt ||
                rowRegistration != registration && rowRegistration != alternative ||
                row.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
                !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("G1-1 cleanup candidate does not match this run.");
        }

        foreach (Entity row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            sdk.Execute(new DeleteRequest
            {
                Target = new EntityReference(EntityName, row.Id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }
        ct.ThrowIfCancellationRequested();
        EntityCollection remaining = sdk.RetrieveMultiple(query);
        Assert.False(remaining.MoreRecords);
        Assert.Empty(remaining.Entities);
    }

    /// <summary>單案 UTC 固定到秒、關聯由伺服器產生、案件編號只含本案合成片段。</summary>
    internal sealed class TestValues(string tag) : IOnboardingClock, ICorrelationIdGenerator, ICaseNumberGenerator
    {
        /// <summary>固定單案 UTC 時間，精確到 D365 可讀回的秒。</summary>
        public DateTime UtcNow { get; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcDateTime;

        /// <summary>以無共用狀態的隨機 ID 建立各次送件的獨立識別。</summary>
        public Guid Create() => Guid.NewGuid();

        /// <summary>固定使用合成案件號，無需寫入其他編號資料表。</summary>
        public string Create(DateTime utcNow) => "GS2-G1-" + tag[..16];
    }
}
