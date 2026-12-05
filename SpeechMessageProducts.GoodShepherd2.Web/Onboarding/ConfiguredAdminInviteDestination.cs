/*
 * 檔案整體說明
 * 目的與定位：CX-009 以維運核定的 T01 公開 PNG 對照接續 G1-5 首次管理員邀請。組態只保存公開素材，
 * 案件識別由已驗 F3 配發的教會帳戶 Lookup 讀回，呼叫端再沿原案件鍵核對反向關聯。
 * 主要流程：Host 固定測試組織、T00 及邀請／綁定服務已登錄後才載入素材。先檢查兩個公開 HTTPS 影像位置、
 * LINE 加好友網址及數字 Channel。每次只接受 F3 當次讀回的數字鍵，並比對線 B 的官方加好友網址。
 * 信任與隔離：素材為先完成兩圖獨立解碼核對後才部署的固定公開值，不從瀏覽器、LINE 本文或銀行回跳取得。
 * 教會與正式 Channel 來自當次權威配發，後續發碼與推播各自重驗。部署者更新素材須重啟 Host。
 * 生命週期：設定快照由同一 Host 持有，讀取服務只借既有作用範圍依賴，無圖片 I/O、快取、背景工作或明碼。
 * SDK 回傳脫離租約的正式案件主鍵，租約結束後才傳遞；錯配、取消或資料不足時停止，不發碼或發送。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>將固定部署素材與同一 F3 配發的測試教會案件連結，所有識別僅用於當次首次邀請。</summary>
internal sealed class ConfiguredAdminInviteDestination(
    string channelId, Uri original, Uri preview, string friendUrl, IChurchQrProfileProvider profiles,
    D365TenantApplicationAccountLookup accounts) : IAdminActivationInviteDestinationReader
{
    /// <summary>在 A 組合階段固定核定的公開設定，只有已具備邀請持久接點且 T00 已配置時才註冊。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        bool Has<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T));
        if (Has<IAdminActivationInviteDestinationReader>() || !Has<IInviteCodeService>() || !Has<IAdminBindingStore>() ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            return;

        // T00 的完整性已由同一組合入口讀取及驗證。這裡只看公開數字鍵，避免再次持有該組設定的憑證。
        var t00 = builder.Configuration["ThreeProducts:Line:T00:ChannelId"];
        var settings = builder.Configuration.GetSection("GoodShepherd2:Onboarding:AdminInviteQr");
        if (!WebhookOptions.IsValidChannelId(t00) || !settings.Exists()) return;

        var channel = settings["ChannelId"];
        var friend = settings["FriendUrl"];
        if (!WebhookOptions.IsValidChannelId(channel) || channel == t00 || !ChurchQrEndpoints.IsFriendAddUrl(friend) ||
            !Uri.TryCreate(settings["OriginalUrl"], UriKind.Absolute, out var original) ||
            !AdminInviteMessageBuilder.IsPublicMediaReference(original) ||
            !Uri.TryCreate(settings["PreviewUrl"], UriKind.Absolute, out var preview) ||
            !AdminInviteMessageBuilder.IsPublicMediaReference(preview))
            throw new InvalidOperationException("The configured administrator invitation QR is invalid.");

        services.TryAddScoped<IAdminActivationInviteDestinationReader>(provider => new ConfiguredAdminInviteDestination(
            channel!, original, preview, friend!, provider.GetRequiredService<IChurchQrProfileProvider>(),
            provider.GetRequiredService<D365TenantApplicationAccountLookup>()));
    }

    /// <summary>
    /// 先比對部署核定素材的數字鍵及目前 LINE 官方網址，匹配後才讀指定教會的正式案件；
    /// 沒有任何個資、圖檔或完整資料列出借用範圍。呼叫端負責反查同一案件與目前配發。
    /// </summary>
    public Task<AdminActivationInviteDestination?> FindAsync(InviteScope scope, string messagingKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || messagingKey != channelId ||
            profiles.Find(messagingKey, scope.ChurchId) is not { } profile || profile.ChurchId != scope.ChurchId ||
            profile.ChannelKey != messagingKey || !string.Equals(profile.FriendAddUrl, friendUrl, StringComparison.Ordinal))
            return Task.FromResult<AdminActivationInviteDestination?>(null);

        Guid application = accounts.RequireApplicationForTestAccount(scope.ChurchId, ct);
        var qr = new AdminInviteQr(scope.ChurchId, messagingKey, original, preview);
        return Task.FromResult<AdminActivationInviteDestination?>(new AdminActivationInviteDestination(application, scope, messagingKey, qr));
    }
}
