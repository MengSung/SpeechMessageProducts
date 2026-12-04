/*
檔案整體說明
目的與定位：將音訊科技測試 OA 的固定 `/webhook/speechmessage` 路徑接到 LineMessagingProcessor 共用驗簽、SQL 去重與 bounded event queue，不改 F3 的數字 Channel 動態路由。
主要功能與流程：AddSpeechMessageOaWebhook 在 Host 組裝時快照 T00 設定、包裝唯一 resolver 並把固定 StartupFilter 放在現有廣域 `/webhook` 分支之前。只有精確 POST 會進入共用 WebhookHttpReceiver；固定 Channel ID 取自 Host 設定，receiver 讀取有界原始本文、先驗簽再解析事件、去重並交給 queue。缺少 U1 時不讀本文且回 503；其他 HTTP 方法回 405。
信任與隔離：路由不是 Channel 授權，request path 不提供 Channel ID、secret 或產品選擇。HMAC、事件識別與去重沿用共用 adapter；事件只以 detached WebhookEnvelope 入 queue，不將 HttpContext、body buffer、secret 或 token 帶入背景工作。
資源與失敗：原始 body 與 claim 由 WebhookHttpReceiver 依共用契約清零、rollback／Dispose；queue 由既有 F3 Host lifecycle 擁有並 drain。A0 個人指派的輔助狀態只在當次事件 scope 持有，離開即釋放；共用去重在入隊前執行。取消維持 request owner 的分類，真正例外交同一 ExceptionDiagnostics；回應不含原始本文、簽章、userId 或秘密。
維護與驗證：SpeechMessageOaWebhookEndpointTests 透過 GoodShepherd2TestHost 的 Kestrel 與 Program.BuildApplication 驗證固定路由、拒絕狀態與零租約；有效簽章、去重與 queue handoff 另由 Webhook 整合測試驗證。離線結果不代表 LINE Webhook test 或 T00 實機完成。
*/
using System;
using System.Net;
using System.Threading.Tasks;
using LineMessagingProcessor.AspNetCore;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Signatures;
using LineMessagingProcessor.RichMenus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Tenancy;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

/// <summary>固定 T00 Webhook DI 與 ASP.NET middleware 接線，不建立第二套驗簽或佇列。</summary>
internal static class SpeechMessageOaWebhookEndpoint
{
    /// <summary>在 A 組合入口註冊設定、F3 resolver 包裝及最先執行的固定路由 filter。</summary>
    /// <param name="builder">由 Program 唯一擁有、共用 Channels 已完成註冊的 Host builder。</param>
    internal static void AddSpeechMessageOaWebhook(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(descriptor => descriptor.ServiceType == typeof(SpeechMessageOaWebhookConfiguration)))
            throw new InvalidOperationException("SpeechMessageOa T00 configuration must have one Host owner.");
        var configuration = SpeechMessageOaWebhookConfiguration.Read(builder.Configuration);
        services.AddSingleton<SpeechMessageOaWebhookConfiguration>(_ => configuration);

        var original = services.Where(descriptor => descriptor.ServiceType == typeof(IWebhookChannelSecretResolver)).ToArray();
        if (original.Length != 1 || original[0].Lifetime != ServiceLifetime.Singleton)
            throw new InvalidOperationException("SpeechMessageOa webhook requires one singleton F3 secret resolver.");

        services.RemoveAll<IWebhookChannelSecretResolver>();
        var fallbackDescriptor = original[0];
        services.AddSingleton<IWebhookChannelSecretResolver>(provider =>
            new SpeechMessageOaWebhookChannelSecretResolver(CreateFallback(provider, fallbackDescriptor),
                provider.GetRequiredService<SpeechMessageOaWebhookConfiguration>()));
        services.AddSingleton<IHostedService>(provider =>
            (IHostedService)provider.GetRequiredService<IWebhookChannelSecretResolver>());
        services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, SpeechMessageOaWebhookStartupFilter>());

        if (configuration.IsConfigured)
        {
            var channelAccessToken = configuration.ChannelAccessToken!;
            // A0 不需要保存前一張選單。每個受限事件 scope 最多留下該事件的一個申請人。
            services.TryAddScoped<IRichMenuStateStore, InMemoryRichMenuStateStore>();
            services.AddLineMessagingProcessor(options => options.ChannelAccessToken = channelAccessToken);
            services.AddLineRichMenuProvisioning<SpeechMessageOaA0RichMenuCatalog>();
            services.AddScoped<IChurchMessageHandler, SpeechMessageOaEventHandler>();
        }
    }

    /// <summary>保留原 F3 resolver 的既有 descriptor 形狀與 singleton owner，不建立巢狀 ServiceProvider。</summary>
    /// <param name="provider">目前 Host 的 DI provider。</param>
    /// <param name="descriptor">被包裝前唯一 F3 IWebhookChannelSecretResolver 註冊。</param>
    /// <returns>原 F3 resolver，同一 DI container 仍擁有其底層資源。</returns>
    private static IWebhookChannelSecretResolver CreateFallback(IServiceProvider provider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IWebhookChannelSecretResolver instance) return instance;
        if (descriptor.ImplementationFactory is { } factory && factory(provider) is IWebhookChannelSecretResolver created)
            return created;
        if (descriptor.ImplementationType is { } type &&
            ActivatorUtilities.CreateInstance(provider, type) is IWebhookChannelSecretResolver activated)
            return activated;
        throw new InvalidOperationException("F3 webhook resolver registration is invalid.");
    }
}

/// <summary>精確攔截音訊科技路徑；所有其他路徑原樣交給既有 F3 與後續 middleware。</summary>
internal sealed class SpeechMessageOaWebhookStartupFilter : IStartupFilter
{
    /// <summary>比 F3 的 `/webhook` 廣域分支更早檢查單一路徑，不改寫或複製任何 route data。</summary>
    /// <param name="next">Program 後續完整 ASP.NET Core middleware pipeline。</param>
    /// <returns>只在字面路徑完全相符時執行固定端點的管線組合。</returns>
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.MapWhen(context => string.Equals(context.Request.Path.Value, "/webhook/speechmessage", StringComparison.Ordinal),
            branch => branch.Run(ReceiveAsync));
        next(app);
    };

    /// <summary>先檢方法與啟動快照，再把原始 request 交共用 receiver；本方法不解析 body 或秘密。</summary>
    /// <param name="context">目前唯一借用的 HTTP request；不保存至 queue 或 Host singleton。</param>
    private static async Task ReceiveAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            context.Response.Headers.Allow = "POST";
            return;
        }

        var configuration = context.RequestServices.GetRequiredService<SpeechMessageOaWebhookConfiguration>();
        if (!configuration.IsConfigured)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        try
        {
            var result = await WebhookHttpReceiver.ReceiveAsync(context, configuration.ChannelId).ConfigureAwait(false);
            await result.ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted) context.Response.StatusCode = 499;
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.SpeechMessageOaWebhook.Http", context.RequestAborted);
            if (context.Response.HasStarted) throw;
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }
}
