/*
檔案整體說明
目的與定位：好牧人 G3-3 的單筆驗簽邀請回覆接點，和 F9、其他教會卡片及純文字入口分離。
主要功能與流程：僅解析原 invitation GUID 加「接受／婉拒」。從已由 Webhook adapter 證明的
Channel、單人訊息來源及原 webhookEventId 建立權威請求。正式 owner 須核對原邀請與現有教會、
配發及 Contact 綁定後，才以原名額版次交 Core 做同交易。只有新確認提交及原 Reply token
同時存在時才交原事件回覆。重播、未知、撤權或錯範圍不擴發。
使用邊界與維護：Host 有權威來源、持久 CAS 與同 Channel Reply 才可註冊。此處不自行連 D365、
解密憑證、註冊 handler、建立 queue 或保存使用者狀態。Envelope、token、使用者及權威快照只借用
到 HandleAsync 返回，完全 await，取消與失敗沿 queue owner。合成測試覆蓋原事件、錯範圍、重送和未知。
*/
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>只含已驗單人事件導出的查詢資料。不含 Reply token、教會或候選順位。</summary>
/// <param name="ProviderChannelId">Webhook adapter 先驗簽確認的 Channel 識別。</param>
/// <param name="SourceLineUserId">已驗事件的 canonical 單人來源，仍須對應正式 Contact。</param>
/// <param name="InvitationId">卡片提供的原邀請查詢鍵，單憑該值無操作權。</param>
/// <param name="OperationId">由驗簽 Channel 與原 provider 事件衍生的固定操作鍵。</param>
/// <param name="Action">卡片明確接受或婉拒，交正式 owner 核對原事件。</param>
internal sealed record ServiceSignedReplyRequest(string ProviderChannelId, string SourceLineUserId,
    Guid InvitationId, Guid OperationId, ServiceInvitationAction Action)
{
    /// <summary>一般診斷不揭露本次事件或來源。</summary>
    public override string ToString() => nameof(ServiceSignedReplyRequest);
}

/// <summary>同一原事件、同一原邀請與目前權威綁定的正式查回，只活於本次處理。</summary>
/// <param name="Slot">權威核出的原組織、教會、Channel lookup 及名額。</param>
/// <param name="ProviderChannelId">原配發讀回的 provider Channel，必須等於已驗簽來源。</param>
/// <param name="SourceLineUserId">原 Channel 下目前仍綁定該 Contact 的 LINE 來源。</param>
/// <param name="InvitationId">權威原邀請主鍵，缺或與卡片不同都拒絕。</param>
/// <param name="ContactId">該原邀請的正式受邀人。</param>
/// <param name="ExpectedRowVersion">當前原名額列版次，提交仍用 server CAS 重驗。</param>
/// <param name="OperationId">與該可信事件一致的原操作鍵。</param>
internal sealed record ServiceOriginalReplyAuthority(ServiceSlotKey Slot, string ProviderChannelId, string SourceLineUserId,
    Guid InvitationId, Guid ContactId, long ExpectedRowVersion, Guid OperationId)
{
    /// <summary>在 Core 存取前檢查正式範圍完整，原事件、邀請、來源及配發必須保持一致。</summary>
    internal bool Matches(ServiceSignedReplyRequest request) =>
        Slot.OrganizationId != Guid.Empty && Slot.ChurchId != Guid.Empty &&
        Slot.ChannelId != Guid.Empty && Slot.SlotId != Guid.Empty && ContactId != Guid.Empty &&
        ExpectedRowVersion > 0 && ProviderChannelId == request.ProviderChannelId &&
        SourceLineUserId == request.SourceLineUserId && InvitationId == request.InvitationId &&
        OperationId == request.OperationId;

    /// <summary>一般診斷不輸出原教會、會友、事件、配發或列版次。</summary>
    public override string ToString() => nameof(ServiceOriginalReplyAuthority);
}

/// <summary>正式資料 owner 解析當前原 Channel、Contact、邀請與名額的完整關係。</summary>
internal interface IServiceInvitationReplyAuthority
{
    /// <summary>
    /// 只可用固定產品與已驗原 Channel 查同組織、教會與邀請，重驗目前配發、Contact 及角色。
    /// 重送用原事件讀回，不能改用現在的教會或新邀請。無權回空，真正故障保留原例外。
    /// 所有 SDK 租約與清理都在方法返回前完成，結果不含外借資源。
    /// </summary>
    ValueTask<ServiceOriginalReplyAuthority?> ReadAsync(ServiceSignedReplyRequest request, CancellationToken ct);
}

/// <summary>Host 擁有的原事件 Reply 邊界，只允許使用該事件一次。</summary>
internal interface IServiceInvitationReplySender
{
    /// <summary>再次驗原已配發 Channel 及原 Contact 後發固定確認。未知送達不改用 Push 或新事件補發。</summary>
    ValueTask SendAsync(WebhookEnvelope envelope, ServiceOriginalReplyAuthority authority,
        TextMessage reply, CancellationToken ct);
}

/// <summary>只接原卡片的已簽章會友回覆，等待權威交易及原事件 Reply 完成。</summary>
/// <param name="authority">Host 的正式權威讀回，缺來源時不要註冊此 handler。</param>
/// <param name="flow">由 Host 以同一正式持久端建立的 Core 邀請流程。</param>
/// <param name="sender">Host 擁有一切外連、Reply token 使用及排空的同 Channel 出口。</param>
internal sealed class ServicePostbackHandler(IServiceInvitationReplyAuthority authority, InvitationFlow flow,
    IServiceInvitationReplySender sender) : IChurchMessageHandler
{
    /// <summary>本入口固定分派鍵，不包含教會或會友值。</summary>
    public string Name => "gs2-service-invitation";

    /// <summary>唯一 postback 前綴的正常分派優先序。</summary>
    public int Priority => 100;

    /// <summary>交 Dispatcher 啟動檢查，與 F9 或其他 postback 不重疊。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } =
        Array.AsReadOnly(new[] { ServiceInvitationPostback.Prefix });

    /// <summary>只判斷精確且無歧義的單人原卡事件，無持久或傳輸 I/O。</summary>
    public bool CanHandle(WebhookEnvelope envelope) =>
        TryRead(envelope, out _, out _, out _);

    /// <summary>核對同一原事件後交 Core。僅首次確定提交回原事件，不另外推播。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryRead(envelope, out var invite, out var action, out var subject))
            return;

        // 不使用目前 Account 或 Contact 產生去重鍵；改配發／改綁後同一 provider 原事件仍保持原身分。
        var operation = DeterministicGuid.Create("Gs2.Service.Webhook.v1", envelope.ChannelId, envelope.WebhookEventId);
        var request = new ServiceSignedReplyRequest(envelope.ChannelId, subject, invite, operation, action);
        var current = await authority.ReadAsync(request, cancellationToken).ConfigureAwait(false);
        if (current is null || !current.Matches(request)) return;

        var result = await flow.ApplyAsync(new ServiceInvitationCommand(current.Slot, operation,
            current.ExpectedRowVersion, action, current.ContactId, invite), cancellationToken).ConfigureAwait(false);
        if (result != ServiceInvitationOutcome.Applied || envelope.ReplyToken is null) return;

        var reply = ServiceInviteFlexBuilder.BuildReply(action);
        await sender.SendAsync(envelope, current, reply, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>根事件由 envelope 驗證欄位唯一；兩個巢狀物件再驗型別、相關欄位唯一及長度。</summary>
    private static bool TryRead(WebhookEnvelope envelope, out Guid invite, out ServiceInvitationAction action, out string subject)
    {
        invite = default;
        action = default;
        subject = string.Empty;
        var root = envelope.Event;
        if (root.GetProperty("type").GetString() != "postback" ||
            !root.TryGetProperty("postback", out var postback) ||
            !TryUniqueString(postback, "data", 4, out var data) ||
            !ServiceInvitationPostback.TryParse(data, out invite, out action) ||
            !root.TryGetProperty("source", out var source) ||
            !TryUniqueString(source, "type", 8, out var type) || type != "user" ||
            !TryUniqueString(source, "userId", 8, out var identity) ||
            identity is not { Length: 33 } || identity[0] != 'U')
            return false;

        foreach (var c in identity.AsSpan(1))
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        subject = identity;
        return true;
    }

    /// <summary>只取唯一字串欄位；限制巢狀掃描，非物件或重複控制欄位直接拒絕。</summary>
    private static bool TryUniqueString(JsonElement candidate, string name, int limit, out string value)
    {
        value = string.Empty;
        if (candidate.ValueKind != JsonValueKind.Object) return false;

        var found = false;
        foreach (var property in candidate.EnumerateObject())
        {
            if (--limit < 0) return false;
            if (!property.NameEquals(name)) continue;
            if (found || property.Value.ValueKind != JsonValueKind.String) return false;
            found = true;
            value = property.Value.GetString()!;
        }
        return found && value.Length != 0;
    }
}
