/*
檔案整體說明
目的與定位：G4-3 固定組織、教會與 Channel 的月額度持久埠與同源教會餘額的唯讀契約。
主要功能與流程：用 F5 第一批重試鍵預扣整案點數，依已確認的接受人數結算並原子退還其餘點數。
交易同時保存唯一門檻待送。G4-4 從同一帳本取單一教會及月份的有效額度、淨結算與仍保留點數。
使用邊界與維護：寫入只消費 F5 已驗授權純值，唯讀只由已核定的排程資料 owner 使用。埠不保留 LINE 收件人與憑證。
資料 owner 在預扣交易重驗有效教會及 Channel 配發。每次呼叫擁有獨立租約與期限，確認 SDK 返回才釋放。
正式帳本依核定月結及稽核政策留存。原子鍵、RowVersion、並行重播及通知 outbox 由資料層證明。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;

namespace SpeechMessageProducts.GoodShepherd.Core.Quota;

/// <summary>額度原子預扣回覆，供相同原事件再次查回並判斷是否允許送出。</summary>
public enum QuotaReservationStatus
{
    /// <summary>此事件的原預扣已確認，包含讀回先前保留或結算。</summary>
    Reserved,
    /// <summary>可用點數不足，依訊息分類及教會設定阻擋。</summary>
    Blocked,
    /// <summary>可用點數不足且有營運核准路線。回覆本身不發送或核准。</summary>
    ApprovalRequired,
    /// <summary>正式組織、教會或 Channel 配發已失效，零預扣。</summary>
    ScopeRejected,
    /// <summary>同鍵不同操作或內容，保留原帳本且拒絕新候選。</summary>
    Conflict
}

/// <summary>由 F5 第一批提出的整案預扣權威候選。無收件人原值，事件指紋只用於一致性比對。</summary>
/// <param name="OrganizationId">產品 Host 固定的正式組織，禁止由 caller 選擇。</param>
/// <param name="Product">已由 F5 核對的固定產品。</param>
/// <param name="ChurchId">當次權威教會正式主鍵。</param>
/// <param name="ChannelKey">F5 查證的正式數字 Channel。</param>
/// <param name="RetryKey">F5 第一批穩定重試鍵，作原案冪等關聯，並非資料庫主鍵。</param>
/// <param name="EventKey">以固定產品、正式教會與原伺服器事件導出的不含 Channel 指紋，用於辨識改派後的同一事件。</param>
/// <param name="OperationHash">F5 的完整有序名單、權威品牌、分類與不可變內容的摘要。</param>
/// <param name="Category">只允許會使用教會配額的營運或行銷推播。</param>
/// <param name="Units">整案唯一正式收件人數，每人一點，最多 5,000。</param>
public sealed record QuotaDebit(Guid OrganizationId, string Product, Guid ChurchId, string ChannelKey,
    Guid RetryKey, string EventKey, string OperationHash, MessageCategory Category, int Units)
{
    /// <summary>一般記錄只顯示型別，避免輸出租戶、Channel 或事件摘要。</summary>
    public override string ToString() => nameof(QuotaDebit);
}

/// <summary>持久預扣的純值讀回，使用資料庫 ID 與原月結週期作後續寫入的完整隔離。</summary>
/// <param name="Debit">儲存層實際核對的原預扣候選。</param>
/// <param name="Status">預扣、阻擋、需核准、範圍拒絕或衝突。</param>
/// <param name="EntryId">已預扣時必須為正式帳本列 ID，其他回覆須空值。</param>
/// <param name="Month">儲存層按原作業固定的教會月結週期 YYYYMM，預扣以外回覆須為零。</param>
public sealed record QuotaReservation(QuotaDebit Debit, QuotaReservationStatus Status, Guid EntryId, int Month)
{
    /// <summary>不讓一般記錄展開帳本和範圍。</summary>
    public override string ToString() => nameof(QuotaReservation);
}

/// <summary>確認已接受點數的結算與同一提交中退還的點數。</summary>
/// <param name="Reservation">原預扣讀回，包含正式主鍵及不可改寫的月結週期。</param>
/// <param name="Accepted">F5 已確認接受的唯一收件人數。</param>
/// <param name="Refunded">預扣減接受的精確差額；未知結果不可呼叫結算。</param>
public sealed record QuotaSettlement(QuotaReservation Reservation, int Accepted, int Refunded)
{
    /// <summary>只顯示型別，避免原帳本語意進入一般診斷。</summary>
    public override string ToString() => nameof(QuotaSettlement);
}

/// <summary>由伺服器已核定的同源擷取批次提供的單一教會月額度範圍，不接受 HTTP 或 Channel 範圍。</summary>
/// <param name="OrganizationId">產品 Host 固定的正式組織。</param>
/// <param name="Product">Host 已核定的固定產品。</param>
/// <param name="ChurchId">已核對屬於該部署的教會正式主鍵，也是營運聚合的來源列識別。</param>
/// <param name="Month">以共同截止點決定的台北月份 YYYYMM。</param>
/// <param name="DataBindingId">取得 G4-0 名額與 G4-3 帳本的正式現行資料端版本，由部署資料 owner 核定。</param>
/// <param name="CutoffUtc">由同源擷取批次選定的共同 UTC 截止點。所有會計事實須依此時刻讀回。</param>
public sealed record QuotaChurchBalanceQuery(Guid OrganizationId, string Product, Guid ChurchId, int Month,
    Guid DataBindingId, DateTimeOffset CutoffUtc)
{
    /// <summary>只顯示型別，避免診斷展開部署、正式教會及擷取識別。</summary>
    public override string ToString() => nameof(QuotaChurchBalanceQuery);
}

/// <summary>同一帳本、教會及月份的完整純值讀回，供服務計算可用點數。</summary>
/// <param name="Query">資料 owner 實際查證的完整查詢，禁止回填 caller 內容掩蓋其他來源。</param>
/// <param name="QuotaMonthId">同一教會、同月已讀回的月額度正式主鍵。</param>
/// <param name="EffectiveAllowance">截至同一點的有效核定額度，含權威的已確認額度調整。</param>
/// <param name="SettledUnits">該月已結算的淨接受點數，退還差額不列入，平台吸收及 Reply 不計入。</param>
/// <param name="ReservedUnits">該月尚未確定結算的已持久預扣，含已保留但發送結果待查證的點數。已結算的預扣不得重算。</param>
public sealed record QuotaChurchBalanceReading(QuotaChurchBalanceQuery Query, Guid QuotaMonthId,
    long EffectiveAllowance, long SettledUnits, long ReservedUnits)
{
    /// <summary>只顯示型別，避免診斷展開營運用量或帳本識別。</summary>
    public override string ToString() => nameof(QuotaChurchBalanceReading);
}

/// <summary>提供營運擷取批次的單一已驗餘額，不含 Channel 用量、原帳本列或連線。</summary>
/// <param name="Query">已核對的原教會、台北月份、資料端版本及截止點。</param>
/// <param name="QuotaMonthId">權威月額度正式主鍵，供當輪驗證來源。</param>
/// <param name="AvailableUnits">仍可使用的點數，明確已用完才可回零。</param>
public sealed record QuotaChurchBalance(QuotaChurchBalanceQuery Query, Guid QuotaMonthId, long AvailableUnits)
{
    /// <summary>只顯示型別，避免診斷展開營運用量或帳本識別。</summary>
    public override string ToString() => nameof(QuotaChurchBalance);
}

/// <summary>交付給 G4-4 排程資料 owner 的窄讀取介面，不授予預扣、結算或其他教會的權限。</summary>
public interface IQuotaChurchBalanceReader
{
    /// <summary>
    /// 只查伺服器已驗的單一教會與同源截止點。回 null 表示缺資料或權威未就緒，真正故障保留原例外。
    /// 由讀取埠確定釋放當次資源後才回純值，呼叫端須 await。禁止以 Channel 對帳總量代算。
    /// </summary>
    Task<QuotaChurchBalance?> ReadChurchBalanceAsync(QuotaChurchBalanceQuery query, CancellationToken ct);
}


/// <summary>額度資料 owner 在權威儲存中完成月額度、事件唯一性及通知待送。</summary>
public interface IQuotaLedger
{
    /// <summary>
    /// 原子驗正式範圍、取得原月結週期與完整剩餘額度，再按原重試鍵預扣。只建立唯一正式帳本列。
    /// 同鍵相同事實跨程序或跨月仍讀原列。同鍵換內容、分類、收件數與範圍均拒絕，不覆蓋。
    /// 須在同一交易以組織、產品、正式教會與 EventKey 保護原 Channel。改派後的新 F5 retry key 不能重新預扣。
    /// 已存在的預扣或已結算留存到核定期限。明確阻擋或需核准不產生預扣，依 QuotaLedgerService.Exhausted 判斷，禁止以本機鎖或重建鍵補償。
    /// </summary>
    Task<QuotaReservation> ReserveAsync(QuotaDebit debit, CancellationToken ct);

    /// <summary>
    /// 以完整原帳本及 RowVersion 原子結算與退還，與各門檻唯一通知待送一起提交。
    /// 通知按組織、產品、教會、月份與門檻唯一，即使 Channel 改派也不重複。
    /// 同案相同結算可安全讀回，接受數改變或待查證時拒絕覆寫。任何中斷保留已持久化的原事實。
    /// </summary>
    Task SettleAsync(QuotaSettlement settlement, CancellationToken ct);

    /// <summary>
    /// 從預扣、結算使用的同一正式帳本讀取單一教會月份。額度與各帳目在同一一致讀取界線確認，
    /// 並重驗組織、產品、教會、月份、資料端版本及 UTC 截止點。舊月份的重播使用原列月份，不得改當月餘額。
    /// 缺列、未就緒、資料截斷或無法判明該截止點的帳目時回 null。完整零值仍須有正式月列。
    /// 禁止全 Channel 查詢、LINE 用量後備、資料寫入與跨作業快取，唯讀租約由當次資料 owner 於返回前歸還。
    /// </summary>
    Task<QuotaChurchBalanceReading?> ReadChurchBalanceFactsAsync(QuotaChurchBalanceQuery query, CancellationToken ct);
}
