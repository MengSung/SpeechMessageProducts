/*
 * 檔案整體說明
 * 目的與定位：把已成功啟用及配發的 G1-5 開通作業接到管理員發碼及固定 T00 推播。
 * 主要流程：讀回當前 F3 名額與正式 Channel 列的數字鍵，核對 QR 發布範圍，再以既有案件 Lookup 確認教會及正式案件。
 * 從該案件取得唯一申請人。若 F5 已接受同一邀請，無須再取明碼。查無紀錄時驗證 QR，
 * 發碼與推播前各自重讀案件與教會的關聯、目前名額及數字鍵，再沿同一配發主鍵提交 F5。
 * 信任與隔離：付款及配發結果均由產品服務取得。發布來源的案件連結與數字鍵必須另外吻合權威 D365 讀回。
 * F5 另以權威案件限制收件人只可為當案申請人。此層不接受路由或訊息提供的識別或取圖網址。
 * 資源與驗證：所有查詢、發碼及傳送均在當次操作等待，借用資料層各自歸還短期租約。無快取、背景工作、
 * 或持久明碼。Host 只有具備部署核定的發布來源與完整依賴才接入啟用流程。合成測試涵蓋組合與故障注入。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>已確認付款與宮格作業受理後的首次開通通知，由同一事件 scope 等候完成。</summary>
internal interface IActivationInviteNotifier
{
    /// <summary>沿正式配發識別交付，失敗向啟用呼叫者傳遞以便重驗同一作業。</summary>
    Task SendAsync(ActivationCallbackResult activation, CancellationToken ct);
}

/// <summary>伺服器核對的取圖位置與正式案件，數字 LINE 頻道須來自該正式 Channel 資料列。</summary>
internal sealed record AdminActivationInviteDestination(Guid ApplicationId, InviteScope Scope, string LineChannelId, AdminInviteQr Qr);

/// <summary>由部署提供核定的公開 QR 發布讀回，不從邀請人或付款回呼取得網址。</summary>
internal interface IAdminActivationInviteDestinationReader
{
    /// <summary>只讀取已指派的正式教會及 Channel，數字鍵由呼叫端當次從 F3 取得；找不到相符發布資料時回空值。</summary>
    Task<AdminActivationInviteDestination?> FindAsync(InviteScope scope, string messagingKey, CancellationToken ct);
}

/// <summary>協調已確認配發、首次邀請與既有 F5，資源由注入依賴擁有。</summary>
internal sealed class AdminActivationInviteNotification(AdminInviteFlow invites, IAdminActivationInviteDestinationReader destinations,
    ActivationSlotRequest slots, D365TenantApplicationAccountLookup accounts, IReviewStore cases, PlatformApplicationPush push,
    AdminInviteDeliveryReceipt receipt, Guid organizationId, Guid platformId, string t00ChannelId) : IActivationInviteNotifier
{
    /// <summary>正式配發事件的發送前綴，供 F5 強制只向該案申請人交付邀請。</summary>
    internal const string OperationPrefix = "onboarding-admin-invite:";

    /// <summary>部署提供 QR 權威來源才註冊；固定組織及平台來自 Host，服務在呼叫 scope 解析，不啟動背景工作。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        ConfiguredAdminInviteDestination.Add(builder);
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IAdminActivationInviteDestinationReader)))
            return;

        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out Guid organizationId) ||
            organizationId == Guid.Empty ||
            !Guid.TryParseExact(builder.Configuration[VerificationHosting.PlatformAccountKey], "D", out Guid platformId) ||
            platformId == Guid.Empty)
            throw new InvalidOperationException("Initial invitation hosting requires a fixed organization and platform.");

        services.TryAddScoped<AdminInviteFlow>();
        services.TryAddScoped<PlatformApplicationPush>();
        services.TryAddScoped<ActivationSlotRequest>();
        services.TryAddScoped(provider => new AdminInviteDeliveryReceipt(provider.GetRequiredService<IDataverseConnectionManager>(),
            provider.GetRequiredService<ExceptionDiagnostics>(), organizationId));
        services.TryAddScoped<IActivationInviteNotifier>(provider =>
        {
            var t00 = provider.GetRequiredService<SpeechMessageOaWebhookConfiguration>();
            if (!t00.IsConfigured)
                throw new InvalidOperationException("Initial invitation hosting requires the configured T00 channel.");
            return new AdminActivationInviteNotification(provider.GetRequiredService<AdminInviteFlow>(),
                provider.GetRequiredService<IAdminActivationInviteDestinationReader>(), provider.GetRequiredService<ActivationSlotRequest>(),
                provider.GetRequiredService<D365TenantApplicationAccountLookup>(), provider.GetRequiredService<IReviewStore>(),
                provider.GetRequiredService<PlatformApplicationPush>(), provider.GetRequiredService<AdminInviteDeliveryReceipt>(),
                organizationId, platformId, t00.ChannelId!);
        });
        services.TryAddScoped<ActivationCallbackHandler>();
    }

    /// <summary>發碼與推播使用同一配發主鍵。權威範圍或發布不符時停止，未知傳送結果保留同鍵。</summary>
    public async Task SendAsync(ActivationCallbackResult activation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (organizationId == Guid.Empty || platformId == Guid.Empty || !WebhookOptions.IsValidChannelId(t00ChannelId) ||
            activation.Payment.Status != ActivationPaymentStatus.Succeeded ||
            activation.LifecycleStatus is not (TenantLifecycleStatus.Trial or TenantLifecycleStatus.Active) ||
            activation.Slot.RequestId == Guid.Empty || activation.Slot.ChannelId is not { } channelId)
            throw new InvalidOperationException("The initial invitation requires a confirmed activation allocation.");

        Guid churchId = activation.Payment.TenantId;
        string messagingKey = slots.RequireCurrentMessagingKey(organizationId, churchId, activation.Slot, ct);
        var scope = new InviteScope(churchId, channelId);
        var destination = await destinations.FindAsync(scope, messagingKey, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (destination is null || destination.Scope != scope || destination.ApplicationId == Guid.Empty ||
            destination.LineChannelId != messagingKey || messagingKey == t00ChannelId ||
            accounts.FindByApplication(destination.ApplicationId, ct) != churchId)
            throw new InvalidOperationException("The initial invitation destination did not match the confirmed allocation.");

        var application = await cases.FindByIdAsync(GoodShepherd2Product.Name, destination.ApplicationId, ct).ConfigureAwait(false);
        if (application is null || application.Id != destination.ApplicationId || application.Product != GoodShepherd2Product.Name ||
            application.Status is not (ApplicationStatus.Approved or ApplicationStatus.Activated) ||
            !PlatformReviewRecipients.ValidUserId(application.ApplicantLineUserId))
            throw new InvalidOperationException("The initial invitation applicant could not be confirmed.");

        string operation = FormattableString.Invariant($"{OperationPrefix}{activation.Slot.RequestId:N}");
        if (receipt.WasAccepted(platformId, t00ChannelId, application.Id, application.ApplicantLineUserId, operation, ct))
            return;
        if (!AdminInviteMessageBuilder.IsValidQr(churchId, messagingKey, destination.Qr))
            throw new InvalidOperationException("The initial invitation QR did not match the confirmed allocation.");

        // 發布、案件及回執讀回都可能等待。查無交付時，須在第一筆寫入前再次確認權威範圍。
        RequireCurrentDestination(activation.Slot, churchId, application.Id, messagingKey, ct);
        await invites.DeliverInitialAsync(scope, activation.Slot.RequestId, (invite, token) =>
        {
            RequireCurrentDestination(activation.Slot, churchId, application.Id, messagingKey, token);
            var messages = AdminInviteMessageBuilder.Build(churchId, messagingKey, destination.Qr, invite.Code);
            return push.SendMessagesAsync(platformId, t00ChannelId, application.Id, [application.ApplicantLineUserId],
                messages, operation, token);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 核對同一案件、測試教會、正式名額與 LINE 數字鍵。兩次短期讀回各自歸還租約，
    /// 在發碼及明碼交付前分別檢查，讓等待發布或回執時的改派停止後續寫入。
    /// </summary>
    private void RequireCurrentDestination(ActivationSlotResult allocation, Guid churchId, Guid applicationId,
        string messagingKey, CancellationToken ct)
    {
        if (accounts.FindByApplication(applicationId, ct) != churchId)
            throw new InvalidOperationException("The initial invitation application account has changed.");
        if (slots.RequireCurrentMessagingKey(organizationId, churchId, allocation, ct) != messagingKey)
            throw new InvalidOperationException("The initial invitation Messaging Channel has changed.");
    }
}
