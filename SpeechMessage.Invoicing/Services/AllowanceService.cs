/*
檔案整體說明
目的與定位：在已驗證的同賣方發票上建立折讓意圖，交由 SQL 每張票的鎖序保護累計額及穩定單號。
主要功能與流程：核對伺服器產生的折讓工作 ID、非空買方同意三項、明細不得重複及金額精度，再以固定種類 2 交付儲存。驗證失敗時不建立可送意圖。
使用邊界與維護：呼叫端須由產品授權邊界取得賣方，折讓工作 ID 來自同一業務識別且重試不變。只保留當次不可變請求，SQL 由儲存端依交易生命週期釋放。只保存同意參照而非原件，測試使用合成資料與 LocalDB。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>產品已保存的同意證據索引；由賣方依規定保留同意原件。</summary>
/// <param name="AtUtc">買方實際同意的時間。</param>
/// <param name="Channel">核准的同意管道代碼。</param>
/// <param name="Reference">賣方系統內部的同意紀錄識別。</param>
public sealed record AllowanceConsent(DateTimeOffset AtUtc, string Channel, string Reference)
{
    /// <summary>避免記錄內部同意參照或買方身分。</summary>
    public override string ToString() => nameof(AllowanceConsent);
}

/// <summary>同一原明細上的部分折讓，原序號不因顯示內容相同而互換。</summary>
/// <param name="OriginalLineSeq">原發票穩定明細序號。</param>
/// <param name="Quantity">正數，精度最多七位。</param>
/// <param name="UnitPrice">非負的新臺幣單價，精度最多七位。</param>
/// <param name="Amount">折讓金額，為新臺幣整數元。</param>
/// <param name="TaxAmount">本筆折讓稅額，為非負整數元。</param>
public sealed record AllowancePortion(short OriginalLineSeq, decimal Quantity, decimal UnitPrice, decimal Amount, decimal TaxAmount);

/// <summary>可信折讓請求持有的純值；持久同意參照不從日誌回送。</summary>
/// <param name="AllowanceId">伺服器為同一退款業務事件給出的穩定識別。</param>
/// <param name="InvoiceId">原發票的同賣方持久識別。</param>
/// <param name="Consent">產品查驗的買方同意證據。</param>
/// <param name="Lines">每個合法原序號在同一張折讓單僅出現一次。</param>
public sealed record AllowanceRequest(Guid AllowanceId, Guid InvoiceId, AllowanceConsent? Consent,
    ImmutableArray<AllowancePortion> Lines)
{
    /// <summary>阻止一般記錄器輸出完整同意證據和明細。</summary>
    public override string ToString() => nameof(AllowanceRequest);
}

/// <summary>已持久化且經金額檢查的折讓意圖，只攜帶操作識別和單號。</summary>
/// <param name="AllowanceId">同一退款業務事件的穩定識別。</param>
/// <param name="Number">賣方系統依 MIG 長度產生的唯一單號。</param>
/// <param name="OperationId">已持久化的折讓原操作，重試時保持一致。</param>
public sealed record PreparedAllowance(Guid AllowanceId, string Number, Guid OperationId)
{
    /// <summary>G0401 與 G0501 固定使用賣方開立種類 2。</summary>
    public byte AllowanceType { get; } = 2;
}

/// <summary>保護折讓的借入服務，SQL 負責核對原票的狀態、金額、明細及持久重入。</summary>
/// <param name="store">賣方範圍內的 SQL 儲存入口。</param>
/// <param name="clock">同部署的時鐘，避免接受未發生的買方同意。</param>
public sealed class AllowanceService(SqlAllowanceStore store, TimeProvider clock)
{
    /// <summary>SQL decimal(20,0) 的上界，防止提供無法持久化的數字。</summary>
    private const decimal MaximumAmount = 99_999_999_999_999_999_999m;

    /// <summary>SQL decimal(20,7) 的上界，明細數量與單價皆受同一尺度限制。</summary>
    private const decimal MaximumScaledAmount = 9_999_999_999_999.9999999m;

    /// <summary>有可驗證同意、合法明細及原發票額度才會建立折讓；同一工作鍵重試沿用原單號。</summary>
    public Task<PreparedAllowance?> PrepareAsync(SellerScope scope, AllowanceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var consent = request.Consent;
        if (request.AllowanceId == Guid.Empty || request.InvoiceId == Guid.Empty ||
            !HasConsent(consent, now) || request.Lines.IsDefaultOrEmpty || request.Lines.Length > 9999)
        {
            return Task.FromResult<PreparedAllowance?>(null);
        }
        var sequences = new HashSet<short>();
        decimal total = 0, tax = 0;
        foreach (var line in request.Lines)
        {
            if (line is null || line.OriginalLineSeq is < 1 or > 9999 || !sequences.Add(line.OriginalLineSeq) ||
                line.Quantity <= 0 || !FitsScaledSql(line.Quantity) || !FitsScaledSql(line.UnitPrice) ||
                line.Amount <= 0 || !FitsYuan(line.Amount) || !FitsYuan(line.TaxAmount))
            {
                return Task.FromResult<PreparedAllowance?>(null);
            }

            total += line.Amount;
            tax += line.TaxAmount;
            if (total > MaximumAmount || tax > MaximumAmount)
            {
                return Task.FromResult<PreparedAllowance?>(null);
            }
        }
        return store.ReserveAsync(scope, request, consent!, total, tax, now, cancellationToken);
    }

    /// <summary>同意的時間、管道及引用均須存在且已經發生；不接受換行夾帶的參照內容。</summary>
    internal static bool HasConsent(AllowanceConsent? consent, DateTimeOffset now) =>
        consent is not null && consent.AtUtc > DateTimeOffset.MinValue && consent.AtUtc <= now &&
        ValidReference(consent.Channel, 40) && ValidReference(consent.Reference, 160);

    /// <summary>允許同一產品使用純文字穩定識別，資料庫欄位配額不能被截斷。</summary>
    private static bool ValidReference(string? value, int length) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);

    /// <summary>金額必須可精確表為新臺幣整數元。</summary>
    private static bool FitsYuan(decimal value) =>
        value is >= 0 and <= MaximumAmount && decimal.Truncate(value) == value;

    /// <summary>數量與單價的精度必須能寫入 SQL 而不四捨五入。</summary>
    private static bool FitsScaledSql(decimal value) =>
        value is >= 0 and <= MaximumScaledAmount && decimal.Round(value, 7) == value;
}
