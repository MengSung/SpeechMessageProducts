/*
 * 檔案整體說明
 *
 * 目的與定位：定義差勤附件的簽核期讀取閘門，供 Web 在驗證登入及教會範圍後使用。只有此附件所屬
 * 請假單當前待處理簽核所指派且仍有效的同工能讀取，已結案、附件不存在或其他範圍一律不發布內容。
 *
 * 主要功能與流程：以完整附件鍵及伺服器驗證的同工識別向權威查詢取得存取決定，開檔後再確認以縮小
 * 開檔期間的撤權競態。驗證失敗、取消或查詢例外時關閉尚未移交的串流。成功讀取由呼叫端擁有。
 *
 * 使用邊界與維護：不保存權限快照、憑證、身份或資源。最終驗證通過才移交該次回應的串流，HTTP 端負責
 * 設定禁止快取與在其終了時排空。替身測試涵蓋異租戶及撤權競態，權威來源必須另外驗證真實簽核與附件關聯。
 */
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>由權威請假、附件與簽核資料決定單次存取，不能使用泛用角色、舊名單或客戶端傳入的身分冒充。</summary>
public interface ILeaveAttachmentGrantSource
{
    /// <summary>
    /// 檢查同一教會、請假單、已發布的附件及伺服器核實的同工。僅當請假單正在簽核且該同工仍是
    /// 當前待處理步驟的有效簽核人時回傳 true，任何不符或資料不明都不放行。取消時應及早退出。
    /// </summary>
    Task<bool> HasActiveGrantAsync(LeaveAttachmentKey key, Guid contactId, CancellationToken cancellationToken);
}

/// <summary>在同一請求內檢查現行授權，管理尚未移交的附件串流，不在多次請求間重用任何讀取狀態。</summary>
/// <param name="grants">借用的權威存取查詢，生命週期由主機管理。</param>
/// <param name="files">借用的私有儲存，生命週期由主機管理。</param>
public sealed class LeaveAttachmentAccessService(ILeaveAttachmentGrantSource grants, IPrivateAttachmentStore files)
{
    /// <summary>
    /// 驗證權威授權後才開啟檔案，並在移交前重讀授權。空鍵、不符、撤權或不存在均回空值；
    /// 故障及取消保留原例外，成功時由呼叫端在本次回應關閉回傳串流。
    /// </summary>
    public async Task<Stream?> OpenReadAsync(LeaveAttachmentKey key, Guid authenticatedContactId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.IsValid || authenticatedContactId == Guid.Empty ||
            !await grants.HasActiveGrantAsync(key, authenticatedContactId, cancellationToken).ConfigureAwait(false))
            return null;

        var content = await files.OpenReadAsync(key, cancellationToken).ConfigureAwait(false);
        if (content is null)
            return null;

        var transferred = false;
        try
        {
            if (!await grants.HasActiveGrantAsync(key, authenticatedContactId, cancellationToken).ConfigureAwait(false))
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            transferred = true;
            return content;
        }
        finally
        {
            if (!transferred)
                content.Dispose();
        }
    }
}
