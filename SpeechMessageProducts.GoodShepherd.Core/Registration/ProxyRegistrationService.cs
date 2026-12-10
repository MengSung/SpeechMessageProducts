/*
檔案整體說明
目的與定位：G1-7 代註冊邀請的 Core 協調器，將已兌換的代理註冊用途送入既有人工審核流程。
主要功能與流程：接受伺服器邀請 owner 已確認的 ProxyRegistration 回執及註冊表單，先驗證正式邀請、教會、Channel、LINE 主體、非空 OperationId 與長度受限且不含控制字元的原 Webhook event id，再依原邀請、教會、Channel 與主體建立穩定作業識別，委派 RegistrationService 執行同教會候選查詢與 F9 待審保存。
姓名電話只產生候選，即使唯一命中也不自動綁定；同一次邀請重送沿用原作業。
使用邊界與維護：此服務只接受可信伺服器呼叫，不把 DTO 當成 Web 身分證明。呼叫端須從 D365 邀請兌換
回執取得 redemption，缺少原 OperationId 或已驗 Webhook event id 時必須拒絕；Host 及資料 owner 仍須重驗教會、Channel、Invite、Contact 與目前授權。
本服務不保存邀請碼、表單、候選或跨請求狀態，不持有資源或建立背景工作；候選、SDK 租約及 F9 作業
由 RegistrationService 與注入的持久 owner 在本次呼叫內排空。故障與取消沿原介面傳回。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Registration;

/// <summary>把已兌換的代理註冊邀請交給與一般註冊相同的人工審核流程。</summary>
public sealed class ProxyRegistrationService(RegistrationService registrations)
{
    /// <summary>
    /// 僅接受帶有非空原 OperationId 與有效 Webhook event id 的 ProxyRegistration 兌換回執。作業鍵由伺服器依原邀請、範圍及主體產生，
    /// 表單不提供教會、Channel、Contact、邀請目的或操作識別。
    /// </summary>
    /// <param name="redemption">由正式邀請儲存回傳、尚未交給其他用途處理器的當次回執。</param>
    /// <param name="name">待審姓名。</param>
    /// <param name="phone">待審電話。</param>
    /// <param name="cancellationToken">呼叫端取消訊號，等待候選來源及待審儲存完整返回。</param>
    /// <returns>正式 F9 審核識別；即使候選唯一亦不自動綁定。</returns>
    public Task<Guid> SubmitAsync(InviteRedemption redemption, string name, string phone,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (redemption is null || redemption.Purpose != InvitePurpose.ProxyRegistration ||
            redemption.InviteId == Guid.Empty || redemption.Scope.ChurchId == Guid.Empty ||
            redemption.Scope.ChannelId == Guid.Empty || redemption.LineUserId is not { Length: 33 } lineUserId ||
            !IsLineUser(lineUserId) || redemption.TargetContactId.HasValue || redemption.OperationId == Guid.Empty ||
            redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 } sourceEventId ||
            sourceEventId.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw new ArgumentException("代理註冊需要同範圍的有效邀請回執。", nameof(redemption));

        var operationId = DeterministicGuid.Create("Gs2.ProxyRegistration.Submission.v1",
            redemption.Scope.ChurchId, redemption.Scope.ChannelId, redemption.InviteId, lineUserId);
        return registrations.SubmitAsync(new RegistrationRequest(redemption.Scope, lineUserId,
            operationId, name, phone), cancellationToken);
    }

    /// <summary>檢查回執主體的 canonical 形狀，真實身分仍由邀請與 Host 權威 owner 驗證。</summary>
    private static bool IsLineUser(string value)
    {
        for (var index = 1; index < value.Length; index++)
            if (value[index] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}
