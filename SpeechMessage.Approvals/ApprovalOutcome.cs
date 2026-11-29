/*
 * 檔案整體說明
 * 目的與定位：F9 決定結果的封閉純值模型，區分唯一勝者、先前決定、過期、無權及無效，避免用例外或敏感字串表示預期拒絕。
 * 主要功能與流程：只有通過 token、權威租戶與即時 F8 的請求才可取得 AlreadyDecided 的決定者名稱及 UTC 時間；其餘種類不附帶既有記錄內容。
 * 使用邊界與維護：不持有 SDK Entity、連線、Actor 或 Session，結果只在當次請求顯示；ToString 不輸出姓名。此型別不提供授權，也不得作跨請求快取，實作者負責在全部 I/O 及清理成功後發布完整結果。
 */
namespace SpeechMessage.Approvals;

/// <summary>封閉結果種類；資料庫或資源故障須真正拋出，不能冒充 Invalid。</summary>
public enum ApprovalOutcomeKind
{
    /// <summary>目前呼叫的 RowVersion 條件更新是唯一成功勝者。</summary>
    Applied,
    /// <summary>已由另一個有效決定完成，允許顯示其權威名稱及時間。</summary>
    AlreadyDecided,
    /// <summary>有效憑證所指審核已過期，不能再套用決定。</summary>
    Expired,
    /// <summary>主體或即時權限不符，不能輸出原記錄內容。</summary>
    Forbidden,
    /// <summary>格式、憑證或審核識別無效，不能輸出原記錄內容。</summary>
    Invalid
}

/// <summary>當次不可變結果；ByName 及 At 只在已驗證且授權的 AlreadyDecided 有值。</summary>
/// <param name="Kind">封閉結果種類。</param>
/// <param name="ByName">權威 Contact 當次讀取的顯示名稱，不能取代正式 ID。</param>
/// <param name="At">既有決定的 UTC 時間。</param>
public sealed record ApprovalOutcome(ApprovalOutcomeKind Kind, string? ByName = null, DateTimeOffset? At = null)
{
    /// <summary>一般字串只顯示種類，不洩漏其他使用者的姓名或時間。</summary>
    public override string ToString() => $"ApprovalOutcome({Kind})";
}
