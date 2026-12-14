/*
檔案整體說明
目的與定位：G2-2 小組週報的 Dataverse writer，實作 IWeeklyReportStore，並使用線 B 已有的 D365WeeklyReportIdentityReader 定位原案。
主要功能與流程：每次資料存取先核對固定 goodshepherd20、測試教會、Published report／attendance metadata、唯一週報鍵及原 List 歷史映射。建立時以一個 ExecuteTransactionRequest 同時 Create 週報並把所有原出席列指向該週報，所有出席更新都使用讀回的 RowVersion。建立後沿同一週報鍵、正式 report ID、List 與完整出席 Lookup 讀回。來源查詢只發布完整教會／週／List 名冊及具有完整路徑快照的報告。
使用邊界與維護：唯一的 SDK lease 由共用 Dataverse manager 擁有，SDK 同步呼叫完整返回後才歸還；取消在送交易前拒絕，交易結果未知時另借新 lease 只讀查原 DedupeKey，不盲目重送。沒有跨請求快取、使用者狀態或背景工作。單次交易最多 250 個出席列，較大集合 fail closed，不切成多筆以免週報與出席 Lookup 部分提交。
失敗處理與驗證：缺欄、錯欄型、Active key 漂移、舊原列、錯教會／List／週、重複正式 ID、已連到其他週報、輸入超長或 transaction 上限均在發布前拒絕。SDK 替身測試驗證一次交易、RowVersion、原鍵重送及未知結果對帳；Published 讀回和 LiveGS2 必須另行驗收。本 writer 依【暫定】保留欄值 100000000、52 週標記及週報欄位契約，Published metadata 必須逐值符合才會執行資料列操作。
*/
#nullable enable
using System.Globalization;
using System.Collections.ObjectModel;
using System.ServiceModel;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>週報交易送出後無法確認時的明確結果；只能沿同一教會、週鍵及原週報 ID 唯讀續查。</summary>
/// <param name="innerException">保留原始 SDK 或傳輸例外給共用診斷 owner。</param>
internal sealed class WeeklyReportReconciliationRequiredException(Exception innerException)
    : InvalidOperationException("週報交易結果未確認；須沿原業務鍵唯讀對帳。", innerException);

/// <summary>使用唯一 DedupeKey 與一個 D365 ExecuteTransaction 原子保存週報及其出席關聯。</summary>
internal sealed class D365WeeklyReportStore : IWeeklyReportStore
{
    private const string ReportTable = "new_group_present_weekly_report";
    private const string ReportId = "new_group_present_weekly_reportid";
    private const string ReportList = "new_list_group_present_weekly_report";
    private const string ReportSunday = "new_sunday_date";
    private const string ReportWeek = "new_weekkey";
    private const string ReportSubmitted = "new_submittedon";
    private const string ReportPath = "new_nodepath";
    private const string ReportKey = "new_dedupekey";
    private const string PresentField = "new_gs2presentcount";
    private const string NewcomersField = "new_gs2newcomercount";
    private const string PrayerField = "new_gs2prayer";
    private const string NotesField = "new_gs2notes";
    private const string ExpiresField = "new_gs2expiresweek";
    private const string RetentionField = "new_gs2retentionstatus";
    private const string PathSnapshotField = "new_nodepathsnapshot";
    private const string SnapshotName = "new_name";
    private const string AttendanceTable = "new_present_record";
    private const string AttendanceId = "new_present_recordid";
    private const string AttendanceGroup = "new_list_new_present_record";
    private const string AttendanceDate = "new_sunday_date";
    private const string AttendanceWeek = "new_weekkey";
    private const string AttendanceKey = "new_dedupekey";
    private const string AttendanceReportLookup = "new_group_present_weekly_report_prese";
    private const string AttendanceRelationship = "new_group_present_weekly_report_presentrecord";
    private const string ReportIndex = "new_ak_groupweekly_dedupe";
    private const string Taipei = "Asia/Taipei";
    private const int Yes = 100000001;
    private const int RetentionActive = 100000000;
    private const int RetentionPendingCleanup = 100000001;
    private const int RetentionWeeks = 52;
    private const int MaximumTransactionAttendanceRows = 250;
    private const int MaximumReports = WeeklySnapshot.MaximumGroups;
    private readonly IDataverseConnectionManager manager;
    private readonly WeeklyDeployment deployment;
    private readonly IChurchClock clock;
    private readonly IWeeklyAttendanceListMappingSource mappings;
    private readonly IPastoralTreeReader trees;
    private readonly D365WeeklyReportIdentityReader identities;

    /// <summary>固定部署下建立短期 D365 writer；歷史 List、牧養路徑與 SDK 都由外部既有 owner 提供。</summary>
    internal D365WeeklyReportStore(IDataverseConnectionManager manager, WeeklyDeployment deployment,
        IChurchClock clock, IWeeklyAttendanceListMappingSource mappings, IPastoralTreeReader trees,
        D365WeeklyReportIdentityReader identities)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(identities);
        if (deployment.Organization != D365WeeklyDirectories.GoodShepherd20Organization)
            throw new InvalidOperationException("週報 writer 只允許固定 goodshepherd20 測試組織。");
        this.manager = manager;
        this.deployment = deployment;
        this.clock = clock;
        this.mappings = mappings;
        this.trees = trees;
        this.identities = identities;
    }

    /// <summary>按歷史原 List 定位本教會、小組、台北週的唯一回報；舊 legacy 列只作衝突，不冒充完整資料。</summary>
    public async Task<WeeklyReport?> FindAsync(WeeklyPeriod period, Guid groupId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePeriod(period);
        if (groupId == Guid.Empty) throw new ArgumentException("週報小組識別不可為空。", nameof(groupId));
        var identity = await identities.FindAsync(period, groupId, cancellationToken).ConfigureAwait(false);
        if (identity is null) return null;
        if (identity.IsLegacy) throw LegacyConflict();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
            service => ReadById(service, period, groupId, identity.ListId, identity.Id, cancellationToken),
            cancellationToken);
    }

    /// <summary>以 Active DedupeKey 建立週報並原子連結全部出席列；失敗或未知只按原鍵讀回。</summary>
    public async Task<WeeklyReport> CreateOnceAsync(WeeklyReport candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCandidate(candidate);
        var preexisting = await identities.FindAsync(candidate.Period, candidate.GroupId, cancellationToken)
            .ConfigureAwait(false);
        if (preexisting is { IsLegacy: true }) throw LegacyConflict();
        if (preexisting is { } original)
        {
            var originalReport = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
                service => ReadById(service, candidate.Period, candidate.GroupId, original.ListId,
                    original.Id, cancellationToken), cancellationToken);
            if (!SameBusinessContent(originalReport, candidate)) throw ExistingConflict();
            return originalReport;
        }
        var mappingSnapshot = await mappings.ReadAsync(candidate.Period, candidate.GroupId, cancellationToken)
            .ConfigureAwait(false);
        if (mappingSnapshot.Period != candidate.Period || mappingSnapshot.SelectedNodeId != candidate.GroupId ||
            mappingSnapshot.Rows.Count != 1 || mappingSnapshot.Rows[0] is not { } mapping ||
            mapping.ListId == Guid.Empty || mapping.NodeId != candidate.GroupId)
            throw InvalidReport();

        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
                service => CreateWithinService(service, candidate, mapping.ListId, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is TimeoutException or FaultException<OrganizationServiceFault>)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var identity = await identities.FindAttemptAsync(candidate.Period, candidate.GroupId, candidate.Id,
                    cancellationToken).ConfigureAwait(false);
                if (identity is { IsLegacy: false, Id: var id } && id == candidate.Id)
                {
                    var confirmed = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
                        service => ReadById(service, candidate.Period, candidate.GroupId, mapping.ListId, id,
                            cancellationToken), cancellationToken);
                    if (SameBusinessContent(confirmed, candidate)) return confirmed;
                }
            }
            catch (Exception reconciliationException) when (reconciliationException is not OperationCanceledException)
            {
                throw new WeeklyReportReconciliationRequiredException(reconciliationException);
            }
            throw new WeeklyReportReconciliationRequiredException(exception);
        }
    }

    /// <summary>取得一週完整的正式回報與有效小組名冊，任何部分來源、重複鍵或缺少歷史快照都拒絕發布。</summary>
    public async Task<WeeklyRollupSource> ReadSourceAsync(WeeklyPeriod period, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePeriod(period);
        var mappingSnapshot = await mappings.ReadAsync(period, null, cancellationToken).ConfigureAwait(false);
        if (mappingSnapshot.Period != period || mappingSnapshot.Rows.Count > MaximumReports)
            throw InvalidReport();
        var tree = await trees.ReadAsync(period.Scope.OrganizationId, period.Scope.ChurchId, cancellationToken)
            .ConfigureAwait(false) ?? throw InvalidReport();
        var groups = new List<WeeklyKnownGroup>(mappingSnapshot.Rows.Count);
        var mappingByList = new Dictionary<Guid, WeeklyAttendanceListMapping>();
        var groupIds = new HashSet<Guid>();
        foreach (var mapping in mappingSnapshot.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = tree.FindPath(mapping.NodeId);
            if (mapping.Period != period || mapping.ListId == Guid.Empty || mapping.NodeId == Guid.Empty ||
                path is null || path.Nodes.Count < 2 || path.OrganizationId != period.Scope.OrganizationId ||
                path.ChurchId != period.Scope.ChurchId || !mappingByList.TryAdd(mapping.ListId, mapping) ||
                !groupIds.Add(mapping.NodeId))
                throw InvalidReport();
            groups.Add(new WeeklyKnownGroup(new WeeklyGroup(period.Scope, mapping.NodeId, path.Nodes[^2].Id), path));
        }

        var reports = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
            service => ReadSourceReports(service, period, mappingByList, cancellationToken), cancellationToken);
        return new WeeklyRollupSource(period, Array.AsReadOnly(groups.ToArray()), Array.AsReadOnly(reports));
    }

    /// <summary>同一租約內驗 schema、教會、重送原鍵及各出席 CAS，然後只送一筆 ExecuteTransactionRequest。</summary>
    private WeeklyReport CreateWithinService(IOrganizationService service, WeeklyReport candidate, Guid listId,
        CancellationToken ct)
    {
        ValidatePublishedSchema(service);
        VerifyChurch(service, candidate.Period.Scope.ChurchId, ct);
        var prior = ReadByKey(service, candidate.Period, candidate.GroupId, listId, candidate.DedupeKey, ct);
        if (prior is not null)
        {
            if (!SameBusinessContent(prior, candidate)) throw ExistingConflict();
            return prior;
        }

        if (candidate.AttendanceIds.Count > MaximumTransactionAttendanceRows)
            throw new InvalidOperationException("週報同交易出席列數超過 250 筆固定上限。");
        var attendance = ReadAttendanceForLink(service, candidate, listId, ct);
        var expectedAttendance = candidate.AttendanceIds.Order().ToArray();
        if (!attendance.Select(row => row.Id).Order().SequenceEqual(expectedAttendance))
            throw InvalidReport();

        var requests = new OrganizationRequestCollection
        {
            new CreateRequest { Target = CreateReportRow(candidate, listId) }
        };
        foreach (var row in attendance)
        {
            if (row.ReportId is Guid report && report != candidate.Id) throw ExistingConflict();
            if (row.ReportId == candidate.Id) continue;
            if (string.IsNullOrWhiteSpace(row.RowVersion)) throw InvalidReport();
            var update = new Entity(AttendanceTable, row.Id)
            {
                RowVersion = row.RowVersion,
                [AttendanceReportLookup] = new EntityReference(ReportTable, candidate.Id)
            };
            requests.Add(new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }

        ct.ThrowIfCancellationRequested();
        service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = true });
        ct.ThrowIfCancellationRequested();
        var confirmed = ReadById(service, candidate.Period, candidate.GroupId, listId, candidate.Id, ct);
        if (!SameBusinessContent(confirmed, candidate) ||
            !confirmed.AttendanceIds.Order().SequenceEqual(expectedAttendance))
            throw InvalidReport();
        return confirmed;
    }

    /// <summary>沿原正式 ID 讀回並檢查唯一替代鍵、原 List、週界、內容、路徑與完整出席 Lookup。</summary>
    private WeeklyReport ReadById(IOrganizationService service, WeeklyPeriod period, Guid groupId, Guid listId,
        Guid id, CancellationToken ct)
    {
        ValidatePublishedSchema(service);
        VerifyChurch(service, period.Scope.ChurchId, ct);
        var row = service.Retrieve(ReportTable, id, ReportColumns());
        return ProjectReport(service, row, period, groupId, listId, ct);
    }

    /// <summary>依 DedupeKey 只容許一列；不同 ID、legacy 鍵或重複資料均視為衝突。</summary>
    private WeeklyReport? ReadByKey(IOrganizationService service, WeeklyPeriod period, Guid groupId, Guid listId,
        string key, CancellationToken ct)
    {
        var query = new QueryExpression(ReportTable) { ColumnSet = ReportColumns(), TopCount = 2 };
        query.Criteria.AddCondition(ReportKey, ConditionOperator.Equal, key);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1) throw ExistingConflict();
        return result.Entities.Count == 0 ? null : ProjectReport(service, result.Entities[0], period, groupId, listId, ct);
    }

    /// <summary>將單一列及其全部出席參照轉成 Core 純值；SDK Entity 不離開原租約。</summary>
    private WeeklyReport ProjectReport(IOrganizationService service, Entity row, WeeklyPeriod period, Guid groupId,
        Guid listId, CancellationToken ct)
    {
        if (row is not { LogicalName: ReportTable, Id: var id } || id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>(ReportList) is not { LogicalName: "list", Id: var actualList } ||
            actualList != listId || row.GetAttributeValue<string>(ReportWeek) != period.WeekKey ||
            row.GetAttributeValue<string>(ReportKey) != $"{period.Scope.ChurchId:N}_{groupId:N}_{period.WeekKey}" ||
            row.GetAttributeValue<DateTime?>(ReportSubmitted) is not { } submitted ||
            submitted.Kind == DateTimeKind.Local ||
            row.GetAttributeValue<DateTime?>(ReportSunday) is not { } sunday || !IsWeekDate(sunday, period, clock) ||
            row.GetAttributeValue<string>(PrayerField) is { Length: > WeeklySubmission.MaximumTextLength } ||
            row.GetAttributeValue<string>(NotesField) is { Length: > WeeklySubmission.MaximumTextLength } ||
            row.GetAttributeValue<int?>(PresentField) is not { } present ||
            row.GetAttributeValue<int?>(NewcomersField) is not { } newcomers ||
            row.GetAttributeValue<string>(ExpiresField) != ExpiryWeek(period) ||
            row.GetAttributeValue<OptionSetValue>(RetentionField) is not { Value: RetentionActive } ||
            row.GetAttributeValue<string>(PathSnapshotField) is not { Length: > 0 and <= 4000 } pathJson ||
            row.GetAttributeValue<string>(ReportPath) is not { Length: > 0 and <= 400 })
            throw InvalidReport();

        var submittedUtc = new DateTimeOffset(DateTime.SpecifyKind(submitted, DateTimeKind.Utc));
        if (WeeklyPeriod.At(period.Scope, clock, submittedUtc) != period || IsPastRetention(period))
            throw InvalidReport();
        var path = DeserializePath(pathJson, period, groupId);
        if (row.GetAttributeValue<string>(ReportPath) != CompactPath(path)) throw InvalidReport();
        var areaId = path.Nodes[^2].Id;
        var content = new WeeklySubmission(present, newcomers, NormalizeStoredText(row.GetAttributeValue<string>(PrayerField)),
            NormalizeStoredText(row.GetAttributeValue<string>(NotesField)));
        if (!content.IsValid()) throw InvalidReport();
        var attendanceIds = ReadLinkedAttendance(service, period, groupId, listId, id, ct);
        return new WeeklyReport(id, period, new WeeklyGroup(period.Scope, groupId, areaId), path,
            submittedUtc, content, attendanceIds);
    }

    /// <summary>完整讀回同一報告的出席關聯；重複 ID、錯 List、跨週或缺 RowVersion 均拒絕。</summary>
    private ReadOnlyCollection<Guid> ReadLinkedAttendance(IOrganizationService service, WeeklyPeriod period,
        Guid groupId, Guid listId, Guid reportId, CancellationToken ct)
    {
        var (start, end) = WeekUtcBounds(period);
        var query = new QueryExpression(AttendanceTable)
        {
            ColumnSet = new ColumnSet(AttendanceId, AttendanceGroup, AttendanceDate, AttendanceWeek,
                AttendanceKey, AttendanceReportLookup, "statecode", "versionnumber"),
            TopCount = MaximumTransactionAttendanceRows + 1
        };
        query.Criteria.AddCondition(AttendanceReportLookup, ConditionOperator.Equal, reportId);
        query.Criteria.AddCondition(AttendanceGroup, ConditionOperator.Equal, listId);
        query.Criteria.AddCondition(AttendanceWeek, ConditionOperator.Equal, period.WeekKey);
        query.Criteria.AddCondition(AttendanceDate, ConditionOperator.GreaterEqual, start);
        query.Criteria.AddCondition(AttendanceDate, ConditionOperator.LessThan, end);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumTransactionAttendanceRows)
            throw InvalidReport();
        var ids = new HashSet<Guid>();
        foreach (var row in rows.Entities)
            if (row is not { LogicalName: AttendanceTable, Id: var id } || id == Guid.Empty || !ids.Add(id) ||
                row.GetAttributeValue<EntityReference>(AttendanceGroup) is not { LogicalName: "list", Id: var group } ||
                group != listId || row.GetAttributeValue<string>(AttendanceWeek) != period.WeekKey ||
                row.GetAttributeValue<EntityReference>(AttendanceReportLookup) is not
                    { LogicalName: ReportTable, Id: var owner } || owner != reportId ||
                row.GetAttributeValue<DateTime?>(AttendanceDate) is not { } date || !Within(date, start, end))
                throw InvalidReport();
        return Array.AsReadOnly(ids.Order().ToArray());
    }

    /// <summary>查完整且同週、同 List 的出席列後才規劃 CAS 更新，不信任 caller 的 ID 集合。</summary>
    private AttendanceLinkRow[] ReadAttendanceForLink(IOrganizationService service, WeeklyReport candidate,
        Guid listId, CancellationToken ct)
    {
        var (start, end) = WeekUtcBounds(candidate.Period);
        var ids = candidate.AttendanceIds.ToArray();
        if (ids.Length == 0) return [];
        var result = new List<AttendanceLinkRow>(ids.Length);
        foreach (var batch in ids.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression(AttendanceTable)
            {
                ColumnSet = new ColumnSet(AttendanceId, AttendanceGroup, AttendanceDate, AttendanceWeek,
                    AttendanceKey, AttendanceReportLookup, "statecode", "versionnumber"),
                TopCount = batch.Length + 1
            };
            query.Criteria.AddCondition(AttendanceId, ConditionOperator.In, batch.Cast<object>().ToArray());
            query.Criteria.AddCondition(AttendanceGroup, ConditionOperator.Equal, listId);
            query.Criteria.AddCondition(AttendanceWeek, ConditionOperator.Equal, candidate.Period.WeekKey);
            query.Criteria.AddCondition(AttendanceDate, ConditionOperator.GreaterEqual, start);
            query.Criteria.AddCondition(AttendanceDate, ConditionOperator.LessThan, end);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count != batch.Length) throw InvalidReport();
            var batchIds = batch.ToHashSet();
            foreach (var row in rows.Entities)
            {
                if (row is not { LogicalName: AttendanceTable, Id: var id, RowVersion: { Length: > 0 } version } ||
                    !batchIds.Remove(id) ||
                    row.GetAttributeValue<EntityReference>(AttendanceGroup) is not { LogicalName: "list", Id: var actualList } ||
                    actualList != listId || row.GetAttributeValue<string>(AttendanceWeek) != candidate.Period.WeekKey ||
                    row.GetAttributeValue<DateTime?>(AttendanceDate) is not { } date || !Within(date, start, end))
                    throw InvalidReport();
                Guid? report = row.GetAttributeValue<EntityReference>(AttendanceReportLookup) is { } reference
                    ? reference.LogicalName == ReportTable && reference.Id != Guid.Empty ? reference.Id : throw InvalidReport()
                    : null;
                result.Add(new AttendanceLinkRow(id, version, report));
            }
            if (batchIds.Count != 0) throw InvalidReport();
        }
        return result.ToArray();
    }

    /// <summary>讀取一週所有有效教會週報，按權威 List-to-node 快照驗證，不依名稱或目前教會選擇合併。</summary>
    private WeeklySubmittedGroup[] ReadSourceReports(IOrganizationService service, WeeklyPeriod period,
        IReadOnlyDictionary<Guid, WeeklyAttendanceListMapping> mappingByList, CancellationToken ct)
    {
        if (mappingByList.Count == 0) return [];
        ValidatePublishedSchema(service);
        VerifyChurch(service, period.Scope.ChurchId, ct);
        if (IsPastRetention(period)) throw InvalidReport();
        var rows = new List<Entity>();
        foreach (var batch in mappingByList.Keys.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression(ReportTable)
            {
                ColumnSet = ReportColumns(),
                TopCount = MaximumReports + 1
            };
            query.Criteria.AddCondition(ReportList, ConditionOperator.In, batch.Cast<object>().ToArray());
            var periodRows = query.Criteria.AddFilter(LogicalOperator.Or);
            periodRows.AddCondition(ReportWeek, ConditionOperator.Equal, period.WeekKey);
            periodRows.AddCondition(ReportSunday, ConditionOperator.Equal, period.LocalSunday);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.MoreRecords || page.Entities.Count > MaximumReports ||
                rows.Count > MaximumReports - page.Entities.Count)
                throw InvalidReport();
            rows.AddRange(page.Entities);
        }

        var ids = new HashSet<Guid>();
        var groups = new HashSet<Guid>();
        var result = new List<WeeklySubmittedGroup>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: ReportTable } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>(ReportList) is not { LogicalName: "list", Id: var listId } ||
                !mappingByList.TryGetValue(listId, out var mapping) ||
                row.GetAttributeValue<string>(ReportWeek) != period.WeekKey ||
                row.GetAttributeValue<DateTime?>(ReportSunday) is not { } sunday || !IsWeekDate(sunday, period, clock) ||
                row.GetAttributeValue<string>(ReportKey) != $"{period.Scope.ChurchId:N}_{mapping.NodeId:N}_{period.WeekKey}" ||
                row.GetAttributeValue<string>(ExpiresField) != ExpiryWeek(period) ||
                row.GetAttributeValue<OptionSetValue>(RetentionField) is not { Value: RetentionActive } ||
                row.GetAttributeValue<string>(PathSnapshotField) is not { Length: > 0 and <= 4000 } pathJson ||
                row.GetAttributeValue<int?>(PresentField) is not { } present ||
                row.GetAttributeValue<int?>(NewcomersField) is not { } newcomers ||
                !groups.Add(mapping.NodeId))
                throw InvalidReport();
            var path = DeserializePath(pathJson, period, mapping.NodeId);
            var submitted = row.GetAttributeValue<DateTime?>(ReportSubmitted);
            if (submitted is null || submitted.Value.Kind == DateTimeKind.Local ||
                WeeklyPeriod.At(period.Scope, clock, new DateTimeOffset(DateTime.SpecifyKind(submitted.Value, DateTimeKind.Utc))) != period)
                throw InvalidReport();
            result.Add(new WeeklySubmittedGroup(row.Id, period, mapping.NodeId, path.Nodes[^2].Id, path,
                present, newcomers));
        }
        return result.ToArray();
    }

    /// <summary>建立一筆完整報告，包含可供既有 List 關聯使用的教會週鍵與逐節點純值歷史快照。</summary>
    private static Entity CreateReportRow(WeeklyReport candidate, Guid listId)
    {
        var pathText = CompactPath(candidate.Path);
        if (pathText.Length is <= 0 or > 400) throw new InvalidOperationException("週報人類可讀路徑超過已發布 400 字元欄位。");
        var pathJson = JsonSerializer.Serialize(new PathSnapshotPayload(1, candidate.Period.Scope.OrganizationId,
            candidate.Period.Scope.ChurchId, candidate.Period.WeekKey, candidate.GroupId,
            candidate.Path.Nodes.Select(node => new PathNodePayload(node.Id, node.ParentId, node.Name)).ToArray()));
        if (pathJson.Length > 4000) throw new InvalidOperationException("週報完整歷史路徑超過已發布 4000 字元欄位。");
        return new Entity(ReportTable, candidate.Id)
        {
            ["new_name"] = $"Gs2Weekly:{candidate.Period.Scope.ChurchId:N}:{candidate.GroupId:N}:{candidate.Period.WeekKey}",
            [ReportList] = new EntityReference("list", listId),
            [ReportSunday] = candidate.Period.LocalSunday,
            [ReportWeek] = candidate.Period.WeekKey,
            [ReportSubmitted] = TruncateToSecond(candidate.SubmittedAtUtc.UtcDateTime),
            [ReportPath] = pathText,
            [ReportKey] = candidate.DedupeKey,
            [PresentField] = candidate.Content.Present,
            [NewcomersField] = candidate.Content.Newcomers,
            [PrayerField] = candidate.Content.Prayer ?? string.Empty,
            [NotesField] = candidate.Content.Notes ?? string.Empty,
            [ExpiresField] = candidate.Period.LocalSunday.AddDays(RetentionWeeks * 7).ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            [RetentionField] = new OptionSetValue(RetentionActive),
            [PathSnapshotField] = pathJson
        };
    }

    /// <summary>只接受 JSON 版號、完整範圍、唯一節點及一條可重建路徑完全相符的快照。</summary>
    private static PastoralPathSnapshot DeserializePath(string json, WeeklyPeriod period, Guid groupId)
    {
        PathSnapshotPayload? payload;
        try { payload = JsonSerializer.Deserialize<PathSnapshotPayload>(json); }
        catch (JsonException exception) { throw new InvalidOperationException("週報歷史路徑快照格式錯誤。", exception); }
        if (payload is not { Version: 1 } || payload.OrganizationId != period.Scope.OrganizationId ||
            payload.ChurchId != period.Scope.ChurchId || payload.WeekKey != period.WeekKey ||
            payload.GroupId != groupId || payload.Nodes is not { Length: >= 2 and <= 4 })
            throw InvalidReport();
        var nodes = new List<PastoralNode>(payload.Nodes.Length);
        var ids = new HashSet<Guid>();
        foreach (var item in payload.Nodes)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 100)
                throw InvalidReport();
            nodes.Add(new PastoralNode(item.Id, item.ParentId, item.Name));
        }
        PastoralTreeSnapshot tree;
        try { tree = new PastoralTreeSnapshot(period.Scope.OrganizationId, period.Scope.ChurchId, nodes); }
        catch (ArgumentException exception) { throw new InvalidOperationException("週報歷史路徑拓撲無效。", exception); }
        var path = tree.FindPath(groupId);
        if (path is null || path.Nodes.Count != nodes.Count ||
            !path.Nodes.Select(node => node.Id).SequenceEqual(nodes.Select(node => node.Id)))
            throw InvalidReport();
        return path;
    }

    /// <summary>固定正式節點 ID 路徑使既有 400 字欄位保留可索引鍵，顯示名稱完整保存在新 Memo 快照。</summary>
    private static string CompactPath(PastoralPathSnapshot path) =>
        string.Join("/", path.Nodes.Select(node => node.Id.ToString("N")));

    /// <summary>檢查使用者輸入與固定核心上限，不接受超長欄位、錯誤週界或重複出席識別。</summary>
    private void ValidateCandidate(WeeklyReport candidate)
    {
        ValidatePeriod(candidate.Period);
        if (candidate.Id == Guid.Empty || candidate.Period.Scope.OrganizationId != deployment.Organization ||
            candidate.GroupId == Guid.Empty || candidate.AttendanceIds.Count > MaximumTransactionAttendanceRows ||
            candidate.Content.Prayer?.Length > WeeklySubmission.MaximumTextLength ||
            candidate.Content.Notes?.Length > WeeklySubmission.MaximumTextLength ||
            candidate.Path.Nodes.Count is < 2 or > 4 || candidate.Path.Nodes[^1].Id != candidate.GroupId)
            throw InvalidReport();
    }

    /// <summary>確認固定產品、教會測試標記及啟用狀態，避免相同 Account ID 跨用途使用。</summary>
    private static void VerifyChurch(IOrganizationService service, Guid churchId, CancellationToken ct)
    {
        var row = service.Retrieve("account", churchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: "account" } || row.Id != churchId ||
            row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            row.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            row.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidReport();
    }

    /// <summary>只接受唯一 Active key、400 字元必填內容及 Published 欄位實際 RequiredLevel 的保留欄位。</summary>
    private static void ValidatePublishedSchema(IOrganizationService service)
    {
        var report = ReadMetadata(service, ReportTable);
        if (report is null || report.LogicalName != ReportTable || report.PrimaryIdAttribute != ReportId ||
            report.PrimaryNameAttribute != SnapshotName || report.IsAuditEnabled?.Value != false ||
            !HasLookup(report, ReportList, "list") || !HasDate(report, ReportSunday) ||
            !HasString(report, ReportWeek, 8) || !HasDateTime(report, ReportSubmitted) ||
            !HasString(report, ReportPath, 400) || !HasString(report, ReportKey, 100) ||
            !HasWholeNumber(report, PresentField, AttributeRequiredLevel.ApplicationRequired) ||
            !HasWholeNumber(report, NewcomersField, AttributeRequiredLevel.ApplicationRequired) ||
            !HasMemo(report, PrayerField, WeeklySubmission.MaximumTextLength, AttributeRequiredLevel.ApplicationRequired) ||
            !HasMemo(report, NotesField, WeeklySubmission.MaximumTextLength, AttributeRequiredLevel.ApplicationRequired) ||
            !HasString(report, ExpiresField, 8, AttributeRequiredLevel.None) ||
            !HasChoice(report, RetentionField, RetentionActive, RetentionPendingCleanup, AttributeRequiredLevel.None) ||
            !HasMemo(report, PathSnapshotField, 4000) ||
            !HasAuditEnabled(report, PresentField) || !HasAuditEnabled(report, NewcomersField) ||
            !HasAuditEnabled(report, PrayerField) || !HasAuditEnabled(report, NotesField) ||
            !HasAuditEnabled(report, ExpiresField) || !HasAuditEnabled(report, RetentionField) ||
            !HasAuditEnabled(report, PathSnapshotField) || !HasActiveKey(report, ReportIndex, [ReportKey]) ||
            !HasAttendanceRelationship(report))
            throw new InvalidOperationException("週報 Published metadata 未符合目前只新增欄位候選。");
        var attendance = ReadMetadata(service, AttendanceTable);
        if (attendance is null || attendance.LogicalName != AttendanceTable ||
            !HasLookup(attendance, AttendanceReportLookup, ReportTable) ||
            attendance.IsOptimisticConcurrencyEnabled != true || !HasBigInt(attendance, "versionnumber"))
            throw new InvalidOperationException("週報出席 Lookup 或 RowVersion Published metadata 未符合原子交易契約。");
    }

    /// <summary>只在 D365 回覆目前已發布實體 metadata 時繼續；不將未發佈欄位計畫當作執行依據。</summary>
    private static EntityMetadata? ReadMetadata(IOrganizationService service, string logicalName) =>
        (service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse)?.EntityMetadata;

    /// <summary>確認同名欄位唯一、資料型別與精確容量相符。</summary>
    private static bool HasString(EntityMetadata metadata, string name, int length,
        AttributeRequiredLevel required = AttributeRequiredLevel.None) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name &&
            attribute is StringAttributeMetadata { MaxLength: var actual } && actual == length &&
            attribute.RequiredLevel?.Value == required) == 1;

    /// <summary>確認一般 Memo 欄精確容量相符。</summary>
    private static bool HasMemo(EntityMetadata metadata, string name, int length,
        AttributeRequiredLevel required = AttributeRequiredLevel.None) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name &&
            attribute is MemoAttributeMetadata { MaxLength: var actual } && actual == length &&
            attribute.RequiredLevel?.Value == required) == 1;

    /// <summary>確認整數計數欄為 Whole Number，拒絕 Double、Money 或 BigInt 漂移。</summary>
    private static bool HasWholeNumber(EntityMetadata metadata, string name, AttributeRequiredLevel required) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name && attribute is IntegerAttributeMetadata &&
            attribute.RequiredLevel?.Value == required) == 1;

    /// <summary>確認週日日期欄使用 DateOnly wire format。</summary>
    private static bool HasDate(EntityMetadata metadata, string name) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name &&
            attribute is DateTimeAttributeMetadata { Format: DateTimeFormat.DateOnly, DateTimeBehavior.Value: "UserLocal" }) == 1;

    /// <summary>確認提交時間保持 DateAndTime，不把 UTC 瞬間轉成 DateOnly。</summary>
    private static bool HasDateTime(EntityMetadata metadata, string name) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name &&
            attribute is DateTimeAttributeMetadata { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal" }) == 1;

    /// <summary>確認唯一 Lookup 目標，不能把報告或租戶關聯寫入其他實體。</summary>
    private static bool HasLookup(EntityMetadata metadata, string name, string target) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name &&
            attribute is LookupAttributeMetadata { Targets: { Length: 1 } targets } && targets[0] == target) == 1;

    /// <summary>確認保留選項同時具有暫定的 Active 與 PendingCleanup 值。</summary>
    private static bool HasChoice(EntityMetadata metadata, string name, int active, int pending,
        AttributeRequiredLevel required) =>
        metadata.Attributes?.OfType<PicklistAttributeMetadata>().Count(attribute => attribute.LogicalName == name &&
            attribute.RequiredLevel?.Value == required &&
            attribute.OptionSet?.Options?.Select(option => option.Value).ToHashSet().IsSupersetOf([active, pending]) == true) == 1;

    /// <summary>確認 versionnumber 仍為 D365 BigInt concurrency token。</summary>
    private static bool HasBigInt(EntityMetadata metadata, string name) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name && attribute is BigIntAttributeMetadata) == 1;

    /// <summary>新建週報欄位逐欄 Audit=true，既有實體的 Audit=false 維持原樣且不代替欄位級判斷。</summary>
    private static bool HasAuditEnabled(EntityMetadata metadata, string name) =>
        metadata.Attributes?.Count(attribute => attribute.LogicalName == name && attribute.IsAuditEnabled?.Value == true) == 1;

    /// <summary>報告父列的 Published 一對多關聯需精確符合出席子欄與 cascade 行為，避免交易外清理誤改關聯語意。</summary>
    private static bool HasAttendanceRelationship(EntityMetadata metadata)
    {
        var relationships = metadata.OneToManyRelationships?.Where(relationship =>
            relationship?.SchemaName == AttendanceRelationship).Take(2).ToArray();
        return relationships is
        [
            {
                SchemaName: AttendanceRelationship,
                ReferencingEntity: AttendanceTable,
                ReferencingAttribute: AttendanceReportLookup,
                ReferencedEntity: ReportTable,
                ReferencedAttribute: ReportId,
                CascadeConfiguration.Delete: CascadeType.Cascade,
                CascadeConfiguration.Merge: CascadeType.NoCascade
            }
        ];
    }

    /// <summary>確認唯一替代鍵名稱、欄序與 Active 建立狀態完全相符。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string keyName, string[] fields)
    {
        var keys = metadata.Keys?.Where(key => key.LogicalName == keyName).Take(2).ToArray();
        return keys is [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] &&
            actual.SequenceEqual(fields, StringComparer.Ordinal);
    }

    /// <summary>以小型投影查找 D365 報告欄，避免將完整週報本文或其他欄位拉入記憶體。</summary>
    private static ColumnSet ReportColumns() => new(ReportId, "new_name", ReportList, ReportSunday, ReportWeek,
        ReportSubmitted, ReportPath, ReportKey, PresentField, NewcomersField, PrayerField, NotesField,
        ExpiresField, RetentionField, PathSnapshotField, "statecode", "versionnumber");

    /// <summary>直接使用台北週界轉成 UTC 半開區間，避免日期字串的主機時區轉換。</summary>
    private (DateTime StartUtc, DateTime EndUtc) WeekUtcBounds(WeeklyPeriod period) =>
        (clock.ToUtc(new LocalDateTimeOfChurch(period.LocalSunday, Taipei)),
            clock.ToUtc(new LocalDateTimeOfChurch(period.LocalSunday.AddDays(7), Taipei)));

    /// <summary>日期範圍內允許 SDK 回 UTC 或未指定 Kind，但拒絕本機時區值。</summary>
    private static bool Within(DateTime value, DateTime startUtc, DateTime endUtc) =>
        value.Kind != DateTimeKind.Local &&
        DateTime.SpecifyKind(value, DateTimeKind.Utc) >= startUtc && DateTime.SpecifyKind(value, DateTimeKind.Utc) < endUtc;

    /// <summary>只接受 exact 台北週日鍵與當週 UserLocal DateOnly 值。</summary>
    internal static bool IsWeekDate(DateTime value, WeeklyPeriod period, IChurchClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (value.Kind == DateTimeKind.Local) return false;
        var localDate = value.Kind == DateTimeKind.Utc
            ? clock.ToChurchTime(value, Taipei).Date
            : value.Date;
        return localDate == period.LocalSunday.Date;
    }

    /// <summary>以台北當前伺服器週鍵判定已到期報告，過期資料不能繼續供儀表或區長推播使用。</summary>
    private bool IsPastRetention(WeeklyPeriod period) =>
        string.CompareOrdinal(WeeklyPeriod.At(period.Scope, clock, clock.UtcNow.ToUniversalTime()).WeekKey,
            ExpiryWeek(period)) >= 0;

    /// <summary>以 52 個台北週的固定暫定期限形成八字元保存邊界。</summary>
    private static string ExpiryWeek(WeeklyPeriod period) =>
        period.LocalSunday.AddDays(RetentionWeeks * 7).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>報表內容、正式鍵與路徑必須與首次提交一致，重送不覆蓋原列或改寫本文。</summary>
    private static bool SameBusinessContent(WeeklyReport stored, WeeklyReport candidate) =>
        stored.Id == candidate.Id && stored.Period == candidate.Period && stored.GroupId == candidate.GroupId &&
        stored.AreaId == candidate.AreaId &&
        stored.SubmittedAtUtc.UtcDateTime == TruncateToSecond(candidate.SubmittedAtUtc.UtcDateTime) &&
        stored.Content.Present == candidate.Content.Present && stored.Content.Newcomers == candidate.Content.Newcomers &&
        NormalizeStoredText(stored.Content.Prayer) == NormalizeStoredText(candidate.Content.Prayer) &&
        NormalizeStoredText(stored.Content.Notes) == NormalizeStoredText(candidate.Content.Notes) &&
        stored.AttendanceIds.Order().SequenceEqual(candidate.AttendanceIds.Order()) &&
        stored.Path.Nodes.Select(node => (node.Id, node.ParentId, node.Name))
            .SequenceEqual(candidate.Path.Nodes.Select(node => (node.Id, node.ParentId, node.Name)));

    /// <summary>UTC 提交時間向下取整秒，匹配 D365 UserLocal DateAndTime 持久化精度。</summary>
    private static DateTime TruncateToSecond(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    /// <summary>D365 將空白 Memo 正規化成 null；null 與空字串因此採同一持久化表示。</summary>
    private static string? NormalizeStoredText(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>台北週鍵必須是固定 goodshepherd20 組織內的無時區星期日午夜。</summary>
    private void ValidatePeriod(WeeklyPeriod period)
    {
        if (period.Scope.OrganizationId != deployment.Organization || period.Scope.ChurchId == Guid.Empty ||
            period.LocalSunday.Kind != DateTimeKind.Unspecified || period.LocalSunday.DayOfWeek != DayOfWeek.Sunday ||
            period.LocalSunday.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("週報範圍或台北週日鍵無效。", nameof(period));
    }

    /// <summary>固定拒絕資料列矛盾，不輸出原始教會、Contact、代禱或 D365 內容。</summary>
    private static InvalidOperationException InvalidReport() => new("週報資料列與已驗教會、週鍵或完整出席關聯不符。");

    /// <summary>既有週報或出席列已連到不同提交，保留原意圖而不覆寫任何資料。</summary>
    private static InvalidOperationException ExistingConflict() => new("週報唯一鍵已存在不同內容或出席列已屬其他報告。");

    /// <summary>舊版本列無法證明當時完整內容與出席關聯，禁止另建同週重複列。</summary>
    private static InvalidOperationException LegacyConflict() => new("週報週鍵已有舊版原列，須人工核對後才能建立新資料。");

    /// <summary>在 D365 同交易中保留原出席列版本與既有報告關聯。</summary>
    private sealed record AttendanceLinkRow(Guid Id, string RowVersion, Guid? ReportId);

    /// <summary>可序列化的歷史路徑純值，含正式組織、教會、週及小組識別。</summary>
    private sealed record PathSnapshotPayload(int Version, Guid OrganizationId, Guid ChurchId, string WeekKey,
        Guid GroupId, PathNodePayload[] Nodes);

    /// <summary>牧養快照節點由正式 ID、父 ID 與送出時名稱組成。</summary>
    private sealed record PathNodePayload(Guid Id, Guid? ParentId, string Name);
}
