/*
 * 檔案整體說明
 *
 * 目的與定位：宣告 G4-1 回呼、原單追查、入帳 CAS 及帳期排程共用的權威交易契約。
 * 主要功能與流程：呼叫者以伺服器驗證的教會、供應商與商店建立範圍；交易內讀回原單並暫存發票事件。
 * 排程可由已開帳的快照取得首次意圖，回呼與銀行查詢仍限已存在的付款單。
 * 使用邊界與維護：adapter 擁有連線、逾時、回復及排空；不得從 HTTP 欄位建立授權或保留憑證。事件提交後才續送。
 * 失敗與驗證：缺證據不入帳；未知提交查同索引。離線測試驗收不入帳與告警意圖。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>由伺服器繫結的同教會金流範圍，不保存連線或憑證。</summary>
/// <param name="TenantId">授權教會的 Account 主鍵。</param>
/// <param name="ProviderCode">組合根核定的供應商代碼。</param>
/// <param name="MerchantId">驗簽及商店關聯使用的商店識別，不能從不可信回呼反向選路。</param>
public readonly record struct BillingTenantScope(Guid TenantId, string ProviderCode, string MerchantId)
{
    /// <summary>空值及非固定識別格式不得進入資料層，形狀通過仍須確認授權。</summary>
    internal void Validate()
    {
        if (TenantId == Guid.Empty || !ValidIdentifier(ProviderCode) || !ValidIdentifier(MerchantId))
            throw new ArgumentException("A validated billing scope is required.");
    }

    /// <summary>只接受有界 ASCII 商店、訂單及供應商索引，避免控制字元及路由歧義。</summary>
    internal static bool ValidIdentifier(string? value)
    {
        if (value is null || value.Length is < 1 or > 128) return false;
        foreach (char c in value)
            if (c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
                return false;
        return true;
    }
}

/// <summary>由供應商 adapter 經過驗證及規格映射的結果。</summary>
public enum BillingProviderOutcome
{
    /// <summary>尚未證明已付款或明確拒絕。</summary>
    Unknown,

    /// <summary>已扣款並可依應收資料檢查入帳。</summary>
    Paid,

    /// <summary>規格列明的明確失敗狀態及拒絕碼，仍須驗證商店及原單關聯。</summary>
    KnownRejected
}

/// <summary>回呼觀察分類，關聯錯誤不能當作銀行拒絕。</summary>
public enum BillingPaymentStatus
{
    /// <summary>等待同一原始訂單的權威結果，禁止提示重付。</summary>
    Unknown,

    /// <summary>本原單已由核心交易記帳。</summary>
    Paid,

    /// <summary>供應商明確拒絕，重送前仍須以查詢確認同訂單。</summary>
    KnownRejected,

    /// <summary>可信付款的金額或幣別不符，須人工對帳。</summary>
    RejectedForMismatch,

    /// <summary>可信付款查不到原單，須人工追查。</summary>
    OrderMissing
}

/// <summary>驗證管線允許的結構化供應商欄位，禁止保存原始回應或任意錯誤物件。</summary>
/// <param name="OrderNo">已比對的原商戶訂單號。</param>
/// <param name="Outcome">經規格清單映射的結果。</param>
/// <param name="SignatureVerified">完成驗簽。</param>
/// <param name="CorrelationVerified">商店及原訂單已經比對。</param>
/// <param name="Amount">可信來源明確傳回的精確金額。</param>
/// <param name="Currency">可信來源明確給出的幣別，缺漏不得補值。</param>
/// <param name="ProviderStatus">安全結構化狀態原文。</param>
/// <param name="ProviderCode">安全結構化代碼原文。</param>
/// <param name="ProviderDescription">adapter 已排除憑證、卡號及個資的說明原文。</param>
public readonly record struct BillingProviderEvidence(string OrderNo, BillingProviderOutcome Outcome, bool SignatureVerified,
    bool CorrelationVerified, decimal? Amount, string? Currency, string? ProviderStatus, string? ProviderCode, string? ProviderDescription)
{
    /// <summary>只接受已驗、已關聯且具狀態及代碼的規格拒絕。文字不做推測。</summary>
    internal bool IsKnownRejection => SignatureVerified && CorrelationVerified && Outcome == BillingProviderOutcome.KnownRejected &&
        BillingTenantScope.ValidIdentifier(ProviderStatus) && BillingTenantScope.ValidIdentifier(ProviderCode);
}

/// <summary>權威原單、付款終態及已持久化的嘗試序數。</summary>
/// <param name="BillId">正式應收單唯一主鍵。</param>
/// <param name="Scope">固定教會、供應商及商店。</param>
/// <param name="OrderNo">同一業務意圖的原商戶訂單號。</param>
/// <param name="Due">明確幣別的精確應收。</param>
/// <param name="Version">付款與重試的共同 CAS 版本。</param>
/// <param name="Status">初始 Unknown，查清後才推進，付款成功不可降級。</param>
/// <param name="Attempts">包含原始一次及最多兩個重試的耐久意圖數。</param>
/// <param name="LastAttemptDay">上次建立意圖的 D5／D8／D11 時槽。舊資料第二次無法辨識 D8 或 D11 時用零，禁止重試。</param>
public readonly record struct BillingOrder(Guid BillId, BillingTenantScope Scope, string OrderNo, Money Due, long Version,
    BillingPaymentStatus Status = BillingPaymentStatus.Unknown, int Attempts = 0, int LastAttemptDay = 0)
{
    /// <summary>核對範圍、原單、必填幣別及終態。錯置資料不得寫入或發布。</summary>
    internal void Validate(BillingTenantScope scope, string orderNo)
    {
        if (BillId == Guid.Empty || Scope != scope || !string.Equals(OrderNo, orderNo, StringComparison.Ordinal) ||
            Version <= 0 || Due.Amount <= 0 || Attempts is < 0 or > 3 ||
            (Attempts == 0 ? LastAttemptDay != 0 : LastAttemptDay is not (5 or 8 or 11) && !(Attempts == 2 && LastAttemptDay == 0)) ||
            Status is < BillingPaymentStatus.Unknown or > BillingPaymentStatus.RejectedForMismatch)
            throw new InvalidOperationException("The billing authority returned an invalid original order.");
        _ = Due.Currency;
    }
}

/// <summary>待追查的安全診斷，由權威交易持久化，不保留 request 或供應商原始回應。</summary>
/// <param name="Id">同來源結果的診斷事件 ID。</param>
/// <param name="TenantId">核定教會主鍵。</param>
/// <param name="OrderNo">權威原訂單號。</param>
/// <param name="Status">此次回呼或查詢的觀測分類。</param>
/// <param name="StatusText">安全供應商狀態原文。</param>
/// <param name="Code">安全供應商狀態代碼原文。</param>
/// <param name="Description">adapter 過濾後的安全說明原文。</param>
public readonly record struct BillingIncident(Guid Id, Guid TenantId, string OrderNo, BillingPaymentStatus Status,
    string? StatusText, string? Code, string? Description);

/// <summary>固定產品、組織與商店的操作 owner；正式 adapter 未到時應拒絕執行。</summary>
public interface IBillingAuthority
{
    /// <summary>交易隔離教會與原單，執行後釋放資源；回呼、提交未知或故障不得留下部分發布。</summary>
    Task<T> ExecuteAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation, CancellationToken cancellationToken);
}

/// <summary>僅供原單清償與 D12 查證使用。實作仍須限制同一測試教會、商店，拒絕開帳或建立扣款。</summary>
public interface IBillingSettlementAuthority : IBillingAuthority
{
    /// <summary>在單次租約內核對既有原單與欠費狀態，正常或例外離開後均由資料端歸還租約。</summary>
    Task<T> ExecuteSettlementAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation,
        CancellationToken cancellationToken);
}

/// <summary>依服務端作業選擇交易入口。未提供清償能力的權威沿用原本的生命週期限制。</summary>
public static class BillingSettlement
{
    /// <summary>查詢及已驗簽回呼只清償原單。排程中只有 D12 可共用此權限。</summary>
    public static Task<T> ExecuteSettlementAsync<T>(this IBillingAuthority authority, BillingTenantScope scope,
        Func<IBillingTransaction, T> operation, CancellationToken cancellationToken, BillingTimelineStage? stage = null) =>
        (stage is null or BillingTimelineStage.Day12) && authority is IBillingSettlementAuthority settlement
            ? settlement.ExecuteSettlementAsync(scope, operation, cancellationToken)
            : authority.ExecuteAsync(scope, operation, cancellationToken);
}

/// <summary>
/// 只有排程持有已開帳的完整快照。付款嘗試尚不存在時，交易可依原帳期準備首次意圖，
/// 一般回呼與銀行查詢沿用原單介面，不能憑外部訂單號建立付款。
/// </summary>
public interface IBillingScheduledOrder
{
    /// <summary>逐欄核對本次教會的原帳期與時間軸，重播取得既存付款序號，資料衝突直接中止交易。</summary>
    BillingOrder FindScheduledOrder(BillingCycleSnapshot cycle);
}

/// <summary>提供單次權威帳務交易，只在當次同步回呼借用，禁止交給背景工作。</summary>
public interface IBillingTransaction
{
    /// <summary>本次已驗範圍，所有正式資料都必須屬於此範圍。</summary>
    BillingTenantScope Scope { get; }

    /// <summary>按固定教會及商店查可信的原始訂單，查無回空。</summary>
    BillingOrder? FindOrder(string orderNo);

    /// <summary>按正式原單版本原子更新，版本不符不得寫入。</summary>
    bool TryUpdateOrder(BillingOrder updated, long expectedVersion);

    /// <summary>按正式事件 ID 暫存發票 outbox，只有已入帳交易才能呼叫。</summary>
    void StagePaidEvent(BillingPaidEvent message);

    /// <summary>冪等保存安全診斷，並以同事件 ID 按需保存告警意圖。</summary>
    void RecordIncident(BillingIncident incident, bool alert);

    /// <summary>依唯一帳期 ID 查應收與完整快照。</summary>
    BillingCycleSnapshot? FindCycle(Guid cycleId);

    /// <summary>依教會帳期唯一鍵新增案單與唯一原商戶訂單。</summary>
    void CreateCycle(BillingCycleSnapshot cycle);

    /// <summary>讀同教會已核定的帳務收件快照；有效名單為一至三位。</summary>
    IReadOnlyList<BillingContact> ReadBillingContacts();

    /// <summary>原子標記首次成功的 D1 發行，同交易須保存所有通知與工作，重送回否。</summary>
    bool TryMarkTimelineOpened(Guid cycleId);

    /// <summary>以固定帳期、執行日與類別唯一鍵暫存 F4 工作；原鍵重送保留原工作。</summary>
    void StageJob(BillingJobIntent intent);

    /// <summary>持久化唯一的 REGULAR 操作意圖。傳輸中斷後只可查原單。</summary>
    void StageAttempt(BillingAttemptIntent intent);

    /// <summary>驗最新送出意圖已終止傳輸、不可再次送出，之後的同單查詢足以確認本次意圖。</summary>
    bool IsAttemptTransportClosed(Guid billId, int sequence);

    /// <summary>記錄已到期未清償帳期，與 D12 案單及欠費狀態一併提交。</summary>
    void MarkUnpaidPeriod(BillingMonth period, Guid billId);

    /// <summary>查本教會已到期欠款是否仍未清償，可限於特定一個帳期。</summary>
    bool HasUnpaidDelinquency(BillingMonth? period = null);

    /// <summary>讀同教會最新連續欠費及生命週期版本。</summary>
    BillingDelinquencyState ReadDelinquency();

    /// <summary>按同教會遞增版本保存欠費及生命週期投影。</summary>
    void SaveDelinquency(BillingDelinquencyState state);
}
