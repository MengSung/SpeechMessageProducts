/*
檔案整體說明
目的與定位：F11好牧人2.0四項正式就緒probe的產品adapter，將固定部署manager、平台SQL、既有有界queue與固定產品Channel來源接到中立Hosting彙總。
主要功能與流程：D365取得短期lease驗WhoAmI三個GUID及已配置組織；Async2使用五秒token，既有OnPremiseClient只在獨占租約內設定剩餘傳輸期限，成功回復原Timeout，故障淘汰。SQL只select 1，禁用共用連線池，不建schema或降級TLS。queue以總保留槽小於容量80%判斷；Channel只讀不含密文metadata，完整檢查產品及唯一正式ID，任一Disabled拒絕。
使用邊界與維護：各probe只在當次請求保存短期資源，就緒 manager 與業務池分開，由 Host 獨立 Dispose；HTTP 單槽無排隊，WhoAmI 及 Channel 依序只借就緒池。同步pool建立／驗證無可強殺API，五秒到期後必須等其真正返回才淘汰及歸還，不用背景Task或提前釋放造成重用；故此傳輸五秒期限不宣稱冷連線建立與清理也有五秒硬延遲上限。SQL connection／command與Channel lease逐次確定Dispose；Channel讀取與清理雙故障保留兩個真實原因交上層診斷，單故障保留原始堆疊；不快取授權、query或結果，不讀舊產品Channel秘密、不對LINE發API、不建立額外worker。真故障保留原Exception交彙總告警，對外名稱固定。
*/
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.PowerPlatform.Dataverse.Client;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Channels;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.ConnectionOperations;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Health;

/// <summary>四項固定部署probe的組合入口；配置缺席不作外部查詢或冒稱健康。</summary>
internal static class GoodShepherd2Readiness
{
    /// <summary>Build前建立純服務描述子，不開SQL或CRM；既有合成probe可由測試明確注入。</summary>
    internal static void AddGoodShepherd2Readiness(WebApplicationBuilder builder)
    {
        builder.Services.TryAddSingleton<HostingMeters>();
        builder.Services.TryAddSingleton<ReadyAdmission>();
        var configuration = builder.Configuration;
        var environment = builder.Environment.EnvironmentName;
        var connection = configuration.GetConnectionString("Platform");
        builder.Services.TryAddSingleton(provider => new ReadyDataverse(new DataverseConnectionManager(
            provider.GetRequiredService<ICrmConnectionService>(), configuration, GoodShepherd2Product.Name,
            environment, new DataversePoolOptions { MinSize = 1, MaxN = 1, AcquireTimeout = TimeSpan.FromSeconds(5) })));
        builder.Services.TryAddSingleton(provider => new ReadyChannelSource(CreateReadyChannelSource(provider)));
        builder.Services.TryAddSingleton(provider => new ReadinessChecks(
            ct => CheckD365Async(provider.GetRequiredService<ReadyDataverse>().Manager,
                provider.GetRequiredService<ExceptionDiagnostics>(),
                provider.GetService<GoodShepherd2ChannelConfiguration>()?.OrganizationId ?? Guid.Empty, ct),
            ct => CheckSqlAsync(connection, ct),
            ct =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(provider.GetRequiredService<IWebhookEventQueue>() is BoundedWebhookEventQueue queue &&
                    (long)queue.GetSnapshot().Retained * 5 < (long)provider.GetRequiredService<WebhookQueueOptions>().Capacity * 4);
            },
            ct => CheckChannelsAsync(provider.GetRequiredService<ReadyChannelSource>().Source, ct),
            provider.GetRequiredService<ExceptionDiagnostics>()));
    }

    /// <summary>只使用已驗部署的產品與組織；就緒 metadata 不出借業務 Channel 來源或業務租約。</summary>
    private static DataverseChannelDirectorySource? CreateReadyChannelSource(IServiceProvider provider)
    {
        var snapshot = provider.GetService<GoodShepherd2ChannelConfiguration>();
        return snapshot is { IsConfigured: true }
            ? new DataverseChannelDirectorySource(GoodShepherd2Product.Name, snapshot.OrganizationId,
                provider.GetRequiredService<ReadyDataverse>().Manager.Acquire,
                provider.GetRequiredService<IChannelDiagnostics>())
            : null;
    }

    /// <summary>同一次短命租約涵蓋身分驗證、傳輸期限及完整清理；不確定或逾時一律淘汰，不讓其他請求重用。</summary>
    internal static async Task<bool> CheckD365Async(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics,
        Guid expectedOrganization, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        IClientLease? lease = null;
        Exception? primary = null;
        try
        {
            lease = manager.Acquire(ct);
            ct.ThrowIfCancellationRequested();
            Microsoft.Xrm.Sdk.OrganizationResponse response;
            if (lease.Service is IOrganizationServiceAsync2 asynchronous)
                response = await asynchronous.ExecuteAsync(new WhoAmIRequest(), ct).ConfigureAwait(false);
            else if (lease.Service is OnPremiseClient onPremise)
            {
                var remaining = TimeSpan.FromSeconds(5) - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) throw new TimeoutException("Readiness acquisition exceeded its deadline.");
                var previous = onPremise.Timeout;
                onPremise.Timeout = remaining;
                response = onPremise.Execute(new WhoAmIRequest());
                ct.ThrowIfCancellationRequested();
                onPremise.Timeout = previous;
            }
            else throw new InvalidOperationException("Readiness requires a bounded Dataverse transport.");
            ct.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(5))
                throw new TimeoutException("Readiness Dataverse deadline elapsed.");
            if (response is not WhoAmIResponse identity || identity.UserId == Guid.Empty ||
                identity.BusinessUnitId == Guid.Empty || identity.OrganizationId == Guid.Empty ||
                (expectedOrganization != Guid.Empty && identity.OrganizationId != expectedOrganization))
                throw new InvalidOperationException("Readiness Dataverse identity boundary is invalid.");
        }
        catch (Exception exception)
        {
            primary = exception;
            if (lease is not null)
            {
                try { lease.MarkFaulted(); }
                catch (Exception failure) { diagnostics.Report(failure, "GoodShepherd2.Readiness.Fault"); }
            }
        }
        finally
        {
            try { lease?.Dispose(); }
            catch (Exception failure)
            {
                diagnostics.Report(failure, "GoodShepherd2.Readiness.Release");
                primary ??= failure;
            }
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return true;
    }

    /// <summary>只用就緒查詢自己的無池連線；失敗只處置自己的連線，不清業務池或改 TLS。</summary>
    internal static async Task<bool> CheckSqlAsync(string? connectionString, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(connectionString)) return false;
        var settings = new SqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "select 1";
        command.CommandTimeout = 5;
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is int value && value == 1;
    }

    /// <summary>每次重新讀metadata，檢查本產品全部正式ID及狀態；不取憑證、不呼叫LINE、不把重複列靜默去除。</summary>
    internal static async Task<bool> CheckChannelsAsync(IChannelDirectorySource? source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (source is null) return false;
        if (source.Product != GoodShepherd2Product.Name || source.OrganizationId == Guid.Empty)
            throw new InvalidOperationException("Readiness channel source boundary is invalid.");
        var lease = await source.OpenAsync(ct).ConfigureAwait(false);
        Exception? primary = null;
        var healthy = false;
        try
        {
            var rows = await lease.ReadAsync(false, ct).ConfigureAwait(false);
            if (rows.Count > 256) throw new InvalidOperationException("Readiness channel capacity exceeded.");
            var ids = new HashSet<Guid>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            healthy = rows.Count != 0;
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (row is null || row.Id == Guid.Empty || row.Product != GoodShepherd2Product.Name ||
                    !ids.Add(row.Id) || string.IsNullOrEmpty(row.ChannelKey) || !keys.Add(row.ChannelKey) ||
                    !Enum.IsDefined(row.Status))
                    throw new InvalidOperationException("Readiness channel metadata identity is invalid.");
                if (row.Status == DirectoryChannelStatus.Disabled) healthy = false;
            }
        }
        catch (Exception exception) { primary = exception; }
        try { await lease.DisposeAsync().ConfigureAwait(false); }
        catch (Exception cleanup)
        {
            if (primary is not null) throw new AggregateException("Channel metadata read and release failed.", primary, cleanup);
            throw;
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return healthy;
    }
}


/// <summary>每個 Host 唯一的 ready 單槽；不保留請求、Semaphore 等待者或額外 timer。</summary>
internal sealed class ReadyAdmission
{
    private int occupied;

    /// <summary>以一次原子競爭借槽；沒有等待、重試或取消註冊。</summary>
    internal bool TryEnter() => Interlocked.CompareExchange(ref occupied, 1, 0) == 0;

    /// <summary>僅已獲准的端點在 probe 已返回並釋放資源後呼叫。</summary>
    internal void Exit() => Volatile.Write(ref occupied, 0);
}

/// <summary>由 Host 持有的 ready 專用 Dataverse pool owner，不與業務池或測試組織之外的範圍共用。</summary>
internal sealed class ReadyDataverse(DataverseConnectionManager manager) : IDisposable
{
    /// <summary>依組合根啟動設定建構的私有單 client pool；probe 只能短期借入。</summary>
    internal DataverseConnectionManager Manager { get; } = manager;

    /// <summary>Host 停止後釋放私有 pool；仍在途的租約依 pool 契約由其 owner 完整歸還。</summary>
    public void Dispose() => Manager.Dispose();
}

/// <summary>每個 Host 保存一份固定部署的就緒 metadata 來源；借用私有 manager、並不接管其釋放。</summary>
internal sealed class ReadyChannelSource(DataverseChannelDirectorySource? source)
{
    /// <summary>只供 ReadAsync(false) 的就緒檢查；未配置時為 null，不建立租約或憑證來源。</summary>
    internal DataverseChannelDirectorySource? Source { get; } = source;
}
