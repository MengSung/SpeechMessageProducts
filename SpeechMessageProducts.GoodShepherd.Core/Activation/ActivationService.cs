/*
 * 檔案整體說明
 * 目的與定位：在啟用付款前取得同教會唯一意圖，並驗證供應商結果能否形成權威狀態。
 * 主要功能與流程：先以 CAS 將可提交的新意圖標為未知，唯一勝者才呼叫建立。獨立的查詢入口只讀既有意圖，未知才查原單。驗證簽章、訂單、金額及幣別後保存明確結果。查單與回呼共用原單結果寫入規則。遇版本競爭時讀回同一意圖，以已存終態為準。較新版本仍未知時，已驗終態可再做一次有版本條件的寫入，避免遺失已取得的證據。每次讀回均核對原條件，成功可接續同一啟用事件。
 * 使用邊界與維護：呼叫端提供伺服器核定的教會與定價，儲存固定產品及組織。未知狀態不得重送建立或分配新訂單。已由共用金流確認的回呼只能按原單更新已提交意圖，並交付資料層保存的成功意圖供啟用接續。該意圖限伺服器端使用。可持久保存的非機密欄位由金流轉接分離。C-039 的整數新台幣元及固定範圍須先驗證，方可寫入或查詢。
 * 資源與驗證：本服務沒有背景工作、快取或自有連線，完整等待兩個借用邊界。即使取消、逾時或異常中止，保留提交前的未知狀態。已核驗且指向 Host 固定來源的付款頁只交給首次請求，寫入前移除；若並行查單已更新資料列，仍須重驗同一原單尚未到達終態。主機測試驗證重送只查原單。
 */
using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Activation;

/// <summary>以資料庫意圖及同一商戶訂單協調付款，回覆未知時不得重送建立。</summary>
public sealed class ActivationService(IActivationIntentStore store, IActivationPaymentGateway gateway)
{
    /// <summary>C-039 限定啟用付款的固定幣別，各入口及原單讀回使用同一契約。</summary>
    public const string Currency = "TWD";

    /// <summary>只可保存 1 至 2,000,000 的整數新台幣元，驗證先於資料寫入和供應商呼叫。</summary>
    public static bool IsValidAmount(decimal amount) =>
        amount is >= 1m and <= 2_000_000m && decimal.Truncate(amount) == amount;

    /// <summary>沿既有入口初始化直接付款或查詢同教會原訂單。</summary>
    public Task<ActivationPaymentStatus> ProcessAsync(Guid tenantId, decimal amount, string currency, CancellationToken ct) =>
        ProcessAsync(tenantId, amount, currency, ActivationPaymentMethod.DirectPayment, ct);

    /// <summary>請求指定方式的付款。原單查詢沿用已保存的方式，改選方式不能觸發任何新的建立請求。</summary>
    public async Task<ActivationPaymentStatus> ProcessAsync(Guid tenantId, decimal amount, string currency,
        ActivationPaymentMethod method, CancellationToken ct) =>
        (await ProcessAndReadConfirmationAsync(tenantId, amount, currency, method, ct).ConfigureAwait(false)).Status;

    /// <summary>
    /// 請求付款或恢復原單。只有權威儲存已確認成功時才交付意圖快照，讓伺服器以同一主鍵接續啟用。
    /// 回傳的快照不得送入瀏覽器；失敗、取消、未知及寫入衝突不交付快照。
    /// 首次建立若有相符的銀行付款頁，僅在 Host 提供固定 HTTPS 來源時可交付當次頁面。
    /// </summary>
    public async Task<ActivationPaymentResolution> ProcessAndReadConfirmationAsync(
        Guid tenantId, decimal amount, string currency, ActivationPaymentMethod method, CancellationToken ct,
        Uri? checkoutOrigin = null)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || !IsValidAmount(amount) || currency != Currency || !IsValidMethod(method))
            throw new ArgumentException("Invalid activation payment scope.");
        ActivationIntent current = await store.GetOrCreateAsync(tenantId, amount, currency, method, ct).ConfigureAwait(false);
        EnsureValidIntent(current, tenantId);
        // 已保留的原單可能在另一組報價下建立。結果未明時按已保存的金額及付款方式查詢。
        if (current.Status == ActivationPaymentStatus.Unknown)
            return await QueryOriginalAsync(current, ct).ConfigureAwait(false);
        if (current.Method != method || current.Amount != amount || current.Status != ActivationPaymentStatus.Pending)
            return new(current.Status, current.Status == ActivationPaymentStatus.Succeeded ? current : null);

        ActivationIntent? reserved = await store.TryRecordAsync(current, ActivationPaymentStatus.Unknown, null, ct)
            .ConfigureAwait(false);
        if (reserved is null) return new(ActivationPaymentStatus.Unknown);
        VerifyReadback(current, reserved, ActivationPaymentStatus.Unknown);

        ActivationPaymentEvidence? evidence;
        try { evidence = await gateway.CreateAsync(reserved, ct).ConfigureAwait(false); }
        catch (Exception ex) when (IsUnconfirmedResponse(ex, ct)) { evidence = null; }
        ActivationPaymentStatus decision = Classify(reserved, evidence, authoritativeQuery: false);
        Uri? approvedCheckout = evidence is { Status: ActivationPaymentStatus.Pending, CheckoutUrl: { } checkout } &&
            Matches(reserved, evidence) && IsApprovedCheckout(checkout, checkoutOrigin) ? checkout : null;
        ActivationIntent? updated = await store.TryRecordAsync(reserved, decision, WithoutCheckout(evidence), ct)
            .ConfigureAwait(false);
        if (updated is null)
            return await ResolveConcurrentCreateAsync(reserved, approvedCheckout, ct).ConfigureAwait(false);
        VerifyReadback(reserved, updated, decision);
        if (decision != ActivationPaymentStatus.Unknown) return new(decision);
        if (approvedCheckout is not null) return new(decision, CheckoutUrl: approvedCheckout);
        return await QueryOriginalAsync(updated, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 建立回覆與查單競爭時，只讀回原訂單的較新版本。終態優先，若仍未知則首次請求可使用自己的已驗付款頁。
    /// 不保存付款網址，也不重送建立或覆寫另一筆操作的結果。
    /// </summary>
    private async Task<ActivationPaymentResolution> ResolveConcurrentCreateAsync(
        ActivationIntent reserved, Uri? approvedCheckout, CancellationToken ct)
    {
        var winner = await store.FindByOrderAsync(reserved.OrderNumber, ct).ConfigureAwait(false);
        if (winner is null) return new(ActivationPaymentStatus.Unknown);
        VerifyReadback(reserved, winner, winner.Status);
        if (winner.Version == reserved.Version) return new(ActivationPaymentStatus.Unknown);

        return winner.Status switch
        {
            ActivationPaymentStatus.Succeeded => new(winner.Status, winner),
            ActivationPaymentStatus.Cancelled or ActivationPaymentStatus.Failed => new(winner.Status),
            ActivationPaymentStatus.Unknown => new(winner.Status, CheckoutUrl: approvedCheckout),
            _ => new(ActivationPaymentStatus.Unknown)
        };
    }

    /// <summary>依權威教會查詢原單。缺少意圖時回空值，未提交或已確認的意圖只回讀，未知時才詢問銀行。</summary>
    public async Task<ActivationPaymentResolution?> CheckExistingAsync(Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty) throw new ArgumentException("A verified tenant identifier is required.", nameof(tenantId));
        var current = await store.FindByTenantAsync(tenantId, ct).ConfigureAwait(false);
        if (current is null) return null;
        EnsureValidIntent(current, tenantId);
        if (current.Status == ActivationPaymentStatus.Unknown)
            return await QueryOriginalAsync(current, ct).ConfigureAwait(false);
        return new ActivationPaymentResolution(current.Status,
            current.Status == ActivationPaymentStatus.Succeeded ? current : null);
    }

    /// <summary>核對既有意圖屬於當次教會，且可用原訂單、金額及方式安全查詢。</summary>
    private static void EnsureValidIntent(ActivationIntent current, Guid tenantId)
    {
        if (current.Id == Guid.Empty || current.TenantId != tenantId || !IsValidAmount(current.Amount) || current.Currency != Currency ||
            !IsValidMethod(current.Method) ||
            current.Status is not (ActivationPaymentStatus.Pending or ActivationPaymentStatus.Unknown or
                ActivationPaymentStatus.Succeeded or ActivationPaymentStatus.Failed or ActivationPaymentStatus.Cancelled) ||
            string.IsNullOrWhiteSpace(current.OrderNumber) || string.IsNullOrWhiteSpace(current.Version))
            throw new InvalidOperationException("Invalid authoritative activation intent.");
    }

    /// <summary>
    /// 接收共用金流驗簽並查單確認的成功回呼，只許相符的原意圖由未知轉成功。
    /// 首次確認、重送或同時寫入時均回傳已保存的成功意圖，讓啟用沿用原教會與付款方式。
    /// 證據或狀態不足時回傳 null，呼叫端不得據此配發名額或推進生命週期。
    /// 若 F10 已提供當次查找快照，付款寫入前再核對意圖主鍵、教會與付款方式。
    /// </summary>
    public async Task<ActivationIntent?> RecordConfirmedPaymentAsync(ActivationPaymentEvidence evidence, CancellationToken ct,
        ActivationIntent? lookedUpIntent = null)
    {
        ct.ThrowIfCancellationRequested();
        if (evidence is not { Authenticated: true, Status: ActivationPaymentStatus.Succeeded, Amount: { } amount, Currency: Currency } ||
            !IsValidAmount(amount) ||
            evidence.OrderNumber is not { Length: > 0 and <= 100 } orderNumber || string.IsNullOrWhiteSpace(orderNumber))
            return null;

        ActivationIntent? current = await store.FindByOrderAsync(orderNumber, ct).ConfigureAwait(false);
        if (current is null || current.Id == Guid.Empty || current.TenantId == Guid.Empty ||
            !IsValidAmount(current.Amount) || !IsValidMethod(current.Method) || string.IsNullOrWhiteSpace(current.Version) ||
            !Matches(current, evidence) ||
            (lookedUpIntent is not null && (current.Id != lookedUpIntent.Id ||
                current.TenantId != lookedUpIntent.TenantId || current.Method != lookedUpIntent.Method)))
            return null;
        if (current.Status == ActivationPaymentStatus.Succeeded) return current;
        if (current.Status != ActivationPaymentStatus.Unknown) return null;

        var resolution = await RecordOriginalOutcomeAsync(current, ActivationPaymentStatus.Succeeded, evidence, ct)
            .ConfigureAwait(false);
        return resolution.Confirmed;
    }

    /// <summary>向供應商查詢原單一次，分類經過驗證的結果，再交共用原單寫入規則處理。</summary>
    private async Task<ActivationPaymentResolution> QueryOriginalAsync(
        ActivationIntent current, CancellationToken ct)
    {
        ActivationPaymentEvidence? evidence;
        try { evidence = await gateway.QueryAsync(current, ct).ConfigureAwait(false); }
        catch (Exception ex) when (IsUnconfirmedResponse(ex, ct)) { evidence = null; }
        ActivationPaymentStatus decision = Classify(current, evidence, authoritativeQuery: true);
        // 即使查詢逾時，也保存查原單的時間；合成的暫態證據不得用於認定任何終態。
        evidence = (evidence ?? new ActivationPaymentEvidence(false, null, null, null,
            ActivationPaymentStatus.Unknown, false)) with { IsOriginalOrderQuery = true };
        return await RecordOriginalOutcomeAsync(current, decision, evidence, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 寫入經查單或成功回呼確認的原單結果。競爭時重驗完整付款意圖並保留已存終態。
    /// 較新版本仍未知時，只用當次已驗終態再做一次 CAS，沒有供應商重送。成功資料須經儲存讀回才能用於啟用。
    /// </summary>
    private async Task<ActivationPaymentResolution> RecordOriginalOutcomeAsync(ActivationIntent current,
        ActivationPaymentStatus decision, ActivationPaymentEvidence? evidence, CancellationToken ct)
    {
        var storedEvidence = WithoutCheckout(evidence);
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var updated = await store.TryRecordAsync(current, decision, storedEvidence, ct).ConfigureAwait(false);
            if (updated is not null)
            {
                VerifyReadback(current, updated, decision);
                return new(decision, decision == ActivationPaymentStatus.Succeeded ? updated : null);
            }

            var winner = await store.FindByOrderAsync(current.OrderNumber, ct).ConfigureAwait(false);
            if (winner is null) return new(ActivationPaymentStatus.Unknown);
            EnsureValidIntent(winner, current.TenantId);
            VerifyReadback(current, winner, winner.Status);
            if (winner.Status is ActivationPaymentStatus.Succeeded or ActivationPaymentStatus.Failed or ActivationPaymentStatus.Cancelled)
                return new(winner.Status, winner.Status == ActivationPaymentStatus.Succeeded ? winner : null);
            if (attempt != 0 || decision == ActivationPaymentStatus.Unknown ||
                winner.Status != ActivationPaymentStatus.Unknown || winner.Version == current.Version)
                return new(ActivationPaymentStatus.Unknown);

            current = winner;
        }
    }

    /// <summary>付款頁可能含銀行的一次性識別，任何付款證據寫入前都移除該網址。</summary>
    private static ActivationPaymentEvidence? WithoutCheckout(ActivationPaymentEvidence? evidence) =>
        evidence is { CheckoutUrl: not null } ? evidence with { CheckoutUrl = null } : evidence;

    /// <summary>只接受 Host 對應的單一 HTTPS DNS 來源。網址存在只表示首次建立可繼續付款，不視為入帳。</summary>
    private static bool IsApprovedCheckout(Uri checkout, Uri? origin) =>
        origin is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns } &&
        origin.PathAndQuery == "/" && origin.UserInfo.Length == 0 && origin.Fragment.Length == 0 &&
        checkout is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns } &&
        checkout.OriginalString.Length <= 2048 && checkout.IsWellFormedOriginalString() &&
        checkout.UserInfo.Length == 0 && checkout.Fragment.Length == 0 &&
        string.Equals(origin.IdnHost, checkout.IdnHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>拒絕異常讀回，防止查詢其他教會的訂單或將不相符的資料當作本案結果。狀態轉換須帶新版本。</summary>
    private static void VerifyReadback(ActivationIntent previous, ActivationIntent updated, ActivationPaymentStatus status)
    {
        if (updated.Id != previous.Id || updated.TenantId != previous.TenantId ||
            updated.OrderNumber != previous.OrderNumber || updated.Method != previous.Method ||
            updated.Amount != previous.Amount || updated.Currency != previous.Currency || updated.Status != status ||
            string.IsNullOrWhiteSpace(updated.Version) || (previous.Status != status && updated.Version == previous.Version))
            throw new InvalidOperationException("Invalid activation payment write confirmation.");
    }

    /// <summary>拒絕未定義方式，避免錯誤的儲存值落入預設金流路徑。</summary>
    private static bool IsValidMethod(ActivationPaymentMethod method) =>
        method is ActivationPaymentMethod.DirectPayment or ActivationPaymentMethod.TrialCardBinding;

    /// <summary>固定依核驗證據分類。成功另需明示幣別相符；已驗拒絕與取消只核對原單身分，不借用本地幣別。</summary>
    private static ActivationPaymentStatus Classify(ActivationIntent intent, ActivationPaymentEvidence? evidence, bool authoritativeQuery)
    {
        if (evidence is null || !MatchesOriginalOrder(intent, evidence))
            return ActivationPaymentStatus.Unknown;
        return evidence.Status switch
        {
            ActivationPaymentStatus.Failed when evidence.KnownRejection &&
                !string.IsNullOrWhiteSpace(evidence.ProviderStatus) && !string.IsNullOrWhiteSpace(evidence.ProviderCode) => ActivationPaymentStatus.Failed,
            ActivationPaymentStatus.Succeeded when authoritativeQuery &&
                string.Equals(evidence.Currency, intent.Currency, StringComparison.Ordinal) => ActivationPaymentStatus.Succeeded,
            ActivationPaymentStatus.Cancelled when authoritativeQuery => ActivationPaymentStatus.Cancelled,
            _ => ActivationPaymentStatus.Unknown
        };
    }

    /// <summary>付款建立、查詢與回呼使用同一份必要驗證條件，避免僅靠供應商狀態就確認付款。</summary>
    private static bool Matches(ActivationIntent intent, ActivationPaymentEvidence evidence) =>
        MatchesOriginalOrder(intent, evidence) && evidence.Currency == intent.Currency;

    /// <summary>核對已驗簽原單及金額關聯，不把訂單建立時的本地幣別當成供應商回覆。</summary>
    private static bool MatchesOriginalOrder(ActivationIntent intent, ActivationPaymentEvidence evidence) =>
        evidence.Authenticated && evidence.OrderNumber == intent.OrderNumber && evidence.Amount == intent.Amount;

    /// <summary>供應商回覆無法解析或傳輸未確認時保留未知，呼叫端取消及其他程式故障仍傳遞給呼叫端。</summary>
    private static bool IsUnconfirmedResponse(Exception exception, CancellationToken ct) =>
        exception is TimeoutException or HttpRequestException or IOException or JsonException ||
        exception is OperationCanceledException && !ct.IsCancellationRequested;
}
