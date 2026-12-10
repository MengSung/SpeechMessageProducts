/*
檔案整體說明
目的與定位：將已驗證的 G1-7 MemberBinding 邀請交給同交易資料 owner，完成後以原邀請識別接續會友宮格工作。
主要流程：只接受指定既有 Contact 的原邀請回執，由 D365MemberInviteBindingStore 重驗教會、Channel、Contact、F8 綁定狀態、版本與失敗鎖，並在一筆 ExecuteTransactionRequest 同時提交綁定、邀請耗用、稽核與鎖定清除；成功讀回後再以穩定原 InviteId 排入 F4 會友宮格切換。
使用邊界與生命週期：本處理器不接收邀請碼、不保存身分或跨事件狀態。資料 lease 由 store 借用並釋放，F4 工作由 IMenuSetService 擁有，使用同一 InviteId 作冪等鍵；任何階段失敗都向 webhook 原事件回報，重送只重讀交易並重排同一 F4 工作。
失敗與驗證：範圍、目標 Contact、原事件或同案回讀不完整均 fail closed。合成測試驗證委派、F4 原鍵及缺依賴不註冊；尚無 D365 新鮮 Published 欄鍵時，store 在任何列寫入前拒絕。
*/
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>接續已驗的既有會友綁定邀請，僅在完整資料交易讀回後排入會友宮格切換。</summary>
internal sealed class MemberInvitePurposeHandler(IMemberInviteBindingStore bindings, IMenuSetService menus)
    : IInvitePurposeHandler
{
    /// <summary>本處理器只負責邀請內明確指定的既有會友。</summary>
    public InvitePurpose Purpose => InvitePurpose.MemberBinding;

    /// <summary>以原 InviteId／OperationId 重讀或提交同案綁定，再重送同一 F4 工作。</summary>
    public async Task HandleAsync(InviteRedemption redemption, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (redemption is not { Purpose: InvitePurpose.MemberBinding, TargetContactId: { } contactId } ||
            redemption.InviteId == Guid.Empty || redemption.OperationId == Guid.Empty || contactId == Guid.Empty ||
            redemption.Scope.ChurchId == Guid.Empty || redemption.Scope.ChannelId == Guid.Empty ||
            string.IsNullOrWhiteSpace(redemption.SourceWebhookEventId))
            throw new InvalidOperationException("會友邀請回執缺少原作業或指定 Contact。");

        var savedContact = await bindings.EnsureBindingAsync(redemption, cancellationToken).ConfigureAwait(false);
        if (savedContact != contactId)
            throw new InvalidOperationException("會友邀請同交易尚未確認目標 Contact 綁定。");

        cancellationToken.ThrowIfCancellationRequested();
        var operation = await menus.SwitchMemberMenuAsync(new MenuSetMemberSwitchRequest(
            redemption.Scope.ChannelId, redemption.Scope.ChurchId, contactId, redemption.InviteId, MenuRole.Member),
            cancellationToken).ConfigureAwait(false);
        if (operation == Guid.Empty)
            throw new InvalidOperationException("會友宮格 F4 原作業未確認。");
    }
}
