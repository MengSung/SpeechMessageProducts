/*
檔案整體說明
目的與定位：線 B F8 資料獨立實機入口。使用兩個固定測試租戶驗證真 SDK 的角色聯集、跨租戶拒絕、撤權、稽核與釋放。
主要功能與流程：取得 D365 與共享組織寫鎖，驗證固定測試組織與已發布的條件刪除能力，核對兩個未占用代碼，將 T01 真實名額欄位及正式 ID 保存於 repo 外證據根，確認 SHA-256 後以新租約重驗寫前值。所有寫入先依合成資料正式 ID 或固定事件寫入不可覆寫清冊，再由 F12/F8 真正執行。跨租戶案例分別核對入口聲明、權威 Contact 父租戶及 Owner 父租戶的固定拒絕原因。
使用邊界與維護：只解析已核定測試組織設定，端點、伺服器名稱及獨立組織 ID 都匹配才可操作。合成 LINE 格式識別只供 F12 建立與驗證本輪範圍，無 LINE 客戶端、邀請或推播。所有 SDK 由個別租約擁有，取消後等已入場的同步呼叫返回才釋放。沒有跨次快取，程式不在探索階段發生 I/O。
失敗與驗證：寫前或精確讀回失敗一律停止下一步，未知提交保留全部證據，不重送、不用查空推論。清理先以同輪正式資料列及 RowVersion 刪除 F8 追加資料，再由 F12 釋放，最後新租約驗證完整數量與主鍵。測試輸出不含使用者識別或連線資料，僅在實際全部通過時發布結果。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Access;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以固定 D365 測試組織走 F8 產品服務，不接受測試參數選擇其他目標。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F8")]
public sealed class F8AccessLiveTests(ITestOutputHelper output)
{
    private const string Org = "goodshepherd20";
    private const string Product = "GoodShepherd2";
    private const string PermissionTable = "new_rolepermission";
    private const string AssignmentTable = "new_roleassignment";
    private const string AuditTable = "new_auditentry";
    private const string Feature = "f8_live_access";
    private const string CodeA = "c298";
    private const string CodeB = "c299";
    private static readonly string[] Codes = [CodeA, CodeB];
    private static readonly string[] AuditColumns =
    [
        "new_name", "new_eventid", "new_entity", "new_recordid", "new_field", "new_before", "new_after",
        "new_actorcontactid", "new_tenantid", "new_correlationid", "new_at", "versionnumber"
    ];

    /// <summary>只在 FS 與 F3 前置完成、持有線 B F8 鎖後執行的獨立資料案例；缺項回報失敗。</summary>
    [Fact]
    public async Task C298C299_RealRolesAuditAndRevoke_ThenRestoreT01()
    {
        string sharedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var environment = F8AccessLiveScope.HoldLaneLock(Path.Combine(sharedRoot, "locks"));
        string repo = DeploymentCli.FindRepositoryRoot();
        string repoArtifacts = Path.Combine(repo, "artifacts");
        string root = Path.Combine(sharedRoot, "artifacts", "f8-access-data");
        SchemaDeploymentCli.EnsureNoLinks(root);
        string evidenceRoot = Path.Combine(sharedRoot, "evidence", "f8-access-data");
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(evidenceRoot, "Logs"));
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidenceRoot, "Logs"), outputOptions: new(true, false));
        try
        {
            await RunAsync(repo, repoArtifacts, root, sharedRoot, evidenceRoot, diagnostics).ConfigureAwait(true);
            output.WriteLine("F8 SDK: role union, isolation, revoke, audit identity/masking and exact T01 cleanup verified.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F8.Data", notify: false);
            throw new InvalidOperationException("F8 data acceptance failed (" + failure.GetType().Name + "); retain and reconcile evidence.");
        }
    }

    /// <summary>組織鎖內執行單一回合，所有預檢先於任何資料寫入；未證明的操作無自動重試或移除清冊路徑。</summary>
    private async Task RunAsync(string repo, string repoArtifacts, string root, string sharedRoot, string evidenceRoot,
        ExceptionDiagnostics diagnostics)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        CancellationToken ct = deadline.Token;
        var catalog = OrganizationCatalog.Load(repo);
        var target = catalog.GetTest(Org);
        if (target.Name != Org || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host)) throw F8AccessLiveScope.Rejected();
        string localOrganization = Path.Combine(repoArtifacts, "d365", Org);
        string sharedLocks = Path.Combine(sharedRoot, "d365-locks");
        SchemaDeploymentCli.EnsureNoLinks(localOrganization);
        SchemaDeploymentCli.EnsureNoLinks(sharedLocks);
        using var organizationLock = OrganizationWriteLock.Acquire(localOrganization, TimeSpan.FromSeconds(20), sharedLocks, ct);

        using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        using var host = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        if (!Guid.TryParseExact(host["Channels:OrganizationId"], "D", out Guid orgId) || orgId == Guid.Empty) throw F8AccessLiveScope.Rejected();
        var connector = new UserSecretsOrganizationConnector(deployment, static (url, user, password) =>
            new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(25) }, catalog);
        // 舊版寫前清冊可能包含待核銷的操作；移動新證據根不授權忽略舊案。
        F8AccessLiveScope.RequireAbsentPath(Path.Combine(root, F8AccessLiveJournal.CaseName));
        F8AccessLiveFixture.Pool baseline;
        using (var preflight = Open(ct))
        {
            foreach (string code in Codes)
            {
                ForbidPriorTenant(root, code);
                ForbidPriorTenant(repoArtifacts, code);
                F8AccessLiveFixture.RequireUnused(preflight.Service, code, ct);
            }
            F8AccessLiveRows.RequirePublishedDeleteSupport(
                Published(preflight.Service, PermissionTable, ct),
                Published(preflight.Service, AssignmentTable, ct),
                Published(preflight.Service, AuditTable, ct));
            baseline = F8AccessLiveFixture.ReadPool(preflight.Service, before: true, ct);
        }

        var journal = F8AccessLiveJournal.Begin(evidenceRoot, orgId, baseline, ct);
        output.WriteLine("F8 pre-write evidence: 20 slots, SHA-256 " + journal.BaselineSha256);
        using (var recheck = Open(ct))
        {
            foreach (string code in Codes)
                F8AccessLiveFixture.RequireUnused(recheck.Service, code, ct);
            journal.RequireUnchangedPool(F8AccessLiveFixture.ReadPool(recheck.Service, before: false, ct), beforeWrite: true, ct);
        }
        string[] usersA = [SyntheticUser(), SyntheticUser()];
        string[] usersB = [SyntheticUser()];
        var a = await CreateTenantAsync(Open, journal, root, CodeA, F8AccessLiveJournal.Fixture.C298, usersA, ct).ConfigureAwait(false);
        var b = await CreateTenantAsync(Open, journal, root, CodeB, F8AccessLiveJournal.Fixture.C299, usersB, ct).ConfigureAwait(false);
        Guid member = a.Member ?? throw F8AccessLiveScope.Rejected();
        if (a.Manifest.TenantId == b.Manifest.TenantId || a.Administrator == b.Administrator || a.SlotId == b.SlotId)
            throw F8AccessLiveScope.Rejected();
        using (var readback = Open(ct))
        {
            var allocated = F8AccessLiveFixture.ReadPool(readback.Service, before: false, ct).Slots;
            VerifyAllocation(a, allocated);
            VerifyAllocation(b, allocated);
        }

        Permission[] permissions =
        [
            new(Guid.NewGuid(), a.MemberRole, AccessOperation.Read, ScopeLevel.Self, F8AccessLiveJournal.Operation.Permission1),
            new(Guid.NewGuid(), a.AdminRole, AccessOperation.Update, ScopeLevel.Tenant, F8AccessLiveJournal.Operation.Permission2)
        ];
        foreach (var permission in permissions)
        {
            var ticket = journal.Start(permission.Operation, F8AccessLiveJournal.Fixture.C298, permission.Id, ct);
            await RecordAsync(journal, ticket, () =>
            {
                using var lease = Open(ct);
                var row = new Entity(PermissionTable, permission.Id)
                {
                    ["new_name"] = "F8 live permission",
                    ["new_roleid"] = new EntityReference("new_role", permission.Role),
                    ["new_feature"] = Feature,
                    ["new_operation"] = new OptionSetValue(100000000 + (int)permission.Action),
                    ["new_scope"] = new OptionSetValue(100000000 + (int)permission.Scope)
                };
                ct.ThrowIfCancellationRequested();
                if (lease.Service.Create(row) != permission.Id) throw F8AccessLiveScope.Rejected();
                _ = PermissionDelete(lease.Service, permission, a.Manifest.TenantId, ct);
                return Task.FromResult(permission.Id);
            }).ConfigureAwait(false);
        }

        var policy = new DataverseAccessPolicy(token => Open(token), diagnostics, Product);
        var actor = new Actor(a.Administrator, a.Manifest.TenantId, Product);
        var memberActor = new Actor(member, a.Manifest.TenantId, Product);
        var own = new DataScope(a.Manifest.TenantId, a.Administrator, null);
        var other = new DataScope(a.Manifest.TenantId, member, null);
        var outside = new DataScope(b.Manifest.TenantId, b.Administrator, null);
        await VerifyAsync(actor, AccessOperation.Read, own, ScopeLevel.Self).ConfigureAwait(false);
        await VerifyAsync(actor, AccessOperation.Update, other, ScopeLevel.Tenant).ConfigureAwait(false);
        await VerifyAsync(actor, AccessOperation.Read, other, null, "NoPermission").ConfigureAwait(false);
        await VerifyAsync(actor, AccessOperation.Update, outside, null, "InvalidScope").ConfigureAwait(false);
        await VerifyAsync(new Actor(b.Administrator, b.Manifest.TenantId, Product), AccessOperation.Update, own, null, "InvalidScope").ConfigureAwait(false);
        // 兩端使用相同聲明租戶以通過入口檢查；由已讀回真實 Contact 父 lookup 證明隔離，不建立任何錯誤指派。
        // A 管理員已有 Tenant 更新權限，故不能以缺少權限取代外來 Owner 拒絕。
        await VerifyAsync(actor, AccessOperation.Update, own with { OwnerContactId = b.Administrator }, null, "InvalidOwner").ConfigureAwait(false);
        await VerifyAsync(new Actor(b.Administrator, a.Manifest.TenantId, Product), AccessOperation.Update, other, null, "InactiveActor").ConfigureAwait(false);
        await VerifyAsync(memberActor, AccessOperation.Read, other, ScopeLevel.Self).ConfigureAwait(false);
        await VerifyAsync(memberActor, AccessOperation.Update, other, null, "NoPermission").ConfigureAwait(false);

        var revoke = journal.Start(F8AccessLiveJournal.Operation.RevokeAssignment, F8AccessLiveJournal.Fixture.C298, a.AdminMemberAssignment, ct);
        await RecordAsync(journal, revoke, () =>
        {
            using var lease = Open(ct);
            var service = lease.Service;
            F8AccessLiveFixture.VerifyRemovalRule(service, a, ct);
            var rows = ById(service, AssignmentTable, a.AdminMemberAssignment, ct, "new_roleid", "new_contactid", "versionnumber");
            var request = F8AccessLiveRows.CreateAssignmentDelete(rows, Roles(service, a.MemberRole, ct), Contacts(service, a.Administrator, ct),
                a.AdminMemberAssignment, a.Manifest.TenantId, a.MemberRole, a.Administrator);
            ct.ThrowIfCancellationRequested();
            if (service.Execute(request) is not DeleteResponse) throw F8AccessLiveScope.Rejected();
            F8AccessLiveFixture.RequireMissing(service, AssignmentTable, a.AdminMemberAssignment, ct);
            return Task.FromResult(a.AdminMemberAssignment);
        }).ConfigureAwait(false);
        await VerifyAsync(actor, AccessOperation.Read, own, null, "NoPermission").ConfigureAwait(false);
        await VerifyAsync(actor, AccessOperation.Update, other, ScopeLevel.Tenant).ConfigureAwait(false);
        await VerifyAsync(memberActor, AccessOperation.Read, other, ScopeLevel.Self).ConfigureAwait(false);

        var writer = new DataverseAuditLog(token => Open(token), diagnostics, Product);
        var time = DateTimeOffset.UtcNow;
        Guid correlation = Guid.NewGuid();
        var plain = new AuditEntry("contact", member, "lastname", "前值", "後值", a.Administrator,
            a.Manifest.TenantId, correlation.ToString("D"), time) { EventId = Guid.NewGuid() };
        var sensitive = plain with { EventId = Guid.NewGuid(), Field = "access_token", Before = "synthetic-before", After = "synthetic-after" };
        var equal = plain with { EventId = Guid.NewGuid() };
        var plainReceipt = await WriteAuditAsync(plain, F8AccessLiveJournal.Operation.AuditPlain).ConfigureAwait(false);
        var replay = journal.StartAuditReplay(plainReceipt.Ticket, ct);
        Guid replayId = await RecordAsync(journal, replay, () => WriteAndVerifyAsync(plain, plainReceipt.Snapshot)).ConfigureAwait(false);
        if (replayId != plainReceipt.Id) throw F8AccessLiveScope.Rejected();
        var masked = await WriteAuditAsync(sensitive, F8AccessLiveJournal.Operation.AuditSensitive, masked: true).ConfigureAwait(false);
        var distinct = await WriteAuditAsync(equal, F8AccessLiveJournal.Operation.AuditSameContentDistinct).ConfigureAwait(false);
        AuditReceipt[] audits = [plainReceipt, masked, distinct];
        if (audits.Select(item => item.Id).Distinct().Count() != audits.Length) throw F8AccessLiveScope.Rejected();

        using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        ct.ThrowIfCancellationRequested();
        var cleanupToken = cleanupDeadline.Token;
        var cleanupA = journal.Start(F8AccessLiveJournal.Operation.Cleanup, F8AccessLiveJournal.Fixture.C298, a.Manifest.TenantId, cleanupToken);
        var cleanupB = journal.Start(F8AccessLiveJournal.Operation.Cleanup, F8AccessLiveJournal.Fixture.C299, b.Manifest.TenantId, cleanupToken);
        await RecordAsync(journal, cleanupA, async () =>
        {
            using var lease = Open(cleanupToken);
            DeleteExtraRows(lease.Service, a, permissions, audits, cleanupToken);
            await F8AccessLiveFixture.CleanupAsync(lease.Service, root, a, revoked: true, usersA, cleanupToken).ConfigureAwait(false);
            using var verify = Open(cleanupToken);
            F8AccessLiveFixture.VerifyGone(verify.Service, a.Manifest, cleanupToken);
            return a.Manifest.TenantId;
        }).ConfigureAwait(false);
        await RecordAsync(journal, cleanupB, async () =>
        {
            using var lease = Open(cleanupToken);
            await F8AccessLiveFixture.CleanupAsync(lease.Service, root, b, revoked: false, usersB, cleanupToken).ConfigureAwait(false);
            using var verify = Open(cleanupToken);
            F8AccessLiveFixture.VerifyGone(verify.Service, b.Manifest, cleanupToken);
            journal.RequireUnchangedPool(F8AccessLiveFixture.ReadPool(verify.Service, before: false, cleanupToken),
                beforeWrite: false, cleanupToken);
            return b.Manifest.TenantId;
        }).ConfigureAwait(false);

        VerifiedLease Open(CancellationToken token) => OpenVerified(connector, target, orgId, token);

        // 以本輪前後的正式 slot ID 核對，不以 F12 回傳成功或候選順序代替名額所有權。
        void VerifyAllocation(F8AccessLiveFixture.Tenant tenant, F8AccessLiveFixture.Slot[] allocated)
        {
            var initial = baseline.Slots.Single(slot => slot.Id == tenant.SlotId);
            var current = allocated.Single(slot => slot.Id == tenant.SlotId);
            if (initial.State != 100000000 || initial.Tenant is not null || initial.Menus != 0 ||
                current.State != 100000001 || current.Tenant != tenant.Manifest.TenantId || current.Menus != 0 ||
                initial.Number != current.Number) throw F8AccessLiveScope.Rejected();
        }

        async Task VerifyAsync(Actor subject, AccessOperation operation, DataScope scope, ScopeLevel? expected, string reason = "Allowed")
        {
            var decision = await policy.AuthorizeAsync(subject, Feature, operation, scope, ct).ConfigureAwait(false);
            F8AccessLiveScope.RequireDecision(decision, expected, reason);
        }

        async Task<AuditReceipt> WriteAuditAsync(AuditEntry entry, F8AccessLiveJournal.Operation slot, bool masked = false)
        {
            var snapshot = new F8AccessLiveRows.AuditSnapshot(entry.TenantId, entry.EventId, entry.ActorContactId, entry.Entity,
                entry.RecordId, entry.Field, masked ? "***" : entry.Before, masked ? "***" : entry.After, entry.CorrelationId, entry.At);
            using (var preflight = Open(ct))
            {
                if (ReadAudit(preflight.Service, snapshot, ct).Length != 0) throw F8AccessLiveScope.Rejected();
            }
            var ticket = journal.StartAudit(slot, F8AccessLiveJournal.Fixture.C298,
                entry.TenantId, entry.EventId, entry.ActorContactId, entry.RecordId, correlation, ct);
            Guid id = await RecordAsync(journal, ticket, () => WriteAndVerifyAsync(entry, snapshot)).ConfigureAwait(false);
            return new AuditReceipt(id, snapshot, ticket);
        }

        async Task<Guid> WriteAndVerifyAsync(AuditEntry entry, F8AccessLiveRows.AuditSnapshot snapshot)
        {
            await writer.WriteAsync(entry, ct).ConfigureAwait(false);
            using var readback = Open(ct);
            var rows = ReadAudit(readback.Service, snapshot, ct);
            Guid id = rows.Single().Id;
            _ = F8AccessLiveRows.CreateAuditDelete(new EntityCollection(rows), Contacts(readback.Service, snapshot.Actor, ct), id, snapshot);
            return id;
        }
    }

    /// <summary>保留 F12 自有正式主鍵清冊與本案意圖，只在精確值及指派可讀回時確認。</summary>
    private static async Task<F8AccessLiveFixture.Tenant> CreateTenantAsync(Func<CancellationToken, VerifiedLease> open,
        F8AccessLiveJournal journal, string root, string code, F8AccessLiveJournal.Fixture fixture, string[] users, CancellationToken ct)
    {
        F8AccessLiveFixture.Tenant? result = null;
        var ticket = journal.Start(F8AccessLiveJournal.Operation.TenantCreate, fixture, cancellationToken: ct);
        await RecordAsync(journal, ticket, () =>
        {
            using var lease = open(ct);
            var service = new TestTenantService(lease.Service, Org, Product, root);
            var manifest = service.Create(code, "測試 F8 權限", F8AccessLiveFixture.Channel, [users[0]], users[1..], ct);
            result = F8AccessLiveFixture.ReadTenant(lease.Service, manifest, users[0], users.Length == 2 ? users[1] : null, ct);
            return Task.FromResult(manifest.TenantId);
        }).ConfigureAwait(false);
        return result ?? throw F8AccessLiveScope.Rejected();
    }

    /// <summary>原錯保留且不重送；取消或遠端結果未核清時仍嘗試保存不確定標記。</summary>
    private static async Task<Guid> RecordAsync(F8AccessLiveJournal journal, F8AccessLiveJournal.Evidence ticket, Func<Task<Guid>> operation)
    {
        Guid id;
        try { id = await operation().ConfigureAwait(false); }
        catch (Exception failure)
        {
            try { journal.Uncertain(ticket); }
            catch (Exception evidenceFailure) { throw new AggregateException(failure, evidenceFailure); }
            throw;
        }
        journal.Confirm(ticket, id);
        return id;
    }

    /// <summary>已驗證的同租戶候選在一個 SDK 交易附版本刪除；缺、外來或活動列漂移不發出任何刪除。</summary>
    private static void DeleteExtraRows(IOrganizationService service, F8AccessLiveFixture.Tenant tenant,
        Permission[] permissions, AuditReceipt[] audits, CancellationToken ct)
    {
        Guid tenantId = tenant.Manifest.TenantId;
        var auditRows = F8AccessLiveFixture.Read(service, AuditTable, "new_tenantid", tenantId, audits.Length, ct);
        F8AccessLiveScope.RequireExactIds(auditRows, audits.Select(item => item.Id));
        foreach (var role in new[] { tenant.MemberRole, tenant.AdminRole })
            F8AccessLiveScope.RequireExactIds(F8AccessLiveFixture.Read(service, PermissionTable, "new_roleid", role, permissions.Length, ct),
                permissions.Where(row => row.Role == role).Select(row => row.Id));

        var deletes = new List<DeleteRequest>(permissions.Length + audits.Length);
        foreach (var audit in audits)
            deletes.Add(F8AccessLiveRows.CreateAuditDelete(ById(service, AuditTable, audit.Id, ct, AuditColumns),
                Contacts(service, audit.Snapshot.Actor, ct), audit.Id, audit.Snapshot));
        foreach (var permission in permissions)
            deletes.Add(PermissionDelete(service, permission, tenantId, ct));

        ct.ThrowIfCancellationRequested();
        var request = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
        request.Requests.AddRange(deletes);
        if (service.Execute(request) is not ExecuteTransactionResponse response || response.Responses.Count != deletes.Count ||
            response.Responses.Any(item => item is not DeleteResponse)) throw F8AccessLiveScope.Rejected();
        foreach (var deleted in deletes)
            F8AccessLiveFixture.RequireMissing(service, deleted.Target.LogicalName, deleted.Target.Id, ct);
    }

    /// <summary>對單一正式資料列的已知作用域重新投影完整刪除欄及角色父範圍。</summary>
    private static DeleteRequest PermissionDelete(IOrganizationService service, Permission permission, Guid tenant, CancellationToken ct) =>
        F8AccessLiveRows.CreatePermissionDelete(ById(service, PermissionTable, permission.Id, ct, "new_roleid", "new_feature", "new_operation", "new_scope", "versionnumber"),
            Roles(service, permission.Role, ct), permission.Id, tenant, permission.Role, Feature,
            100000000 + (int)permission.Action, 100000000 + (int)permission.Scope);

    /// <summary>事件重送與稽核清理只對指定租戶及固定事件鍵查詢，至多允許一個正式資料列。</summary>
    private static Entity[] ReadAudit(IOrganizationService service, F8AccessLiveRows.AuditSnapshot snapshot, CancellationToken ct)
    {
        var query = new QueryExpression(AuditTable) { ColumnSet = new ColumnSet(AuditColumns.Prepend(AuditTable + "id").ToArray()) };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, snapshot.Tenant);
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, snapshot.Event.ToString("D"));
        return F8AccessLiveScope.Read(service, query, 1, ct);
    }

    /// <summary>正式主鍵單列投影，限制回傳數量並保留同一 SDK 回傳列的版本。</summary>
    private static EntityCollection ById(IOrganizationService service, string table, Guid id, CancellationToken ct, params string[] columns) =>
        new(F8AccessLiveFixture.Read(service, table, table + "id", id, 1, ct, columns));

    /// <summary>只查已知角色的父租戶關係。</summary>
    private static EntityCollection Roles(IOrganizationService service, Guid role, CancellationToken ct) =>
        ById(service, "new_role", role, ct, "new_tenantid");

    /// <summary>只查已知會友的父租戶關係，不投影姓名與 LINE 資料。</summary>
    private static EntityCollection Contacts(IOrganizationService service, Guid actor, CancellationToken ct) =>
        ById(service, "contact", actor, ct, "parentcustomerid");

    /// <summary>條件刪除能力由同一已驗目標的已發布表設定證明，未發布自訂內容沒有授權作用。</summary>
    private static EntityMetadata Published(IOrganizationService service, string table, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = table, EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = false
        });
        ct.ThrowIfCancellationRequested();
        return response is RetrieveEntityResponse { EntityMetadata: { } metadata } ? metadata : throw F8AccessLiveScope.Rejected();
    }

    /// <summary>前次 F12 未決清冊或 LINE 計畫存在時，即使 SDK 一時查空也不再建立同代碼。</summary>
    private static void ForbidPriorTenant(string root, string code)
    {
        var directory = Path.Combine(root, "test-tenants");
        F8AccessLiveScope.RequireAbsentPath(Path.Combine(directory, code + ".json"));
        F8AccessLiveScope.RequireAbsentPath(Path.Combine(directory, code + ".line-cleanup.bin"));
    }

    /// <summary>SDK 連線由單次租約獨占，成功前驗證名稱、已釘選 ID 及取消，失敗確定處置。</summary>
    private static VerifiedLease OpenVerified(UserSecretsOrganizationConnector connector, OrganizationDefinition target, Guid orgId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var owner = connector.Connect(Org);
        try
        {
            ProductionGuard.VerifyServer(owner.Service, target, ct);
            if (owner.Service.Execute(new WhoAmIRequest()) is not WhoAmIResponse response || response.OrganizationId != orgId)
                throw F8AccessLiveScope.Rejected();
            ct.ThrowIfCancellationRequested();
            return new VerifiedLease(owner);
        }
        catch (Exception failure)
        {
            try { owner.Dispose(); }
            catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            throw;
        }
    }

    /// <summary>只在當輪記憶體生成無外部對應的合成 LINE 格式識別，不交給 provider 或記錄工具。</summary>
    private static string SyntheticUser() => "U" + Guid.NewGuid().ToString("N");

    /// <summary>測試專用權限定義，正式列主鍵在寫入前指定。</summary>
    private sealed record Permission(Guid Id, Guid Role, AccessOperation Action, ScopeLevel Scope, F8AccessLiveJournal.Operation Operation);

    /// <summary>當輪已驗的稽核正式主鍵與遮罩後預期值，供再次核對後清理。</summary>
    private sealed record AuditReceipt(Guid Id, F8AccessLiveRows.AuditSnapshot Snapshot, F8AccessLiveJournal.Evidence Ticket);

    /// <summary>單次 SDK owner；遇故障時不留在任何連線池，F8 產品服務結束即 Dispose。</summary>
    private sealed class VerifiedLease(OrganizationLease owner) : IAccessDataverseLease
    {
        /// <summary>只提供已驗組織的借用 SDK，借用期間限目前操作。</summary>
        public IOrganizationService Service => owner.Service;

        /// <summary>目前租約無池且 Dispose 為唯一清理路徑，沒有可重新發布的連線。</summary>
        public void MarkFaulted() { }

        /// <summary>釋放該次 SDK，呼叫端在同步作業結束後才退出 owner。</summary>
        public void Dispose() => owner.Dispose();
    }
}
