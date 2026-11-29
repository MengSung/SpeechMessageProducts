/*
 * 檔案整體說明
 * 目的與定位：F9 postback 解析後的不可變審核候選，持有正式審核主鍵、一次性憑證、決定及可選原因索引；不是授權證明。
 * 主要功能與流程：parser 只接受固定語法；服務再次驗證憑證雜湊、權威租戶、有效 Actor 與即時 F8 權限，最後以 RowVersion 決定唯一勝者。
 * 使用邊界與維護：明文憑證只供當次處理，呼叫端不得記錄、快取或跨請求保留；ToString 固定遮罩，型別不擁有連線、Session 或背景工作。索引須再對照伺服器保存清單，不能直接當原因文字。
 */
namespace SpeechMessage.Approvals;

/// <summary>只有核准與退回兩種輸入；未知整數值由服務拒絕，不能直接映射到資料庫狀態。</summary>
public enum ApprovalDecision
{
    /// <summary>核准待審事件，仍須通過當次身分、憑證、授權與條件更新。</summary>
    Approve,
    /// <summary>退回待審事件；原因索引由保存於該事件的清單驗證。</summary>
    Reject
}

/// <summary>當次 postback 的候選值；憑證不構成身分，Actor 另由已驗來源解析。</summary>
/// <param name="ApprovalId">資料庫審核單的正式非空主鍵。</param>
/// <param name="Token">三十二位元組隨機憑證的小寫十六進位表示，只在當次流程存續。</param>
/// <param name="Decision">核准或退回，未知值拒絕。</param>
/// <param name="ReasonIndex">退回原因的零起算索引，不接收任意文字。</param>
public sealed record ApprovalDecisionInput(Guid ApprovalId, string Token, ApprovalDecision Decision, int? ReasonIndex)
{
    /// <summary>避免例外、字串插值或測試診斷意外輸出 bearer 憑證或審核身分。</summary>
    public override string ToString() => "ApprovalDecisionInput(***)";
}
