/*
 * 檔案整體說明
 * 目的與定位：把已建立的教會試用期滿時點接入 F4 單次排程。
 * 主要流程：以啟用確認的教會及名額讀回已保存的 UTC 試用期限，歸還連線後才呼叫 F4。以固定產品、部署組織及教會 ID
 * 提交同一工作鍵，重送沿用原期限，由 F4 持久化並排除舊工作版本。到期由 F4 重驗組織與租戶。
 * 使用邊界與維護：作業內容為空，沒有金流、教會資料、憑證或使用者識別。G1 的處理器只發出
 * 固定到期紀錄。G4-2 權威處理器已配置才在同一工作 scope 委派，缺時沿原紀錄且無銀行或名額操作。
 * 資源與驗證：讀取操作獨佔短期 SDK 租約，失敗時歸還且淘汰異常租約。次要清理故障交共用診斷，保留原失敗或取消。
 * 本類別沒有快取、計時器或 worker。F4 擁有原子寫入、取消及排空。
 * 合成測試核對不同教會的工作鍵、錯名額與期限拒絕、重送沿用原期限以及到期診斷。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>在固定組織中排定試用期限，並接收由 F4 重驗通過的到期事件。</summary>
internal sealed class TrialExpiryJob(Guid organizationId, IJobScheduler scheduler, ILogger<TrialExpiryJob> logger,
    ITrialExpiryProcessor? processor = null)
    : IScheduledJobHandler
{
    private const string HandlerName = "trial-expiry";
    private const string EmptyPayload = "{}";
    private static readonly Action<ILogger, Exception?> LogTrialExpired = LoggerMessage.Define(
        LogLevel.Information, new EventId(4301, "TrialExpiryRecorded"), "Trial expiry job reached its scheduled time.");

    /// <summary>工作名稱固定，持久化記錄與 F4 分派使用同一值。</summary>
    public string Name => HandlerName;

    /// <summary>以短期租約核對當前試用教會與配發名額，只將已保存的期限交付排程。</summary>
    internal Task ScheduleForActivationAsync(IDataverseConnectionManager manager, Guid tenantId, Guid slotId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || slotId == Guid.Empty)
            throw new ArgumentException("A verified trial tenant and slot are required.");

        DateTimeOffset expiresAtUtc;
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            var account = lease.Service.Retrieve("account", tenantId, new ColumnSet(
                "new_product", "statecode", "new_istenant", "new_istesttenant", "new_lifecyclestatus",
                "new_channelslot", "new_trialenddate"));
            ct.ThrowIfCancellationRequested();
            if (account is not { LogicalName: "account" } || account.Id != tenantId ||
                account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != 100000002 ||
                account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } slot ||
                slot.Id != slotId || slot.KeyAttributes.Count != 0 ||
                account.GetAttributeValue<DateTime?>("new_trialenddate") is not { } date ||
                date == default || date.Kind == DateTimeKind.Local)
                throw new InvalidOperationException("The saved trial deadline or its scope is invalid.");

            // SDK 可能以 Unspecified 交付伺服器的 UTC 值。此處只標記其語意，不經主機時區換算。
            expiresAtUtc = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup)
                {
                    ExceptionReporting.Report(cleanup, "GoodShepherd2.TrialExpiry.FaultLease", CancellationToken.None);
                }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                ExceptionReporting.Report(cleanup, "GoodShepherd2.TrialExpiry.ReleaseLease", CancellationToken.None);
            }
        }

        return ScheduleAsync(tenantId, expiresAtUtc, ct);
    }

    /// <summary>以權威 UTC 截止時間排定單一教會的工作。同一教會重送必須沿用已保存的到期時間。</summary>
    internal Task ScheduleAsync(Guid tenantId, DateTimeOffset expiresAtUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || expiresAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("A verified trial tenant and UTC expiry are required.");
        var key = new JobKey(GoodShepherd2Product.Name, HandlerName, tenantId.ToString("N"));
        var scope = new JobScope(GoodShepherd2Product.Name, organizationId, tenantId);
        return scheduler.ScheduleAsync(key, expiresAtUtc, scope, EmptyPayload, ct);
    }

    /// <summary>核對工作屬於本部署的教會。有 G4-2 權威轉接即等候，缺少時記錄既有到期事件。</summary>
    public Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != organizationId ||
            scope.TenantId is not { } tenantId || tenantId == Guid.Empty || payloadJson != EmptyPayload)
            throw new InvalidOperationException("Trial expiry job scope is invalid.");
        if (processor is not null && organizationId == D365TenantApplicationAccountLookup.TestOrganizationId)
            return processor.ProcessAsync(organizationId, tenantId, ct);
        LogTrialExpired(logger, null);
        return Task.CompletedTask;
    }

    /// <summary>只在 F4 已完成組裝的部署加入 scoped 處理器，沿用同一 scheduler 和執行範圍驗證。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (!builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions))) return;
        builder.Services.AddScoped(provider => new TrialExpiryJob(
            provider.GetRequiredService<SchedulingOptions>().OrganizationId,
            provider.GetRequiredService<IJobScheduler>(), provider.GetRequiredService<ILogger<TrialExpiryJob>>(),
            provider.GetService<ITrialExpiryProcessor>()));
        builder.Services.AddScoped<IScheduledJobHandler>(provider => provider.GetRequiredService<TrialExpiryJob>());
    }
}
