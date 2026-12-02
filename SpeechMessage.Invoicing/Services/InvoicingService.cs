/*
檔案整體說明
目的與定位：把可信主機提供的買賣方業務意圖轉成共通電子發票的持久意圖或外部發票登錄。
主要功能與流程：每次先從主機取已驗證呼叫端，向解析器取得並交叉核對同一賣方範圍，按賣方模式驗證請求，建立不可變候選，再委由 SQL 交易儲存或讀回既有資料。通道編號隨首次成功提交的意圖保存。
使用邊界與維護：呼叫端參數不授予賣方、環境或通道權限；本服務不保留呼叫端資料、SQL 連線、交易、取消註冊或憑證。資料庫是跨主機唯一仲裁者，取消或逾時後同一業務來源應傳原鍵重試。錯誤不含來源鍵、買方值或其他賣方是否存在。以 LocalDB 並行開立、租戶隔離和外部登錄回歸測試驗證。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Validation;

namespace SpeechMessage.Invoicing.Services;

/// <summary>
/// 把已驗證主機的業務意圖交給同賣方交易儲存。依賴皆為借用，發票及呼叫端快照只在本次作業持有。
/// </summary>
/// <param name="callerScope">主機提供的已驗證呼叫端邊界。</param>
/// <param name="sellers">依可信邊界解析單一賣方，每次呼叫重新讀取設定。</param>
/// <param name="store">跨主機仲裁相同來源，負責交易與資源釋放的核心儲存。</param>
/// <param name="timeProvider">主機擁有的 UTC 時間來源。</param>
public sealed class InvoicingService(
    IInvoicingCallerScope callerScope,
    ISellerResolver sellers,
    IInvoiceStore store,
    TimeProvider timeProvider) : IInvoicingService
{
    /// <summary>
    /// Managed 模式驗證後提交發票、明細、開立操作和工作；已存在的同來源以資料庫原結果為準。
    /// 停用模式直接回傳，不讀寫發票資料；外部模式須由授權路徑提交已取得票號。
    /// </summary>
    /// <param name="request">由產品後端建立的業務來源與當次資料，無賣方授權效果。</param>
    /// <param name="cancellationToken">取消當次作業；若提交狀態不確定，使用相同來源重試。</param>
    /// <returns>原意圖的穩定 ID、通道訂單及目前樁態，或不開票。</returns>
    public async Task<IssueResult> RequestIssueAsync(IssueRequest request, CancellationToken cancellationToken = default)
    {
        var seller = await ResolveSellerAsync(cancellationToken).ConfigureAwait(false);
        if (seller.Mode == IssueMode.Disabled)
        {
            return new IssueResult(null, null, InvoiceState.NotApplicable);
        }

        if (seller.Mode != IssueMode.Managed)
        {
            throw new InvalidOperationException("This seller requires an external invoice registration.");
        }

        IssueRequestValidator.Validate(request);
        var invoice = CreateInvoice(seller.Scope, request, InvoiceState.Ready);
        var operationId = Guid.NewGuid();
        var candidate = new IssueIntent(invoice, operationId, operationId.ToString("N"), seller.CredentialEpoch);
        var result = await store.InsertIssueOrReadAsync(seller.Scope, candidate, cancellationToken).ConfigureAwait(false);
        return CreateResult(result);
    }

    /// <summary>
    /// 付款商或人工登錄模式記錄已有的發票號碼與時間；不新增開立操作或對外工作。
    /// </summary>
    /// <param name="registration">主機已授權的外部發票資料，票號仍必須符合儲存契約。</param>
    /// <param name="cancellationToken">取消當次作業。原來源與號碼不因取消而改變。</param>
    /// <returns>提交或讀回的同賣方外部發票最小快照。</returns>
    public async Task<IssueResult> RegisterExternalInvoiceAsync(ExternalInvoiceRegistration registration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        var seller = await ResolveSellerAsync(cancellationToken).ConfigureAwait(false);
        if (seller.Mode is not (IssueMode.PaymentProvider or IssueMode.External))
        {
            throw new InvalidOperationException("This seller does not accept external invoice registrations.");
        }

        IssueRequestValidator.Validate(registration.Request);
        var number = registration.InvoiceNumber;
        if (number is not { Length: 10 } || !char.IsAsciiLetterUpper(number[0]) ||
            !char.IsAsciiLetterUpper(number[1]) || number.AsSpan(2).IndexOfAnyExceptInRange('0', '9') >= 0 ||
            registration.IssuedAtUtc == default)
        {
            throw new InvalidIssueRequestException("ExternalInvoice");
        }

        var candidate = CreateInvoice(seller.Scope, registration.Request, InvoiceState.Issued) with
        {
            InvoiceNumber = number,
            IssuedAtUtc = registration.IssuedAtUtc.ToUniversalTime()
        };
        var result = await store.RegisterExternalAsync(seller.Scope, candidate, cancellationToken).ConfigureAwait(false);
        return CreateResult(result);
    }

    /// <summary>從可信主機及同一賣方解析器取得授權，任何缺項或互相矛盾均在 SQL 之前拒絕。</summary>
    private async Task<SellerProfile> ResolveSellerAsync(CancellationToken cancellationToken)
    {
        var caller = await callerScope.GetVerifiedCallerAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");

        var seller = await sellers.ResolveAsync(caller, cancellationToken).ConfigureAwait(false);
        if (seller is null || seller.Scope.SellerId == Guid.Empty || seller.Scope.Product != caller.Product ||
            seller.Scope.Kind != caller.Kind || seller.Scope.TenantId != caller.TenantId ||
            (caller.Kind == SellerKind.Platform && caller.TenantId is not null) ||
            (caller.Kind == SellerKind.Tenant && (caller.TenantId is null || caller.TenantId == Guid.Empty)))
        {
            throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");
        }

        return seller;
    }

    /// <summary>候選在當次呼叫唯一持有，未成功提交的欄位不可回傳給產品。</summary>
    private InvoiceSnapshot CreateInvoice(SellerScope scope, IssueRequest request, InvoiceState state)
    {
        var invoiceId = Guid.NewGuid();
        return new InvoiceSnapshot(invoiceId, scope, ChannelOrderNoGenerator.Create(scope.Product, invoiceId),
            state, request, timeProvider.GetUtcNow());
    }

    /// <summary>僅發布意圖識別與狀態；買方明細仍在授權核心內。</summary>
    private static IssueResult CreateResult(InvoiceSnapshot invoice) =>
        new(invoice.InvoiceId, invoice.ChannelOrderNo, invoice.State);
}
