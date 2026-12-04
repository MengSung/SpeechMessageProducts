/*
 * 檔案整體說明
 *
 * 目的與定位：定義 G1-1 租戶開通申請的不可變 Core 模型與本次送件輸入。模型對應
 * new_tenantapplication 的規劃欄位與線 A 提出的 CR-A-001 地址／預估會友數欄位。
 * 新送件必須提供兩欄，歷史列則容許 null；CR-A-001 的資料庫結構仍須線 C 核定並讀回後才能進行 D365 實機操作。
 *
 * 主要功能與流程：ApplicationSubmission 承載申請人輸入與 consent checkbox。ApplyService
 * 另以已驗證 LIFF sub、伺服器 consent 版本／時間、correlation、案件號及資料庫主鍵建立
 * TenantApplication。TenantApplication 的字串、Guid、列舉及純值子物件皆不可變，提供給
 * store adapter 作單筆原子新增；Store 不得在發布後變更候選內容。審核內容版本只在申請人變更內容時遞增，Dataverse RowVersion 則用於每筆條件寫入。
 *
 * 使用邊界與維護：案件含聯絡人與申請人個資，只能在伺服器端受控的送件／審核操作與 D365
 * adapter 間傳遞。已啟用案件仍保留先前的核准稽核，駁回原因只屬於已駁回狀態。
 * 不可把 TenantApplication 直接序列化給另一申請人；公開結果由
 * ApplyService 投影成有限 ApplyResult。模型無 Session、快取、連線、背景工作或 IDisposable
 * 資源，資料保留期限由 D365 產品政策負責。修改欄位須先核對核定結構與文件裁定。
 */
using System;
using System.Linq;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>申請人從 LIFF 表單提交的不可變輸入；不包含身分、consent 版本或同意時間。</summary>
public sealed class ApplicationSubmission
{
    /// <summary>建立表單候選；是否同意只代表 checkbox 輸入，服務仍負責拒絕未同意送件。</summary>
    /// <param name="organizationName">教會或申請組織名稱。</param>
    /// <param name="organizationAddress">新申請必填的申請組織地址。</param>
    /// <param name="estimatedMemberCount">新申請必填的申請人估計會友人數。</param>
    /// <param name="taxId">統一編號，可空；有值時必須為八位 ASCII 數字。</param>
    /// <param name="registrationNumber">立案字號，可空；至少統編或立案字號需有一項。</param>
    /// <param name="contactName">申請聯絡人姓名。</param>
    /// <param name="contactPhone">申請聯絡電話。</param>
    /// <param name="contactEmail">申請聯絡電子郵件。</param>
    /// <param name="consentAccepted">申請人是否勾選必須的個資同意。</param>
    public ApplicationSubmission(string organizationName, string organizationAddress, int estimatedMemberCount,
        string? taxId, string? registrationNumber, string contactName, string contactPhone,
        string? contactEmail, bool consentAccepted)
    {
#if NETFRAMEWORK
        if (organizationName is null) throw new ArgumentNullException(nameof(organizationName));
        if (organizationAddress is null) throw new ArgumentNullException(nameof(organizationAddress));
        if (contactName is null) throw new ArgumentNullException(nameof(contactName));
        if (contactPhone is null) throw new ArgumentNullException(nameof(contactPhone));
#else
        ArgumentNullException.ThrowIfNull(organizationName);
        ArgumentNullException.ThrowIfNull(organizationAddress);
        ArgumentNullException.ThrowIfNull(contactName);
        ArgumentNullException.ThrowIfNull(contactPhone);
#endif
        OrganizationName = organizationName;
        OrganizationAddress = organizationAddress;
        EstimatedMemberCount = estimatedMemberCount;
        TaxId = taxId;
        RegistrationNumber = registrationNumber;
        ContactName = contactName;
        ContactPhone = contactPhone;
        ContactEmail = contactEmail;
        ConsentAccepted = consentAccepted;
    }

    /// <summary>申請組織名稱。</summary>
    public string OrganizationName { get; }

    /// <summary>申請組織的郵寄或實際地址。</summary>
    public string OrganizationAddress { get; }

    /// <summary>申請人提供的預估會友人數。</summary>
    public int EstimatedMemberCount { get; }

    /// <summary>統一編號；未填時為 null。</summary>
    public string? TaxId { get; }

    /// <summary>立案字號；未填時為 null。</summary>
    public string? RegistrationNumber { get; }

    /// <summary>申請聯絡人姓名。</summary>
    public string ContactName { get; }

    /// <summary>申請聯絡電話。</summary>
    public string ContactPhone { get; }

    /// <summary>申請聯絡電子郵件；未填時為 null。</summary>
    public string? ContactEmail { get; }

    /// <summary>申請人此次是否勾選個資同意。</summary>
    public bool ConsentAccepted { get; }
}

/// <summary>已驗證並準備交由 store 原子新增的不可變申請資料列。</summary>
public sealed class TenantApplication
{
    /// <summary>建立完整申請快照；所有識別值均須在服務端驗證後傳入。</summary>
    /// <param name="id">此申請的正式資料列 ID。</param>
    /// <param name="product">由伺服器設定的產品代碼。</param>
    /// <param name="correlationId">本次表單送件的 server-issued 冪等鍵。</param>
    /// <param name="caseNumber">由伺服器產生且最少四字元的案件編號。</param>
    /// <param name="organizationName">申請組織名稱。</param>
    /// <param name="organizationAddress">申請組織地址；舊列缺欄位時可為 null。</param>
    /// <param name="estimatedMemberCount">估計會友數；舊列缺欄位時可為 null。</param>
    /// <param name="taxId">統一編號；未提供時為 null。</param>
    /// <param name="registrationNumber">立案字號；未提供時為 null。</param>
    /// <param name="contactName">申請聯絡人姓名。</param>
    /// <param name="contactPhone">申請聯絡人電話。</param>
    /// <param name="contactEmail">選填聯絡電子郵件。</param>
    /// <param name="applicantLineUserId">呼叫端驗證 LIFF ID Token 後取得的 sub。</param>
    /// <param name="status">此資料列目前流程狀態。</param>
    /// <param name="verificationChecklist">不可變的核驗結果；新申請應全為 false。</param>
    /// <param name="consent">伺服器記錄版本及 UTC 時間的同意證據。</param>
    /// <param name="openGuard">必須與案件狀態及統編／立案字號相符的資料庫 guard。</param>
    /// <param name="version">資料庫提供的 RowVersion；新建候選尚無版本時為 null。</param>
    /// <param name="reviewerContactId">完成審核的權威營運 Contact ID。</param>
    /// <param name="reviewedAtUtc">服務端 UTC 審核時間。</param>
    /// <param name="rejectionReason">伺服器核定的駁回原因；不接受自由文字 postback。</param>
    /// <param name="reviewVersion">建卡與提交後比對的伺服器審核內容版本，舊列缺值時不開放審核。</param>
    public TenantApplication(Guid id, string product, Guid correlationId, string caseNumber,
        string organizationName, string? organizationAddress, int? estimatedMemberCount,
        string? taxId, string? registrationNumber, string contactName,
        string contactPhone, string? contactEmail, string applicantLineUserId,
        ApplicationStatus status, VerificationChecklist verificationChecklist,
        ApplicationConsent consent, OpenGuard openGuard, string? version = null,
        Guid? reviewerContactId = null, DateTimeOffset? reviewedAtUtc = null, string? rejectionReason = null,
        int? reviewVersion = null)
    {
#if NETFRAMEWORK
        if (product is null) throw new ArgumentNullException(nameof(product));
        if (caseNumber is null) throw new ArgumentNullException(nameof(caseNumber));
        if (organizationName is null) throw new ArgumentNullException(nameof(organizationName));
        if (contactName is null) throw new ArgumentNullException(nameof(contactName));
        if (contactPhone is null) throw new ArgumentNullException(nameof(contactPhone));
        if (applicantLineUserId is null) throw new ArgumentNullException(nameof(applicantLineUserId));
        if (verificationChecklist is null) throw new ArgumentNullException(nameof(verificationChecklist));
        if (consent is null) throw new ArgumentNullException(nameof(consent));
        if (openGuard is null) throw new ArgumentNullException(nameof(openGuard));
#else
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(caseNumber);
        ArgumentNullException.ThrowIfNull(organizationName);
        ArgumentNullException.ThrowIfNull(contactName);
        ArgumentNullException.ThrowIfNull(contactPhone);
        ArgumentNullException.ThrowIfNull(applicantLineUserId);
        ArgumentNullException.ThrowIfNull(verificationChecklist);
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(openGuard);
#endif
        if (id == Guid.Empty || correlationId == Guid.Empty)
            throw new ArgumentException("Application identity is invalid.");
        if (caseNumber.Length < 4)
            throw new ArgumentException("Case number must contain at least four characters.", nameof(caseNumber));
#if NETFRAMEWORK
        if (!Enum.IsDefined(typeof(ApplicationStatus), status))
#else
        if (!Enum.IsDefined(status))
#endif
            throw new ArgumentOutOfRangeException(nameof(status));
        RequireText(product, 32, nameof(product));
        RequireText(caseNumber, 32, nameof(caseNumber));
        RequireText(organizationName, 100, nameof(organizationName));
        RequireOptionalText(organizationAddress, 500, nameof(organizationAddress));
        if (estimatedMemberCount.HasValue && estimatedMemberCount.Value is < 1 or > 1000000)
            throw new ArgumentOutOfRangeException(nameof(estimatedMemberCount));
        RequireText(contactName, 100, nameof(contactName));
        RequireText(contactPhone, 20, nameof(contactPhone));
        RequireText(applicantLineUserId, 64, nameof(applicantLineUserId));
        RequireOptionalText(taxId, 8, nameof(taxId));
        RequireOptionalText(registrationNumber, 50, nameof(registrationNumber));
        RequireOptionalText(contactEmail, 100, nameof(contactEmail));
        var expectedOpenGuard = OpenGuard.Create(status, caseNumber, taxId, registrationNumber);
        if (!expectedOpenGuard.Equals(openGuard))
            throw new ArgumentException("Application open guard does not match its identifiers and status.", nameof(openGuard));
        if (version is not null && (string.IsNullOrWhiteSpace(version) || version.Length > 128))
            throw new ArgumentException("Application version is invalid.", nameof(version));
        if (reviewerContactId == Guid.Empty || reviewedAtUtc is { Offset: var offset } && offset != TimeSpan.Zero)
            throw new ArgumentException("Application review audit is invalid.");
        if (reviewerContactId.HasValue != reviewedAtUtc.HasValue ||
            reviewedAtUtc.HasValue && status is not (ApplicationStatus.Approved or ApplicationStatus.Rejected or ApplicationStatus.Activated) ||
            rejectionReason is not null && status != ApplicationStatus.Rejected)
            throw new ArgumentException("Application review state is inconsistent.");
        if (rejectionReason is not null && (string.IsNullOrWhiteSpace(rejectionReason) || rejectionReason.Length > 20 ||
            rejectionReason.Any(char.IsControl)))
            throw new ArgumentException("Application rejection reason is invalid.", nameof(rejectionReason));

        if (reviewVersion is <= 0) throw new ArgumentOutOfRangeException(nameof(reviewVersion));

        Id = id;
        Product = product;
        CorrelationId = correlationId;
        CaseNumber = caseNumber;
        OrganizationName = organizationName;
        OrganizationAddress = organizationAddress;
        EstimatedMemberCount = estimatedMemberCount;
        TaxId = taxId;
        RegistrationNumber = registrationNumber;
        ContactName = contactName;
        ContactPhone = contactPhone;
        ContactEmail = contactEmail;
        ApplicantLineUserId = applicantLineUserId;
        Status = status;
        VerificationChecklist = verificationChecklist;
        Consent = consent;
        OpenGuard = openGuard;
        Version = version;
        ReviewVersion = reviewVersion;
        ReviewerContactId = reviewerContactId;
        ReviewedAtUtc = reviewedAtUtc;
        RejectionReason = rejectionReason;
    }

    /// <summary>由資料庫建立的正式 application row ID。</summary>
    public Guid Id { get; }
    /// <summary>案件所屬產品代碼，alternate key 的一部分。</summary>
    public string Product { get; }
    /// <summary>伺服器簽發並由同一送件重試沿用的冪等 correlation。</summary>
    public Guid CorrelationId { get; }
    /// <summary>伺服器產生的案件編號。</summary>
    public string CaseNumber { get; }
    /// <summary>申請組織名稱。</summary>
    public string OrganizationName { get; }
    /// <summary>申請組織地址；null 僅代表欄位加入前建立的歷史列缺少此值。</summary>
    public string? OrganizationAddress { get; }
    /// <summary>申請人估計的會友人數；null 僅代表欄位加入前建立的歷史列缺少此值。</summary>
    public int? EstimatedMemberCount { get; }
    /// <summary>統一編號；未填時為 null。</summary>
    public string? TaxId { get; }
    /// <summary>立案字號；未填時為 null。</summary>
    public string? RegistrationNumber { get; }
    /// <summary>申請聯絡人姓名。</summary>
    public string ContactName { get; }
    /// <summary>申請聯絡電話。</summary>
    public string ContactPhone { get; }
    /// <summary>申請聯絡電子郵件；未填時為 null。</summary>
    public string? ContactEmail { get; }
    /// <summary>從呼叫端已驗證 LIFF ID Token sub 傳入的申請人 userId。</summary>
    public string ApplicantLineUserId { get; }
    /// <summary>案件目前流程狀態。</summary>
    public ApplicationStatus Status { get; }
    /// <summary>G1-1 建立時三項皆未核驗的 GS-D14 清單。</summary>
    public VerificationChecklist VerificationChecklist { get; }
    /// <summary>由伺服器版本與 UTC clock 建立的個資同意證據。</summary>
    public ApplicationConsent Consent { get; }
    /// <summary>資料庫 open-case alternate key 的完整值。</summary>
    public OpenGuard OpenGuard { get; }
    /// <summary>Dataverse RowVersion；只用於單列條件更新，不得跨操作快取或當成授權依據。</summary>
    public string? Version { get; }
    /// <summary>伺服器維護的審核內容版本。核驗與審核只改資料列 RowVersion，保留此值。</summary>
    public int? ReviewVersion { get; }
    /// <summary>由 F8 即時授權且 F9 來源解析確認的營運審核 Contact。</summary>
    public Guid? ReviewerContactId { get; }
    /// <summary>服務端產生的 UTC 審核時間，不取自 postback 或用戶端時鐘。</summary>
    public DateTimeOffset? ReviewedAtUtc { get; }
    /// <summary>伺服器保存的核定駁回原因；不含申請者自由輸入。</summary>
    public string? RejectionReason { get; }

    /// <summary>根據單一待審候選建立完整審核後快照，並將已結案案件的 open guard 轉為案件 ID。</summary>
    public TenantApplication WithReview(ReviewMutation mutation, string nextVersion)
    {
#if NETFRAMEWORK
        if (mutation is null) throw new ArgumentNullException(nameof(mutation));
#else
        ArgumentNullException.ThrowIfNull(mutation);
#endif
        if (mutation.ApplicationId != Id || mutation.ExpectedVersion != Version ||
            mutation.ExpectedStatus != Status || string.IsNullOrWhiteSpace(nextVersion) || nextVersion.Length > 128)
            throw new InvalidOperationException("Review mutation does not match the application snapshot.");
        if (mutation.Checklist is null || mutation.ReviewerContactId == Guid.Empty || mutation.ReviewedAtUtc.Offset != TimeSpan.Zero ||
            mutation.ExpectedStatus is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview) ||
            mutation.TargetStatus is not (ApplicationStatus.Approved or ApplicationStatus.Rejected) ||
            mutation.TargetStatus == ApplicationStatus.Approved &&
                (!mutation.Checklist.IsComplete || mutation.RejectionReason is not null) ||
            mutation.TargetStatus == ApplicationStatus.Rejected &&
                (mutation.RejectionReason is not { Length: <= 20 } || string.IsNullOrWhiteSpace(mutation.RejectionReason) ||
                    mutation.RejectionReason.Any(char.IsControl)))
            throw new ArgumentException("Review mutation is invalid.", nameof(mutation));
        return new TenantApplication(Id, Product, CorrelationId, CaseNumber, OrganizationName, OrganizationAddress,
            EstimatedMemberCount, TaxId, RegistrationNumber, ContactName, ContactPhone, ContactEmail,
            ApplicantLineUserId, mutation.TargetStatus, mutation.Checklist, Consent,
            OpenGuard.Create(mutation.TargetStatus, CaseNumber, TaxId, RegistrationNumber), nextVersion,
            mutation.ReviewerContactId, mutation.ReviewedAtUtc, mutation.RejectionReason, ReviewVersion);
    }

    /// <summary>以有界非空文字檢查防止無效或超出 D365 欄位長度的值進入正式候選。</summary>
    private static void RequireText(string value, int maximumLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
            throw new ArgumentException("Application text is invalid.", parameterName);
    }

    /// <summary>檢查選填字串的最大長度；空字串由送件服務正規化成 null。</summary>
    private static void RequireOptionalText(string? value, int maximumLength, string parameterName)
    {
        if (value is not null && value.Length > maximumLength)
            throw new ArgumentException("Application text is invalid.", parameterName);
    }
}
