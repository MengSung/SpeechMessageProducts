/*
 * 檔案整體說明
 * 目的與定位：F9 真 Program 組合根的啟用邊界，保護完整 F3 才替換 Inactive handler 並登錄唯一審核服務與 Actor resolver。
 * 主要功能與流程：用合成 Deployment builder 建立正式 WebApplication，不 Start、不讀秘密、不解析 manager；以真正服務描述子及 provider capability 核對已配置／未配置分支，另以未解析的F3描述子隔離驗證HostOptions拒絕並行停止。
 * 故障注入與斷言：完整設定但漏接 F9 入口須失敗，缺 F3 或平台依賴時不能誤啟用；每個分支只有一個 IWebhookEnvelopeHandler。平台齊備時驗證事件 scope 確實可解析同一平台處理器。
 * 使用邊界與維護：主機及組態由單案 finally 非同步釋放，診斷雙關、不連 SDK／HTTP／SQL。描述子通過不是部署或實機審核結果，後續生命週期及 Live3P 各自驗證。
 */
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using SpeechMessage.Hosting.Observability;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Startup;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Approvals;

/// <summary>啟用分支使用正式Program，危險HostOptions用純描述子隔離；與其他主機案例序列化程序級診斷入口。</summary>
[Collection("F2Host")]
public sealed class ApprovalHostingRegistrationTests
{
    /// <summary>有F9的主機若並行停止會破壞queue→審核→推播→目錄順序，必須在真正HostOptions解析時封閉拒絕。</summary>
    [Fact]
    public void F9_ConcurrentHostStop_RefusesUnsafeLifecycle()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        try
        {
            builder.Configuration["Channels:OrganizationId"] = Guid.NewGuid().ToString("D");
            builder.Services.AddSingleton<ToolUtilityNameSpace.Channels.DataverseChannelDirectory>();
            builder.Services.Configure<HostOptions>(options => options.ServicesStopConcurrently = true);
            GoodShepherd2ApprovalHosting.AddGoodShepherd2Approvals(builder);
            using var provider = builder.Services.BuildServiceProvider();
            Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptions<HostOptions>>().Value);
        }
        finally { ((IDisposable)builder.Configuration).Dispose(); }
    }

    /// <summary>完整 F3 才發布審核服務；lane dispatcher 永遠是 queue 唯一 handler，並完整保留原 F9 fallback。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Program_F9Registration_RequiresCompleteF3(bool configured, bool platformDependencies)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        { EnvironmentName = Environments.Development, ApplicationName = typeof(ApprovalHostingRegistrationTests).Assembly.FullName });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrmConnection:ServerUrl"] = "https://goodshepherd20.example/XRMServices/2011/Organization.svc",
            ["CrmConnection:Username"] = "synthetic-service",
            ["CrmConnection:Password"] = "synthetic-password",
            ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20",
            ["ExceptionNotifications:WriteExceptionLog"] = "false", ["ExceptionNotifications:SendLine"] = "false",
            ["ConnectionStrings:Platform"] = "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"
        });
        if (configured)
        {
            builder.Configuration["Channels:OrganizationId"] = Guid.NewGuid().ToString("D");
            builder.Configuration["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]);
            builder.Services.AddSingleton(new HostingMeters());
        }
        if (platformDependencies)
        {
            builder.Configuration[VerificationHosting.PlatformAccountKey] = Guid.NewGuid().ToString("D");
            builder.Configuration["ThreeProducts:Line:T00:ChannelId"] = "1234";
            builder.Configuration["ThreeProducts:Line:T00:ChannelSecret"] = "synthetic-webhook-secret";
            builder.Configuration["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-channel-token";
            builder.Services.AddSingleton(Mock.Of<IApprovalTypedEventProcessor>());
            builder.Services.AddSingleton<IPlatformApplicationPush, InactiveTestPush>();
        }
        WebApplication? app = null;
        try
        {
            app = Program.BuildApplication(builder);
            var probe = app.Services.GetRequiredService<IServiceProviderIsService>();
            Assert.Equal(configured, probe.IsService(typeof(IApprovalService))); Assert.Equal(configured, probe.IsService(typeof(IApprovalActorResolver)));
            Assert.Equal(configured, probe.IsService(typeof(IApprovalTypedEventDispatcher)));
            bool platformRegistered = configured && platformDependencies;
            Assert.Equal(platformRegistered, probe.IsService(typeof(IPlatformApprovalPostback)));
            Assert.Equal(platformRegistered, probe.IsService(typeof(IApprovalScopePolicy)));
            var queueHandlers = builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IWebhookEnvelopeHandler)).ToArray();
            Assert.Single(queueHandlers);
            Assert.NotNull(queueHandlers[0].ImplementationFactory);
            Assert.Equal(1, builder.Services.Count(descriptor =>
                descriptor.ServiceType == typeof(ILaneWebhookEnvelopeFallbackHandler)));
            Assert.All(builder.Services.Where(descriptor => descriptor.ServiceType == typeof(ILaneWebhookEnvelopeFallbackHandler)),
                descriptor => Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime));
            using var scope = app.Services.CreateScope();
            var fallback = Assert.IsType<LaneWebhookEnvelopeFallbackHandler>(
                scope.ServiceProvider.GetRequiredService<ILaneWebhookEnvelopeFallbackHandler>());
            Assert.Equal(configured ? typeof(ApprovalPostbackHandler) : typeof(InactiveEnvelopeHandler), fallback.WrappedHandlerType);
            Assert.Same(fallback, scope.ServiceProvider.GetRequiredService<ILaneWebhookEnvelopeFallbackHandler>());
            if (platformRegistered)
                Assert.IsType<PlatformApprovalPostback>(scope.ServiceProvider.GetRequiredService<IPlatformApprovalPostback>());
        }
        finally
        {
            if (app is not null) await app.DisposeAsync(); else ((IDisposable)builder.Configuration).Dispose();
        }
    }

    /// <summary>只供此 Host 組合測試解析，一旦真的發送便使測試失敗。沒有網路或其他可釋放資源。</summary>
    private sealed class InactiveTestPush : IPlatformApplicationPush
    {
        /// <summary>建置與解析階段不得開始 F5 發送。</summary>
        public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId,
            string text, string operationKey, CancellationToken ct) =>
            throw new InvalidOperationException("Registration must not send a message.");
    }
}
