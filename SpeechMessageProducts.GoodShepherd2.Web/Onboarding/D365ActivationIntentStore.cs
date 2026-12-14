/*
 * 檔案整體說明
 * 目的與定位：將 G1-3 付款意圖映射到 goodshepherd20 已發布的 new_paymentintent 與兩個替代鍵。
 * 主要流程：每次先核對實際測試組織、固定產品和有效測試教會；以教會及啟用用途取得原意圖。
 * 首次以 SDK Create 建立由伺服器產生的唯一訂單，若資料庫拒重只讀回既有列。更新只送原主鍵及 RowVersion，
 * 保留原教會、訂單、金額和付款方式。CR-A-008 的新試用明填初始階段，歷史空值不補推。階段更新以原快照條件推進，
 * 首次保留綁卡同時標記付款未知，寫入後以原鍵讀回並驗證。任何終態後的更新一律拒絕。
 * 信任與隔離：只有產品已驗的教會及供應商證據可呼叫本轉接器。固定幣別與狀態欄位按 CR-A-005 映射。
 * 不接收請求本文、金鑰、權杖或付款頁。只有驗證相符的原單可附供應商診斷，再拒絕超長、疑似憑據或含付款資料的文字。
 * CR-A-020 只在新試用同筆建立時寫入 Host 核驗商戶與初始世代，舊意圖查詢不依賴新欄且不回填。
 * 資源與驗證：每操作只借用一個同步 SDK 租約，容器擁有 manager。檢查呼叫端取消後才啟動寫入；
 * 已送出的寫入先讀回才歸還，避免把取消誤報成未寫入。未知失敗保留原例外，故障租約淘汰，不跨請求保留資料。
 * 合成測試驗證鍵與欄位、跨產品及組織拒絕、CAS、結果確認和釋放。部署接線須有線 C 的實機守門與讀回證據。
 */
using System.Globalization;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using System.ServiceModel;
using System.Text.RegularExpressions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Payments.Diagnostics;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>在受控測試組織內讀取原付款意圖，並以正式鍵和版本維持跨主機唯一性。</summary>
internal sealed partial class D365ActivationIntentStore(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics,
    TimeProvider? clock = null, IConfiguration? configuration = null)
    : IActivationIntentStore, IActivationTrialStageStore
{
    private const string Table = "new_paymentintent";
    private const string Account = "account";
    private const string TenantField = "new_tenantid";
    private const string ProductField = "new_product";
    private const string PurposeField = "new_purpose";
    private const string OrderField = "new_merchantorderno";
    private const string AmountField = "new_amount";
    private const string StatusField = "new_intentstatus";
    private const string ModeField = "new_activationmode";
    private const string TrialStageField = "new_trialsubmissionstage";
    private const int Activation = 100000000;
    private const int Yes = 100000001;
    private const int MissingKey = unchecked((int)0x80060891);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);
    private const int ChangedVersion = unchecked((int)0x80060882);

    /// <summary>依已驗 test account 與啟用用途查找。只有 SDK 明確回鍵不存在時回空值。</summary>
    public Task<ActivationIntent?> FindByTenantAsync(Guid tenantId, CancellationToken ct) =>
        ExecuteAsync(service =>
        {
            RequireTestTenant(service, tenantId, ct);
            return ReadByTenant(service, tenantId);
        }, ct);

    /// <summary>依固定產品和原商戶訂單查找，重新核對列的教會仍屬本部署的有效測試帳戶。</summary>
    public Task<ActivationIntent?> FindByOrderAsync(string orderNumber, CancellationToken ct) =>
        ExecuteAsync(service =>
        {
            var orderKey = new KeyAttributeCollection
            {
                [ProductField] = GoodShepherd2Product.Name, [OrderField] = ValidOrder(orderNumber)
            };
            var saved = Read(service, orderKey);
            if (saved is null) return null;
            if (!string.Equals(saved.OrderNumber, orderNumber, StringComparison.Ordinal))
                throw new InvalidOperationException("The activation order does not match the lookup.");
            RequireTestTenant(service, saved.TenantId, ct);
            return saved;
        }, ct);

    /// <summary>只有首次建立可選擇付款方式。SDK Create 失去回應時，上層重試仍從同一教會鍵讀回。</summary>
    public Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency,
        ActivationPaymentMethod method, CancellationToken ct) =>
        ExecuteAsync(service =>
        {
            if (!ActivationService.IsValidAmount(amount) || currency != ActivationService.Currency)
                throw new ArgumentException("Activation amount or currency is invalid.");
            int mode = WriteMode(method);
            RequireTestTenant(service, tenantId, ct);
            var saved = ReadByTenant(service, tenantId);
            if (saved is not null) return saved;

            Guid id = Guid.NewGuid();
            string order = id.ToString("N");
            var row = new Entity(Table, id)
            {
                ["new_name"] = order,
                [TenantField] = new EntityReference(Account, tenantId),
                [ProductField] = GoodShepherd2Product.Name,
                [PurposeField] = new OptionSetValue(Activation),
                [OrderField] = order,
                [AmountField] = decimal.ToInt32(amount),
                [StatusField] = new OptionSetValue(WriteStatus(ActivationPaymentStatus.Pending)),
                [ModeField] = new OptionSetValue(mode)
            };
            Guid profile = Guid.Empty;
            if (method == ActivationPaymentMethod.TrialCardBinding)
            {
                if (configuration is null || !SinopacTrialMaintenanceGateway.TryReadSandboxProfileId(configuration, out profile))
                    throw new InvalidOperationException("試用原商戶設定未就緒。");
                D365TrialLifecycleStore.RequireOriginalBindingSchema(service, ct);
                row["new_originalpaymentprofileid"] = profile.ToString("D");
                row["new_trialgeneration"] = "0000000000000000001";
                row[TrialStageField] = new OptionSetValue((int)TrialSubmissionStage.NotSubmitted);
            }
            ct.ThrowIfCancellationRequested();
            try
            {
                if (service.Create(row) != id)
                    throw new InvalidOperationException("The activation intent creation returned a different identity.");
            }
            catch (FaultException<OrganizationServiceFault> exception)
                when (exception.Detail?.ErrorCode is DuplicateKey or DuplicateRecord)
            {
                // D365 9.1 的實機併發回 DuplicateRecord。只能依原教會和用途查證勝者，查無時保留原錯誤。
                if (ReadByTenant(service, tenantId) is { } winner) return winner;
                throw;
            }

            if (profile != Guid.Empty)
            {
                // 已送出建立後只以原主鍵讀回，不以更新補救缺值，也不以新訂單覆蓋未知建立結果。
                var binding = service.Retrieve(Table, id, new ColumnSet(TenantField, "new_originalpaymentprofileid", "new_trialgeneration"));
                if (binding.Id != id || binding.LogicalName != Table ||
                    binding.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: Account } account ||
                    account.Id != tenantId || binding.GetAttributeValue<string>("new_originalpaymentprofileid") != profile.ToString("D") ||
                    binding.GetAttributeValue<string>("new_trialgeneration") != "0000000000000000001")
                    throw new InvalidOperationException("無法確認試用原商戶或世代。");
            }
            var created = ReadByTenant(service, tenantId);
            if (created is null || created.Id != id || created.OrderNumber != order ||
                created.Amount != amount || created.Method != method ||
                (method == ActivationPaymentMethod.TrialCardBinding &&
                    (created.TrialStage is null || created.Status == ActivationPaymentStatus.Pending &&
                        created.TrialStage != TrialSubmissionStage.NotSubmitted)))
                throw new InvalidOperationException("The original activation order could not be confirmed.");
            return created;
        }, ct);

    /// <summary>比對原意圖快照後做一次條件更新。讀回發現已被別的操作推進時回空值，由服務查回勝出的原單。</summary>
    public Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
        ActivationPaymentEvidence? evidence, CancellationToken ct) =>
        ExecuteAsync<ActivationIntent?>(service =>
        {
            ArgumentNullException.ThrowIfNull(expected);
            RequireTestTenant(service, expected.TenantId, ct);
            var current = ReadByTenant(service, expected.TenantId);
            if (current != expected || !CanRecord(expected, status, evidence))
                return null;

            var update = new Entity(Table, expected.Id) { RowVersion = expected.Version };
            update[StatusField] = new OptionSetValue(WriteStatus(status));
            if (evidence is { Authenticated: true } && evidence.OrderNumber == expected.OrderNumber &&
                (!evidence.Amount.HasValue || evidence.Amount == expected.Amount) &&
                (evidence.Currency is null || evidence.Currency == expected.Currency))
            {
                CopyDiagnostic(update, "new_providerstatus", evidence.ProviderStatus, 50);
                CopyDiagnostic(update, "new_providercode", evidence.ProviderCode, 64);
                CopyDiagnostic(update, "new_providermessage", evidence.ProviderMessage, 2000);
            }
            if (evidence is { IsOriginalOrderQuery: true })
                update["new_lastqueriedon"] = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            ct.ThrowIfCancellationRequested();
            try
            {
                if (service.Execute(new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
                    is not UpdateResponse)
                    throw new InvalidOperationException("The activation update returned an invalid response.");
            }
            catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == ChangedVersion)
            {
                return null;
            }

            var updated = ReadByTenant(service, expected.TenantId);
            if (updated is null || updated != (expected with { Status = updated.Status, Version = updated.Version }) ||
                updated.Version == expected.Version)
                throw new InvalidOperationException("The activation outcome readback is inconsistent.");
            return updated.Status == status ? updated : null;
        }, ct);

    /// <summary>暫態允許保留未知。成功須有明示幣別；已驗拒絕與查詢取消核對原單身分即可。</summary>
    private static bool CanRecord(ActivationIntent current, ActivationPaymentStatus status, ActivationPaymentEvidence? evidence)
    {
        if (current.Status == ActivationPaymentStatus.Pending)
            return current.Method == ActivationPaymentMethod.DirectPayment &&
                status == ActivationPaymentStatus.Unknown && evidence is null;
        if (current.Status != ActivationPaymentStatus.Unknown) return false;
        if (status == ActivationPaymentStatus.Unknown) return true;
        if (current.Method == ActivationPaymentMethod.TrialCardBinding && current.TrialStage != TrialSubmissionStage.OrderReserved)
            return false;
        bool sameOriginalOrder = evidence is { Authenticated: true } && evidence.Status == status &&
            evidence.OrderNumber == current.OrderNumber && evidence.Amount == current.Amount;
        return status switch
        {
            ActivationPaymentStatus.Succeeded => sameOriginalOrder && evidence!.Currency == current.Currency,
            ActivationPaymentStatus.Failed => sameOriginalOrder && evidence!.KnownRejection &&
                !string.IsNullOrWhiteSpace(evidence.ProviderStatus) && !string.IsNullOrWhiteSpace(evidence.ProviderCode),
            ActivationPaymentStatus.Cancelled => sameOriginalOrder && evidence!.IsOriginalOrderQuery,
            _ => false
        };
    }

    /// <summary>
    /// 推進同一筆試用的持久階段。呼叫端只有在 F10 驗證原綁卡後才可要求綁卡已確認。
    /// 比對失敗或較新狀態先完成時回空值，呼叫端只能讀回，不可憑目前結果再次送銀行建立。
    /// </summary>
    public Task<ActivationIntent?> TryAdvanceTrialStageAsync(ActivationIntent expected, TrialSubmissionStage next,
        CancellationToken ct) =>
        ExecuteAsync<ActivationIntent?>(service =>
        {
            ArgumentNullException.ThrowIfNull(expected);
            RequireTestTenant(service, expected.TenantId, ct);
            if (ReadByTenant(service, expected.TenantId) != expected ||
                expected.Method != ActivationPaymentMethod.TrialCardBinding ||
                !CanAdvanceTrialStage(expected, next))
                return null;

            var target = new Entity(Table, expected.Id) { RowVersion = expected.Version };
            target[TrialStageField] = new OptionSetValue((int)next);
            if (next == TrialSubmissionStage.BindingReserved)
                target[StatusField] = new OptionSetValue(WriteStatus(ActivationPaymentStatus.Unknown));
            ct.ThrowIfCancellationRequested();
            try
            {
                if (service.Execute(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
                    is not UpdateResponse)
                    throw new InvalidOperationException("The trial stage update returned an invalid response.");
            }
            catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == ChangedVersion)
            {
                return null;
            }

            var saved = ReadByTenant(service, expected.TenantId);
            if (saved is null || saved.Version == expected.Version ||
                saved != (expected with { Status = saved.Status, TrialStage = saved.TrialStage, Version = saved.Version }))
                throw new InvalidOperationException("The trial stage readback is inconsistent.");
            return saved.Status == ActivationPaymentStatus.Unknown && saved.TrialStage == next ? saved : null;
        }, ct);

    /// <summary>只許依已發布順序推進。歷史空值缺權威階段，不能從任一已知狀態開始補寫。</summary>
    private static bool CanAdvanceTrialStage(ActivationIntent current, TrialSubmissionStage next) =>
        (current.Status, current.TrialStage, next) switch
        {
            (ActivationPaymentStatus.Pending, TrialSubmissionStage.NotSubmitted, TrialSubmissionStage.BindingReserved) => true,
            (ActivationPaymentStatus.Unknown, TrialSubmissionStage.BindingReserved, TrialSubmissionStage.BindingConfirmed) => true,
            (ActivationPaymentStatus.Unknown, TrialSubmissionStage.BindingConfirmed, TrialSubmissionStage.OrderReserved) => true,
            _ => false
        };

    /// <summary>只使用正式教會查閱及用途鍵，並核對回傳資料的教會識別，避免跨範圍接受資料。</summary>
    private static ActivationIntent? ReadByTenant(IOrganizationService service, Guid tenantId)
    {
        var key = new KeyAttributeCollection
        {
            [TenantField] = new EntityReference(Account, tenantId), [PurposeField] = new OptionSetValue(Activation)
        };
        var row = Read(service, key);
        if (row is not null && row.TenantId != tenantId)
            throw new InvalidOperationException("Invalid activation tenant readback.");
        return row;
    }

    /// <summary>經正式替代鍵取得最少欄位，重驗產品、用途、狀態、金額、主鍵及列版本後才交付不可變快照。</summary>
    private static ActivationIntent? Read(IOrganizationService service, KeyAttributeCollection key)
    {
        Entity? row;
        try
        {
            row = (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(Table, key),
                ColumnSet = new ColumnSet(TenantField, ProductField, PurposeField, OrderField, AmountField, StatusField,
                    ModeField, TrialStageField, "versionnumber")
            }) as RetrieveResponse)?.Entity;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == MissingKey)
        {
            return null;
        }

        if (row is not { LogicalName: Table } || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>(ProductField) != GoodShepherd2Product.Name ||
            row.GetAttributeValue<OptionSetValue>(PurposeField)?.Value != Activation ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: Account } tenant || tenant.Id == Guid.Empty ||
            row.GetAttributeValue<string>(OrderField) is not { } order || !Guid.TryParseExact(order, "N", out var orderId) || orderId != row.Id ||
            !row.TryGetAttributeValue<int>(AmountField, out int amount) || !ActivationService.IsValidAmount(amount))
            throw new InvalidOperationException("Invalid activation intent readback.");

        string? version = row.RowVersion;
        if (version is null && row.TryGetAttributeValue<long>("versionnumber", out long number))
            version = number.ToString(CultureInfo.InvariantCulture);
        if (version is null || !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) || parsed <= 0)
            throw new InvalidOperationException("The activation intent has no usable record version.");

        var method = ReadMode(row.GetAttributeValue<OptionSetValue>(ModeField)?.Value);
        var status = ReadStatus(row.GetAttributeValue<OptionSetValue>(StatusField)?.Value);
        return new ActivationIntent(row.Id, tenant.Id, ValidOrder(order), amount, ActivationService.Currency, status, version, method)
        {
            TrialStage = ReadTrialStage(row.GetAttributeValue<OptionSetValue>(TrialStageField), method, status)
        };
    }

    /// <summary>保持歷史空值，並拒絕直接付款含階段或試用階段與付款狀態矛盾的讀回。</summary>
    private static TrialSubmissionStage? ReadTrialStage(OptionSetValue? saved, ActivationPaymentMethod method,
        ActivationPaymentStatus status)
    {
        if (saved is null) return null;
        var stage = (TrialSubmissionStage)saved.Value;
        if (method != ActivationPaymentMethod.TrialCardBinding || !Enum.IsDefined(stage) ||
            (stage == TrialSubmissionStage.NotSubmitted) != (status == ActivationPaymentStatus.Pending) ||
            (stage is TrialSubmissionStage.BindingReserved or TrialSubmissionStage.BindingConfirmed &&
                status != ActivationPaymentStatus.Unknown))
            throw new InvalidOperationException("Invalid saved trial stage.");
        return stage;
    }

    /// <summary>不讓非本產品、已停用或非 F12 測試教會存取啟用金流資料。</summary>
    private static void RequireTestTenant(IOrganizationService service, Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty) throw new ArgumentException("A verified test tenant is required.", nameof(tenantId));
        var row = service.Retrieve(Account, tenantId, new ColumnSet(ProductField, "statecode", "new_istenant", "new_istesttenant"));
        if (row is not { LogicalName: Account } || row.Id != tenantId ||
            row.GetAttributeValue<string>(ProductField) != GoodShepherd2Product.Name ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != Yes)
            throw new InvalidOperationException("Activation requires a current test tenant.");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>借用單一租約，先對實際 SDK 組織進行權威核身。次要清理錯誤不覆蓋原例外。</summary>
    private Task<TResult> ExecuteAsync<TResult>(Func<IOrganizationService, TResult> execute, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            var service = lease.Service;
            if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse response ||
                response.Detail is not { UniqueName: "goodshepherd20" } detail ||
                detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
                throw new InvalidOperationException("Activation requires the approved test organization.");
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(execute(service));
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { _ = diagnostics.Report(cleanup, "GoodShepherd2.ActivationIntent.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                _ = diagnostics.Report(cleanup, "GoodShepherd2.ActivationIntent.Release");
            }
        }
    }

    /// <summary>只保留可安全原樣保存的供應商文字，缺值與敏感內容都不得覆蓋既有診斷。</summary>
    private static void CopyDiagnostic(Entity row, string field, string? value, int limit)
    {
        if (value is { Length: > 0 } && value.Length <= limit && !value.Any(char.IsControl) &&
            !SensitiveDiagnostic().IsMatch(value) &&
            PaymentDiagnosticsSanitizer.Sanitize(new Dictionary<string, string> { [field] = value })[field] == value)
            row[field] = value;
    }

    /// <summary>拒絕付款導向、憑據欄位及疑似憑據的長字串，避免將部分遮罩的銀行機密寫入稽核。</summary>
    [GeneratedRegex(@"https?://|www\.|@|[a-z0-9_+/=-]{24,}|(?:token|OTP|CVV|CVC|CardNo|password|secret|key)\s*[:=：]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SensitiveDiagnostic();

    /// <summary>原始訂單由本資料層產生，必須可無損查回，不接受替代拼寫或外部任意字串。</summary>
    private static string ValidOrder(string order) =>
        Guid.TryParseExact(order, "N", out var id) && id != Guid.Empty && order == id.ToString("N")
            ? order : throw new ArgumentException("Invalid activation order number.", nameof(order));

    /// <summary>參照發布讀回填入兩種正式啟用方式，禁止未知付款方式建立。</summary>
    private static int WriteMode(ActivationPaymentMethod mode) => mode switch
    {
        ActivationPaymentMethod.TrialCardBinding => 100000000,
        ActivationPaymentMethod.DirectPayment => 100000001,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>只接受 CR-A-005 已發布的兩個選項值，遇到未知資料停止恢復付款。</summary>
    private static ActivationPaymentMethod ReadMode(int? mode) => mode switch
    {
        100000000 => ActivationPaymentMethod.TrialCardBinding,
        100000001 => ActivationPaymentMethod.DirectPayment,
        _ => throw new InvalidOperationException("Invalid saved activation mode.")
    };

    /// <summary>把產品狀態對應至已讀回的五個選項，任何未定義值禁止寫入。</summary>
    private static int WriteStatus(ActivationPaymentStatus status) => status switch
    {
        ActivationPaymentStatus.Pending => 100000000,
        ActivationPaymentStatus.Unknown => 100000001,
        ActivationPaymentStatus.Succeeded => 100000002,
        ActivationPaymentStatus.Failed => 100000003,
        ActivationPaymentStatus.Cancelled => 100000004,
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    /// <summary>只把已定義的正式付款狀態交給 Core，避免未知選項被當成待重新付款。</summary>
    private static ActivationPaymentStatus ReadStatus(int? status) => status switch
    {
        100000000 => ActivationPaymentStatus.Pending,
        100000001 => ActivationPaymentStatus.Unknown,
        100000002 => ActivationPaymentStatus.Succeeded,
        100000003 => ActivationPaymentStatus.Failed,
        100000004 => ActivationPaymentStatus.Cancelled,
        _ => throw new InvalidOperationException("Invalid saved activation status.")
    };
}
