/*
檔案整體說明
目的與定位：提供 F3 首輪配發及診斷外掛更新的唯讀觀察，保留兩種不同失敗的證據。
主要流程：使用既有 catalog、驗證器與 D365 鎖憑據。比對 WhoAmI 與組織正式身分後，查同一 SlotRequestPlugin 的指定 UTC 短窗，讀三個核定測試組織的加密啟用狀態，或核對申請單的已發布稽核欄位、平台欄位與 Create 步驟，或僅列出可能由早期 Create 步驟補值的已發布欄位名稱。好學會只適用加密狀態，不可共用配發或其他診斷入口。
使用邊界與維護：不接受 URL 或任意外掛名稱；不用 LINE 憑據，不調整追蹤開關，不建立帳戶、申請或其他業務記錄。
只輸出追蹤開關、筆數、固定故障標籤、加密啟用狀態或唯讀欄位中繼資料與步驟執行方式。遠端原文與記錄 ID 只在本次投影內存活。診斷不查金鑰，真正故障交共用本機診斷後才拋安全例外。
生命週期與驗證：本案唯一擁有部署設定、專用 SDK 租約及短期取消來源。同步讀回後才釋放租約；取消會阻止下一次 SDK 呼叫。
查詢範圍、過量或正式身分重複不符就拒絕摘要。測試發現不建立連線；離線案例注入字首相同、截斷與秘密字串，斷言只輸出精確標籤；另用合成中繼資料檢查候選名稱排序、空預設值、敏感設定值、無效名稱與重複名稱。候選清單不代表曾觀察到失敗當次的 Target。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以核定測試組織的已知時間窗及加密狀態核對 F3 的兩種故障，輸出固定類別及布林狀態。</summary>
[Trait("Category", "Live3P")]
public sealed class F3AllocationTraceLiveTests(ITestOutputHelper output)
{
    /// <summary>特定測試組織與配發案例綁定，傳回安全分類供調查，不作為原配發或清理通過的證據。</summary>
    [Theory]
    [Trait("WP", "F3AllocationTrace")]
    [InlineData("construction", 1, 47, 49)]
    [InlineData("goodshepherd20", 20, 49, 51)]
    public async Task ReadOnly_SummarizesRejectedSlotRequest(string organization, int count, int startMinute, int endMinute)
    {
        var start = new DateTime(2026, 11, 29, 12, startMinute, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 11, 29, 12, endMinute, 0, DateTimeKind.Utc);
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadAllocationTraceAsync(organization, count, start, end));
    }

    /// <summary>分別讀回三個核定測試組織的加密狀態；缺少明確布林值即判失敗，不讀金鑰。</summary>
    [Theory]
    [Trait("WP", "F3EncryptionStatus")]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    [InlineData("association", 1)]
    public async Task ReadOnly_ReportsEncryptionActivation(string organization, int count)
    {
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadEncryptionStatusAsync(organization, count));
    }

    /// <summary>讀已發布的申請單稽核欄位定義。只接受固定組織，並區分只讀稽核欄位及一般可寫入欄位。</summary>
    [Theory]
    [Trait("WP", "F3SlotRequestAuditMetadata")]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    public async Task ReadOnly_ReportsPublishedSlotRequestAuditMetadata(string organization, int count)
    {
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadSlotRequestAuditMetadataAsync(organization, count));
    }
    /// <summary>對照兩個核定測試組織的已發布預設值與自動編號旗標，只用欄位技術名稱縮小早期 Create 步驟的候選。</summary>
    [Theory]
    [Trait("WP", "F3SlotRequestCreateDefaults")]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    public async Task ReadOnly_ReportsPublishedSlotRequestCreateDefaults(string organization, int count)
    {
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadSlotRequestCreateDefaultsAsync(organization, count));
    }
}

/// <summary>離線驗證 SDK fault 的安全投影與加密查詢的目標界線，不連線或記錄原始外掛資料。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F3")]
public sealed class F3AllocationTraceMarkerTests
{
    /// <summary>三個核定測試組織可獨立查加密；此純目標檢查不取得資源，且不授權好學會進入配發。</summary>
    [Theory]
    [InlineData("goodshepherd20", 20)]
    [InlineData("construction", 1)]
    [InlineData("association", 1)]
    public void EncryptionStatus_ApprovedTargets_DoNotExpandAllocation(string organization, int count)
    {
        F3ChannelPoolLiveSupport.RequireEncryptionStatusTarget(organization, count);
        if (organization == "association")
            Assert.Throws<System.IO.InvalidDataException>(() => F3ChannelPoolLiveSupport.Product(organization, count));
    }

    /// <summary>以舊組織、相似名稱及錯誤數量注入不合法目標；在借用部署連線之前即拒絕，不輸出輸入。</summary>
    [Theory]
    [InlineData("goodshepherdback", 20)]
    [InlineData("Association", 1)]
    [InlineData("association", 20)]
    [InlineData("construction", 20)]
    public void EncryptionStatus_RejectsOtherTargetShapes(string organization, int count) =>
        Assert.Throws<System.IO.InvalidDataException>(() => F3ChannelPoolLiveSupport.RequireEncryptionStatusTarget(organization, count));

    /// <summary>注入同前綴標籤和無關文字，確認只投影精確的固定標籤、保留歷史故障分類與截斷信號。</summary>
    [Theory]
    [InlineData("F3 SlotRequestGuard=target-createdonbehalfby\nF3 SlotRequestGuard=target-timezone-rule secret", "target-createdonbehalfby,target-timezone-rule")]
    [InlineData("F3 SlotRequestGuard=target-createdon-misleading", "unclassified")]
    [InlineData("F3 SlotRequestGuard=target-unexpected\nF3 SlotRequestGuard=target-rejection-limit", "target-unexpected,target-rejection-limit")]
    public void Projection_UsesExactKnownGuardMarkers(string sdkTrace, string expected)
    {
        Assert.Equal(expected, F3ChannelPoolLiveSupport.SummarizeAllocationTrace(sdkTrace));
    }
}


/// <summary>以合成 SDK 欄位驗證 Create 預設值診斷的安全投影；案例不開啟連線或建立業務資料。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F3")]
public sealed class F3SlotRequestCreateDefaultsTests
{
    /// <summary>混合含預設值與空白預設值的欄位。輸出只能含排序後的技術名稱及固定類別，不能含設定原值。</summary>
    [Fact]
    public void Projection_ReportsOnlyDefaultCandidatesAndKeepsValuesPrivate()
    {
        AttributeMetadata[] attributes =
        [
            new StringAttributeMetadata { LogicalName = "new_sequence", AutoNumberFormat = "PRIVATE-{SEQNUM:4}" },
            new PicklistAttributeMetadata { LogicalName = "new_unset", DefaultFormValue = -1 },
            new MultiSelectPicklistAttributeMetadata { LogicalName = "new_many", DefaultFormValue = 100000003 },
            new BooleanAttributeMetadata { LogicalName = "new_flag", DefaultValue = false },
            new PicklistAttributeMetadata { LogicalName = "new_choice", DefaultFormValue = 100000002 },
            new PicklistAttributeMetadata { LogicalName = "new_unknown" },
            new StringAttributeMetadata { LogicalName = "new_name" }
        ];

        Assert.Equal("default=new_choice,new_flag,new_many auto-number=new_sequence",
            F3ChannelPoolLiveSupport.DescribePublishedCreateDefaults(attributes));
    }

    /// <summary>注入不安全的技術名稱及重複欄位，斷言即使沒有預設值也會拒絕並使用固定錯誤訊息。</summary>
    [Theory]
    [InlineData("bad\nname", "new_clean")]
    [InlineData("new_duplicate", "new_duplicate")]
    public void Projection_RejectsUnsafeOrDuplicateNames(string first, string second)
    {
        var exception = Assert.Throws<System.IO.InvalidDataException>(() =>
            F3ChannelPoolLiveSupport.DescribePublishedCreateDefaults(
                [new StringAttributeMetadata { LogicalName = first }, new StringAttributeMetadata { LogicalName = second }]));
        Assert.Equal("F3 contract: slot-create-defaults-fields.", exception.Message);
    }
}

/// <summary>將固定實機入口與純讀取投影分開；安全標籤由離線契約測試驗證。</summary>
internal static partial class F3ChannelPoolLiveSupport
{
    /// <summary>
    /// 只投影早期 Create 管線可套用的預設值類型和自動編號標記。完整名稱集合先檢查有效與唯一，
    /// 避免摘要把畸形或重複欄位當作有效證據。實際格式、預設值與標籤皆留在當次中繼資料回應內。
    /// </summary>
    internal static string DescribePublishedCreateDefaults(AttributeMetadata[] attributes)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var defaults = new List<string>();
        var autoNumber = new List<string>();
        if (attributes.Length is < 1 or > 128) throw Invalid("slot-create-defaults-fields");

        foreach (var attribute in attributes)
        {
            if (attribute?.LogicalName is not { Length: > 0 and <= 128 } name ||
                name.Any(character => character is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '_') ||
                !names.Add(name))
                throw Invalid("slot-create-defaults-fields");

            if (attribute is BooleanAttributeMetadata { DefaultValue: not null } or
                PicklistAttributeMetadata { DefaultFormValue: not null and not -1 } or
                MultiSelectPicklistAttributeMetadata { DefaultFormValue: not null and not -1 })
                defaults.Add(name);
            if (!string.IsNullOrEmpty(attribute.AutoNumberFormat))
                autoNumber.Add(name);
        }

        return "default=" + string.Join(',', defaults.Order(StringComparer.Ordinal)) +
            " auto-number=" + string.Join(',', autoNumber.Order(StringComparer.Ordinal));
    }

    /// <summary>經既有組織驗證與唯讀租約取得已發布結構，不讀取申請單資料。只在完整驗證回應後傳回分類。</summary>
    internal static Task<string> ReadSlotRequestCreateDefaultsAsync(string organization, int count)
    {
        _ = Product(organization, count);
        return RunReadOnlyDiagnosticAsync(organization, "slot-create-defaults", (service, _, token) =>
            organization + " " + DescribePublishedCreateDefaults(ReadPublishedSlotRequestAttributes(service, token)));
    }

    /// <summary>以固定實體名讀已發布欄位。呼叫端的期限在同步 SDK 呼叫前後檢查，錯誤訊息只含本機分類。</summary>
    private static AttributeMetadata[] ReadPublishedSlotRequestAttributes(ReadOnlyOrganizationService service, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_slotrequest",
            EntityFilters = EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        });
        token.ThrowIfCancellationRequested();
        if (response is not RetrieveEntityResponse { EntityMetadata: { LogicalName: "new_slotrequest", Attributes: { } attributes } })
            throw Invalid("slot-audit-metadata-response");
        return attributes;
    }

    private static readonly IReadOnlyList<string> SlotRequestAuditFields = Array.AsReadOnly(new[] { "modifiedby", "createdby", "modifiedon", "createdon" });

    /// <summary>核對短窗、核定測試端點與 D365 鎖後借用唯讀服務；本案結束即關閉專用連線與設定。</summary>
    internal static Task<string> ReadAllocationTraceAsync(string organization, int count, DateTime start, DateTime end)
    {
        _ = Product(organization, count);
        if (start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc || end <= start || end - start > TimeSpan.FromMinutes(3))
            throw Invalid("trace-window");
        return RunReadOnlyDiagnosticAsync(organization, "allocation-trace",
            (service, organizationId, token) => organization + " " + TraceSummary(service, organizationId, start, end, token));
    }

    /// <summary>只檢查三個核定測試組織。回應必須載有明確布林值，其他型別或缺值均視為未知故障。</summary>
    internal static Task<string> ReadEncryptionStatusAsync(string organization, int count)
    {
        RequireEncryptionStatusTarget(organization, count);
        return RunReadOnlyDiagnosticAsync(organization, "encryption-status", (service, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            var response = service.Execute(new IsDataEncryptionActiveRequest());
            token.ThrowIfCancellationRequested();
            if (response is not IsDataEncryptionActiveResponse ||
                !response.Results.TryGetValue("IsActive", out var status) || status is not bool active)
                throw Invalid("encryption-status-response");
            return organization + (active ? " encryption-active=true" : " encryption-active=false");
        });
    }

    /// <summary>
    /// 先驗精確核定組織與案例識別量，不借用連線、讀秘密或發布未驗名稱。
    /// 好學會例外只用於此唯讀觀察；配發目標仍由原 Product 規則獨立拒絕。
    /// </summary>
    internal static void RequireEncryptionStatusTarget(string organization, int count)
    {
        if (organization == "association" && count == 1) return;
        _ = Product(organization, count);
    }

    /// <summary>
    /// 用固定實體的已發布中繼資料查詢驗證 D365 所有的稽核 lookup 及時間欄位。
    /// 僅回傳欄位類型及可寫旗標，不讀申請單、使用者資料或秘密。
    /// </summary>
    internal static Task<string> ReadSlotRequestAuditMetadataAsync(string organization, int count)
    {
        _ = Product(organization, count);
        return RunReadOnlyDiagnosticAsync(organization, "slot-audit-metadata", (service, _, token) =>
        {
            var attributes = ReadPublishedSlotRequestAttributes(service, token);

            var summary = new List<string>(4);
            foreach (var name in SlotRequestAuditFields)
            {
                var attribute = attributes.SingleOrDefault(item => item.LogicalName == name);
                var expectedShape = name.EndsWith("by", StringComparison.Ordinal)
                    ? attribute is LookupAttributeMetadata { Targets: ["systemuser"] }
                    : attribute is DateTimeAttributeMetadata;
                if (!expectedShape || attribute is not { IsCustomAttribute: false, IsValidForCreate: false, IsValidForUpdate: false })
                    throw Invalid("slot-audit-metadata-contract-" + name);
                summary.Add(name + "=system-readonly-" + (name.EndsWith("by", StringComparison.Ordinal) ? "systemuser" : "datetime"));
            }
            // 僅列平台欄位技術名及可寫旗標。它們是已發布中繼資料，無法代替實際 Target 來源證據。
            var systemFields = attributes.Where(attribute => attribute.IsCustomAttribute == false).ToArray();
            if (systemFields.Length is < 4 or > 64 ||
                systemFields.Any(attribute => attribute.LogicalName is not { Length: > 0 and <= 128 } name ||
                    name.Any(character => character is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '_')) ||
                systemFields.Select(attribute => attribute.LogicalName).Distinct(StringComparer.Ordinal).Count() != systemFields.Length)
                throw Invalid("slot-audit-system-fields");

            var catalog = systemFields.OrderBy(attribute => attribute.LogicalName, StringComparer.Ordinal)
                .Select(attribute => FormattableString.Invariant($"{attribute.LogicalName}:{attribute.AttributeType}:create={attribute.IsValidForCreate}:update={attribute.IsValidForUpdate}"));
            return organization + " " + string.Join(' ', summary) + " steps=" +
                DescribeSlotRequestCreateSteps(service, token) + " system=" + string.Join(',', catalog);
        });
    }

    /// <summary>
    /// 用正式 Create 訊息及 new_slotrequest filter 查同步步驟，只投影啟用狀態、階段與 Calling User／指定身分。
    /// Lookup 僅用於驗型別及判斷是否設定，任何使用者 ID、名稱或步驟設定內容均不保存或輸出。
    /// </summary>
    private static string DescribeSlotRequestCreateSteps(ReadOnlyOrganizationService service, CancellationToken token)
    {
        var message = Read(service, "sdkmessage", MessageColumns,
            criteria => criteria.AddCondition("name", ConditionOperator.Equal, "Create"), token).SingleOrDefault() ??
            throw Invalid("slot-audit-create-message");
        var filter = Read(service, "sdkmessagefilter", FilterColumns, criteria =>
        {
            criteria.AddCondition("sdkmessageid", ConditionOperator.Equal, message.Id);
            criteria.AddCondition("primaryobjecttypecode", ConditionOperator.Equal, "new_slotrequest");
        }, token).SingleOrDefault() ?? throw Invalid("slot-audit-create-filter");
        var query = new QueryExpression("sdkmessageprocessingstep")
        {
            TopCount = 17,
            ColumnSet = new ColumnSet("stage", "statecode", "mode", "rank", "impersonatinguserid")
        };
        query.Criteria.AddCondition("sdkmessagefilterid", ConditionOperator.Equal, filter.Id);
        query.Criteria.AddCondition("sdkmessageid", ConditionOperator.Equal, message.Id);
        query.Criteria.AddCondition("mode", ConditionOperator.Equal, 0);
        query.AddOrder("sdkmessageprocessingstepid", OrderType.Ascending);
        token.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count is < 1 or > 16) throw Invalid("slot-audit-create-step-count");
        var ids = new HashSet<Guid>();
        var steps = new List<string>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            Identity(row, "sdkmessageprocessingstep", row.Id);
            if (!ids.Add(row.Id) || Choice(row, "mode") != 0) throw Invalid("slot-audit-create-step");
            string runAs = Reference(row, "impersonatinguserid", "systemuser", optional: true) is null ? "calling-user" : "specified-user";
            steps.Add(FormattableString.Invariant($"{Choice(row, "stage")}:{Number(row, "rank")}:{Choice(row, "statecode")}:{runAs}"));
        }
        return string.Join(',', steps.Order(StringComparer.Ordinal));
    }


    /// <summary>
    /// 診斷擁有獨立連線、設定與期限，以唯讀介面將同一已驗身分交給固定觀察流程。
    /// SDK 同步呼叫完成或有界超時後才釋放租約，診斷資源排空後才返回安全摘要或失敗。
    /// </summary>
    private static async Task<string> RunReadOnlyDiagnosticAsync(string organization, string phase,
        Func<ReadOnlyOrganizationService, Guid, CancellationToken, string> read)
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(System.IO.Path.Combine(root, "artifacts", "f3-live", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try
        {
            var lockPath = System.IO.Path.Combine(root, "locks", D365LockName);
            CheckLock(lockPath);
            var catalog = OrganizationCatalog.Load(Repository());
            var target = catalog.GetTest(organization);
            RequireTarget(target, organization);
            using var configuration = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
            var connector = new UserSecretsOrganizationConnector(configuration, static (url, user, password) =>
                new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var lease = connector.Connect(organization);
            var service = new ReadOnlyOrganizationService(lease.Service);
            ProductionGuard.VerifyServer(service, target, deadline.Token);
            var organizationId = RequireServer(service, organization);
            return read(service, organizationId, deadline.Token);
        }
        catch (Exception failure)
        {
            throw SafeFailure(phase, failure, (exception, operation) =>
            {
                _ = diagnostics.Report(exception, operation, notify: false);
            });
        }
    }

    /// <summary>最多讀 31 筆以偵測截斷；未知、重複或落在短窗外的列都不納入可發布結果。</summary>
    private static string TraceSummary(ReadOnlyOrganizationService service, Guid organizationId, DateTime start, DateTime end, CancellationToken token)
    {
        const string type = "SpeechMessage.Dynamics.Platform.Plugins.ChannelPool.SlotRequestPlugin";
        token.ThrowIfCancellationRequested();
        var organization = service.Retrieve("organization", organizationId, new ColumnSet("plugintracelogsetting"));
        Identity(organization, "organization", organizationId);
        var setting = organization.GetAttributeValue<OptionSetValue>("plugintracelogsetting");
        if (setting is not { Value: >= 0 and <= 2 }) throw Invalid("trace-setting");
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression("plugintracelog")
        {
            TopCount = 31,
            ColumnSet = new ColumnSet("typename", "createdon", "messageblock", "exceptiondetails")
        };
        query.AddOrder("createdon", OrderType.Ascending);
        query.AddOrder("plugintracelogid", OrderType.Ascending);
        query.Criteria.AddCondition("typename", ConditionOperator.Equal, type);
        query.Criteria.AddCondition("createdon", ConditionOperator.OnOrAfter, start);
        query.Criteria.AddCondition("createdon", ConditionOperator.LessThan, end);
        query.Criteria.AddCondition("exceptiondetails", ConditionOperator.NotNull);
        var rows = service.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 30) throw Invalid("trace-count");
        var ids = new HashSet<Guid>();
        var groups = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows.Entities)
        {
            Identity(row, "plugintracelog", row.Id);
            if (!ids.Add(row.Id) || row.GetAttributeValue<string>("typename") != type ||
                row.GetAttributeValue<DateTime?>("createdon") is not DateTime time || time < start || time >= end ||
                row.GetAttributeValue<string>("exceptiondetails") is not { Length: > 0 } details) throw Invalid("trace-row");
            var classification = SummarizeAllocationTrace(details + "\n" + row.GetAttributeValue<string>("messageblock"));
            groups[classification] = groups.GetValueOrDefault(classification) + 1;
        }
        var summary = string.Join(";", groups.Select(item => item.Key + "=" + item.Value.ToString(CultureInfo.InvariantCulture)));
        return FormattableString.Invariant($"F3 trace setting={setting.Value} rows={ids.Count} classes={summary}");
    }

    /// <summary>只輸出本檔定義的分類。外掛 fault 可包含未核定的伺服器訊息，禁止傳出原文、局部字串或正規式擷取值。</summary>
    internal static string SummarizeAllocationTrace(string remote)
    {
        var labels = new List<string>(14);
        if (remote.Contains("F3 invalid or conflicting pool state.", StringComparison.Ordinal)) labels.Add("invariant");
        if (remote.Contains("PoolData.Lock(", StringComparison.Ordinal)) labels.Add("lock");
        if (remote.Contains("MissingMethodException", StringComparison.Ordinal) ||
            remote.Contains("FileNotFoundException", StringComparison.Ordinal) ||
            remote.Contains("TypeLoadException", StringComparison.Ordinal)) labels.Add("assembly-load");
        if (remote.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
            remote.Contains("SqlException", StringComparison.Ordinal)) labels.Add("storage");
        if (remote.Contains("privilege", StringComparison.OrdinalIgnoreCase) ||
            remote.Contains("SecurityException", StringComparison.Ordinal)) labels.Add("permission");
        if (remote.Contains("Sandbox", StringComparison.OrdinalIgnoreCase)) labels.Add("sandbox");
        if (remote.Contains("PoolData.OperationTime(", StringComparison.Ordinal)) labels.Add("operation-time-frame");
        if (remote.Contains("SlotRequestPlugin.Process(", StringComparison.Ordinal)) labels.Add("process-frame");
        if (remote.Contains("PoolData.ValidateChannel(", StringComparison.Ordinal)) labels.Add("channel-frame");
        if (remote.Contains("PoolData.ValidateSlots(", StringComparison.Ordinal)) labels.Add("slots-frame");
        if (remote.Contains("PoolData.RunCore(", StringComparison.Ordinal)) labels.Add("pipeline-frame");
        if (remote.Contains("Operation=SlotRequest Product=Unresolved", StringComparison.Ordinal)) labels.Add("scope-unresolved");
        if (remote.Contains("Operation=SlotRequest Product=GoodShepherd2", StringComparison.Ordinal) ||
            remote.Contains("Operation=SlotRequest Product=GoodButler", StringComparison.Ordinal)) labels.Add("scope-resolved");
        foreach (var guard in new[] { "target-createdby", "target-createdon", "target-modifiedby", "target-modifiedon",
            "target-owner", "target-organization", "target-state", "target-status", "target-name", "target-result",
            "target-createdonbehalfby", "target-modifiedonbehalfby", "target-version", "target-import-sequence",
            "target-overridden-createdon", "target-timezone-rule", "target-utc-conversion", "target-channel", "target-slot",
            "target-diagnostic-output", "target-system-projection", "target-unexpected", "target-rejection-limit", "operation-time" })
            if (HasExactGuardMarker(remote, "F3 SlotRequestGuard=" + guard)) labels.Add(guard);
        return labels.Count == 0 ? "unclassified" : string.Join(',', labels);
    }

    /// <summary>標籤須完整終止，不把較長標籤或任意字串前綴誤判成固定故障；只回布林，不保留原文。</summary>
    private static bool HasExactGuardMarker(string remote, string marker)
    {
        int offset = 0;
        while (true)
        {
            var index = remote.IndexOf(marker, offset, StringComparison.Ordinal);
            if (index < 0) return false;
            offset = index + marker.Length;
            if (offset == remote.Length || char.IsWhiteSpace(remote[offset])) return true;
        }
    }
}
