/*
檔案整體說明
目的與定位：在 GoodShepherd2 唯一 Webhook secret resolver 中加入固定 T00 測試 OA secret，並把其他數字 Channel 的解析原樣委派給 F3 Dataverse resolver。
主要功能與流程：IWebhookChannelSecretResolver 由共用 LineWebhookSignatureVerifier 呼叫；精確符合 Host 啟動快照中的 T00 Channel ID 時才借出 T00 secret，其他 ID 一律只交原 F3 resolver。ConfiguredChannelIds 回傳兩來源的非秘密識別；Host Starting 階段確認兩個來源沒有 Channel ID 衝突並呼叫原 resolver 的設定驗證。
信任與隔離：T00 ID 來自 User Secrets／部署設定，不採用路徑本文或 request 參數作為 resolver 規則；T00 secret 與 GoodShepherd2 教會 Channel secret 互不回退。此解析器不保存 request、body、signature、使用者或租戶資料。
資源與失敗：fallback resolver 由原 F3 DI descriptor／Channel lifecycle owner 持有並由本服務借用，不重複 Dispose；T00 secret 由 SpeechMessageOaWebhookConfiguration singleton 持有，最長至 Host Dispose。Resolver 不建連線、快取、timer 或背景工作。兩來源 Channel ID 衝突、T00 半套設定或既有 F3 驗證失敗會在 Host 開始接收前阻止啟動。
維護與驗證：測試需驗證 T00 secret 只可解析固定 ID、未知 ID 委派 fallback、重疊 ID fail closed、無配置時不改變 F3 舊路徑，以及 Host dispose 後不再提供 T00 secret。這些合成案例不代表 LINE 簽章實機驗收。
*/
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Tenancy;

namespace SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

/// <summary>以精確 T00 ID 分派測試 OA secret，其餘頻道只借用原 F3 resolver。</summary>
internal sealed class SpeechMessageOaWebhookChannelSecretResolver(
    IWebhookChannelSecretResolver fallback,
    SpeechMessageOaWebhookConfiguration configuration) : IWebhookChannelSecretResolver, IHostedLifecycleService
{
    private readonly IWebhookChannelSecretResolver fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    private readonly SpeechMessageOaWebhookConfiguration configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

    /// <summary>公開部署中的非秘密 Channel ID 清單供啟動驗證，並拒絕重複 ID。</summary>
    public IReadOnlyList<string> ConfiguredChannelIds
    {
        get
        {
            var candidate = fallback.ConfiguredChannelIds.ToList();
            if (configuration.ChannelId is { } channelId && !candidate.Contains(channelId, StringComparer.Ordinal))
                candidate.Add(channelId);
            return Array.AsReadOnly(candidate.ToArray());
        }
    }

    /// <summary>固定 T00 ID 僅查 T00 secret；所有其他 Channel 仍走既有 F3 resolver。</summary>
    /// <param name="channelId">由固定或既有 route 傳入、尚未完成驗簽的 Channel ID。</param>
    /// <param name="secret">成功時由本 Host 或 F3 resolver 借出的本次驗簽秘密。</param>
    /// <returns>只在明確對應到設定來源時回 true。</returns>
    public bool TryResolveSecret(string channelId, [NotNullWhen(true)] out string? secret)
    {
        if (configuration.ChannelId is { } speechMessageOaChannelId &&
            string.Equals(channelId, speechMessageOaChannelId, StringComparison.Ordinal))
            return configuration.TryGetChannelSecret(out secret);
        return fallback.TryResolveSecret(channelId, out secret);
    }

    /// <summary>驗證原 F3 mapping 並拒絕與 T00 使用相同 Channel ID。</summary>
    public void ValidateConfiguration()
    {
        fallback.ValidateConfiguration();
        if (configuration.ChannelId is { } channelId &&
            fallback.ConfiguredChannelIds.Contains(channelId, StringComparer.Ordinal))
            throw new InvalidOperationException("SpeechMessageOa T00 Channel ID overlaps the GoodShepherd2 channel directory.");
    }

    /// <summary>Host 啟動前完成雙 resolver 碰撞與 fallback 設定檢查，避免接收期秘密選擇歧義。</summary>
    /// <param name="cancellationToken">Host 啟動取消訊號。</param>
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration();
        return Task.CompletedTask;
    }

    /// <summary>啟動驗證已完成，沒有第二個 Start 工作。</summary>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>不啟動背景工作或 subscription。</summary>
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>停止時不擁有 F3 resolver、HTTP request 或 queue。</summary>
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Resolver 無自有非同步資源，完成即可。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>停止後沒有額外資源或工作。</summary>
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
