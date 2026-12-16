/*
檔案整體說明
目的與定位：提供 M3／M4 LiveGS2 案例所共用的本機完整 GoodShepherd2 Host 啟動與資源擁有邊界。
主要流程：以安全測試組態建立唯一 Dataverse manager，將其注入真正的 Program.BuildApplication Host，
以 loopback Kestrel 啟動完整產品組合，再由案例 scope 解析正式資料 adapter。排程器立即完成而不持久化，
Channel directory 固定回傳空集合，測試注入固定 goodshepherd20 `SchedulingOptions` 供 Lane B 註冊正式資料 adapter，但不設定 Scheduling 區段或啟動 F4／SQL。移除通用 fixture 的推播替身，讓 F11 保留產品唯一正式 gateway owner；本場只注入合成簽到 Reply sink，不解析或呼叫推播 gateway。
信任邊界與資料隔離：Dataverse 連線只來自既有 goodshepherd20 測試組態，Host 的 organization ID 固定為核定測試組織。
本 helper 不接受呼叫端組織或連線字串，也不建立 D365 業務資料；所有業務列由各自案例使用正式 adapter 建立與清理。
資源生命週期：helper 唯一擁有連線組態、manager provider 及完整 Host。釋放時先停止並 Dispose Host，
再 Dispose manager provider 與組態；初始化部分失敗也依相反順序排空。LiveGS2 外層安全入口負責 D365 協作鎖。
驗證方式：案例使用後核對 Host／排程資源回到基線，簽到事件只進合成 Reply sink，Dispose 由 GoodShepherd2TestHost 驗證 Kestrel loopback port 已關閉。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Hosting.Observability;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;

/// <summary>一個 LiveGS2 案例的完整產品 Host 與 goodshepherd20 manager owner。</summary>
internal sealed class M3M4LiveHost : IAsyncDisposable
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Product = "GoodShepherd2";

    private readonly IConfigurationRoot connectionConfiguration;
    private readonly ServiceProvider connectionProvider;
    private readonly GoodShepherd2TestHost applicationHost;
    private bool disposed;

    private M3M4LiveHost(IConfigurationRoot connectionConfiguration, ServiceProvider connectionProvider,
        GoodShepherd2TestHost applicationHost)
    {
        this.connectionConfiguration = connectionConfiguration;
        this.connectionProvider = connectionProvider;
        this.applicationHost = applicationHost;
    }

    /// <summary>取得本次已啟動 Program.BuildApplication 的 DI 容器，呼叫端不得 Dispose Host 擁有服務。</summary>
    internal IServiceProvider Services => applicationHost.Services;

    /// <summary>取得完整 Host 的固定觀測計數器供案例量測，不暴露或保存任何使用者狀態。</summary>
    internal HostingMeters Meters => applicationHost.Meters;

    /// <summary>載入 goodshepherd20 測試身分，啟動單案完整 Host；組態與外部 client 均由本物件擁有。</summary>
    internal static async Task<M3M4LiveHost> OpenAsync()
    {
        IConfigurationRoot? connectionConfiguration = null;
        ServiceProvider? connectionProvider = null;
        GoodShepherd2TestHost? applicationHost = null;
        try
        {
            connectionConfiguration = ApplicationD365LiveTests.OpenConnectionConfiguration();
            connectionProvider = new ServiceCollection()
                .AddToolUtility(connectionConfiguration, Product)
                .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var manager = connectionProvider.GetRequiredService<IDataverseConnectionManager>();

            applicationHost = new GoodShepherd2TestHost(services =>
            {
                services.RemoveAll<IDataverseConnectionManager>();
                services.AddSingleton(manager);
                services.TryAddSingleton(new SchedulingOptions(Product, OrganizationId,
                    "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
                services.RemoveAll<ILinePushGateway>();
                services.RemoveAll<IJobScheduler>();
                services.AddSingleton<IJobScheduler, NoOpJobScheduler>();
                services.RemoveAll<IChannelDirectorySource>();
                services.AddSingleton<IChannelDirectorySource>(new EmptyChannelDirectorySource(OrganizationId));
            }, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Channels:OrganizationId"] = OrganizationId.ToString("D"),
                ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
                ["ConnectionStrings:Platform"] = "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true",
                ["MenuSets:GroupLeaderRoleCode"] = string.Empty,
                ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
                ["Payment:Profiles:JesusTest:Environment"] = "Sandbox",
                ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "JesusTest"
            });
            await applicationHost.InitializeAsync().ConfigureAwait(false);
            return new M3M4LiveHost(connectionConfiguration, connectionProvider, applicationHost);
        }
        catch
        {
            if (applicationHost is not null)
            {
                try { await applicationHost.DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { }
            }
            if (connectionProvider is not null)
                await connectionProvider.DisposeAsync().ConfigureAwait(false);
            (connectionConfiguration as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>先停止完整 Host，再釋放其借用的 manager owner 與 secrets 組態。</summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            await applicationHost.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try { await connectionProvider.DisposeAsync().ConfigureAwait(false); }
            finally { (connectionConfiguration as IDisposable)?.Dispose(); }
        }
    }

    /// <summary>立即完成排程呼叫、不持久化 payload、不建立 timer 或背景 task。</summary>
    private sealed class NoOpJobScheduler : IJobScheduler
    {
        /// <summary>檢查取消後即完成，不保留排程參數。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        /// <summary>忽略排程建立但仍遵守 caller cancellation。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope,
            string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        /// <summary>沒有外部排程紀錄可取消，僅檢查取消狀態。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    /// <summary>固定產品與組織的空目錄來源，防止 Host 啟動或排空時讀取 Channel 憑證。</summary>
    private sealed class EmptyChannelDirectorySource(Guid organizationId) : IChannelDirectorySource
    {
        /// <summary>回報本次測試固定的 goodshepherd20 OrganizationId。</summary>
        public Guid OrganizationId { get; } = organizationId;

        /// <summary>回報固定好牧人產品識別。</summary>
        public string Product => M3M4LiveHost.Product;

        /// <summary>建立不保存資料的單次空 lease。</summary>
        public ValueTask<IChannelDirectorySourceLease> OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IChannelDirectorySourceLease>(new EmptyLease());
        }

        /// <summary>空 lease 不讀取或保存 Channel 憑證，也不擁有外部資源。</summary>
        private sealed class EmptyLease : IChannelDirectorySourceLease
        {
            /// <summary>固定回傳空集合，避免任何資料被解讀為有效 Channel。</summary>
            public Task<IReadOnlyList<ChannelDirectoryRecord>> ReadAsync(bool includeCredentials,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<ChannelDirectoryRecord>>(Array.Empty<ChannelDirectoryRecord>());
            }

            /// <summary>不允許測試空來源回寫健康狀態。</summary>
            public Task WriteHealthAsync(ChannelDirectoryRecord channel, ChannelHealthResult result, bool disable,
                CancellationToken cancellationToken) => throw new NotSupportedException();

            /// <summary>關閉空 lease，不保留可變狀態。</summary>
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
