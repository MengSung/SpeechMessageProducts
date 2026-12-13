/*
檔案整體說明
目的與定位：G1-7 的 LiveGS2 草稿／F9 資料驗收，使用固定 goodshepherd20 及 F12 核定 g201 的現行 D365 配發。
主要流程：與 G1-4 資料層測試共用已核對的 T01 公開識別讀取方法。依序取得 D365 與 LINE 鎖，先核對清冊中的測試 Account、T01 公開配發、草稿替代鍵與兩表的並行能力。
主要流程：依序取得 D365 與 LINE 鎖，先核對清冊中的測試 Account、T01 公開配發、草稿替代鍵與兩表的並行能力。
在首次寫入前保存本輪合成主體與伺服器作業。經正式草稿存儲取得待審列，以 CAS 保留建案，
交正式 F9 存儲建案並連回原草稿。重送只讀同草稿與同一原 F9，檢查兩列版次未變。
使用邊界與維護：本案沒有接觸 LINE 網路、真實 LINE 主體或手機，也不決定 F9、不指派角色、不改結構；
只借既有測試連線組態及單次 SDK 租約。憑證及 SDK 回應不輸出，無跨案快取或背景工作。
同步 SDK 在既有傳輸期限內返回才釋放租約。失敗與取消仍在獨立有界期限讀回原鍵。
確認測試教會、原草稿作業／主體及 F9 原事件／本輪標題後，以一筆版本條件交易先刪草稿再刪 F9。
任一列不符不擴大清理，保留本輪意圖與失敗階段。租約、F9、容器、診斷與鎖在案例結束依序釋放。
驗證方式：正式 D365 回執區分建立、重送及清理階段。此案不替代邀請並行兌換與手機決定驗收。
*/
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>在固定測試組織驗證同原事件的待審草稿及 F9，最後逐鍵確認清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-7")]
public sealed partial class RegistrationDraftLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string TenantCode = "g201";
    private const string Draft = "new_memberdraft";
    private const string Approval = "new_approval";
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>產生單案合成主體，以受限教會清冊及真實配發重驗寫入範圍，並持鎖至清理及 SDK 歸還。</summary>
    [Fact]
    public async Task Draft_D365_CreateReadbackCleanup()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var d365 = AcquireLock(common, "test-env-d365.lock");
        using var line = AcquireLock(common, "test-env-line.lock");
        await RunAsync(common);
    }

    /// <summary>用排他新建取得計畫 02 的資源鎖。由檔案系統依把手身分於關閉時移除，避免依路徑誤刪後繼鎖。</summary>
    internal static FileStream AcquireLock(string common, string name)
    {
        var stream = new FileStream(Path.Combine(common, "locks", name), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.DeleteOnClose);
        try
        {
            string started = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            stream.Write(Encoding.UTF8.GetBytes($"lane=B wp=G1-7 start={started} purpose=LiveGS2\r\n"));
            stream.Flush(flushToDisk: true);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>實際 F9 建案只用會友註冊原用途。任何故障保存固定摘要，並行版本漂移不得以直接刪除掩蓋。</summary>
    private async Task RunAsync(string common)
    {
        Guid account = ReadManifestAccount(common);
        Guid operation = Guid.NewGuid();
        string title = "GS2B-G17-" + operation.ToString("N");
        string evidence = Path.Combine(common, "evidence", "gs2", "G1-7", "draft-live-" + operation.ToString("N"));
        Directory.CreateDirectory(evidence);
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidence, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployments = new SchedulingOptions(Product, Organization, "Server=127.0.0.1,1;Database=unused;Connect Timeout=1");
        var authority = new MenuJobChannelAuthority(manager, deployments, ReadPublicT01Options());
        var scope = new JobScope(Product, Organization, account);
        var permission = new Mock<IAccessPolicy>(MockBehavior.Strict);
        await using var approvals = new DataverseApprovalService(
            ct => new ApprovalLease(manager.Acquire(ct)), permission.Object, diagnostics, Product, Organization);

        string stage = "scope-and-keys";
        PendingRegistration? intent = null;
        Guid? draftId = null;
        Guid? approvalId = null;
        bool mayHaveWritten = false;
        bool replayVerified = false;
        bool cleanupVerified = false;
        Exception? failure = null;
        Exception? cleanupFailure = null;
        try
        {
            var verified = authority.ResolveRegistrationScope(TenantCode, deadline.Token);
            if (verified is not { } registration || registration.ChurchId != account)
                throw new InvalidOperationException("G1-7 test account has no matching active T01 assignment.");
            var request = new PendingRegistration(registration, "U" + operation.ToString("N"), operation, title, "0000000000", []);
            intent = request;
            await WriteNewAsync(evidence, "intent.json",
                new { operation, account, channel = registration.ChannelId, tenantCode = TenantCode, title });
            var now = DateTimeOffset.UtcNow;
            var created = authority.WithCurrentChannel(scope, registration.ChannelId, (sdk, _, ct) =>
            {
                D365TenantSettingsStore.VerifyPublishedKey(sdk, Draft, "new_ak_memberdraft", "new_lineuserid",
                    requireConcurrency: true);
                var metadata = sdk.Execute(new RetrieveEntityRequest
                {
                    LogicalName = Approval, EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = false
                }) as RetrieveEntityResponse;
                if (metadata?.EntityMetadata is not { LogicalName: Approval, IsOptimisticConcurrencyEnabled: true } ||
                    D365RegistrationDraftStore.ReadExisting(sdk, request, now.UtcDateTime, ct) is not null)
                    throw new InvalidOperationException("G1-7 draft or F9 cleanup baseline is invalid.");

                stage = "draft-create-and-reserve";
                mayHaveWritten = true;
                Guid id = D365RegistrationDraftStore.SavePending(sdk, request, now, ct);
                if (!D365RegistrationDraftStore.ReserveApprovalCreate(sdk, request, id, now, ct))
                    throw new InvalidOperationException("G1-7 fresh draft could not reserve its sole approval.");
                return new DraftIdentity(id);
            }, deadline.Token, requireRegistration: true);
            draftId = (created ?? throw new InvalidOperationException("G1-7 T01 assignment changed.")).Id;

            stage = "approval-create";
            var approvalRequest = CreateApproval(request, draftId.Value);
            if (authority.ResolveRegistrationScope(TenantCode, deadline.Token) != registration)
                throw new InvalidOperationException("G1-7 T01 assignment changed before creating the approval.");
            approvalId = (await approvals.CreateAsync(approvalRequest, deadline.Token)).ApprovalId;
            stage = "link-and-replay";
            replayVerified = authority.WithCurrentChannel(scope, registration.ChannelId, (sdk, _, ct) =>
            {
                Guid id = draftId.Value;
                Assert.Equal(approvalId, D365RegistrationDraftStore.LinkApproval(sdk, request, approvalRequest, approvalId, now, ct));
                string beforeDraft = RequireVersion(sdk.Retrieve(Draft, id, new ColumnSet("versionnumber")));
                string beforeApproval = RequireVersion(FindApproval(sdk, approvalRequest) ??
                    throw new InvalidOperationException("G1-7 original approval was not read back."));
                Assert.Equal(id, D365RegistrationDraftStore.SavePending(sdk, request, now, ct));
                Assert.False(D365RegistrationDraftStore.ReserveApprovalCreate(sdk, request, id, now, ct));
                Assert.Equal(approvalId, D365RegistrationDraftStore.LinkApproval(sdk, request, approvalRequest, null, now, ct));
                Assert.Equal(beforeDraft, RequireVersion(sdk.Retrieve(Draft, id, new ColumnSet("versionnumber"))));
                Assert.Equal(beforeApproval, RequireVersion(FindApproval(sdk, approvalRequest) ??
                    throw new InvalidOperationException("G1-7 original approval was not read back after replay.")));
                return new DraftIdentity(id);
            }, deadline.Token, requireRegistration: true) is not null;
            Assert.True(replayVerified);
        }
        catch (Exception exception)
        {
            failure = exception;
            diagnostics.Report(exception, "G1-7.Live.Draft." + stage, notify: false);
        }
        finally
        {
            if (mayHaveWritten && intent is { } owned)
            {
                try
                {
                    using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    cleanupVerified = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
                        Cleanup(sdk, owned, draftId, approvalId, cleanupDeadline.Token), cleanupDeadline.Token);
                }
                catch (Exception exception)
                {
                    cleanupFailure = exception;
                    diagnostics.Report(exception, "G1-7.Live.Draft.Cleanup", notify: false);
                }
            }
            await WriteNewAsync(evidence, "readback.json", new
            {
                operation, draftId, approvalId, replayVerified, cleanupVerified, stage,
                failure = failure?.GetType().Name, cleanupFailure = cleanupFailure?.GetType().Name
            });
        }
        if (failure is not null || cleanupFailure is not null || !cleanupVerified)
            throw new InvalidOperationException("G1-7 draft readback or cleanup failed at " + stage + ".");
        output.WriteLine("G1-7 goodshepherd20: one draft, one linked F9, unchanged replay, both exact keys cleaned.");
    }

    /// <summary>清理只接受原測試教會和原作業的列；CAS 衝突時讓整筆交易回滾。</summary>
    private static bool Cleanup(IOrganizationService sdk, PendingRegistration intent, Guid? expectedDraft,
        Guid? expectedApproval, CancellationToken ct)
    {
        var account = sdk.Retrieve("account", intent.Scope.ChurchId, new ColumnSet("new_tenantcode", "new_istesttenant"));
        if (account.Id != intent.Scope.ChurchId || account.LogicalName != "account" ||
            account.GetAttributeValue<string>("new_tenantcode") != TenantCode ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 })
            throw new InvalidOperationException("G1-7 cleanup refused an unverified test account.");
        Guid? result = D365RegistrationDraftStore.ReadExisting(sdk, intent, DateTime.UtcNow, ct);
        if (expectedDraft.HasValue && expectedDraft != result)
            throw new InvalidOperationException("G1-7 cleanup draft identity drifted.");
        if (result is not Guid id)
            return expectedApproval is null;

        var approvalRequest = CreateApproval(intent, id);
        var approval = FindApproval(sdk, approvalRequest);
        var draft = sdk.Retrieve(Draft, id, new ColumnSet("versionnumber", "new_approvalid", "new_contactid", "new_inviteid"));
        if (draft.Id != id || draft.LogicalName != Draft || draft.GetAttributeValue<EntityReference>("new_contactid") is not null ||
            draft.GetAttributeValue<EntityReference>("new_inviteid") is not null ||
            expectedApproval.HasValue && expectedApproval != approval?.Id ||
            draft.GetAttributeValue<EntityReference>("new_approvalid") is { } linked &&
            (linked.LogicalName != Approval || linked.Id != approval?.Id))
            throw new InvalidOperationException("G1-7 cleanup refused a mismatched original relation.");

        var requests = new OrganizationRequestCollection { ConditionalDelete(draft) };
        if (approval is not null)
            requests.Add(ConditionalDelete(approval));
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests }) is not ExecuteTransactionResponse)
            throw new InvalidOperationException("G1-7 cleanup transaction was not confirmed.");
        return D365RegistrationDraftStore.ReadExisting(sdk, intent, DateTime.UtcNow, ct) is null &&
            FindApproval(sdk, approvalRequest) is null;
    }

    /// <summary>按業務事件取至多二列。標題前綴與固定待審狀態共同證明這筆 F9 是本輪建立。</summary>
    private static Entity? FindApproval(IOrganizationService sdk, ApprovalRequest request)
    {
        var query = new QueryExpression(Approval)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_type", "new_subjectentity",
                "new_subjectid", "new_approverfeature", "new_status", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, request.TenantId);
        query.Criteria.AddCondition("new_type", ConditionOperator.Equal, request.Type);
        query.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, Draft);
        query.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, request.SubjectId.ToString("N"));
        var rows = sdk.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("G1-7 original approval is ambiguous.");
        if (rows.Entities.Count == 0)
            return null;
        var row = rows.Entities[0];
        if (row.LogicalName != Approval || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } account ||
            account.Id != request.TenantId || row.GetAttributeValue<string>("new_type") != request.Type ||
            row.GetAttributeValue<string>("new_subjectentity") != Draft ||
            row.GetAttributeValue<string>("new_subjectid") != request.SubjectId.ToString("N") ||
            row.GetAttributeValue<string>("new_name") != request.Title ||
            row.GetAttributeValue<string>("new_approverfeature") != request.ApproverFeature ||
            row.GetAttributeValue<OptionSetValue>("new_status") is not { Value: 100000000 } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("G1-7 original approval ownership could not be confirmed.");
        return row;
    }

    /// <summary>使用產品原用途及原草稿主鍵，標題使用合成案例前綴供精確清理。</summary>
    private static ApprovalRequest CreateApproval(PendingRegistration request, Guid draftId) =>
        new(RegistrationReviewHandler.ApprovalType, request.Scope.ChurchId, Draft, draftId, request.Name,
            [], [], TimeSpan.FromDays(1), RegistrationReviewHandler.Feature);

    /// <summary>從已確認的讀回取原版次，缺少時拒絕更新或刪除。</summary>
    private static string RequireVersion(Entity row) =>
        row.RowVersion is { Length: > 0 } version ? version :
        throw new InvalidOperationException("G1-7 expected a native Dataverse row version.");

    /// <summary>只有本次讀回版本仍相同才允許真正刪除。</summary>
    private static DeleteRequest ConditionalDelete(Entity row) => new()
    {
        Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = RequireVersion(row) },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
    };

    /// <summary>從受限 CX-008 清冊擷取唯一已確認的 g201 Account，其他識別不保留。</summary>
    private static Guid ReadManifestAccount(string common)
    {
        string path = Path.Combine(common, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.GetProperty("organization").GetString() != "goodshepherd20" ||
            root.GetProperty("product").GetString() != Product || root.GetProperty("code").GetString() != TenantCode ||
            root.GetProperty("creationOutcome").GetString() != "confirmed")
            throw new InvalidOperationException("G1-7 requires the approved F12 g201 manifest.");
        var account = root.GetProperty("records").EnumerateArray()
            .Single(row => row.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        return account != Guid.Empty ? account : throw new InvalidOperationException("G1-7 manifest has no account identity.");
    }

    /// <summary>只讀固定 T01 公開識別及測試 LIFF 映射。此案例沒有 LINE client。</summary>
    internal static LiffOptions ReadPublicT01Options()
    {
        var configured = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json", optional: false, reloadOnChange: false).Build();
        using var configuredOwner = (IDisposable)configured;
        var approved = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var approvedOwner = (IDisposable)approved;
        var options = new LiffOptions(configured["Liff:LoginChannelId"] ?? "",
            configured["Liff:MessagingChannelKey"] ?? "", configured["Liff:LiffId"] ?? "");
        return options.IsConfigured && options.MessagingChannelKey == approved["ThreeProducts:Line:T01:ChannelId"]
            ? options : throw new InvalidOperationException("G1-7 test LIFF mapping is not the approved T01.");
    }

    /// <summary>識別與階段只寫入本案新回執，確定排空串流後才繼續。</summary>
    private static async Task WriteNewAsync<T>(string directory, string name, T receipt)
    {
        await using var stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, receipt);
        await stream.FlushAsync();
    }

    /// <summary>跨租約只傳正式草稿識別，不借出 SDK Entity。</summary>
    private sealed record DraftIdentity(Guid Id);

    /// <summary>單次 F9 SDK owner，將歸還及淘汰委派給既有 Dataverse 池。</summary>
    private sealed class ApprovalLease(IClientLease lease) : IApprovalDataverseLease
    {
        /// <summary>只供本次 F9 操作同步使用，不能存到其他測試或主體。</summary>
        public IOrganizationService Service => lease.Service;

        /// <summary>傳輸結果不明時淘汰此連線，由原池處理排空。</summary>
        public void MarkFaulted() => lease.MarkFaulted();

        /// <summary>F9 操作返回後才確定歸還，不關閉既有池。</summary>
        public void Dispose() => lease.Dispose();
    }
}
