/*
檔案整體說明
目的與定位：驗證 G3-3 Service 回覆 handler 經正式 Lane B 組合入口按權威依賴條件註冊。
主要功能與流程：以 AddLaneB 組成純記憶體 Host 服務，檢查純 CandidatePlanner 只依教會時鐘解析，且 IServiceSlotStore、
原邀請讀回、原事件 Reply 及教會時鐘齊備時 ServicePostbackHandler 才可解析；缺時鐘不註冊規劃器，缺名額資料端不註冊 handler。
使用邊界與維護：測試替身不連 D365、不呼叫 LINE、F4 或背景工作，不能代表正式交易與供應商送達驗收。
資源與驗證：每案建立並 Dispose 獨立 DI provider 與 scope，替身沒有跨測例狀態或長生命週期資源；斷言驗證實際 AddLaneB 註冊結果。
*/
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>保護 G3-3 回覆入口只在完整 Host 權威依賴可解析時接入 Dispatcher。</summary>
public sealed class ServiceHostCompositionTests
{
    /// <summary>AddLaneB 在持久端、原事件 authority、Reply sender 與時鐘齊備時註冊可解析的回覆 handler。</summary>
    [Fact]
    public void AddLaneB_ResolvesServicePostbackWhenAllAuthoritiesExist()
    {
        var builder = CreateBuilder(includeSlotStore: true);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var handler = Assert.Single(scope.ServiceProvider.GetServices<IChurchMessageHandler>(),
            item => item is ServicePostbackHandler);

        Assert.Equal("gs2-service-invitation", handler.Name);
        Assert.IsType<CandidatePlanner>(scope.ServiceProvider.GetRequiredService<CandidatePlanner>());
    }

    /// <summary>缺正式名額資料端時不得留下無法安全提交的 Service postback handler。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterServicePostbackWithoutSlotStore()
    {
        var builder = CreateBuilder(includeSlotStore: false);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IChurchMessageHandler>(),
            item => item is ServicePostbackHandler);
        Assert.IsType<CandidatePlanner>(scope.ServiceProvider.GetRequiredService<CandidatePlanner>());
    }

    /// <summary>純順位規劃缺少教會時鐘時不可解析，避免以主機時區產生排班排序。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterCandidatePlannerWithoutChurchClock()
    {
        var builder = WebApplication.CreateBuilder();
        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<CandidatePlanner>());
        Assert.Null(scope.ServiceProvider.GetService<ConflictChecker>());
    }

    /// <summary>建立不啟動背景工作、不使用外部設定的固定 Lane B 組合。</summary>
    private static WebApplicationBuilder CreateBuilder(bool includeSlotStore)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton<IChurchClock>(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton<IServiceInvitationReplyAuthority, EmptyReplyAuthority>();
        builder.Services.AddSingleton<IServiceInvitationReplySender, EmptyReplySender>();
        if (includeSlotStore)
            builder.Services.AddSingleton<IServiceSlotStore, EmptySlotStore>();
        LaneBComposition.AddLaneB(builder);
        return builder;
    }

    /// <summary>無權威原事件的純替身，防止組合測試意外處理業務事件。</summary>
    private sealed class EmptyReplyAuthority : IServiceInvitationReplyAuthority
    {
        /// <summary>固定回空，不保留請求或識別資料。</summary>
        public ValueTask<ServiceOriginalReplyAuthority?> ReadAsync(ServiceSignedReplyRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<ServiceOriginalReplyAuthority?>(null);
        }
    }

    /// <summary>拒絕所有外送的純替身，確保組合測試不可能呼叫 LINE。</summary>
    private sealed class EmptyReplySender : IServiceInvitationReplySender
    {
        /// <summary>若意外呼叫立即失敗，不執行任何傳輸。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, ServiceOriginalReplyAuthority authority,
            TextMessage reply, CancellationToken ct) =>
            ValueTask.FromException(new InvalidOperationException("Composition-only sender must never send."));
    }

    /// <summary>不含資料的名額替身，所有讀取回空且提交拒絕。</summary>
    private sealed class EmptySlotStore : IServiceSlotStore
    {
        /// <summary>沒有原事件收據。</summary>
        public Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<ServiceInvitationReceipt?>(null);
        }

        /// <summary>沒有可讀名額。</summary>
        public Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<ServiceSlotSnapshot?>(null);
        }

        /// <summary>拒絕提交，禁止以測試替身產生持久異動。</summary>
        public Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ServiceSlotCommitOutcome.Rejected);
        }
    }
}
