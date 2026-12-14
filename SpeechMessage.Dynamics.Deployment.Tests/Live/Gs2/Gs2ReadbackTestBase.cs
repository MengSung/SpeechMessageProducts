/*
檔案整體說明

目的與定位：本檔是 G1 至 G5 結構批次及其資料讀回測試的實機執行層，將固定測試組織、協作鎖、
部署 SDK 租約、精確資料識別與操作證據集中在同一個有界案例內。
主要功能與流程：先檢查 opt-in 及目標白名單，再以只讀控制代碼核對該工作包 owner 的 D365
鎖，借用既有部署組態與組織寫入鎖；連線後先驗證伺服器身分，再進行已發布 metadata
或資料操作。G2-2 移交線 B 後只接受 lane B 持有的 D365 鎖，其他既有工作包仍核對 lane C。
資料驗收在送出前取得每筆資料正式主鍵、驗證查無舊列並寫入唯一證據；G2-2
先以單一交易建立合成列，於交易外只讀明列的已發布 SavedQuery，再以獨立交易精確清理。
`querytype` 依系統欄位的 Int32 wire type 比對，原 FetchXML 限定本輪單一主鍵。
發布前診斷只保存指定欄位、鍵、雙端關聯的純值或同表欄位序號，供離線重播服務端預設。
信任邊界與隔離：組織、協作鎖根、證據根均由部署契約指定，禁止從測試環境變數改選。
候選教會使用線 C 保留代碼、測試旗標及合成名稱；查詢只限本次預定主鍵或候選代碼。
不讀取正式使用者資料、LINE 或金流。失敗輸出只含核定組織、測試階段、例外類型及 SDK 數字錯誤碼，不讀取 fault 本文。
資源擁有權：每案擁有取消來源、鎖與組態、SDK 租約，依取得反序釋放。WSDL 探索與每次 SDK
傳輸最多十分鐘，整個案例以十二分鐘期限排空；已開始的同步 SDK 呼叫完成才釋放租約。
場地雙交易由專用部分類別管理兩個獨立 writer 租約並在清理前排空。不重試寫入，無長期快取。持久證據只含合成標記與穩定主鍵，供案例中斷後精確查核。
失敗處理與驗證：資料交易內包含所有新建及反序刪除，已知交易失敗由伺服器回滾；
無論回應如何均做獨立、限時精確主鍵確認，並保留原始失敗類型。不對期限後可能才到達
的交易重送或接管刪除。缺鎖、錯組織、舊列相撞、候選殘留及證據寫入故障全部拒絕。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只服務線 C 的單輪結構與資料驗收；借入已驗證的 SDK，不會在各案之間共享可變狀態。</summary>
internal sealed partial class Gs2ReadbackTestBase
{
    /// <summary>G1-0b、G2-0 經使用者核定的讀回組織，不接受其他測試複本。</summary>
    internal const string OrganizationName = "goodshepherd20";

    // G3 差勤及服事的最深測試圖有多層父資料。仍只允許單案最少必要的合成列與有界請求。
    private const int MaximumPhaseCandidates = 12;
    private static readonly TimeSpan TransportTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CaseTimeout = TimeSpan.FromMinutes(12);
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromMinutes(1);
    private static readonly IReadOnlyList<string> ReviewPermissionKeyColumns =
        Array.AsReadOnly(new[] { "new_feature", "new_operation", "new_roleid", "new_scope" });

    private readonly IOrganizationService service;
    private readonly string artifactRoot;
    private readonly CancellationToken cancellationToken;

    /// <summary>由受守門的實機入口或離線合成測試建立，SDK 與證據資料夾均由呼叫端持有。</summary>
    internal Gs2ReadbackTestBase(IOrganizationService service, string artifactRoot, CancellationToken cancellationToken)
    {
        this.service = service;
        this.artifactRoot = artifactRoot;
        this.cancellationToken = cancellationToken;
    }

    /// <summary>從固定白名單與鎖取得案例生命週期；opt-in 失敗在任何磁碟和組態讀取之前結束。</summary>
    internal static void Run(string organization, Action<Gs2ReadbackTestBase> test, string workPackage = "G1-0b")
    {
        var stage = "opt-in";
        try
        {
            Require(organization == OrganizationName, "organization allowlist");
            Require(IsSupportedWorkPackage(workPackage) &&
                Environment.GetEnvironmentVariable("GS2_D365_READBACK") == workPackage, "opt-in");
            using var deadline = new CancellationTokenSource(CaseTimeout);
            var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
            stage = "cooperative environment lock";
            using var laneLock = OpenLaneLock(Path.Combine(common, "lanes", "gs2"), workPackage);
            stage = "catalog and organization lock";
            var repository = DeploymentCli.FindRepositoryRoot();
            var catalog = OrganizationCatalog.Load(repository);
            var target = catalog.GetTest(organization);
            Require(ProductionGuard.Inspect(["test-tenant", "--org", organization], catalog, deadline.Token).Organization == target,
                "organization authorization");
            var organizationRoot = Path.Combine(repository, "artifacts", "d365", target.Name);
            var sharedLocks = DeploymentCli.GetSharedOrganizationLockDirectory();
            SchemaDeploymentCli.EnsureNoLinks(organizationRoot);
            SchemaDeploymentCli.EnsureNoLinks(sharedLocks);
            using var organizationLock = OrganizationWriteLock.Acquire(organizationRoot, TimeSpan.FromSeconds(20), sharedLocks, deadline.Token);
            stage = "connect and verify organization";
            var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configurationOwner = (IDisposable)configuration;
            var connector = new UserSecretsOrganizationConnector(configuration);
            using var lease = connector.Connect(target.Name);
            if (lease.Service is not OnPremiseClient client)
                throw new InvalidDataException("Approved on-premises SDK client required.");
            client.Timeout = TransportTimeout;
            ProductionGuard.VerifyServer(client, target, deadline.Token);
            if (workPackage != "G1-0b")
            {
                VerifyFixedCopyIdentity(client, deadline.Token);
            }
            stage = "data contract";
            test(new Gs2ReadbackTestBase(client, Path.Combine(organizationRoot, "gs2-" + workPackage.ToLowerInvariant() + "-data"), deadline.Token));
            deadline.Token.ThrowIfCancellationRequested();
            stage = "release resources";
        }
        catch (Exception failure)
        {
            // SDK 設定與錯誤本文可能含秘密；只帶本檔常數及實際例外型別。
            var detail = failure is ReadbackFailure mismatch ? " " + mismatch.Message : "";
            var target = organization == OrganizationName ? organization : "unknown";
            throw new InvalidOperationException($"{(IsSupportedWorkPackage(workPackage) ? workPackage : "G1-0b")} {target} failed at {stage} ({failure.GetType().Name}).{detail}");
        }
    }

    /// <summary>額外查核測試複本的固定 GUID。每一獨立 SDK 租約均須以自身正式回應通過此關卡。</summary>
    private static void VerifyFixedCopyIdentity(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var identity = sdk.Execute(new Microsoft.Crm.Sdk.Messages.RetrieveCurrentOrganizationRequest())
            as Microsoft.Crm.Sdk.Messages.RetrieveCurrentOrganizationResponse;
        Require(identity?.Detail?.UniqueName == OrganizationName &&
            identity.Detail.OrganizationId == new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), "goodshepherd20 copy identity");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>固定可由此基底使用的測試工作包；環境變數只能選取既有範圍，不能增加新組織。</summary>
    private static bool IsSupportedWorkPackage(string value) =>
        value is "G1-0b" or "G1-7" or "G1-8" or "G2-0" or "G2-2" or "G2-3" or "G3-0" or "G3-1" or "G4-0" or "G5-0";

    /// <summary>核對已發布實體及 metadata ID；請求只涵蓋本案的一個固定邏輯名稱。</summary>
    internal EntityMetadata ReadMetadata(string logicalName)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.All,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != logicalName || metadata.MetadataId is null || metadata.MetadataId == Guid.Empty ||
            string.IsNullOrWhiteSpace(metadata.PrimaryIdAttribute))
            throw new ReadbackFailure("published entity identity");
        return metadata;
    }

    /// <summary>
    /// CX-008 只讀固定 F12 教會與 admin 角色，查詢皆有上限並以權威 lookup 約束。只保存識別及筆數，
    /// 不保存 LINE 使用者識別。已發布索引欄序依集合精確核對，錯誤或重複均不得當成可授權。
    /// </summary>
    internal string CaptureCx008Scope()
    {
        var manifest = TestTenantManifest.Load(Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts"), OrganizationName, "g201");
        Require(manifest.Product == "GoodShepherd2" && manifest.CreationOutcome == TestTenantCreationOutcome.Confirmed, "CX-008 confirmed F12 scope");
        var account = service.Retrieve("account", manifest.TenantId,
            new ColumnSet("new_tenantcode", "new_istenant", "new_istesttenant", "new_product", "statecode"));
        Require(account.Id == manifest.TenantId && account.GetAttributeValue<string>("new_tenantcode") == "g201" &&
            account.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0, "CX-008 g201 account");
        var metadata = ReadMetadata("new_rolepermission");
        var key = metadata.Keys.Single(item => item.LogicalName == "new_ak_rolepermission");
        Require(key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes.Order(StringComparer.Ordinal)
            .SequenceEqual(ReviewPermissionKeyColumns, StringComparer.Ordinal), "CX-008 active permission key");
        var roles = new QueryExpression("new_role") { TopCount = 3, ColumnSet = new ColumnSet("new_code", "new_isadmin", "new_tenantid", "statecode") };
        roles.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, account.Id);
        roles.Criteria.AddCondition("new_isadmin", ConditionOperator.Equal, 100000001);
        roles.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var roleRows = ReadScoped(roles);
        var role = roleRows.Count == 1 ? roleRows[0] : null;
        var roleMatches = role is not null && role.GetAttributeValue<string>("new_code") == "admin" &&
            role.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account" } owner && owner.Id == account.Id &&
            manifest.Records.Any(record => record.EntityLogicalName == "new_role" && record.Id == role.Id);
        var assignments = 0;
        var permissions = 0;
        var activePermissions = 0;
        if (roleMatches)
        {
            var assignment = new QueryExpression("new_roleassignment") { TopCount = 65, ColumnSet = new ColumnSet("new_roleid") };
            assignment.Criteria.AddCondition("new_roleid", ConditionOperator.Equal, role!.Id);
            assignment.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            var contacts = assignment.AddLink("contact", "new_contactid", "contactid");
            contacts.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, account.Id);
            contacts.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            assignments = ReadScoped(assignment).Count;
            var permission = new QueryExpression("new_rolepermission") { TopCount = 3, ColumnSet = new ColumnSet("statecode") };
            permission.Criteria.AddCondition("new_roleid", ConditionOperator.Equal, role.Id);
            permission.Criteria.AddCondition("new_feature", ConditionOperator.Equal, "memberregistration_review");
            permission.Criteria.AddCondition("new_operation", ConditionOperator.Equal, 100000002);
            permission.Criteria.AddCondition("new_scope", ConditionOperator.Equal, 100000002);
            var permissionRows = ReadScoped(permission);
            permissions = permissionRows.Count;
            activePermissions = permissionRows.Count(row => row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
        }
        var directory = Path.Combine(artifactRoot, Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(directory);
        return SchemaFiles.WriteNew(directory, "cx008-scope.json", new { TenantId = account.Id, RoleId = roleMatches ? role!.Id : (Guid?)null,
            ActiveAdminRoles = roleRows.Count, RoleMatchesManifest = roleMatches, ActiveSameChurchAssignments = assignments,
            MatchingPermissions = permissions, ActivePermissions = activePermissions, Key = key.LogicalName, Index = "Active", ObservedUtc = DateTimeOffset.UtcNow });
    }

    /// <summary>固定查詢的唯一正式主鍵檢查。發生截斷或取消時停止整個證據，不傳回部分清冊。</summary>
    private DataCollection<Entity> ReadScoped(QueryExpression query)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        Require(!rows.MoreRecords && rows.Entities.Count < query.TopCount &&
            rows.Entities.All(row => row.Id != Guid.Empty && row.LogicalName == query.EntityName) &&
            rows.Entities.Select(row => row.Id).Distinct().Count() == rows.Entities.Count, "CX-008 complete scoped rows");
        return rows.Entities;
    }

    /// <summary>
    /// 用正式發布護欄比對兩個 SDK 來源，再擷取指定欄位的完整純值及同表序號範圍。
    /// 原表的其餘屬性及資料列不落檔，證據檔由單次有界寫入持有並關閉。
    /// </summary>
    internal string CaptureKeyColumnDefaults()
    {
        var columns = G2KeyColumnPhase.Columns;
        var snapshot = UiMetadataPublicationGuard.Check(service, columns.Select(column => column.Entity), cancellationToken);
        var evidence = columns.Select(column =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = column.Entity + ".Attributes[id:";
            var field = snapshot.Values.Single(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                pair.Key.EndsWith("].LogicalName", StringComparison.Ordinal) && Equals(pair.Value.Value, column.Field));
            var root = field.Key[..^".LogicalName".Length];
            var ordinal = snapshot.Values[root + ".ColumnNumber"].Value;
            Require(ordinal is int value && value > 0, "G2 key column number");
            var existing = snapshot.Values.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                pair.Key.EndsWith("].ColumnNumber", StringComparison.Ordinal) && pair.Key != root + ".ColumnNumber")
                .Select(pair => pair.Value.Value).OfType<int>().Where(number => number > 0).ToArray();
            Require(existing.Length > 0 && !existing.Contains((int)ordinal!), "G2 distinct column number within table");
            var wire = snapshot.Values.Where(pair => pair.Key == root || pair.Key.StartsWith(root + ".", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key[root.Length..], pair => pair.Value, StringComparer.Ordinal);
            return new { column.Entity, column.Field, Root = root, ColumnNumber = ordinal, PreviousMaximum = existing.Max(), Wire = wire };
        }).ToArray();
        var directory = Path.Combine(artifactRoot, Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(directory);
        return SchemaFiles.WriteNew(directory, "key-column-defaults.json", evidence);
    }

    /// <summary>
    /// 從已通過兩來源精確比對的 G1 元件保存固定型別的完整 SDK 樣本，供 G2 新元件差異診斷。
    /// 樣本只含 metadata，沒有業務資料。遺漏、重複、兩來源差異或取消整體停止，不落部分證據。
    /// </summary>
    internal string CaptureG2ReferenceDefaults()
    {
        (string Entity, string Collection, string NameMember, string Name)[] components =
        [
            ("new_tenantapplication", "Attributes", "LogicalName", "new_consenton"),
            ("new_tenantapplication", "Attributes", "LogicalName", "new_verifiedon"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_amount"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_activationmode"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_activationmodename"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_intentstatus"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_intentstatusname"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_tenantid"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_tenantidname"),
            ("new_paymentintent", "Attributes", "LogicalName", "new_tenantidyominame"),
            ("new_paymentintent", "ManyToOneRelationships", "SchemaName", "new_new_paymentintent_new_tenantid"),
            ("account", "OneToManyRelationships", "SchemaName", "new_new_paymentintent_new_tenantid"),
            ("new_pastoralnode", "Attributes", "LogicalName", "new_leadercontactid"),
            ("new_pastoralnode", "Attributes", "LogicalName", "new_leadercontactidname"),
            ("new_pastoralnode", "Attributes", "LogicalName", "new_leadercontactidyominame"),
            ("new_pastoralnode", "ManyToOneRelationships", "SchemaName", "new_new_pastoralnode_new_leadercontactid"),
            ("contact", "OneToManyRelationships", "SchemaName", "new_new_pastoralnode_new_leadercontactid"),
            ("account", "Keys", "LogicalName", "new_ak_tenantapplication"),
            ("new_paymentintent", "Keys", "LogicalName", "new_ak_paymentintent_order")
        ];
        var entities = components.Select(item => item.Entity).Distinct(StringComparer.Ordinal);
        var snapshot = UiMetadataPublicationGuard.Check(service, entities, cancellationToken);
        var evidence = components.Select(component =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = component.Entity + "." + component.Collection + "[id:";
            var suffix = "]." + component.NameMember;
            var member = snapshot.Values.Single(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                pair.Key.EndsWith(suffix, StringComparison.Ordinal) && Equals(pair.Value.Value, component.Name));
            var root = member.Key[..^(component.NameMember.Length + 1)];
            var wire = snapshot.Values.Where(pair => pair.Key == root || pair.Key.StartsWith(root + ".", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key[root.Length..], pair => pair.Value, StringComparer.Ordinal);
            return new { component.Entity, component.Collection, component.Name, Root = root, Wire = wire };
        }).ToArray();
        var directory = Path.Combine(artifactRoot, Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(directory);
        return SchemaFiles.WriteNew(directory, "phase10-reference-defaults.json", evidence);
    }

    /// <summary>只選線 C 保留、資料庫中當下未使用的代碼；本案交易仍以正式替代鍵拒絕競爭寫入。</summary>
    internal string[] FindUnusedTenantCodes(int count)
    {
        if (count is < 1 or > 2) throw new ReadbackFailure("tenant candidate budget");
        string[] available = Enumerable.Range(301, 99)
            .Select(number => "g" + number.ToString(CultureInfo.InvariantCulture)).ToArray();
        var query = new QueryExpression("account")
        {
            ColumnSet = new ColumnSet("new_tenantcode"),
            TopCount = available.Length + 1
        };
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.In, available.Cast<object>().ToArray());
        cancellationToken.ThrowIfCancellationRequested();
        var existing = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        Require(!existing.MoreRecords && existing.Entities.Count <= available.Length, "tenant candidate baseline");
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in existing.Entities)
        {
            var code = row.GetAttributeValue<string>("new_tenantcode");
            Require(row.LogicalName == "account" && row.Id != Guid.Empty && code is not null &&
                available.Contains(code, StringComparer.OrdinalIgnoreCase) && occupied.Add(code), "tenant candidate identity");
        }

        var chosen = available.Where(code => !occupied.Contains(code)).Take(count).ToArray();
        Require(chosen.Length == count, "unused lane C tenant codes");
        return chosen;
    }

    /// <summary>讀取線 B 已由 F12 建立的 g201–g299 測試教會；不得由此測試直接建立或刪除 Account。</summary>
    internal Entity ReadConfirmedLaneBTestTenant(string code)
    {
        if (code is null || code.Length != 4 || code[0] != 'g' ||
            !int.TryParse(code.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number is < 201 or > 299)
            throw new ReadbackFailure("lane B F12 tenant code range");

        cancellationToken.ThrowIfCancellationRequested();
        var manifest = TestTenantManifest.Load(Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts"),
            OrganizationName, code);
        Require(manifest.Product == "GoodShepherd2" && manifest.CreationOutcome == TestTenantCreationOutcome.Confirmed &&
            manifest.Records.Any(record => record.EntityLogicalName == "account" && record.Id == manifest.TenantId),
            "lane B confirmed F12 tenant manifest");
        var tenant = service.Retrieve("account", manifest.TenantId,
            new ColumnSet("new_tenantcode", "new_istenant", "new_istesttenant", "new_product", "statecode"));
        cancellationToken.ThrowIfCancellationRequested();
        Require(tenant is { LogicalName: "account" } && tenant.Id == manifest.TenantId &&
            tenant.GetAttributeValue<string>("new_tenantcode") == code &&
            tenant.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
            tenant.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            tenant.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0, "lane B active F12 test tenant");
        return tenant;
    }

    /// <summary>先檢查候選主鍵及寫前證據，送出一次自清理 SDK 交易；終態確認有獨立時間預算且永不重送寫入。</summary>
    internal void ExecuteSelfCleaning(IReadOnlyList<Entity> candidates, ExecuteTransactionRequest transaction,
        Action<OrganizationResponse> inspectSuccess, Func<Exception, bool>? acceptExpectedRollback = null, bool extendedPhaseFixture = false)
    {
        var maxCandidates = extendedPhaseFixture ? MaximumPhaseCandidates : 6;
        var maxRequests = extendedPhaseFixture ? MaximumPhaseCandidates * 2 + 1 : 16;
        Require(candidates.Count >= 1 && candidates.Count <= maxCandidates &&
            transaction.Requests.Count >= 2 && transaction.Requests.Count <= maxRequests &&
            candidates.All(row => row.Id != Guid.Empty) &&
            candidates.Select(row => row.Id).Distinct().Count() == candidates.Count, "transaction fixture budget");
        RequireAbsent(candidates, cancellationToken);
        var operation = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(artifactRoot, operation);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        _ = SchemaFiles.WriteNew(directory, "candidates.json", new
        {
            Operation = operation,
            Candidates = candidates.Select(row => new
            {
                Entity = row.LogicalName,
                row.Id,
                Marker = row.GetAttributeValue<string>(row.LogicalName switch
                {
                    "account" => "name",
                    "contact" => "lastname",
                    _ => "new_name"
                }),
                TenantCode = row.GetAttributeValue<string>("new_tenantcode"),
                TenantId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id
            }).ToArray()
        });
        cancellationToken.ThrowIfCancellationRequested();
        Exception? failure = null;
        try
        {
            var response = service.Execute(transaction);
            inspectSuccess(response);
        }
        catch (Exception error)
        {
            if (acceptExpectedRollback?.Invoke(error) != true) failure = error;
        }

        // 即使發生取消或傳輸失敗也讀回精確識別。交易包含刪除，因此延遲提交也不能留下新列。
        // 沒有回應時，任何讀回結果都不能代替已確認回滾，也不會重送或依不確定結果刪除。
        using var verification = new CancellationTokenSource(VerificationTimeout);
        try
        {
            RequireAbsent(candidates, verification.Token);
        }
        catch (Exception error)
        {
            var initial = failure is null ? "" : " after " + failure.GetType().Name;
            throw new ReadbackFailure($"candidate baseline confirmation failed ({error.GetType().Name}{initial}); evidence {operation}");
        }
        if (failure is not null)
            throw new ReadbackFailure($"transaction failed ({SafeFailureSummary(failure)}); evidence {operation}");
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 先以單一 ExecuteTransaction 建立本輪候選，再於交易外執行唯讀檢視查詢，最後以另一個交易清理。
    /// 建立結果未知時按原主鍵確認哪些列存在，只刪除欄位標記及租戶範圍都符合本輪候選的列。
    /// </summary>
    /// <param name="candidates">本輪唯一正式主鍵的合成候選列。</param>
    /// <param name="createTransaction">僅含一筆對應 CreateRequest 的原子建立交易。</param>
    /// <param name="inspectCreated">候選建立後執行的有界只讀驗收；例外會觸發精確清理。</param>
    internal void ExecuteCreateReadCleanup(IReadOnlyList<Entity> candidates,
        ExecuteTransactionRequest createTransaction, Action inspectCreated)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(createTransaction);
        ArgumentNullException.ThrowIfNull(inspectCreated);
        Require(candidates.Count is >= 1 and <= 6 && createTransaction.Requests.Count == candidates.Count &&
            candidates.All(row => row.Id != Guid.Empty) &&
            candidates.Select(row => row.Id).Distinct().Count() == candidates.Count &&
            createTransaction.Requests.All(request => request is CreateRequest) &&
            createTransaction.Requests.Cast<CreateRequest>().Select(request =>
                (request.Target.LogicalName, request.Target.Id)).SequenceEqual(candidates.Select(candidate =>
                (candidate.LogicalName, candidate.Id))), "create transaction identity");
        RequireAbsent(candidates, cancellationToken);

        var operation = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(artifactRoot, operation);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        _ = SchemaFiles.WriteNew(directory, "candidates.json", new
        {
            Operation = operation,
            Candidates = candidates.Select(row => new
            {
                Entity = row.LogicalName,
                row.Id,
                Marker = row.GetAttributeValue<string>(CandidateMarkerAttribute(row.LogicalName)),
                Scope = row.Attributes.TryGetValue(CandidateScopeAttribute(row.LogicalName), out var scope)
                    ? scope is EntityReference reference ? reference.Id : scope
                    : null
            }).ToArray()
        });

        Exception? failure = null;
        var creationConfirmed = false;
        try
        {
            if (service.Execute(createTransaction) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("G2-2 creation transaction response type mismatch.");
            creationConfirmed = true;
            inspectCreated();
        }
        catch (Exception error)
        {
            failure = error;
        }

        using var verification = new CancellationTokenSource(VerificationTimeout);
        IReadOnlyList<EntityReference> present;
        if (creationConfirmed)
        {
            present = candidates.Select(candidate => candidate.ToEntityReference()).ToArray();
        }
        else
        {
            try
            {
                present = ReadPresentCandidates(candidates, verification.Token);
            }
            catch (Exception error)
            {
                throw new ReadbackFailure($"candidate presence confirmation failed ({SafeFailureSummary(error)}); evidence {operation}");
            }
        }

        Exception? cleanupFailure = null;
        if (present.Count > 0)
        {
            var cleanup = new ExecuteTransactionRequest { Requests = [], ReturnResponses = false };
            foreach (var reference in present.Reverse())
                cleanup.Requests.Add(new DeleteRequest { Target = reference });
            try
            {
                if (service.Execute(cleanup) is not ExecuteTransactionResponse)
                    throw new InvalidOperationException("G2-2 cleanup transaction response type mismatch.");
            }
            catch (Exception error)
            {
                cleanupFailure = error;
            }
        }

        try
        {
            RequireAbsent(candidates, verification.Token);
        }
        catch (Exception error)
        {
            var original = failure is null ? string.Empty : "; original " + SafeFailureSummary(failure);
            var cleanup = cleanupFailure is null ? string.Empty : "; cleanup " + SafeFailureSummary(cleanupFailure);
            throw new ReadbackFailure($"candidate cleanup confirmation failed ({SafeFailureSummary(error)}{original}{cleanup}); evidence {operation}");
        }

        if (failure is not null)
            throw new ReadbackFailure($"create/readback failed ({SafeFailureSummary(failure)}); evidence {operation}");
        if (cleanupFailure is not null)
            throw new ReadbackFailure($"cleanup transaction failed ({SafeFailureSummary(cleanupFailure)}); evidence {operation}");
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 只讀固定 G2-2 已發布 SavedQuery。系統欄 querytype 必須以 Int32 0 表示 system view，
    /// statecode 仍以 OptionSetValue 讀取。因 D365 9.1 的原 FetchXML fault 在核定時間盒內未能
    /// 定因，本 helper 不再執行 FetchXML，而以兩組固定用途的 QueryExpression 條件重播已知案例，
    /// 並加上本輪正式主鍵。來源 View 只接受明列實體與名稱，必須唯一、啟用且為系統檢視；
    /// 查詢只讀單一列且不保留 SDK Entity，候選由呼叫端使用同輪原子交易建立與清理。
    /// </summary>
    /// <param name="entity">核准的關懷任務或祝福記錄實體。</param>
    /// <param name="viewName">該實體在本輪核定清冊中的精確已發布檢視名稱。</param>
    /// <param name="recordId">本輪新建候選列的正式主鍵。</param>
    /// <returns>以核定 QueryExpression 範本及單一本輪主鍵限定的唯讀查詢請求。</returns>
    internal RetrieveMultipleRequest ReadPublishedViewMatchRequest(string entity, string viewName, Guid recordId)
    {
        var primaryId = (entity, viewName) switch
        {
            ("new_caretask", "逾期關懷任務") => "new_caretaskid",
            ("new_greetinglog", "本年祝福") => "new_greetinglogid",
            _ => throw new ReadbackFailure("G2-2 published view allowlist")
        };
        Require(recordId != Guid.Empty, "G2-2 candidate primary ID");

        var query = new QueryExpression("savedquery")
        {
            ColumnSet = new ColumnSet("savedqueryid", "name", "returnedtypecode", "querytype", "statecode", "fetchxml"),
            TopCount = 2
        };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, viewName);
        query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entity);
        query.Criteria.AddCondition("querytype", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var views = ReadScoped(query);
        Require(views.Count == 1, "G2-2 unique active system view");
        var view = views[0];
        var fetchXml = view.GetAttributeValue<string>("fetchxml");
        var isSystemView = view.Attributes.TryGetValue("querytype", out var queryTypeValue) &&
            queryTypeValue is int queryType && queryType == 0;
        Require(view.GetAttributeValue<string>("name") == viewName &&
            view.GetAttributeValue<string>("returnedtypecode") == entity &&
            isSystemView &&
            view.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
            !string.IsNullOrWhiteSpace(fetchXml), "G2-2 published system view identity");

        var observedUtc = DateTime.UtcNow;
        var scopedQuery = new QueryExpression(entity)
        {
            ColumnSet = new ColumnSet(primaryId),
            TopCount = 2
        };
        scopedQuery.Criteria.AddCondition(primaryId, ConditionOperator.Equal, recordId);
        scopedQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        switch ((entity, viewName))
        {
            case ("new_caretask", "逾期關懷任務"):
                scopedQuery.Criteria.AddCondition("new_taskstatus", ConditionOperator.In, 100000000, 100000003);
                scopedQuery.Criteria.AddCondition("new_dueon", ConditionOperator.LessEqual, observedUtc);
                break;
            case ("new_greetinglog", "本年祝福"):
                scopedQuery.Criteria.AddCondition("new_year", ConditionOperator.Equal, observedUtc.Year);
                break;
            default:
                throw new ReadbackFailure("G2-2 published view allowlist");
        }

        return new RetrieveMultipleRequest { Query = scopedQuery };
    }

    /// <summary>
    /// 執行已通過 entity／view 白名單與正式 SavedQuery 核對的單主鍵 QueryExpression，並只回傳命中布林值。
    /// 先保存查詢的欄位、運算子與純值供故障重現；例外摘要只含固定 SDK 型別與數字錯誤碼，不含伺服器本文。
    /// </summary>
    internal bool PublishedViewContains(string entity, string viewName, Guid recordId)
    {
        var request = ReadPublishedViewMatchRequest(entity, viewName, recordId);
        if (request.Query is not QueryExpression query)
            throw new ReadbackFailure("G2-2 query expression identity");

        var evidenceDirectory = Path.Combine(artifactRoot, Guid.NewGuid().ToString("N"));
        SchemaDeploymentCli.EnsureNoLinks(evidenceDirectory);
        var evidencePath = SchemaFiles.WriteNew(evidenceDirectory, "g2-2-view-query.json", new
        {
            Entity = entity,
            ViewName = viewName,
            RecordId = recordId,
            Query = new
            {
                query.EntityName,
                Columns = query.ColumnSet.Columns,
                query.TopCount,
                CriteriaOperator = query.Criteria.FilterOperator.ToString(),
                Conditions = query.Criteria.Conditions.Select(condition => new
                {
                    condition.AttributeName,
                    Operator = condition.Operator.ToString(),
                    Values = condition.Values.ToArray()
                }).ToArray()
            },
            ObservedUtc = DateTimeOffset.UtcNow
        });

        RetrieveMultipleResponse response;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            response = service.Execute(request) as RetrieveMultipleResponse ??
                throw new ReadbackFailure("G2-2 retrieve multiple response type");
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (error is not ReadbackFailure)
        {
            throw new ReadbackFailure($"G2-2 view query failed ({SafeFailureSummary(error)}); evidence {evidencePath}");
        }

        var rows = response.EntityCollection;
        Require(!rows.MoreRecords && rows.Entities.Count <= 1 &&
            rows.Entities.All(row => row.LogicalName == entity && row.Id == recordId), "G2-2 single-record view result");
        return rows.Entities.Count == 1;
    }

    /// <summary>以固定失敗訊息標明斷言位置；訊息只能由程式或合成證據識別組成。</summary>
    internal static void Require(bool condition, string description)
    {
        if (!condition) throw new ReadbackFailure(description);
    }

    /// <summary>建立只包含明列主鍵的查詢，供交易內外精確比對本次資料；不依顯示名稱或跨 scope 搜尋。</summary>
    internal static QueryExpression ExactIds(string logicalName, string primaryId, IEnumerable<Guid> ids, params string[] attributes)
    {
        var selected = ids.Cast<object>().ToArray();
        Require(selected.Length is >= 1 and <= 6, "exact identity bounds");
        var query = new QueryExpression(logicalName) { ColumnSet = new ColumnSet(attributes), TopCount = selected.Length + 1 };
        query.Criteria.AddCondition(primaryId, ConditionOperator.In, selected);
        return query;
    }

    /// <summary>對本案候選主鍵查詢可見資料；遇到正向命中或未知結果均拒絕，絕不把失敗查詢當不存在。</summary>
    private void RequireAbsent(IEnumerable<Entity> candidates, CancellationToken ct)
    {
        foreach (var group in candidates.GroupBy(row => row.LogicalName, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var primaryId = group.Key + "id";
            var result = service.RetrieveMultiple(ExactIds(group.Key, primaryId, group.Select(row => row.Id)));
            ct.ThrowIfCancellationRequested();
            Require(result.Entities.Count == 0 && !result.MoreRecords, "candidate ID collision or residual row");
        }
    }

    /// <summary>依精確候選主鍵辨識仍存在的本輪列，並核對合成名稱及教會識別後才允許清理。</summary>
    private System.Collections.ObjectModel.ReadOnlyCollection<EntityReference> ReadPresentCandidates(
        IReadOnlyList<Entity> candidates, CancellationToken ct)
    {
        var present = new List<EntityReference>();
        foreach (var group in candidates.GroupBy(candidate => candidate.LogicalName, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var markerAttribute = CandidateMarkerAttribute(group.Key);
            var scopeAttribute = CandidateScopeAttribute(group.Key);
            var query = ExactIds(group.Key, group.Key + "id", group.Select(candidate => candidate.Id),
                [markerAttribute, scopeAttribute, .. ExtraCandidateScopeAttributes(group.Key)]);
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            Require(!rows.MoreRecords && rows.Entities.Count <= group.Count() &&
                rows.Entities.Select(row => row.Id).Distinct().Count() == rows.Entities.Count, "candidate presence result bounds");
            foreach (var row in rows.Entities)
            {
                var expected = group.SingleOrDefault(candidate => candidate.Id == row.Id);
                Require(expected is not null && row.LogicalName == group.Key &&
                    row.GetAttributeValue<string>(markerAttribute) == expected.GetAttributeValue<string>(markerAttribute) &&
                    SameCandidateScope(expected, row, scopeAttribute) &&
                    ExtraCandidateScopeAttributes(group.Key).All(attribute => SameCandidateScope(expected, row, attribute)),
                    "candidate presence identity");
                present.Add(row.ToEntityReference());
            }
        }
        return present.AsReadOnly();
    }

    /// <summary>只回傳測試候選採用的固定名稱欄，避免清理查詢讀取不必要的業務欄位。</summary>
    private static string CandidateMarkerAttribute(string entity) => entity switch
    {
        "account" => "name",
        "contact" => "lastname",
        "new_caretask" or "new_greetinglog" or "new_venue" or "new_venuebooking" or "new_venueslotlock" => "new_name",
        _ => throw new ReadbackFailure("candidate entity allowlist")
    };

    /// <summary>逐一比對 account 代碼或子列教會 Lookup，拒絕清理身分不符的候選列。</summary>
    private static bool SameCandidateScope(Entity expected, Entity actual, string scopeAttribute)
    {
        if (!expected.Attributes.TryGetValue(scopeAttribute, out var expectedValue))
            return true;
        if (!actual.Attributes.TryGetValue(scopeAttribute, out var actualValue))
            return false;
        if (expectedValue is EntityReference expectedReference)
            return actualValue is EntityReference actualReference &&
                expectedReference.LogicalName == actualReference.LogicalName && expectedReference.Id == actualReference.Id;
        return Equals(expectedValue, actualValue);
    }

    /// <summary>以明確實體清單決定回復範圍欄，絕不由伺服器回應或使用者輸入推導。</summary>
    private static string CandidateScopeAttribute(string entity) => entity switch
    {
        "account" => "new_tenantcode",
        "contact" => "parentcustomerid",
        "new_caretask" or "new_greetinglog" or "new_venue" or "new_venuebooking" => "new_tenantid",
        "new_venueslotlock" => "new_venueid",
        _ => throw new ReadbackFailure("candidate entity allowlist")
    };

    /// <summary>場地案例同時核對直接父列及時段鍵，避免清理指向另一原案或時段的資料。</summary>
    private static string[] ExtraCandidateScopeAttributes(string entity) => entity switch
    {
        "new_venuebooking" => ["new_venueid"],
        "new_venueslotlock" => ["new_bookingid", "new_slotkey"],
        _ => []
    };

    /// <summary>以既有 CLI 安全投影輸出 SDK 數字碼及 ExecuteTransaction 請求索引，不含 fault 本文。</summary>
    private static string SafeFailureSummary(Exception failure)
    {
        using var diagnostics = new StringWriter(CultureInfo.InvariantCulture);
        DeploymentCli.WriteSupplementalFailureDiagnostics(failure, diagnostics);
        var summary = diagnostics.ToString().Trim();
        if (failure is FaultException<OrganizationServiceFault> { Detail: ExecuteTransactionFault transactionFault })
            summary = string.IsNullOrEmpty(summary)
                ? $"faulted request index {transactionFault.FaultedRequestIndex}"
                : summary + $"; faulted request index {transactionFault.FaultedRequestIndex}";
        return summary.Length == 0 ? failure.GetType().Name : failure.GetType().Name + "; " + summary;
    }

    /// <summary>依目前包 owner 讀取固定工作包鎖，拒絕舊格式鎖或錯線 owner，成功後只借用唯讀 handle。</summary>
    private static FileStream OpenLaneLock(string directory, string workPackage)
    {
        var legacy = Path.Combine(directory, "test-env.lock");
        var path = Path.Combine(directory, "test-env-d365.lock");
        SchemaDeploymentCli.EnsureNoLinks(legacy);
        SchemaDeploymentCli.EnsureNoLinks(path);
        Require(!File.Exists(legacy), "legacy environment lock");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Require(stream.Length is > 0 and <= 4096, "lock size");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true);
            var content = reader.ReadToEnd().TrimStart('\uFEFF').TrimEnd('\r', '\n');
            var fields = content.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Require(!content.Contains('\r', StringComparison.Ordinal) && !content.Contains('\n', StringComparison.Ordinal) &&
                fields.Length == 5 && fields[0] == ExpectedLaneOwner(workPackage) && fields[1] == "wp=" + workPackage &&
                fields[2].StartsWith("start=", StringComparison.Ordinal) &&
                DateTime.TryParseExact(fields[2][6..] + " " + fields[3], "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
                fields[4].StartsWith("purpose=", StringComparison.Ordinal) && fields[4].Length > "purpose=".Length &&
                !fields[4].Any(char.IsControl), "work-package readback lock owner");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>G2-2 依使用者移交由線 B 執行；本基底中其餘核定實機包仍由線 C 擁有。</summary>
    internal static string ExpectedLaneOwner(string workPackage) => workPackage switch
    {
        "G2-2" => "lane=B",
        "G1-0b" or "G1-7" or "G1-8" or "G2-0" => "lane=C",
        _ => throw new ArgumentOutOfRangeException(nameof(workPackage))
    };

    /// <summary>只攜帶測試程式產生的固定斷言名稱或合成證據 ID，從不攜帶原始 SDK 訊息。</summary>
    private sealed class ReadbackFailure(string description) : Exception(description);
}
