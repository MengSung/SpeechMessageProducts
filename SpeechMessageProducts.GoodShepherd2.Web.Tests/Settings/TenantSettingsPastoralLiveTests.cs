/*
檔案整體說明
目的與定位：G1-6 的 LiveGS2 驗收，使用 F12 已建好的 g201 測試教會，檢查牧養設定的正式 D365 寫入、讀回及循環拒絕。
主要流程：先排他取得線 B／G1-6 的 D365 鎖，讀取受限 F12 清冊，使用本站原有測試組態連到固定 goodshepherd20，重新核對帳戶測試旗標、Contact 歸屬、有效 admin role 與 F8 教會級讀寫權限。若該 Contact 尚無角色指派，先以本輪預先保存的 GUID／名稱暫時指派核定 admin role；若已有唯一有效指派則借用而不取得刪除權。接著核對已發布鍵與空白基線，透過正式牧養資料層新增根節點及子節點、讀回設定版次與父子關係，並嘗試將根節點搬到子節點之下，確認循環在交易前被拒絕且原狀不變。
清理只依本輪預先記錄的正式節點／事件鍵，逐欄核對教會、名稱、父節點、事件、列版本與設定內容後，以同一 ExecuteTransactionRequest 條件刪除本輪節點、應用程式稽核及原先不存在的牧養設定列；最後逐鍵讀回空基線。僅當本輪建立的角色指派 ID、名稱、Contact、Role 與啟用狀態仍完全吻合時才精確刪除並讀回。既有指派不刪除。資料衝突、結果未明或版本改變時停止擴大清理並保留原意圖，供同一原鍵續查。
使用邊界與維護：只允許 goodshepherd20 的單一 g201 F12 教會與清冊 Contact，不使用真實 LINE 身分、不連 LINE、不部署、不改 D365 結構。F8 每次即時查詢，SDK 由 GoodShepherd2SchedulingCrmLease 短期擁有。受限 User Secrets 只由既有測試組態 helper 讀取，不輸出或複製。證據只保留測試識別及固定結果，不保存認證資料。
驗證方式：需明確以 Category=LiveGS2、WP=G1-6 執行；一般 Release filter 排除此檔。沒有同輪 F12 清冊、D365 鎖、正確組織、權限或空基線時，在任何資料寫入前拒絕。此測試不代表 LIFF 手機、LINE、維運 SQL 或外部雙模型審查通過。
*/
using System.Globalization;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>在核定 F12 教會驗證教會設定版本、牧養節點交易及循環拒絕，並逐筆清理本輪資料。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-6")]
public sealed class TenantSettingsPastoralLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private const string AccountUrl = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";
    private const int Active = 0;
    private const int Yes = 100000001;
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid AdministratorRole = new("cf7c787a-c490-4058-aa93-a10f1ec7f029");

    /// <summary>以一筆 root、一筆 child 驗證 D365 世代與拓撲，循環候選必須在提交前拒絕，最後回到空基線。</summary>
    [Fact]
    public async Task LiveGS2_G1_6_PastoralSettingsWriteReadAndRejectCycle()
    {
        using var liveLock = D365LiveLock.Acquire();
        var f12 = ReadF12Identities();
        var tag = Guid.NewGuid().ToString("N");
        var prefix = "GS2B-G16-" + tag + "-";
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var rootEvent = Guid.NewGuid();
        var childEvent = Guid.NewGuid();
        var cycleEvent = Guid.NewGuid();
        var roleAssignmentId = Guid.NewGuid();
        var roleAssignmentName = prefix + "admin-assignment";
        var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G1-6", "pastoral-live-" + tag);
        Directory.CreateDirectory(evidenceDirectory);
        var intentPath = Path.Combine(evidenceDirectory, "intent.json");
        var intent = new LiveIntent(DateTimeOffset.UtcNow, F12Code, tag, prefix, f12.AccountId, f12.ContactId,
            roleAssignmentId, roleAssignmentName, rootId, childId, rootEvent, childEvent, cycleEvent);
        await WriteNewJsonAsync(intentPath, intent, CancellationToken.None);

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var diagnostics = new ExceptionDiagnostics(
            Path.Combine(evidenceDirectory, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var access = new DataverseAccessPolicy(
            cancellationToken => new AccessLease(manager.Acquire(cancellationToken)), diagnostics, Product);
        var actor = new Actor(f12.ContactId, f12.AccountId, Product);
        var liffActor = new LiffActor(f12.ContactId, f12.AccountId, []);
        var host = new TenantSettingsHostService(access, manager, TimeProvider.System, Organization);

        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        F12AdminRoleAssignmentLease? roleAssignment = null;
        bool roleAssignmentCleanupSucceeded = false;
        string stage = "temporary-admin-assignment";
        int createdNodes = 0;
        int readBackNodes = 0;
        int auditRowsRead = 0;
        bool cycleRejected = false;
        bool? baselineSettingPresent = null;
        int baselineNodeCount = -1;
        int baselineVersion = -1;
        string? tenantSettingKeyStatus = null;
        string? tenantSettingKeyFields = null;
        bool? tenantSettingConcurrency = null;
        try
        {
            roleAssignment = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => F12AdminRoleAssignmentLease.Ensure(service, f12.AccountId, f12.ContactId,
                    AdministratorRole, roleAssignmentId, roleAssignmentName), deadline.Token);

            stage = "F8-permission-check";
            VerifyF8(await access.AuthorizeAsync(actor, D365PastoralTreeStore.EntityName, AccessOperation.Read,
                new DataScope(f12.AccountId, null, null), deadline.Token), "Read");
            VerifyF8(await access.AuthorizeAsync(actor, D365PastoralTreeStore.EntityName, AccessOperation.Create,
                new DataScope(f12.AccountId, null, null), deadline.Token), "Create");
            VerifyF8(await access.AuthorizeAsync(actor, D365PastoralTreeStore.EntityName, AccessOperation.Update,
                new DataScope(f12.AccountId, null, null), deadline.Token), "Update");

            stage = "empty-baseline";
            var baseline = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                stage = "baseline-church-readback";
                VerifyF12Church(service, f12.AccountId, deadline.Token);
                stage = "baseline-contact-readback";
                VerifyF12Contact(service, f12.ContactId, f12.AccountId, deadline.Token);
                stage = "baseline-tenantsetting-key";
                var tenantSettingMetadata = service.Execute(new RetrieveEntityRequest
                {
                    LogicalName = D365TenantSettingsStore.EntityName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = false
                }) as RetrieveEntityResponse;
                if (tenantSettingMetadata?.EntityMetadata is { LogicalName: "new_tenantsetting" } published)
                {
                    tenantSettingConcurrency = published.IsOptimisticConcurrencyEnabled;
                    var matchingKeys = published.Keys?.Where(key => key?.LogicalName == "new_ak_tenantsetting").Take(2).ToArray();
                    if (matchingKeys is [{ } key])
                    {
                        tenantSettingKeyStatus = key.EntityKeyIndexStatus.ToString();
                        tenantSettingKeyFields = key.KeyAttributes is null ? null : string.Join(",", key.KeyAttributes);
                    }
                    else
                    {
                        tenantSettingKeyStatus = matchingKeys is { Length: > 1 } ? "duplicate" : "missing";
                    }
                }
                else
                {
                    tenantSettingKeyStatus = "entity-missing-or-mismatched";
                }
                var authoritativeKey = D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
                    "new_ak_tenantsetting", "new_settingkey", requireConcurrency: true, scopeField: "new_tenantid");
                tenantSettingKeyStatus = authoritativeKey.EntityKeyIndexStatus.ToString();
                tenantSettingKeyFields = string.Join(",", authoritativeKey.KeyAttributes);
                stage = "baseline-pastoralnode-key";
                D365TenantSettingsStore.VerifyPublishedKey(service, D365PastoralTreeStore.EntityName,
                    "new_ak_pastoralnode", "new_code", requireConcurrency: true);
                stage = "baseline-auditentry-key";
                D365TenantSettingsStore.VerifyPublishedKey(service, "new_auditentry",
                    "new_ak_auditevent", "new_eventid", requireConcurrency: false);
                stage = "baseline-setting-query";
                var setting = D365TenantSettingsStore.ReadCurrent(service, f12.AccountId, SettingKeys.PastoralStructure);
                stage = "baseline-pastoral-tree-query";
                var tree = D365PastoralTreeStore.Read(service, Organization, actor, deadline.Token);
                if (setting is null && tree.Nodes.Count == 0 && tree.Version == 0)
                    return true;
                stage = "baseline-result-check";
                baselineSettingPresent = setting is not null;
                baselineNodeCount = tree.Nodes.Count;
                baselineVersion = tree.Version;
                if (setting is not null || tree.Nodes.Count != 0 || tree.Version != 0)
                    throw new InvalidOperationException("G1-6 g201 pastoral baseline is not empty.");
                return true;
            }, deadline.Token);
            Assert.True(baseline);

            stage = "root-create";
            var firstVersion = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => D365PastoralTreeStore.Edit(service, Organization, actor, rootId,
                    prefix + "root", null, 0, rootEvent, DateTimeOffset.UtcNow, deadline.Token), deadline.Token);
            if (firstVersion != 1)
                throw new InvalidOperationException("G1-6 first pastoral setting version did not equal one.");
            createdNodes = 1;

            stage = "root-readback";
            var root = await host.ReadPastoralTreeAsync(liffActor, deadline.Token);
            RequireNode(root, rootId, prefix + "root", null, 1);
            readBackNodes = 1;

            stage = "child-create";
            var secondVersion = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => D365PastoralTreeStore.Edit(service, Organization, actor, childId,
                    prefix + "child", rootId, root.Version, childEvent, DateTimeOffset.UtcNow, deadline.Token), deadline.Token);
            if (secondVersion != 2)
                throw new InvalidOperationException("G1-6 second pastoral setting version did not equal two.");
            createdNodes = 2;

            stage = "parent-child-readback";
            var tree = await host.ReadPastoralTreeAsync(liffActor, deadline.Token);
            RequireNode(tree, rootId, prefix + "root", null, 2);
            RequireNode(tree, childId, prefix + "child", rootId, 2);
            readBackNodes = 2;

            stage = "cycle-rejected";
            Action cycleAttempt = () =>
            {
                _ = GoodShepherd2SchedulingCrmLease.Execute<int>(manager, Organization,
                    service => D365PastoralTreeStore.Edit(service, Organization, actor, rootId,
                        null, childId, tree.Version, cycleEvent, DateTimeOffset.UtcNow, deadline.Token),
                    deadline.Token);
            };
            var cycle = Record.Exception(cycleAttempt);
            if (cycle is not PastoralTreeInputException)
                throw new InvalidOperationException("G1-6 cycle candidate was not rejected by the pastoral data layer.");
            cycleRejected = true;

            stage = "cycle-no-write-readback";
            var afterCycle = await host.ReadPastoralTreeAsync(liffActor, deadline.Token);
            RequireNode(afterCycle, rootId, prefix + "root", null, 2);
            RequireNode(afterCycle, childId, prefix + "child", rootId, 2);
            if (afterCycle.Version != tree.Version)
                throw new InvalidOperationException("G1-6 cycle rejection changed the pastoral setting version.");
            auditRowsRead = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => ReadOwnedAuditRows(service, f12.AccountId, f12.ContactId,
                    [rootEvent, childEvent], [rootId, childId], prefix, deadline.Token).Count, deadline.Token);
            if (auditRowsRead != 2)
                throw new InvalidOperationException("G1-6 expected two exact pastoral audit rows.");
            var cycleAuditCount = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => CountAuditRows(service, cycleEvent, deadline.Token), deadline.Token);
            if (cycleAuditCount != 0)
                throw new InvalidOperationException("G1-6 rejected cycle unexpectedly produced an audit row.");
            stage = "readback-complete";
        }
        catch (Exception error)
        {
            operationFailure = error;
        }

        try
        {
            using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cleanup = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => CleanupOwnedData(service, f12.AccountId, f12.ContactId,
                    rootId, childId, rootEvent, childEvent, prefix, cleanupDeadline.Token), cleanupDeadline.Token);
            if (cleanup.RemovedNodes != createdNodes || cleanup.RemovedAudits != createdNodes || !cleanup.SettingRemoved)
                throw new InvalidOperationException("G1-6 exact cleanup did not match the confirmed owned rows.");
            var restored = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                VerifyF12Church(service, f12.AccountId, cleanupDeadline.Token);
                var setting = D365TenantSettingsStore.ReadCurrent(service, f12.AccountId, SettingKeys.PastoralStructure);
                var tree = D365PastoralTreeStore.Read(service, Organization, actor, cleanupDeadline.Token);
                return setting is null && tree.Nodes.Count == 0 && tree.Version == 0;
            }, cleanupDeadline.Token);
            if (!restored)
                throw new InvalidOperationException("G1-6 g201 pastoral baseline was not restored.");
        }
        catch (Exception error)
        {
            cleanupFailure = error;
        }

        try
        {
            if (roleAssignment is { CreatedByThisRound: true } ownedAssignment)
            {
                using var assignmentCleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                    service =>
                    {
                        F12AdminRoleAssignmentLease.Cleanup(service, ownedAssignment);
                        return true;
                    }, assignmentCleanupDeadline.Token);
            }
            roleAssignmentCleanupSucceeded = roleAssignment is not null;
        }
        catch (Exception error)
        {
            cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error);
        }

        var receipt = new LiveReceipt(DateTimeOffset.UtcNow, F12Code, roleAssignment?.AssignmentId,
            roleAssignment?.CreatedByThisRound == true, roleAssignmentCleanupSucceeded, baselineSettingPresent,
            baselineNodeCount, baselineVersion, tenantSettingKeyStatus, tenantSettingKeyFields,
            tenantSettingConcurrency, createdNodes, readBackNodes, auditRowsRead, cycleRejected,
            cleanupFailure is null, stage,
            FailureType(operationFailure), FailureType(cleanupFailure));
        var receiptPath = Path.Combine(evidenceDirectory, "readback.json");
        await WriteNewJsonAsync(receiptPath, receipt, CancellationToken.None);
        var receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath)));
        output.WriteLine("G1-6 LiveGS2 receipt SHA-256 " + receiptHash);

        if (cleanupFailure is not null)
            throw new InvalidOperationException("G1-6 precise cleanup failed (" + cleanupFailure.GetType().Name + ").");
        if (operationFailure is not null)
            throw new InvalidOperationException("G1-6 pastoral live case failed at " + stage + " (" + operationFailure.GetType().Name + ").");
        Assert.Equal(2, createdNodes);
        Assert.Equal(2, readBackNodes);
        Assert.Equal(2, auditRowsRead);
        Assert.True(cycleRejected);
    }

    /// <summary>只接受 F8 明確允許的同教會整體範圍，拒絕窄範圍及其他狀態。</summary>
    private static void VerifyF8(AccessDecision decision, string operation)
    {
        if (decision is not { Allowed: true, Scope: ScopeLevel.Tenant })
            throw new InvalidOperationException("G1-6 F8 did not confirm tenant-level " + operation +
                " permission (" + decision.ReasonCode + ").");
    }

    /// <summary>在本次固定組織租約中重讀 F12 旗標；本機 manifest 僅提供候選識別，不構成目前權威。</summary>
    private static void VerifyF12Church(IOrganizationService service, Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", accountId, new ColumnSet("new_tenantcode", "new_product",
            "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account", Id: var id } || id != accountId ||
            account.GetAttributeValue<string>("new_tenantcode") != F12Code ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes })
            throw new InvalidOperationException("G1-6 g201 is not the active GoodShepherd2 test church.");
    }

    /// <summary>重讀 F12 管理 Contact 的啟用狀態及直接教會歸屬，拒絕清冊以外的操作者。</summary>
    private static void VerifyF12Contact(IOrganizationService service, Guid contactId, Guid accountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", contactId, new ColumnSet("statecode", "parentcustomerid"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact", Id: var id } || id != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != accountId)
            throw new InvalidOperationException("G1-6 g201 operator Contact is not active in the F12 church.");
    }

    /// <summary>逐鍵取得預先配置的 root／child 回讀，並驗證穩定主鍵、名稱及父節點。</summary>
    private static void RequireNode(PastoralTreeView tree, Guid id, string name, Guid? parentId, int version)
    {
        if (tree.Version != version || tree.Nodes.SingleOrDefault(node => node.Id == id) is not { } node ||
            node.Name != name || node.ParentId != parentId)
            throw new InvalidOperationException("G1-6 pastoral tree readback did not match this operation.");
    }

    /// <summary>清理前完整驗證事件、稽核、設定與節點所有權，再以原版次一筆交易恢復空白基線。</summary>
    private static CleanupResult CleanupOwnedData(IOrganizationService service, Guid accountId, Guid contactId,
        Guid rootId, Guid childId, Guid rootEvent, Guid childEvent, string prefix, CancellationToken ct)
    {
        VerifyF12Church(service, accountId, ct);
        var root = ReadOwnedNode(service, accountId, rootId, prefix + "root", null, ct);
        var child = ReadOwnedNode(service, accountId, childId, prefix + "child", rootId, ct);
        var audits = ReadOwnedAuditRows(service, accountId, contactId,
            [rootEvent, childEvent], [rootId, childId], prefix, ct);
        var existingNodes = new[] { root, child }.Where(row => row is not null).ToArray();
        if (existingNodes.Length != audits.Count ||
            (root is null) != !audits.Any(row => row.GetAttributeValue<string>("new_eventid") == rootEvent.ToString("D")) ||
            (child is null) != !audits.Any(row => row.GetAttributeValue<string>("new_eventid") == childEvent.ToString("D")))
            throw new InvalidOperationException("G1-6 owned D365 rows and audit rows do not form complete transactions.");

        var setting = D365TenantSettingsStore.ReadCurrent(service, accountId, SettingKeys.PastoralStructure);
        if (existingNodes.Length == 0)
        {
            if (setting is not null || audits.Count != 0)
                throw new InvalidOperationException("G1-6 cleanup found unowned pastoral leftovers.");
            return new CleanupResult(0, 0, true);
        }

        if (setting is null || setting.GetAttributeValue<int>("new_settingversion") != existingNodes.Length ||
            setting.GetAttributeValue<string>("new_value") is not { Length: <= 256 } json ||
            !IsEmptyPastoralSetting(json, existingNodes.Length))
            throw new InvalidOperationException("G1-6 pastoral setting changed after this operation.");

        var requests = new OrganizationRequestCollection();
        foreach (var row in existingNodes.OrderBy(row => row!.Id == childId ? 0 : 1))
            requests.Add(ConditionalDelete(row!));
        foreach (var audit in audits)
            requests.Add(ConditionalDelete(audit));
        requests.Add(ConditionalDelete(setting));
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("G1-6 exact cleanup transaction was not confirmed.");
        return new CleanupResult(existingNodes.Length, audits.Count, true);
    }

    /// <summary>讀取預定正式節點，若不存在回空值；存在時必須完全吻合本輪識別及教會才能交清理。</summary>
    private static Entity? ReadOwnedNode(IOrganizationService service, Guid accountId, Guid id, string name,
        Guid? parentId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Entity row;
        try
        {
            row = service.Retrieve(D365PastoralTreeStore.EntityName, id,
                new ColumnSet("new_tenantid", "new_name", "new_code", "new_parentnodeid", "statecode"));
        }
        catch (FaultException<OrganizationServiceFault> fault) when (
            fault.Detail?.ErrorCode == unchecked((int)0x80040217))
        {
            return null;
        }
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: D365PastoralTreeStore.EntityName } || row.Id != id ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != accountId || row.GetAttributeValue<string>("new_name") != name ||
            row.GetAttributeValue<string>("new_code") != id.ToString("N") ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
            ReferenceId(row, "new_parentnodeid") != parentId || string.IsNullOrWhiteSpace(row.RowVersion))
            throw new InvalidOperationException("G1-6 node identity or scope changed; exact cleanup refused.");
        return row;
    }

    /// <summary>按預先配置的事件鍵查稽核，逐筆核對教會、Contact、實體及本輪 node ID。</summary>
    private static System.Collections.ObjectModel.ReadOnlyCollection<Entity> ReadOwnedAuditRows(IOrganizationService service, Guid accountId,
        Guid contactId, Guid[] eventIds, Guid[] recordIds, string prefix, CancellationToken ct)
    {
        var rows = new List<Entity>(eventIds.Length);
        for (var index = 0; index < eventIds.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression("new_auditentry")
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_eventid", "new_tenantid", "new_actorcontactid", "new_entity",
                    "new_recordid", "new_name", "new_field", "new_before", "new_after", "new_at", "statecode")
            };
            query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventIds[index].ToString("D"));
            var found = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (found is null || found.MoreRecords || found.Entities.Count > 1)
                throw new InvalidOperationException("G1-6 audit event key is ambiguous.");
            if (found.Entities.Count == 0)
                continue;
            var row = found.Entities[0];
            if (row is not { LogicalName: "new_auditentry" } || row.Id == Guid.Empty ||
                row.GetAttributeValue<string>("new_eventid") != eventIds[index].ToString("D") ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } || owner != accountId ||
                row.GetAttributeValue<EntityReference>("new_actorcontactid") is not { LogicalName: "contact", Id: var actor } || actor != contactId ||
                row.GetAttributeValue<string>("new_entity") != D365PastoralTreeStore.EntityName ||
                row.GetAttributeValue<string>("new_recordid") != recordIds[index].ToString("D") ||
                row.GetAttributeValue<string>("new_name") != "教會設定異動" ||
                row.GetAttributeValue<string>("new_after") is not { } after || !after.Contains(prefix, StringComparison.Ordinal) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active } ||
                string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("G1-6 audit row does not match the test operation.");
            rows.Add(row);
        }
        return rows.AsReadOnly();
    }

    /// <summary>查回被拒絕候選的原事件鍵，確保循環驗證失敗前沒有產生任何持久稽核列。</summary>
    private static int CountAuditRows(IOrganizationService service, Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression("new_auditentry")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_eventid")
        };
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventId.ToString("D"));
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("G1-6 rejected event audit key is ambiguous.");
        return rows.Entities.Count;
    }

    /// <summary>使用正式列的已驗 RowVersion 建立 SDK 條件刪除。</summary>
    private static DeleteRequest ConditionalDelete(Entity row)
    {
        if (row.Id == Guid.Empty || row.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
            throw new InvalidOperationException("G1-6 cleanup row has no valid RowVersion.");
        return new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>牧養世代列只允許版本外層加空物件，避免清理其他設定內容。</summary>
    private static bool IsEmptyPastoralSetting(string json, int version)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        return document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.GetProperty("version").GetInt32() == version &&
            document.RootElement.GetProperty("value").ValueKind == JsonValueKind.Object &&
            !document.RootElement.GetProperty("value").EnumerateObject().Any();
    }

    /// <summary>查詢父節點時保留 null 根節點語意，不接受錯型或其他實體。</summary>
    private static Guid? ReferenceId(Entity row, string field)
    {
        if (!row.Attributes.TryGetValue(field, out var value) || value is null)
            return null;
        return value is EntityReference { LogicalName: D365PastoralTreeStore.EntityName, Id: var id } && id != Guid.Empty
            ? id : throw new InvalidOperationException("G1-6 parent reference is invalid.");
    }

    /// <summary>限制清冊只可為核定 g201/GoodShepherd2/goodshepherd20，並提取唯一 Account 與 Contact。</summary>
    private static F12Identities ReadF12Identities()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (ReadText(root, "organization") != "goodshepherd20" || ReadText(root, "product") != Product ||
            ReadText(root, "code") != F12Code || ReadText(root, "creationOutcome") != "confirmed" ||
            !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("G1-6 F12 manifest is not the approved g201 test manifest.");
        var accounts = ReadIds(records, "account");
        var contacts = ReadIds(records, "contact");
        return accounts.Length == 1 && contacts.Length == 1
            ? new F12Identities(accounts[0], contacts[0])
            : throw new InvalidOperationException("G1-6 F12 manifest must contain exactly one Account and Contact.");
    }

    /// <summary>提取指定實體的非空正式識別，不輸出清冊原文或其他列。</summary>
    private static Guid[] ReadIds(JsonElement records, string entity) => records.EnumerateArray()
        .Where(record => ReadText(record, "entity") == entity)
        .Select(record => Guid.TryParseExact(ReadText(record, "id"), "D", out var id) ? id : Guid.Empty)
        .Where(id => id != Guid.Empty)
        .ToArray();

    /// <summary>只接受單筆 JSON 字串，拒絕重複屬性。</summary>
    private static string? ReadText(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        var found = false;
        string? result = null;
        foreach (var property in element.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (found || property.Value.ValueKind != JsonValueKind.String) return null;
            found = true;
            result = property.Value.GetString();
        }
        return result;
    }

    /// <summary>以新檔、UTF-8 無 BOM、WriteThrough 與 FlushAsync 保存受限本輪意圖或回執。</summary>
    private static async Task WriteNewJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, cancellationToken: ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>只回固定錯誤型別，避免 SDK 診斷包含 D365 資料或設定。</summary>
    private static string? FailureType(Exception? exception) => exception?.GetType().Name;

    /// <summary>建立並持有唯一本輪 D365 鎖；若已有其他 owner，CreateNew 會拒絕操作。</summary>
    private sealed class D365LiveLock : IDisposable
    {
        private readonly string path;
        private readonly string content;
        private readonly FileStream stream;

        private D365LiveLock(string path, string content, FileStream stream)
        {
            this.path = path;
            this.content = content;
            this.stream = stream;
        }

        /// <summary>依 02 §5.1 建立 lane B／G1-6 test-env-d365.lock，從不覆寫舊鎖。</summary>
        internal static D365LiveLock Acquire()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "locks");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "test-env-d365.lock");
            var start = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8))
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var content = $"lane=B wp=G1-6 start={start} purpose=LiveGS2\r\n";
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                1024, FileOptions.WriteThrough);
            try
            {
                stream.Write(new UTF8Encoding(false, true).GetBytes(content));
                stream.Flush(flushToDisk: true);
                return new D365LiveLock(path, content, stream);
            }
            catch
            {
                stream.Dispose();
                if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                    File.Delete(path);
                throw;
            }
        }

        /// <summary>關閉本輪把手後只刪除仍與原 owner 內容完全相符的鎖。</summary>
        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                File.Delete(path);
        }
    }

    /// <summary>F12 唯一教會及管理 Contact 純值；不持有 SDK 或登入憑證。</summary>
    private sealed record F12Identities(Guid AccountId, Guid ContactId);

    /// <summary>只包含已預先寫入受限清冊的本輪識別，不包含使用者輸入或連線資料。</summary>
    private sealed record LiveIntent(DateTimeOffset StartedAtUtc, string F12Code, string Tag, string Prefix,
        Guid AccountId, Guid ContactId, Guid PlannedRoleAssignmentId, string PlannedRoleAssignmentName,
        Guid RootId, Guid ChildId, Guid RootEventId, Guid ChildEventId, Guid CycleEventId);

    /// <summary>固定結果計數與失敗型別，禁止輸出 D365 回應本文或 User Secrets。</summary>
    private sealed record LiveReceipt(DateTimeOffset CompletedAtUtc, string F12Code, Guid? RoleAssignmentId,
        bool RoleAssignmentCreatedByThisRound, bool RoleAssignmentCleanupConfirmed, bool? BaselineSettingPresent,
        int BaselineNodeCount, int BaselineVersion, string? TenantSettingKeyStatus, string? TenantSettingKeyFields,
        bool? TenantSettingConcurrency, int CreatedNodes, int ReadBackNodes, int AuditRowsRead, bool CycleRejected,
        bool CleanupSucceeded, string FinalStage, string? OperationFailureType, string? CleanupFailureType);

    /// <summary>依條件交易回傳清理列數，所有識別均來自本輪 intent.json。</summary>
    private sealed record CleanupResult(int RemovedNodes, int RemovedAudits, bool SettingRemoved);

    /// <summary>把既有 Dataverse 連線池的一次性租約轉交 F8 executor，並保留原故障淘汰與歸還語意。</summary>
    private sealed class AccessLease(IClientLease lease) : IAccessDataverseLease
    {
        /// <summary>只在目前授權呼叫期間借用組織服務，不保留至另一個 Actor 或請求。</summary>
        public IOrganizationService Service => lease.Service;

        /// <summary>將授權查詢故障轉交原連線池，避免不確定連線被後續呼叫重用。</summary>
        public void MarkFaulted() => lease.MarkFaulted();

        /// <summary>歸還由 DataverseAccessPolicy executor 擁有的唯一租約。</summary>
        public void Dispose() => lease.Dispose();
    }
}
