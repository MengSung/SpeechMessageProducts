/*
檔案整體說明
目的與定位：提供 G1-6 權限管理的角色及會友指派清單，供管理中心以正式識別顯示既有狀態。
主要功能與流程：伺服器決定組織及教會，確認有效會友、角色歸屬、唯一正式識別與已知旗標。
指派按指定會友查詢，核對角色及會友兩端屬於同一教會，才發布不含 SDK 參照的唯讀資料。
候選建成後重驗操作者歸屬，避免查詢期間轉籍仍收到原教會的資料。回應禁止快取，失敗不發布部分清單。
使用邊界與維護：LIFF 與 F8 是授權入口，當次同步 SDK 由 Host 租約擁有。取消先等待
SDK 返回，故障由共用診斷處理。此檔不保留租戶資料或背景資源。
*/
using System.Collections.ObjectModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>只有已核對的教會級 F8 角色可發布至管理中心。</summary>
internal static class RoleEndpoints
{
    /// <summary>註冊固定同源路由，所有讀取須先經官方 LIFF 身分驗證。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/gs2/admin/settings/roles",
            (Delegate)((HttpContext context) => ReadAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet("/api/gs2/admin/settings/roles/assignments",
            (Delegate)((HttpContext context) => ReadAssignmentsAsync(context,
                context.RequestServices.GetService<TenantSettingsHostService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>按已驗主體讀回角色清單，錯誤或權限不足時不發布候選。</summary>
    internal static async Task<IResult> ReadAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try { return Results.Ok(await service.ReadRolesAsync(actor, context.RequestAborted).ConfigureAwait(false)); }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>讀取本教會有效會友的角色指派，查詢參數的 Contact 只用來定位，不能提供授權。</summary>
    /// <param name="context">目前 HTTP 請求與 LIFF filter 驗過的主體。</param>
    /// <param name="service">當次設定服務，由 Host 容器持有。</param>
    /// <returns>完整指派清單或固定拒絕狀態，均禁止快取。</returns>
    internal static async Task<IResult> ReadAssignmentsAsync(HttpContext context, TenantSettingsHostService? service)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var target = context.Request.Query["contactId"];
        if (target.Count != 1 || !Guid.TryParseExact(target[0], "D", out var contactId) || contactId == Guid.Empty)
            return Results.BadRequest();
        try { return Results.Ok(await service.ReadRoleAssignmentsAsync(actor, contactId, context.RequestAborted).ConfigureAwait(false)); }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }
}

/// <summary>角色的唯讀顯示資料。正式 ID 是角色識別，名稱與旗標僅供已授權管理者查閱。</summary>
/// <param name="Id">來自 D365 的非空正式角色識別。</param>
/// <param name="Name">顯示名稱，可與其他角色相同。</param>
/// <param name="Code">同教會唯一的角色代碼。</param>
/// <param name="IsAdministrator">來自已驗證角色的權威管理員旗標。</param>
/// <param name="IsActive">已發布角色目前是否有效。</param>
internal sealed record RoleDirectoryEntry(Guid Id, string Name, string Code, bool IsAdministrator, bool IsActive);

/// <summary>已核對會友及角色歸屬的只讀指派，輸出不包含主體或租約。</summary>
/// <param name="Id">正式指派資料列識別。</param>
/// <param name="RoleId">該教會正式角色識別。</param>
/// <param name="IsActive">指派及關聯角色是否均有效，目標會友已於讀取時重驗。</param>
internal sealed record RoleAssignmentDirectoryEntry(Guid Id, Guid RoleId, bool IsActive);

/// <summary>在已核對組織的借用 SDK 內取得單一教會角色，沒有跨請求狀態。</summary>
internal static class D365RoleDirectory
{
    /// <summary>已發布角色表與 F8 功能權限的固定名稱。</summary>
    internal const string EntityName = "new_role";
    /// <summary>既有指派表與 F8 功能權限的固定名稱。</summary>
    internal const string AssignmentEntityName = "new_roleassignment";
    private const int MaximumRoles = 256;

    /// <summary>在同一租約內驗證人員、指派與角色；只有所有正式鍵和教會歸屬一致時才發布。</summary>
    internal static IReadOnlyList<RoleAssignmentDirectoryEntry> ReadAssignments(IOrganizationService service, Actor actor,
        Guid contactId, CancellationToken cancellationToken) =>
        ReadAssignmentSnapshot(service, actor, contactId, cancellationToken).Assignments;

    /// <summary>以同一指派投影核對角色代碼及啟用旗標。角色未在該教會配置時不推定有小組權限。</summary>
    internal static (bool Administrator, bool GroupLeader) ReadActiveMenuRoles(IOrganizationService service, Actor actor,
        string groupLeaderCode, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupLeaderCode);
        var (assignments, roles) = ReadAssignmentSnapshot(service, actor, actor.ContactId, cancellationToken);
        var activeRoles = assignments.Where(assignment => assignment.IsActive).Select(assignment => roles[assignment.RoleId]);
        var administrator = false;
        var groupLeader = false;
        foreach (var role in activeRoles)
        {
            administrator |= role.IsAdministrator;
            groupLeader |= string.Equals(role.Code, groupLeaderCode, StringComparison.OrdinalIgnoreCase);
        }
        return (administrator, groupLeader);
    }

    /// <summary>在返回前重驗主體，為管理中心及宮格同步交付同次已核對的指派與角色索引。</summary>
    private static (IReadOnlyList<RoleAssignmentDirectoryEntry> Assignments, Dictionary<Guid, RoleDirectoryEntry> Roles)
        ReadAssignmentSnapshot(IOrganizationService service, Actor actor, Guid contactId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        var target = new Actor(contactId, actor.TenantId, actor.Product);
        if (actor.ContactId != contactId)
            D365TenantSettingsStore.VerifyActor(service, target);
        var roles = ReadRoles(service, actor.TenantId, cancellationToken).ToDictionary(role => role.Id);
        var query = new QueryExpression(AssignmentEntityName)
        {
            ColumnSet = new ColumnSet("new_contactid", "new_roleid", "statecode"),
            PageInfo = new PagingInfo { Count = MaximumRoles, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        query.AddOrder("new_roleassignmentid", OrderType.Ascending);
        cancellationToken.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumRoles)
            throw new InvalidOperationException("角色指派未回傳完整結果。");

        var ids = new HashSet<Guid>();
        var assignedRoles = new HashSet<Guid>();
        var assignments = new List<RoleAssignmentDirectoryEntry>(result.Entities.Count);
        foreach (var row in result.Entities)
        {
            if (row is not { LogicalName: AssignmentEntityName } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var owner } ||
                owner != contactId ||
                row.GetAttributeValue<EntityReference>("new_roleid") is not { LogicalName: EntityName, Id: var roleId } ||
                !roles.TryGetValue(roleId, out var role) || !assignedRoles.Add(roleId) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value is not (0 or 1))
                throw new InvalidOperationException("角色指派含無效或重複的權威資料。");
            assignments.Add(new RoleAssignmentDirectoryEntry(row.Id, roleId,
                role.IsActive && row.GetAttributeValue<OptionSetValue>("statecode").Value == 0));
        }

        // 任一主體在查詢期間停用或轉籍，完整候選也不得交給 HTTP 回應。
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, target);
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.ContactId != contactId)
            D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        return (assignments.AsReadOnly(), roles);
    }

    /// <summary>取得單頁完整清單前後重驗操作者。權威識別、代碼、歸屬或旗標不一致即停止發布。</summary>
    internal static IReadOnlyList<RoleDirectoryEntry> Read(IOrganizationService service, Actor actor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        var roles = ReadRoles(service, actor.TenantId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        return roles;
    }

    /// <summary>從已驗教會讀取角色純值，供角色清單與指派共同驗證。</summary>
    private static ReadOnlyCollection<RoleDirectoryEntry> ReadRoles(IOrganizationService service, Guid churchId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet("new_name", "new_code", "new_tenantid", "statecode", "new_isadmin"),
            PageInfo = new PagingInfo { Count = MaximumRoles, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.AddOrder("new_name", OrderType.Ascending);
        query.AddOrder("new_roleid", OrderType.Ascending);
        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumRoles)
            throw new InvalidOperationException("角色清單未回傳完整結果。");

        var ids = new HashSet<Guid>();
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roles = new List<RoleDirectoryEntry>(result.Entities.Count);
        foreach (var row in result.Entities)
        {
            if (row is not { LogicalName: EntityName } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } church ||
                church.Id != churchId ||
                row.GetAttributeValue<string>("new_name") is not { Length: <= 200 } name || string.IsNullOrWhiteSpace(name) ||
                row.GetAttributeValue<string>("new_code") is not { Length: <= 64 } code || string.IsNullOrWhiteSpace(code) ||
                !codes.Add(code) || row.GetAttributeValue<OptionSetValue>("statecode")?.Value is not (0 or 1) ||
                row.GetAttributeValue<OptionSetValue>("new_isadmin")?.Value is not (100000000 or 100000001))
                throw new InvalidOperationException("角色清單含無效或重複的權威資料。");
            roles.Add(new RoleDirectoryEntry(row.Id, name, code, row.GetAttributeValue<OptionSetValue>("new_isadmin").Value == 100000001,
                row.GetAttributeValue<OptionSetValue>("statecode").Value == 0));
        }
        return roles.AsReadOnly();
    }
}
