/*
檔案整體說明
目的與定位：CX-034 父動作 V2 的 SDK 新增及逐列讀回。只接受部署端在同一鎖內取得的觀察及核准。
主要功能與流程：重建預檢圖並以實際服務的組織識別、版本和 WhoAmI 核對與三個測試主體互異的獨立部署者。五個主操作以外掛類型繫結父列，
請求及回應只引用本輪正式父識別。首寫前同一租約重讀核准 ExecutePrivilege 的唯一正式列，並核原操作者具組織級權限、拒絕對照在任何深度均無同權；不保存其他權限。
再讀專屬組件內容、原父型別及兩個啟用的 account 同步守門，確認沒有漏註冊或錯綁。每次送出前落檔，逐列驗證成功後才處理下一筆。
同一租約以專用發布版鍵訊息逐把核對正式 ID、欄序及 Active，並直接驗證四張持久表的樂觀並行能力，全部齊備才開始新增。
首寫前再查五個父動詞與舊別名在七類元件均未占用。每類只需查一筆，從屬查詢沿正式父欄，續頁或不完整回覆皆拒絕。
逐列驗證後在同租約重新讀整組父子圖。完整回執綁定父正式主鍵、外掛雜湊、核准識別、原計畫與全部元件識別，
供後續實機證據引用。首次占名只接受受限取證路徑，在首寫前與圖形重讀後各查一次核定清冊，
任一查得資料即拒絕。兩次觀察不能保證中途無並行寫入，執行期仍需依原案查證並獨立控管授權。
首次驗收同步執行於登錄與回收之間。驗收成功、失敗或呼叫端取消後都以獨立時限及新租約回收，只接受
本次 Create 回覆的正式主鍵。先完整重查父子圖與版本，再於單筆交易依版本刪子後刪父，另租連線驗主鍵與七類占名。
缺少版本、混入額外子列或服務不支援條件刪除時停止，交原部署者對帳；未知操作只查證，不依名稱推定所有權。
失敗處理：保留中斷時的意圖與已知正式識別，任何不確定回應均交外層重新盤點，禁止自動重送。
使用邊界與維護：呼叫端擁有 SDK 租約、操作目錄、寫鎖與取消時限。同步等待 SDK 返回後檢查取消，
本輪最多保留 121 個元件識別。合成 SDK 測試涵蓋身份錯置、子列讀回漂移、重複識別與回覆遺失。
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
using Preflight = SpeechMessage.Dynamics.Deployment.Schema.F12ParentDeploymentPreflight;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>把可信部署端重驗的固定五個動作轉成同一測試組織的新增請求，逐筆保全正式身分。</summary>
internal static class F12ParentRegistration
{
    /// <summary>完整預檢後才可首寫。子欄位只連結本輪父列，整圖成功後交付供獨立回滾取證的正式父識別。</summary>
    internal static F12ParentRollbackReadback.Registration Apply(IOrganizationService service, string directory, ReadOnlyMemory<byte> wire,
        Preflight.ApprovedRuntime approval, Preflight.Observation observation, Guid expectedDeploymentUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var plan = Preflight.Build(wire, approval, observation);
        return Register(service, directory, plan, approval, observation, expectedDeploymentUserId, new RegistrationAttempt(), ct);
    }

    /// <summary>
    /// 首次註冊僅供同步驗收，回傳值保留歷史圖的正式識別。呼叫者須持有排他操作鎖至清理讀回結束，
    /// 並提供獨立連線及可信驗收程序。任何失敗均往外傳，雙重故障保留原始例外及清理例外。
    /// </summary>
    internal static F12ParentRollbackReadback.Registration RegisterForQualification(IOrganizationService service,
        string directory, ReadOnlyMemory<byte> wire, Preflight.ApprovedRuntime approval, Preflight.FirstRegistration initial,
        Guid expectedDeploymentUserId, IOrganizationConnector cleanupConnector,
        Action<F12ParentRollbackReadback.Registration> qualify, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cleanupConnector);
        ArgumentNullException.ThrowIfNull(qualify);
        ct.ThrowIfCancellationRequested();
        var plan = Preflight.BuildForQualification(wire, approval, initial);
        var attempt = new RegistrationAttempt();
        F12ParentRollbackReadback.Registration graph;
        try
        {
            graph = Register(service, directory, plan, approval, initial, expectedDeploymentUserId, attempt, ct);
            ct.ThrowIfCancellationRequested();
            qualify(graph);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception failure) when (attempt.Submitted)
        {
            try
            {
                Rollback(cleanupConnector, directory, plan, expectedDeploymentUserId, attempt.Rows);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(failure, cleanupFailure);
            }
            throw;
        }
        Rollback(cleanupConnector, directory, plan, expectedDeploymentUserId, attempt.Rows);
        return graph;
    }

    /// <summary>只在單次命令內記錄已送出及取得正式識別的元件。禁止反序列化外來清冊取得刪除權。</summary>
    private sealed class RegistrationAttempt
    {
        /// <summary>首筆送出前置位，即使回覆遺失且沒有主鍵也必須重新盤點。</summary>
        internal bool Submitted { get; set; }

        /// <summary>本輪 SDK 回傳主鍵對應送出前另建的固定欄位，最多 121 列。</summary>
        internal Dictionary<Guid, Entity> Rows { get; } = new(121);
    }

    /// <summary>每個租約均比對核定組織、版本及部署者，避免故障後重連到其他複本或身分。</summary>
    private static void RequireDeploymentIdentity(IOrganizationService service, Preflight.Plan plan,
        Guid expectedDeploymentUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
            detail.UniqueName != plan.Target.Organization || detail.OrganizationId != plan.Target.OrganizationId ||
            detail.OrganizationVersion != plan.Target.ServerVersion.ToString())
            throw Invalid();
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse caller ||
            caller.OrganizationId != plan.Target.OrganizationId || caller.UserId != expectedDeploymentUserId)
            throw Invalid();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>兩種預檢共用同一套 SDK 現況與身分檢查。任何不確定寫入都須保留意圖並停止。</summary>
    private static F12ParentRollbackReadback.Registration Register(IOrganizationService service, string directory,
        Preflight.Plan plan, Preflight.ApprovedRuntime approval, Preflight.Inventory observation,
        Guid expectedDeploymentUserId, RegistrationAttempt attempt, CancellationToken ct)
    {
        // 部署者來自受控租約，與日後呼叫父動作的操作者及外掛執行者分開比對。
        if (expectedDeploymentUserId == Guid.Empty || expectedDeploymentUserId == approval.OperatorId ||
            expectedDeploymentUserId == approval.ExecutorId || expectedDeploymentUserId == observation.Access.DeniedPrincipalId ||
            approval.Plugin.TypeName != F12AccountGuardReadback.ParentTypeName)
            throw Invalid();
        RequireDeploymentIdentity(service, plan, expectedDeploymentUserId, ct);
        var access = observation.Access;
        RequireExecutePrivilege(service, approval.Privilege, approval.OperatorId, access.DeniedPrincipalId, ct);
        var accessVerifiedUtc = DateTimeOffset.UtcNow;
        var guardReadback = F12AccountGuardReadback.Read(service, approval.Plugin, ct);
        var storageReadback = ReadPublishedStorage(service, ct);
        var names = F12ParentActionDeployment.NamesToInspect();
        RequireUnoccupiedNames(service, names, ct);
        var namesVerifiedUtc = DateTimeOffset.UtcNow;
        if (observation is Preflight.FirstRegistration initial)
        {
            RequireNoGrants(service, ct);
            SchemaFiles.WriteNew(directory, "f12-qualification-only.json",
                new { plan.Target.ObservationId, plan.ApprovalId, initial.Clock, BusinessEnabled = false });
        }
        ct.ThrowIfCancellationRequested();
        SchemaFiles.WriteNew(directory, "f12-execute-privilege.json",
            new { plan.Target.ObservationId, VerifiedUtc = accessVerifiedUtc, approval.Privilege, approval.OperatorId,
                access.DeniedPrincipalId, OperatorHasPrivilege = true, DeniedPrincipalHasPrivilege = false });
        SchemaFiles.WriteNew(directory, "f12-account-guards.json",
            new { plan.Target.ObservationId, approval.Plugin.AssemblyId, approval.Plugin.AssemblySha256,
                guardReadback.Assembly, guardReadback.Guards });
        SchemaFiles.WriteNew(directory, "f12-published-storage.json",
            new { plan.Target.ObservationId, plan.Target.OrganizationId, VerifiedUtc = DateTimeOffset.UtcNow, Tables = storageReadback });
        SchemaFiles.WriteNew(directory, "f12-unoccupied-names.json",
            new { plan.Target.ObservationId, plan.Target.OrganizationId, VerifiedUtc = namesVerifiedUtc, Names = names,
                Tables = Preflight.ComponentScopes.Select(scope => scope.Table).ToArray(), AllNamesUnoccupied = true });
        var expectedRows = attempt.Rows;
        var receipts = new List<Component>(121);
        SchemaFiles.WriteNew(directory, "f12-plan.json", plan);
        foreach (var parent in plan.Parents)
        {
            var parentId = Create(() => new Entity(parent.Table)
            {
                ["name"] = parent.UniqueName,
                ["uniquename"] = parent.UniqueName,
                ["bindingtype"] = new OptionSetValue(parent.BindingType),
                ["isfunction"] = parent.IsFunction,
                ["allowedcustomprocessingsteptype"] = new OptionSetValue(parent.AllowedCustomProcessingStepType),
                ["plugintypeid"] = new EntityReference("plugintype", parent.PluginTypeId),
                ["executeprivilegename"] = parent.ExecutePrivilegeName
            }, null);
            foreach (var child in parent.Children)
                Create(() => ChildRow(child, parentId), parentId);
        }
        RequireRegisteredGraph(service, names, expectedRows, null, ct);
        if (observation is Preflight.FirstRegistration)
            RequireNoGrants(service, ct);
        var graphVerifiedUtc = DateTimeOffset.UtcNow;
        var registeredGraph = new { Plan = plan, approval.Plugin, approval.Privilege, Components = receipts };
        ct.ThrowIfCancellationRequested();
        SchemaFiles.WriteNew(directory, "f12-components.json", receipts);
        var registration = new F12ParentRollbackReadback.Registration(plan.Target, plan.ApprovalId, plan.WireVersion,
            plan.WireEvidenceSha256, approval.Plugin, approval.Privilege, graphVerifiedUtc, SchemaFiles.HashValue(plan),
            SchemaFiles.HashValue(registeredGraph), Array.AsReadOnly(receipts.Where(component => component.ParentId is null)
                .Select(component => new F12ParentRollbackReadback.RegisteredAction(component.Name, component.Id)).ToArray()));
        SchemaFiles.WriteNew(directory, "f12-registered-graph.json", registration);
        return registration;

        // SDK 可改寫 Target，故以獨立建立的第二份純候選核對回應，避免採信送出後的可變來源。
        Guid Create(Func<Entity> build, Guid? parentId)
        {
            ct.ThrowIfCancellationRequested();
            var expected = build();
            var number = receipts.Count + 1;
            var prefix = FormattableString.Invariant($"f12-{number:D3}");
            var name = expected.GetAttributeValue<string>("uniquename");
            SchemaFiles.WriteNew(directory, prefix + "-intent.json",
                new { plan.Target.ObservationId, expected.LogicalName, Name = name, ParentId = parentId });
            ct.ThrowIfCancellationRequested();
            attempt.Submitted = true;
            if (service.Execute(new CreateRequest
                { Target = build(), Parameters = { ["SolutionUniqueName"] = "SpeechMessageCore" } })
                is not CreateResponse created || created.id == Guid.Empty || !expectedRows.TryAdd(created.id, expected))
                throw Invalid();
            var receipt = new Component(expected.LogicalName, name, parentId, created.id);
            SchemaFiles.WriteNew(directory, prefix + "-created.json", receipt);
            ct.ThrowIfCancellationRequested();
            var columns = new ColumnSet(expected.Attributes.Keys.ToArray());
            if (observation is Preflight.FirstRegistration) columns.AddColumn("versionnumber");
            if (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(expected.LogicalName, created.id),
                ColumnSet = columns
            }) is not RetrieveResponse { Entity: { } actual } || actual.Id != created.id ||
                !MatchesRow(expected, actual))
                throw Invalid();
            ct.ThrowIfCancellationRequested();
            if (observation is Preflight.FirstRegistration)
            {
                // 已逐列讀回者鎖定原版本；即使同名同內容被替換，也不能用之後的版本取得刪除權。
                expected["versionnumber"] = RequireVersion(actual);
            }
            receipts.Add(receipt);
            return created.id;
        }
    }

    /// <summary>
    /// 由部署端既定讀取身分檢查核定表，第一筆即拒絕，避免讀出測試原案內容。空頁帶續頁也不能接受。
    /// 清冊可見範圍由外層限同一組織的部署者，讀回僅代表觀察當下。
    /// </summary>
    private static void RequireNoGrants(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(new QueryExpression("new_f12roundgrant")
        {
            ColumnSet = new ColumnSet(false),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 1 }
        });
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false, Entities.Count: 0 } || !string.IsNullOrEmpty(rows.PagingCookie))
            throw Invalid();
    }

    /// <summary>
    /// 三次有界查詢重新讀逐列已建立的元件。父查五個固定名稱和舊別名，子查這一輪的五個正式父主鍵。
    /// 所有資料形狀、正式 ID 及從屬關聯均須吻合。更換元件、缺件、額外子欄或不完整回覆皆拒絕。
    /// </summary>
    private static void RequireRegisteredGraph(IOrganizationService service, IReadOnlyList<string> names,
        Dictionary<Guid, Entity> expected, Dictionary<Guid, string>? versions, CancellationToken ct)
    {
        var parentIds = expected.Where(pair => pair.Value.LogicalName == "customapi").Select(pair => (object)pair.Key).ToArray();
        // 部分註冊也要查預期零列的子表，以免刪除父列時連帶回收未取得正式回覆或外來的子列。
        foreach (var table in new[] { "customapi", "customapirequestparameter", "customapiresponseproperty" })
        {
            var rowsById = expected.Where(pair => pair.Value.LogicalName == table).ToDictionary();
            bool isParent = table == "customapi";
            var columns = rowsById.Values.SelectMany(row => row.Attributes.Keys).ToHashSet(StringComparer.Ordinal);
            if (!isParent) columns.Add("entitylogicalname");
            if (versions is not null) columns.Add("versionnumber");
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(columns.Order(StringComparer.Ordinal).ToArray()),
                PageInfo = new PagingInfo { PageNumber = 1, Count = rowsById.Count + 1 }
            };
            query.Criteria.AddCondition(isParent ? "uniquename" : "customapiid", ConditionOperator.In,
                isParent ? names.Cast<object>().ToArray() : parentIds);
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows?.Entities is not { } entities || rows.MoreRecords || !string.IsNullOrEmpty(rows.PagingCookie) ||
                !string.IsNullOrEmpty(rows.EntityName) && rows.EntityName != table || entities.Count != rowsById.Count)
                throw Invalid();

            foreach (var actual in entities)
            {
                if (actual is null || !rowsById.Remove(actual.Id, out var candidate) || !MatchesRow(candidate, actual) ||
                    !isParent && !candidate.Contains("entitylogicalname") &&
                    actual.Attributes.TryGetValue("entitylogicalname", out var target) && target is not (null or ""))
                    throw Invalid();
                if (versions is null) continue;
                if (!versions.TryAdd(actual.Id, RequireVersion(actual).ToString(CultureInfo.InvariantCulture)))
                    throw Invalid();
            }
        }
    }

    /// <summary>回收須有正式正整數版本，SDK 同時附帶 RowVersion 時兩種表示必須一致。</summary>
    private static long RequireVersion(Entity actual)
    {
        if (!actual.Attributes.TryGetValue("versionnumber", out var raw) || raw is not long version || version <= 0 ||
            actual.RowVersion is not null && actual.RowVersion != version.ToString(CultureInfo.InvariantCulture))
            throw Invalid();
        return version;
    }

    /// <summary>
    /// 清理持有獨立的兩分鐘協作取消上限。同步 SDK 呼叫另受連線逾時限制，故障租約須先釋放才可重查。
    /// 完整核對本輪元件欄位、父子集合及正式版本後，才可送出一次條件交易。拒絕降級成無條件逐筆刪除。
    /// </summary>
    private static void Rollback(IOrganizationConnector connector, string directory, Preflight.Plan plan,
        Guid deployer, Dictionary<Guid, Entity> rows)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var names = F12ParentActionDeployment.NamesToInspect();
        var ids = rows.Keys.ToArray();
        Exception? uncertain = null;
        if (rows.Count > 0)
        {
            using var lease = connector.Connect(plan.Target.Organization);
            RequireDeploymentIdentity(lease.Service, plan, deployer, ct);
            var versions = new Dictionary<Guid, string>(rows.Count);
            RequireRegisteredGraph(lease.Service, names, rows, versions, ct);
            var transaction = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection(), ReturnResponses = true };
            foreach (var (id, row) in rows.OrderBy(pair => pair.Value.LogicalName == "customapi"))
            {
                transaction.Requests.Add(new DeleteRequest
                {
                    Target = new EntityReference(row.LogicalName, id) { RowVersion = versions[id] },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
            }
            SchemaFiles.WriteNew(directory, "f12-rollback-intent.json",
                new { plan.Target, plan.ApprovalId, Versions = versions });
            ct.ThrowIfCancellationRequested();
            try
            {
                if (lease.Service.Execute(transaction) is not ExecuteTransactionResponse { Responses: { } responses } ||
                    responses.Count != rows.Count || responses.Any(response => response is not DeleteResponse))
                    throw Invalid();
            }
            catch (Exception exception)
            {
                // 回應遺失仍要換租約查詢，查無殘留也不把故障改報為正常交易。
                uncertain = exception;
            }
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            using var reader = connector.Connect(plan.Target.Organization);
            RequireDeploymentIdentity(reader.Service, plan, deployer, ct);
            foreach (var group in rows.GroupBy(pair => pair.Value.LogicalName))
            {
                var query = new QueryExpression(group.Key)
                {
                    ColumnSet = new ColumnSet(false),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 1 }
                };
                query.Criteria.AddCondition(group.Key + "id", ConditionOperator.In, group.Select(pair => (object)pair.Key).ToArray());
                ct.ThrowIfCancellationRequested();
                var remaining = reader.Service.RetrieveMultiple(query);
                if (remaining is not { MoreRecords: false, Entities.Count: 0 } || !string.IsNullOrEmpty(remaining.PagingCookie) ||
                    !string.IsNullOrEmpty(remaining.EntityName) && remaining.EntityName != group.Key)
                    throw Invalid();
            }
            RequireUnoccupiedNames(reader.Service, names, ct);
            SchemaFiles.WriteNew(directory, "f12-rollback-readback.json",
                new { plan.Target, plan.ApprovalId, Ids = ids, Names = names, Remaining = 0, VerifiedUtc = DateTimeOffset.UtcNow });
        }
        catch (Exception readFailure) when (uncertain is not null)
        {
            throw new AggregateException(uncertain, readFailure);
        }
        if (uncertain is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(uncertain).Throw();
        SchemaFiles.WriteNew(directory, "f12-rollback-verified.json", new { plan.Target, plan.ApprovalId, Count = ids.Length });
    }

    /// <summary>
    /// 在所有唯讀前置完成後重查當次占名，只對核定元件使用有界等值查詢。
    /// 任一符合列、未知結果或取消皆拒絕，避免沿用較早的零筆證據重送部分註冊。
    /// </summary>
    private static void RequireUnoccupiedNames(IOrganizationService service, IReadOnlyList<string> names, CancellationToken ct)
    {
        foreach (var scope in Preflight.ComponentScopes)
        {
            var query = new QueryExpression(scope.Table)
            {
                ColumnSet = new ColumnSet(scope.Table + "id"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 1 }
            };
            var criteria = scope.ParentTable is { } parentTable && scope.ParentKey is { } parentKey
                ? query.AddLink(parentTable, parentKey, parentKey, JoinOperator.Inner).LinkCriteria
                : query.Criteria;
            criteria.AddCondition(scope.NameField, ConditionOperator.In, names.Cast<object>().ToArray());
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows?.Entities is not { Count: 0 } || rows.MoreRecords || !string.IsNullOrEmpty(rows.PagingCookie) ||
                !string.IsNullOrEmpty(rows.EntityName) && rows.EntityName != scope.Table)
                throw new InvalidDataException($"F12 parent registration name occupancy could not be cleared: {scope.Table}.");
        }
    }

    /// <summary>
    /// 用當次租約逐表讀發布的並行能力，另逐鍵讀正式索引。一般實體回應可能省略 Keys，
    /// 所以鍵只能用指定表與鍵名的專用回應取證。任一回覆缺件、非 Active、欄序不同或 ID 重覆即拒絕。
    /// </summary>
    private static List<StorageTable> ReadPublishedStorage(IOrganizationService service, CancellationToken ct)
    {
        var identities = new HashSet<Guid>();
        var tables = new List<StorageTable>(4);
        foreach (var (table, expectedKeys) in F12ReservationSchema.PublishedStorageRequirements())
        {
            ct.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveEntityRequest
            {
                LogicalName = table,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = false
            });
            ct.ThrowIfCancellationRequested();
            if (response is not RetrieveEntityResponse ||
                !response.Results.TryGetValue("EntityMetadata", out var entityValue) ||
                entityValue is not EntityMetadata { IsOptimisticConcurrencyEnabled: true, MetadataId: Guid entityId } entity ||
                entity.LogicalName != table || entityId == Guid.Empty || !identities.Add(entityId))
                throw new InvalidDataException($"F12 published storage metadata mismatch: {table}.");

            var keys = new List<StorageKey>(expectedKeys.Count);
            foreach (var expected in expectedKeys)
            {
                ct.ThrowIfCancellationRequested();
                var keyResponse = service.Execute(new RetrieveEntityKeyRequest
                {
                    EntityLogicalName = table,
                    LogicalName = expected.LogicalName,
                    RetrieveAsIfPublished = false
                });
                ct.ThrowIfCancellationRequested();
                if (keyResponse is not RetrieveEntityKeyResponse ||
                    !keyResponse.Results.TryGetValue("EntityKeyMetadata", out var keyValue) ||
                    keyValue is not EntityKeyMetadata
                    {
                        MetadataId: Guid keyId, EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } columns
                    } key || key.EntityLogicalName != table || key.LogicalName != expected.LogicalName ||
                    keyId == Guid.Empty || !identities.Add(keyId) || !columns.SequenceEqual(expected.Attributes, StringComparer.Ordinal))
                    throw new InvalidDataException($"F12 published storage key mismatch: {table}.{expected.LogicalName}.");
                keys.Add(new StorageKey(expected.LogicalName, keyId, "Active", columns.ToArray()));
            }
            tables.Add(new StorageTable(table, entityId, true, keys));
        }
        return tables;
    }

    /// <summary>部署前觀察到的發布正式表、並行能力及本輪必要鍵，只作為該命令受限回執。</summary>
    private sealed record StorageTable(string LogicalName, Guid MetadataId, bool OptimisticConcurrency, IReadOnlyList<StorageKey> Keys);

    /// <summary>正式鍵識別、索引狀態與已驗欄序。沒有保存業務列或持有 SDK 回覆。</summary>
    private sealed record StorageKey(string LogicalName, Guid MetadataId, string Status, IReadOnlyList<string> Columns);

    /// <summary>
    /// 從同一組織租約讀原有 ExecutePrivilege 的唯一正式列，再依正式主體核對 SDK 各自回傳的權限。
    /// 此讀回只驗入口權限差異。外掛執行者的資料列權限、權威時鐘與回滾仍由各自的前置證據驗證。
    /// </summary>
    private static void RequireExecutePrivilege(IOrganizationService service, Preflight.PrivilegeIdentity privilege,
        Guid operatorId, Guid deniedPrincipalId, CancellationToken ct)
    {
        var query = new QueryExpression("privilege")
        {
            ColumnSet = new ColumnSet("name"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 2 }
        };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, privilege.Name);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
            rows.Entities[0] is not { LogicalName: "privilege" } row || row.Id != privilege.Id ||
            row.GetAttributeValue<string>("name") != privilege.Name ||
            !HasPrivilege(operatorId) || HasPrivilege(deniedPrincipalId))
            throw Invalid();

        // 查詢由已驗部署者發出，目標只採原核准與對照 ID。回應缺值不得推論為沒有權限。
        bool HasPrivilege(Guid subjectId)
        {
            ct.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveUserPrivilegesRequest { UserId = subjectId });
            ct.ThrowIfCancellationRequested();
            if (response is not RetrieveUserPrivilegesResponse privileges ||
                !privileges.Results.TryGetValue("RolePrivileges", out var value) ||
                value is not RolePrivilege[] { Length: <= 50_000 } observed)
                throw Invalid();

            bool found = false;
            foreach (var item in observed)
            {
                if (item is null || item.PrivilegeId == Guid.Empty)
                    throw Invalid();
                // 操作者需符合執行期的組織級要求，拒絕者即使只有局部授權也不能當對照。
                found |= item.PrivilegeId == privilege.Id &&
                    (subjectId == deniedPrincipalId || item.Depth == PrivilegeDepth.Global);
            }
            return found;
        }
    }

    /// <summary>子元件必填旗標僅適用請求，實體參照的目標名稱來自傳輸清冊。</summary>
    private static Entity ChildRow(Preflight.Child child, Guid parentId)
    {
        var row = new Entity(child.Table)
        {
            ["customapiid"] = new EntityReference("customapi", parentId),
            ["name"] = child.Field.Name,
            ["uniquename"] = child.Field.Name,
            ["type"] = new OptionSetValue(child.Field.WireType)
        };
        if (child.IsOptional.HasValue) row["isoptional"] = child.IsOptional.Value;
        if (child.Field.ReferenceTarget is { } target) row["entitylogicalname"] = target;
        return row;
    }

    /// <summary>精確比較正式參照與選項值，顯示標籤由伺服器決定，不能作為身分。</summary>
    private static bool Matches(object expected, object actual) => (expected, actual) switch
    {
        (EntityReference a, EntityReference b) => a.Id == b.Id && a.LogicalName == b.LogicalName,
        (OptionSetValue a, OptionSetValue b) => a.Value == b.Value,
        _ => expected.Equals(actual)
    };

    /// <summary>比對每個核定欄及資料表。由呼叫端另用正式主鍵驗證讀回屬於同一元件。</summary>
    private static bool MatchesRow(Entity expected, Entity actual) =>
        actual.LogicalName == expected.LogicalName && expected.Attributes.All(pair =>
            actual.Attributes.TryGetValue(pair.Key, out var value) && Matches(pair.Value, value));

    /// <summary>記錄部署順序與正式父子識別，供中斷後核對，沒有帳戶資料或憑證。</summary>
    private sealed record Component(string Table, string Name, Guid? ParentId, Guid Id);

    private static InvalidDataException Invalid() => new("F12 parent registration identity or readback mismatch.");
}
