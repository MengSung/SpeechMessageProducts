/*
檔案整體說明
目的與定位：C-012 的 F4 可選跨 Host Channel 順序控制。在需要同一 Channel 換版協調時，以固定已重驗
產品、組織、Channel 產生 SQL 鎖鍵，既有 handler 與原子容量預留維持各自的職責。
主要功能與流程：檢查本次 scoped 權威標記後借入 F4 SQL 鎖，等待上限一秒；忙碌轉為有限排程延期。
拿到鎖後使用不超過九十秒的合作期限執行回呼；回呼排空後再釋放鎖、連線與取消註冊，並只在 SQL 鎖
逾時或本執行期限觸發時記延期。真正例外由既有 F4 捕捉，不以補排吞掉。
使用邊界與維護：SQL 鎖屬該 Hangfire 連線，隨連線中斷由 SQL 釋放。沒有多租戶共享的 mutable
監控狀態；同一 scoped 回呼只留至 await 完成，呼叫端必須給下游連線／傳輸有界期限，不能以提前釋放鎖
忽略仍在進行的副作用。有界測試使用真 LocalDB 多 Host、不同分區與取消釋放，不連真實環境。
*/
using System.Security.Cryptography;
using System.Text;
using Hangfire.Storage;

namespace SpeechMessage.Scheduling.Hangfire;

/// <summary>只為當次已重驗 F4 工作持有短期 SQL Channel 執行權，不藉此扣除容量張數。</summary>
internal sealed class SqlChannelJobGate(HangfireSchedulingRuntime runtime, ScheduledJobExecution execution) :
    IChannelJobGate
{
    private static readonly TimeSpan AcquisitionLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ExecutionLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ContentionDelay = TimeSpan.FromSeconds(20);

    /// <summary>取得分散鎖並執行一個已重驗回呼；回呼中的所有外部動作需等待完成後才能移交下一工作。</summary>
    public async Task<bool> RunAsync(JobScope scope, Guid channelId, Func<CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        if (channelId == Guid.Empty)
            throw new ArgumentException("A server-verified Channel is required.", nameof(channelId));
        if (!execution.IsExecuting || execution.ValidatedScope != scope || execution.IsChannelGateRunning ||
            scope.OrganizationId != runtime.Options.OrganizationId ||
            !string.Equals(scope.Product, runtime.Options.Product, StringComparison.Ordinal))
            throw new InvalidOperationException("The Channel gate requires the current verified F4 execution scope.");

        execution.IsChannelGateRunning = true;
        try
        {
            return await RunUnderSqlLeaseAsync(scope, channelId, work, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            execution.IsChannelGateRunning = false;
        }
    }

    private async Task<bool> RunUnderSqlLeaseAsync(JobScope scope, Guid channelId, Func<CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        var identity = $"{scope.Product}:{scope.OrganizationId:N}:{channelId:N}";
        var address = "channel-gate:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        using var connection = runtime.Storage.GetConnection();
        IDisposable held;
        try
        {
            held = connection.AcquireDistributedLock(address, AcquisitionLimit);
        }
        catch (DistributedLockTimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Defer();
        }

        using (held)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(ExecutionLimit);
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                await work(deadline.Token).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return !deadline.IsCancellationRequested || Defer();
            }
            catch (OperationCanceledException exception) when (deadline.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested && exception.CancellationToken == deadline.Token)
            {
                return Defer();
            }
        }
    }

    private bool Defer()
    {
        var resume = runtime.Clock.UtcNow.ToUniversalTime().Add(ContentionDelay);
        if (execution.DeferredUntil is not { } existing || existing < resume)
            execution.DeferredUntil = resume;
        return false;
    }
}
