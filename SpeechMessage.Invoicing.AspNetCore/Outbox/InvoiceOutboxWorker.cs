/*
檔案整體說明
目的與定位：由 ASP.NET Core 主機擁有的電子發票背景服務，逐批派送一個由可信組合根指定的平台賣方工作。
主要功能與流程：在短範圍內重讀設定、驗證版次後領件。每筆租約建立獨立 DI 範圍，按需查旗標選擇首送或權威查詢。超過連續不確定門檻時暫停該通道。
使用邊界與維護：本服務只有部署授權的賣方識別與有界批次，不保存登入、秘密、回執或買方。SQL 由儲存端在每次呼叫內釋放；通道由該筆 DI 範圍釋放。收到停止訊號後不再領取，讓當前批次在原時限內排空，再取消在途並以獨立短期限交回其餘租約，最後釋放 DI 範圍和輪詢計時器。失敗遵守原操作先查旗標並送共用診斷。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.AspNetCore.Outbox;

/// <summary>限於組合根已驗證的一個賣方。領取堅持目前版次，工作快照最長只留到批次排空。</summary>
/// <param name="scopes">主機擁有，逐批或逐工作借用 scoped 相依。</param>
/// <param name="sellerScope">可信組合根提供的賣方授權範圍，禁止由 HTTP 繫結。</param>
/// <param name="clock">主機提供的時鐘與有界計時器工廠。</param>
/// <param name="scheduleScope">組合根授權的排程範圍；獨立測試主機可省略排程。</param>
public sealed class InvoiceOutboxWorker(IServiceScopeFactory scopes, SellerScope sellerScope, TimeProvider clock,
    JobScope? scheduleScope = null)
    : BackgroundService
{
    /// <summary>限制每個賣方的排程批次與實際在途數，並讓輪詢快速交回未使用租約。</summary>
    private const int BatchSize = 12;

    /// <summary>限制每個主機的單賣方並行數，發票與通道狀態只在這個有界批次存活。</summary>
    private const int PerSellerConcurrency = 4;

    /// <summary>每輪到下一輪之間的空閒時間，可立即由主機停止權杖取消。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>當前批次排空前的最長工作時間，低於資料庫租約四分之一時間。</summary>
    private static readonly TimeSpan BatchDeadline = TimeSpan.FromSeconds(30);

    /// <summary>對同一賣方通道與版次連續三批無法確認時暫停短時間。</summary>
    private const int FailureLimit = 3;

    /// <summary>在主機啟動後輪詢。先阻止新領件，再等當前批次及獨立清理完成。</summary>
    /// <param name="stoppingToken">只控制等待與領件，不當成已開始工作的失敗證據。</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        (string Channel, long Epoch)? lastRoute = null;
        var failedBatches = 0;
        var resumeAt = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(PollInterval, clock);
        try
        {
            if (scheduleScope is not null)
            {
                await using var scheduleServices = scopes.CreateAsyncScope();
                var scheduler = scheduleServices.ServiceProvider.GetRequiredService<IJobScheduler>();
                await InvoiceDepositDeadlineJob.ScheduleAsync(scheduler, sellerScope, scheduleScope, stoppingToken)
                    .ConfigureAwait(false);
                await BlankTrackDeadlineJob.ScheduleAsync(scheduler, sellerScope, scheduleScope, stoppingToken)
                    .ConfigureAwait(false);
            }

            do
            {
                await using var batchScope = scopes.CreateAsyncScope();
                var profiles = batchScope.ServiceProvider.GetRequiredService<ISellerProfileStore>();
                var seller = await profiles.FindByScopeAsync(sellerScope, stoppingToken).ConfigureAwait(false);
                if (seller is null || seller.Scope != sellerScope || seller.Scope.Kind != SellerKind.Platform ||
                    seller.Mode != IssueMode.Managed || seller.Environment != InvoicingEnvironment.Test ||
                    !seller.TransmissionEnabled)
                {
                    continue;
                }
                var route = (seller.ChannelName, seller.CredentialEpoch);
                if (lastRoute != route)
                {
                    lastRoute = route;
                    failedBatches = 0;
                    resumeAt = DateTimeOffset.MinValue;
                }
                var now = clock.GetUtcNow();
                if (now < resumeAt || stoppingToken.IsCancellationRequested)
                {
                    continue;
                }

                var attempted = await RunBatchAsync(batchScope.ServiceProvider, seller, now, stoppingToken)
                    .ConfigureAwait(false);
                if (attempted is not null)
                {
                    failedBatches = attempted.Value ? 0 : failedBatches + 1;
                    if (failedBatches >= FailureLimit)
                    {
                        failedBatches = 0;
                        resumeAt = clock.GetUtcNow().AddMinutes(1);
                    }
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 等待或領取的取消屬主機停止；已領取的項目由批次 finally 交回。
        }
        catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
        {
            ExceptionReporting.Report(failure, "Invoicing.OutboxWorker", CancellationToken.None);
            throw;
        }
    }

    /// <summary>用單一儲存範圍領件；工作每筆都重驗版次，當前批次皆返回才釋放外層範圍。</summary>
    /// <returns>成功收斂或沒有暫時性失敗為 true；當批無工作為 null。</returns>
    private async Task<bool?> RunBatchAsync(IServiceProvider provider, SellerProfile seller, DateTimeOffset now,
        CancellationToken stoppingToken)
    {
        var store = provider.GetRequiredService<IOutboxStore>();
        // 領取後刻意不以主機停機權杖中斷 SQL 回傳，避免已提交但失去欲交回租約的清單。
        using var claimDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10), clock);
        stoppingToken.ThrowIfCancellationRequested();
        var leases = await store.ClaimAsync(sellerScope, Guid.NewGuid(), now, now.AddMinutes(3), BatchSize,
            claimDeadline.Token).ConfigureAwait(false);
        if (leases.IsEmpty)
        {
            return null;
        }

        var unsuccessful = 0;
        using var batchDeadline = new CancellationTokenSource(BatchDeadline, clock);
        try
        {
            await Parallel.ForEachAsync(leases,
                new ParallelOptions { MaxDegreeOfParallelism = PerSellerConcurrency, CancellationToken = batchDeadline.Token },
                async (lease, cancellationToken) =>
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    if (!await RunLeaseAsync(seller, lease, cancellationToken).ConfigureAwait(false))
                    {
                        Interlocked.Increment(ref unsuccessful);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (batchDeadline.IsCancellationRequested)
        {
            ExceptionReporting.Report(new TimeoutException("Exchange batch deadline elapsed."), "Invoicing.OutboxBatch", CancellationToken.None);
            unsuccessful++;
        }
        finally
        {
            using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10), clock);
            foreach (var lease in leases)
            {
                try
                {
                    await store.ReleaseAsync(sellerScope, lease, cleanupDeadline.Token).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
                {
                    ExceptionReporting.Report(failure, "Invoicing.ReleaseOutbox", CancellationToken.None);
                    if (cleanupDeadline.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }
        return unsuccessful == 0;
    }

    /// <summary>只在當前租約內取得正確的同賣方設定及具名通道，任何偏差都不出站。</summary>
    private async Task<bool> RunLeaseAsync(SellerProfile claimed, OutboxLease lease, CancellationToken cancellationToken)
    {
        await using var jobScope = scopes.CreateAsyncScope();
        var provider = jobScope.ServiceProvider;
        var current = await provider.GetRequiredService<ISellerProfileStore>()
            .FindByScopeAsync(sellerScope, cancellationToken).ConfigureAwait(false);
        if (current is null || current.Scope != sellerScope || current.CredentialEpoch != lease.CredentialEpoch ||
            current.ChannelName != claimed.ChannelName || current.Environment != claimed.Environment ||
            current.Mode != IssueMode.Managed || !current.TransmissionEnabled)
        {
            return false;
        }

        var channel = provider.GetRequiredKeyedService<IInvoiceChannel>(current.ChannelName);
        var invoices = provider.GetRequiredService<IInvoiceStore>();
        var executor = provider.GetRequiredService<OperationExecutor>();
        if (lease.QueryRequired)
        {
            await provider.GetRequiredService<UnknownResolver>()
                .ResolveAsync(current, lease, channel, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await executor.ExecuteIssueAsync(current, lease, channel, cancellationToken).ConfigureAwait(false);
        }
        var operation = await invoices.FindOperationAsync(sellerScope, lease.OperationId, cancellationToken)
            .ConfigureAwait(false);
        return operation?.Invoice.State is InvoiceState.Issued or InvoiceState.Deposited or InvoiceState.NeedsFix;
    }
}
