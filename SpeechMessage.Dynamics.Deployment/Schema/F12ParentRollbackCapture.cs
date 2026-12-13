/*
 * 檔案整體說明
 *
 * 目的與定位：在 F12 受控回滾驗收的前後，從獨立唯讀租約取得原案、核定列、保留及帳戶的提交版本。
 * 主要功能與流程：先比對測試組織、讀回身分及核定範圍，再讀各表的 Published 欄位與 Read 權限。
 * 必須有組織級可見範圍，才以固定原案、代碼與正式主鍵做四次有界查詢。完成後僅回傳版本指紋。
 * 使用邊界與維護：部署端維持同一驗收回合的排他窗口，負責選擇獨立租約與事後確認回滾已結束。
 * 不接受外部查詢、連線或組織路由；讀回端不要求擴權。此投影涵蓋父動作直接資料列，
 * 保留可先分配識別，帳戶尚未建立時將缺列納入指紋。若已存在帳戶，必須符合原保留、原案和保護碼。
 * 帳戶相依資源的清理仍由原清冊擁有者驗證。取證用服務須由可信部署端提供。
 * 生命週期與驗證：借用的服務由呼叫端釋放。資料列及 SDK 權限陣列限此次同步方法使用，
 * 不保留到外部、重試或背景工作。取消與 SDK 故障原樣向外，整體未完成時不產生快照。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Readback = SpeechMessage.Dynamics.Deployment.Schema.F12ParentRollbackReadback;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>以四個固定有界唯讀查詢保全同一合成案的提交版本，拒絕以權限過濾或缺頁推定無資料。</summary>
internal static class F12ParentRollbackCapture
{
    private const string Application = "new_tenantapplication";
    private const string Grant = "new_f12roundgrant";
    private const string Reservation = "new_f12reservation";
    private const string Account = "account";

    /// <summary>核實獨立讀回身分與組織後取得四表版本指紋。只有完整觀察才可交給同輪回滾驗證。</summary>
    internal static Readback.Snapshot Capture(IOrganizationService service, Readback.ApprovedRound round,
        Readback.ActionScope scope, Guid readerId, Guid leaseId, TimeProvider clock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (round.OrganizationId != F12ParentActionDeployment.Candidate().OrganizationId ||
            round.RoundId == Guid.Empty || !Readback.ValidScope(scope) || scope.CustomApiId == Guid.Empty ||
            round.Actions.Count(action => action.Action == scope.Action) != 1 || !round.Actions.Contains(scope) ||
            readerId == Guid.Empty || readerId == round.OperatorId || readerId == round.ExecutorId || leaseId == Guid.Empty)
            throw Invalid("readback scope");
        if (Execute<WhoAmIResponse>(service, new WhoAmIRequest(), ct) is not { } caller ||
            caller.OrganizationId != round.OrganizationId || caller.UserId != readerId)
            throw Invalid("readback identity");

        var application = Query(Application, LogicalOperator.And);
        application.Criteria.AddCondition("new_tenantapplicationid", ConditionOperator.Equal, scope.ApplicationId);
        var grant = Query(Grant, LogicalOperator.And, "new_applicationguid", "new_applicationversion", "new_code",
            "new_roundguid", "new_executorid", "new_operatorid", "statecode");
        grant.Criteria.AddCondition("new_applicationguid", ConditionOperator.Equal, scope.ApplicationId.ToString("D"));
        var reservation = Query(Reservation, LogicalOperator.Or, "new_applicationguid", "new_code", "new_roundguid", "new_accountguid");
        reservation.Criteria.AddCondition("new_applicationguid", ConditionOperator.Equal, scope.ApplicationId.ToString("N"));
        reservation.Criteria.AddCondition("new_code", ConditionOperator.Equal, scope.TenantCode);
        var account = Query(Account, LogicalOperator.Or, "new_applicationid", "new_tenantcode", "new_f12protectedcode");
        account.Criteria.AddCondition("new_applicationid", ConditionOperator.Equal, scope.ApplicationId);
        account.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, scope.TenantCode);
        account.Criteria.AddCondition("new_f12protectedcode", ConditionOperator.Equal, scope.TenantCode);
        RequireReadPrivileges(service, readerId, [application, grant, reservation, account], ct);

        var originalRow = ReadOne(service, application, ct);
        if (originalRow is null || originalRow.Id != scope.ApplicationId ||
            Version(originalRow).ToString(CultureInfo.InvariantCulture) != scope.ApplicationVersion)
            throw Invalid("original application");
        var grantRow = ReadOne(service, grant, ct);
        if (grantRow is null || grantRow.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            !MatchesGuid(grantRow, "new_applicationguid", scope.ApplicationId, "D") ||
            !MatchesGuid(grantRow, "new_roundguid", round.RoundId, "D") ||
            !MatchesGuid(grantRow, "new_executorid", round.ExecutorId, "D") ||
            !MatchesGuid(grantRow, "new_operatorid", round.OperatorId, "D") ||
            grantRow.GetAttributeValue<string>("new_code") != scope.TenantCode ||
            grantRow.GetAttributeValue<string>("new_applicationversion") != scope.ApplicationVersion.PadLeft(19, '0'))
            throw Invalid("original grant");
        var reservationRow = ReadOne(service, reservation, ct);
        Guid? accountId = null;
        if (reservationRow is not null)
        {
            if (!MatchesGuid(reservationRow, "new_applicationguid", scope.ApplicationId, "N") ||
                !MatchesGuid(reservationRow, "new_roundguid", round.RoundId, "N") ||
                reservationRow.GetAttributeValue<string>("new_code") != scope.TenantCode)
                throw Invalid("reservation scope");
            if (reservationRow.Attributes.TryGetValue("new_accountguid", out var rawAccount) && rawAccount is not null)
            {
                if (rawAccount is not string text || !Guid.TryParseExact(text, "N", out var id) || id == Guid.Empty ||
                    text != id.ToString("N"))
                    throw Invalid("reservation account");
                accountId = id;
                account.Criteria.AddCondition("accountid", ConditionOperator.Equal, id);
            }
        }
        var accountRow = ReadOne(service, account, ct);
        if (accountRow is not null && (accountRow.Id != accountId ||
            accountRow.GetAttributeValue<EntityReference>("new_applicationid") is not { LogicalName: Application } original ||
            original.Id != scope.ApplicationId || accountRow.GetAttributeValue<string>("new_tenantcode") != scope.TenantCode ||
            accountRow.GetAttributeValue<string>("new_f12protectedcode") != scope.TenantCode))
            throw Invalid("account scope");

        var hash = SchemaFiles.HashValue(new
        {
            Projection = "f12-parent-direct-v1",
            round.OrganizationId, round.RoundId, scope,
            Application = Project(originalRow), Grant = Project(grantRow),
            Reservation = Project(reservationRow), Account = Project(accountRow)
        });
        ct.ThrowIfCancellationRequested();
        return new(round.OrganizationId, round.RoundId, scope, leaseId, clock.GetUtcNow(), Complete: true, hash);
    }

    /// <summary>Published 取證欄均須可讀、未套用欄位安全，再核對每表正式 Read 權限具有組織級深度。</summary>
    private static void RequireReadPrivileges(IOrganizationService service, Guid reader, IReadOnlyList<QueryExpression> queries,
        CancellationToken ct)
    {
        var granted = Execute<RetrieveUserPrivilegesResponse>(service, new RetrieveUserPrivilegesRequest { UserId = reader }, ct);
        if (granted?.RolePrivileges is not { Length: > 0 and <= 32000 } rolePrivileges)
            throw Invalid("readback privileges");
        var global = rolePrivileges.Where(privilege => privilege is { Depth: PrivilegeDepth.Global }).Select(privilege => privilege.PrivilegeId)
            .ToHashSet();
        foreach (var query in queries)
        {
            var read = Execute<RetrieveEntityResponse>(service, new RetrieveEntityRequest
            {
                LogicalName = query.EntityName, EntityFilters = EntityFilters.Attributes | EntityFilters.Privileges,
                RetrieveAsIfPublished = false
            }, ct);
            if (read?.EntityMetadata is not { Privileges: { } privileges, Attributes: { } fields } metadata ||
                metadata.LogicalName != query.EntityName ||
                privileges.Where(privilege => privilege is { PrivilegeType: PrivilegeType.Read }).Take(2).ToArray()
                    is not [{ PrivilegeId: var privilegeId }] || privilegeId == Guid.Empty || !global.Contains(privilegeId) ||
                query.ColumnSet.Columns.Any(name => fields.Where(field => field?.LogicalName == name).Take(2).ToArray()
                    is not [{ IsValidForRead: true, IsSecured: false }]))
                throw Invalid("published readback coverage");
        }
    }

    /// <summary>以固定權威欄建立單表查詢，兩筆就能辨識衝突，且永不取全欄或追下一頁。</summary>
    private static QueryExpression Query(string table, LogicalOperator operation, params string[] fields) =>
        new(table) { TopCount = 2, ColumnSet = new ColumnSet(["versionnumber", .. fields]), Criteria = new FilterExpression(operation) };

    /// <summary>忽略 SDK 顯示資料，只接完整、同表且版本有效的零或一筆；取消時不回傳部分查詢。</summary>
    private static Entity? ReadOne(IOrganizationService service, QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (response is null || response.MoreRecords || response.Entities.Count > 1)
            throw Invalid("bounded readback");
        if (response.Entities.Count == 0)
            return null;
        var row = response.Entities[0];
        if (row is null || row.LogicalName != query.EntityName || row.Id == Guid.Empty)
            throw Invalid("readback identity");
        _ = Version(row);
        return row;
    }

    /// <summary>使用明列的版本欄作比較；如果 SDK 另帶 RowVersion，兩個權威版本必須一致。</summary>
    private static long Version(Entity row)
    {
        if (!row.Attributes.TryGetValue("versionnumber", out var value) || value is not long version || version <= 0 ||
            !string.IsNullOrEmpty(row.RowVersion) && row.RowVersion != version.ToString(CultureInfo.InvariantCulture))
            throw Invalid("row version");
        return version;
    }

    /// <summary>正式 GUID 文字須與持久層原格式完全相符，避免接受其他案、空識別或異名。</summary>
    private static bool MatchesGuid(Entity row, string field, Guid expected, string format) =>
        expected != Guid.Empty && row.GetAttributeValue<string>(field) == expected.ToString(format);

    /// <summary>交付可比較的提交版本，不回傳任一資料列或使用者詳細資訊。無列仍以 null 參與摘要。</summary>
    private static CommittedRow? Project(Entity? entity) => entity is null ? null : new(entity.Id, Version(entity));

    /// <summary>三方可從表別、正式主鍵和提交版本核對同一寫入邊界，避免保存業務欄值。</summary>
    private sealed record CommittedRow(Guid Id, long Version);

    /// <summary>每次同步 SDK 讀取前後均檢查取消，沒有呼叫端之外的租約或背景請求。</summary>
    private static T? Execute<T>(IOrganizationService service, OrganizationRequest request, CancellationToken ct) where T : OrganizationResponse
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(request);
        ct.ThrowIfCancellationRequested();
        return response as T;
    }

    /// <summary>只提供固定失敗類別，避免錯誤內容帶出個別核定身分與正式欄值。</summary>
    private static InvalidDataException Invalid(string gate) => new($"F12 parent rollback capture rejected ({gate}).");
}
