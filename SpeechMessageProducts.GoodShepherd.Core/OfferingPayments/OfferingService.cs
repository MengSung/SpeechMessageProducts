/*
 * 檔案整體說明
 *
 * 目的與定位：好牧人奉獻核心的原單、信用卡付款確認及人工代登入口。主機先驗證 F6／F3 身分，
 * 由 F10／供應商驗簽邊界提供已核對證據，本檔只透過奉獻權威儲存介面執行狀態轉移。
 * 主要流程：伺服器產生原單識別及固定商戶訂單號；權威以會友與前單唯一鍵建立或讀回。
 * 行外請求前先以版本取得唯一送出權並記為未知；之後只讀原單，明確已驗證的 TWD 證據
 * 才以單一 CAS 交易寫入收費單。人工代登由權威確認財務權限、會友歸屬及事件唯一鍵。
 * 使用邊界與維護：此服務只借用注入的權威，主機負責每次操作的連線與逾時並於操作後釋放；
 * 不保存使用者、教會、憑證、回呼原文、Session、Token 或背景工作。狀態讀回一律檢查本次
 * 教會／會友或已驗證付款範圍。寫入一經確認不以後到的取消覆蓋；取消時已占用的送出權
 * 仍留在原單，後續不得為了恢復現場重新發出建立付款。
 * 失敗與驗證：範圍或權威回傳資料矛盾即中止，證據缺失保持未知；核心合成重播測試保護
 * 同一 CAS 勝出、同一事件只入帳一次以及兩位會友各自的原單隔離。
 */
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

/// <summary>主機已透過 F6／F3 確認的奉獻操作者範圍。建立純值無法授予權限。</summary>
public sealed class OfferingActor
{
    /// <summary>以伺服器查得的正式教會及會友建立同一次操作的身分邊界。</summary>
    /// <param name="churchId">會友有有效身分的正式教會主鍵。</param>
    /// <param name="contactId">登入會友的正式 Contact 主鍵。</param>
    public OfferingActor(Guid churchId, Guid contactId)
    {
        if (churchId == Guid.Empty) throw new ArgumentException("The church identity is required.", nameof(churchId));
        if (contactId == Guid.Empty) throw new ArgumentException("The contact identity is required.", nameof(contactId));
        ChurchId = churchId;
        ContactId = contactId;
    }

    /// <summary>本次驗證的教會。不接受表單提供的路由值作為授權。</summary>
    public Guid ChurchId { get; }

    /// <summary>本次驗證的會友。財務代登時此值代表操作者。</summary>
    public Guid ContactId { get; }
}

/// <summary>該原單在產品權威的信用卡付款狀態。</summary>
public enum OfferingCardState
{
    /// <summary>原單已保存，尚無任何一次付款建立權發出。</summary>
    Prepared,
    /// <summary>付款建立權已發出，可能已有扣款；後續僅能查原單。</summary>
    Unknown,
    /// <summary>付款已確認且收費資料已於同一交易建立。</summary>
    Paid,
}

/// <summary>原單與商戶訂單號的不可變關聯；僅於授權範圍內交與主機使用。</summary>
/// <param name="DraftId">伺服器產生並持久化的原單主鍵。</param>
/// <param name="ChurchId">原單的正式教會主鍵。</param>
/// <param name="ContactId">原單擁有者的正式 Contact 主鍵。</param>
/// <param name="CategoryId">原單選用的同教會正式奉獻類別。</param>
/// <param name="Amount">原單以 TWD 為單位的固定金額。</param>
/// <param name="Note">有限長度的會友備註，不納入診斷訊息。</param>
/// <param name="MerchantProfile">伺服器設定選出的商店設定識別，不含金鑰。</param>
/// <param name="OrderNumber">與原單固定綁定的商戶訂單號，建立及查詢皆使用此值。</param>
/// <param name="State">已持久化的付款狀態，依 CAS 轉移。</param>
/// <param name="Version">資料庫列版本。只有未持久化的候選列可為空。</param>
/// <param name="PreviousSettledDraftId">同會友已支付的前筆原單，新奉獻明示使用；第一筆缺省。</param>
public sealed record OfferingCardOrder(Guid DraftId, Guid ChurchId, Guid ContactId, Guid CategoryId, decimal Amount,
    string? Note, string MerchantProfile, string OrderNumber, OfferingCardState State, string Version,
    Guid? PreviousSettledDraftId = null);

/// <summary>一次信用卡送出權的結果。未取得送出權時，主機只允許查詢既有交易。</summary>
/// <param name="Order">取得同次授權範圍內目前的權威原單。</param>
/// <param name="MayCreate">此執行個體是否持有當次唯一的付款建立權，不對外作為重付提示。</param>
public sealed record OfferingCardStart(OfferingCardOrder Order, bool MayCreate);

/// <summary>付款驗證邊界傳入的最小證據，供核心與存量原單關聯。不得由 HTTP 模型直接建構。</summary>
/// <param name="ChurchId">透過受信任商店設定解析的教會，不採回呼自行聲稱的識別。</param>
/// <param name="MerchantProfile">通過驗證的銀行商店設定識別。</param>
/// <param name="OrderNumber">由已驗簽供應商欄位或已驗證的同單查詢回傳的原商戶訂單號。</param>
/// <param name="Amount">供應商明確回傳、已轉成 TWD 單位的實付金額。</param>
/// <param name="ExplicitCurrency">供應商證據有明確幣別才填入；缺欄位或僅共用模型預設時為空。</param>
/// <param name="PaidAt">供應商證據支持的付款確認時間。</param>
/// <param name="IsVerifiedPaid">上游已完成驗簽、付款方法與結果驗證，且供應商確認已付款時為真。</param>
public sealed record OfferingPaidEvidence(Guid ChurchId, string MerchantProfile, string OrderNumber, decimal Amount,
    string? ExplicitCurrency, DateTimeOffset PaidAt, bool IsVerifiedPaid);

/// <summary>明確付款證據經核心比對及 CAS 之後的確認結果。</summary>
public enum OfferingConfirmation
{
    /// <summary>證據未確定、關聯不符或未取得已入帳讀回；保留原單等待權威確認。</summary>
    Unknown,
    /// <summary>確認已入帳，或同一已驗證訂單已在另一程序入帳。</summary>
    Paid,
}

/// <summary>人工代登的付款形式，均先建立待核銷收費單。</summary>
public enum OfferingMethod
{
    /// <summary>財務已收現金。</summary>
    Cash,
    /// <summary>教會帳戶的 ATM 轉入。</summary>
    Atm,
    /// <summary>教會帳戶的其他匯款。</summary>
    Transfer,
    /// <summary>實體支票。</summary>
    Cheque,
}

/// <summary>供權威做同教會會友查核與冪等代登的有限資料，不保留主機請求。</summary>
/// <param name="Actor">完成伺服器身分驗證的操作者；權威在寫入前另驗即時財務角色。</param>
/// <param name="DelegationId">同一真實代登事件的伺服器作業鍵；不可供作正式列 ID。</param>
/// <param name="DonorContactId">待權威核對同教會的正式奉獻會友主鍵。</param>
/// <param name="CategoryId">待權威核對適用該教會的正式奉獻類別。</param>
/// <param name="Amount">以 TWD 為單位的正金額。</param>
/// <param name="Note">可選的有限長度會計備註。</param>
/// <param name="Method">可代登且應進入待核銷狀態的付款形式。</param>
public sealed record OfferingCashEntry(OfferingActor Actor, Guid DelegationId, Guid DonorContactId, Guid CategoryId,
    decimal Amount, string? Note, OfferingMethod Method);

/// <summary>好牧人奉獻的權威儲存邊界；實作者擁有連線、參數化查詢、交易、逾時與確定清理。</summary>
/// <remarks>
/// 任何教會、會友、商店資料皆須完整分區。跨 IIS 程序的唯一性必須由持久化儲存提供。
/// 寫入應保留對應的原始位置或衝突以供人工釐清；錯誤不得用另一教會的資料或建立新的原單補足。
/// </remarks>
public interface IOfferingAuthorityStore
{
    /// <summary>以教會、會友與前單組成持久化唯一鍵，原子建立或讀回相同意圖。</summary>
    /// <remarks>
    /// 首筆以固定空前單鍵分區；新一筆只允許消費相同教會及會友的已支付前單。
    /// 建立須在同一操作核對有效會友、同教會有效奉獻類別及商店設定，不覆寫舊意圖的交易資料。
    /// 找到既有意圖時回完整權威列，包含目前狀態、列版本及原始輸入。
    /// </remarks>
    Task<OfferingCardOrder> PrepareCardAsync(OfferingCardOrder candidate, CancellationToken cancellationToken);

    /// <summary>在指定教會及會友範圍精確讀取原單；查無權限或資料時不跨範圍找尋。</summary>
    Task<OfferingCardOrder?> FindCardByDraftAsync(OfferingActor actor, Guid draftId, CancellationToken cancellationToken);

    /// <summary>於已驗證的教會、商店及訂單號讀回唯一原單；候選多筆必須拒絕。</summary>
    Task<OfferingCardOrder?> FindCardByOrderAsync(Guid churchId, string merchantProfile, string orderNumber,
        CancellationToken cancellationToken);

    /// <summary>以完整原單關聯及列版本 CAS 保存唯一送出權。成功回傳具有新版本的未知列。</summary>
    /// <remarks>若存儲結果不明，拋回原故障；除非明確成功，不得由呼叫端建立供應商訂單。</remarks>
    Task<OfferingCardOrder?> TryBeginCardAsync(OfferingCardOrder expected, CancellationToken cancellationToken);

    /// <summary>以完整原單關聯及列版本 CAS，在同一交易鎖定已付款狀態與唯一的正式收費列。</summary>
    /// <remarks>收費列的金額、會友、教會及類別取自原單。須有持久化唯一鍵，版本衝突只回 false。</remarks>
    Task<bool> TryConfirmCardAsync(OfferingCardOrder expected, DateTimeOffset paidAt, CancellationToken cancellationToken);

    /// <summary>在即時財務角色及教會會友／類別檢查後，以範圍內作業鍵原子代登或讀回。</summary>
    /// <remarks>同鍵不同內容拒絕；無財務權限回 null。成功回同教會正式待核銷收費列 ID，建立與代登軌跡同交易。</remarks>
    Task<Guid?> RecordCashAsync(OfferingCashEntry entry, CancellationToken cancellationToken);

    /// <summary>以本次操作者範圍確認 F8 即時權限；不得沿用其他請求或登入 epoch 的權限。</summary>
    Task<OfferingAccess> ReadAccessAsync(OfferingActor actor, CancellationToken cancellationToken);

    /// <summary>在該教會與有權操作的奉獻收費類型中查找正式列及版本，排除非奉獻或不可核銷的付款。</summary>
    Task<OfferingFeeForReconciliation?> FindFeeForReconciliationAsync(OfferingActor actor, Guid feeId,
        CancellationToken cancellationToken);

    /// <summary>即時檢查財務權限及完整列關聯，以原版本原子寫入核銷與一筆操作者稽核。</summary>
    /// <remarks>已核銷的精確重播回 AlreadyReconciled；待核銷版本衝突回 Conflict，不自動覆寫他人的操作。</remarks>
    Task<OfferingReconciliation> TryReconcileAsync(OfferingActor actor, OfferingFeeForReconciliation expected,
        DateTimeOffset reconciledAt, CancellationToken cancellationToken);

    /// <summary>讀取授權教會中、指定期間已核銷的奉獻收費快照，無權限或超出有界查詢則拒絕。</summary>
    /// <remarks>以正式收費單主鍵、金額及核銷時間投影，完整分頁後再回傳一次性唯讀候選，不返回 SDK 物件或延遲查詢。</remarks>
    Task<System.Collections.Generic.IReadOnlyList<OfferingReceiptRow>> ReadReconciledFeesAsync(OfferingActor actor,
        DateTimeOffset fromInclusiveUtc, DateTimeOffset beforeExclusiveUtc, CancellationToken cancellationToken);
}

/// <summary>同一奉獻意圖的資料不一致，或未達成開啟下一意圖的付款前置條件。</summary>
public sealed class OfferingIntentConflictException : InvalidOperationException
{
    /// <summary>以固定內容回報可預期的業務衝突；不攜帶原單、會友或教會細節。</summary>
    public OfferingIntentConflictException() : base("The offering intent conflicts with existing payment state.") { }
}

/// <summary>提供安全原單建立、只讀狀態、已驗證入帳及財務代登，不代管任何金流或資料庫連線。</summary>
public sealed class OfferingService
{
    private const string Currency = "TWD";
    private const decimal MaximumAmount = 999_999_999m;
    private const decimal MaximumCardAmount = int.MaxValue / 100m;
    private readonly IOfferingAuthorityStore _store;

    /// <summary>借用由主機管理的權威儲存介面。服務不釋放外借相依。</summary>
    public OfferingService(IOfferingAuthorityStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>建立或讀回該會友的原單，支付結果未確認前同作業不可取得新訂單。</summary>
    /// <param name="actor">伺服器已確認的會友與教會。</param>
    /// <param name="categoryId">選取的正式類別；權威確認同教會可用。</param>
    /// <param name="amount">原單以 TWD 主要單位表示的金額。</param>
    /// <param name="note">由捐款者提供的選填註記。</param>
    /// <param name="merchantProfile">經主機配對的商店設定識別，不接受前端提供。</param>
    /// <param name="cancellationToken">此操作的取消信號，不會刪除已持久化的原單。</param>
    /// <param name="previousSettledDraftId">明示選擇新一筆時的已支付前單；缺省會回讀首筆原單。</param>
    public async Task<OfferingCardOrder> PrepareCardAsync(OfferingActor actor, Guid categoryId, decimal amount,
        string? note, string merchantProfile, CancellationToken cancellationToken, Guid? previousSettledDraftId = null)
    {
        actor = actor ?? throw new ArgumentNullException(nameof(actor));
        ValidateEntry(categoryId, amount, note);
        if (amount > MaximumCardAmount)
            throw new ArgumentOutOfRangeException(nameof(amount), "The card amount exceeds the processor range.");
        if (!IsBoundedIdentifier(merchantProfile, 100))
            throw new ArgumentException("A valid merchant profile is required.", nameof(merchantProfile));
        if (previousSettledDraftId == Guid.Empty)
            throw new ArgumentException("The preceding draft identity is invalid.", nameof(previousSettledDraftId));

        cancellationToken.ThrowIfCancellationRequested();
        if (previousSettledDraftId is Guid previous)
        {
            var predecessor = await ReadCardAsync(actor, previous, cancellationToken).ConfigureAwait(false);
            if (predecessor?.State != OfferingCardState.Paid)
                throw new OfferingIntentConflictException();
        }

        // 這只是寫入候選；權威發現既有意圖時，只允許回傳原先持久化的原單及訂單號。
        var id = Guid.NewGuid();
        var candidate = new OfferingCardOrder(id, actor.ChurchId, actor.ContactId, categoryId, amount, note,
            merchantProfile, GetOrderNumber(id), OfferingCardState.Prepared, string.Empty, previousSettledDraftId);
        var saved = await _store.PrepareCardAsync(candidate, cancellationToken).ConfigureAwait(false);
        if (saved is null || saved.ChurchId != actor.ChurchId || saved.ContactId != actor.ContactId ||
            saved.PreviousSettledDraftId != previousSettledDraftId)
            throw new InvalidOperationException("The offering authority returned an unexpected intent scope.");
        ValidatePersistedCard(saved);
        if (saved.CategoryId != categoryId || saved.Amount != amount || saved.Note != note ||
            saved.MerchantProfile != merchantProfile)
            throw new OfferingIntentConflictException();
        return saved;
    }

    /// <summary>原子取得本筆原單的一次送出權；其他請求只有狀態及原號可供查詢。</summary>
    public async Task<OfferingCardStart?> BeginCardAsync(OfferingActor actor, Guid draftId,
        CancellationToken cancellationToken)
    {
        var order = await ReadCardAsync(actor, draftId, cancellationToken).ConfigureAwait(false);
        if (order is null) return null;
        if (order.State != OfferingCardState.Prepared) return new OfferingCardStart(order, false);

        var updated = await _store.TryBeginCardAsync(order, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            var latest = await ReadCardAsync(actor, draftId, cancellationToken).ConfigureAwait(false);
            return latest is null ? null : new OfferingCardStart(latest, false);
        }

        ValidatePersistedCard(updated);
        if (updated != (order with { State = OfferingCardState.Unknown, Version = updated.Version }) ||
            string.Equals(updated.Version, order.Version, StringComparison.Ordinal))
            throw new InvalidOperationException("The offering dispatch confirmation does not match the original draft.");

        return new OfferingCardStart(updated, true);
    }

    /// <summary>只讀取登入會友自己的原單狀態，無權限或查無時回空，不占用付款送出權。</summary>
    public async Task<OfferingCardOrder?> ReadCardAsync(OfferingActor actor, Guid draftId,
        CancellationToken cancellationToken)
    {
        actor = actor ?? throw new ArgumentNullException(nameof(actor));
        if (draftId == Guid.Empty) return null;

        var order = await _store.FindCardByDraftAsync(actor, draftId, cancellationToken).ConfigureAwait(false);
        if (order is null) return null;
        if (order.ChurchId != actor.ChurchId || order.ContactId != actor.ContactId || order.DraftId != draftId)
            throw new InvalidOperationException("The offering draft lookup returned an unexpected scope.");
        ValidatePersistedCard(order);
        return order;
    }

    /// <summary>只以明確由供應商支持的 TWD 已付證據入帳，重送及 CAS 衝突只核對同一原單。</summary>
    public async Task<OfferingConfirmation> ConfirmCardAsync(OfferingPaidEvidence evidence,
        CancellationToken cancellationToken)
    {
        evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        if (!evidence.IsVerifiedPaid || evidence.ExplicitCurrency != Currency || evidence.ChurchId == Guid.Empty ||
            !IsBoundedIdentifier(evidence.MerchantProfile, 100) || !IsBoundedIdentifier(evidence.OrderNumber, 100) ||
            evidence.Amount <= 0m || evidence.PaidAt == default)
            return OfferingConfirmation.Unknown;

        var order = await _store.FindCardByOrderAsync(evidence.ChurchId, evidence.MerchantProfile,
            evidence.OrderNumber, cancellationToken).ConfigureAwait(false);
        if (!MatchesPaidEvidence(order, evidence)) return OfferingConfirmation.Unknown;
        ValidatePersistedCard(order!);
        if (order!.State == OfferingCardState.Paid) return OfferingConfirmation.Paid;
        if (order.State != OfferingCardState.Unknown) return OfferingConfirmation.Unknown;

        if (await _store.TryConfirmCardAsync(order, evidence.PaidAt.ToUniversalTime(), cancellationToken)
            .ConfigureAwait(false))
            return OfferingConfirmation.Paid;

        var latest = await _store.FindCardByOrderAsync(evidence.ChurchId, evidence.MerchantProfile,
            evidence.OrderNumber, cancellationToken).ConfigureAwait(false);
        if (!MatchesPaidEvidence(latest, evidence)) return OfferingConfirmation.Unknown;
        ValidatePersistedCard(latest!);
        if (latest != (order with { State = latest!.State, Version = latest.Version }))
            throw new InvalidOperationException("The original offering identity changed after a payment conflict.");
        return latest.State == OfferingCardState.Paid ? OfferingConfirmation.Paid : OfferingConfirmation.Unknown;
    }

    /// <summary>將人工代登交給有即時權限判定、同一事件鍵與稽核交易保護的權威。</summary>
    public async Task<Guid?> RecordCashAsync(OfferingActor actor, Guid delegationId, Guid donorContactId,
        Guid categoryId, decimal amount, string? note, OfferingMethod method, CancellationToken cancellationToken)
    {
        actor = actor ?? throw new ArgumentNullException(nameof(actor));
        if (delegationId == Guid.Empty)
            throw new ArgumentException("A stable delegation identity is required.", nameof(delegationId));
        if (donorContactId == Guid.Empty)
            throw new ArgumentException("A donor contact identity is required.", nameof(donorContactId));
        if (method is not (OfferingMethod.Cash or OfferingMethod.Atm or OfferingMethod.Transfer or OfferingMethod.Cheque))
            throw new ArgumentOutOfRangeException(nameof(method));
        ValidateEntry(categoryId, amount, note);

        if (await _store.ReadAccessAsync(actor, cancellationToken).ConfigureAwait(false) != OfferingAccess.Finance)
            return null;
        var entry = new OfferingCashEntry(actor, delegationId, donorContactId, categoryId, amount, note, method);
        var feeId = await _store.RecordCashAsync(entry, cancellationToken).ConfigureAwait(false);
        if (feeId == Guid.Empty || feeId == delegationId)
            throw new InvalidOperationException("The offering delegation did not return a distinct authoritative fee identity.");
        return feeId;
    }

    /// <summary>以正式原單固定轉為商店接受的英數訂單號；避免在建立或重播時換號。</summary>
    private static string GetOrderNumber(Guid draftId) => "GS2O" + draftId.ToString("N");

    /// <summary>確認權威列具有持久化識別、可繼續使用的目前版本及伺服器產生的原號。</summary>
    private static void ValidatePersistedCard(OfferingCardOrder order)
    {
        if (order.DraftId == Guid.Empty || order.ContactId == Guid.Empty || order.ChurchId == Guid.Empty ||
            order.CategoryId == Guid.Empty || order.OrderNumber != GetOrderNumber(order.DraftId) ||
            !IsBoundedIdentifier(order.MerchantProfile, 100) || string.IsNullOrWhiteSpace(order.Version) ||
            order.Amount <= 0m || order.Amount > MaximumCardAmount || decimal.Round(order.Amount, 2) != order.Amount ||
            order.State is not (OfferingCardState.Prepared or OfferingCardState.Unknown or OfferingCardState.Paid))
            throw new InvalidOperationException("The offering authority returned an invalid persisted order.");
    }

    /// <summary>比較付款證據與本次查到的唯一原單；未通過的候選不得進入寫入。</summary>
    private static bool MatchesPaidEvidence(OfferingCardOrder? order, OfferingPaidEvidence evidence) =>
        order is not null && order.ChurchId == evidence.ChurchId && order.MerchantProfile == evidence.MerchantProfile &&
        order.OrderNumber == evidence.OrderNumber && order.Amount == evidence.Amount;

    /// <summary>在任何權威寫入前確認類別、TWD 金額與註記的支援範圍。</summary>
    private static void ValidateEntry(Guid categoryId, decimal amount, string? note)
    {
        if (categoryId == Guid.Empty) throw new ArgumentException("An offering category is required.", nameof(categoryId));
        if (amount <= 0m || amount > MaximumAmount || decimal.Round(amount, 2) != amount)
            throw new ArgumentOutOfRangeException(nameof(amount));
        if (note is { Length: > 500 } || note?.Any(character => char.IsControl(character)) == true)
            throw new ArgumentException("The offering note contains unsupported data.", nameof(note));
    }

    /// <summary>避免空白或控制字元污染商店及訂單查詢鍵；不接受或保存任何金鑰。</summary>
    private static bool IsBoundedIdentifier(string? value, int length) =>
        !string.IsNullOrWhiteSpace(value) && value!.Length <= length && !value.Any(char.IsControl);
}
