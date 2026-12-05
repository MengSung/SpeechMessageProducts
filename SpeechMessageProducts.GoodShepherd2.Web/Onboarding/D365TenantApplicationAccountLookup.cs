/*
 * 檔案整體說明
 * 目的與定位：實作 C-032、C-041 的教會帳戶建立及冪等查找，供開通審核、啟用與管理員邀請使用。
 * 主要流程：固定 Lookup 替代鍵以正式案件 EntityReference 查找。核准後先核對測試組織與已發布 Active 索引，再確認既有帳戶或送一次 Create。重複只查勝者，傳輸未知時由下一次原案件呼叫查回。建立流程只交付同案帳戶主鍵；付款與邀請另要求測試教會旗標；首次邀請先從 F3 配發帳戶讀回正式案件，再按原替代鍵驗反向關聯。
 * 信任與隔離：呼叫端先驗證審核人與案件，程式再次核對核准稽核與測試組織。CX-001 的測試輪次另需
 * F12 權威來源的同案、組織、產品、期限及無既有帳戶證據。測試只採已保留的 g101–g199 代碼。任何路徑均不
 * 更新既有帳戶、不設定 F12 測試旗標、不從瀏覽器選擇租戶代碼，也不切換到字串備案。
 * 資源與驗證：每次呼叫借用單一租約，查詢結束即歸還。只有明確查無替代鍵回傳空值。未知傳輸或讀回不符時要求淘汰租約，已確認的呼叫端取消不要求淘汰。
 * 次要清理故障交共用告警，保留原錯誤或原取消；只有歸還單獨失敗時也阻止交付帳戶。無背景工作或快取。合成 SDK 驗證兩個核准作業只生一列、重送不修改帳戶及故障清理。實機需線 C 發布讀回與 F12 交接。
 */
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>由 F12 受控入口驗證後傳入的測試輪次值，禁止從瀏覽器或 LINE 事件組裝。</summary>
/// <param name="OrganizationId">已驗證的固定測試組織正式主鍵。</param>
/// <param name="Product">保留的固定產品。</param>
/// <param name="ApplicationId">已讀回的本輪正式案件。</param>
/// <param name="TenantCode">F12 按線 A 的測試代碼範圍預先保留。</param>
/// <param name="ReservationId">本輪 F12 保留的正式識別，便於核對精確清冊。</param>
/// <param name="ExpiresAtUtc">保留過期時間，固定 UTC。</param>
/// <param name="AccountAbsentAtReservation">只有 F12 依案件及代碼均查無帳戶時才可設定。</param>
internal sealed record F12ApprovedAccountReservation(Guid OrganizationId, string Product, Guid ApplicationId,
    string TenantCode, Guid ReservationId, DateTimeOffset ExpiresAtUtc, bool AccountAbsentAtReservation);

/// <summary>依正式案件 Lookup 讀回或建立帳戶。案件身分及資料庫索引共同保障不同呼叫不會產生第二個帳戶。</summary>
internal sealed class D365TenantApplicationAccountLookup(IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics)
    : ITenantProvisioning
{
    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private const string ApplicationLookup = "new_applicationid";
    private const int AlternateKeyNotFound = unchecked((int)0x80060891);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);
    private const int Yes = 100000001;
    private const int PendingActivation = 100000001;
    private const int PendingSlot = 100000004;

    /// <summary>已交接的 goodshepherd20 組織主鍵。主機設定只能啟用相同組織，操作時仍核對 SDK 的正式身分。</summary>
    internal static readonly Guid TestOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只處理 ReviewService 已確認的核准案件；同一案件的併發建立由 D365 的 Active 替代鍵裁決。</summary>
    public Task<Guid> EnsureTenantAsync(TenantApplication application, CancellationToken cancellationToken) =>
        EnsureApprovedAccountAsync(application, null, cancellationToken);

    /// <summary>供核定 F12 輪次建立原案件帳戶。保留值只可由 F12 權威清冊取得，回傳識別由原清冊另行確認。</summary>
    internal Task<Guid> EnsureReservedTestTenantAsync(TenantApplication application, F12ApprovedAccountReservation reservation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        return EnsureApprovedAccountAsync(application, reservation, ct);
    }

    /// <summary>先驗合法核准案與選用 F12 保留，再借用經固定測試組織驗證的 SDK。</summary>
    private Task<Guid> EnsureApprovedAccountAsync(TenantApplication application, F12ApprovedAccountReservation? reservation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        cancellationToken.ThrowIfCancellationRequested();
        if (application.Id == Guid.Empty || application.Product != GoodShepherd2Product.Name ||
            application.Status != ApplicationStatus.Approved || !application.VerificationChecklist.IsComplete ||
            application.ReviewerContactId is not Guid reviewer || reviewer == Guid.Empty || !application.ReviewedAtUtc.HasValue ||
            application.ReviewVersion is not > 0 || application.RejectionReason is not null ||
            string.IsNullOrWhiteSpace(application.Version) || string.IsNullOrWhiteSpace(application.OrganizationName) ||
            application.OrganizationName.Length > 100 || application.OrganizationName.Any(char.IsControl))
            throw new InvalidOperationException("A confirmed tenant approval is required.");

        if (reservation is not null &&
            (reservation.OrganizationId != TestOrganizationId || reservation.Product != GoodShepherd2Product.Name ||
             reservation.ApplicationId != application.Id || !IsLaneATestCode(reservation.TenantCode) ||
             reservation.ReservationId == Guid.Empty || reservation.ExpiresAtUtc.Offset != TimeSpan.Zero ||
             !reservation.AccountAbsentAtReservation))
            throw new InvalidOperationException("The application test reservation is invalid.");

        RequireUnexpiredReservation(reservation);
        return Task.FromResult(WithLease(service => CreateOrReadApprovedAccount(service, application, reservation, cancellationToken),
            cancellationToken));
    }

    /// <summary>在同一已驗組織的租約內讀回或提交。Create 回應不明時以原錯誤退出，下次仍先查同一案件。</summary>
    private static Guid CreateOrReadApprovedAccount(IOrganizationService service, TenantApplication application,
        F12ApprovedAccountReservation? reservation, CancellationToken ct)
    {
        RequireProvisioningCapability(service, ct);
        var existing = ReadAccount(service, application.Id, requireTestTenant: false, ct, reservation?.TenantCode);
        if (existing is { } saved) return saved.AccountId;

        var row = new Entity(Account, Guid.NewGuid())
        {
            ["name"] = application.OrganizationName,
            ["new_product"] = GoodShepherd2Product.Name,
            ["new_istenant"] = new OptionSetValue(Yes),
            ["new_tenantcode"] = reservation?.TenantCode ?? $"gs2-{application.Id:N}",
            [ApplicationLookup] = new EntityReference(Application, application.Id),
            ["new_lifecyclestatus"] = new OptionSetValue(PendingActivation)
        };
        ct.ThrowIfCancellationRequested();
        RequireUnexpiredReservation(reservation);
        try
        {
            if (service.Create(row) != row.Id)
                throw new InvalidOperationException("The account creation returned a different identity.");
        }
        catch (FaultException<OrganizationServiceFault> duplicate)
            when (duplicate.Detail?.ErrorCode is DuplicateKey or DuplicateRecord)
        {
            // D365 9.1 可能以通用重複記錄回覆。只有同一案件 Lookup 能證實既有帳戶，查無時保留原例外。
            var winner = ReadAccount(service, application.Id, requireTestTenant: false, ct, reservation?.TenantCode);
            if (winner is null) throw;
            return winner.Value.AccountId;
        }

        var created = ReadAccount(service, application.Id, requireTestTenant: false, ct, reservation?.TenantCode);
        if (created?.AccountId != row.Id)
            throw new InvalidOperationException("The approved account could not be confirmed.");
        return row.Id;
    }

    /// <summary>選用的 F12 保留自首次核對至送出 Create 前都必須有效，期限比較使用伺服器 UTC。</summary>
    private static void RequireUnexpiredReservation(F12ApprovedAccountReservation? reservation)
    {
        if (reservation is not null && reservation.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The application test reservation has expired.");
    }

    /// <summary>只允許線 A 的正式四字元測試教會代碼，不接受其他線或彩排範圍。</summary>
    private static bool IsLaneATestCode(string? code) =>
        code is { Length: 4 } && code[0] == 'g' && code[1] == '1' &&
        char.IsAsciiDigit(code[2]) && char.IsAsciiDigit(code[3]) && code != "g100";

    /// <summary>驗證正式測試組織與唯一的已發布單欄鍵。拒絕組織錯配、未啟用索引及同名異形鍵。</summary>
    private static void RequireProvisioningCapability(IOrganizationService service, CancellationToken ct)
    {
        RequireTestOrganization(service, ct);

        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = Account, EntityFilters = EntityFilters.Entity | EntityFilters.Attributes, RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (response?.EntityMetadata is not { LogicalName: Account, Keys: { } keys } ||
            keys.Count(key => key.LogicalName == "new_ak_tenantapplication") != 1 ||
            !keys.Any(key => key.LogicalName == "new_ak_tenantapplication" &&
                key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes is [ApplicationLookup]))
            throw new InvalidOperationException("Tenant provisioning requires the published application lookup key.");
    }

    /// <summary>每次操作借用的 SDK 都須確認同一測試組織名稱與識別，才能接觸帳戶資料。</summary>
    private static void RequireTestOrganization(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
        ct.ThrowIfCancellationRequested();
        if (organization?.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != TestOrganizationId)
            throw new InvalidOperationException("Tenant provisioning requires the approved test organization.");
    }

    /// <summary>
    /// 從 F3 已確認的教會帳戶投影正式案件 Lookup。每次只借一個已驗組織的租約，讀回後先歸還，
    /// 再由首次邀請呼叫端用案件替代鍵反查該教會。缺 Lookup、異教會或測試旗標不符時拒絕。
    /// </summary>
    internal Guid RequireApplicationForTestAccount(Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (accountId == Guid.Empty)
            throw new ArgumentException("A verified test account identifier is required.", nameof(accountId));

        return WithLease(service =>
        {
            RequireTestOrganization(service, ct);
            var row = service.Retrieve(Account, accountId,
                new ColumnSet(ApplicationLookup, "new_product", "new_istenant", "new_istesttenant", "statecode"));
            ct.ThrowIfCancellationRequested();
            if (row.Id != accountId || !MatchesAccount(row, requireTestTenant: true) ||
                row.GetAttributeValue<EntityReference>(ApplicationLookup) is not { LogicalName: Application } reference ||
                reference.Id == Guid.Empty || reference.KeyAttributes.Count != 0)
                throw new InvalidOperationException("The test account has no confirmed application lookup.");
            return reference.Id;
        }, ct);
    }

    /// <summary>使用已授權案件主鍵查找唯一測試教會。未知的 SDK 例外及所有權不符都必須向上層報錯。</summary>
    internal Guid? FindByApplication(Guid applicationId, CancellationToken cancellationToken) =>
        FindAccountByApplication(applicationId, cancellationToken)?.AccountId;

    /// <summary>在同一查詢中讀回帳戶身分與已保存的候補狀態。舊資料缺生命週期欄位時不宣稱進入候補。</summary>
    internal (Guid AccountId, bool WaitingForSlot)? FindAccountByApplication(Guid applicationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (applicationId == Guid.Empty)
            throw new ArgumentException("A verified application identifier is required.", nameof(applicationId));

        return WithLease(service => ReadAccount(service, applicationId, requireTestTenant: true, cancellationToken),
            cancellationToken);
    }

    /// <summary>以當案正式參照讀回帳戶。只有已驗組織的核准建立流程可以辨識尚未由 F12 標記的帳戶。</summary>
    private static (Guid AccountId, bool WaitingForSlot)? ReadAccount(IOrganizationService service, Guid applicationId,
        bool requireTestTenant, CancellationToken ct, string? reservedCode = null)
    {
        ct.ThrowIfCancellationRequested();
        var request = new RetrieveRequest
        {
            Target = new EntityReference(Account, ApplicationLookup, new EntityReference(Application, applicationId)),
            ColumnSet = new ColumnSet(ApplicationLookup, "new_product", "new_istenant", "new_istesttenant", "statecode",
                "new_lifecyclestatus", "new_tenantcode")
        };
        RetrieveResponse? response;
        try
        {
            response = service.Execute(request) as RetrieveResponse;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == AlternateKeyNotFound)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
        ct.ThrowIfCancellationRequested();
        if (response?.Entity is not { } row || row.Id == Guid.Empty || !MatchesAccount(row, requireTestTenant) ||
            row.GetAttributeValue<EntityReference>(ApplicationLookup) is not { LogicalName: Application } reference ||
            reference.Id != applicationId || reference.KeyAttributes.Count != 0 ||
            (reservedCode is not null && row.GetAttributeValue<string>("new_tenantcode") != reservedCode))
            throw new InvalidOperationException("Application account lookup returned an invalid record.");

        return (row.Id, row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == PendingSlot);
    }

    /// <summary>統一檢查有效教會帳戶列的產品與測試旗標；測試讀取不接受一般帳戶。</summary>
    private static bool MatchesAccount(Entity row, bool requireTestTenant) =>
        row.LogicalName == Account && row.GetAttributeValue<string>("new_product") == GoodShepherd2Product.Name &&
        row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == Yes &&
        (!requireTestTenant || row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == Yes) &&
        row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;

    /// <summary>操作結束後先歸還租約才可交付結果。次要清理錯誤不覆蓋原始查詢、建立或取消。</summary>
    private T WithLease<T>(Func<IOrganizationService, T> operation, CancellationToken cancellationToken)
    {
        var lease = manager.Acquire(cancellationToken);
        Exception? primary = null;
        try
        {
            return operation(lease.Service);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.ApplicationAccountLookup.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.ApplicationAccountLookup.Release");
            }
        }
    }
}
