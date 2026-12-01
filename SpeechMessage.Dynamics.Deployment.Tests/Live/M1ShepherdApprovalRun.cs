/*
檔案整體說明
目的與定位：M1 的 c001 審核建單證據、未對手機送卡的機器預演清理，以及手機決定後的正式資料列驗證。
主要功能與流程：核實固定測試組織、c001 的 F12 清冊、唯一正式會友、T01 配發與活躍角色。先保存 F8 正式候選鍵並獨立讀回，再交 F9 建單。送卡前用 F9 解析手機，先保存批次鍵才借 F5 發送；對已接受批次獨立讀回並固定版號。只有同輪送卡版本與兩次核准證據一致才進原子條件刪除，之後另開租約查原批次及原事件均已消失。
使用邊界與維護：呼叫端持實機鎖並核對 T01、核定手機及推播傳輸的身分，獨占當輪觀察器，負責手機回覆與清理後確認。F8 權限錨定於 F12 已確認角色且由 F12 的角色關聯清理，既有功能列即拒絕。收據只含身分、批次及 HTTP 收據摘要。未知提交保留寫前檔，後續按原正式 ID、事件或批次唯讀對帳。
資源與驗證：建單、前置及刪除後讀回使用獨占租約，不跨租戶保留資料。送卡和機器清理以原意圖檔的短期獨占 handle 互斥發布，但在任何外部寫入前已釋放 handle。針對從未送卡的原待審版本才送一次條件刪除，成功回應後再以新租約查主鍵或同事件是否殘留。未知結果留下意圖、不重送。檔案不覆寫、先 flush，讀取限制長度與深度；測試涵蓋讀回、版本競態及不可重入。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>一個 c001 回合的純值與證據路徑。卡片與短命 SDK 的 owner 由上層控制。</summary>
internal sealed partial class M1ShepherdApprovalRun
{
    private const string OrganizationName = "goodshepherd20";
    private const string Product = "GoodShepherd2";
    private const string TenantCode = "c001";
    private const string Channel = "2012804957";

    /// <summary>只用於 M1 驗收的隔離業務事件類型。</summary>
    private const string EventType = "m1_live";

    /// <summary>事件鍵及 SDK 正式實體同為固定邏輯名稱。</summary>
    private const string EntityName = "new_approval";

    /// <summary>本輪核准需經 F8 檢查的獨立測試功能鍵。</summary>
    internal const string ApproverFeature = "m1_live_approvals";

    /// <summary>機器清理的先行排他收據；出現後即使刪除尚未確認，也不能送卡或重送刪除。</summary>
    private const string MachineDeleteIntent = ".approval-machine-delete-intent.json";

    /// <summary>唯有原主鍵與原事件均無殘留，才發布這份確認。</summary>
    private const string MachineDeleteConfirmed = ".approval-machine-delete-confirmed.json";

    /// <summary>涵蓋約三十分鐘的單次手機流程及建立、送驗的時間差。</summary>
    private static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(45);

    /// <summary>讀取要明列每欄，拒絕把型別預設值當成已保存的身分或版本。</summary>
    private static readonly JsonSerializerOptions ReceiptJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly string root;
    private readonly Scope scope;

    /// <summary>保存已驗回合及證據根；兩者沒有實機資源或憑據。</summary>
    private M1ShepherdApprovalRun(string root, Scope scope)
    {
        this.root = root;
        this.scope = scope;
    }

    /// <summary>
    /// 依 F12 讀回的 c001 正式會友、核定組織與 T01 配發，精確授權並獨立確認後建立本輪唯一待審單。
    /// 已建卡片只返回給同一 M1 流程的 owner，以便後續驗收。未知結果時保留原事件，呼叫端不得改回合重送。
    /// 呼叫前須持測試環境鎖、驗證公開前置與核定接收手機，並由外層集中報告例外。
    /// </summary>
    internal static async Task<ApprovalCard> CreateAsync(string root, Guid run, OrganizationDefinition target, Guid organization,
        string tenantArtifactRoot, IOrganizationConnector connector, ExceptionDiagnostics diagnostics, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: OrganizationName, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" } ||
            organization == Guid.Empty || !Path.IsPathFullyQualified(tenantArtifactRoot))
            throw Rejected();

        var manifest = TestTenantManifest.Load(tenantArtifactRoot, OrganizationName, TenantCode);
        var contacts = manifest.Records.Where(record => record.EntityLogicalName == "contact").Take(2).ToArray();
        if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed || contacts.Length != 1)
            throw Rejected();

        M1ShepherdApprovalRun operation;
        PermissionGrant grant;
        Guid memberRole;
        using (var lease = OpenVerified(ct))
        {
            var readOnly = new ReadOnlyOrganizationService(lease.Service);
            var tenant = readOnly.Retrieve("account", manifest.TenantId,
                new ColumnSet("accountid", "new_tenantcode", "statecode", "new_istenant", "new_istesttenant"));
            ct.ThrowIfCancellationRequested();
            var tenantService = new TestTenantService(readOnly, OrganizationName, Product, tenantArtifactRoot);
            if (tenant.Id != manifest.TenantId || tenant.LogicalName != "account" ||
                tenant.GetAttributeValue<Guid>("accountid") != manifest.TenantId ||
                tenant.GetAttributeValue<string>("new_tenantcode") != TenantCode || !Choice(tenant, "statecode", 0) ||
                !Choice(tenant, "new_istenant", 100000001) || !Choice(tenant, "new_istesttenant", 100000001) ||
                tenantService.ReadChannelKey(TenantCode, ct) != Channel) throw Rejected();

            var approver = readOnly.Retrieve("contact", contacts[0].Id, new ColumnSet("contactid", "parentcustomerid", "statecode"));
            ct.ThrowIfCancellationRequested();
            if (approver.Id != contacts[0].Id || approver.LogicalName != "contact" ||
                approver.GetAttributeValue<Guid>("contactid") != contacts[0].Id || !Choice(approver, "statecode", 0) ||
                !Reference(approver, "parentcustomerid", "account", manifest.TenantId)) throw Rejected();

            var roles = ReadAssignedRoles(readOnly, manifest, approver.Id, ct);
            memberRole = roles.Member;
            var before = ReadPermissions(readOnly, roles.Admin, memberRole, ct);
            if (before.MoreRecords || before.Entities.Count != 0) throw Rejected();

            operation = Start(root, run, organization, manifest.TenantId, approver.Id, ct);
            grant = new PermissionGrant(operation.scope, roles.Admin, Guid.NewGuid());
            operation.RecordPermission(".approval-permission-intent.json", grant);
            ct.ThrowIfCancellationRequested();
            var permission = new Entity("new_rolepermission", grant.Permission)
            {
                ["new_name"] = ApproverFeature,
                ["new_roleid"] = new EntityReference("new_role", grant.Role),
                ["new_feature"] = ApproverFeature,
                ["new_operation"] = new OptionSetValue(100000002),
                ["new_scope"] = new OptionSetValue(100000002)
            };
            if (lease.Service.Create(permission) != grant.Permission) throw Rejected();
        }

        // 權限寫入已返回，使用獨立期限讀回並落檔。稍晚取消不會把已寫入的權限遺失。
        using (var grantDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(35)))
        using (var grantRead = OpenVerified(grantDeadline.Token))
        {
            var after = ReadPermissions(new ReadOnlyOrganizationService(grantRead.Service), grant.Role, memberRole, grantDeadline.Token);
            if (after.MoreRecords || after.Entities.Count != 1) throw Rejected();
            var row = after.Entities[0];
            if (row is null || row.LogicalName != "new_rolepermission" || row.Id != grant.Permission ||
                row.GetAttributeValue<Guid>("new_rolepermissionid") != grant.Permission ||
                !Reference(row, "new_roleid", "new_role", grant.Role) ||
                row.GetAttributeValue<string>("new_feature") != ApproverFeature ||
                !Choice(row, "new_operation", 100000002) || !Choice(row, "new_scope", 100000002) ||
                !Choice(row, "statecode", 0)) throw Rejected();
            operation.RecordPermission(".approval-permission-confirmed.json", grant);
        }

        ct.ThrowIfCancellationRequested();
        var access = new DataverseAccessPolicy(token => new ApprovalLease(OpenVerified(token)), diagnostics, Product);
        await using var approvals = new DataverseApprovalService(token => new ApprovalLease(OpenVerified(token)), access,
            diagnostics, Product, organization);
        var card = await approvals.CreateAsync(operation.Request(), ct).ConfigureAwait(false);

        // 正式建立已返回。即使稍晚取消，仍用獨立有界讀回保全結果，不因中斷而重送。
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var confirmation = OpenVerified(deadline.Token);
        var result = new ReadOnlyOrganizationService(confirmation.Service).RetrieveMultiple(operation.QueryEvent());
        deadline.Token.ThrowIfCancellationRequested();
        operation.ConfirmPending(card.ApprovalId, card.ExpiresAt, result);
        return card;

        OrganizationLease OpenVerified(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var lease = connector.Connect(OrganizationName);
            try
            {
                var readOnly = new ReadOnlyOrganizationService(lease.Service);
                ProductionGuard.VerifyServer(readOnly, target, token);
                var identity = readOnly.Execute(new WhoAmIRequest());
                token.ThrowIfCancellationRequested();
                if (identity is not WhoAmIResponse who || who.OrganizationId != organization || who.UserId == Guid.Empty)
                    throw Rejected();
                return lease;
            }
            catch (Exception failure)
            {
                try { lease.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
        }
    }

    /// <summary>
    /// F12 建立兩個角色及兩個正式指派。逐筆讀回固定清冊，確定本輪唯一會友的啟用 admin 與 member
    /// 均指向同一測試租戶。以正式主鍵及角色代碼一起驗證，不用顯示名稱選授權對象。
    /// </summary>
    private static (Guid Admin, Guid Member) ReadAssignedRoles(ReadOnlyOrganizationService service, TestTenantManifest manifest,
        Guid approver, CancellationToken ct)
    {
        var roles = manifest.Records.Where(row => row.EntityLogicalName == "new_role").Take(3).ToArray();
        var assignments = manifest.Records.Where(row => row.EntityLogicalName == "new_roleassignment").Take(3).ToArray();
        if (roles.Length != 2 || assignments.Length != 2) throw Rejected();

        Guid admin = Guid.Empty, member = Guid.Empty;
        foreach (var item in roles)
        {
            ct.ThrowIfCancellationRequested();
            var role = service.Retrieve("new_role", item.Id,
                new ColumnSet("new_roleid", "new_code", "new_tenantid", "new_isadmin", "statecode"));
            if (role is null || role.LogicalName != "new_role" || role.Id != item.Id ||
                role.GetAttributeValue<Guid>("new_roleid") != item.Id || !Choice(role, "statecode", 0) ||
                !Reference(role, "new_tenantid", "account", manifest.TenantId)) throw Rejected();

            switch (role.GetAttributeValue<string>("new_code"))
            {
                case "admin" when admin == Guid.Empty && Choice(role, "new_isadmin", 100000001):
                    admin = item.Id;
                    break;
                case "member" when member == Guid.Empty && Choice(role, "new_isadmin", 100000000):
                    member = item.Id;
                    break;
                default:
                    throw Rejected();
            }
        }
        if (admin == Guid.Empty || member == Guid.Empty || admin == member) throw Rejected();

        var adminAssigned = false;
        var memberAssigned = false;
        foreach (var item in assignments)
        {
            ct.ThrowIfCancellationRequested();
            var row = service.Retrieve("new_roleassignment", item.Id,
                new ColumnSet("new_roleassignmentid", "new_contactid", "new_roleid", "statecode"));
            if (row is null || row.LogicalName != "new_roleassignment" || row.Id != item.Id ||
                row.GetAttributeValue<Guid>("new_roleassignmentid") != item.Id || !Choice(row, "statecode", 0) ||
                !Reference(row, "new_contactid", "contact", approver)) throw Rejected();

            if (!adminAssigned && Reference(row, "new_roleid", "new_role", admin)) adminAssigned = true;
            else if (!memberAssigned && Reference(row, "new_roleid", "new_role", member)) memberAssigned = true;
            else throw Rejected();
        }
        if (!adminAssigned || !memberAssigned) throw Rejected();
        return (admin, member);
    }

    /// <summary>同時查兩個已驗本租戶角色的固定功能。最多兩列即可區分空、唯一及超額，且不讀其他功能。</summary>
    private static EntityCollection ReadPermissions(ReadOnlyOrganizationService service, Guid admin, Guid member, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_rolepermission")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_rolepermissionid", "new_roleid", "new_feature", "new_operation", "new_scope", "statecode")
        };
        query.Criteria.AddCondition("new_roleid", ConditionOperator.In, admin, member);
        query.Criteria.AddCondition("new_feature", ConditionOperator.Equal, ApproverFeature);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return rows ?? throw Rejected();
    }

    /// <summary>原子保存同一回合的授權候選或精確讀回，只留正式 ID 與範圍，既有證據不得覆寫。</summary>
    private void RecordPermission(string suffix, PermissionGrant grant) =>
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(suffix)), grant);

    /// <summary>獨占工作租約。故障後直接歸還並關閉，無跨作業或使用者的連線池。</summary>
    private sealed class ApprovalLease(OrganizationLease owner) : IApprovalDataverseLease, IAccessDataverseLease
    {
        /// <summary>有效期只到當次 F8／F9 呼叫返回，需由服務先排空再處置。</summary>
        public IOrganizationService Service => owner.Service;

        /// <summary>獨占租約會直接關閉，因此沒有另需標記的共用池。</summary>
        public void MarkFaulted() { }

        /// <summary>由呼叫服務唯一處置，一併釋放底層 D365 client。</summary>
        public void Dispose() => owner.Dispose();
    }

    /// <summary>原子且不覆寫地保全建單前身分；成功返回才允許呼叫端使用原事件送 Create。</summary>
    internal static M1ShepherdApprovalRun Start(string root, Guid run, Guid organization, Guid tenant, Guid approver, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var operation = new M1ShepherdApprovalRun(root, new Scope(run, organization, tenant, approver));
        var intent = operation.PathFor(".approval-intent.json");
        RequireUnused(operation.PathFor(".approval-permission-intent.json"));
        RequireUnused(operation.PathFor(".approval-permission-confirmed.json"));
        RequireUnused(operation.PathFor(".approval-confirmed.json"));
        RequireUnused(operation.PathFor(".approval-first-decision.json"));
        RequireUnused(operation.PathFor(".approval-delivery-intent.json"));
        RequireUnused(operation.PathFor(".approval-delivery-accepted.json"));
        RequireUnused(operation.PathFor(".approval-delivery-readback.json"));
        RequireUnused(operation.PathFor(".approval-phone-delete-intent.json"));
        RequireUnused(operation.PathFor(".approval-phone-delete-confirmed.json"));
        RequireUnused(operation.PathFor(".approval-reply-before.json"));
        RequireUnused(operation.PathFor(".approval-reply-first.json"));
        RequireUnused(operation.PathFor(".approval-reply-second.json"));
        RequireUnused(operation.PathFor(MachineDeleteIntent));
        RequireUnused(operation.PathFor(MachineDeleteConfirmed));
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(intent), operation.scope);
        return operation;
    }

    /// <summary>只有檔案不存在才准進新回合；無權檢查既有確認檔也拒絕。</summary>
    private static void RequireUnused(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw Rejected();
    }


    /// <summary>既有回合只能重開唯讀對帳；呼叫端須重新取得同一已驗證正式組織及租戶。</summary>
    internal static M1ShepherdApprovalRun Load(string root, Guid run, Guid organization, Guid tenant, Guid approver)
    {
        var operation = new M1ShepherdApprovalRun(root, new Scope(run, organization, tenant, approver));
        if (operation.Read<Scope>(".approval-intent.json") != operation.scope) throw Rejected();
        return operation;
    }

    /// <summary>
    /// 本輪已確認的同一張卡片交由 F5 發送。呼叫端需獨占已釘住 T01 的觀察器與本輪傳輸，
    /// 並持有測試環境鎖。正式寫前檔以原批次鍵阻止並行及重入，未確認的傳輸留給唯讀對帳。
    /// </summary>
    internal async Task SendCardOnceAsync(ApprovalCard card, string phone, IApprovalActorResolver resolver, ILinePushGateway gateway,
        BLinePushLiveObservation observation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(observation);
        ct.ThrowIfCancellationRequested();

        var confirmed = Read<Confirmed>(".approval-confirmed.json");
        if (confirmed.Scope != scope || confirmed.Version == 0 || confirmed.Approval == Guid.Empty ||
            confirmed.Approval != card.ApprovalId || confirmed.Expires != card.ExpiresAt ||
            confirmed.Expires <= TimeProvider.System.GetUtcNow() || observation.Snapshot.Attempts != 0)
            throw Rejected();

        var intentPath = PathFor(".approval-delivery-intent.json");
        var acceptedPath = PathFor(".approval-delivery-accepted.json");
        RequireNoMachineDelete();
        if (File.Exists(intentPath) || File.Exists(acceptedPath))
            throw new IOException("M1 approval delivery evidence already exists.");

        var actor = await resolver.ResolveAsync(card.ApprovalId, Channel, phone, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (actor != new Actor(scope.Approver, scope.Tenant, Product) || confirmed.Expires <= TimeProvider.System.GetUtcNow())
            throw Rejected();

        var intent = CreateDeliveryIntent(card.ApprovalId);
        using (OpenPhaseClaim())
        {
            RequireNoMachineDelete();
            RequireUnused(acceptedPath);
            ct.ThrowIfCancellationRequested();
            _ = SchemaFiles.WriteNew(root, Path.GetFileName(intentPath), intent);
        }
        ct.ThrowIfCancellationRequested();

        var pushScope = new PushScope(Product, Channel, scope.Tenant, "", null);
        var result = await gateway.SendAsync(pushScope, [phone], card.Messages, MessageCategory.Transactional, intent.Correlation, ct)
            .ConfigureAwait(false);
        var actual = observation.Snapshot;
        var (recordId, requestId) = F9ApprovalLiveEvidence.RequireDelivery(result.AcceptedRecipientCount,
            result.RequiresReconciliation, result.RejectedReason, result.Batches, actual.Attempts, actual.Status, actual.RequestIds);

        // 回應已確認時，即使外層剛取消也保存純值收據，避免將已送狀態誤認為可以重送。
        var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(requestId)));
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(acceptedPath), new DeliveryAccepted(intent, recordId, requestHash));
    }

    /// <summary>提供同一已接受批次的獨立讀回查詢，無法從名稱、時間或輸入猜測正式列。</summary>
    internal QueryExpression QueryDelivery()
    {
        var accepted = ReadAcceptedDelivery();
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName)
        {
            TopCount = 2,
            ColumnSet = F5PushLiveRecordProof.Columns()
        };
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, accepted.Intent.BatchKey);
        return query;
    }

    /// <summary>
    /// 核對獨立租約的同一正式發送列與當下版本。分頁、重複及範圍差異一律拒絕，
    /// 只回傳條件候選，真正交易及刪除後讀回由整輪清理編排執行。
    /// </summary>
    internal DeleteRequest PrepareDeliveryDelete(EntityCollection rows)
    {
        var accepted = ReadAcceptedDelivery();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1) throw Rejected();
        var row = rows.Entities[0];
        if (row is null || row.LogicalName != F5PushLiveRecordProof.EntityName || row.Id != accepted.Record ||
            !Matches(row, "new_sendrecordid", accepted.Record) || !Reference(row, "new_tenant", "account", scope.Tenant) ||
            !Matches(row, "new_product", Product) || !Matches(row, "new_channelkey", Channel) ||
            !Matches(row, "new_correlationid", accepted.Intent.Correlation) || !Matches(row, "new_batchkey", accepted.Intent.BatchKey) ||
            !Matches(row, "new_batchindex", 0) || !Matches(row, "new_batchcount", 1) ||
            !Matches(row, "new_recipientcount", 1) || !Matches(row, "new_messagecount", 1) ||
            !Choice(row, "new_category", (int)MessageCategory.Transactional) ||
            !Choice(row, "new_result", (int)SendRecordOutcome.Accepted) || !Matches(row, "new_attempts", 1) ||
            (row.Attributes.TryGetValue("new_errorcode", out var error) && error is not null))
            throw Rejected();

        _ = RequireVersion(row.RowVersion);
        return new DeleteRequest
        {
            Target = new EntityReference(F5PushLiveRecordProof.EntityName, accepted.Record) { RowVersion = row.RowVersion },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>用獨立查詢核對原送達批次後保存原正式版本，而不在清理時重新挑選可刪版本。</summary>
    internal void RecordDeliveryReadback(EntityCollection rows)
    {
        var candidate = PrepareDeliveryDelete(rows);
        var receipt = new DeliveryVersion(scope, candidate.Target.Id, candidate.Target.RowVersion);
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-delivery-readback.json")), receipt);
    }

    /// <summary>只回傳同輪已確認的發送列與原版號，更新、錯輪或缺收據均停止。</summary>
    internal DeleteRequest RequireOriginalDeliveryDelete(EntityCollection rows)
    {
        var original = Read<DeliveryVersion>(".approval-delivery-readback.json");
        var candidate = PrepareDeliveryDelete(rows);
        if (original != new DeliveryVersion(scope, candidate.Target.Id, candidate.Target.RowVersion)) throw Rejected();
        return candidate;
    }

    /// <summary>
    /// 在已驗兩次手機決定與實際送達後，以同一交易精確清理審核單、送卡和兩筆回覆。未知結果保留原鍵。
    /// 呼叫端持 M1 鎖，且只允許發生在已結束手機步驟的同一回合。
    /// </summary>
    internal void DeleteConfirmedPhoneRecords(OrganizationDefinition target, IOrganizationConnector connector, CancellationToken ct,
        string[]? recoveredEvents = null, ReplyKey[]? recoveredBefore = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: OrganizationName, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" }) throw Rejected();
        var before = PathFor(".approval-phone-delete-intent.json");
        var after = PathFor(".approval-phone-delete-confirmed.json");
        RequireUnused(before);
        RequireUnused(after);
        RequireNoMachineDelete();
        var delivery = ReadAcceptedDelivery();
        PhoneDeletion evidence;
        using (var write = M1ShepherdMachinePush.OpenVerified(connector, target, scope.Organization, ct))
        {
            var service = new ReadOnlyOrganizationService(write.Service);
            var sent = RequireOriginalDeliveryDelete(service.RetrieveMultiple(QueryDelivery()));
            ct.ThrowIfCancellationRequested();
            var approved = PrepareApprovedDelete(service.RetrieveMultiple(QueryEvent()));
            ct.ThrowIfCancellationRequested();
            var replies = recoveredEvents is null
                ? RequireReplyCleanup(service.RetrieveMultiple(QueryReplies()))
                : RequireRecoveredReplyCleanup(service.RetrieveMultiple(QueryReplies(recoveredEvents.Length + 1)), recoveredEvents);
            ct.ThrowIfCancellationRequested();
            if (recoveredEvents is not null) RequireUnchangedRecoveryReplies(recoveredBefore, replies);
            else if (recoveredBefore is not null) throw Rejected();
            if (replies.Any(reply => reply.Record == sent.Target.Id)) throw Rejected();
            evidence = new PhoneDeletion(scope, approved.Target.Id, approved.Target.RowVersion, sent.Target.Id,
                sent.Target.RowVersion, delivery.Intent.BatchKey, replies);
            _ = SchemaFiles.WriteNew(root, Path.GetFileName(before), evidence);
            ct.ThrowIfCancellationRequested();
            var request = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection { sent, approved }, ReturnResponses = true };
            foreach (var reply in replies)
                request.Requests.Add(new DeleteRequest
                {
                    Target = new EntityReference(F5PushLiveRecordProof.EntityName, reply.Record) { RowVersion = reply.Version },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
            if (write.Service.Execute(request) is not ExecuteTransactionResponse { Responses: { } responses } || responses.Count != 2 + replies.Length ||
                responses.Any(static response => response is not DeleteResponse)) throw Rejected();
        }

        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
        using (var verify = M1ShepherdMachinePush.OpenVerified(connector, target, scope.Organization, deadline.Token))
        {
            var service = new ReadOnlyOrganizationService(verify.Service);
            M1ShepherdMachinePush.RequireAbsent(service, evidence.Record, evidence.Batch, deadline.Token);
            RequireAbsentApproval(service, evidence.Approval, deadline.Token);
            foreach (var reply in evidence.Replies)
                M1ShepherdMachinePush.RequireAbsent(service, reply.Record, reply.Batch, deadline.Token);
            var remaining = service.RetrieveMultiple(QueryReplies());
            deadline.Token.ThrowIfCancellationRequested();
            if (remaining is null || remaining.MoreRecords || remaining.Entities.Count != 0) throw Rejected();
        }
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(after), evidence);
    }

    /// <summary>正式事件鍵只由當次回合與核定租戶決定，不接受外部 correlation 或批次鍵覆寫。</summary>
    private DeliveryIntent CreateDeliveryIntent(Guid approval)
    {
        var correlation = "m1-" + scope.Run.ToString("N") + "-c001-approval";
        return new DeliveryIntent(scope, approval, correlation, SendBatchKeys.Create(Product, Channel, scope.Tenant, correlation, 0));
    }

    /// <summary>不同階段的三份純值檔須共同指向同輪已確認的審核單。未知或缺檔仍留原批次對帳。</summary>
    private DeliveryAccepted ReadAcceptedDelivery()
    {
        var pending = Read<Confirmed>(".approval-confirmed.json");
        var intent = Read<DeliveryIntent>(".approval-delivery-intent.json");
        var accepted = Read<DeliveryAccepted>(".approval-delivery-accepted.json");
        if (pending.Scope != scope || pending.Approval == Guid.Empty || pending.Version == 0 ||
            intent != CreateDeliveryIntent(pending.Approval) || accepted.Intent != intent || accepted.Record == Guid.Empty ||
            accepted.RequestHash is not { Length: 64 } || !accepted.RequestHash.All(char.IsAsciiHexDigitUpper))
            throw Rejected();
        return accepted;
    }

    /// <summary>要求欄位存在且型別和值都完全相同，避免缺值被投影成整數零。</summary>
    private static bool Matches<T>(Entity row, string field, T expected) =>
        row.Attributes.TryGetValue(field, out var value) && Equals(value, expected);

    /// <summary>只產生本輪測試事件的合成卡片資料，實際建立須由有界產品服務執行。</summary>
    internal ApprovalRequest Request() =>
        new(EventType, scope.Tenant, EntityName, scope.Run, "三大產品共通層 M1 審核",
            [new("測試租戶", "測試甲教會")], [], ValidFor, ApproverFeature);

    /// <summary>最少投影，不讀 token hash。四欄全等及最多兩列用來查明重複或未知結果。</summary>
    internal QueryExpression QueryEvent()
    {
        var query = new QueryExpression(EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_approvalid", "new_tenantid", "new_type", "new_subjectentity", "new_subjectid",
                "new_approverfeature", "new_expiresat", "statecode", "new_status", "new_decidedby", "new_decidedat", "new_rejectreason")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.Tenant);
        query.Criteria.AddCondition("new_type", ConditionOperator.Equal, EventType);
        query.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, EntityName);
        query.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, scope.Run.ToString("N"));
        return query;
    }

    /// <summary>獨立讀回須與已返回卡片的正式 ID、狀態及到期時間一致才保存確認，不保存卡片或 token。</summary>
    internal void ConfirmPending(Guid id, DateTimeOffset expires, EntityCollection rows)
    {
        var row = RequireOwnedRow(rows, id, expires);
        RequirePending(row);
        var version = RequireVersion(row.RowVersion);
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-confirmed.json")), new Confirmed(scope, id, expires, version));
    }

    /// <summary>
    /// 持 M1 測試鎖的 owner 以本輪已確認、從未進入手機步驟的原待審版本清理單筆。
    /// 條件刪除前落檔，避免讀回之後的晚到決定被刪。送出後不盲重送，成功回應才另開
    /// 有界唯讀租約查原主鍵及原事件。F8 權限仍由已核定 F12 角色關聯清理處理。
    /// </summary>
    internal void DeleteMachinePending(OrganizationDefinition target, IOrganizationConnector connector, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: OrganizationName, Kind: "test", Host: "https://goodshepherd20.speechmessage.com.tw" })
            throw Rejected();
        RequireMachineDeleteAvailable();
        var confirmed = Read<Confirmed>(".approval-confirmed.json");
        if (confirmed.Scope != scope || confirmed.Version == 0) throw Rejected();

        using (var write = M1ShepherdMachinePush.OpenVerified(connector, target, scope.Organization, ct))
        {
            var readOnly = new ReadOnlyOrganizationService(write.Service);
            var row = RequireOwnedRow(readOnly.RetrieveMultiple(QueryEvent()), confirmed.Approval, confirmed.Expires);
            RequirePending(row);
            if (RequireVersion(row.RowVersion) != confirmed.Version) throw Rejected();
            using (OpenPhaseClaim())
            {
                RequireMachineDeleteAvailable();
                ct.ThrowIfCancellationRequested();
                _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(MachineDeleteIntent)), confirmed);
            }
            ct.ThrowIfCancellationRequested();
            if (write.Service.Execute(new DeleteRequest
            {
                Target = new EntityReference(EntityName, confirmed.Approval) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            }) is not DeleteResponse) throw Rejected();
        }

        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35)))
        using (var verification = M1ShepherdMachinePush.OpenVerified(connector, target, scope.Organization, deadline.Token))
        {
            RequireAbsentApproval(new ReadOnlyOrganizationService(verification.Service), confirmed.Approval, deadline.Token);
        }
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(MachineDeleteConfirmed)), confirmed);
    }

    /// <summary>新租約同時查原主鍵與原事件；同事件換主鍵也不是成功。</summary>
    private void RequireAbsentApproval(ReadOnlyOrganizationService service, Guid approval, CancellationToken ct)
    {
        var query = QueryEvent();
        var identity = new FilterExpression(LogicalOperator.Or);
        identity.AddCondition("new_approvalid", ConditionOperator.Equal, approval);
        identity.AddFilter(query.Criteria);
        query.Criteria = identity;
        query.ColumnSet = new ColumnSet("new_approvalid");
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
    }

    /// <summary>只在本地階段轉換期間獨占同輪原意圖；寫入遠端前交還 handle，不等待其他執行緒或程序。</summary>
    private FileStream OpenPhaseClaim() =>
        new(PathFor(".approval-intent.json"), FileMode.Open, FileAccess.Read, FileShare.None);

    /// <summary>初檢及獨占發布前重查。任何送卡、手機決定或刪除證據都保留原狀並拒絕。</summary>
    private void RequireMachineDeleteAvailable()
    {
        RequireNoMachineDelete();
        RequireUnused(PathFor(".approval-delivery-intent.json"));
        RequireUnused(PathFor(".approval-delivery-accepted.json"));
        RequireUnused(PathFor(".approval-first-decision.json"));
    }

    /// <summary>送卡及清理共用這項拒絕；讀不到狀態也不得當作不存在。</summary>
    private void RequireNoMachineDelete()
    {
        RequireUnused(PathFor(MachineDeleteIntent));
        RequireUnused(PathFor(MachineDeleteConfirmed));
    }

    /// <summary>不得從缺少狀態或帶有任何決定欄位的列推論仍待審。</summary>
    private static void RequirePending(Entity row)
    {
        if (!Choice(row, "new_status", 100000000) || row.Contains("new_decidedby") ||
            row.Contains("new_decidedat") || row.Contains("new_rejectreason")) throw Rejected();
    }

    /// <summary>手機第一次核准後保存同列的決定時間及版本；既有收據不得覆寫。</summary>
    internal void RecordFirstApproval(EntityCollection rows)
    {
        var approved = ReadApproved(rows);
        _ = SchemaFiles.WriteNew(root, Path.GetFileName(PathFor(".approval-first-decision.json")), approved);
    }

    /// <summary>
    /// 手機第二次點擊後，以另一份讀回比對第一次後的版本、時間及正式身分。
    /// 回傳候選交外層在完整清理交易中執行，刪除與回讀不由本檔負責。
    /// </summary>
    internal DeleteRequest PrepareApprovedDelete(EntityCollection rows)
    {
        var first = Read<Decision>(".approval-first-decision.json");
        var current = ReadApproved(rows);
        if (current != first) throw Rejected();

        return new DeleteRequest
        {
            Target = new EntityReference(EntityName, current.Approval) { RowVersion = current.Version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>只讀同一已確認審核的核准事實，以待審版本作為演進下限。Contact 必須是寫前保存的 F12 會友。</summary>
    private Decision ReadApproved(EntityCollection rows)
    {
        var confirmed = Read<Confirmed>(".approval-confirmed.json");
        if (confirmed.Scope != scope || confirmed.Version == 0) throw Rejected();

        var row = RequireOwnedRow(rows, confirmed.Approval, confirmed.Expires);
        if (!Choice(row, "new_status", 100000001) || !Reference(row, "new_decidedby", "contact", scope.Approver) ||
            row.Contains("new_rejectreason") || !TryUtc(row, "new_decidedat", out var decided) ||
            decided < confirmed.Expires - ValidFor || decided >= confirmed.Expires || RequireVersion(row.RowVersion) <= confirmed.Version)
            throw Rejected();
        return new Decision(scope, confirmed.Approval, decided, row.RowVersion);
    }

    /// <summary>全列檢查正式身分、事件四欄、功能、啟用及 UTC 期限；缺列、分頁或多列均拒絕。</summary>
    private Entity RequireOwnedRow(EntityCollection rows, Guid id, DateTimeOffset expires)
    {
        if (id == Guid.Empty || expires.Offset != TimeSpan.Zero || expires.Ticks % TimeSpan.TicksPerSecond != 0 ||
            expires <= DateTimeOffset.UnixEpoch + ValidFor || rows is null || rows.MoreRecords || rows.Entities.Count != 1)
            throw Rejected();

        var row = rows.Entities[0];
        if (row is null || row.Id != id || row.LogicalName != EntityName || row.GetAttributeValue<Guid>("new_approvalid") != id ||
            !Reference(row, "new_tenantid", "account", scope.Tenant) || row.GetAttributeValue<string>("new_type") != EventType ||
            row.GetAttributeValue<string>("new_subjectentity") != EntityName || row.GetAttributeValue<string>("new_subjectid") != scope.Run.ToString("N") ||
            row.GetAttributeValue<string>("new_approverfeature") != ApproverFeature || !Choice(row, "statecode", 0) ||
            !TryUtc(row, "new_expiresat", out var storedExpiry) || storedExpiry != expires) throw Rejected();
        return row;
    }

    /// <summary>使用固定副檔名及已驗證回合 ID，不從手機、租戶文字或 SDK 回應組成檔名。</summary>
    private string PathFor(string suffix)
    {
        if (!Path.IsPathFullyQualified(root) || scope.Run == Guid.Empty ||
            scope.Organization == Guid.Empty || scope.Tenant == Guid.Empty || scope.Approver == Guid.Empty) throw Rejected();
        var path = Path.Combine(root, scope.Run.ToString("N") + suffix);
        SchemaDeploymentCli.EnsureNoLinks(path);
        return path;
    }

    /// <summary>嚴格限制檔案與 JSON 深度；只擁有本次串流，格式或檔案故障不自動補建。</summary>
    private T Read<T>(string suffix) where T : class
    {
        try
        {
            using var stream = new FileStream(PathFor(suffix), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 2048) throw Rejected();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            return document.RootElement.Deserialize<T>(ReceiptJson) ?? throw Rejected();
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw new InvalidDataException("M1 approval evidence could not be read.", failure);
        }
    }

    /// <summary>只接受資料庫提供的十進位非零版本，保留原字串交 SDK 做精確 CAS。</summary>
    private static ulong RequireVersion(string? value) =>
        value is { Length: >= 1 and <= 20 } && value[0] != '0' &&
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version != 0
            ? version : throw Rejected();

    /// <summary>SDK 對 UTC 資料可能省略 Kind；兩種 UTC 投影等價，Local 一律拒絕。</summary>
    private static bool TryUtc(Entity row, string field, out DateTimeOffset utc)
    {
        if (row.Attributes.TryGetValue(field, out var value) && value is DateTime { Kind: not DateTimeKind.Local } date && date != default)
        {
            utc = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));
            return true;
        }
        utc = default;
        return false;
    }

    /// <summary>lookup 的正式主鍵與邏輯類型都是證據，顯示名稱不參與。</summary>
    private static bool Reference(Entity row, string field, string type, Guid id) =>
        row.Attributes.TryGetValue(field, out var value) && value is EntityReference reference && reference.LogicalName == type && reference.Id == id;

    /// <summary>只接受 SDK choice 型別，不把缺欄或裸整數推論為有效狀態。</summary>
    private static bool Choice(Entity row, string field, int expected) =>
        row.Attributes.TryGetValue(field, out var value) && value is OptionSetValue choice && choice.Value == expected;

    /// <summary>固定故障文字不回顯收據內容、個資、組織資料或 SDK 回應。</summary>
    private static InvalidDataException Rejected() => new("M1 approval scope or evidence is incomplete.");

    /// <summary>寫前檔僅有回合與組織、租戶、聯絡人的正式身分；回合作本輪單一審核事件鍵。</summary>
    private sealed record Scope(Guid Run, Guid Organization, Guid Tenant, Guid Approver);

    /// <summary>F8 權限的寫前及讀回證據綁定本輪、角色與正式候選 ID，供未知提交對帳及 F12 清理。</summary>
    private sealed record PermissionGrant(Scope Scope, Guid Role, Guid Permission);

    /// <summary>確認檔綁原 scope、正式審核 ID、期限及待審版本；不持有任何憑據。</summary>
    private sealed record Confirmed(Scope Scope, Guid Approval, DateTimeOffset Expires, ulong Version);

    /// <summary>只保留本回合、正式核准單與穩定批次鍵，故障時用來核對是否已有實際寫入。</summary>
    private sealed record DeliveryIntent(Scope Scope, Guid Approval, string Correlation, string BatchKey);

    /// <summary>留存 F5 正式紀錄主鍵及單次 HTTP 200 收據的雜湊，供以新租約獨立讀回。</summary>
    private sealed record DeliveryAccepted(DeliveryIntent Intent, Guid Record, string RequestHash);

    /// <summary>另一租約所讀的原受理資料版本，不持有手機或 LINE 回覆。</summary>
    private sealed record DeliveryVersion(Scope Scope, Guid Record, string Version);

    /// <summary>單交易的精確刪除證據，逾時後供唯讀查原事件及正式鍵，不供重送。</summary>
    private sealed record PhoneDeletion(Scope Scope, Guid Approval, string ApprovalVersion, Guid Record, string RecordVersion,
        string Batch, ReplyKey[] Replies);

    /// <summary>第一次核准後的獨立讀回。第二次按鍵後精確比對，避免未驗證覆寫仍放行。</summary>
    private sealed record Decision(Scope Scope, Guid Approval, DateTimeOffset At, string Version);
}
