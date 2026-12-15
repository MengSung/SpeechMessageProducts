/*
檔案整體說明
目的與定位：為 F12 V2 父動作提供由本次同步平台服務驗證的 runtime authority，實作執行資格、帳戶刪除與清理基線查證。
主要流程：使用當次 Plugin Context 與借用的 OrganizationService，重驗 WhoAmI、實際執行者專用權限、已提交的獨立時鐘、原案核准列與保留列。刪除帳戶前核對同案／版本／代碼及未保留標記；退休前重新讀回保留列、確認原案仍核准並搜尋本案所有可能的帳戶殘留。
信任邊界與隔離：只接受固定 goodshepherd20 根同步交易；不接受輸入參數、SharedVariables、靜態狀態、外部 JSON 或 caller 宣稱的讀回。服務與 context 由平台擁有，authority 只在單次 Execute 內借用，不 Dispose、不快取、不建立背景工作或重試。
失敗與驗證：缺欄、重複、錯型、跨案、權限不足及資料庫錯誤均拒絕或原樣傳遞，讓平台回滾同一父交易。合成測試須證明錯誤 caller、時鐘、權限、原案、帳戶和殘留均 fail closed，並確認沒有額外連線或寫入。
*/
using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>只在單次根同步外掛執行內借用 D365 服務與上下文的正式 runtime authority。</summary>
internal sealed class F12DataverseRuntimeAuthority : IF12RuntimeAuthority
{
    private const string Organization = "goodshepherd20";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string ExecutePrivilege = "prvReadnew_f12execute";
    private const string Marker = "new_f12execute";

    private readonly IOrganizationService service;
    private readonly IPluginExecutionContext root;
    private readonly Func<F12ClockObservation> observeClock;

    /// <summary>保存當次平台借用參照，不取得連線所有權或保留任何跨交易狀態。</summary>
    internal F12DataverseRuntimeAuthority(IOrganizationService service, IPluginExecutionContext context)
        : this(service, context, F12WindowsClock.Observe)
    {
    }

    /// <summary>只供同組件合成測試注入時鐘觀察，不對外公開或從 Plugin Context 讀取。</summary>
    internal F12DataverseRuntimeAuthority(IOrganizationService service, IPluginExecutionContext context,
        Func<F12ClockObservation> observeClock)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        root = context ?? throw new ArgumentNullException(nameof(context));
        this.observeClock = observeClock ?? throw new ArgumentNullException(nameof(observeClock));
    }

    /// <summary>再次核對實際執行者、專用表權限與有效獨立時鐘，任何差異均拒絕本次父交易。</summary>
    public bool VerifyExecution(IPluginExecutionContext context, F12Authorization authorization,
        Guid api, Guid plugin, Guid privilege)
    {
        if (!ReferenceEquals(context, root) ||
            context.OrganizationName != Organization || context.OrganizationId != OrganizationId ||
            authorization.OrganizationName != Organization || authorization.OrganizationId != OrganizationId ||
            !context.IsInTransaction || context.Stage != 30 || context.Mode != 0 || context.Depth != 1 ||
            context.ParentContext is not null || context.CorrelationId == Guid.Empty || authorization.Round == Guid.Empty ||
            context.MessageName is not ("new_F12ReserveAccount" or F12ParentRequest.CreateMessage or
                "new_F12ConfirmReservedAccount" or "new_F12BeginReservedCleanup" or "new_F12FinishReservedCleanup") ||
            context.UserId == Guid.Empty || context.InitiatingUserId == Guid.Empty ||
            context.UserId == context.InitiatingUserId || authorization.Operator != context.InitiatingUserId ||
            api == Guid.Empty || plugin == Guid.Empty || privilege == Guid.Empty ||
            !MatchesRegisteredApi(context.MessageName, api, plugin) ||
            !HasGlobalPrivilege(context.UserId, privilege) ||
            !MatchesMarkerPrivilege(privilege) ||
            service.Execute(new WhoAmIRequest()) is not WhoAmIResponse caller ||
            caller.OrganizationId != OrganizationId || caller.UserId != context.UserId)
            return false;

        var anchor = F12ClockAuthority.ReadCommittedAnchor(service);
        _ = F12ClockAuthority.Read(anchor, observeClock());
        return true;
    }

    /// <summary>僅在同案回合仍有效、正式帳戶完全屬本案且未標為長期基準時允許精確刪除。</summary>
    public bool PrepareAccountRemoval(F12Reservation reservation, F12Account account)
    {
        if (!IsCurrentCleanup(reservation) || reservation.Account != account ||
            reservation.State != F12State.Cleaning || account.Id == Guid.Empty ||
            account.ReservationId != reservation.Id || account.ApplicationId != reservation.Scope.ApplicationId ||
            account.Code != reservation.Scope.Code || account.TestTenant != true ||
            !IsCurrentApprovedApplication(reservation))
            return false;

        var row = service.Retrieve("account", account.Id, new ColumnSet(
            "new_product", "new_tenantcode", "new_f12protectedcode", "new_applicationid",
            "new_istesttenant", F12AccountCreation.RehearsalBaseline, "versionnumber"));
        return row is { LogicalName: "account" } && row.Id == account.Id &&
            F12ReservationRowClaim.ValidVersion(row.RowVersion) &&
            row.RowVersion == account.Version &&
            row.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
            row.GetAttributeValue<string>("new_tenantcode") == reservation.Scope.Code &&
            row.GetAttributeValue<string>("new_f12protectedcode") == reservation.Scope.Code &&
            row.GetAttributeValue<EntityReference>("new_applicationid") is { LogicalName: "new_tenantapplication" } original &&
            original.Id == reservation.Scope.ApplicationId &&
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            (!row.Attributes.TryGetValue(F12AccountCreation.RehearsalBaseline, out var retained) || retained is null);
    }

    /// <summary>退休前重讀原核准與保留列，並確認原案、代碼或保護鍵沒有留下任何帳戶。</summary>
    public bool CleanupMatchesBaseline(F12Reservation reservation)
    {
        if (!IsCurrentCleanup(reservation) || reservation.State is not (F12State.Cleaning or F12State.Retired) ||
            !IsCurrentApprovedApplication(reservation))
            return false;

        var persisted = service.Retrieve(F12ReservationProjection.Table, reservation.Id,
            F12ReservationProjection.ReadColumnSet());
        if (F12ReservationProjection.Read(persisted) != reservation)
            return false;

        var query = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("accountid", "new_applicationid", "new_tenantcode", "new_f12protectedcode"),
        };
        query.Criteria.FilterOperator = LogicalOperator.Or;
        query.Criteria.AddCondition("new_applicationid", ConditionOperator.Equal, reservation.Scope.ApplicationId);
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, reservation.Scope.Code);
        query.Criteria.AddCondition("new_f12protectedcode", ConditionOperator.Equal, reservation.Scope.Code);
        var accounts = service.RetrieveMultiple(query);
        return accounts is { MoreRecords: false, Entities.Count: 0 };
    }

    /// <summary>只採用 D365 當下有效的 Global Read privilege，拒絕不存在、重複或不同執行者的授權。</summary>
    private bool HasGlobalPrivilege(Guid subject, Guid privilege)
    {
        if (service.Execute(new RetrieveUserPrivilegesRequest { UserId = subject }) is not RetrieveUserPrivilegesResponse response ||
            !response.Results.TryGetValue("RolePrivileges", out var raw) || raw is not RolePrivilege[] { Length: > 0 and <= 50000 } grants)
            return false;

        var matchCount = 0;
        foreach (var grant in grants)
        {
            if (grant is null || grant.PrivilegeId == Guid.Empty)
                return false;
            if (grant.PrivilegeId == privilege && grant.Depth == PrivilegeDepth.Global)
                matchCount++;
        }
        return matchCount == 1;
    }

    /// <summary>確認唯一已發布的標記實體含指定的系統 Read privilege，拒絕由其他表權限代替。</summary>
    private bool MatchesMarkerPrivilege(Guid privilege)
    {
        var request = new RetrieveEntityRequest
        {
            LogicalName = Marker,
            EntityFilters = EntityFilters.Privileges,
            RetrieveAsIfPublished = false,
        };
        if (service.Execute(request) is not RetrieveEntityResponse response ||
            response.Results.TryGetValue("EntityMetadata", out var raw) is false ||
            raw is not EntityMetadata { LogicalName: Marker, Privileges: { Length: > 0 and <= 64 } privileges })
            return false;

        var matches = 0;
        foreach (var candidate in privileges)
        {
            if (candidate is null || candidate.PrivilegeId == Guid.Empty)
                return false;
            if (candidate.Name == ExecutePrivilege && candidate.PrivilegeType == PrivilegeType.Read &&
                candidate.PrivilegeId == privilege)
                matches++;
        }
        return matches == 1;
    }

    /// <summary>以同一組織的正式 API 唯一名稱重新核對目前 plugin type 與 ExecutePrivilege 繫結。</summary>
    private bool MatchesRegisteredApi(string messageName, Guid expectedApi, Guid expectedPlugin)
    {
        if (string.IsNullOrWhiteSpace(messageName) || messageName.Length > 128)
            return false;
        var query = new QueryExpression("customapi")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("uniquename", "bindingtype", "isfunction",
                "allowedcustomprocessingsteptype", "executeprivilegename", "plugintypeid"),
        };
        query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, messageName);
        var rows = service.RetrieveMultiple(query);
        return rows is { MoreRecords: false, Entities.Count: 1 } &&
            rows.Entities[0] is { LogicalName: "customapi" } api && api.Id == expectedApi &&
            api.GetAttributeValue<string>("uniquename") == messageName &&
            api.GetAttributeValue<OptionSetValue>("bindingtype")?.Value == 0 &&
            api.GetAttributeValue<OptionSetValue>("allowedcustomprocessingsteptype")?.Value == 0 &&
            api.GetAttributeValue<bool?>("isfunction") == false &&
            api.GetAttributeValue<string>("executeprivilegename") == ExecutePrivilege &&
            api.GetAttributeValue<EntityReference>("plugintypeid") is { LogicalName: "plugintype" } type &&
            type.Id == expectedPlugin;
    }

    /// <summary>限同次根同步清理動詞與原回合，避免其他 F12 操作借用清理權限。</summary>
    private bool IsCurrentCleanup(F12Reservation reservation) =>
        root.OrganizationName == Organization && root.OrganizationId == OrganizationId &&
        root.IsInTransaction && root.Stage == 30 && root.Mode == 0 && root.Depth == 1 && root.ParentContext is null &&
        root.MessageName == "new_F12FinishReservedCleanup" && root.UserId != Guid.Empty &&
        root.InitiatingUserId == reservation.Authorization.Operator && reservation.Id != Guid.Empty &&
        reservation.Authorization.OrganizationName == Organization && reservation.Authorization.OrganizationId == OrganizationId &&
        reservation.Authorization.Round != Guid.Empty && reservation.Scope.ApplicationId != Guid.Empty &&
        reservation.CleanupOperation != Guid.Empty;

    /// <summary>在同一交易重新讀核准清冊及原案件版本，不以保留列本身替代原業務權威。</summary>
    private bool IsCurrentApprovedApplication(F12Reservation reservation)
    {
        var approval = F12RoundGrantReader.Read(service, root, reservation.Scope);
        if (approval is null || approval.Authorization != reservation.Authorization || approval.Scope != reservation.Scope)
            return false;

        var application = F12OriginalApplicationReader.Read(service, reservation.Authorization,
            reservation.Scope, approval);
        return application is not null && application.Id == reservation.Scope.ApplicationId &&
            application.Version == reservation.Scope.ApplicationVersion;
    }
}
