/*
 * 檔案整體說明
 * 目的與定位：F9 在好牧人 Program 的單行組合入口，將完整 F3 的固定組織、F8 即時授權、審核引擎及 F5 唯一推播出口接起，不提供新的匿名業務端點。
 * 主要功能與流程：未配置 F3 不替換 Inactive handler；完整時同一容器註冊單一 DataverseApprovalService，窄租約轉接固定 manager，事件 scope 只借用引擎與 gateway。平台分派與恢復介面皆指向同一 F9 owner，平台權威規則由完整的線 A 接線提供。會友註冊用途須與原案交易同時提交，通用 F9 只拒絕該用途的決定。F8 每次重查產品有效角色與權限；若產品組合根提供 IAccessGroupSource，政策只借用本次 SDK lease 驗證 Group 祖先樹，沒有來源時 Group 權限繼續拒絕。Host 啟動先解析 gateway 不發送，停止依 queue→審核→gateway→Channel 排空。
 * 使用邊界與維護：factory 不依 Actor 選組織，不保存身分、token 或 Entity，DI 擁有唯一服務及生命週期；租約每次使用結束後 fault／Dispose，既有池與診斷仍由原 Host 擁有。啟停取消不能遺棄任務，真清理故障仍嘗試後續 owner 並保留原 Exception；離線接線不是實機驗收。
 */
using System.Runtime.ExceptionServices;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Approvals;

/// <summary>固定部署的 F9 組合根，不建立第二個容器或將使用者輸入作連線路由。</summary>
internal static class GoodShepherd2ApprovalHosting
{
    /// <summary>完整 F3 才替換產品 handler，所有租約及授權仍從同一 Host 的固定 manager 取得。</summary>
    internal static void AddGoodShepherd2Approvals(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(d => d.ServiceType == typeof(DataverseChannelDirectory))) return;
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out Guid organization) || organization == Guid.Empty)
            throw new InvalidOperationException("Approvals require a fixed validated organization.");
        if (builder.Services.Any(d => d.ServiceType == typeof(IApprovalService))) throw new InvalidOperationException("Approvals require a single owner.");
        builder.Services.TryAddSingleton<IAccessPolicy>(provider => new DataverseAccessPolicy(
            ct => new SdkLease(provider.GetRequiredService<IDataverseConnectionManager>().Acquire(ct)),
            provider.GetRequiredService<ExceptionDiagnostics>(), GoodShepherd2Product.Name,
            provider.GetService<IAccessGroupSource>()));
        builder.Services.AddSingleton(provider => new DataverseApprovalService(
            ct => new SdkLease(provider.GetRequiredService<IDataverseConnectionManager>().Acquire(ct)),
            provider.GetRequiredService<IAccessPolicy>(), provider.GetRequiredService<ExceptionDiagnostics>(), GoodShepherd2Product.Name, organization,
            provider.GetRequiredService<TimeProvider>(), provider.GetService<IApprovalScopePolicy>(),
            provider.GetService<IPlatformApprovalCardProtector>(), Members.RegistrationReviewHandler.ApprovalType));
        builder.Services.AddSingleton<IApprovalService>(provider => provider.GetRequiredService<DataverseApprovalService>());
        builder.Services.AddSingleton<IPlatformApprovalCardService>(provider => provider.GetRequiredService<DataverseApprovalService>());
        builder.Services.AddSingleton<IApprovalActorResolver>(provider => provider.GetRequiredService<DataverseApprovalService>());
        builder.Services.AddSingleton<IApprovalTypedEventDispatcher>(provider => provider.GetRequiredService<DataverseApprovalService>());
        builder.Services.RemoveAll<IWebhookEnvelopeHandler>();
        builder.Services.AddScoped<IWebhookEnvelopeHandler, ApprovalPostbackHandler>();
        // 反向Stopping是本產品的所有權契約；不允許部署設定將其改成並行而使Channel先於queued handler關閉。
        builder.Services.PostConfigure<HostOptions>(options =>
        {
            if (options.ServicesStopConcurrently) throw new InvalidOperationException("Approvals require ordered host shutdown.");
        });
        builder.Services.AddSingleton<GoodShepherd2ApprovalLifetime>();
        builder.Services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<GoodShepherd2ApprovalLifetime>());
    }

    /// <summary>單次 SDK 租約的窄轉接；每次 factory 新建，不與其他授權／審核操作共享 owner。</summary>
    private sealed class SdkLease(IClientLease lease) : IApprovalDataverseLease, IAccessDataverseLease
    {
        /// <summary>只在當次租約內借用服務，不能保存至請求外或另一工作。</summary>
        public Microsoft.Xrm.Sdk.IOrganizationService Service => lease.Service;
        /// <summary>不確定傳輸需從既有池淘汰，仍待 SDK 完成後才歸還。</summary>
        public void MarkFaulted() => lease.MarkFaulted();
        /// <summary>唯一操作 owner 確定歸還既有租約；Host pool 的生命週期不由本轉接關閉。</summary>
        public void Dispose() => lease.Dispose();
    }
}

/// <summary>F9 事件處理前置及停止 owner；必須先 queue drain，才可關閉審核服務，F11 再關推播與 F3 目錄。</summary>
internal sealed class GoodShepherd2ApprovalLifetime(IWebhookEventQueue queue, DataverseApprovalService approvals,
    GoodShepherd2PushLifetime push, ExceptionDiagnostics diagnostics) : IHostedLifecycleService, IAsyncDisposable
{
    private readonly object gate = new();
    private bool closing;
    private Task? disposal;

    /// <summary>先解析 gateway 但不發送；與關閉共用閘門，避免停止發布後另建 transport。</summary>
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            _ = push.Gateway;
        }
        return Task.CompletedTask;
    }
    /// <summary>無獨立 worker，正常啟動不發送或查租戶。</summary>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>不新增後置訂閱或背景工作。</summary>
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>先排空真正 queue，再關審核；停止 token 不代表可遺棄 SDK。</summary>
    public Task StoppingAsync(CancellationToken cancellationToken) => DisposeAsync().AsTask();
    /// <summary>正常及失敗停止共用同一關閉工作。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => DisposeAsync().AsTask();
    /// <summary>沒有停止後補償 task。</summary>
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    /// <summary>同一 owner 的 idempotent 關閉入口，完整等待所有資源清理。</summary>
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            closing = true;
            return new(disposal ??= CloseAsync());
        }
    }

    /// <summary>停止 token 不能縮短已接受事件的壽命；queue 完整結束後才關審核，雙重故障仍保留兩個真實例外。</summary>
    private async Task CloseAsync()
    {
        Exception? primary = null;
        try
        {
            if (queue is not BoundedWebhookEventQueue owner)
                throw new InvalidOperationException("Approvals require the bounded queue lifecycle.");
            await owner.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            primary = exception;
            diagnostics.Report(exception, "GoodShepherd2.Approvals.QueueDrain");
        }
        try { await approvals.DisposeAsync().ConfigureAwait(false); }
        catch (Exception exception)
        {
            diagnostics.Report(exception, "GoodShepherd2.Approvals.Drain");
            primary = primary is null ? exception : new AggregateException(primary, exception);
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }
}
