/*
 * 檔案整體說明
 * 目的與定位：協調 G1-5 已成功兌換的管理員邀請與同教會個人宮格切換。
 * 主要流程：以伺服器獨立解析的教會、Channel 和 LINE 帳號核對已保存兌換，請資料層確認管理員綁定後，
 * 再以正式邀請主鍵作宮格冪等鍵。現有好友可以直接使用已確認兌換，流程不依賴 follow。
 * 信任與隔離：呼叫端需先驗簽並核對有效的管理員邀請，且將同一 operationId 與原 webhookEventId 隨回執傳入。
 * 資料層負責在同一次操作重驗目前 Channel 歸屬、兌換所有權、Contact 與角色，並保護唯一寫入。
 * Core 拒絕缺少原事件識別的 G1-5 兌換、錯誤範圍與未確認角色，不保存跨請求 LINE 身分。
 * 資源與失敗：本服務借用儲存及宮格服務，依序完整等待兩者，傳遞取消與故障。兩個階段各自有冪等鍵，
 * 重送仍須重驗同一兌換。無背景工作、資源所有權或快取。合成測試涵蓋拒絕、讀回及原作業接續。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>由伺服器確認的管理員邀請兌換，範圍仍須與已驗事件及資料層比對。</summary>
/// <param name="InviteId">權威邀請資料列的正式主鍵，亦為後續宮格冪等鍵。</param>
/// <param name="ChurchId">發出邀請的正式教會帳戶。</param>
/// <param name="ChannelId">發出邀請的正式 Channel 資料列識別。</param>
/// <param name="LineUserId">已保存兌換的 LINE 帳號，只供當次操作驗證。</param>
public sealed record AdminInviteRedemption(Guid InviteId, Guid ChurchId, Guid ChannelId, string LineUserId)
{
    /// <summary>原已驗 Webhook 導出的固定兌換識別，資料端需與邀請耗用及稽核同交易保存。</summary>
    public Guid OperationId { get; init; }

    /// <summary>對應的已驗來源事件 ID，只在當次綁定流程存續，不寫入一般診斷。</summary>
    public string? SourceWebhookEventId { get; init; }

    /// <summary>一般診斷不展開邀請和 LINE 身分欄位。</summary>
    public override string ToString() => nameof(AdminInviteRedemption);
}

/// <summary>由原子綁定資料層確認的同案結果，僅在伺服器記憶體傳遞。</summary>
/// <param name="Redemption">資料層讀回的該次兌換範圍與身分。</param>
/// <param name="ContactId">同教會已綁定且已具管理員指派的正式 Contact 主鍵。</param>
/// <param name="MenuRole">依目前管理員指派和訂閱狀態核定的行政宮格角色。</param>
public sealed record AdminBindingReceipt(AdminInviteRedemption Redemption, Guid ContactId, MenuRole MenuRole)
{
    /// <summary>回傳固定診斷摘要以免展開資料列識別。</summary>
    public override string ToString() => nameof(AdminBindingReceipt);
}

/// <summary>由固定產品及組織提供的管理員綁定儲存邊界。</summary>
public interface IAdminBindingStore
{
    /// <summary>
    /// 在權威儲存核對管理員兌換、目前教會與 Channel、帳號及指派資格，原子完成或讀回同案的 Contact 與角色。
    /// 已有相符的綁定只能重用，不重複建立或覆寫他人。若範圍失效，回空值且不寫入。傳輸未知與一致性故障應傳回原例外，
    /// 重試依原邀請主鍵和綁定唯一鍵讀回，呼叫結束前釋放所有租約。
    /// </summary>
    Task<AdminBindingReceipt?> EnsureBindingAsync(AdminInviteRedemption redemption, CancellationToken ct);
}

/// <summary>重驗已核身的兌換範圍，並只對資料層確認的管理員接續宮格作業。</summary>
public sealed class AdminBindingService(IAdminBindingStore store, IMenuSetService menus)
{
    /// <summary>
    /// 以已驗事件的教會、Channel 及 LINE 帳號核對邀請。拒絕回空值，成功回傳權威宮格作業識別。
    /// 若綁定完成後宮格作業中斷，原兌換可由伺服器重驗後接續同一作業。
    /// </summary>
    public async Task<Guid?> BindAsync(AdminInviteRedemption redemption, Guid verifiedChurchId, Guid verifiedChannelId,
        string verifiedLineUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (redemption is null || redemption.InviteId == Guid.Empty || verifiedChurchId == Guid.Empty ||
            redemption.OperationId == Guid.Empty ||
            verifiedChannelId == Guid.Empty || redemption.ChurchId != verifiedChurchId ||
            redemption.ChannelId != verifiedChannelId || !VerificationAudit.IsValidOperator(verifiedLineUserId) ||
            !string.Equals(redemption.LineUserId, verifiedLineUserId, StringComparison.Ordinal))
            return null;

        var binding = await store.EnsureBindingAsync(redemption, ct).ConfigureAwait(false);
        if (binding is null) return null;
        if (binding.Redemption != redemption || binding.ContactId == Guid.Empty ||
            binding.MenuRole is not (MenuRole.StaffAdministration or MenuRole.TrialStaffAdministration or
                MenuRole.GroupLeaderAdministration or MenuRole.TrialGroupLeaderAdministration))
            throw new InvalidOperationException("The saved administrator binding did not match the confirmed redemption.");

        ct.ThrowIfCancellationRequested();
        var request = new MenuSetMemberSwitchRequest(verifiedChannelId, verifiedChurchId, binding.ContactId,
            redemption.InviteId, binding.MenuRole);
        Guid operation = await menus.SwitchMemberMenuAsync(request, ct).ConfigureAwait(false);
        if (operation == Guid.Empty)
            throw new InvalidOperationException("The administrator menu operation was not confirmed.");
        return operation;
    }
}
