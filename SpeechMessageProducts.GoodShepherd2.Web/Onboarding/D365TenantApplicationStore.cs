/*
檔案整體說明
目的與定位：將 G1-1／G1-2 Core TenantApplication 與 review ports 映射到規劃書 `new_tenantapplication` 實體與 CR-A-001／CR-A-003 提案，不執行或修改任何 schema。
主要功能與流程：每項讀寫操作向 Host 擁有的 IDataverseConnectionManager 取得單次 lease，使用產品與 correlation/openGuard 精確條件查詢；3a 只取已核身申請人名下的唯一核准案件，通知提示另加正式案件主鍵。Create 以正式 alternate key 原子新增。申請讀取包含同意時間與狀態，依正式 ID 進行審核或 CAS 時才另讀最終決定的稽核欄位。核驗 JSON 包含固定三項旗標及各項最近事件稽核。遇到 Dataverse duplicate-key fault 時，只在精確讀回唯一衝突列後分類成 correlation 或 openGuard 衝突，未知或多列狀態 fail closed。
信任與隔離：組織及連線範圍由 GoodShepherd2 Host manager 固定，request 不得選 D365 組織、產品或申請人。申請人 sub 只保存於當次候選及已授權的本產品資料列；adapter 不提供跨使用者查詢 API，不記錄 PII，不在靜態欄位或快取保留資料。
資源與失敗：manager 由 DI 唯一擁有；adapter 每次 Acquire 後在 finally Dispose lease，SDK 故障時 MarkFaulted，取消只傳遞呼叫端 token。Create 確認成功後不以後到取消假稱未建立；alternate-key 衝突讀回失敗會保留原始錯誤或 fail closed，不重送 Create。
驗證方式：Web.Tests 用真實 Program/Kestrel 管線與 Host-local atomic fake 驗證 Token 身分、匿名拒絕、競爭、冪等和租戶隔離；D365 Readback／唯一鍵仍由線 C 在測試組織完成，離線測試不等同實機。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>以 Host 固定 GoodShepherd2 manager 實作 G1-1 application store，不保留 lease 或 request 狀態。</summary>
internal sealed class D365TenantApplicationStore(IDataverseConnectionManager manager) : ITenantApplicationStore, IReviewStore, IActivationApplicationLookup
{
    private const string EntityName = "new_tenantapplication";
    private const int DuplicateKeyModern = unchecked((int)0x80060892);
    private const int DuplicateKeyLegacy = unchecked((int)0x80040237);
    private static readonly string[] ApplicationColumns =
    [
        "new_product", "new_correlationid", "new_name", "new_orgname", "new_orgaddress",
        "new_estimatedmembercount", "new_taxid",
        "new_registrationno", "new_contactname", "new_contactphone", "new_contactemail",
        "new_applicantlineid", "new_appstatus", "new_verifychecklist", "new_consentversion",
        "new_consenton", "new_openguard", "new_reviewversion"
    ];
    private static readonly string[] ReviewColumns =
        [.. ApplicationColumns, "new_verifiedby", "new_verifiedon", "new_rejectreason"];

    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));

    /// <summary>依產品與 server correlation 查詢單筆正式資料列；不接受 caller userId 作為查詢範圍。</summary>
    public Task<TenantApplication?> FindByCorrelationIdAsync(string product, Guid correlationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProduct(product);
        if (correlationId == Guid.Empty) throw new ArgumentException("Correlation identifier is invalid.", nameof(correlationId));
        return ExecuteAsync(service => ReadUnique(service, ApplicationColumns, new ConditionExpression("new_product", ConditionOperator.Equal, product),
            new ConditionExpression("new_correlationid", ConditionOperator.Equal, correlationId.ToString("D"))), cancellationToken);
    }

    /// <summary>依產品及完整 openGuard 查詢唯一未結案案件；外部只會取得 Core service 的安全投影。</summary>
    public Task<TenantApplication?> FindOpenByGuardAsync(string product, OpenGuard openGuard,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProduct(product);
        ArgumentNullException.ThrowIfNull(openGuard);
        return ExecuteAsync(service =>
        {
            var row = ReadUnique(service, ApplicationColumns,
                new ConditionExpression("new_product", ConditionOperator.Equal, product),
                new ConditionExpression("new_openguard", ConditionOperator.Equal, openGuard.Value));
            return row is not null && !OpenGuard.IsClosed(row.Status) ? row : null;
        }, cancellationToken);
    }

    /// <summary>原子 Create；只把兩個已核定 alternate key 的已知 duplicate fault 轉成明確衝突結果。</summary>
    public Task<ApplicationStoreCreateResult> CreateIfAbsentAsync(TenantApplication application,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        cancellationToken.ThrowIfCancellationRequested();
        var target = ToEntity(application);
        return ExecuteAsync(service =>
        {
            try
            {
                var createdId = service.Create(target);
                if (createdId != application.Id || createdId == Guid.Empty)
                    throw new InvalidDataException("D365 application create returned an unexpected identity.");

                // The SDK confirmed Create. A later caller cancellation cannot turn this committed row into a failure.
                return ApplicationStoreCreateResult.Created(application);
            }
            catch (FaultException<OrganizationServiceFault> exception) when (IsDuplicateKey(exception.Detail?.ErrorCode))
            {
                var byCorrelation = ReadUnique(service, ApplicationColumns,
                    new ConditionExpression("new_product", ConditionOperator.Equal, application.Product),
                    new ConditionExpression("new_correlationid", ConditionOperator.Equal, application.CorrelationId.ToString("D")));
                cancellationToken.ThrowIfCancellationRequested();
                var byOpenGuard = ReadUnique(service, ApplicationColumns,
                    new ConditionExpression("new_product", ConditionOperator.Equal, application.Product),
                    new ConditionExpression("new_openguard", ConditionOperator.Equal, application.OpenGuard.Value));
                cancellationToken.ThrowIfCancellationRequested();

                if (byCorrelation is not null && byOpenGuard is not null && byCorrelation.Id != byOpenGuard.Id)
                    throw new InvalidDataException("D365 application alternate keys resolved to conflicting rows.", exception);
                if (byCorrelation is not null)
                    return ApplicationStoreCreateResult.CorrelationConflict(byCorrelation);
                if (byOpenGuard is not null && !OpenGuard.IsClosed(byOpenGuard.Status))
                    return ApplicationStoreCreateResult.OpenGuardConflict(byOpenGuard);

                ExceptionDispatchInfo.Capture(exception).Throw();
                throw;
            }
        }, cancellationToken);
    }

    /// <summary>依產品與正式案件 ID 讀回完整 detached 審核快照；錯產品案件不洩漏其內容。</summary>
    public Task<TenantApplication?> FindByIdAsync(string product, Guid applicationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProduct(product);
        if (applicationId == Guid.Empty) throw new ArgumentException("Application identity is invalid.", nameof(applicationId));
        return ExecuteAsync(service =>
        {
            var application = ReadUnique(service, ReviewColumns,
                new ConditionExpression("new_product", ConditionOperator.Equal, product),
                new ConditionExpression("new_tenantapplicationid", ConditionOperator.Equal, applicationId));
            return application?.Product == product ? application : null;
        }, cancellationToken);
    }

    /// <summary>在固定產品內依登入者查詢核准列。通知帶有提示時，仍以登入者和案件兩個欄位同時限制查詢。</summary>
    public Task<TenantApplication?> FindApprovedAsync(string applicantId, Guid? applicationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var conditions = new List<ConditionExpression>
        {
            new("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name),
            new("new_applicantlineid", ConditionOperator.Equal, applicantId),
            new("new_appstatus", ConditionOperator.Equal, ToChoice(ApplicationStatus.Approved))
        };
        if (applicationId is { } hint)
            conditions.Add(new("new_tenantapplicationid", ConditionOperator.Equal, hint));

        return ExecuteAsync(service => ReadUnique(service, ReviewColumns, conditions.ToArray()), cancellationToken);
    }

    /// <summary>以 status、RowVersion 與固定產品複核審核候選，再一次 CAS 保存決定、稽核與結案 guard。</summary>
    public Task<bool> TryUpdateReviewAsync(ReviewMutation mutation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        cancellationToken.ThrowIfCancellationRequested();
        return TryUpdateAsync(mutation.ApplicationId, mutation.ExpectedVersion,
            [ApplicationStatus.Submitted, ApplicationStatus.UnderReview],
            application =>
            {
                if (application.Status != mutation.ExpectedStatus || mutation.Checklist is null ||
                    application.ReviewVersion is null || mutation.ReviewerContactId == Guid.Empty ||
                    mutation.ReviewedAtUtc.Offset != TimeSpan.Zero ||
                    !string.Equals(SerializeChecklist(application.VerificationChecklist),
                        SerializeChecklist(mutation.Checklist), StringComparison.Ordinal))
                    return null;
                TenantApplication candidate;
                try { candidate = application.WithReview(mutation, mutation.ExpectedVersion); }
                catch (ArgumentException) { return null; }
                var update = new Entity(EntityName, mutation.ApplicationId) { RowVersion = mutation.ExpectedVersion,
                    ["new_appstatus"] = new OptionSetValue(ToChoice(candidate.Status)),
                    ["new_verifychecklist"] = SerializeChecklist(candidate.VerificationChecklist),
                    ["new_verifiedby"] = mutation.ReviewerContactId.ToString("D"),
                    ["new_verifiedon"] = mutation.ReviewedAtUtc.UtcDateTime,
                    ["new_rejectreason"] = mutation.RejectionReason,
                    ["new_openguard"] = candidate.OpenGuard.Value };
                return update;
            }, cancellationToken);
    }

    /// <summary>比對權威案件版本後以單列 CAS 保存 checklist，拒絕舊內容版本、舊序號及非單項變更。</summary>
    public Task<bool> TryUpdateVerificationAsync(VerificationMutation mutation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(mutation.Item)) return Task.FromResult(false);
        return TryUpdateAsync(mutation.ApplicationId, mutation.ExpectedVersion,
            [ApplicationStatus.Submitted, ApplicationStatus.UnderReview], application =>
            {
                if (application.ReviewVersion != mutation.ExpectedReviewVersion || mutation.ExpectedReviewVersion <= 0 ||
                    mutation.ExpectedItemRevision < 0 || mutation.Checklist is null ||
                    application.VerificationChecklist.GetRevision(mutation.Item) != mutation.ExpectedItemRevision)
                    return null;
                int candidateRevision = mutation.Checklist.GetRevision(mutation.Item);
                VerificationAudit? audit = GetAudit(mutation.Checklist, mutation.Item);
                if (candidateRevision != mutation.ExpectedItemRevision + 1 || audit is null ||
                    audit.Revision != candidateRevision)
                    return null;
                bool target = mutation.Checklist.IsVerified(mutation.Item);
                if (target == application.VerificationChecklist.IsVerified(mutation.Item))
                    return null;
                var expectedChecklist = application.VerificationChecklist.Set(mutation.Item, target, audit);
                if (!string.Equals(SerializeChecklist(expectedChecklist), SerializeChecklist(mutation.Checklist), StringComparison.Ordinal))
                    return null;
                return new Entity(EntityName, mutation.ApplicationId) { RowVersion = mutation.ExpectedVersion,
                    ["new_verifychecklist"] = SerializeChecklist(expectedChecklist) };
            }, cancellationToken);
    }

    /// <summary>所有寫入都先確認同產品案件與最新 RowVersion，再使用 Dataverse IfRowVersionMatches；衝突回 false。</summary>
    private Task<bool> TryUpdateAsync(Guid applicationId, string expectedVersion,
        IReadOnlyCollection<ApplicationStatus> allowedStatuses, Func<TenantApplication, Entity?> buildUpdate,
        CancellationToken cancellationToken)
    {
        if (applicationId == Guid.Empty || string.IsNullOrWhiteSpace(expectedVersion) || expectedVersion.Length > 128)
            throw new ArgumentException("Application CAS identity is invalid.");
        return ExecuteAsync(service =>
        {
            TenantApplication? current = ReadUnique(service, ReviewColumns,
                new ConditionExpression("new_product", ConditionOperator.Equal, "GoodShepherd2"),
                new ConditionExpression("new_tenantapplicationid", ConditionOperator.Equal, applicationId));
            if (current is null || current.Product != "GoodShepherd2" || current.Id != applicationId ||
                current.Version != expectedVersion || !allowedStatuses.Contains(current.Status))
                return false;
            Entity? update = buildUpdate(current);
            if (update is null) return false;
            try
            {
                service.Execute(new UpdateRequest { Target = update,
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
                return true;
            }
            catch (FaultException<OrganizationServiceFault> conflict)
                when (conflict.Detail?.ErrorCode == -2147088254)
            {
                return false;
            }
        }, cancellationToken);
    }

    /// <summary>每個 Core store 操作取得並確定釋放一個 lease；manager 自身仍由 Host 擁有。</summary>
    private async Task<TResult> ExecuteAsync<TResult>(Func<IOrganizationService, TResult> operation,
        CancellationToken cancellationToken)
    {
        IClientLease? lease = null;
        Exception? primary = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            lease = manager.Acquire(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return operation(lease.Service);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            primary = exception;
            lease?.MarkFaulted();
            throw;
        }
        finally
        {
            if (lease is not null)
            {
                try { lease.Dispose(); }
                catch when (primary is not null) { }
            }
        }
    }

    /// <summary>以當次作業的固定欄位查詢最多兩列。每筆有獨立 SDK 投影，只有零或唯一正式 ID 可回傳。</summary>
    private static TenantApplication? ReadUnique(IOrganizationService service, string[] columns, params ConditionExpression[] conditions)
    {
        var query = new QueryExpression(EntityName) { ColumnSet = new ColumnSet(columns), TopCount = 2 };
        foreach (var condition in conditions) query.Criteria.Conditions.Add(condition);
        var rows = service.RetrieveMultiple(query);
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1 ||
            rows.Entities.Any(row => row.LogicalName != EntityName || row.Id == Guid.Empty))
            throw new InvalidDataException("D365 application query returned ambiguous or incomplete rows.");
        return rows.Entities.Count == 0 ? null : FromEntity(rows.Entities[0]);
    }

    /// <summary>將純 Core 候選轉成新實體欄位；沒有透傳 caller 任意欄位或建立資料夾外項目。</summary>
    private static Entity ToEntity(TenantApplication application)
    {
        var entity = new Entity(EntityName, application.Id)
        {
            ["new_product"] = application.Product,
            ["new_correlationid"] = application.CorrelationId.ToString("D"),
            ["new_name"] = application.CaseNumber,
            ["new_orgname"] = application.OrganizationName,
            ["new_orgaddress"] = application.OrganizationAddress,
            ["new_estimatedmembercount"] = application.EstimatedMemberCount,
            ["new_applicantlineid"] = application.ApplicantLineUserId,
            ["new_appstatus"] = new OptionSetValue(ToChoice(application.Status)),
            ["new_verifychecklist"] = SerializeChecklist(application.VerificationChecklist),
            ["new_reviewversion"] = application.ReviewVersion is 1
                ? 1 : throw new InvalidDataException("New application review version must be one."),
            ["new_consentversion"] = application.Consent.Version,
            ["new_consenton"] = application.Consent.AcceptedOnUtc,
            ["new_openguard"] = application.OpenGuard.Value
        };
        SetOptional(entity, "new_taxid", application.TaxId);
        SetOptional(entity, "new_registrationno", application.RegistrationNumber);
        entity["new_contactname"] = application.ContactName;
        entity["new_contactphone"] = application.ContactPhone;
        SetOptional(entity, "new_contactemail", application.ContactEmail);
        return entity;
    }

    /// <summary>只從明確 Core 狀態映射到規劃書 4.6.1 順序值，不依本機文化或 SDK label 推測。</summary>
    private static int ToChoice(ApplicationStatus status) => status switch
    {
        ApplicationStatus.Draft => 100000000,
        ApplicationStatus.Submitted => 100000001,
        ApplicationStatus.UnderReview => 100000002,
        ApplicationStatus.Approved => 100000003,
        ApplicationStatus.Rejected => 100000004,
        ApplicationStatus.Withdrawn => 100000005,
        ApplicationStatus.Activated => 100000006,
        _ => throw new InvalidDataException("Application status has no declared D365 option value.")
    };

    /// <summary>只保存三個固定布林核驗值，不把申請者輸入串接成自由文字或診斷內容。</summary>
    private static string SerializeChecklist(VerificationChecklist checklist) => JsonSerializer.Serialize(new
    {
        identityAndNameVerified = checklist.IdentityAndNameVerified,
        publicPhoneCallbackVerified = checklist.PublicPhoneCallbackVerified,
        authorizedRepresentativeDeclared = checklist.AuthorizedRepresentativeDeclared,
        identityAudit = AuditValue(checklist.IdentityAudit),
        callbackAudit = AuditValue(checklist.CallbackAudit),
        representativeAudit = AuditValue(checklist.RepresentativeAudit)
    });

    /// <summary>稽核 DTO 僅把 Core 固定欄位序列化到案件清單，不保存 F9 token 或未驗證本文。</summary>
    private static object? AuditValue(VerificationAudit? audit) => audit is null ? null : new
    {
        eventId = audit.EventId,
        revision = audit.Revision,
        operatorLineUserId = audit.OperatorLineUserId,
        recordedAtUtc = audit.RecordedAtUtc
    };

    /// <summary>將 detached SDK projection 及原始 RowVersion 還原成 Core immutable model，並驗證各欄位型別與狀態映射。</summary>
    private static TenantApplication FromEntity(Entity entity)
    {
        var product = Required<string>(entity, "new_product");
        var correlationText = Required<string>(entity, "new_correlationid");
        if (!Guid.TryParseExact(correlationText, "D", out var correlationId) || correlationId == Guid.Empty)
            throw new InvalidDataException("D365 application correlation is invalid.");
        var status = FromChoice(Required<OptionSetValue>(entity, "new_appstatus").Value);
        var caseNumber = Required<string>(entity, "new_name");
        var taxId = Optional<string>(entity, "new_taxid");
        var registration = Optional<string>(entity, "new_registrationno");
        var checklist = DeserializeChecklist(Required<string>(entity, "new_verifychecklist"));
        var consentOn = RequiredDateTime(entity, "new_consenton");
        if (consentOn.Kind == DateTimeKind.Local)
            throw new InvalidDataException("D365 application consent time is not UTC-compatible.");
        consentOn = DateTime.SpecifyKind(consentOn, DateTimeKind.Utc);
        var consent = new ApplicationConsent(Required<string>(entity, "new_consentversion"), consentOn);
        var guardValue = Required<string>(entity, "new_openguard");
        var expectedGuard = OpenGuard.Create(status, caseNumber, taxId, registration);
        if (!string.Equals(guardValue, expectedGuard.Value, StringComparison.Ordinal))
            throw new InvalidDataException("D365 application open guard does not match its identifiers.");
        var verifiedBy = Optional<string>(entity, "new_verifiedby");
        Guid? reviewerId = verifiedBy is null ? null :
            Guid.TryParseExact(verifiedBy, "D", out var parsedReviewer) && parsedReviewer != Guid.Empty
                ? parsedReviewer
                : throw new InvalidDataException("D365 reviewer identity is invalid.");
        DateTime? reviewedAt = OptionalDateTime(entity, "new_verifiedon");
        if (reviewedAt.HasValue && reviewedAt.Value.Kind == DateTimeKind.Local)
            throw new InvalidDataException("D365 review time is not UTC-compatible.");
        DateTimeOffset? reviewedAtUtc = reviewedAt.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(reviewedAt.Value, DateTimeKind.Utc))
            : null;
        return new TenantApplication(entity.Id, product, correlationId, caseNumber,
            Required<string>(entity, "new_orgname"), Optional<string>(entity, "new_orgaddress"),
            OptionalInt32(entity, "new_estimatedmembercount"), taxId, registration,
            Required<string>(entity, "new_contactname"), Required<string>(entity, "new_contactphone"),
            Optional<string>(entity, "new_contactemail"), Required<string>(entity, "new_applicantlineid"),
            status, checklist, consent, expectedGuard,
            string.IsNullOrWhiteSpace(entity.RowVersion) ? null : entity.RowVersion,
            reviewerId, reviewedAtUtc, Optional<string>(entity, "new_rejectreason"),
            OptionalInt32(entity, "new_reviewversion"));
    }

    /// <summary>只接受恰有三個固定欄位且值為 JSON boolean 的 checklist，拒絕額外或重複欄位。</summary>
    private static VerificationChecklist DeserializeChecklist(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("D365 application checklist is invalid.");
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!values.TryAdd(property.Name, property.Value))
                throw new InvalidDataException("D365 application checklist is invalid.");
        }
        if (values.Count is not (3 or 6) || !ReadBoolean(values, "identityAndNameVerified", out bool identity) ||
            !ReadBoolean(values, "publicPhoneCallbackVerified", out bool phone) ||
            !ReadBoolean(values, "authorizedRepresentativeDeclared", out bool representative))
            throw new InvalidDataException("D365 application checklist is incomplete.");
        if (values.Count == 3) return new VerificationChecklist(identity, phone, representative);
        if (!values.ContainsKey("identityAudit") || !values.ContainsKey("callbackAudit") ||
            !values.ContainsKey("representativeAudit"))
            throw new InvalidDataException("D365 application checklist audit is incomplete.");
        return new VerificationChecklist(identity, phone, representative,
            ReadAudit(root, "identityAudit"), ReadAudit(root, "callbackAudit"), ReadAudit(root, "representativeAudit"));
    }

    /// <summary>核驗旗標只有 JSON true／false 可接受，不以數字、字串或 null 推測布林值。</summary>
    private static bool ReadBoolean(Dictionary<string, JsonElement> values, string name, out bool result)
    {
        result = false;
        if (!values.TryGetValue(name, out JsonElement value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        result = value.GetBoolean();
        return true;
    }

    /// <summary>接受歷史三布林格式或新版完整 audit 物件；半截、重複、錯型別與非 UTC 資料一律拒絕。</summary>
    private static VerificationAudit? ReadAudit(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value))
            throw new InvalidDataException("D365 application checklist audit is incomplete.");
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("D365 application checklist audit is invalid.");
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!fields.TryAdd(property.Name, property.Value)) throw new InvalidDataException("D365 application checklist audit is invalid.");
        string? timestampText = fields.TryGetValue("recordedAtUtc", out JsonElement rawTime) && rawTime.ValueKind == JsonValueKind.String
            ? rawTime.GetString()
            : null;
        bool explicitUtcOffset = timestampText is not null &&
            (timestampText.EndsWith('Z') || timestampText.EndsWith("+00:00", StringComparison.Ordinal));
        if (fields.Count != 4 || !fields.TryGetValue("eventId", out JsonElement eventIdValue) ||
            eventIdValue.ValueKind != JsonValueKind.String || eventIdValue.GetString() is not { } eventId ||
            !fields.TryGetValue("revision", out JsonElement revisionValue) ||
            revisionValue.ValueKind != JsonValueKind.Number || !revisionValue.TryGetInt32(out int revision) || revision <= 0 ||
            !fields.TryGetValue("operatorLineUserId", out JsonElement operatorValue) || operatorValue.ValueKind != JsonValueKind.String ||
            !explicitUtcOffset || !DateTimeOffset.TryParse(timestampText, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset recordedAt) ||
            recordedAt.Offset != TimeSpan.Zero)
            throw new InvalidDataException("D365 application checklist audit is invalid.");
        try { return new VerificationAudit(eventId, revision, operatorValue.GetString()!, recordedAt); }
        catch (ArgumentException exception) { throw new InvalidDataException("D365 application checklist audit is invalid.", exception); }
    }

    /// <summary>依固定三項選擇目前核驗 audit，不以未知代碼回退至其他欄位。</summary>
    private static VerificationAudit? GetAudit(VerificationChecklist checklist, VerificationItem item) => item switch
    {
        VerificationItem.IdentityAndName => checklist.IdentityAudit,
        VerificationItem.PublicPhoneCallback => checklist.CallbackAudit,
        VerificationItem.AuthorizedRepresentative => checklist.RepresentativeAudit,
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };

    /// <summary>將已核定選項值明確反向映射；未知 D365 值不得猜測成任何流程狀態。</summary>
    private static ApplicationStatus FromChoice(int value) => value switch
    {
        100000000 => ApplicationStatus.Draft,
        100000001 => ApplicationStatus.Submitted,
        100000002 => ApplicationStatus.UnderReview,
        100000003 => ApplicationStatus.Approved,
        100000004 => ApplicationStatus.Rejected,
        100000005 => ApplicationStatus.Withdrawn,
        100000006 => ApplicationStatus.Activated,
        _ => throw new InvalidDataException("D365 application status is unknown.")
    };

    /// <summary>只允許已核對過的唯一資料列讀取具名必要欄位，避免 SDK 自動轉型掩蓋 schema drift。</summary>
    private static T Required<T>(Entity entity, string attribute) =>
        entity.Attributes.TryGetValue(attribute, out var value) && value is T typed
            ? typed
            : throw new InvalidDataException("D365 application required field is missing or malformed.");

    /// <summary>選填欄位只接受精確預期型別；存在但型別錯誤時不能當成空值發布。</summary>
    private static T? Optional<T>(Entity entity, string attribute) where T : class =>
        !entity.Attributes.TryGetValue(attribute, out var value) || value is null
            ? null
            : value is T typed ? typed : throw new InvalidDataException("D365 application optional field is malformed.");

    /// <summary>DateTime 是值型別，使用獨立 overload 驗欄位 presence 與型別。</summary>
    private static DateTime RequiredDateTime(Entity entity, string attribute) =>
        entity.Attributes.TryGetValue(attribute, out var value) && value is DateTime typed
            ? typed
            : throw new InvalidDataException("D365 application required field is missing or malformed.");

    /// <summary>WholeNumber 是值型別；舊列欄位缺漏可保留 null，新送件欄位由 Core 強制提供。</summary>
    private static int? OptionalInt32(Entity entity, string attribute) =>
        !entity.Attributes.TryGetValue(attribute, out var value) || value is null
            ? null
            : value is int typed ? typed : throw new InvalidDataException("D365 application optional field is malformed.");

    /// <summary>DateTime 可選欄位只能缺席或有精確 DateTime 型別，其他型別不能被解讀成沒有 audit。</summary>
    private static DateTime? OptionalDateTime(Entity entity, string attribute) =>
        !entity.Attributes.TryGetValue(attribute, out var value) || value is null
            ? null
            : value is DateTime typed ? typed : throw new InvalidDataException("D365 application optional time is malformed.");

    /// <summary>選填空值不寫入 Entity，避免將空字串與未設定混為同一資料語意。</summary>
    private static void SetOptional(Entity entity, string attribute, string? value)
    {
        if (value is not null) entity[attribute] = value;
    }

    /// <summary>只接受已設定且在核定欄位長度內的產品代碼，不用 request 決定它。</summary>
    private static void ValidateProduct(string product)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(product);
        if (product.Length > 32) throw new ArgumentException("Product is invalid.", nameof(product));
    }

    /// <summary>僅識別平台經確認的 alternate-key duplicate error codes，其他 SDK fault 保留原樣。</summary>
    private static bool IsDuplicateKey(int? errorCode) => errorCode == DuplicateKeyModern || errorCode == DuplicateKeyLegacy;
}
