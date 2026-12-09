/*
 * 檔案整體說明
 * 目的與定位：接續線 B 已驗證並確認兌換的 G1-5 管理員邀請。教會 Channel 只有線 B 的文字入口。
 * 主要流程：驗證用途、未指定會友、穩定 OperationId 及已驗原 WebhookEventId，再以正式邀請主鍵、教會、Channel 和 LINE 主體交給綁定服務。
 * 信任與隔離：分派器只能傳入伺服器的已確認回執。綁定資料層仍須重讀權威兌換及目前 Channel 歸屬，確認同一教會的 Contact 和角色後才可排宮格。
 * 資源與驗證：所有資料限本次事件 scope，沒有背景工作、快取或連線所有權。完整等待綁定及宮格受理並傳遞取消。
 * 已確認回執無法完成後續時回報失敗，原事件重送沿用正式邀請主鍵。合成測試涵蓋異範圍、錯用途、重送與主機未配置。
 */
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>將已確認的管理員兌換接上產品綁定。資料層重新驗證範圍，正式邀請主鍵同時識別宮格作業。</summary>
internal sealed class AdminInvitePurposeHandler(AdminBindingService binding) : IInvitePurposeHandler
{
    /// <summary>只接收線 B 從權威兌換讀回的管理員用途。</summary>
    public InvitePurpose Purpose => InvitePurpose.Administrator;

    /// <summary>接續未指定會友的管理員邀請，既有好友可直接完成。無法確認綁定時向分派端回報失敗。</summary>
    public async Task HandleAsync(InviteRedemption redemption, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (redemption is null || redemption.Purpose != Purpose || redemption.TargetContactId.HasValue ||
            redemption.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(redemption.SourceWebhookEventId))
            throw new InvalidOperationException("The saved redemption is not an unassigned administrator invitation.");

        var (churchId, channelId) = redemption.Scope;
        var request = new AdminInviteRedemption(redemption.InviteId, churchId, channelId, redemption.LineUserId)
        {
            OperationId = redemption.OperationId,
            SourceWebhookEventId = redemption.SourceWebhookEventId
        };
        var operation = await binding.BindAsync(request, churchId, channelId, redemption.LineUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!operation.HasValue)
            throw new InvalidOperationException("The administrator binding was not confirmed.");
    }
}
