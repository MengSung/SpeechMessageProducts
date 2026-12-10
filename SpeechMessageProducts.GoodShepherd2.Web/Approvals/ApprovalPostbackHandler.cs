/*
 * 檔案整體說明
 * 目的與定位：F9 在好牧人 2.0 的已驗 Webhook 處理器，解析固定 ap postback、在審核單租戶找 Actor、呼叫共用審核引擎，再以 F5 權威出口回覆結果。
 * 主要功能與流程：非審核事件不執行業務，格式歧義及來源非 user 不處理。固定 T00 僅委派平台處理器，未註冊時安全返回。其他頻道先以原 F9 Actor 解析租戶；會友專用交易未接手時，再將已驗來源交差勤 typed dispatcher，只有 NotHandled 才沿用通用決定。差勤成功或重播須核對原審核 ID、同教會及固定用途才回覆 F5。會友註冊若有專用交易，僅該 owner 接原卡，未明結果不回覆。來源只取自 envelope 已驗 Channel 與 source.userId，不使用 LIFF 目前租戶。
 * 使用邊界與維護：handler 為單事件 scope，沒有快取或背景子工作；envelope、token 與 Actor 只活至 await 返回。F5 仍重驗測試租戶、Channel 與完整收件人，未知發送結果不得換事件鍵重送；真正失敗原樣拋給 queue 的共用安全告警，取消及預期拒絕不另通知。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using Line.Messaging;
using System.Globalization;
using System.Text.Json;

namespace SpeechMessageProducts.GoodShepherd2.Web.Approvals;

/// <summary>單次已驗事件到共用引擎與 F5 的產品轉接；不持有登入或租戶狀態。</summary>
internal sealed class ApprovalPostbackHandler(IApprovalService approvals, IApprovalActorResolver actors, ILinePushGateway gateway,
    SpeechMessageOaWebhookConfiguration? t00 = null, IPlatformApprovalPostback? platform = null,
    IRegistrationReviewDecisionStore? registration = null, LeaveApprovalHandler? leave = null,
    IApprovalTypedEventDispatcher? typed = null) : IWebhookEnvelopeHandler
{
    /// <summary>完整 await 決定與回覆；無關事件與預期非法輸入安全忽略，不偽稱已完成審核業務。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        JsonElement root = envelope.Event;
        if (!String(root, "type", out string? type) || type != "postback" || !root.TryGetProperty("source", out var source) ||
            !UniqueObject(source, 8) || !String(source, "type", out string? sourceType) || sourceType != "user" ||
            !String(source, "userId", out string? user) || !ValidUser(user) || !root.TryGetProperty("postback", out var postback) ||
            !UniqueObject(postback, 4) || !String(postback, "data", out string? data) || !ApprovalPostbackParser.TryParse(data, out var input)) return;
        if (t00?.ChannelId == envelope.ChannelId)
        {
            if (t00.IsConfigured && platform is not null)
                await platform.HandleAsync(input, envelope, user!, cancellationToken).ConfigureAwait(false);
            return;
        }
        var actor = await actors.ResolveAsync(input.ApprovalId, envelope.ChannelId, user!, cancellationToken).ConfigureAwait(false);
        if (actor is null || actor.Product != GoodShepherd2Product.Name || actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty) return;
        var registered = registration is null ? null : await registration.ConfirmOriginalCardAsync(actor, input,
            envelope.ChannelId, user!, envelope.WebhookEventId, cancellationToken).ConfigureAwait(false);
        if (registered == RegistrationManualDecisionResult.ReconciliationRequired)
            return;

        string? leaveText = null;
        if (registered is null && leave is not null && typed is not null)
        {
            var result = await typed.DispatchAsync(input, envelope.ChannelId, user!, leave, cancellationToken)
                .ConfigureAwait(false);
            if (result.Status != ApprovalTypedDispatchStatus.NotHandled)
            {
                // 只有共用 F9 已驗的原事件可發布文字；拒絕與來源錯置不退回通用 Decide，以免消耗別種用途。
                if (result.AuthorizedEvent is not { } original || original.ApprovalId != input.ApprovalId ||
                    original.TenantId != actor.TenantId || !leave.CanHandle(original)) return;
                leaveText = result.Status switch
                {
                    ApprovalTypedDispatchStatus.Applied or ApprovalTypedDispatchStatus.AlreadyProcessed => "審核已完成。",
                    ApprovalTypedDispatchStatus.Expired => "此審核已到期。",
                    ApprovalTypedDispatchStatus.StaleVersion => "申請內容已更新，請看最新卡片。",
                    _ => null
                };
                if (leaveText is null) return;
            }
        }

        string text = leaveText ?? (registered switch
        {
            RegistrationManualDecisionResult.Applied or RegistrationManualDecisionResult.Recovered => "審核已完成。",
            RegistrationManualDecisionResult.Forbidden => "無法處理此審核。",
            null => OutcomeText(await approvals.DecideAsync(input, actor, cancellationToken).ConfigureAwait(false)),
            _ => throw new InvalidOperationException("不支援的會友審核結果。")
        });
        var scope = new PushScope(GoodShepherd2Product.Name, envelope.ChannelId, actor.TenantId, "", null);
        var sent = await gateway.SendAsync(scope, [user!], [new TextMessage(text)], MessageCategory.Transactional,
            envelope.CorrelationId, cancellationToken).ConfigureAwait(false);
        // 只有明確的權威 scope／membership 拒絕是預期結果；內容衝突或未知狀態交給 queue 告警，不重送。
        bool expectedRejection = sent.RejectedReason is PushRejectedReason.ForeignRecipient or PushRejectedReason.ForeignScope or PushRejectedReason.NonTestTenant;
        bool accepted = sent.RejectedReason == PushRejectedReason.None && sent.AcceptedRecipientCount == 1;
        if (sent.RequiresReconciliation || !accepted && !(expectedRejection && sent.AcceptedRecipientCount == 0))
            throw new InvalidOperationException("Approval result delivery requires reconciliation.");
    }

    /// <summary>通用 F9 完整結果沿用既有語意與已決定者顯示範圍。</summary>
    private static string OutcomeText(ApprovalOutcome outcome) => outcome.Kind switch
        {
            ApprovalOutcomeKind.Applied => "審核已完成。",
            ApprovalOutcomeKind.Expired => "此審核已到期。",
            ApprovalOutcomeKind.Invalid or ApprovalOutcomeKind.Forbidden => "無法處理此審核。",
            ApprovalOutcomeKind.AlreadyDecided when !string.IsNullOrWhiteSpace(outcome.ByName) && outcome.ByName.Length <= 200 &&
                !outcome.ByName.Any(char.IsControl) && outcome.At is DateTimeOffset at && at.Offset == TimeSpan.Zero =>
                $"此審核已由 {outcome.ByName} 於 {at.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)} 完成。",
            _ => throw new InvalidOperationException("Invalid approval outcome.")
        };

    /// <summary>只讀字串而不把錯型別例外含輸入傳入診斷，巢狀物件另先驗唯一性。</summary>
    private static bool String(JsonElement value, string name, out string? text)
    {
        text = null;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        text = property.GetString(); return text is not null;
    }

    /// <summary>小型 source／postback 候選必須完整無重複；不能由 GetProperty 的最後一筆勝出規則選使用者或 token。</summary>
    private static bool UniqueObject(JsonElement value, int maximum)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (names.Count >= maximum || !names.Add(property.Name)) return false;
        return true;
    }

    /// <summary>來源必須是 canonical LINE 單人識別，語法有效仍不等於已授權或屬於該租戶。</summary>
    private static bool ValidUser(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U') return false;
        foreach (char c in value.AsSpan(1)) if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) return false;
        return true;
    }
}

/// <summary>固定 T00 的最終決定入口，僅接收已驗 Webhook 的解析候選。不得將平台事件委派到教會處理。</summary>
internal interface IPlatformApprovalPostback
{
    /// <summary>在原事件 scope 中等候平台預檢、決定及回覆。來源、憑證及取消只在本次呼叫使用。</summary>
    ValueTask HandleAsync(ApprovalDecisionInput input, WebhookEnvelope envelope, string sourceLineUserId,
        CancellationToken cancellationToken);
}
