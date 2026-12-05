/*
 * 檔案整體說明
 * 目的與定位：協調 G1-5 名額已正式配發後的首次管理員發碼及交付。
 * 主要流程：接受服務端驗證的教會、Channel 和 F3 申請主鍵，由線 B 的邀請儲存以同一作業發碼。
 * 成功保存原邀請後才交付同一次的明碼，並等待傳送結果；未知時保留原作業，重播由儲存與發送方分別去重。
 * 信任與隔離：呼叫端須以當前配發資料核對範圍，交付端另驗當案申請人。此流程不接受表單、LINE 字串或網址作授權。
 * 資源與驗證：不擁有儲存、發送器、連線或背景工作。明碼限於本次等待中的呼叫，不回給其他流程或寫入診斷。
 * 取消與傳送失敗原樣傳遞；未確認的結果不撤銷邀請，也不以新鍵再發。合成測試驗原作業、異範圍與取消。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>沿已確認的 F3 配發作業發出並交付首次管理員邀請。持久資料與傳輸各由注入端擁有。</summary>
public sealed class AdminInviteFlow(IInviteCodeService invites)
{
    /// <summary>只對有效的同教會配發發碼，並等待交付。交付未確認時向呼叫端回報失敗，由相同作業識別續辦。</summary>
    /// <param name="scope">由呼叫端核對的教會與當前 Channel。</param>
    /// <param name="allocationRequestId">同一配發的 F3 正式申請主鍵，亦為發碼作業的穩定識別。</param>
    /// <param name="deliver">以權威申請人範圍及同一配發事件交付原邀請，只在當次操作短暫持有明碼。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，發碼與交付都必須完整等待。</param>
    public async Task DeliverInitialAsync(InviteScope scope, Guid allocationRequestId,
        Func<IssuedInvite, CancellationToken, Task<bool>> deliver, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || allocationRequestId == Guid.Empty)
            throw new ArgumentException("A verified channel allocation is required.");
#if NETFRAMEWORK
        if (deliver is null) throw new ArgumentNullException(nameof(deliver));
#else
        ArgumentNullException.ThrowIfNull(deliver);
#endif

        var invite = await invites.IssueAsync(new InviteIssueRequest(scope, InvitePurpose.Administrator,
            allocationRequestId, null, null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (invite.InviteId == Guid.Empty || !await deliver(invite, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("The initial administrator invitation delivery was not confirmed.");
    }
}
