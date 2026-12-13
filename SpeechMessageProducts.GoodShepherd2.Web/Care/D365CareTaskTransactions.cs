/*
檔案整體說明
目的與定位：G2-3 Care D365 原子交易介接邊界，依 CR-B-012【暫定】檢查固定 goodshepherd20 的已發布任務與紀錄結構。
主要功能與流程：四個 ICareTaskTransactions 操作先核對指令範圍與固定部署，再以 Host 借用的單一 Dataverse lease
驗 WhoAmI、讀取 new_caretask／new_carelog 已發布 metadata、檢查正式主鍵、欄型、RowVersion、樂觀並行、既有任務鍵，
以及暫定 new_operationid 欄與 Active 原操作鍵。即使 schema gate 通過，也在任何資料列 I/O 前拒絕目前尚未有核定欄位
或權威來源支援的任務小組、現任角色、出席實際時間及 F4 投遞交易語意；不假裝完成、重送或回傳無變更。
使用邊界與維護：本檔不保存 SDK、租約、個資、使用者狀態或跨請求快取。同步 SDK metadata 呼叫由共用 lease helper
完整等待並確定歸還；取消在 SDK 返回後傳遞。任何操作都不執行 Create、Update 或資料列查詢。合成 SDK 測試證明 schema
未就緒或暫定欄鍵齊備但業務權威缺件時均 fail closed，不能取代線 C 發布讀回或正式交易驗收。
*/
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
internal sealed class D365CareTaskTransactions(IDataverseConnectionManager manager, SchedulingOptions deployment)
    : ICareTaskTransactions
{
    private const string TaskTable = "new_caretask";
    private const string CareLogTable = "new_carelog";
    private const string TaskPrimaryId = "new_caretaskid";
    private const string CareLogPrimaryId = "new_carelogid";
    private const string OperationField = "new_operationid";
    private const string OperationKey = "new_ak_carelog_operation";
    private const int OperationIdMaximumLength = 36;

    private static readonly string[] TaskKeyFields =
        ["new_tenantid", "new_contactid", "new_reason", "new_triggerweek"];
    private static readonly string[] OperationKeyFields = [OperationField, "new_tenantid"];
    private static readonly IReadOnlyList<string> CommonBlockers = Array.AsReadOnly(new[]
    {
        "new_caretask 未有已核定且穩定保存原任務小組的欄位；不能從可變的 Contact 目前歸屬重建歷史授權。",
        "尚無已核定的 D365 權威查詢契約，可在同一交易重驗 GroupLeader、AreaLeader、Pastor 的現任角色與小組路徑。"
    });

    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly Guid organizationId = ValidateDeployment(deployment);

    /// <summary>固定部署只能指向好牧人產品及核定的 goodshepherd20 組織。</summary>
    internal static Guid GoodsShepherd20Organization => D365CareSchemaCapability.GoodsShepherd20Organization;

    /// <summary>按任務業務鍵建立待處理任務並同交易保留初次投遞；目前缺少穩定小組與 F4 outbox 權威而拒絕。</summary>
    /// <param name="command">由 Core 建立、帶有同教會小組長及原任務鍵的純值指令。</param>
    /// <param name="cancellationToken">原呼叫端取消；同步 metadata SDK 完成並歸還 lease 後才傳遞。</param>
    /// <returns>在所有契約完整後才可能是已知交易結果；目前以明確缺件例外拒絕。</returns>
    public Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCreate(command);
        return RefuseAsync(nameof(CreateAsync), cancellationToken,
            "沒有已發布的 CareDeliveryIntent 欄位映射或 D365 與 F4 同交易 outbox 橋接；不能建立會遺失通知的任務。",
            "建立後未知結果雖可沿 CareTask business key 對帳，但目前無法原子確認其初次 F4 投遞是否一併保留。");
    }

    /// <summary>以 RowVersion 同交易追加固定結果碼並更新任務；目前無法從正式列重驗原小組與現任角色。</summary>
    /// <param name="command">帶有原任務快照、版本、受權同工、結果碼及固定 CareLog 識別的純值指令。</param>
    /// <param name="cancellationToken">原呼叫端取消。</param>
    /// <returns>同一原操作鍵的已知交易結果；目前以明確缺件例外拒絕。</returns>
    public Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateResult(command);
        return RefuseAsync(nameof(RecordResultAsync), cancellationToken,
            "new_caretask 未保存原小組，不能證明 Expected 快照仍屬目前任務授權範圍。",
            "尚無已核定的同工角色／指派權威 reader，不能依 command.Actor 或呼叫端快照授權結果寫入。");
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
            ReadPublishedReadiness, cancellationToken);
        var blockers = schema.Concat(CommonBlockers).Concat(operationBlockers)
            .Distinct(StringComparer.Ordinal).ToArray();
        throw new D365CareTaskTransactionsUnavailableException(operation, blockers);
    }

    /// <summary>在 WhoAmI 已由 lease helper 驗證的同一 SDK 服務上檢查兩表 metadata，不讀取資料列。</summary>
    private static IReadOnlyList<string> ReadPublishedReadiness(IOrganizationService service)
    {
        var task = ReadPublished(service, TaskTable);
        var log = ReadPublished(service, CareLogTable);
        var blockers = new List<string>();
        ValidateTable(task, TaskTable, TaskPrimaryId, blockers);
        ValidateTable(log, CareLogTable, CareLogPrimaryId, blockers);
        ValidateTaskFields(task, blockers);
        ValidateCareLogFields(log, blockers);
        if (!HasActiveKey(task, "new_ak_caretask", TaskKeyFields))
            blockers.Add("new_caretask 的 new_ak_caretask 未讀回精確欄序集合與 Active 狀態。");
        if (!HasActiveKey(log, OperationKey, OperationKeyFields))
            blockers.Add("new_carelog 的 new_ak_carelog_operation 未讀回 (new_operationid,new_tenantid) Active 鍵。");
        return Array.AsReadOnly(blockers.Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>metadata request 明確指定已發布版本，且實體識別必須與查詢項相同。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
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
        RequireAttribute<StringAttributeMetadata>(metadata, OperationField, blockers, OperationIdMaximumLength);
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

    /// <summary>替代鍵名稱、無重複欄位集合及平台 Active 狀態皆須吻合。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string name, string[] fields)
    {
        var keys = metadata.Keys?.Where(candidate => candidate.LogicalName == name).ToArray();
        if (keys is not { Length: 1 } || keys[0].EntityKeyIndexStatus != EntityKeyIndexStatus.Active ||
            keys[0].KeyAttributes is not { Length: > 0 } actual || actual.Length != fields.Length ||
            actual.Distinct(StringComparer.Ordinal).Count() != actual.Length)
            return false;
        return fields.All(field => actual.Contains(field, StringComparer.Ordinal));
    }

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
            command.Actor.Role != GetAssigneeRole(command.Expected) || command.LogId == Guid.Empty ||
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
    private static CareWorkerRole GetAssigneeRole(CareTaskSnapshot expected) => expected.Level switch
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
