/*
檔案整體說明
目的與定位：提供 G2-5 在 goodshepherd20 的 LiveGS2 資料端驗收，使用已核定 g201 F12 測試教會。
主要流程：先持有線 A 的 D365 測試鎖，核對 F12 教會、目前 Channel、Published schema 及本輪唯一資料鍵。
建立兩名有唯一前綴的合成 Contact、一門一席且每筆報名費為新臺幣一元的課程，再由兩個真實產品服務並行競爭。
測試讀回唯一成功報名、原 fee order 與未提交付款狀態，然後依原主鍵和 RowVersion 原子清理。
銀行閘道不會被建立或呼叫，故本案例不會產生銀行訂單、付款或推播。
信任邊界與資源生命週期：只接受 ProgramData 中 creationOutcome=confirmed 的 g201 F12 帳戶並由 SDK 重驗 goodshepherd20、產品、測試旗標及 Active 狀態。
合成 Contact、課程、報名、學生卡、課程紀錄及 fee 全有預先保存的主鍵與 intent；遇提交回覆不明時不換鍵重送，清理只處理 intent 清冊內且欄位仍相符的資料。
D365 鎖、User Secrets 組態、SDK manager、服務提供者、測試時限與證據串流均由本案例擁有，依序排空及釋放。
失敗處理與驗證：清理前逐筆核對教會、Contact、Course、原替代鍵與 RowVersion；任一不符即停止整批刪除。
另提供 recovery-tag 路徑，只能依本案例的固定證據目錄與原 intent 清理。測試不連正式組織、LINE、SQL 或銀行。
*/
using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>以 F12 g201 測試教會驗證課程上架、最後一席競爭、原報名與付款單讀回及精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-5")]
public sealed class CourseEnrollmentLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private const string AccountTable = "account";
    private const string ContactTable = "contact";
    private const string CourseTable = "new_disciple_lessons";
    private const string AuthorityTable = "new_gs2courseauthority";
    private const string EnrollmentTable = "new_gs2courseenrollment";
    private const string StudentAuthorityTable = "new_gs2studentauthority";
    private const string RollCardTable = "new_roll_card";
    private const string StoredLessonTable = "new_stor_lessons";
    private const string FeeTable = "new_fee";
    private const string ServiceUrl = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";
    private const string DeploymentPrefix = "Deployment:Organizations:goodshepherd20:";
    private const int MissingRecord = unchecked((int)0x80040217);
    private const int MaximumIntentBytes = 16 * 1024;
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly JsonSerializerOptions EvidenceJson = new() { WriteIndented = true };

    /// <summary>
    /// 在真實 D365 資料端競爭一個付費席次；兩個合成 Contact 只能有一筆 enrollment、fee 與學生映射。
    /// 回讀證明原商戶單仍為 NotSubmitted，明確保證本驗收沒有呼叫銀行或建立銀行端訂單。
    /// </summary>
    [Fact]
    public async Task LiveGS2_G2_5_LastSeatCompetition_Readback_AndExactCleanup()
    {
        using var liveLock = AcquireLiveLock();
        var connection = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var connectionOwner = (IDisposable)connection;
        var liff = ReadLiffOptions();
        await using var services = new ServiceCollection()
            .AddToolUtility(connection, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var accountId = ReadF12AccountId();
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        string? recoveryTag = ReadRecoveryTag();
        if (recoveryTag is not null)
        {
            await RecoverFailedRunAsync(services.GetRequiredService<IDataverseConnectionManager>(), recoveryTag,
                common, CancellationToken.None);
            return;
        }
        var tag = Guid.NewGuid().ToString("N");
        string evidenceRoot = Path.Combine(common, "evidence", "gs2", "G2-5");
        string evidenceDirectory = Path.Combine(evidenceRoot, "course-live-" + tag);
        Directory.CreateDirectory(evidenceDirectory);
        string intentPath = Path.Combine(evidenceDirectory, "intent.json");
        var contacts = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var courseId = Guid.NewGuid();
        string createKey = Guid.NewGuid().ToString("D");
        string prefix = "GS2G25-" + tag + "-";
        string courseName = "G2-5 Live " + tag;
        DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
        var intent = new CourseLiveIntent(startedAtUtc, F12Code, accountId, tag, prefix, contacts,
            courseId, createKey, courseName, FeeTwd: 1);
        await WriteNewEvidenceAsync(intentPath, intent, CancellationToken.None);

        using var operationDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var deployment = new SchedulingOptions(Product, OrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var channelAuthority = new MenuJobChannelAuthority(manager, deployment, liff);
        var adminStore = new D365CourseAdminStore(manager);
        var catalogReader = new D365CourseCatalogReader(manager);
        var enrollmentStore = new D365CourseEnrollmentStore(manager, channelAuthority, new ChurchClock());
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        string stage = "published-metadata-preflight";
        int contactsCreated = 0;
        int courseCreated = 0;
        int enrollmentRowsRead = 0;
        int feeRowsRead = 0;
        int deletedRows = 0;

        try
        {
            VerifyPublishedReadbackPrerequisites(manager, accountId, operationDeadline.Token);
            var currentChannel = channelAuthority.ResolveCurrent(
                new JobScope(Product, OrganizationId, accountId), operationDeadline.Token);
            if (currentChannel is not { } channel || channel.Id == Guid.Empty)
                throw new InvalidOperationException("The F12 test church has no current verified Channel.");
            stage = "empty-baseline";
            VerifyEmptyBaseline(manager, intent, operationDeadline.Token);
            stage = "published-alternate-key-probes";
            VerifyAlternateKeyReadPaths(manager, intent, operationDeadline.Token);

            stage = "synthetic-contact-create";
            contactsCreated = CreateSyntheticContacts(manager, intent, operationDeadline.Token);

            var owner = new CourseMemberScope(accountId, channel.Id, contacts[0]);
            var members = contacts.Select(contact => new CourseMemberScope(accountId, channel.Id, contact)).ToArray();
            var observedNow = DateTimeOffset.UtcNow;
            var now = new DateTimeOffset(observedNow.Year, observedNow.Month, observedNow.Day,
                observedNow.Hour, observedNow.Minute, 0, TimeSpan.Zero);
            var draft = new CourseDefinition(courseId, accountId, courseName, Capacity: 1, FeeTwd: 1,
                now.AddDays(-1), now.AddDays(1), CourseStatus.Draft, RequiresApproval: false);

            stage = "course-create";
            var createdCourse = await adminStore.CreateAsync(owner, draft, createKey, operationDeadline.Token);
            if (createdCourse != draft)
                throw new InvalidOperationException("The saved course did not match the live intent.");
            courseCreated = 1;

            stage = "course-publish";
            var draftReadback = await adminStore.ReadAsync(owner, courseId, operationDeadline.Token);
            if (draftReadback is null || draftReadback.Course != draft)
                throw new InvalidOperationException("The draft course did not read back under its original scope.");
            var published = CourseCatalog.Transition(draftReadback.Course, CourseStatus.Published);
            var transitioned = await adminStore.TryTransitionAsync(owner, draftReadback, published, operationDeadline.Token);
            if (transitioned != published)
                throw new InvalidOperationException("The live course did not complete its original Draft-to-Published transition.");

            stage = "course-catalog-readback";
            var catalog = await catalogReader.ReadAsync(members[0], 10, operationDeadline.Token);
            if (catalog.Count != 1 || catalog[0] != published)
                throw new InvalidOperationException("The published course catalog did not return the exact live course.");

            stage = "last-seat-competition";
            var enrollmentService = new EnrollmentService(enrollmentStore);
            var results = await Task.WhenAll(members.Select(member => enrollmentService.EnrollAsync(
                member, courseId, DateTimeOffset.UtcNow, operationDeadline.Token, canScheduleUnpaidExpiry: true)));
            var winner = Assert.Single(results.Where(result => result.Outcome == EnrollmentOutcome.Enrolled));
            var loser = Assert.Single(results.Where(result => result.Outcome == EnrollmentOutcome.CapacityReached));
            var winnerEnrollment = Assert.IsType<CourseEnrollment>(winner.Enrollment);
            Assert.Null(loser.Enrollment);
            Assert.Equal(1, results.Count(result => result.Outcome == EnrollmentOutcome.Enrolled));
            Assert.Equal(1, results.Count(result => result.Outcome == EnrollmentOutcome.CapacityReached));
            Assert.Equal(1, winnerEnrollment.FeeTwd);
            Assert.NotNull(winnerEnrollment.FeeId);
            Assert.Equal(winnerEnrollment.FeeId.Value.ToString("N"), winnerEnrollment.OrderNumber);

            stage = "course-authority-readback";
            var winnerSnapshot = await enrollmentStore.ReadAsync(winnerEnrollment.Member, courseId, operationDeadline.Token);
            var loserSnapshot = await enrollmentStore.ReadAsync(loser.Enrollment is null
                    ? members.Single(member => member.ContactId != winnerEnrollment.Member.ContactId)
                    : throw new InvalidOperationException("The losing enrollment unexpectedly owns a row."),
                courseId, operationDeadline.Token);
            if (winnerSnapshot is null || winnerSnapshot.Occupied != 1 ||
                winnerSnapshot.Existing != winnerEnrollment || loserSnapshot is null ||
                loserSnapshot.Occupied != 1 || loserSnapshot.Existing is not null)
                throw new InvalidOperationException("The authority did not read back exactly one occupied course seat.");

            stage = "original-fee-order-readback";
            var payment = await enrollmentStore.ReadForOrderAsync(winnerEnrollment.OrderNumber!, operationDeadline.Token);
            if (payment is null || payment.Enrollment != winnerEnrollment ||
                payment.Stage != CoursePaymentStage.NotSubmitted ||
                payment.Enrollment.Status != CourseEnrollmentStatus.Unpaid)
                throw new InvalidOperationException("The original course fee order did not remain NotSubmitted.");
            enrollmentRowsRead = 1;
            feeRowsRead = 1;
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        string failedStage = stage;
        using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            stage = "exact-cleanup";
            deletedRows = CleanupOwnedRows(manager, intent, cleanupDeadline.Token);
            stage = "cleanup-readback";
            VerifyEmptyBaseline(manager, intent, cleanupDeadline.Token);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        var receipt = new CourseLiveReceipt(DateTimeOffset.UtcNow, intent.F12Code, contactsCreated, courseCreated,
            enrollmentRowsRead, feeRowsRead, BankRequests: 0, deletedRows, cleanupFailure is null,
            failedStage, operationFailure?.GetType().Name, cleanupFailure?.GetType().Name,
            SdkErrorCode(operationFailure), SdkErrorCode(cleanupFailure),
            SdkFaultedRequestIndex(operationFailure), SdkFaultedRequestIndex(cleanupFailure),
            SafeFailureFrames(operationFailure), SafeFailureMessage(operationFailure));
        await WriteNewEvidenceAsync(Path.Combine(evidenceDirectory, "receipt.json"), receipt, CancellationToken.None);

        if (cleanupFailure is not null)
            throw new InvalidOperationException("G2-5 LiveGS2 exact cleanup failed (" + cleanupFailure.GetType().Name +
                "); recovery tag " + tag + ".");
        if (operationFailure is not null)
            throw new InvalidOperationException("G2-5 LiveGS2 failed at " + failedStage + " (" +
                operationFailure.GetType().Name +
                (SdkErrorCode(operationFailure) is { } operationCode
                    ? ", " + operationCode.ToString(CultureInfo.InvariantCulture) : string.Empty) +
                (SdkFaultedRequestIndex(operationFailure) is { } requestIndex
                    ? ", request=" + requestIndex.ToString(CultureInfo.InvariantCulture) : string.Empty) +
                (SafeFailureFrames(operationFailure) is { Length: > 0 } frames
                    ? ", frames=" + frames : string.Empty) +
                (SafeFailureMessage(operationFailure) is { Length: > 0 } diagnostic
                    ? ", diagnostic=" + diagnostic : string.Empty) +
                "); cleanup completed.");

        output.WriteLine("G2-5 LiveGS2 goodshepherd20: one of two synthetic students occupied the last seat, the original unpaid fee order read back, and all owned test rows were removed. BankRequests=0.");
    }

    /// <summary>只建立 CreateNew 鎖，不接手、覆寫或刪除其他回合持有的 D365 測試鎖。</summary>
    private static FileStream AcquireLiveLock()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "locks");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "test-env-d365.lock");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024,
            FileOptions.WriteThrough | FileOptions.DeleteOnClose);
        try
        {
            string record = "lane=A wp=G2-5 start=" + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                " purpose=LiveGS2" + Environment.NewLine;
            var bytes = new UTF8Encoding(false, true).GetBytes(record);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>讀取現行 F3 公開 Channel 映射，只供本次權威查詢；不回顯設定值或保存憑證。</summary>
    private static LiffOptions ReadLiffOptions()
    {
        string? webDirectory = Path.GetDirectoryName(typeof(D365CourseEnrollmentStore).Assembly.Location);
        var configuration = new ConfigurationBuilder();
        if (webDirectory is not null)
        {
            string defaults = Path.Combine(webDirectory, "appsettings.json");
            string developmentDefaults = Path.Combine(webDirectory, "appsettings.Development.json");
            string laneDefaults = Path.Combine(webDirectory, "appsettings.GS2LaneA.json");
            if (File.Exists(defaults)) configuration.AddJsonFile(defaults, optional: true, reloadOnChange: false);
            if (File.Exists(developmentDefaults))
                configuration.AddJsonFile(developmentDefaults, optional: true, reloadOnChange: false);
            if (File.Exists(laneDefaults)) configuration.AddJsonFile(laneDefaults, optional: true, reloadOnChange: false);
        }

        configuration.AddUserSecrets(typeof(D365CourseEnrollmentStore).Assembly, optional: true, reloadOnChange: false)
            .AddEnvironmentVariables();
        var root = configuration.Build();
        using var rootOwner = (IDisposable)root;
        var options = new LiffOptions(root["Liff:LoginChannelId"] ?? "",
            root["Liff:MessagingChannelKey"] ?? "", root["Liff:LiffId"] ?? "");
        if (!options.IsConfigured)
            throw new InvalidOperationException("The current F3 public Channel mapping is not configured.");
        return options;
    }

    /// <summary>只接受正式 F12 g201 建立回執的唯一 Account 主鍵，不以代碼或名稱替代正式 ID。</summary>
    private static Guid ReadF12AccountId()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 1 or > MaximumIntentBytes)
            throw new InvalidOperationException("The confirmed G2-5 F12 g201 handoff is missing or oversized.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (Text(root, "organization") != "goodshepherd20" || Text(root, "product") != Product ||
            Text(root, "code") != F12Code || Text(root, "creationOutcome") != "confirmed" ||
            !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The G2-5 F12 handoff is not the confirmed g201 manifest.");

        var accounts = records.EnumerateArray().Where(record => Text(record, "entity") == AccountTable)
            .Select(record => Guid.TryParseExact(Text(record, "id"), "D", out var id) ? id : Guid.Empty)
            .ToArray();
        return accounts.Length == 1 && accounts[0] != Guid.Empty
            ? accounts[0]
            : throw new InvalidOperationException("The G2-5 F12 manifest does not contain one Account ID.");
    }

    /// <summary>從固定 g201 Manifest 取字串欄位；錯型或缺件一律視為無效交接。</summary>
    private static string? Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>在任何資料列 Create 前驗 Published entity、Active key 與清理所需的 RowVersion 能力。</summary>
    private static void VerifyPublishedReadbackPrerequisites(IDataverseConnectionManager manager, Guid accountId,
        CancellationToken ct)
    {
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            var account = service.Retrieve(AccountTable, accountId,
                new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
            if (account.Id != accountId || account.GetAttributeValue<string>("new_tenantcode") != F12Code ||
                account.GetAttributeValue<string>("new_product") != Product ||
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("The F12 Account is not the active g201 test church.");

            RequireConcurrency(service, ContactTable);
            RequireConcurrency(service, CourseTable);
            RequireConcurrency(service, AuthorityTable,
                ("new_ak_gs2courseauthority_create", ["new_createkey", "new_tenantid"]),
                ("new_ak_gs2courseauthority_scope", ["new_scopekey"]));
            RequireConcurrency(service, EnrollmentTable,
                ("new_ak_gs2courseenrollment_dedupe", ["new_dedupekey"]));
            RequireConcurrency(service, StudentAuthorityTable,
                ("new_ak_gs2studentauthority_contact", ["new_studentkey"]));
            RequireConcurrency(service, RollCardTable);
            RequireConcurrency(service, StoredLessonTable);
            RequireConcurrency(service, FeeTable);
            ct.ThrowIfCancellationRequested();
            return true;
        }, ct);
    }

    /// <summary>核對 Published logical name、optimistic concurrency 及指定 Active key 欄序。</summary>
    private static void RequireConcurrency(IOrganizationService service, string logicalName,
        params (string Name, string[] Attributes)[] requiredKeys)
    {
        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) is RetrieveEntityResponse response ? response.EntityMetadata : null;
        if (metadata is null || metadata.LogicalName != logicalName || metadata.IsOptimisticConcurrencyEnabled != true)
            throw new InvalidOperationException("A required Published G2-5 entity is missing or cannot be safely cleaned.");
        foreach (var (name, attributes) in requiredKeys)
        {
            if (metadata.Keys?.Count(key => key?.LogicalName == name &&
                key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes?.SequenceEqual(attributes, StringComparer.Ordinal) == true) != 1)
                throw new InvalidOperationException("A required G2-5 Active key is unavailable.");
        }
    }

    /// <summary>確保本輪的高熵 Contact／Course／冪等鍵及其所有衍生資料列均為空。</summary>
    private static void VerifyEmptyBaseline(IDataverseConnectionManager manager, CourseLiveIntent intent,
        CancellationToken ct)
    {
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            VerifyTestChurch(service, intent, ct);
            foreach (Guid contact in intent.ContactIds)
            {
                if (TryRetrieve(service, ContactTable, contact, new ColumnSet("firstname")) is not null ||
                    TryRetrieve(service, RollCardTable, RollCardId(intent, contact),
                        new ColumnSet("new_contact_student_roll_card")) is not null ||
                    TryRetrieve(service, StudentAuthorityTable, StudentAuthorityId(intent, contact),
                        new ColumnSet("new_tenantid", "new_contactid")) is not null ||
                    TryRetrieve(service, StoredLessonTable, StoredLessonId(intent, contact),
                        new ColumnSet("new_contact_new_stor_lessons")) is not null ||
                    TryRetrieve(service, EnrollmentTable, EnrollmentId(intent, contact),
                        new ColumnSet("new_tenantid", "new_contactid")) is not null ||
                    TryRetrieve(service, FeeTable, FeeId(intent, contact),
                        new ColumnSet("new_merchantorderno")) is not null)
                    throw new InvalidOperationException("A G2-5 deterministic baseline key already exists.");
            }

            if (TryRetrieve(service, CourseTable, intent.CourseId, new ColumnSet("new_name")) is not null ||
                FindAuthority(service, intent) is not null ||
                FindContactsByPrefix(service, intent).Count != 0)
                throw new InvalidOperationException("The G2-5 unique Course or Contact baseline is not empty.");
            ct.ThrowIfCancellationRequested();
            return true;
        }, ct);
    }

    /// <summary>在建立任何本輪業務列前確認四把 CR-A-013 Active key 可由 Dataverse RetrieveRequest 使用。</summary>
    private static void VerifyAlternateKeyReadPaths(IDataverseConnectionManager manager, CourseLiveIntent intent,
        CancellationToken ct)
    {
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            foreach (Guid contact in intent.ContactIds)
            {
                ProbeAbsentKey(service, AuthorityTable, new KeyAttributeCollection
                {
                    ["new_scopekey"] = CourseScopeKey(intent)
                }, AuthorityColumns, ct);
                ProbeAbsentKey(service, EnrollmentTable, new KeyAttributeCollection
                {
                    ["new_dedupekey"] = EnrollmentDedupeKey(intent, contact)
                }, EnrollmentColumns, ct);
                ProbeAbsentKey(service, StudentAuthorityTable, new KeyAttributeCollection
                {
                    ["new_studentkey"] = intent.AccountId.ToString("N") + ":" + contact.ToString("N")
                }, StudentAuthorityColumns, ct);
            }
            ProbeAbsentKey(service, AuthorityTable, new KeyAttributeCollection
            {
                ["new_createkey"] = intent.CreateKey,
                ["new_tenantid"] = new EntityReference(AccountTable, intent.AccountId)
            }, AuthorityColumns, ct);
            return true;
        }, ct);
    }

    /// <summary>只有 Active alternate key 明確無資料的 fault 可通過；其他錯誤保留原故障並在寫入前停止。</summary>
    private static void ProbeAbsentKey(IOrganizationService service, string entity, KeyAttributeCollection key,
        ColumnSet columns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var response = service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(entity, key),
                ColumnSet = columns
            }) as RetrieveResponse;
            if (response?.Entity is not null)
                throw new InvalidOperationException("A generated G2-5 alternate key unexpectedly matched a preexisting row.");
        }
        catch (FaultException<OrganizationServiceFault> exception) when
            (exception.Detail?.ErrorCode == unchecked((int)0x80060891))
        {
            return;
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>以單筆 ExecuteTransaction 建立兩名無個資的合成 Contact，主鍵與前綴在 I/O 前已保存。</summary>
    private static int CreateSyntheticContacts(IDataverseConnectionManager manager, CourseLiveIntent intent,
        CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            VerifyTestChurch(service, intent, ct);
            if (FindContactsByPrefix(service, intent).Count != 0)
                throw new InvalidOperationException("The G2-5 synthetic Contact prefix was already used.");

            var requests = new OrganizationRequestCollection();
            for (int index = 0; index < intent.ContactIds.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                requests.Add(new CreateRequest
                {
                    Target = new Entity(ContactTable, intent.ContactIds[index])
                    {
                        ["firstname"] = intent.ContactPrefix + index.ToString("D2", CultureInfo.InvariantCulture),
                        ["lastname"] = "合成課程驗收",
                        ["parentcustomerid"] = new EntityReference(AccountTable, intent.AccountId)
                    }
                });
            }

            if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                is not ExecuteTransactionResponse)
                throw new InvalidOperationException("The G2-5 Contact setup transaction was not confirmed.");
            var contacts = FindContactsByPrefix(service, intent);
            if (contacts.Count != intent.ContactIds.Length ||
                !contacts.Select(row => row.Id).Order().SequenceEqual(intent.ContactIds.Order()))
                throw new InvalidOperationException("The G2-5 Contact setup did not read back the exact owned rows.");
            return contacts.Count;
        }, ct);

    /// <summary>按本輪固定 Account 與唯一名字前綴讀取 Contact，拒絕重複或跨教會列。</summary>
    private static List<Entity> FindContactsByPrefix(IOrganizationService service, CourseLiveIntent intent)
    {
        var query = new QueryExpression(ContactTable)
        {
            ColumnSet = new ColumnSet("firstname", "lastname", "parentcustomerid", "versionnumber"),
            TopCount = intent.ContactIds.Length + 1
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, intent.AccountId);
        query.Criteria.AddCondition("firstname", ConditionOperator.BeginsWith, intent.ContactPrefix);
        var rows = service.RetrieveMultiple(query).Entities.Take(intent.ContactIds.Length + 1).ToList();
        if (rows.Count > intent.ContactIds.Length || rows.Any(row =>
            row.LogicalName != ContactTable || !intent.ContactIds.Contains(row.Id) ||
            row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: AccountTable } parent ||
            parent.Id != intent.AccountId || row.GetAttributeValue<string>("firstname") is not { } firstName ||
            !firstName.StartsWith(intent.ContactPrefix, StringComparison.Ordinal)))
            throw new InvalidOperationException("The G2-5 Contact prefix returned an unowned or duplicate row.");
        return rows;
    }

    /// <summary>回收本輪所有已知確定性主鍵與 CreateKey；先驗完整清冊，再用 RowVersion 單一交易刪除。</summary>
    private static int CleanupOwnedRows(IDataverseConnectionManager manager, CourseLiveIntent intent,
        CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            VerifyTestChurch(service, intent, ct);
            var contacts = FindContactsByPrefix(service, intent);
            var course = TryRetrieve(service, CourseTable, intent.CourseId, CourseColumns);
            var authority = FindAuthority(service, intent);
            var enrollments = intent.ContactIds.Select(contact =>
                TryRetrieve(service, EnrollmentTable, EnrollmentId(intent, contact), EnrollmentColumns)).OfType<Entity>().ToList();
            var fees = intent.ContactIds.Select(contact =>
                TryRetrieve(service, FeeTable, FeeId(intent, contact), FeeColumns)).OfType<Entity>().ToList();
            var storedLessons = intent.ContactIds.Select(contact =>
                TryRetrieve(service, StoredLessonTable, StoredLessonId(intent, contact), StoredLessonColumns)).OfType<Entity>().ToList();
            var studentAuthorities = intent.ContactIds.Select(contact =>
                TryRetrieve(service, StudentAuthorityTable, StudentAuthorityId(intent, contact), StudentAuthorityColumns)).OfType<Entity>().ToList();
            var rollCards = intent.ContactIds.Select(contact =>
                TryRetrieve(service, RollCardTable, RollCardId(intent, contact), RollCardColumns)).OfType<Entity>().ToList();

            ValidateContactRows(contacts, intent);
            ValidateCourseRows(course, authority, intent);
            ValidateEnrollmentRows(enrollments, fees, storedLessons, studentAuthorities, rollCards, intent);
            var requests = new OrganizationRequestCollection();
            AddDeletes(requests, enrollments);
            AddDeletes(requests, fees);
            AddDeletes(requests, storedLessons);
            AddDeletes(requests, studentAuthorities);
            AddDeletes(requests, rollCards);
            if (authority is not null) AddDelete(requests, authority);
            if (course is not null) AddDelete(requests, course);
            AddDeletes(requests, contacts);

            if (requests.Count != 0)
            {
                ct.ThrowIfCancellationRequested();
                if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                    is not ExecuteTransactionResponse)
                    throw new InvalidOperationException("The G2-5 exact cleanup transaction was not confirmed.");
            }

            VerifyNoOwnedRows(service, intent, ct);
            return requests.Count;
        }, ct);

    /// <summary>驗證所有合成 Contact 仍屬本輪 Account，且沒有多出本輪 prefix 以外的候選。</summary>
    private static void ValidateContactRows(IReadOnlyCollection<Entity> rows, CourseLiveIntent intent)
    {
        foreach (var contact in rows)
        {
            int index = Array.IndexOf(intent.ContactIds, contact.Id);
            string expectedName = intent.ContactPrefix + index.ToString("D2", CultureInfo.InvariantCulture);
            if (index < 0 || contact.GetAttributeValue<string>("firstname") != expectedName ||
                contact.GetAttributeValue<string>("lastname") != "合成課程驗收" ||
                contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                    { LogicalName: AccountTable } parent || parent.Id != intent.AccountId)
                throw new InvalidOperationException("A Contact no longer matches the G2-5 cleanup manifest.");
        }
    }

    /// <summary>驗證 Course 與 authority 仍完全符合本輪建立意圖，避免清理被他人修改的課程。</summary>
    private static void ValidateCourseRows(Entity? course, Entity? authority, CourseLiveIntent intent)
    {
        if (course is not null &&
            (course.Id != intent.CourseId || course.GetAttributeValue<string>("new_name") != intent.CourseName ||
             course.GetAttributeValue<int>("new_capacity") != 1 || course.GetAttributeValue<int>("new_feeamount") != intent.FeeTwd ||
             course.GetAttributeValue<EntityReference>("new_contact_new_disciple_lessons") is not
                 { LogicalName: ContactTable } owner || !intent.ContactIds.Contains(owner.Id)))
            throw new InvalidOperationException("The Course row no longer matches the G2-5 cleanup manifest.");
        if (authority is not null &&
            (authority.GetAttributeValue<EntityReference>("new_tenantid") is not
                 { LogicalName: AccountTable } tenant || tenant.Id != intent.AccountId ||
             authority.GetAttributeValue<string>("new_courseid") != intent.CourseId.ToString("D") ||
             authority.GetAttributeValue<string>("new_scopekey") != CourseScopeKey(intent) ||
             authority.GetAttributeValue<string>("new_createkey") != intent.CreateKey ||
             authority.GetAttributeValue<int>("new_capacity") != 1 ||
             authority.GetAttributeValue<int>("new_reservedcount") is < 0 or > 1))
            throw new InvalidOperationException("The Course authority no longer matches the G2-5 cleanup manifest.");
        if ((course is null) != (authority is null))
            throw new InvalidOperationException("The Course and authority did not commit as one original transaction.");
    }

    /// <summary>逐筆核對 enrollment 與其 fee、lesson、student authority 及 roll card 間的正式 Lookup。</summary>
    private static void ValidateEnrollmentRows(List<Entity> enrollments, List<Entity> fees,
        List<Entity> storedLessons, List<Entity> studentAuthorities, List<Entity> rollCards, CourseLiveIntent intent)
    {
        if (enrollments.Count > 1 || fees.Count != enrollments.Count || storedLessons.Count != enrollments.Count ||
            studentAuthorities.Count != enrollments.Count || rollCards.Count != enrollments.Count)
            throw new InvalidOperationException("The G2-5 last-seat write left an incomplete or duplicate child set.");
        if (enrollments.Count == 0) return;

        var enrollment = Assert.Single(enrollments);
        var fee = Assert.Single(fees);
        var stored = Assert.Single(storedLessons);
        var student = Assert.Single(studentAuthorities);
        var rollCard = Assert.Single(rollCards);
        var contact = enrollment.GetAttributeValue<EntityReference>("new_contactid");
        Guid contactId = contact is { LogicalName: ContactTable } ? contact.Id : Guid.Empty;
        if (!intent.ContactIds.Contains(contactId) ||
            enrollment.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: AccountTable } tenant || tenant.Id != intent.AccountId ||
            enrollment.GetAttributeValue<EntityReference>("new_courseauthorityid")?.Id == Guid.Empty ||
            enrollment.GetAttributeValue<string>("new_dedupekey") != EnrollmentDedupeKey(intent, contactId) ||
            enrollment.GetAttributeValue<int>("new_feetwd") != intent.FeeTwd ||
            enrollment.GetAttributeValue<string>("new_orderno") != FeeId(intent, contactId).ToString("N") ||
            enrollment.GetAttributeValue<EntityReference>("new_feeid") is not
                { LogicalName: FeeTable } enrollmentFee || enrollmentFee.Id != fee.Id ||
            fee.GetAttributeValue<EntityReference>("new_contact_new_fee") is not
                { LogicalName: ContactTable } feeContact || feeContact.Id != contactId ||
            fee.GetAttributeValue<EntityReference>("new_disciple_lessons_new_fee") is not
                { LogicalName: CourseTable } feeCourse || feeCourse.Id != intent.CourseId ||
            fee.GetAttributeValue<string>("new_merchantorderno") != enrollment.GetAttributeValue<string>("new_orderno") ||
            fee.GetAttributeValue<Microsoft.Xrm.Sdk.Money>("new_fee_shoud_pay")?.Value != intent.FeeTwd ||
            stored.GetAttributeValue<EntityReference>("new_contact_new_stor_lessons")?.Id != contactId ||
            stored.GetAttributeValue<EntityReference>("new_account_new_stor_lessons")?.Id != intent.AccountId ||
            stored.GetAttributeValue<EntityReference>("new_new_disciple_lessons_new_stor_les")?.Id != intent.CourseId ||
            student.GetAttributeValue<EntityReference>("new_tenantid")?.Id != intent.AccountId ||
            student.GetAttributeValue<EntityReference>("new_contactid")?.Id != contactId ||
            student.GetAttributeValue<EntityReference>("new_rollcardid")?.Id != rollCard.Id ||
            rollCard.GetAttributeValue<EntityReference>("new_contact_student_roll_card")?.Id != contactId)
            throw new InvalidOperationException("A G2-5 child row no longer matches its original enrollment scope.");
    }

    /// <summary>以固定 Account 主鍵重驗產品、g201 代碼、測試旗標及 Active 狀態。</summary>
    private static void VerifyTestChurch(IOrganizationService service, CourseLiveIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve(AccountTable, intent.AccountId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        if (account.LogicalName != AccountTable || account.Id != intent.AccountId ||
            account.GetAttributeValue<string>("new_tenantcode") != intent.F12Code ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("The G2-5 test church changed or is outside the F12 scope.");
    }

    /// <summary>完成刪除後依正式主鍵、Active keys 與 Contact prefix 確認本輪資料全部為零。</summary>
    private static void VerifyNoOwnedRows(IOrganizationService service, CourseLiveIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (TryRetrieve(service, CourseTable, intent.CourseId, CourseColumns) is not null ||
            FindAuthority(service, intent) is not null || FindContactsByPrefix(service, intent).Count != 0)
            throw new InvalidOperationException("G2-5 Course or Contact cleanup did not return to baseline.");
        foreach (Guid contact in intent.ContactIds)
            if (TryRetrieve(service, RollCardTable, RollCardId(intent, contact), RollCardColumns) is not null ||
                TryRetrieve(service, StudentAuthorityTable, StudentAuthorityId(intent, contact), StudentAuthorityColumns) is not null ||
                TryRetrieve(service, StoredLessonTable, StoredLessonId(intent, contact), StoredLessonColumns) is not null ||
                TryRetrieve(service, EnrollmentTable, EnrollmentId(intent, contact), EnrollmentColumns) is not null ||
                TryRetrieve(service, FeeTable, FeeId(intent, contact), FeeColumns) is not null)
                throw new InvalidOperationException("A deterministic G2-5 enrollment child remains after cleanup.");
    }

    /// <summary>依本輪 unique scope key 讀取至多兩筆 Course authority，重複資料一律拒絕清理。</summary>
    private static Entity? FindAuthority(IOrganizationService service, CourseLiveIntent intent)
    {
        var query = new QueryExpression(AuthorityTable)
        {
            ColumnSet = AuthorityColumns,
            TopCount = 2
        };
        query.Criteria.AddCondition("new_scopekey", ConditionOperator.Equal, CourseScopeKey(intent));
        var rows = service.RetrieveMultiple(query).Entities.Take(2).ToArray();
        if (rows.Length > 1) throw new InvalidOperationException("The G2-5 Course scope key returned duplicate authorities.");
        if (rows.Length == 0) return null;
        if (rows[0].GetAttributeValue<string>("new_createkey") != intent.CreateKey ||
            rows[0].GetAttributeValue<string>("new_courseid") != intent.CourseId.ToString("D"))
            throw new InvalidOperationException("The G2-5 Course authority scope belongs to another operation.");
        return rows[0];
    }

    /// <summary>只讀固定實體與主鍵；EntityNotFound 是唯一可視為零列的 SDK 結果。</summary>
    private static Entity? TryRetrieve(IOrganizationService service, string entity, Guid id, ColumnSet columns)
    {
        try
        {
            var row = service.Retrieve(entity, id, columns);
            return row is { Id: var actualId, LogicalName: var actualName } && actualId == id && actualName == entity
                ? row : throw new InvalidOperationException("The G2-5 SDK returned an inconsistent primary row.");
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == MissingRecord)
        {
            return null;
        }
    }

    /// <summary>使用已驗 Published rowversion 建立 IfRowVersionMatches DeleteRequest，不以無條件刪除作回復。</summary>
    private static void AddDelete(OrganizationRequestCollection requests, Entity row)
    {
        string version = RowVersion(row);
        requests.Add(new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });
    }

    /// <summary>逐筆加入本輪 owner 清單中的精確刪除候選。</summary>
    private static void AddDeletes(OrganizationRequestCollection requests, IEnumerable<Entity> rows)
    {
        foreach (var row in rows) AddDelete(requests, row);
    }

    /// <summary>只接受正 Dataverse RowVersion；缺版次時在整批刪除前拒絕。</summary>
    private static string RowVersion(Entity row)
    {
        string? value = row.RowVersion;
        if (value is null && row.TryGetAttributeValue<long>("versionnumber", out var number))
            value = number.ToString(CultureInfo.InvariantCulture);
        if (value is null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            throw new InvalidOperationException("A G2-5 cleanup row has no usable RowVersion.");
        return value;
    }

    /// <summary>設定至多兩列的固定主鍵查詢，所有識別與欄位名均由測試程式固定。</summary>
    private static readonly ColumnSet CourseColumns = new("new_name", "new_capacity", "new_feeamount",
        "new_contact_new_disciple_lessons", "new_coursestatus", "new_display_list_or_not", "versionnumber");
    private static readonly ColumnSet AuthorityColumns = new("new_name", "new_tenantid", "new_courseid", "new_createkey",
        "new_scopekey", "new_capacity", "new_reservedcount", "new_requiresapproval", "versionnumber");
    private static readonly ColumnSet EnrollmentColumns = new("new_tenantid", "new_contactid", "new_courseauthorityid",
        "new_storlessonid", "new_feeid", "new_enrollmentstatus", "new_paymentstage", "new_orderno", "new_feetwd",
        "new_dedupekey", "versionnumber");
    private static readonly ColumnSet FeeColumns = new("new_contact_new_fee", "new_disciple_lessons_new_fee",
        "new_stor_lessons_new_fee", "new_merchantorderno", "new_fee_shoud_pay", "versionnumber");
    private static readonly ColumnSet StoredLessonColumns = new("new_contact_new_stor_lessons", "new_account_new_stor_lessons",
        "new_new_disciple_lessons_new_stor_les", "new_roll_card_new_stor_lessons", "versionnumber");
    private static readonly ColumnSet StudentAuthorityColumns = new("new_tenantid", "new_contactid", "new_rollcardid",
        "new_studentid", "new_studentkey", "versionnumber");
    private static readonly ColumnSet RollCardColumns = new("new_contact_student_roll_card", "new_student_id", "versionnumber");

    /// <summary>以教會、Contact 與本輪 Course 組成的正式 key 衍生每筆資料的穩定主鍵。</summary>
    private static Guid EnrollmentId(CourseLiveIntent intent, Guid contactId) =>
        DeterministicGuid.Create("GoodShepherd.G2-5.Enrollment.v1", intent.AccountId, contactId, intent.CourseId);

    /// <summary>保留 Core 資料端使用的正式 fee 主鍵。</summary>
    private static Guid FeeId(CourseLiveIntent intent, Guid contactId) =>
        DeterministicGuid.Create("GoodShepherd.G2-5.Fee.v1", intent.AccountId, contactId, intent.CourseId);

    /// <summary>保留 Core 資料端使用的正式學生卡主鍵。</summary>
    private static Guid RollCardId(CourseLiveIntent intent, Guid contactId) =>
        DeterministicGuid.Create("GoodShepherd.G2-5.RollCard.v1", intent.AccountId, contactId);

    /// <summary>保留 Core 資料端使用的正式學生權威主鍵。</summary>
    private static Guid StudentAuthorityId(CourseLiveIntent intent, Guid contactId) =>
        DeterministicGuid.Create("GoodShepherd.G2-5.StudentAuthority.v1", intent.AccountId, contactId);

    /// <summary>保留 Core 資料端使用的正式課程紀錄主鍵。</summary>
    private static Guid StoredLessonId(CourseLiveIntent intent, Guid contactId) =>
        DeterministicGuid.Create("GoodShepherd.G2-5.StoredLesson.v1", intent.AccountId, contactId, intent.CourseId);

    /// <summary>建立穩定及有界的本輪業務鍵；不同 Contact 與 Course 必須產生不同 dedupe key。</summary>
    private static string EnrollmentDedupeKey(CourseLiveIntent intent, Guid contactId) =>
        intent.AccountId.ToString("N") + ":" + contactId.ToString("N") + ":" + intent.CourseId.ToString("N");

    /// <summary>Course scope key 沿用正式 adapter 的 canonical account／course 表示。</summary>
    private static string CourseScopeKey(CourseLiveIntent intent) =>
        intent.AccountId.ToString("N") + ":" + intent.CourseId.ToString("N");

    /// <summary>寫入有限的測試 intent 或 receipt，使用 CreateNew、WriteThrough、flush-to-disk 並由呼叫端擁有。</summary>
    private static async Task WriteNewEvidenceAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, EvidenceJson, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>只擷取 SDK 固定數值錯誤碼，避免回執包含 fault 本文、主鍵或教會資料。</summary>
    private static int? SdkErrorCode(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is FaultException<OrganizationServiceFault> fault) return fault.Detail?.ErrorCode;
        return null;
    }

    /// <summary>只回傳 ExecuteTransaction 的零起始失敗請求序號，不包含 SDK fault 本文。</summary>
    private static int? SdkFaultedRequestIndex(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is FaultException<OrganizationServiceFault> { Detail: ExecuteTransactionFault transactionFault })
                return transactionFault.FaultedRequestIndex;
        return null;
    }

    /// <summary>只記錄例外堆疊中的型別與方法名稱，用以定位層級；不保存路徑、參數、本文或 SDK 值。</summary>
    private static string? SafeFailureFrames(Exception? exception)
    {
        if (exception is null) return null;
        var frames = new StackTrace(exception, fNeedFileInfo: false).GetFrames();
        if (frames is null) return null;
        return string.Join(">", frames.Take(8).Select(frame =>
        {
            var method = frame.GetMethod();
            return method?.DeclaringType?.Name + "." + method?.Name;
        }));
    }

    /// <summary>只發布由資料端產生且含固定表名／欄位名的安全 alternate-key 診斷。</summary>
    private static string? SafeFailureMessage(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current.Message.StartsWith("G2-5 alternate-key read failed for ", StringComparison.Ordinal))
                return current.Message;
        return null;
    }

    /// <summary>有 recovery tag 時只依固定 intent 清冊清理該次測試的正式主鍵。</summary>
    private static async Task RecoverFailedRunAsync(IDataverseConnectionManager manager, string tag, string common,
        CancellationToken ct)
    {
        string directory = Path.Combine(common, "evidence", "gs2", "G2-5", "course-live-" + tag);
        string path = Path.Combine(directory, "intent.json");
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 1 or > MaximumIntentBytes)
            throw new InvalidOperationException("The G2-5 recovery intent is missing or oversized.");

        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var intent = await JsonSerializer.DeserializeAsync<CourseLiveIntent>(input, cancellationToken: ct);
        if (intent is null || intent.Tag != tag || intent.F12Code != F12Code || intent.AccountId == Guid.Empty ||
            intent.ContactIds.Length != 2 || intent.ContactIds.Distinct().Count() != 2 ||
            intent.ContactPrefix != "GS2G25-" + tag + "-" || intent.CourseId == Guid.Empty ||
            intent.FeeTwd != 1 || !Guid.TryParseExact(intent.CreateKey, "D", out var createKey) ||
            createKey == Guid.Empty || createKey.ToString("D") != intent.CreateKey)
            throw new InvalidOperationException("The G2-5 recovery intent failed its fixed scope validation.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        string stage = "recovery-cleanup";
        int deleted;
        try
        {
            deleted = CleanupOwnedRows(manager, intent, deadline.Token);
            stage = "recovery-readback";
            VerifyEmptyBaseline(manager, intent, deadline.Token);
        }
        catch (Exception exception)
        {
            int? faultCode = exception switch
            {
                FaultException<OrganizationServiceFault> fault => fault.Detail?.ErrorCode,
                _ => null
            };
            throw new InvalidOperationException("G2-5 recovery failed at " + stage + " (" +
                exception.GetType().Name + (faultCode is { } code ? ", " + code.ToString(CultureInfo.InvariantCulture) : "") + ").");
        }
        string recoveryPath = Path.Combine(directory, "recovery-" +
            DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" +
            Guid.NewGuid().ToString("N") + ".json");
        var receipt = new CourseLiveReceipt(DateTimeOffset.UtcNow, intent.F12Code, 0, 0, 0, 0, 0, deleted,
            CleanupPassed: true, LastOperationStage: "explicit-recovery",
            OperationFailureType: "RecoveryAfterPriorFailure", CleanupFailureType: null);
        await WriteNewEvidenceAsync(recoveryPath, receipt, CancellationToken.None);
    }

    /// <summary>Recovery selector 只接受 32 位小寫十六進位 tag，不接收任意路徑片段。</summary>
    private static string? ReadRecoveryTag()
    {
        string? value = Environment.GetEnvironmentVariable("GS2_G25_RECOVERY_TAG");
        if (value is null) return null;
        if (value.Length != 32 ||
            value.Any(character => character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new InvalidOperationException("The G2-5 recovery tag is invalid.");
        return value;
    }

    /// <summary>只包含本輪必要清理識別；不儲存 LINE 身分、銀行內容、憑證、Token 或完整資料列。</summary>
    private sealed record CourseLiveIntent(DateTimeOffset StartedAtUtc, string F12Code, Guid AccountId, string Tag,
        string ContactPrefix, Guid[] ContactIds, Guid CourseId, string CreateKey, string CourseName, int FeeTwd);

    /// <summary>保存可稽核計數、固定錯誤階段與例外型別，不輸出 SDK fault 本文或教會個資。</summary>
    private sealed record CourseLiveReceipt(DateTimeOffset CompletedAtUtc, string F12Code, int ContactsCreated,
        int CoursesCreated, int EnrollmentRowsRead, int FeeRowsRead, int BankRequests, int DeletedRows,
        bool CleanupPassed, string LastOperationStage, string? OperationFailureType, string? CleanupFailureType,
        int? OperationSdkErrorCode = null, int? CleanupSdkErrorCode = null,
        int? OperationFaultedRequestIndex = null, int? CleanupFaultedRequestIndex = null,
        string? OperationFailureFrames = null, string? SafeOperationDiagnostic = null);
}
