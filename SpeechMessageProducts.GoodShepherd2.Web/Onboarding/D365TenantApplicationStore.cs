/*
檔案整體說明
目的與定位：將 G1-1 Core TenantApplication port 映射到規劃書 `new_tenantapplication` 實體與 CR-A-001 欄位提案，不執行或修改任何 schema。
主要功能與流程：每項讀寫操作向 Host 擁有的 IDataverseConnectionManager 取得單次 lease，使用產品與 correlation/openGuard 精確條件查詢；Create 以正式 alternate key 原子新增。遇到 Dataverse duplicate-key fault 時，只在精確讀回唯一衝突列後分類成 correlation 或 openGuard 衝突，未知或多列狀態 fail closed。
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
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>以 Host 固定 GoodShepherd2 manager 實作 G1-1 application store，不保留 lease 或 request 狀態。</summary>
internal sealed class D365TenantApplicationStore(IDataverseConnectionManager manager) : ITenantApplicationStore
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

    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));

    /// <summary>依產品與 server correlation 查詢單筆正式資料列；不接受 caller userId 作為查詢範圍。</summary>
    public Task<TenantApplication?> FindByCorrelationIdAsync(string product, Guid correlationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProduct(product);
        if (correlationId == Guid.Empty) throw new ArgumentException("Correlation identifier is invalid.", nameof(correlationId));
        return ExecuteAsync(service => ReadUnique(service, new ConditionExpression("new_product", ConditionOperator.Equal, product),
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
            var row = ReadUnique(service,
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
                var byCorrelation = ReadUnique(service,
                    new ConditionExpression("new_product", ConditionOperator.Equal, application.Product),
                    new ConditionExpression("new_correlationid", ConditionOperator.Equal, application.CorrelationId.ToString("D")));
                cancellationToken.ThrowIfCancellationRequested();
                var byOpenGuard = ReadUnique(service,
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

    /// <summary>每次查詢持有自己的 SDK 投影，至多讀兩列；重複、分頁或缺正式 ID 時拒絕發布。</summary>
    private static TenantApplication? ReadUnique(IOrganizationService service, params ConditionExpression[] conditions)
    {
        var query = new QueryExpression(EntityName) { ColumnSet = new ColumnSet(ApplicationColumns), TopCount = 2 };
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
            ["new_consentversion"] = application.Consent.Version,
            ["new_consenton"] = application.Consent.AcceptedOnUtc,
            ["new_reviewversion"] = application.ReviewVersion is 1
                ? 1 : throw new InvalidDataException("New application review version must be one."),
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
        authorizedRepresentativeDeclared = checklist.AuthorizedRepresentativeDeclared
    });

    /// <summary>將 detached SDK projection 還原成 Core immutable model，並驗證各欄位型別與狀態映射。</summary>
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
        return new TenantApplication(entity.Id, product, correlationId, caseNumber,
            Required<string>(entity, "new_orgname"), Optional<string>(entity, "new_orgaddress"),
            OptionalInt32(entity, "new_estimatedmembercount"), taxId, registration,
            Required<string>(entity, "new_contactname"), Required<string>(entity, "new_contactphone"),
            Optional<string>(entity, "new_contactemail"), Required<string>(entity, "new_applicantlineid"),
            status, checklist, consent, expectedGuard,
            reviewVersion: OptionalInt32(entity, "new_reviewversion"));
    }

    /// <summary>只接受恰有三個固定欄位且值為 JSON boolean 的 checklist，拒絕額外或重複欄位。</summary>
    private static VerificationChecklist DeserializeChecklist(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("D365 application checklist is invalid.");
        var values = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !values.TryAdd(property.Name, property.Value.GetBoolean()))
                throw new InvalidDataException("D365 application checklist is invalid.");
        }
        if (values.Count != 3 || !values.TryGetValue("identityAndNameVerified", out var identity) ||
            !values.TryGetValue("publicPhoneCallbackVerified", out var phone) ||
            !values.TryGetValue("authorizedRepresentativeDeclared", out var representative))
            throw new InvalidDataException("D365 application checklist is incomplete.");
        return new VerificationChecklist(identity, phone, representative);
    }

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
