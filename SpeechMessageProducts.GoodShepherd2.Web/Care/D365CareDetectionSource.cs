/*
檔案整體說明
目的與定位：G2-3 關懷偵測的唯讀 D365 正向出席證據 reader，供 F4 偵測 handler 建立有界候選快照。
主要功能與流程：固定驗證 goodshepherd20、教會測試租戶、已發布出席週列欄型與 Active 去重鍵，查詢過去
十二個台北週的小組簽到正證，再核對會友目前有效小組及其同教會啟用牧養節點帶領者。只將有正式小組簽到
正證的週標示 Present，其餘一律 Unknown，並將初訪週保持空值。最多查 6,001 列以偵測越界，最多發布 500 個
序列；超過上限時以 HasMore 明確拒絕部分快照，避免 F4 對不完整名單建立任務。
使用邊界與維護：本 reader 不把查無簽到推論為缺席，也不宣稱具備應出席週期、會期、完整出席回報或新朋友
首次造訪權威。固定組織由 WhoAmI 重驗，資料列依 Contact 教會、小組 Lookup 與節點教會重驗。SDK lease
由共用 lease helper 短期借用並確定歸還；取消在同步 SDK 返回後傳遞。SDK 物件只在一次讀取中存活，輸出純值
不含連線或個資文字，沒有跨請求快取、背景工作、計時器或寫入。合成 SDK 測試只驗正證投影及 fail-closed，
不代表已發布來源能完成缺席分類或實機驗收。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>固定 GoodShepherd2 測試組織內的唯讀小組簽到正證來源。</summary>
/// <param name="manager">Host 擁有的 Dataverse manager，本來源每次只借用一個短期 lease。</param>
/// <param name="deployment">Host 啟動時的固定產品與組織設定。</param>
/// <param name="clock">Host 擁有的教會時鐘，用於台北週界與 D365 UserLocal 日期範圍。</param>
internal sealed class D365CareDetectionSource(IDataverseConnectionManager manager, SchedulingOptions deployment,
    IChurchClock clock) : ICareDetectionSource
{
    private const string AttendanceTable = "new_present_record";
    private const string ContactField = "new_contact_new_present_record";
    private const string GroupField = "new_list_new_present_record";
    private const string SundayField = "new_sunday_date";
    private const string WeekField = "new_weekkey";
    private const string SmallGroupCountField = "new_group_present_this_week";
    private const string SmallGroupTimeField = "new_small_group_signing_time";
    private const string Taipei = "Asia/Taipei";
    private const int TestTenant = 100000001;
    private const int MaximumRows = 6001;
    private const int MaximumSeries = 500;
    private static readonly string[] AttendanceKey = ["new_dedupekey"];
    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly SchedulingOptions deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>只回傳完整可確認的同教會小組簽到正證；未知週不會被轉為缺席。</summary>
    /// <param name="scope">F4 已授權且固定部署的組織與教會範圍。</param>
    /// <param name="scheduledForUtc">原定排程瞬間，供呼叫端與此快照綁定。</param>
    /// <param name="triggerWeek">原定排程計算出的台北星期日週鍵。</param>
    /// <param name="maximumSeries">呼叫端要求的最大序列數，本 reader 僅接受不超過自身硬上限的值。</param>
    /// <param name="ct">原 F4 取消訊號；同步 SDK 返回並歸還 lease 後傳遞取消。</param>
    /// <returns>已脫離 SDK 的正證快照；超出序列上限時回傳 HasMore=true。</returns>
    public Task<CareDetectionBatch?> ReadAsync(AttendanceScope scope, DateTimeOffset scheduledForUtc,
        DateTime triggerWeek, int maximumSeries, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization ||
            scope.OrganizationId != deployment.OrganizationId || scope.ChurchId == Guid.Empty ||
            maximumSeries is < 1 or > MaximumSeries || scheduledForUtc.Offset != TimeSpan.Zero ||
            triggerWeek.Kind != DateTimeKind.Unspecified || triggerWeek.DayOfWeek != DayOfWeek.Sunday ||
            triggerWeek.TimeOfDay != TimeSpan.Zero)
            throw new InvalidOperationException("關懷出席來源的固定產品、範圍或週期無效。");

        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => Read(service, scope, scheduledForUtc, triggerWeek, maximumSeries, ct), ct);
        return Task.FromResult<CareDetectionBatch?>(result);
    }

    /// <summary>驗證已發布來源後，將同教會、目前同組小組簽到正證投影為十二週快照。</summary>
    private CareDetectionBatch Read(IOrganizationService service, AttendanceScope scope,
        DateTimeOffset scheduledForUtc, DateTime triggerWeek, int maximumSeries, CancellationToken ct)
    {
        VerifyPublishedAttendance(service, ct);
        VerifyChurch(service, scope.ChurchId, ct);

        var firstWeek = triggerWeek.AddDays(-7 * 11);
        var startUtc = clock.ToUtc(new LocalDateTimeOfChurch(firstWeek, Taipei));
        var endUtc = clock.ToUtc(new LocalDateTimeOfChurch(triggerWeek.AddDays(7), Taipei));
        var query = new QueryExpression(AttendanceTable)
        {
            TopCount = MaximumRows,
            ColumnSet = new ColumnSet(ContactField, GroupField, SundayField, WeekField,
                SmallGroupCountField, SmallGroupTimeField, "statecode")
        };
        query.Criteria.AddCondition(GroupField, ConditionOperator.NotNull);
        query.Criteria.AddCondition(SundayField, ConditionOperator.GreaterEqual, startUtc);
        query.Criteria.AddCondition(SundayField, ConditionOperator.LessThan, endUtc);
        var contact = query.AddLink("contact", ContactField, "contactid", JoinOperator.Inner);
        contact.Columns = new ColumnSet("parentcustomerid", "new_cell_list_contact", "statecode");
        contact.EntityAlias = "carecontact";
        contact.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, scope.ChurchId);

        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count >= MaximumRows)
            throw InvalidSource();

        var candidates = new Dictionary<(Guid Contact, Guid Group), CandidateBuilder>();
        var currentGroups = new Dictionary<Guid, Guid>();
        var groupLeaders = new Dictionary<Guid, Guid>();
        var verifiedLeaders = new HashSet<Guid>();
        var rowIds = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: AttendanceTable } || row.Id == Guid.Empty || !rowIds.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<EntityReference>(ContactField) is not { LogicalName: "contact", Id: var contactId } ||
                row.GetAttributeValue<EntityReference>(GroupField) is not { LogicalName: "list", Id: var groupId } ||
                row.GetAttributeValue<DateTime?>(SundayField) is not { } sunday || sunday.Kind == DateTimeKind.Local ||
                row.GetAttributeValue<int?>(SmallGroupCountField) is not { } attendanceCount || attendanceCount < 0)
                throw InvalidSource();

            var week = clock.ToChurchTime(DateTime.SpecifyKind(sunday, DateTimeKind.Utc), Taipei).Date;
            if (week.DayOfWeek != DayOfWeek.Sunday || week < firstWeek || week > triggerWeek ||
                row.GetAttributeValue<string>(WeekField) is { Length: > 0 } storedWeek &&
                storedWeek != week.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture))
                throw InvalidSource();

            if (!currentGroups.TryGetValue(contactId, out var currentGroup))
            {
                var person = service.Retrieve("contact", contactId,
                    new ColumnSet("statecode", "parentcustomerid", "new_cell_list_contact"));
                ct.ThrowIfCancellationRequested();
                if (person is not { LogicalName: "contact" } || person.Id != contactId ||
                    person.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    person.GetAttributeValue<EntityReference>("parentcustomerid") is not
                        { LogicalName: "account", Id: var owner } || owner != scope.ChurchId ||
                    person.GetAttributeValue<EntityReference>("new_cell_list_contact") is not
                        { LogicalName: "list", Id: var assignedGroup } || assignedGroup == Guid.Empty)
                    throw InvalidSource();
                currentGroup = assignedGroup;
                currentGroups.Add(contactId, currentGroup);
            }

            // 歷史小組異動後的舊簽到不歸入現行小組序列，也不能改寫成缺席證據。
            if (currentGroup != groupId || attendanceCount == 0)
                continue;
            if (row.GetAttributeValue<DateTime?>(SmallGroupTimeField) is { } recordedAt &&
                (recordedAt == default || recordedAt.Kind == DateTimeKind.Local))
                throw InvalidSource();

            if (!groupLeaders.TryGetValue(groupId, out var leaderId))
            {
                var group = service.Retrieve("list", groupId, new ColumnSet("new_pastoralnodeid", "statecode"));
                ct.ThrowIfCancellationRequested();
                if (group is not { LogicalName: "list" } || group.Id != groupId ||
                    group.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    group.GetAttributeValue<EntityReference>("new_pastoralnodeid") is not
                        { LogicalName: "new_pastoralnode", Id: var nodeId } || nodeId == Guid.Empty)
                    throw InvalidSource();
                var node = service.Retrieve("new_pastoralnode", nodeId,
                    new ColumnSet("new_tenantid", "new_isactive", "new_leadercontactid", "statecode"));
                ct.ThrowIfCancellationRequested();
                if (node is not { LogicalName: "new_pastoralnode" } || node.Id != nodeId ||
                    node.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    node.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: TestTenant } ||
                    node.GetAttributeValue<EntityReference>("new_tenantid") is not
                        { LogicalName: "account", Id: var nodeOwner } || nodeOwner != scope.ChurchId ||
                    node.GetAttributeValue<EntityReference>("new_leadercontactid") is not
                        { LogicalName: "contact", Id: var assignedLeader } || assignedLeader == Guid.Empty)
                    throw InvalidSource();
                leaderId = assignedLeader;
                groupLeaders.Add(groupId, leaderId);
            }
            if (verifiedLeaders.Add(leaderId))
            {
                var leader = service.Retrieve("contact", leaderId, new ColumnSet("statecode", "parentcustomerid"));
                ct.ThrowIfCancellationRequested();
                if (leader is not { LogicalName: "contact" } || leader.Id != leaderId ||
                    leader.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    leader.GetAttributeValue<EntityReference>("parentcustomerid") is not
                        { LogicalName: "account", Id: var leaderOwner } || leaderOwner != scope.ChurchId)
                    throw InvalidSource();
            }
            if (leaderId == contactId)
                throw InvalidSource();

            var key = (contactId, groupId);
            if (!candidates.TryGetValue(key, out var candidate))
            {
                candidate = new CandidateBuilder(scope, contactId, groupId, leaderId);
                candidates.Add(key, candidate);
            }
            else if (candidate.LeaderId != leaderId)
            {
                throw InvalidSource();
            }

            var index = (triggerWeek - week).Days / 7;
            if (!candidate.PresentWeeks.Add(index))
                throw InvalidSource();
        }

        var ordered = candidates.Values.OrderBy(candidate => candidate.ContactId).ThenBy(candidate => candidate.GroupId).ToArray();
        var hasMore = ordered.Length > maximumSeries;
        var published = ordered.Take(maximumSeries).Select(candidate => candidate.ToCandidate(triggerWeek)).ToArray();
        return new CareDetectionBatch(scope, scheduledForUtc, triggerWeek, published, hasMore);
    }

    /// <summary>只接受 phase 10 已發布週列的固定主鍵、欄型與 Active 去重鍵。</summary>
    private static void VerifyPublishedAttendance(IOrganizationService service, CancellationToken ct)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = AttendanceTable,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != AttendanceTable || metadata.PrimaryIdAttribute != "new_present_recordid" ||
            metadata.Attributes?.SingleOrDefault(field => field.LogicalName == "new_present_recordid")?.AttributeType != AttributeTypeCode.Uniqueidentifier ||
            !HasAttribute<LookupAttributeMetadata>(metadata, ContactField) ||
            !HasAttribute<LookupAttributeMetadata>(metadata, GroupField) ||
            !HasAttribute<DateTimeAttributeMetadata>(metadata, SundayField) ||
            !HasAttribute<StringAttributeMetadata>(metadata, WeekField) ||
            !HasAttribute<IntegerAttributeMetadata>(metadata, SmallGroupCountField) ||
            !HasAttribute<DateTimeAttributeMetadata>(metadata, SmallGroupTimeField) ||
            !HasAttribute<StateAttributeMetadata>(metadata, "statecode") ||
            !HasAttribute<StringAttributeMetadata>(metadata, "new_dedupekey") ||
            !HasActiveKey(metadata, "new_ak_presentrecord_dedupe", AttendanceKey))
            throw InvalidSource();
    }

    /// <summary>驗證教會仍為啟用的 GoodShepherd2 測試租戶。</summary>
    internal static void VerifyChurch(IOrganizationService service, Guid churchId, CancellationToken ct)
    {
        var account = service.Retrieve("account", churchId,
            new ColumnSet("new_product", "statecode", "new_istenant", "new_istesttenant"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != churchId ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: TestTenant } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: TestTenant })
            throw InvalidSource();
    }

    /// <summary>確認欄位存在且 metadata 型別精確；未知欄型不進入查詢投影。</summary>
    private static bool HasAttribute<T>(EntityMetadata metadata, string logicalName) where T : AttributeMetadata =>
        metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == logicalName) is T;

    /// <summary>鍵名、鍵欄位集合及平台 Active 狀態須同時吻合。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string name, string[] fields)
    {
        var key = metadata.Keys?.SingleOrDefault(candidate => candidate.LogicalName == name);
        return key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes is { Length: > 0 } actual &&
            actual.Length == fields.Length && fields.All(field => actual.Contains(field, StringComparer.Ordinal));
    }

    /// <summary>錯誤訊息不包含會友、教會、原始列或資料欄位內容。</summary>
    private static InvalidOperationException InvalidSource() => new("關懷出席來源的已發布結構、身分或範圍不完整。");

    /// <summary>單次回應的純值組裝器，只保留有界正式識別與週索引，離開呼叫後不會跨工作存活。</summary>
    private sealed class CandidateBuilder(AttendanceScope scope, Guid contactId, Guid groupId, Guid leaderId)
    {
        /// <summary>本次已核對的小組長正式識別。</summary>
        internal Guid LeaderId { get; } = leaderId;
        /// <summary>本次正式會友識別。</summary>
        internal Guid ContactId { get; } = contactId;
        /// <summary>本次正式小組識別。</summary>
        internal Guid GroupId { get; } = groupId;
        /// <summary>同一期間只存至多十二個正向出席週索引。</summary>
        internal HashSet<int> PresentWeeks { get; } = [];

        /// <summary>輸出完整十二週，沒有正證的週明確保留 Unknown，首次造訪權威尚缺故不填週鍵。</summary>
        internal CareDetectionCandidate ToCandidate(DateTime triggerWeek)
        {
            var subject = new CareDetectionSubject(scope, ContactId, AttendanceMeeting.SmallGroup, GroupId);
            var weeks = new CareAttendanceWeek[12];
            for (var index = 0; index < weeks.Length; index++)
                weeks[index] = new CareAttendanceWeek(subject, triggerWeek.AddDays(-7 * index),
                    PresentWeeks.Contains(index) ? CareAttendanceState.Present : CareAttendanceState.Unknown);
            var snapshot = new CareDetectionSnapshot(subject, triggerWeek, Array.AsReadOnly(weeks), null);
            return new CareDetectionCandidate(new CareTaskSubject(scope, ContactId, GroupId),
                new CareWorker(scope, GroupId, LeaderId, CareWorkerRole.GroupLeader), snapshot);
        }
    }
}
