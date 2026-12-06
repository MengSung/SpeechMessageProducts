/*
 * 檔案整體說明
 *
 * 目的與定位：定義同工差勤的病假證明等私有附件之儲存邊界，供 Web 儲存實作、簽核授權服務及保留期工作共用。
 *
 * 主要功能與流程：以權威來源預留的教會、請假單與附件三段 GUID 為操作範圍。上傳以同一鍵原子提交、讀取交回單次
 * 擁有的串流、刪除只操作該鍵且可重試。三段識別不能代替登入、附件關聯或簽核身分的查驗。
 *
 * 使用邊界與維護：此介面不持有請求、登入狀態、內容或連線。呼叫端在上傳完成前擁有來源；成功讀取後擁有回傳串流，
 * 在單次回應結束、逾時或取消時釋放。實作對故障保留原例外，無法提交時不得讓未完成內容可讀，重試不可覆蓋正式附件。
 */
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>
/// 私有附件的完整儲存識別。來源必須已授權且能驗證三段關聯，由資料庫預留的附件鍵維持重送與保留期操作一致。
/// </summary>
/// <param name="TenantId">由主機驗證的教會正式識別。</param>
/// <param name="RequestId">同一教會底下的請假單正式識別。</param>
/// <param name="AttachmentId">由服務端權威來源配置的不可重用附件正式識別。</param>
public readonly record struct LeaveAttachmentKey(Guid TenantId, Guid RequestId, Guid AttachmentId)
{
    /// <summary>拒絕預設或缺少部分識別的組合，正式關聯與授權仍由權威來源檢查。</summary>
    public bool IsValid => TenantId != Guid.Empty && RequestId != Guid.Empty && AttachmentId != Guid.Empty;
}

/// <summary>
/// 私有附件內容儲存。每次只操作單一完整鍵；呼叫端須在呼叫前確認當次教會、請假單、附件及操作者的權限。
/// </summary>
public interface IPrivateAttachmentStore
{
    /// <summary>
    /// 在限制內完整讀取借入串流並原子發布。相同鍵的正式檔已存在時不覆蓋，由權威來源讀回原提交及處理未知結果。
    /// 未提交的暫存由實作清理，資料提交後的參照更新或對帳由權威來源負責。
    /// </summary>
    Task SaveAsync(LeaveAttachmentKey reservedKey, Stream content, CancellationToken cancellationToken);

    /// <summary>
    /// 以同一組合鍵開啟正式內容。回傳空值代表檔案不存在；非空串流由呼叫端在當次回應結束或中斷時釋放。
    /// 受保護目錄、容量或檔案驗證失敗須拋出例外以供診斷。
    /// </summary>
    Task<Stream?> OpenReadAsync(LeaveAttachmentKey key, CancellationToken cancellationToken);

    /// <summary>
    /// 刪除同一組合鍵的正式內容，已不存在視為成功。未能刪除時須拋出例外，權威參照不能提前改成已刪除。
    /// </summary>
    Task DeleteAsync(LeaveAttachmentKey key, CancellationToken cancellationToken);
}
