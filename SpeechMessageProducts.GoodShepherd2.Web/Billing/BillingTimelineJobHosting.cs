/*
 * 檔案整體說明
 *
 * 目的與定位：將 G4-1 已原子保存的 D1／D5／D8／D11／D12 工作接入 Host 唯一 F4 排程器。
 * 主要流程：Host 啟動後以固定組織級工作鍵登記每分鐘 recovery；recovery 有界領取到期／租約逾期資料列，
 * 再以原 job GUID 與此次 lease owner 排定 scoped execution。執行端重讀 claim 後才派送帳務核心或 D1 F5，
 * 最後以原 RowVersion／owner 確認或釋放。每次 F4 呼叫使用獨立 DI scope 與短期 D365 lease。
 * 信任與隔離：產品、組織、商店及教會皆由 Host／D365 權威來源重建。本文只含固定格式 GUID，不能改寫租戶、
 * 原帳期、工作階段或租約。D12 可處理核定測試教會的欠費／暫停狀態；其他時段不取得此範圍。
 * 併行與資源：同一執行權以資料庫 RowVersion CAS 與隨機 owner fence 保護，租約最長十五分鐘；
 * 工作重新投遞仍沿原 job GUID。沒有自有 timer、queue、cache、Task.Run 或常駐 SDK connection；SQL/F4
 * scheduler 與 IDataverseConnectionManager 由既有 Host 擁有，操作前後等待其同步排空，取消後不假稱完成。
 * 失敗與驗證：未知／逾時結果沿同一工作及付款原單恢復；八次 claim 後轉 RequiresReview，保留固定安全錯誤碼，
 * 不無限重試。合成測試注入 scheduler 故障、舊 owner 重播與 owner CAS 競爭，斷言不會確認錯誤工作。
 * 所有離線證據只證明候選契約，不代表 CR-A-014 已發布或 LiveGS2 已通過。
 */
using System.Text.Json;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>G4-1 F4 durable worker 的固定名稱與啟動登記。</summary>
internal static class BillingTimelineJobHosting
{
    internal const string RecoveryHandlerName = "billing-timeline-recovery";
    internal const string ExecutionHandlerName = "billing-timeline-execution";
    private const int MaximumBatch = 32;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(15);

    /// <summary>只在 goodshepherd20 且既有 F4／D365 前置齊備時註冊 worker，不建立第二個排程器。</summary>
    internal static void Add(IServiceCollection services)
    {
        if (services.SingleOrDefault(descriptor => descriptor.ServiceType == typeof(SchedulingOptions))?.ImplementationInstance
                is not SchedulingOptions options || !LifecycleJobHosting.IsApprovedDeployment(options) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IJobScheduler)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
            return;

        services.TryAddScoped<IBillingTimelineJobStore>(provider => provider.GetRequiredService<D365BillingAuthority>());
        services.TryAddScoped<BillingTimelineJobRecovery>();
        services.AddScoped<IScheduledJobHandler>(provider => provider.GetRequiredService<BillingTimelineJobRecovery>());
        services.TryAddScoped<BillingTimelineJobExecution>();
        services.AddScoped<IScheduledJobHandler>(provider => provider.GetRequiredService<BillingTimelineJobExecution>());
        services.TryAddSingleton<Registration>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<Registration>());
    }

    /// <summary>既有 F4 持有週期定義與 worker；本註冊器不建立 timer 或關機背景工作。</summary>
    private sealed class Registration(SchedulingOptions deployment, IJobScheduler scheduler) : IHostedService
    {
        /// <summary>以固定組織級鍵登記每分鐘恢復工作，重啟不累積不同工作鍵。</summary>
        public Task StartAsync(CancellationToken cancellationToken) => scheduler.ScheduleRecurringAsync(
            new JobKey(deployment.Product, RecoveryHandlerName, "pending"), "* * * * *", "Asia/Taipei",
            new JobScope(deployment.Product, deployment.OrganizationId, null), "{}", cancellationToken);

        /// <summary>排程資料與執行資源由 F4 管理，Host 停止時由 F4 排空。</summary>
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>F4 本文的唯一兩個識別值；job ID 必須等於 F4 BusinessKey，owner 只用來 fence 本次租約。</summary>
internal readonly record struct BillingTimelineJobPayload(Guid JobId, Guid LeaseOwner);

/// <summary>由 F4 組織級週期工作，有限讀取並領取持久帳務工作的恢復器。</summary>
internal sealed class BillingTimelineJobRecovery(SchedulingOptions deployment, IJobScheduler scheduler,
    IBillingTimelineJobStore store, TimeProvider clock, ExceptionDiagnostics diagnostics) : IScheduledJobHandler
{
    /// <summary>只接受固定 recovery handler 與空 JSON 本文。</summary>
    public string Name => BillingTimelineJobHosting.RecoveryHandlerName;

    /// <summary>先 CAS 領取最多三十二筆，再以原 job ID 與 owner 排程；傳輸不明時仍由租約到期復原。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != deployment.Product || deployment.Product != GoodShepherd2Product.Name ||
            scope.OrganizationId != deployment.OrganizationId || deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.TenantId is not null || payloadJson != "{}")
            throw new InvalidOperationException("The billing recovery scope is invalid.");

        var now = clock.GetUtcNow();
        var claims = await store.ClaimDueAsync(now, 32, TimeSpan.FromMinutes(15), ct).ConfigureAwait(false);
        Exception? firstFailure = null;
        foreach (var claim in claims)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var key = new JobKey(deployment.Product, BillingTimelineJobHosting.ExecutionHandlerName,
                    claim.Intent.Id.ToString("N"));
                var jobScope = new JobScope(deployment.Product, deployment.OrganizationId, claim.Intent.Scope.TenantId);
                var payload = JsonSerializer.Serialize(new BillingTimelineJobPayload(claim.Intent.Id, claim.LeaseOwner));
                await scheduler.ScheduleAsync(key, now, jobScope, payload, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                firstFailure ??= exception;
                try
                {
                    await store.RetryAsync(claim, "scheduler-unavailable", clock.GetUtcNow(),
                        D365BillingAuthority.MaximumTimelineJobAttempts, ct).ConfigureAwait(false);
                }
                catch (Exception retryFailure) when (!ct.IsCancellationRequested)
                {
                    diagnostics.Report(retryFailure, "GoodShepherd2.BillingTimeline.ReleaseClaim", ct);
                }
            }
        }
        if (firstFailure is not null)
            throw firstFailure;
    }
}

/// <summary>只執行由 F4 重驗的原帳務工作，完成或重試都使用原 job GUID 與 lease owner。</summary>
internal sealed class BillingTimelineJobExecution(TimeProvider clock, IBillingTimelineJobStore store,
    BillingTimelineJobs jobs, BillingD1NotificationDispatcher d1, ExceptionDiagnostics diagnostics)
    : IScheduledJobHandler
{
    private const int MaximumAttempts = D365BillingAuthority.MaximumTimelineJobAttempts;

    /// <summary>F4 使用的單筆執行處理器名稱固定，不接受本文選擇其他 handler。</summary>
    public string Name => BillingTimelineJobHosting.ExecutionHandlerName;

    /// <summary>重讀同一 claim 後執行對應 Core stage；未知 F5 交付沿原事件退租約恢復。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.TenantId is not { } tenantId || tenantId == Guid.Empty || !TryReadPayload(payloadJson, out var payload))
            throw new InvalidOperationException("The billing execution scope is invalid.");

        var claim = await store.ReadClaimAsync(payload.JobId, payload.LeaseOwner, clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (claim is null || claim.Value.Intent.Scope.TenantId != tenantId)
            return;

        bool retryAttempted = false;
        try
        {
            if (claim.Value.Intent.Stage == BillingTimelineStage.Day1)
            {
                var outcome = await d1.DispatchAsync(scope, claim.Value.Intent, claim.Value.LeaseOwner, ct).ConfigureAwait(false);
                if (outcome != BillingD1DeliveryOutcome.Accepted)
                {
                    retryAttempted = true;
                    await store.RetryAsync(claim.Value, RetryCode(outcome), clock.GetUtcNow(), MaximumAttempts, ct)
                        .ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                var result = await jobs.ExecuteAsync(claim.Value.Intent.Scope, claim.Value.Intent.CycleId,
                    claim.Value.Intent.Stage, ct).ConfigureAwait(false);
                _ = result;
            }

            await store.CompleteAsync(claim.Value, clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            if (!retryAttempted)
            {
                try
                {
                    await store.RetryAsync(claim.Value, "handler-failed", clock.GetUtcNow(), MaximumAttempts, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception releaseFailure) when (!ct.IsCancellationRequested)
                {
                    diagnostics.Report(releaseFailure, "GoodShepherd2.BillingTimeline.ReleaseClaim", ct);
                }
            }
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    /// <summary>本文必須是固定兩欄的標準序列化，不能附加路由、租戶、付款或其他資料。</summary>
    private static bool TryReadPayload(string payloadJson, out BillingTimelineJobPayload payload)
    {
        payload = default;
        if (payloadJson is not { Length: <= 128 })
            return false;
        try
        {
            payload = JsonSerializer.Deserialize<BillingTimelineJobPayload>(payloadJson);
            return payload.JobId != Guid.Empty && payload.LeaseOwner != Guid.Empty &&
                string.Equals(payloadJson, JsonSerializer.Serialize(payload), StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>把工作結果映射為固定無個資代碼，不保存銀行、LINE 或例外原文。</summary>
    private static string RetryCode(BillingD1DeliveryOutcome outcome) => outcome switch
    {
        BillingD1DeliveryOutcome.Unavailable => "recipient-unavailable",
        BillingD1DeliveryOutcome.Uncertain => "recipient-uncertain",
        _ => "recipient-rejected"
    };
}
