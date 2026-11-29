/*
檔案整體說明
目的與定位：針對 F3 首輪配發在兩個核定測試組織收到的 SDK fault，提供獨立於配發入口的唯讀追蹤。
主要流程：使用既有 catalog、驗證器與 D365 鎖憑據；比對 WhoAmI 與組織正式身分後，查同一 SlotRequestPlugin 在指定 UTC 短窗的追蹤。
使用邊界與維護：不接受 URL 或任意外掛名稱；不用 LINE 憑據，不調整追蹤開關，不建立帳戶、申請或其他業務記錄。
只輸出追蹤開關、筆數與固定的故障標籤；遠端原文與記錄 ID 只在本次投影內存活，不寫入測試輸出或例外；真正故障交共用本機診斷後才拋安全例外。
生命週期與驗證：本案唯一擁有部署設定、專用 SDK 租約及短期取消來源。同步讀回後才釋放租約；取消會阻止下一次 SDK 呼叫。
查詢範圍、過量或正式身分重複不符就拒絕摘要。測試發現不建立連線；離線投影驗證不代表有取得實機追蹤。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Live;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只讀取已具清冊的 2026-11-29 兩輪故障時間窗，並將安全摘要交給當案測試輸出。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F3AllocationTrace")]
public sealed class F3AllocationTraceLiveTests(ITestOutputHelper output)
{
    /// <summary>特定測試組織與配發案例綁定，傳回安全分類供調查，不作為原配發或清理通過的證據。</summary>
    [Theory]
    [InlineData("construction", 1, 47, 49)]
    [InlineData("goodshepherd20", 20, 49, 51)]
    public async Task ReadOnly_SummarizesRejectedSlotRequest(string organization, int count, int startMinute, int endMinute)
    {
        var start = new DateTime(2026, 11, 29, 12, startMinute, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 11, 29, 12, endMinute, 0, DateTimeKind.Utc);
        output.WriteLine(await F3ChannelPoolLiveSupport.ReadAllocationTraceAsync(organization, count, start, end));
    }
}

/// <summary>將固定實機入口與純讀取投影分開；安全標籤由離線契約測試驗證。</summary>
internal static partial class F3ChannelPoolLiveSupport
{
    /// <summary>核對短窗、核定測試端點與 D365 鎖後借用唯讀服務；本案結束即關閉專用連線與設定。</summary>
    internal static async Task<string> ReadAllocationTraceAsync(string organization, int count, DateTime start, DateTime end)
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        await using var diagnostics = new ExceptionDiagnostics(System.IO.Path.Combine(root, "artifacts", "f3-live", "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try { return ReadAllocationTrace(organization, count, start, end, root); }
        catch (Exception failure)
        {
            throw SafeFailure("allocation-trace", failure, (exception, operation) =>
            {
                _ = diagnostics.Report(exception, operation, notify: false);
            });
        }
    }

    /// <summary>每次使用自己擁有的租約執行有界同步讀取；呼叫端在回傳或捕捉失敗後排空共用診斷。</summary>
    private static string ReadAllocationTrace(string organization, int count, DateTime start, DateTime end, string root)
    {
        _ = Product(organization, count);
        if (start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc || end <= start || end - start > TimeSpan.FromMinutes(3))
            throw Invalid("trace-window");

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
        return organization + " " + TraceSummary(service, organizationId, start, end, deadline.Token);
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
            "target-unexpected", "operation-time" })
            if (remote.Contains("F3 SlotRequestGuard=" + guard, StringComparison.Ordinal)) labels.Add(guard);
        return labels.Count == 0 ? "unclassified" : string.Join(',', labels);
    }
}
