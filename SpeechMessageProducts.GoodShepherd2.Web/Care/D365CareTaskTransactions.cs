/*
檔案整體說明
任務、派送與日誌共用純值組裝方法，正式寫入與實機欄位讀回沿用相同的穩定識別與型別。
派送列使用 CR-B-015 局部選項，原任務仍以整數保存層級，兩者共用同一業務層級。
目的與定位：G2-3 Care D365 原子交易介接邊界，依 CR-B-012、CR-B-015 檢查固定 goodshepherd20 的已發布任務與紀錄結構。
主要功能與流程：四個 ICareTaskTransactions 操作先核對指令範圍與固定部署，再以 Host 借用的單一 Dataverse lease
驗 WhoAmI、讀取任務、紀錄與原小組父關聯、檢查正式主鍵、欄型、RowVersion、樂觀並行、既有任務鍵，
以及必填 new_operationid String(36) 與 Active 原操作鍵欄序。有現任角色與撤權同步的授權讀取器才開放關懷結果交易，先對帳再以版本條件更新及新增日誌。
使用邊界與維護：Host 擁有管理器，操作中同步等候 SDK，故障先汰除租約後另借一次唯讀查回。取消不另送交易。
任務／結果讀寫只要求 CareTask、CareLog 與原小組結構，建立操作另以完整派送 readiness 核對週快照和 outbox，確保初次派送事件與任務同交易。
回覆未知只查原雙鍵。升級與出席結案仍受權威來源限制。合成測試檢查缺件、交易順序、跨教會拒絕與遺失回覆。
*/
using System.Globalization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>固定 goodshepherd20 的 Care 任務交易 fail-closed adapter；缺少可證明的原子寫入契約時不接觸資料列。</summary>
/// <param name="manager">Host 唯一擁有的 Dataverse 連線管理器；本 adapter 僅在每次 schema 核對期間借用單一 lease。</param>
/// <param name="deployment">Host 啟動時固定的 GoodShepherd2 產品與 goodshepherd20 組織快照。</param>
/// <param name="readAuthority">限伺服器同租約重驗當前指派、原小組、綁定及功能授權，缺件一律拒絕。</param>
/// <param name="createAuthority">同租約取得現任小組長、路由、週快照及提交條件，缺任一項即停止建立。</param>
internal sealed class D365CareTaskTransactions(IDataverseConnectionManager manager, SchedulingOptions deployment,
    Func<IOrganizationService, CareResultWrite, IReadOnlyList<D365CareAuthorityFence>>? readAuthority = null,
    Func<IOrganizationService, CareTaskCreate, CareCreationAuthority>? createAuthority = null)
    : ICareTaskTransactions
{
    private const string TaskTable = "new_caretask";
    private const string CareLogTable = "new_carelog";
    private const string TaskPrimaryId = "new_caretaskid";
    private const string CareLogPrimaryId = "new_carelogid";
    private const string OperationField = "new_operationid";
    private const string OperationKey = "new_ak_carelog_operation";

    private static readonly string[] OperationKeyFields = [OperationField, "new_tenantid"];
    private static readonly IReadOnlyList<string> CommonBlockers = Array.AsReadOnly(new[]
    {
        "尚無已核定的 D365 權威查詢契約，可在同一交易重驗 GroupLeader、AreaLeader、Pastor 的現任角色與小組路徑。"
    });

    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly Guid organizationId = ValidateDeployment(deployment);

    /// <summary>由同一原事件產生任務與派送列。只建立當次交易的值，提交者仍須在同一交易套用授權條件。</summary>
    internal static (CreateRequest TaskRow, CreateRequest Intent) CreateRows(D365CareCreateCandidate candidate)
    {
        var command = candidate.Command;
        var delivery = command.Delivery;
        var task = new Entity(TaskTable, delivery.TaskId)
        {
            ["new_name"] = delivery.TaskId.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", command.Key.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", command.Key.ContactId),
            ["new_originalgroupid"] = new EntityReference("new_pastoralnode", candidate.OriginalPastoralNodeId),
            ["new_assigneecontactid"] = new EntityReference("contact", delivery.Recipient.ContactId),
            ["new_reason"] = new OptionSetValue((int)command.Key.Reason),
            ["new_triggerweek"] = command.Key.GetStorageWeek(),
            ["new_dueon"] = command.DueAtUtc.UtcDateTime,
            ["new_taskstatus"] = new OptionSetValue((int)CareTaskStatus.Pending),
            ["new_escalationlevel"] = (int)delivery.Level
        };
        var intent = new Entity(D365CareTransactionCandidates.OutboxTable,
            D365CareTransactionCandidates.CreateOutboxId(command.Key.Scope, delivery.Id))
        {
            ["new_name"] = $"Gs2CareDelivery:{delivery.Id:N}",
            ["new_tenantid"] = new EntityReference("account", command.Key.Scope.ChurchId),
            ["new_eventid"] = delivery.Id.ToString("D"),
            ["new_caretaskid"] = task.ToEntityReference(),
            ["new_recipientcontactid"] = new EntityReference("contact", delivery.Recipient.ContactId),
            ["new_channelkey"] = candidate.ChannelKey,
            ["new_liffid"] = candidate.LiffId,
            ["new_level"] = new OptionSetValue(CareDeliveryLevel.Encode(delivery.Level))
        };
        return (new CreateRequest { Target = task }, new CreateRequest { Target = intent });
    }

    /// <summary>以原操作鍵與正式任務範圍產生結果日誌，寫入須與原任務版次檢查同成同敗。</summary>
    internal static CreateRequest CreateLogRow(CareResultWrite command)
    {
        var expected = command.Expected;
        var log = new Entity(CareLogTable, command.LogId)
        {
            ["new_name"] = D365CareTransactionCandidates.CareLogName(command),
            ["new_tenantid"] = new EntityReference("account", expected.Key.Scope.ChurchId),
            ["new_caretaskid"] = new EntityReference(TaskTable, expected.Id),
            ["new_actorcontactid"] = new EntityReference("contact", command.Actor.ContactId),
            ["new_operationid"] = command.OperationId.ToString("D"),
            ["new_resultcode"] = new OptionSetValue((int)command.Code),
            ["new_loggedon"] = command.NowUtc.UtcDateTime
        };
        return new CreateRequest { Target = log };
    }

    /// <summary>固定部署只能指向好牧人產品及核定的 goodshepherd20 組織。</summary>
    internal static Guid GoodsShepherd20Organization => D365CareSchemaCapability.GoodsShepherd20Organization;

    /// <summary>在同一組織租約驗證原任務與派送事件，四項授權條件與兩列建立同成同敗。未知時只重查一次。</summary>
    public Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCreate(command);
        if (createAuthority is null)
            return RefuseAsync(nameof(CreateAsync), cancellationToken, "缺少現任授權與同交易 outbox 路由來源。");

        var delivery = command.Delivery;
        if (delivery.Id != DeterministicGuid.Create("Gs2.Care.Delivery.v1", delivery.TaskId, (int)delivery.Level))
            throw new ArgumentException("初次投遞識別與任務不符。", nameof(command));

        D365CareCreateCandidate? original = null;
        CareMutationResult Run(IOrganizationService service)
        {
            var blockers = ReadCoreSchemaReadiness(service);
            if (blockers.Count != 0)
                throw new D365CareTaskTransactionsUnavailableException(nameof(CreateAsync), blockers);
            D365CareSchemaCapability.RequireDeliverySchema(service);
            cancellationToken.ThrowIfCancellationRequested();
            var authority = createAuthority(service, command);
            var candidate = new D365CareCreateCandidate(command, authority.NodeId, authority.ChannelKey,
                authority.LiffId, authority.WeeklyVersion);
            if (original != null && original != candidate)
                throw new InvalidOperationException("原關懷操作的路由或來源版本已變更。");

            var (task, intent) = CreateRows(candidate);
            var transaction = D365CareTransactionCandidates.BuildCreate(candidate, authority.Fences, task, intent);
            var hasTask = MatchesCreatedRow(service, task.Target, "new_tenantid", "new_contactid", "new_reason", "new_triggerweek");
            var hasEvent = MatchesCreatedRow(service, intent.Target, "new_tenantid", "new_eventid");
            if (hasTask != hasEvent)
                throw new InvalidOperationException("原關懷任務與投遞意圖未成對。");
            if (hasTask) return CareMutationResult.AlreadyApplied;
            if (original != null) return CareMutationResult.RetryRequired;

            cancellationToken.ThrowIfCancellationRequested();
            original = candidate;
            if (service.Execute(transaction) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("關懷建立回覆未知。");
            return CareMutationResult.Applied;
        }

        try
        {
            return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, Run, cancellationToken));
        }
        catch (Exception) when (original != null && !cancellationToken.IsCancellationRequested)
        {
            var result = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, Run, cancellationToken);
            if (result == CareMutationResult.AlreadyApplied) return Task.FromResult(result);
            throw;
        }
    }

    /// <summary>以完整業務鍵限查兩列。只比對建立後不變的任務身分與完整派送意圖，容許任務後續改派、升級及結案。</summary>
    private static bool MatchesCreatedRow(IOrganizationService service, Entity expected, params string[] keys)
    {
        string[] fields = expected.LogicalName == TaskTable
            ? [.. keys, "new_originalgroupid", "new_name"]
            : expected.Attributes.Keys.ToArray();
        var query = new QueryExpression(expected.LogicalName) { TopCount = 2, ColumnSet = new ColumnSet(fields) };
        foreach (var key in keys)
        {
            var value = expected[key] switch
            {
                EntityReference reference => (object)reference.Id,
                OptionSetValue choice => choice.Value,
                var raw => raw
            };
            query.Criteria.AddCondition(key, ConditionOperator.Equal, value);
        }
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("關懷建立鍵讀回不唯一。");
        if (rows.Entities.Count == 0) return false;
        var row = rows.Entities[0];
        if (row.Id != expected.Id || row.LogicalName != expected.LogicalName ||
            fields.Any(field => !row.Attributes.TryGetValue(field, out var value) || !Equals(expected[field], value)))
            throw new InvalidOperationException("原關懷建立資料與意圖衝突。");
        return true;
    }

    /// <summary>以 RowVersion 同交易追加固定結果碼並更新任務；只有同租約權威重驗成功才可提交。</summary>
    /// <param name="command">帶有原任務快照、版本、受權同工、結果碼及固定 CareLog 識別的純值指令。</param>
    /// <param name="cancellationToken">原呼叫端取消。</param>
    /// <returns>同一原操作鍵的已知交易結果，缺收據時保留原故障。</returns>
    public Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateResult(command);
        if (readAuthority is null)
            return RefuseAsync(nameof(RecordResultAsync), cancellationToken,
                "缺少同交易撤權保護，不能依呼叫端快照授權結果寫入。");

        var candidate = new D365CareResultCandidate(command, command.OperationId);
        bool sent = false;
        CareMutationResult Run(IOrganizationService service)
        {
            var blockers = ReadCoreSchemaReadiness(service);
            if (blockers.Count != 0)
                throw new D365CareTaskTransactionsUnavailableException(nameof(RecordResultAsync), blockers);
            cancellationToken.ThrowIfCancellationRequested();
            var fences = readAuthority(service, command);
            var transaction = BuildResultTransaction(candidate, fences);
            if (HasMatchingReceipt(service, candidate))
                return CareMutationResult.AlreadyApplied;
            if (sent)
                return CareMutationResult.RetryRequired;
            if (command.Expected.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
                return CareMutationResult.NoChange;

            cancellationToken.ThrowIfCancellationRequested();
            sent = true;
            if (service.Execute(transaction) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("關懷交易回覆未知。");
            return CareMutationResult.Applied;
        }

        try
        {
            return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, Run, cancellationToken));
        }
        catch (Exception) when (sent && !cancellationToken.IsCancellationRequested)
        {
            // 前次租約已完成汰除。再次驗權後只讀原操作，查無收據保留首次錯誤，禁止依新版本補送。
            var result = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId, Run, cancellationToken);
            if (result == CareMutationResult.AlreadyApplied)
                return Task.FromResult(result);
            throw;
        }
    }

    /// <summary>只依任務原版次更新封閉欄位，日誌與授權條件任一失敗必須使整筆回滾。</summary>
    private static ExecuteTransactionRequest BuildResultTransaction(D365CareResultCandidate candidate,
        IReadOnlyList<D365CareAuthorityFence> fences)
    {
        var command = candidate.Command;
        var expected = command.Expected;
        var status = command.Close ? CareTaskStatus.Closed : CareTaskStatus.InProgress;
        var update = new UpdateRequest
        {
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
            Target = new Entity(TaskTable, expected.Id)
            {
                RowVersion = expected.Version.ToString(CultureInfo.InvariantCulture),
                ["new_taskstatus"] = new OptionSetValue((int)status),
                ["new_resultcode"] = new OptionSetValue((int)command.Code)
            }
        };
        var log = CreateLogRow(command);
        return D365CareTransactionCandidates.BuildRecordResult(candidate, fences, update, log);
    }

    /// <summary>同一教會的原鍵至多一列。多列、未完頁及矛盾意圖皆停止，不取第一筆掩蓋衝突。</summary>
    internal static bool HasMatchingReceipt(IOrganizationService service, D365CareResultCandidate candidate)
    {
        var rows = service.RetrieveMultiple(ReceiptQuery(candidate));
        return MatchesReceipt(candidate, rows);
    }

    /// <summary>只依同一教會與原操作鍵讀回日誌。保留第二筆以辨識資料衝突。</summary>
    internal static QueryExpression ReceiptQuery(D365CareResultCandidate candidate)
    {
        var query = new QueryExpression(CareLogTable)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_caretaskid", "new_actorcontactid",
                OperationField, "new_resultcode", "new_loggedon")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, candidate.Command.Expected.Key.Scope.ChurchId);
        query.Criteria.AddCondition(OperationField, ConditionOperator.Equal, candidate.OperationId.ToString("D"));
        return query;
    }

    /// <summary>在資料發布前核對原操作唯一性與所有日誌欄位，重送只能認領原案。</summary>
    internal static bool MatchesReceipt(D365CareResultCandidate candidate, EntityCollection rows)
    {
        if (rows.MoreRecords || rows.Entities.Count > 1 ||
            rows.Entities.Count == 1 && D365CareTransactionCandidates.ClassifyReplay(candidate, rows.Entities[0]) !=
                D365CareReplayClassification.AlreadyApplied)
            throw new InvalidOperationException("關懷結果原操作鍵讀回衝突。");
        return rows.Entities.Count == 1;
    }

    /// <summary>以原任務 RowVersion 同交易升級並保留下一層通知；目前缺少角色路徑與 F4 outbox 原子接點。</summary>
    /// <param name="command">原任務、伺服器時間、下一期限及候選受權角色的純值指令。</param>
    /// <param name="cancellationToken">原呼叫端取消。</param>
    /// <returns>同一層級投遞事件鍵的已知交易結果；目前以明確缺件例外拒絕。</returns>
    public Task<CareMutationResult> EscalateAsync(CareEscalationWrite command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateEscalation(command);
        return RefuseAsync(nameof(EscalateAsync), cancellationToken,
            "尚無已核定的區長／牧者層級與小組路徑權威讀回，不能驗證升級收件者。",
            "沒有已發布的 CareDeliveryIntent 欄位映射或 D365 與 F4 同交易 outbox 橋接；不能變更任務而遺失升級通知。");
    }

    /// <summary>重讀正式出席並以任務 RowVersion 自動結案；目前缺少出席實際發生時間的交易端權威讀回。</summary>
    /// <param name="command">未結案任務及 G2-1 正式出席純值。</param>
    /// <param name="cancellationToken">原呼叫端取消。</param>
    /// <returns>可對帳的結案結果；目前以明確缺件例外拒絕。</returns>
    public Task<CareMutationResult> AutoCloseAsync(CareAutoCloseWrite command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateAutoClose(command);
        return RefuseAsync(nameof(AutoCloseAsync), cancellationToken,
            "new_present_record 已發布契約未提供各聚會共通的權威 OccurredAt 欄位；不能以呼叫端提供的時間證明開立後出席。",
            "ICareTaskTransactions 尚未持有或接收可在本次交易內讀回原出席列的 G2-1 權威來源。");
    }

    /// <summary>只讀已發布中繼資料並合併固定缺件；返回並歸還租約後才拋出可診斷的停用結果。</summary>
    private Task<CareMutationResult> RefuseAsync(string operation, CancellationToken cancellationToken,
        params string[] operationBlockers)
    {
        var schema = GoodShepherd2SchedulingCrmLease.Execute(manager, organizationId,
            ReadCoreSchemaReadiness, cancellationToken);
        var blockers = schema.Concat(CommonBlockers).Concat(operationBlockers)
            .Distinct(StringComparer.Ordinal).ToArray();
        throw new D365CareTaskTransactionsUnavailableException(operation, blockers);
    }

    /// <summary>在已驗證組織的同一服務上核對 CareTask、CareLog 和原小組結構，不要求派送專用 schema。</summary>
    /// <param name="service">由呼叫端目前租約持有的 Dataverse service。</param>
    /// <returns>僅包含任務及結果記錄所需的核心結構缺項。</returns>
    internal static IReadOnlyList<string> ReadCoreSchemaReadiness(IOrganizationService service)
    {
        var task = ReadPublished(service, TaskTable);
        var log = ReadPublished(service, CareLogTable);
        var blockers = new List<string>();
        ValidateTable(task, TaskTable, TaskPrimaryId, blockers);
        ValidateTable(log, CareLogTable, CareLogPrimaryId, blockers);
        ValidateTaskFields(task, blockers);
        D365CareSchemaCapability.ValidateOriginalGroup(task, blockers);
        var node = ReadPublished(service, "new_pastoralnode", EntityFilters.Entity | EntityFilters.Relationships);
        D365CareSchemaCapability.ValidateOriginalGroupRelationship(node, blockers);
        ValidateCareLogFields(log, blockers);
        if (!D365CareSchemaCapability.HasActiveTaskKey(task))
            blockers.Add("new_caretask 的 new_ak_caretask 未讀回精確欄序與 Active 狀態。");
        if (!D365CareSchemaCapability.HasActiveKey(log, OperationKey, OperationKeyFields))
            blockers.Add("new_carelog 的 new_ak_carelog_operation 未讀回 (new_operationid,new_tenantid) Active 鍵。");
        return Array.AsReadOnly(blockers.Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>metadata request 明確指定已發布版本，且實體識別必須與查詢項相同。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string logicalName,
        EntityFilters filters = EntityFilters.Entity | EntityFilters.Attributes)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = filters,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw new InvalidOperationException("關懷資料表的已發布 metadata 回應無效。");
        return metadata;
    }

    /// <summary>主鍵、versionnumber 及 RowVersion 條件更新能力須同時存在。</summary>
    private static void ValidateTable(EntityMetadata metadata, string table, string primaryId, List<string> blockers)
    {
        if (metadata.PrimaryIdAttribute != primaryId || metadata.Attributes?.SingleOrDefault(field => field.LogicalName == primaryId)?.AttributeType != AttributeTypeCode.Uniqueidentifier)
            blockers.Add($"{table} 缺少正式主鍵 {primaryId} 或主鍵欄型不符。");
        if (!HasAttribute<BigIntAttributeMetadata>(metadata, "versionnumber"))
            blockers.Add($"{table} 缺少 BigInt versionnumber。");
        if (metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add($"{table} 未啟用樂觀並行，不能使用 RowVersion CAS。");
    }

    /// <summary>只接受 G5-0 已列的欄位型別與核定名稱長度。</summary>
    private static void ValidateTaskFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireAttribute<StringAttributeMetadata>(metadata, "new_name", blockers, 100);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_tenantid", blockers);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_contactid", blockers);
        RequireAttribute<PicklistAttributeMetadata>(metadata, "new_reason", blockers);
        RequireAttribute<StringAttributeMetadata>(metadata, "new_triggerweek", blockers, 8);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_assigneecontactid", blockers);
        RequireAttribute<DateTimeAttributeMetadata>(metadata, "new_dueon", blockers);
        RequireAttribute<PicklistAttributeMetadata>(metadata, "new_taskstatus", blockers);
        RequireAttribute<PicklistAttributeMetadata>(metadata, "new_resultcode", blockers);
        RequireAttribute<IntegerAttributeMetadata>(metadata, "new_escalationlevel", blockers);
    }

    /// <summary>CareLog 必須有原操作唯一識別及既有完整稽核投影欄位。</summary>
    private static void ValidateCareLogFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireAttribute<StringAttributeMetadata>(metadata, "new_name", blockers, 100);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_tenantid", blockers);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_caretaskid", blockers);
        RequireAttribute<LookupAttributeMetadata>(metadata, "new_actorcontactid", blockers);
        RequireAttribute<DateTimeAttributeMetadata>(metadata, "new_loggedon", blockers);
        RequireAttribute<PicklistAttributeMetadata>(metadata, "new_resultcode", blockers);
        var operation = metadata.Attributes?.SingleOrDefault(field => field.LogicalName == OperationField);
        if (!D365CareSchemaCapability.IsRequiredOperationId(operation))
            blockers.Add("new_carelog.new_operationid 必須為必填 String(36)。");
    }

    /// <summary>檢查唯一欄位是否存在且為指定型別；字串長度必須等於計畫或 CR-B-012 暫定值。</summary>
    private static void RequireAttribute<T>(EntityMetadata metadata, string logicalName, List<string> blockers,
        int? expectedMaximumLength = null) where T : AttributeMetadata
    {
        var attribute = metadata.Attributes?.SingleOrDefault(item => item.LogicalName == logicalName);
        if (attribute is not T typed || expectedMaximumLength.HasValue &&
            typed is StringAttributeMetadata text && text.MaxLength != expectedMaximumLength.Value)
            blockers.Add($"{metadata.LogicalName}.{logicalName} 欄位缺失、重複、欄型或最大長度不符。");
    }

    /// <summary>安全比對 AttributeMetadata 實體內恰有一個指定型別欄位。</summary>
    private static bool HasAttribute<T>(EntityMetadata metadata, string logicalName) where T : AttributeMetadata =>
        metadata.Attributes is { } attributes &&
        attributes.Count(attribute => attribute.LogicalName == logicalName && attribute is T) == 1 &&
        attributes.Count(attribute => attribute.LogicalName == logicalName) == 1;

    /// <summary>建立任務指令只能使用固定組織、有效小組與同教會小組長，且投遞鍵須屬同一任務。</summary>
    private static void ValidateCreate(CareTaskCreate command)
    {
        var key = command.Key;
        if (key.Scope.OrganizationId != GoodsShepherd20Organization || key.Scope.ChurchId == Guid.Empty ||
            key.ContactId == Guid.Empty || key.Reason is < CareTaskReason.ConsecutiveAbsences or > CareTaskReason.NewVisitorDidNotReturn ||
            command.OpenedAtUtc.Offset != TimeSpan.Zero || command.DueAtUtc != command.OpenedAtUtc.AddDays(7) ||
            command.Delivery.TaskId != key.GetTaskId() || command.Delivery.Id == Guid.Empty ||
            command.Delivery.Level != CareEscalationLevel.Group ||
            command.Delivery.Recipient.Role != CareWorkerRole.GroupLeader ||
            command.Delivery.Recipient.Scope != key.Scope || command.Delivery.Recipient.GroupId == Guid.Empty ||
            command.Delivery.Recipient.ContactId == Guid.Empty || command.Delivery.Recipient.ContactId == key.ContactId)
            throw new ArgumentException("關懷任務建立指令不符合固定範圍或初次投遞契約。", nameof(command));
    }

    /// <summary>拒絕缺少正式 task identity、RowVersion、原操作鍵或合法選項的結果指令。</summary>
    private static void ValidateResult(CareResultWrite command)
    {
        ValidateExpected(command.Expected);
        if (command.Expected.Key.Scope.OrganizationId != GoodsShepherd20Organization ||
            command.Actor.Scope != command.Expected.Key.Scope || command.Actor.GroupId != command.Expected.GroupId ||
            command.Actor.ContactId != command.Expected.AssigneeContactId || command.Actor.ContactId == Guid.Empty ||
            command.Actor.Role != GetAssigneeRole(command.Expected) || command.OperationId == Guid.Empty ||
            command.LogId != D365CareTransactionCandidates.CreateCareLogId(command.Expected.Id, command.OperationId) ||
            command.Code is < CareResultCode.Contacted or > CareResultCode.Other || command.NowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("關懷結果指令缺正式範圍、受指派角色、版次或原操作識別。", nameof(command));
    }

    /// <summary>拒絕非相鄰層級、異範圍收件者或不可重播的升級投遞指令。</summary>
    private static void ValidateEscalation(CareEscalationWrite command)
    {
        ValidateExpected(command.Expected);
        var nextRole = command.Expected.Level switch
        {
            CareEscalationLevel.Group => CareWorkerRole.AreaLeader,
            CareEscalationLevel.Area => CareWorkerRole.Pastor,
            _ => (CareWorkerRole?)null
        };
        if (command.Expected.Key.Scope.OrganizationId != GoodsShepherd20Organization ||
            nextRole is not { } role || command.NowUtc.Offset != TimeSpan.Zero ||
            command.Delivery.TaskId != command.Expected.Id ||
            command.Delivery.Level != (CareEscalationLevel)((int)command.Expected.Level + 1) ||
            command.Delivery.Id == Guid.Empty || command.Delivery.Recipient.Scope != command.Expected.Key.Scope ||
            command.Delivery.Recipient.GroupId != command.Expected.GroupId || command.Delivery.Recipient.Role != role ||
            command.Delivery.Recipient.ContactId == Guid.Empty || command.Delivery.Recipient.ContactId == command.Expected.Key.ContactId)
            throw new ArgumentException("關懷升級指令缺相鄰角色、原任務鍵或相符投遞識別。", nameof(command));
    }

    /// <summary>只接受 Core 已驗證的正式出席純值；D365 實際 occurrence 仍須交易端另行讀回。</summary>
    private static void ValidateAutoClose(CareAutoCloseWrite command)
    {
        ValidateExpected(command.Expected);
        var record = command.Attendance.Record;
        if (command.Expected.Key.Scope.OrganizationId != GoodsShepherd20Organization || record is null ||
            record.Id == Guid.Empty || record.Scope != command.Expected.Key.Scope ||
            record.ContactId != command.Expected.Key.ContactId || command.Attendance.OccurredAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("關懷自動結案指令缺正式出席識別或同範圍資料。", nameof(command));
    }

    /// <summary>在 Web 邊界重做公開 Core 快照的必要不變條件，避免依賴 Core assembly 的 internal helper。</summary>
    private static void ValidateExpected(CareTaskSnapshot expected)
    {
        var open = expected.Status is CareTaskStatus.Pending or CareTaskStatus.InProgress or CareTaskStatus.Escalated;
        if (expected.Id != expected.Key.GetTaskId() || expected.GroupId == Guid.Empty ||
            expected.AssigneeContactId == Guid.Empty || expected.AssigneeContactId == expected.Key.ContactId ||
            expected.Version <= 0 || expected.OpenedAtUtc == default ||
            expected.Status is < CareTaskStatus.Pending or > CareTaskStatus.AutoClosed ||
            expected.Level is < CareEscalationLevel.Group or > CareEscalationLevel.Pastor ||
            open && expected.Level != CareEscalationLevel.Pastor &&
                (!expected.DueAtUtc.HasValue || expected.DueAtUtc <= expected.OpenedAtUtc) ||
            expected.Level == CareEscalationLevel.Pastor && expected.DueAtUtc.HasValue ||
            expected.Level == CareEscalationLevel.Group && expected.Status == CareTaskStatus.Escalated)
            throw new ArgumentException("關懷交易的原任務快照欄位或版本不一致。", nameof(expected));
    }

    /// <summary>從已驗的正式層級推導結果操作角色；未知層級一律拒絕。</summary>
    internal static CareWorkerRole GetAssigneeRole(CareTaskSnapshot expected) => expected.Level switch
    {
        CareEscalationLevel.Group => CareWorkerRole.GroupLeader,
        CareEscalationLevel.Area => CareWorkerRole.AreaLeader,
        CareEscalationLevel.Pastor => CareWorkerRole.Pastor,
        _ => throw new ArgumentOutOfRangeException(nameof(expected), "關懷任務的正式層級無效。")
    };

    /// <summary>建立於容器組成時即固定的部署快照，不允許 adapter 跨產品或組織重用。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name || value.OrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("Care transaction adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>Care 交易無法安全執行時提供固定 operation 與不含資料列內容的缺件摘要。</summary>
/// <param name="operation">固定的 ICareTaskTransactions 方法名稱。</param>
/// <param name="blockers">發布欄鍵或權威交易契約缺件；不得放入會友識別或 SDK 例外全文。</param>
internal sealed class D365CareTaskTransactionsUnavailableException(string operation, IReadOnlyList<string> blockers)
    : InvalidOperationException($"Care D365 {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>取得固定操作名稱，供離線驗收與宿主診斷使用。</summary>
    internal string Operation { get; } = operation;

    /// <summary>取得複製後的唯讀缺件清單，不包含任何資料列或個資。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}

/// <summary>單次建立使用的伺服器權威快照。只供同租約內建構交易，提交後不得保留可變 SDK 要求。</summary>
internal sealed record CareCreationAuthority(Guid NodeId, string ChannelKey, string LiffId, string WeeklyVersion,
    IReadOnlyList<D365CareAuthorityFence> Fences);
