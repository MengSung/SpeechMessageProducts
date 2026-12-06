/*
檔案整體說明
目的與定位：F11 好牧人主機連接 F3 固定產品憑證、F5 唯一推播出口與真 Dataverse adapter 的組合接縫，不新增外部發送端點或產品事件行為。
主要功能與流程：每次同步入場上限三十二操作，沒有等待佇列；借獨立 lease、membership 與 send record，將伺服器 correlation 原值交正式 Gateway。F5 完整權威查詢與測試租戶保護不變，紀錄 CAS 完成後才返回純值結果，所有 adapter 先釋放再歸還 SDK。啟用額度時真 F5 核對完整名單後才預扣，借同一 SDK 依原結果結算；無設定沿原路徑。
固定 T00、平台帳戶或含平台案件提示的呼叫由平台分流驗證，查收件人與提交發送紀錄各自借還短期租約。以伺服器事件識別選擇收件規則，核准及駁回通知只允許當案申請人。唯有驗證完成才使用 T00 憑證，發送鍵綁定正式案件。
使用邊界與維護：全部依賴由同一產品 Host 借入；不持有跨操作的 SDK、身分、收件人或訊息。每次三十秒合作期限，單次同步 SDK 沿 manager 的既有 transport deadline 並完整等待返回，不以遺棄 Task 假裝取消。Dispose 先拒收並給三十秒 drain，必要時取消後仍等全部資源歸還；HttpClient、目錄與 manager 由外層 owner 在本轉接排空後處置。禁止修改 F5 SendAsync 或 F8 AuditEntry。
*/
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;
using System.Runtime.ExceptionServices;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

namespace SpeechMessageProducts.GoodShepherd2.Web.Observability;

/// <summary>固定產品主機的推播轉接；共享欄位只保存 owner 與計數，每次資料都留在單一方法區域。</summary>
internal sealed class GoodShepherd2LinePushGateway(Guid organizationId, IDataverseConnectionManager manager,
    ILineCredentialExecutor credentials, LinePushClient client, ExceptionDiagnostics diagnostics,
    Guid platformAccountId = default, SpeechMessageOaWebhookConfiguration? t00 = null, IReviewOperatorRoster? roster = null,
    IQuotaLedgerFactory? quota = null)
    : ILinePushGateway, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource shutdown = new();
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int active;
    private bool stopping;
    private Task? disposal;

    /// <summary>同一 lease 內使用真 F5 adapter，不把 caller scope 視為授權，真正故障交共用 diagnostics。</summary>
    public async Task<LinePushGatewayResult> SendAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
        IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(stopping, this);
            if (active >= 32) throw new InvalidOperationException("Push operation capacity is exhausted.");
            active++;
        }
        IClientLease? lease = null;
        Exception? primary = null;
        LinePushGatewayResult? result = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token, deadline.Token);
            try
            {
                ArgumentNullException.ThrowIfNull(scope);
                if (scope.PlatformApplicationId.HasValue || t00?.ChannelId == scope.ChannelKey ||
                    platformAccountId != Guid.Empty && scope.TenantId == platformAccountId)
                {
                    // 平台事件保留既有 B 類通道；教會計費事件不能使用平台分流躲開原教會及預扣。
                    if (quota is not null && QuotaPushDecorator.IsCharged(category, correlationId))
                        throw new QuotaPushDeniedException(QuotaReservationStatus.ScopeRejected);
                    if (string.IsNullOrEmpty(correlationId))
                        throw new ArgumentException("A bounded server operation identity is required.", nameof(correlationId));
                    var recipientRule = PlatformRecipientRule.ApplicantOrOperator;
                    if (correlationId.StartsWith(InitialReviewNotification.OperationPrefix, StringComparison.Ordinal))
                        recipientRule = PlatformRecipientRule.OperatorsOnly;
                    else if (correlationId.StartsWith(ReviewApprovalFollowUp.OperationPrefix, StringComparison.Ordinal) ||
                        correlationId.StartsWith(ReviewRejectionFollowUp.OperationPrefix, StringComparison.Ordinal))
                        recipientRule = PlatformRecipientRule.ApplicantOnly;
                    var platform = new PlatformPushDependencies(organizationId, manager, platformAccountId, t00, roster, diagnostics,
                        recipientRule);
                    var gateway = new LinePushGateway(GoodShepherd2Product.Name, platform, client, platform, platform,
                        (failure, name) => diagnostics.Report(failure, name, ct), new PushSafetyOptions());
                    // 平台案件是發送範圍的一部分。先保留原事件識別，再穩定綁定案件，避免跨案沿用舊接受紀錄。
                    string key = scope.PlatformApplicationId is Guid application
                        ? FormattableString.Invariant($"platform:{application:N}:{correlationId}") : correlationId;
                    result = await gateway.SendAsync(scope, recipientUserIds, messages, category, key, operation.Token).ConfigureAwait(false);
                }
                else
                {
                    lease = manager.Acquire(operation.Token);
                    operation.Token.ThrowIfCancellationRequested();
                    using var membership = new DataverseRecipientMembership(lease.Service, organizationId, GoodShepherd2Product.Name);
                    using var records = new DataverseSendRecordStore(lease.Service, organizationId, GoodShepherd2Product.Name);
                    QuotaPushDecorator? charge = null;
                    if (quota is not null && QuotaPushDecorator.IsCharged(category, correlationId))
                    {
                        string[] recipients = QuotaPushDecorator.CaptureRecipients(recipientUserIds);
                        recipientUserIds = recipients;
                        charge = new QuotaPushDecorator(records, new QuotaLedgerService(quota.Create(lease.Service)),
                            organizationId, recipients.Length);
                    }
                    var gateway = new LinePushGateway(GoodShepherd2Product.Name, credentials, client, membership,
                        charge is null ? records : charge,
                        (failure, name) => { if (failure is not QuotaPushDeniedException) diagnostics.Report(failure, name, ct); },
                        new PushSafetyOptions());
                    result = await gateway.SendAsync(scope, recipientUserIds, messages, category, correlationId, operation.Token).ConfigureAwait(false);
                    if (charge is not null) await charge.CompleteOperationAsync(result).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException exception) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested && !shutdown.IsCancellationRequested)
            { throw new TimeoutException("Push operation exceeded its cooperative deadline.", exception); }
        }
        catch (QuotaPushDeniedException expected) { primary = expected; }
        catch (Exception exception)
        {
            primary = exception;
            diagnostics.Report(exception, "GoodShepherd2.Push.Send", ct);
            if (lease is not null)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.Push.Fault"); }
            }
        }
        finally
        {
            try { lease?.Dispose(); }
            catch (Exception cleanup)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.Push.Release");
                primary ??= cleanup;
            }
            finally
            {
                lock (gate)
                {
                    active--;
                    if (stopping && active == 0) drained.TrySetResult();
                }
            }
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return result!;
    }

    /// <summary>唯一關閉工作可重入；不關借用 client、目錄、manager 或 diagnostics。</summary>
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            stopping = true;
            if (active == 0) drained.TrySetResult();
            return new(disposal ??= DisposeCoreAsync());
        }
    }

    /// <summary>先有界等待正常完成，再合作取消；所有同步 SDK 真正返回及歸還前不宣稱已 drain。</summary>
    private async Task DisposeCoreAsync()
    {
        try { await drained.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
        catch (TimeoutException) { await shutdown.CancelAsync().ConfigureAwait(false); }
        finally
        {
            await drained.Task.ConfigureAwait(false);
            shutdown.Dispose();
        }
    }
}
