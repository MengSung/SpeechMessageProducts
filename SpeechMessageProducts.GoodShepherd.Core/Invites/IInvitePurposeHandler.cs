/*
檔案整體說明
目的與定位：將 G1-7 單一文字入口取得的已確認邀請兌換交給核定的目的處理器。
主要功能與流程：分派依權威保存的目的選出已註冊的處理器。下游以正式邀請識別作冪等鍵，
重新驗證教會、Channel 及綁定資格才寫入。
使用邊界與維護：處理器不接收明碼，不能自行兌換。呼叫端等候完成或失敗，已開始的動作
須排空才回傳；本介面沒有背景責任。離線組合測試只驗委派，正式處理器各自驗證權威來源。
*/
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Invites;

/// <summary>接續一種已確認的邀請用途。每個用途只由產品 Host 註冊一個處理器。</summary>
public interface IInvitePurposeHandler
{
    /// <summary>此處理器負責的權威用途，分派端只允許唯一對應。</summary>
    InvitePurpose Purpose { get; }

    /// <summary>以已保存的邀請識別接續同案，異範圍拒絕，未知提交須在同案重驗後才續辦。</summary>
    Task HandleAsync(InviteRedemption redemption, CancellationToken cancellationToken);
}
