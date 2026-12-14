/*
檔案整體說明
目的與定位：在 goodshepherd20 的 F12 同步父交易中，補上回合核准以外的執行證據。組合根每次建立一份，
先由 F12RoundGrantReader 驗 WhoAmI 與正式核准列，本檔再核對當前動詞的正式繫結、專用標記表 Read 權限、
操作者有效權限、四表並行及八把 Active 鍵。未取得獨立部署驗收與回收清冊來源時，全部動詞拒絕執行。
主要流程：只有驗收成功的同一授權可取 Windows 同機觀察值；回收只允許原清理動詞依已封存的原案清冊查證。
使用邊界與維護：禁止以組織級保留表讀權替代專用權限。標記表與權限名稱是待部署核實的候選，不能單靠名稱、呼叫參數或靜態資料授權。
SDK、逾時及交易由平台持有，當次呼叫至多一次雙列查詢、一次操作者權限及十三次發布讀回。查證資料只在
當次堆疊及單次父物件內存活，無共用狀態、背景工作與重試。SDK 故障直接向外拋，由父交易回滾。
驗證以合成 SDK 注入錯綁、權限不足、索引漂移及逾時，獨立驗收與原清冊仍須由伺服器端提供。
*/
using System;
using System.Collections.Generic;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.F12.Plugins;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>
/// 同次父動作專用的獨立驗收與回收權威。只有受控伺服器組合根能提供，
/// 不得從 SDK 輸入、共享變數或操作者自行填寫的驗收結果取得。
/// </summary>
internal interface IF12RuntimeAuthority
{
    /// <summary>依正式主鍵重驗核准組件、執行者最小權限、非管理員與拒絕對照、同步守門及回滾證據，並確認原回合可查清冊。</summary>
    bool VerifyExecution(IPluginExecutionContext context, F12Authorization authorization, Guid api, Guid plugin, Guid privilege);

    /// <summary>以核定的原始配發清冊逐鍵查證同回合僅剩此帳戶，查證失敗不得發出刪除。</summary>
    bool PrepareAccountRemoval(F12Reservation reservation, F12Account account);

    /// <summary>完整驗證清理後的原正式資料與資源基線，未完成時必須阻止退休。</summary>
    bool CleanupMatchesBaseline(F12Reservation reservation);
}

/// <summary>每個根交易只接受一次執行驗證，避免舊成功結果被另一回合借用。平台擁有 SDK 及上下文。</summary>
internal sealed class F12RuntimeEvidence : IF12RuntimeEvidence
{
    private const string Marker = "new_f12execute";
    private const string ExecutePrivilege = "prvReadnew_f12execute";
    private readonly IOrganizationService service;
    private readonly IPluginExecutionContext root;
    private readonly IF12RuntimeAuthority? authority;
    private F12Authorization? verified;
    private bool attempted;

    /// <summary>只借用該次管線的服務與驗收者，缺少後者時拒絕所有操作，禁止自行建立替代身分。</summary>
    internal F12RuntimeEvidence(IOrganizationService service, IPluginExecutionContext context, IF12RuntimeAuthority? authority = null)
    {
        this.service = service;
        root = context;
        this.authority = authority;
    }

    /// <summary>依已核准回合、真實同步管線和獨立授權取證。查證失敗或再次進入即撤銷本物件的後續資格。</summary>
    public bool IsReady(IPluginExecutionContext context, F12Authorization authorization)
    {
        verified = null;
        if (attempted)
            return false;
        attempted = true;
        if (authority is null || !ReferenceEquals(context, root) ||
            root.OrganizationId != F12Organization.Id || root.OrganizationName != F12Organization.Name ||
            root.OrganizationId != authorization.OrganizationId || root.OrganizationName != authorization.OrganizationName ||
            authorization.Round == Guid.Empty || authorization.Operator == Guid.Empty || authorization.Operator != root.InitiatingUserId ||
            root.UserId == Guid.Empty || root.UserId == authorization.Operator || root.CorrelationId == Guid.Empty ||
            !root.IsInTransaction || root.Depth != 1 || root.Mode != 0 || root.Stage != 30 || root.ParentContext is not null ||
            root.MessageName is not ("new_F12ReserveAccount" or F12ParentRequest.CreateMessage or "new_F12ConfirmReservedAccount"
                or "new_F12BeginReservedCleanup" or "new_F12FinishReservedCleanup"))
            return false;

        if (!ReadBinding(out var api, out var plugin) || !HasExecutePrivilege(authorization.Operator, out var privilege) ||
            !PublishedStorageMatches() || !authority.VerifyExecution(root, authorization, api, plugin, privilege))
            return false;

        verified = authorization;
        return true;
    }

    /// <summary>只允許已通過當次驗收的父交易取得執行節點觀察值，與已提交時鐘錨點的比對由交易負責。</summary>
    public F12ClockObservation ObserveClock(F12Authorization authorization) =>
        verified is not null && verified == authorization
            ? F12WindowsClock.Observe()
            : throw new InvalidOperationException("GS2_F12_RUNTIME_REJECTED");

    /// <summary>正式交易已核對當次帳戶讀回與版本，仍須原回合權威證明相依項已清乾淨，才能進行精確刪除。</summary>
    public bool PrepareAccountRemoval(F12Reservation reservation, F12Account account) =>
        CanFinish(reservation) && reservation.State == F12State.Cleaning && reservation.Account?.Id == account.Id &&
        account.Id != Guid.Empty && account.ReservationId == reservation.Id && account.ApplicationId == reservation.Scope.ApplicationId &&
        account.Code == reservation.Scope.Code && authority?.PrepareAccountRemoval(reservation, account) == true;

    /// <summary>原案清理或退休重播皆需重新查證基線，不能只用帳戶不存在來判定。</summary>
    public bool CleanupMatchesBaseline(F12Reservation reservation) =>
        CanFinish(reservation) && reservation.State is F12State.Cleaning or F12State.Retired &&
        authority?.CleanupMatchesBaseline(reservation) == true;

    /// <summary>將清冊查詢限制於本次已驗收的清理結案動詞與正式保留操作。</summary>
    private bool CanFinish(F12Reservation row) =>
        verified is not null && verified == row.Authorization && root.MessageName == "new_F12FinishReservedCleanup" &&
        row.Id != Guid.Empty && row.CleanupOperation != Guid.Empty;

    /// <summary>只接受唯一的全域父動作，禁止額外處理步驟。外掛主鍵仍交由獨立驗收者核對核准組件。</summary>
    private bool ReadBinding(out Guid api, out Guid plugin)
    {
        api = plugin = Guid.Empty;
        var query = new QueryExpression("customapi")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("uniquename", "bindingtype", "isfunction", "allowedcustomprocessingsteptype",
                "executeprivilegename", "plugintypeid")
        };
        query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, root.MessageName);
        var rows = service.RetrieveMultiple(query);
        if (rows is not { MoreRecords: false, Entities.Count: 1 } ||
            rows.Entities[0] is not { LogicalName: "customapi" } row || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>("uniquename") != root.MessageName ||
            row.GetAttributeValue<OptionSetValue>("bindingtype")?.Value != 0 ||
            row.GetAttributeValue<OptionSetValue>("allowedcustomprocessingsteptype")?.Value != 0 ||
            row.GetAttributeValue<bool?>("isfunction") != false ||
            row.GetAttributeValue<string>("executeprivilegename") != ExecutePrivilege ||
            row.GetAttributeValue<EntityReference>("plugintypeid") is not { LogicalName: "plugintype" } type ||
            type.Id == Guid.Empty)
            return false;

        api = row.Id;
        plugin = type.Id;
        return true;
    }

    /// <summary>從固定標記表的發布權限取得唯一 Read 正式 ID，再查核原操作者具有同一組織級權限。</summary>
    private bool HasExecutePrivilege(Guid subject, out Guid privilege)
    {
        privilege = Guid.Empty;
        if (ReadTable(Marker, EntityFilters.Privileges)?.Privileges is not { Length: > 0 and <= 64 } candidates)
            return false;
        foreach (var candidate in candidates)
        {
            if (candidate is null || candidate.PrivilegeId == Guid.Empty)
                return false;
            if (candidate.PrivilegeType != PrivilegeType.Read)
                continue;
            if (privilege != Guid.Empty || candidate.Name != ExecutePrivilege)
                return false;
            privilege = candidate.PrivilegeId;
        }
        if (privilege == Guid.Empty ||
            service.Execute(new RetrieveUserPrivilegesRequest { UserId = subject }) is not RetrieveUserPrivilegesResponse response ||
            !response.Results.TryGetValue("RolePrivileges", out var value) || value is not RolePrivilege[] { Length: > 0 and <= 50000 } grants)
            return false;

        var found = false;
        foreach (var grant in grants)
        {
            if (grant is null || grant.PrivilegeId == Guid.Empty)
                return false;
            found |= grant.PrivilegeId == privilege && grant.Depth == PrivilegeDepth.Global;
        }
        return found;
    }

    /// <summary>四表均須支援樂觀並行。鍵使用專用發布查詢，避免實體投影遺漏索引，所有正式識別不得重複。</summary>
    private bool PublishedStorageMatches()
    {
        var ids = new HashSet<Guid>();
        return Table("account") &&
            Key("account", "new_ak_tenant", "new_tenantcode") &&
            Key("account", "new_ak_tenantapplication", "new_applicationid") &&
            Key("account", "new_ak_f12protectedcode", "new_f12protectedcode") &&
            Table("new_f12reservation") &&
            Key("new_f12reservation", "new_ak_f12app", "new_applicationguid") &&
            Key("new_f12reservation", "new_ak_f12code", "new_code") &&
            Key("new_f12reservation", "new_ak_f12reservationop", "new_reserveoperation") &&
            Table("new_f12roundgrant") &&
            Key("new_f12roundgrant", "new_ak_f12roundgrant_application", "new_applicationguid") &&
            Table("new_f12clockauthority") &&
            Key("new_f12clockauthority", "new_ak_f12clockauthority", "new_name");

        bool Table(string table) =>
            ReadTable(table, EntityFilters.Entity) is { IsOptimisticConcurrencyEnabled: true, MetadataId: Guid id } && ids.Add(id);

        bool Key(string table, string name, string column)
        {
            var request = new RetrieveEntityKeyRequest { EntityLogicalName = table, LogicalName = name, RetrieveAsIfPublished = false };
            return service.Execute(request) is RetrieveEntityKeyResponse response &&
                response.Results.TryGetValue("EntityKeyMetadata", out var value) &&
                value is EntityKeyMetadata { MetadataId: Guid id, EntityKeyIndexStatus: EntityKeyIndexStatus.Active,
                    KeyAttributes: { Length: 1 } columns } key &&
                key.EntityLogicalName == table && key.LogicalName == name && columns[0] == column &&
                id != Guid.Empty && ids.Add(id);
        }
    }

    /// <summary>固定請求已發布投影，拒絕缺失、跨表及無正式識別的回應，SDK 例外必須離開整個父交易。</summary>
    private EntityMetadata? ReadTable(string table, EntityFilters filters)
    {
        var request = new RetrieveEntityRequest { LogicalName = table, EntityFilters = filters, RetrieveAsIfPublished = false };
        return service.Execute(request) is RetrieveEntityResponse response &&
            response.Results.TryGetValue("EntityMetadata", out var value) && value is EntityMetadata { MetadataId: Guid id } entity &&
            entity.LogicalName == table && id != Guid.Empty ? entity : null;
    }
}
