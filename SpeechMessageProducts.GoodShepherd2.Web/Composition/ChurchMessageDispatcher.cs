/*
檔案整體說明
目的與定位：把三線在各自 AddLaneX 註冊的 IChurchMessageHandler 接至共用 bounded Webhook queue，
並以單一 IWebhookEnvelopeHandler 維持既有 F9 ApprovalPostbackHandler 的處理路徑。
主要功能與流程：Host 啟動時以短期 DI scope 驗證 handler 名稱、優先序、postback 前綴唯一性及 F9 `ap=`
保留前綴；每筆事件另由既有 queue 建立新的 scope，F9 保留事件先委派原 handler，其他事件才選最高優先序的唯一匹配
handler，無匹配時委派既有 fallback。一般事件沒有 custom handler 或 fallback 時安全 no-op；F9 `ap=` 必須有原生 fallback，缺少時明確失敗。
信任與隔離：Dispatcher 不推導 church、Contact 或角色，也不把 ChannelId 當 church。業務 handler
自行依 F6/F8 驗證完整範圍；事件、ReplyToken 與 scoped handler 只在 queue 的單次 DI scope 存活。
資源與失敗：startup validator 的暫存 scope 同步建立並在 finally Dispose；Dispatcher 不建立 task、
timer 或 cache。Handler 全部 await、觀察 queue cancellation；真正例外原樣拋出，交 queue 記錄及歸還容量。
測試以重複／重疊前綴故障注入確認 Host 啟動失敗並排空，未知訊息確認零回覆、零推播與資源回基線。
*/
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SpeechMessageProducts.GoodShepherd2.Web.Composition;

/// <summary>將三線純功能 handler 與原生 F9 fallback 串成 queue 唯一的事件 owner。</summary>
internal sealed class ChurchMessageDispatcher : IWebhookEnvelopeHandler
{
    private readonly IChurchMessageHandler[] handlers;
    private readonly ILaneWebhookEnvelopeFallbackHandler[] fallbacks;

    /// <summary>當次 queue scope 擁有的 handler 快照；不保存 envelope 或 request state。</summary>
    /// <param name="laneHandlers">本事件 DI scope 中各線已註冊的 scoped handler。</param>
    /// <param name="nativeFallbacks">被組合根明確保留的原生 envelope handler；數量在 Host 啟動時限制為一。</param>
    public ChurchMessageDispatcher(IEnumerable<IChurchMessageHandler> laneHandlers,
        IEnumerable<ILaneWebhookEnvelopeFallbackHandler> nativeFallbacks)
    {
        ArgumentNullException.ThrowIfNull(laneHandlers);
        ArgumentNullException.ThrowIfNull(nativeFallbacks);
        handlers = laneHandlers.ToArray();
        fallbacks = nativeFallbacks.ToArray();
    }

    /// <summary>單一事件只執行最高優先序候選；同優先序多重匹配 fail closed，完全無匹配才交原生 F9。</summary>
    /// <param name="envelope">由既有 queue scope 持有的單一不可變事件。</param>
    /// <param name="cancellationToken">bounded queue 的事件期限與 Host 排空取消。</param>
    /// <returns>所有 handler 工作完成後返回，queue 才會釋放本事件 scope 與容量。</returns>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsF9ApprovalPostback(envelope))
        {
            if (fallbacks.Length != 1)
                throw new InvalidOperationException("F9 approval postback requires its native fallback handler.");
            await fallbacks[0].HandleAsync(envelope, cancellationToken).ConfigureAwait(false);
            return;
        }
        var matches = handlers.Where(handler => handler.CanHandle(envelope))
            .OrderByDescending(handler => handler.Priority)
            .ThenBy(handler => handler.Name, StringComparer.Ordinal)
            .ToArray();

        if (matches.Length > 1 && matches[0].Priority == matches[1].Priority)
            throw new InvalidOperationException("Multiple church message handlers matched at equal priority.");
        if (matches.Length > 0)
        {
            await matches[0].HandleAsync(envelope, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (fallbacks.Length == 1)
            await fallbacks[0].HandleAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>F9 保留 postback 前綴直接交原 handler，避免任一 lane 的寬鬆 CanHandle 攔截審核事件。</summary>
    private static bool IsF9ApprovalPostback(WebhookEnvelope envelope)
    {
        if (envelope.Event.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
        foreach (var property in envelope.Event.EnumerateObject())
        {
            if (!string.Equals(property.Name, "postback", StringComparison.Ordinal) ||
                property.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            foreach (var postbackProperty in property.Value.EnumerateObject())
            {
                if (string.Equals(postbackProperty.Name, "data", StringComparison.Ordinal) &&
                    postbackProperty.Value.ValueKind == System.Text.Json.JsonValueKind.String &&
                    postbackProperty.Value.GetString() is { } data &&
                    data.StartsWith(GoodShepherd2LaneComposition.F9ApprovalPostbackPrefix, StringComparison.Ordinal)) return true;
            }
        }
        return false;
    }
}

/// <summary>隔離 lane handler 與 queue 原介面的轉接；不持有事件或租戶快照。</summary>
internal interface ILaneWebhookEnvelopeFallbackHandler
{
    /// <summary>委派原 envelope handler，保留它既有的取消、例外與業務結果。</summary>
    /// <param name="envelope">單次 queue 事件，只借用至呼叫結束。</param>
    /// <param name="cancellationToken">原 queue 期限與停止訊號。</param>
    /// <returns>原 handler 的完整可觀察工作。</returns>
    ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken);
}

/// <summary>包裝仍由同一事件 scope 擁有的原 handler，供 dispatcher 在 lane 無匹配時委派。</summary>
/// <param name="handler">由當次 DI scope 建立的原生 F9 handler。</param>
/// <param name="ownsHandler">是否由此 wrapper 擁有並 Dispose 原 handler；DI instance 註冊則保持借用。</param>
internal sealed class LaneWebhookEnvelopeFallbackHandler(IWebhookEnvelopeHandler handler, bool ownsHandler)
    : ILaneWebhookEnvelopeFallbackHandler, IDisposable, IAsyncDisposable
{
    private int disposed;

    /// <summary>回傳包裝 handler 型別供組合測試驗證 F9 替換前後的 fallback 身分，不含請求或租戶資料。</summary>
    internal Type WrappedHandlerType => handler.GetType();

    /// <summary>不攔截或轉換原 handler 的故障與取消。</summary>
    /// <param name="envelope">已驗簽的單筆事件。</param>
    /// <param name="cancellationToken">原 queue cancellation。</param>
    /// <returns>原 F9 handler 的 ValueTask。</returns>
    public ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken) =>
        handler.HandleAsync(envelope, cancellationToken);

    /// <summary>單次 queue scope 關閉時釋放本 wrapper 唯一持有的原 handler；重入關閉不重複 Dispose。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0 || !ownsHandler) return;
        if (handler is IDisposable disposable) disposable.Dispose();
    }

    /// <summary>優先完整 await 非同步 handler 清理，保留 scoped 資源直到實際釋放完成。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0 || !ownsHandler) return;
        if (handler is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (handler is IDisposable disposable)
            disposable.Dispose();
    }
}

/// <summary>Host 啟動前驗證所有 lane handler 的固定路由描述與原生 fallback 數量。</summary>
/// <param name="scopeFactory">根容器的 scope factory；每次啟動檢查建立短暫 scope 並立即釋放。</param>
internal sealed class ChurchMessageDispatchStartupValidator(IServiceScopeFactory scopeFactory) : IHostedLifecycleService
{
    /// <summary>在任一 HostedService StartAsync 之前拒絕重複／重疊 prefix 與多個 fallback，避免 queue 先開始消費。</summary>
    /// <param name="cancellationToken">Host 啟動取消訊號。</param>
    /// <returns>完成一次短期描述子驗證後返回；驗證 scope 隨即非同步釋放。</returns>
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = scopeFactory.CreateAsyncScope();
        var handlers = scope.ServiceProvider.GetServices<IChurchMessageHandler>().ToArray();
        var fallbacks = scope.ServiceProvider.GetServices<ILaneWebhookEnvelopeFallbackHandler>().Take(2).ToArray();
        if (fallbacks.Length > 1)
            throw new InvalidOperationException("Only one native webhook fallback handler is allowed.");
        ChurchMessageDispatcherRules.ValidateHandlerSet(handlers, fallbacks.Length == 1
            ? [GoodShepherd2LaneComposition.F9ApprovalPostbackPrefix] : []);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>實際 Start 階段沒有第二次工作，保留單次啟動驗證契約。</summary>
    /// <param name="cancellationToken">Host 啟動取消訊號。</param>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>驗證器沒有啟動後續訂閱或背景工作。</summary>
    /// <param name="cancellationToken">Host 啟動完成訊號。</param>
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>驗證器不擁有 queue；queue 依既有 Host reverse-stop 契約自行排空。</summary>
    /// <param name="cancellationToken">Host 停止訊號。</param>
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>validator 不啟動背景工作，沒有需在停止階段延遲的資源。</summary>
    /// <param name="cancellationToken">Host 停止訊號。</param>
    /// <returns>已完成的停止工作。</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>沒有 stop 後清理工作。</summary>
    /// <param name="cancellationToken">Host 已停止訊號。</param>
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>lane handler 的純啟動資料契約檢查；輸入只在 validator scope 內存活。</summary>
internal static class ChurchMessageDispatcherRules
{
    /// <summary>拒絕無效名稱、空前綴、重複／互為前綴描述及保留 F9 前綴衝突，避免 lane 路由改寫審核分派。</summary>
    /// <param name="handlers">當次 DI scope 解析的完整 handler 清單。</param>
    /// <param name="reservedPrefixes">由原生 fallback 擁有的固定 postback 前綴。</param>
    internal static void ValidateHandlerSet(IReadOnlyCollection<IChurchMessageHandler> handlers,
        IReadOnlyCollection<string>? reservedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        reservedPrefixes ??= Array.Empty<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new List<string>();
        foreach (var handler in handlers)
        {
            if (handler is null || string.IsNullOrWhiteSpace(handler.Name) || handler.Name.Length > 64 ||
                handler.Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_') ||
                !names.Add(handler.Name))
                throw new InvalidOperationException("Church message handler names must be unique bounded ASCII identifiers.");

            var declared = handler.PostbackPrefixes ?? throw new InvalidOperationException("Church handler prefixes cannot be null.");
            if (declared.Count > 32) throw new InvalidOperationException("Church handler prefix count exceeds its limit.");
            foreach (var prefix in declared)
            {
                if (string.IsNullOrEmpty(prefix) || prefix.Length > 64 ||
                    prefix.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '.' and not ':' and not '=' and not '-' and not '_'))
                    throw new InvalidOperationException("Church handler prefix is invalid.");
                if (prefixes.Any(existing => existing.StartsWith(prefix, StringComparison.Ordinal) ||
                    prefix.StartsWith(existing, StringComparison.Ordinal)))
                    throw new InvalidOperationException("Church handler prefixes must be unique and non-overlapping.");
                prefixes.Add(prefix);
            }
        }

        foreach (var reserved in reservedPrefixes)
            if (prefixes.Any(prefix => prefix.StartsWith(reserved, StringComparison.Ordinal) ||
                reserved.StartsWith(prefix, StringComparison.Ordinal)))
                throw new InvalidOperationException("Church message handler prefix overlaps a reserved native prefix.");
    }
}
