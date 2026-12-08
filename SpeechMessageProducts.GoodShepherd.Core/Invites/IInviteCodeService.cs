/*
檔案整體說明
目的與定位：01 §4 的 G1-7 邀請碼跨線契約，供 G1-5 與註冊流程發碼、兌換及撤銷。
主要功能與流程：發碼回明碼及正式識別，兌換原子確認一次性使用，撤銷限已授權的同範圍邀請。
固定產品和組織由 Host 驗證，教會、Channel、LINE 身分及事件識別來自已驗證來源。
使用邊界與維護：本介面不保留資料。正式實作須以持久唯一性驗證競爭、重送、逾期、
隔離及租約歸還，避免跨教會查詢或在不明提交後產生第二份。記憶體實作僅供離線使用。
*/
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Invites;

/// <summary>固定產品及組織的一次性邀請碼服務。業務授權由伺服器在呼叫前推導並由實作重驗。</summary>
public interface IInviteCodeService
{
    /// <summary>
    /// 持久保存雜湊後才交付八碼明文。現任管理員發起的交接邀請效期七天，其餘十四天。
    /// 同一已驗作業可續辦原邀請並沿用其到期時間。同鍵遇到不同範圍、用途或交接標記，或原邀請已撤銷、
    /// 已用或失效，都要拒絕。提交未明時只用原作業查證。
    /// </summary>
    Task<IssuedInvite> IssueAsync(InviteIssueRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 原子確認同教會、同 Channel 的一次兌換。首次 Webhook 可只傳已驗 Channel 並將 ChurchId 留空，
    /// 實作必須從輸入碼的正式 Active 鍵唯一讀回教會，再做完整範圍檢查。拒絕、逾期、撤銷、異範圍、不同事件的重放或
    /// 鎖定都回空。每個 LINE 主體在同 Channel 五次失敗即鎖十五分鐘。只有已確認的同範圍、
    /// 同主體且同來源事件可讀回原回執以續辦，不能重新耗用或觸發其他邀請。
    /// </summary>
    Task<InviteRedemption?> RedeemAsync(InviteRedeemRequest request, CancellationToken cancellationToken);

    /// <summary>在已核對的教會及 Channel 撤銷尚未兌換的邀請。缺席或不符時回 false。</summary>
    Task<bool> RevokeAsync(InviteScope scope, Guid inviteId, CancellationToken cancellationToken);
}
