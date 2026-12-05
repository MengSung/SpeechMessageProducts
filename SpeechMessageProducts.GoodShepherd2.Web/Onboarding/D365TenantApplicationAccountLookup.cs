/*
 * 檔案整體說明
 * 目的與定位：實作 C-032、C-041 的教會帳戶建立及冪等查找，供開通審核、啟用與管理員邀請使用。
 * 主要流程：固定 Lookup 替代鍵以正式案件 EntityReference 查找。核准後先核對測試組織與已發布 Active 索引，再確認既有帳戶或送一次 Create。重複只查勝者，傳輸未知時由下一次原案件呼叫查回。建立流程只交付同案帳戶主鍵；付款與邀請另要求測試教會旗標。
 * 信任與隔離：呼叫端先驗證審核人與案件，程式再次核對核准稽核與測試組織。唯一鍵由資料庫執行；本轉接器不更新既有帳戶、不設定 F12 測試旗標、不接受使用者指定實體或租戶代碼，也不自動切換字串備案。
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
    public Task<Guid> EnsureTenantAsync(TenantApplication application, CancellationToken cancellationToken)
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

        return Task.FromResult(WithLease(service => CreateOrReadApprovedAccount(service, application, cancellationToken),
            cancellationToken));
    }

    /// <summary>在同一已驗組織的租約內讀回或提交。Create 回應不明時以原錯誤退出，下次仍先查同一案件。</summary>
    private static Guid CreateOrReadApprovedAccount(IOrganizationService service, TenantApplication application, CancellationToken ct)
    {
        RequireProvisioningCapability(service, ct);
        var existing = ReadAccount(service, application.Id, requireTestTenant: false, ct);
        if (existing is { } saved) return saved.AccountId;

        var row = new Entity(Account, Guid.NewGuid())
        {
            ["name"] = application.OrganizationName,
            ["new_product"] = GoodShepherd2Product.Name,
            ["new_istenant"] = new OptionSetValue(Yes),
            ["new_tenantcode"] = $"gs2-{application.Id:N}",
            [ApplicationLookup] = new EntityReference(Application, application.Id),
            ["new_lifecyclestatus"] = new OptionSetValue(PendingActivation)
        };
        ct.ThrowIfCancellationRequested();
        try
        {
            if (service.Create(row) != row.Id)
                throw new InvalidOperationException("The account creation returned a different identity.");
        }
        catch (FaultException<OrganizationServiceFault> duplicate)
            when (duplicate.Detail?.ErrorCode is DuplicateKey or DuplicateRecord)
        {
            // D365 9.1 可能以通用重複記錄回覆。只有同一案件 Lookup 能證實既有帳戶，查無時保留原例外。
            var winner = ReadAccount(service, application.Id, requireTestTenant: false, ct);
            if (winner is null) throw;
            return winner.Value.AccountId;
        }

        var created = ReadAccount(service, application.Id, requireTestTenant: false, ct);
        if (created?.AccountId != row.Id)
            throw new InvalidOperationException("The approved account could not be confirmed.");
        return row.Id;
    }

    /// <summary>驗證正式測試組織與唯一的已發布單欄鍵。拒絕組織錯配、未啟用索引及同名異形鍵。</summary>
    private static void RequireProvisioningCapability(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
        ct.ThrowIfCancellationRequested();
        if (organization?.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != TestOrganizationId)
            throw new InvalidOperationException("Tenant provisioning requires the approved test organization.");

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
        bool requireTestTenant, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new RetrieveRequest
        {
            Target = new EntityReference(Account, ApplicationLookup, new EntityReference(Application, applicationId)),
            ColumnSet = new ColumnSet(ApplicationLookup, "new_product", "new_istenant", "new_istesttenant", "statecode",
                "new_lifecyclestatus")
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
        if (response?.Entity is not { LogicalName: Account } row || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>(ApplicationLookup) is not { LogicalName: Application } reference ||
            reference.Id != applicationId || reference.KeyAttributes.Count != 0 ||
            row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
            (requireTestTenant && row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != Yes) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("Application account lookup returned an invalid record.");

        return (row.Id, row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == PendingSlot);
    }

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
