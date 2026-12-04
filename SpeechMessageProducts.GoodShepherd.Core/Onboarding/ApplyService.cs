/*
 * 檔案整體說明
 *
 * 目的與定位：實作 G1-1 申請送件的純 Core orchestration，供 Web endpoint 將已驗證 LIFF
 * ID Token sub 與表單值交付。此服務不驗 token、不讀取 client identity 欄位、不持有 HttpContext，
 * D365 讀寫由注入的 ITenantApplicationStore adapter 負責。
 *
 * 主要流程：Web 先透過 IssueCorrelationId 取得 server-issued correlation，並在同一次表單重送時
 * 沿用它。ApplyAsync 先驗證 cancellation、LIFF sub、必填欄位與 consent，再以同產品 correlation
 * 查冪等列及 open guard 查重，最後建立 operation-local immutable 候選並呼叫 store 原子新增。
 * store alternate-key 衝突結果會轉成 own-correlation retry、無內容的身分衝突，或僅含案件末四碼
 * 的既有 open 案件結果。
 *
 * 隔離與生命週期：服務本身無可變欄位，依賴只保存於 DI 組合中且必須是 thread-safe 的唯讀設定／
 * 時鐘／產生器及 store。每次呼叫的個資候選只存在操作範圍，所有 store 呼叫都帶 caller token；
 * Create 已明確成功時回傳冪等結果，不以事後取消隱藏已提交資料。跨程序唯一性完全由資料庫
 * `(product,correlation)` 與 `(product,openGuard)` alternate keys 保證，服務不以 process lock 代替。
 * 只有申請欄位、同意或 correlation 不合契約時才丟 ApplicationValidationException；資料層及產生器故障維持原始例外分類。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>提供單次送件所需的 UTC 時鐘純值。</summary>
public interface IOnboardingClock
{
    /// <summary>取得明確為 UTC 的目前時間。</summary>
    DateTime UtcNow { get; }
}

/// <summary>產生由伺服器管理的 application correlation；不可保存 request 或使用者狀態。</summary>
public interface ICorrelationIdGenerator
{
    /// <summary>建立新的非空 correlation id。</summary>
    Guid Create();
}

/// <summary>產生伺服器端正式案件編號。</summary>
public interface ICaseNumberGenerator
{
    /// <summary>以 UTC 送件時間產生 4 至 32 字元的案件編號。</summary>
    string Create(DateTime utcNow);
}

/// <summary>送件流程的有限結果，不攜帶 TenantApplication 或其他申請人欄位。</summary>
public enum ApplyOutcome
{
    /// <summary>本次原子新增成功。</summary>
    Created,
    /// <summary>同一 correlation 已由同一申請人送件，本次回傳原案件編號。</summary>
    AlreadySubmitted,
    /// <summary>同一 correlation 屬於其他申請人，回應不含案件資訊。</summary>
    CorrelationConflict,
    /// <summary>已有同產品識別碼的未結案申請，僅回傳案件末四碼。</summary>
    ExistingOpenApplication,
    /// <summary>指定 correlation 尚無本申請人的送件。</summary>
    NoExistingApplication
}

/// <summary>對 Web 安全投影的不可變送件結果。</summary>
public sealed class ApplyResult
{
    private ApplyResult(ApplyOutcome outcome, Guid correlationId, string? caseNumber, string? maskedCaseSuffix)
    {
        Outcome = outcome;
        CorrelationId = correlationId;
        CaseNumber = caseNumber;
        MaskedCaseSuffix = maskedCaseSuffix;
    }

    /// <summary>本次送件的有限結果分類。</summary>
    public ApplyOutcome Outcome { get; }

    /// <summary>呼叫端可保留供同一次表單重送使用的 server-issued correlation。</summary>
    public Guid CorrelationId { get; }

    /// <summary>只在建立或同一申請人的冪等重送時提供本申請案件號。</summary>
    public string? CaseNumber { get; }

    /// <summary>重複 open application 時提供的既有案件末四碼；不包含其他申請資料。</summary>
    public string? MaskedCaseSuffix { get; }

    /// <summary>建立本申請成功的安全結果。</summary>
    internal static ApplyResult Created(Guid correlationId, string caseNumber) =>
        new(ApplyOutcome.Created, correlationId, caseNumber, null);

    /// <summary>同一申請人重送原 correlation 的安全結果。</summary>
    internal static ApplyResult AlreadySubmitted(Guid correlationId, string caseNumber) =>
        new(ApplyOutcome.AlreadySubmitted, correlationId, caseNumber, null);

    /// <summary>correlation 已由其他申請人持有時不附帶案件或申請資料。</summary>
    internal static ApplyResult CorrelationConflict(Guid correlationId) =>
        new(ApplyOutcome.CorrelationConflict, correlationId, null, null);

    /// <summary>已有 open application 時只附案件末四碼。</summary>
    internal static ApplyResult ExistingOpenApplication(Guid correlationId, string suffix) =>
        new(ApplyOutcome.ExistingOpenApplication, correlationId, null, suffix);

    /// <summary>本人尚無此 correlation 送件，或該值屬其他申請人時的隱私安全空結果。</summary>
    internal static ApplyResult NoExistingApplication(Guid correlationId) =>
        new(ApplyOutcome.NoExistingApplication, correlationId, null, null);
}

/// <summary>申請欄位、同意或 correlation 不符合送件契約時的可預期驗證例外。</summary>
public sealed class ApplicationValidationException : ArgumentException
{
    /// <summary>建立不含輸入原文或個資的安全驗證訊息。</summary>
    /// <param name="message">固定且不包含申請欄位內容的驗證訊息。</param>
    /// <param name="paramName">可選的欄位名稱，不得包含欄位值。</param>
    public ApplicationValidationException(string message, string? paramName = null)
        : base(message, paramName) { }
}

/// <summary>G1-1 無狀態送件服務；資料列唯一性由 store 的資料庫 alternate key 保證。</summary>
public sealed class ApplyService
{
    private readonly ITenantApplicationStore store;
    private readonly IOnboardingClock clock;
    private readonly ICorrelationIdGenerator correlationIdGenerator;
    private readonly ICaseNumberGenerator caseNumberGenerator;
    private readonly string product;
    private readonly string consentVersion;

    /// <summary>建立一次可重用的無狀態服務，依賴不得捕捉或保留任何 request identity。</summary>
    /// <param name="store">以資料庫 alternate key 原子新增並讀取 detached 申請列的 adapter。</param>
    /// <param name="clock">提供 UTC 時間的服務端時鐘。</param>
    /// <param name="correlationIdGenerator">簽發同一次表單重送沿用的 server correlation。</param>
    /// <param name="caseNumberGenerator">依 UTC 時間產生正式案件編號的服務。</param>
    /// <param name="product">此服務固定負責的產品範圍。</param>
    /// <param name="consentVersion">伺服器目前提供的個資告知版本。</param>
    public ApplyService(ITenantApplicationStore store, IOnboardingClock clock,
        ICorrelationIdGenerator correlationIdGenerator, ICaseNumberGenerator caseNumberGenerator,
        string product, string consentVersion)
    {
#if NETFRAMEWORK
        if (store is null) throw new ArgumentNullException(nameof(store));
        if (clock is null) throw new ArgumentNullException(nameof(clock));
        if (correlationIdGenerator is null) throw new ArgumentNullException(nameof(correlationIdGenerator));
        if (caseNumberGenerator is null) throw new ArgumentNullException(nameof(caseNumberGenerator));
        if (product is null) throw new ArgumentNullException(nameof(product));
        if (consentVersion is null) throw new ArgumentNullException(nameof(consentVersion));
#else
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(correlationIdGenerator);
        ArgumentNullException.ThrowIfNull(caseNumberGenerator);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(consentVersion);
#endif
        if (string.IsNullOrWhiteSpace(product) || product.Length > 32)
            throw new ArgumentException("Product is invalid.", nameof(product));
        if (string.IsNullOrWhiteSpace(consentVersion) || consentVersion.Length > 16)
            throw new ArgumentException("Consent version is invalid.", nameof(consentVersion));

        this.store = store;
        this.clock = clock;
        this.correlationIdGenerator = correlationIdGenerator;
        this.caseNumberGenerator = caseNumberGenerator;
        this.product = product;
        this.consentVersion = consentVersion;
    }

    /// <summary>簽發給新表單使用的 correlation；同一次送件重試必須持續沿用此值。</summary>
    public Guid IssueCorrelationId()
    {
        var correlationId = correlationIdGenerator.Create();
        return correlationId == Guid.Empty
            ? throw new InvalidOperationException("Correlation identifier generation failed.")
            : correlationId;
    }

    /// <summary>
    /// 依已驗證 sub 與 server-issued correlation 查詢本人送件。不同申請人或不存在都回相同空結果，
    /// 供 existing endpoint 避免 correlation 枚舉；不接受稅號查詢，也不回傳完整案件模型。
    /// </summary>
    /// <param name="verifiedApplicantLineUserId">Web 驗證 ID Token 後取得的 sub。</param>
    /// <param name="correlationId">目前表單使用的 server-issued correlation。</param>
    /// <param name="cancellationToken">單次 endpoint 操作取消權杖。</param>
    /// <returns>本人案件摘要或不區分不存在／他人持有的空結果。</returns>
    public async Task<ApplyResult> FindExistingAsync(string verifiedApplicantLineUserId,
        Guid correlationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (verifiedApplicantLineUserId is null) throw new ArgumentNullException(nameof(verifiedApplicantLineUserId));
#else
        ArgumentNullException.ThrowIfNull(verifiedApplicantLineUserId);
#endif
        if (string.IsNullOrWhiteSpace(verifiedApplicantLineUserId) || verifiedApplicantLineUserId.Length > 64)
            throw new ArgumentException("Verified applicant identity is invalid.", nameof(verifiedApplicantLineUserId));
        if (correlationId == Guid.Empty)
            throw new ArgumentException("Correlation identifier is invalid.", nameof(correlationId));

        var application = await store.FindByCorrelationIdAsync(product, correlationId,
            cancellationToken).ConfigureAwait(false);
        if (application is null) return ApplyResult.NoExistingApplication(correlationId);
        if (application.Product != product || application.CorrelationId != correlationId)
            throw new InvalidOperationException("Application store returned an invalid correlation row.");
        return string.Equals(application.ApplicantLineUserId, verifiedApplicantLineUserId, StringComparison.Ordinal)
            ? ApplyResult.AlreadySubmitted(correlationId, application.CaseNumber)
            : ApplyResult.NoExistingApplication(correlationId);
    }

    /// <summary>
    /// 以呼叫端已完成 LIFF ID Token 驗證的 sub 送件。方法不接受或讀取表單內的申請人 ID，
    /// consent 版本與時間由伺服器設定和 UTC 時鐘建立；資料庫唯一鍵衝突會轉成隱私安全結果。
    /// </summary>
    /// <param name="verifiedApplicantLineUserId">Web 驗證 ID Token 後傳入的 sub，不可來自 body/query。</param>
    /// <param name="correlationId">本服務簽發且同一次填表重送沿用的 correlation id。</param>
    /// <param name="submission">已脫離 request graph 的不可變申請表單純值。</param>
    /// <param name="cancellationToken">本次 Web 操作取消權杖，沿途傳入所有 store 呼叫。</param>
    /// <returns>不包含完整既有申請欄位的有限送件結果。</returns>
    public async Task<ApplyResult> ApplyAsync(string verifiedApplicantLineUserId, Guid correlationId,
        ApplicationSubmission submission, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (verifiedApplicantLineUserId is null) throw new ArgumentNullException(nameof(verifiedApplicantLineUserId));
        if (submission is null) throw new ArgumentNullException(nameof(submission));
#else
        ArgumentNullException.ThrowIfNull(verifiedApplicantLineUserId);
        ArgumentNullException.ThrowIfNull(submission);
#endif
        if (correlationId == Guid.Empty)
            throw new ApplicationValidationException("Correlation identifier is invalid.", nameof(correlationId));
        ValidateSubmission(verifiedApplicantLineUserId, submission);

        // Consent rejection occurs before any lookup so a missing checkbox cannot disclose case existence.
        if (!submission.ConsentAccepted)
            throw new ApplicationValidationException("Personal information consent is required.", nameof(submission));

        var existingByCorrelation = await store.FindByCorrelationIdAsync(product, correlationId,
            cancellationToken).ConfigureAwait(false);
        if (existingByCorrelation is not null)
            return CorrelationResult(existingByCorrelation, verifiedApplicantLineUserId, correlationId);

        var guard = OpenGuard.ForOpenApplication(NormalizeOptional(submission.TaxId),
            NormalizeOptional(submission.RegistrationNumber));
        var existingOpen = await store.FindOpenByGuardAsync(product, guard, cancellationToken).ConfigureAwait(false);
        if (existingOpen is not null)
            return OpenGuardResult(existingOpen, guard, correlationId);

        var nowUtc = clock.UtcNow;
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("Onboarding clock must return UTC.");
        cancellationToken.ThrowIfCancellationRequested();

        var caseNumber = caseNumberGenerator.Create(nowUtc);
        ValidateCaseNumber(caseNumber);
        var application = new TenantApplication(Guid.NewGuid(), product, correlationId, caseNumber,
            submission.OrganizationName.Trim(), submission.OrganizationAddress.Trim(), submission.EstimatedMemberCount,
            NormalizeOptional(submission.TaxId),
            NormalizeOptional(submission.RegistrationNumber), submission.ContactName.Trim(),
            submission.ContactPhone.Trim(), NormalizeOptional(submission.ContactEmail),
            verifiedApplicantLineUserId, ApplicationStatus.Submitted, new VerificationChecklist(),
            new ApplicationConsent(consentVersion, nowUtc), guard, reviewVersion: 1);

        var createResult = await store.CreateIfAbsentAsync(application, cancellationToken).ConfigureAwait(false);
        return createResult.Disposition switch
        {
            ApplicationStoreCreateDisposition.Created => CreatedResult(createResult.Application, application, correlationId),
            ApplicationStoreCreateDisposition.CorrelationConflict =>
                CorrelationResult(createResult.Application, verifiedApplicantLineUserId, correlationId),
            ApplicationStoreCreateDisposition.OpenGuardConflict =>
                OpenGuardResult(createResult.Application, guard, correlationId),
            _ => throw new InvalidOperationException("Application store returned an unsupported create disposition.")
        };
    }

    /// <summary>驗證由 LIFF 驗證層提供的 sub 與 G1-1 核定 D365 欄位容量，不讀取任何 client identity。</summary>
    private static void ValidateSubmission(string verifiedApplicantLineUserId, ApplicationSubmission submission)
    {
        if (string.IsNullOrWhiteSpace(verifiedApplicantLineUserId) || verifiedApplicantLineUserId.Length > 64)
            throw new ApplicationValidationException("Verified applicant identity is invalid.", nameof(verifiedApplicantLineUserId));
        RequireText(submission.OrganizationName, 100, nameof(submission.OrganizationName));
        RequireText(submission.OrganizationAddress, 500, nameof(submission.OrganizationAddress));
        if (submission.EstimatedMemberCount is < 1 or > 1000000)
            throw new ApplicationValidationException("Estimated member count is invalid.", nameof(submission));
        RequireText(submission.ContactName, 100, nameof(submission.ContactName));
        RequireText(submission.ContactPhone, 20, nameof(submission.ContactPhone));
        RequireOptionalText(submission.ContactEmail, 100, nameof(submission.ContactEmail));

        var taxId = NormalizeOptional(submission.TaxId);
        var registrationNumber = NormalizeOptional(submission.RegistrationNumber);
        RequireOptionalText(registrationNumber, 50, nameof(submission.RegistrationNumber));
        if (taxId is not null && !IsValidTaxId(taxId))
            throw new ApplicationValidationException("Tax identifier is invalid.", nameof(submission));
        if (taxId is null && registrationNumber is null)
            throw new ApplicationValidationException("A tax ID or registration number is required.", nameof(submission));
    }

    /// <summary>依 exact product/correlation 對照 store row；身分不符時回傳不含資料的泛化衝突。</summary>
    private ApplyResult CorrelationResult(TenantApplication application, string applicantLineUserId,
        Guid correlationId)
    {
        if (application.Product != product || application.CorrelationId != correlationId)
            throw new InvalidOperationException("Application store returned an invalid correlation row.");
        return string.Equals(application.ApplicantLineUserId, applicantLineUserId, StringComparison.Ordinal)
            ? ApplyResult.AlreadySubmitted(correlationId, application.CaseNumber)
            : ApplyResult.CorrelationConflict(correlationId);
    }

    /// <summary>確認 open conflict 的資料列確實符合當次產品及 guard 後，只投影案件末四碼。</summary>
    private ApplyResult OpenGuardResult(TenantApplication application, OpenGuard guard, Guid correlationId)
    {
        if (application.Product != product || !application.OpenGuard.Equals(guard) ||
            OpenGuard.IsClosed(application.Status))
            throw new InvalidOperationException("Application store returned an invalid open-guard row.");
        return ApplyResult.ExistingOpenApplication(correlationId, MaskCaseSuffix(application.CaseNumber));
    }

    /// <summary>確認資料庫回報的新增列與送入候選相符，避免 adapter 發布其他操作的資料列。</summary>
    private static ApplyResult CreatedResult(TenantApplication created, TenantApplication candidate,
        Guid correlationId)
    {
        if (created.Id != candidate.Id || created.Product != candidate.Product ||
            created.CorrelationId != candidate.CorrelationId || !created.OpenGuard.Equals(candidate.OpenGuard) ||
            created.ApplicantLineUserId != candidate.ApplicantLineUserId ||
            !string.Equals(created.OrganizationAddress, candidate.OrganizationAddress, StringComparison.Ordinal) ||
            created.EstimatedMemberCount != candidate.EstimatedMemberCount ||
            !string.Equals(created.CaseNumber, candidate.CaseNumber, StringComparison.Ordinal))
            throw new InvalidOperationException("Application store returned a different created row.");
        return ApplyResult.Created(correlationId, created.CaseNumber);
    }

    /// <summary>統編必須正好八位 ASCII 數字，不接受文化相依數字字元。</summary>
    private static bool IsValidTaxId(string value)
    {
        if (value.Length != 8) return false;
        foreach (var character in value)
            if (character < '0' || character > '9') return false;
        return true;
    }

    /// <summary>將空白選填輸入轉成 null，其餘移除首尾空白後保存為正式識別值。</summary>
    private static string? NormalizeOptional(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    /// <summary>遮罩既有案件號，只保留固定末四碼供申請人分辨案件。</summary>
    private static string MaskCaseSuffix(string caseNumber)
    {
        ValidateCaseNumber(caseNumber);
        return caseNumber.Substring(caseNumber.Length - 4, 4);
    }

    /// <summary>正式案件編號須至少四碼，確保安全遮罩不會暴露整個短案件號。</summary>
    private static void ValidateCaseNumber(string caseNumber)
    {
        if (caseNumber is null) throw new InvalidOperationException("Case number generation failed.");
        if (caseNumber.Length is < 4 or > 32 || string.IsNullOrWhiteSpace(caseNumber))
            throw new InvalidOperationException("Case number generation failed.");
    }

    /// <summary>驗證必填欄位的 schema 上限並拒絕空白，不把被拒值寫入 store。</summary>
    private static void RequireText(string value, int maximumLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
            throw new ApplicationValidationException("Application field is invalid.", parameterName);
    }

    /// <summary>驗證選填字串的 schema 上限。</summary>
    private static void RequireOptionalText(string? value, int maximumLength, string parameterName)
    {
        if (value is not null && value.Length > maximumLength)
            throw new ApplicationValidationException("Application field is invalid.", parameterName);
    }
}
