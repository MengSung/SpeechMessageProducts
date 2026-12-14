/*
檔案整體說明
目的與定位：好牧人 G3-3 原卡回覆的 Host 組合及同頻道送達，供 Lane B 的 ServicePostbackHandler 使用。
主要功能與流程：CR-B-008 交易擁有者提供原案查詢，核對事件、受邀人與名額後再查現行 F3 配發。
已提交時只依原卡動作重建固定文字，沿原簽章事件重驗目前會友及頻道，交給一次 LINE Reply。
使用邊界與維護：部署固定在 goodshepherd20，缺原案來源時停用分派。每筆事件借用的憑證、使用者、
權威快照及取消連結只到當次呼叫結束。等待 SDK 返回後依序釋放租約與取消連結，由 Host 處置無 Cookie 的
共用傳輸。拒絕或撤權即停止，讀取或送達故障沿既有 queue 診斷，送達未知也禁止補發。
離線測試核對組合條件及事件替換，正式來源仍須依同交易讀回驗收。
*/
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>CR-B-008 原案交易端的必要能力。只有可證實原邀請、配發及事件收據歸屬的正式來源才可註冊。</summary>
internal interface IServiceInvitationReplyOriginReader
{
    /// <summary>依已驗事件重核原邀請、動作、有效角色、主體綁定及名額版次。重送只用原案，拒絕回空，
    /// 真正故障交上游。取消或完成均須先歸還租約再返回純值，提交端仍須同交易重驗。</summary>
    ValueTask<ServiceOriginalReplyAuthority?> ReadOriginalAsync(ServiceSignedReplyRequest request, CancellationToken ct);
}

/// <summary>在原案查詢前限定部署及輸入，查詢後再交叉核對本次事件與 F3 配發，拒絕改配後沿用原權限。</summary>
internal sealed class ServiceInvitationReplyAuthority(IServiceInvitationReplyOriginReader origins,
    MenuJobChannelAuthority channels, SchedulingOptions deployment) : IServiceInvitationReplyAuthority
{
    /// <summary>只允許接受或婉拒，授權資料在本次呼叫內使用，取消後禁止將已取得的快照交給提交端。</summary>
    public async ValueTask<ServiceOriginalReplyAuthority?> ReadAsync(ServiceSignedReplyRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (deployment.OrganizationId != D365ServiceSlotStore.GoodsShepherd20Organization ||
            deployment.Product != GoodShepherd2Product.Name || request.OperationId == Guid.Empty ||
            request.InvitationId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProviderChannelId) ||
            request.SourceLineUserId is not { Length: 33 } || request.SourceLineUserId[0] != 'U' ||
            request.SourceLineUserId.Skip(1).Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            request.Action is not (ServiceInvitationAction.Accept or ServiceInvitationAction.Decline))
            return null;

        var original = await origins.ReadOriginalAsync(request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return original is not null && original.Matches(request) && IsCurrent(channels, original, ct) ? original : null;
    }

    /// <summary>每次以原教會反查目前測試 Channel，同時核對平台主鍵及供應商公開鍵。</summary>
    internal static bool IsCurrent(MenuJobChannelAuthority channels, ServiceOriginalReplyAuthority original, CancellationToken ct)
    {
        var slot = original.Slot;
        return slot.OrganizationId == D365ServiceSlotStore.GoodsShepherd20Organization &&
            channels.ResolveCurrent(new JobScope(GoodShepherd2Product.Name, slot.OrganizationId, slot.ChurchId), ct)
                is { } current && current.Id == slot.ChannelId && current.MessagingKey == original.ProviderChannelId;
    }
}

/// <summary>只接受首次確定提交的 handler 回覆，重驗原會友和配發後借用一次憑證，所有可變物件均屬當次事件。</summary>
internal sealed class ServiceInvitationReplySender(ICheckInEventAuthority members, MenuJobChannelAuthority channels,
    IChannelCredentialSource credentials, IHostApplicationLifetime lifetime,
    [FromKeyedServices(ServiceInvitationReplySender.TransportKey)] SocketsHttpHandler transport) : IServiceInvitationReplySender
{
    /// <summary>Host 持有的無 Cookie 傳輸只共用連線，授權由 SDK 租約逐次提供。</summary>
    internal const string TransportKey = "GoodShepherd2.ServiceInvitationReply";

    /// <summary>連結 queue 期限與主機停止，查回同一會友後才借用 SDK，未知結果交 queue 處理。</summary>
    public async ValueTask SendAsync(WebhookEnvelope envelope, ServiceOriginalReplyAuthority authority,
        TextMessage reply, CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        var token = operation.Token;
        token.ThrowIfCancellationRequested();
        if (envelope.ReplyToken is not { Length: > 0 } replyToken || Confirm(envelope, authority, reply) is not { } message)
            return;

        var member = await members.ResolveAsync(envelope, authority.SourceLineUserId, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (member is null || member.Scope.OrganizationId != authority.Slot.OrganizationId ||
            member.Scope.ChurchId != authority.Slot.ChurchId || member.ContactId != authority.ContactId ||
            !ServiceInvitationReplyAuthority.IsCurrent(channels, authority, token))
            return;
        token.ThrowIfCancellationRequested();
        if (!credentials.TryGetCredential(envelope.ChannelId, out var credential) || credential is null)
            throw new InvalidOperationException("找不到原服事邀請頻道的回覆憑證。");

        using var lease = LineMessagingClientLease.OpenForHost(credential, transport, token);
        await lease.Client.ReplyMessageAsync(replyToken, [message]).ConfigureAwait(false);
    }

    /// <summary>沿用 handler 已排除重複欄位的原事件，重建確認文字以排除呼叫端可變 DTO 夾帶的其他內容。</summary>
    internal static TextMessage? Confirm(WebhookEnvelope envelope, ServiceOriginalReplyAuthority original, TextMessage reply)
    {
        var root = envelope.Event;
        if (original.Slot.OrganizationId != D365ServiceSlotStore.GoodsShepherd20Organization ||
            root.GetProperty("type").GetString() != "postback" ||
            !root.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object ||
            !source.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals("user") ||
            !source.TryGetProperty("userId", out var user) || user.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("postback", out var postback) || postback.ValueKind != JsonValueKind.Object ||
            !postback.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String ||
            !ServiceInvitationPostback.TryParse(data.GetString()!, out var invite, out var action))
            return null;
        var id = DeterministicGuid.Create("Gs2.Service.Webhook.v1", envelope.ChannelId, envelope.WebhookEventId);
        if (!original.Matches(new ServiceSignedReplyRequest(envelope.ChannelId, user.GetString()!, invite, id, action)))
            return null;
        var fixedReply = ServiceInviteFlexBuilder.BuildReply(action);
        return reply.Text == fixedReply.Text ? fixedReply : null;
    }
}

/// <summary>在既有 handler 註冊之前組合必要權威，缺原事件來源時保留關閉狀態。</summary>
internal static class ServiceInvitationReplyComposition
{
    /// <summary>限制固定組織、無具名鍵的正式依賴及事件範圍，僅由 Host 建立及關閉傳輸池。</summary>
    internal static void AddServiceInvitationReplies(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        bool Has<T>() => services.Any(item => !item.IsKeyedService && item.ServiceType == typeof(T));
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != D365ServiceSlotStore.GoodsShepherd20Organization ||
            !Has<IServiceInvitationReplyOriginReader>() || !Has<IServiceSlotStore>() || !Has<SchedulingOptions>() ||
            !Has<MenuJobChannelAuthority>() || !Has<ICheckInEventAuthority>() || !Has<IChannelCredentialSource>() ||
            !Has<IHostApplicationLifetime>())
            return;

        services.TryAddKeyedSingleton(ServiceInvitationReplySender.TransportKey, (_, _) => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 16
        });
        services.TryAddScoped<IServiceInvitationReplyAuthority, ServiceInvitationReplyAuthority>();
        services.TryAddScoped<IServiceInvitationReplySender, ServiceInvitationReplySender>();
    }
}
