/*
檔案整體說明
目的與定位：G1-7 教會 Channel 的唯一八碼文字入口，接收既有 ChurchMessageDispatcher 傳入的單次已驗事件。
主要功能與流程：確認一對一文字的形狀，先由權威來源驗證固定 Messaging Channel，再把邀請碼、驗簽原事件及穩定作業識別交給訊息專用兌換入口，由唯一 codehash 找出原教會。
要求回執帶有正式教會，並核對 Channel、主體、原作業及原 Webhook 事件；依已保存用途委派給唯一處理器。管理員用途只先驗證，必須由綁定交易 owner 與其他成功寫入一同耗用。拒絕的兌換不回傳邀請資訊。
使用邊界與維護：本文只提供明碼。空教會的前置 scope 只代表已驗 Channel，不是教會授權；兌換服務必須讀回邀請及目前配發後才能成功。
兌換及下游均完整等待，取消不遺留子工作。服務與用途處理器由事件 DI scope 擁有，明碼、事件和
回執與事件識別只在呼叫中使用，無快取或背景程序。ProxyRegistration 續作密文綁定原 LINE 主體並放在 URL fragment，LIFF 讀取後立即清除；連結只經原事件 Reply 傳送。管理員驗證回執本身不表示邀請已耗用，只有交易 owner 完整讀回後才成功。真正故障交既有 queue 診斷，異常訊息不帶個資或明碼。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>依固定部署及已驗事件確認公開 Channel；教會歸屬稍後由持久邀請碼唯一解析。</summary>
internal interface IInviteWebhookScopeResolver
{
    /// <summary>
    /// 以固定部署、已驗公開 Channel 及 LINE 主體形狀，取得空 ChurchId 的前置 scope。
    /// 回值只允許兌換服務查鎖定帳及邀請 Active 鍵，不能據此授權任何教會寫入；正式教會必須由邀請列讀回。
    /// 不可信輸入回空，外部故障交既有診斷，返回前須排空並歸還資源。
    /// </summary>
    ValueTask<InviteScope?> ResolveAsync(string messagingChannelId, string lineUserId, CancellationToken cancellationToken);
}

/// <summary>為教會文字入口依用途選擇原子兌換或用途 owner 同交易完成兌換。</summary>
internal interface IInviteMessageRedemptionService
{
    /// <summary>
    /// 普通用途依既有邀請契約原子兌換。管理員用途只回傳已驗候選，由管理員綁定交易同時耗用邀請、建立 Contact、角色及稽核。
    /// </summary>
    Task<InviteRedemption?> RedeemForDispatchAsync(InviteRedeemRequest request, CancellationToken cancellationToken);
}

/// <summary>把已驗的一對一邀請文字轉為原子兌換及用途分派，不保存跨事件資料。</summary>
internal sealed class InviteRedeemTextHandler(
    IInviteWebhookScopeResolver authority,
    IInviteMessageRedemptionService codes,
    IEnumerable<IInvitePurposeHandler> handlers,
    IInviteRedeemReplySender? replySender = null) : IChurchMessageHandler
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly Dictionary<InvitePurpose, IInvitePurposeHandler> byPurpose = BuildPurposeMap(handlers);

    /// <summary>供 Host 啟動驗證使用的固定處理器名稱。</summary>
    public string Name => "member-invite-redeem";

    /// <summary>符合明確邀請碼形狀的文字優先於一般文字處理器。</summary>
    public int Priority => 100;

    /// <summary>本入口僅接受文字，不宣告 postback 前綴。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.Empty<string>();

    /// <summary>只依單筆已驗事件形狀選路，選路時不讀外部權威或變更邀請狀態。</summary>
    public bool CanHandle(WebhookEnvelope envelope) => TryReadText(envelope.Event, out _, out _);

    /// <summary>確認範圍後以原事件兌換，再等候唯一用途處理器完成或回報故障。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadText(envelope.Event, out var subject, out var code))
            return;

        var scope = await authority.ResolveAsync(envelope.ChannelId, subject, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (scope is not { } verified || verified.ChannelId == Guid.Empty ||
            string.IsNullOrWhiteSpace(envelope.WebhookEventId))
            return;

        // 事件識別只在原 Messaging Channel 的範圍內可重送，異教會或異 Channel 不得續辦原作業。
        var operation = DeterministicGuid.Create("gs2.member-invite.redeem.v1", verified.ChurchId,
            verified.ChannelId, envelope.ChannelId, envelope.WebhookEventId);
        var request = new InviteRedeemRequest(verified, subject, operation, code)
        {
            SourceWebhookEventId = envelope.WebhookEventId
        };
        var redeemed = await codes.RedeemForDispatchAsync(request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (redeemed is null)
            return;
        if (redeemed.InviteId == Guid.Empty || redeemed.Scope.ChurchId == Guid.Empty ||
            redeemed.Scope.ChannelId != verified.ChannelId ||
            (verified.ChurchId != Guid.Empty && redeemed.Scope.ChurchId != verified.ChurchId) ||
            redeemed.OperationId != operation || redeemed.SourceWebhookEventId != envelope.WebhookEventId ||
            !string.Equals(redeemed.LineUserId, subject, StringComparison.Ordinal) ||
            redeemed.TargetContactId == Guid.Empty ||
            (redeemed.Purpose == InvitePurpose.MemberBinding && redeemed.TargetContactId is null) ||
            !byPurpose.TryGetValue(redeemed.Purpose, out var handler))
            throw new InvalidOperationException("邀請兌換回執與已驗證的事件範圍不符。");

        await handler.HandleAsync(redeemed, cancellationToken).ConfigureAwait(false);
        if (handler is IInvitePurposeReplyProvider replyProvider)
        {
            if (replySender is null || envelope.ReplyToken is not { Length: > 0 } replyToken)
                throw new InvalidOperationException("邀請用途需要原事件 Reply 能力但 Host 未完成設定。");
            var message = replyProvider.CreateReply(redeemed);
            cancellationToken.ThrowIfCancellationRequested();
            await replySender.ReplyAsync(envelope.ChannelId, replyToken, message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>所有用途須於開始處理事件前各自有唯一接手者，避免先耗用再發現用途缺漏。</summary>
    private static Dictionary<InvitePurpose, IInvitePurposeHandler> BuildPurposeMap(
        IEnumerable<IInvitePurposeHandler> handlers)
    {
        var map = new Dictionary<InvitePurpose, IInvitePurposeHandler>(3);
        foreach (var handler in handlers)
        {
            if (handler is null)
                throw new InvalidOperationException("邀請用途的處理器設定缺漏。");
            var purpose = handler.Purpose;
            if (purpose is not (InvitePurpose.Administrator or InvitePurpose.MemberBinding or InvitePurpose.ProxyRegistration) ||
                !map.TryAdd(purpose, handler))
                throw new InvalidOperationException("邀請用途的處理器設定重複或無效。");
        }
        if (map.Count != 3)
            throw new InvalidOperationException("邀請用途的處理器設定不完整。");
        return map;
    }

    /// <summary>辨識精確八碼的一對一文字，只接受明確且唯一的 JSON 欄位。暫存值僅供本次呼叫。</summary>
    private static bool TryReadText(JsonElement body, out string subject, out string code)
    {
        subject = string.Empty;
        code = string.Empty;
        if (!string.Equals(ReadString(body, "type"), "message", StringComparison.Ordinal) ||
            !TryGetUnique(body, "message", out var message) ||
            !string.Equals(ReadString(message, "type"), "text", StringComparison.Ordinal) ||
            ReadString(message, "text") is not { Length: 8 } candidate ||
            !TryGetUnique(body, "source", out var source) ||
            !string.Equals(ReadString(source, "type"), "user", StringComparison.Ordinal) ||
            ReadString(source, "userId") is not { Length: 33 } userId || userId[0] != 'U')
            return false;

        foreach (var character in candidate)
            if (!char.IsAscii(character) || Alphabet.IndexOf(char.ToUpperInvariant(character), StringComparison.Ordinal) < 0)
                return false;
        foreach (var character in userId.AsSpan(1))
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;

        subject = userId;
        code = candidate.ToUpperInvariant();
        return true;
    }

    /// <summary>只接受唯一的字串欄位，避免同名第二個值取代第一個值。</summary>
    private static string? ReadString(JsonElement element, string name) =>
        TryGetUnique(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>在已受 webhook 本文上限限制的物件中查找唯一欄位，型別或名稱不符即拒絕。</summary>
    private static bool TryGetUnique(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (found) return false;
            value = property.Value;
            found = true;
        }
        return found;
    }
}
