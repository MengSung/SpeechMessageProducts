/*
檔案整體說明
目的與定位：線 C 的 G4-3 每日訊息對帳排程，比較 F5 帳本與同一 Channel 的 LINE 用量，
透過既有 F4 與 F3 的權威目錄，不建立第二個工作伺服器或憑證來源。
主要功能與流程：可信部署顯式啟用且提供唯一來源後，啟動時在台北 03:30 登錄組織級工作。
執行時重驗組織、產品及空工作內容，以固定台北日和完整核對的可服務 Channel 清冊逐一執行。
使用邊界與維護：名冊只取不含秘密的中繼資料，租約在對帳 I/O 前歸還。每次執行只保留有界純值，
不跨工作共享租約、Channel 狀態或快取。F4 管理取消、重試、工作 scope 及排空。
正式對帳埠以組織／產品／Channel／台北日原子保存；同日重播回原鍵。註冊錯誤走共用診斷，
目錄查詢和釋放的雙重失敗保留兩個原例外。缺正式來源時停止啟用，不退回測試替身。
*/
using System.Runtime.ExceptionServices;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Quota;

/// <summary>由線 C 組合點接入既有 F4 與權威對帳埠。</summary>
internal static class QuotaReconcileSchedule
{
    /// <summary>唯有固定部署與服務描述子均已備妥才註冊；組合階段不解析服務或開連線。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("Quota:ReconcileEnabled")) return;

        var services = builder.Services;
        if (!HasSingle<SchedulingOptions>(services) || !HasSingle<IJobScheduler>(services) ||
            !HasSingle<IChannelDirectorySource>(services) || !HasSingle<IChurchClock>(services) ||
            !HasSingle<IQuotaReconcilePort>(services) ||
            services.Any(descriptor => descriptor.ImplementationType == typeof(Registration)))
            throw new InvalidOperationException("每日對帳須有單一正式排程、目錄、台北時鐘及對帳埠。");

        services.AddScoped<QuotaReconcileJob>();
        services.AddScoped<IScheduledJobHandler>(provider => new QuotaReconcileScheduledJob(
            provider.GetRequiredService<SchedulingOptions>().OrganizationId,
            provider.GetRequiredService<IChannelDirectorySource>(), provider.GetRequiredService<QuotaReconcileJob>(),
            provider.GetRequiredService<IChurchClock>()));
        services.AddHostedService<Registration>();
    }

    /// <summary>避免具名測試埠或重複描述子覆蓋正式的未具名服務。</summary>
    private static bool HasSingle<T>(IServiceCollection services) =>
        services.Count(descriptor => descriptor.ServiceType == typeof(T) && !descriptor.IsKeyedService) == 1;

    /// <summary>單次啟動註冊。沒有背景工作、自己的重試或長期租約。</summary>
    private sealed class Registration(SchedulingOptions options, IJobScheduler scheduler, IChannelDirectorySource directory,
        ExceptionDiagnostics diagnostics) : IHostedService
    {
        /// <summary>固定同組織鍵與台北時區，每次重啟由 F4 更新原週期。失敗保留原例外交共用診斷。</summary>
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (options.Product != GoodShepherd2Product.Name || options.OrganizationId == Guid.Empty ||
                    options.OrganizationId != directory.OrganizationId || options.Product != directory.Product)
                    throw new InvalidOperationException("每日對帳的排程與目錄部署範圍不符。");

                var key = new JobKey(options.Product, QuotaReconcileScheduledJob.JobName, $"daily-{options.OrganizationId:N}");
                await scheduler.ScheduleRecurringAsync(key, "30 3 * * *", "Asia/Taipei",
                    new JobScope(options.Product, options.OrganizationId, null), "{}", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                diagnostics.Report(exception, "GoodShepherd2.QuotaReconcile.Register", cancellationToken);
                throw;
            }
        }

        /// <summary>由 F4 唯一持有週期與執行中工作；正常停機沒有新 I/O 或清除既有週期。</summary>
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>F4 單次作用域內的處理器，只借用固定產品目錄與對帳規則。任何 Channel 失敗由 F4 處理。</summary>
internal sealed class QuotaReconcileScheduledJob(Guid organization, IChannelDirectorySource directory,
    QuotaReconcileJob job, IChurchClock clock) : IScheduledJobHandler
{
    /// <summary>持久排程與處理器契約的固定名稱。</summary>
    internal const string JobName = "quota-reconcile";

    /// <summary>僅接受 F4 核定的固定工作名稱。</summary>
    public string Name => JobName;

    /// <summary>在任何資料存取前重驗範圍。每次只處理一個 Channel，重疊回合的唯一性由正式對帳埠保護。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organization == Guid.Empty || scope.OrganizationId != organization || directory.OrganizationId != organization ||
            scope.Product != GoodShepherd2Product.Name || directory.Product != scope.Product ||
            scope.TenantId is not null || payloadJson != "{}")
            throw new InvalidOperationException("每日對帳的工作範圍不符。");

        var date = clock.TodayInChurch("Asia/Taipei");
        var day = date.Year * 10000 + date.Month * 100 + date.Day;
        var channelKeys = await ReadChannelKeysAsync(ct).ConfigureAwait(false);
        foreach (var channelKey in channelKeys)
        {
            ct.ThrowIfCancellationRequested();
            await job.RunAsync(new QuotaChannelDay(organization, scope.Product, channelKey, day), ct).ConfigureAwait(false);
        }
    }

    /// <summary>先核對所有列的產品與唯一鍵，失敗不交任何對帳。結束目錄租約後才移交純數字鍵。</summary>
    private async Task<IReadOnlyList<string>> ReadChannelKeysAsync(CancellationToken ct)
    {
        var lease = await directory.OpenAsync(ct).ConfigureAwait(false);
        Exception? primary = null;
        IReadOnlyList<string> channels = [];
        try
        {
            var rows = await lease.ReadAsync(false, ct).ConfigureAwait(false);
            if (rows.Count > 256)
                throw new InvalidOperationException("每日對帳的 Channel 目錄超過既有容量上限。");

            var ids = new HashSet<Guid>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var active = new List<string>(rows.Count);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (row is null || row.Product != GoodShepherd2Product.Name || row.Id == Guid.Empty ||
                    !WebhookOptions.IsValidChannelId(row.ChannelKey) || !Enum.IsDefined(row.Status) ||
                    row.TokenEncrypted is not null || row.SecretEncrypted is not null ||
                    !ids.Add(row.Id) || !keys.Add(row.ChannelKey))
                    throw new InvalidOperationException("每日對帳的 Channel 身分或目錄內容無效。");
                if (row.Status is DirectoryChannelStatus.Operating or DirectoryChannelStatus.Full)
                    active.Add(row.ChannelKey);
            }
            channels = active;
        }
        catch (Exception exception)
        {
            primary = exception;
        }

        try
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanup) when (primary is not null)
        {
            throw new AggregateException("每日對帳的 Channel 讀取與租約釋放均失敗。", primary, cleanup);
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return channels;
    }
}
