/*
檔案整體說明
目的與定位：G2-1 消費線 C CR-B-006 交接的 Dataverse 出席週列，實作正式讀取、提交及同鍵對帳。
主要功能與流程：驗證固定測試組織、教會、Contact、小組與臺北週鍵，以資料庫唯一鍵建立，或用原列
RowVersion 條件更新；提交後讀回確認。傳輸結果不明時丟棄原租約，在新租約只查原週鍵，不重送寫入。
主要功能與流程：同一個已核對組織的租約內驗證 Contact 與原教會，再用 G2-0 週鍵和精確台北
UserLocal 日期合併定位。任何多列、錯歸屬、週鍵衝突、未知來源或缺版本皆拒絕。舊列維持原主鍵、
替代鍵、來源與小組。已出席保留原回執，原時間缺值也不補寫；否則只規劃該聚會旗標及 UTC 時間的 CAS。
確認原範圍零列才規劃建立，正式週列鍵涵蓋組織、教會、會友及週日，與各聚會事件鍵無關。
使用邊界與維護：借用已核對組織的 SDK 與明確台北時鐘。同步呼叫前後檢查取消，不保留原列、
SDK、跨請求快取或背景工作。貸出者仍唯一擁有租約，等待同步返回後才決定淘汰及歸還。
交付的純值與 SDK 候選只屬本次作業。資料庫唯一鍵及 RowVersion 保護跨程序並行，未知提交只查回而不重送。
合成測試驗證原始故障、跨週隔離、重送不改時間、實際 Execute 及完成後讀回；LiveGS2 另驗正式測試組織。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>已發布的出席週列來源選項。追加其他場次時，週列的既有來源必須保留。</summary>
internal enum D365AttendanceSource
{
    /// <summary>由領用已驗 LINE 事件的會友本人簽到。</summary>
    CheckIn = 100000000,
    /// <summary>由具備本組授權的代填者填寫。</summary>
    Proxy = 100000001,
    /// <summary>由具備本組授權的操作者補登已確認的過往週鍵。</summary>
    Backfill = 100000002,
    /// <summary>原週列來自已有資料匯入。增補場次不覆寫此來源。</summary>
    Import = 100000003
}

/// <summary>讓 G2-1 指定受控資料列首次建立來源，同時沿用唯一週列 CAS 與未知結果查回。</summary>
internal interface ID365AttendanceSourceWriter
{
    /// <summary>以伺服器提供的來源建立或更新一筆週列；既有列的來源不會被後續場次覆寫。</summary>
    Task<bool> TryRecordAsync(AttendanceRecord record, D365AttendanceSource source, CancellationToken cancellationToken);
}

/// <summary>代登提交沒有權威終態讀回時，要求呼叫端沿用原週鍵續查，不得另建新意圖。</summary>
internal sealed class AttendanceWriteReconciliationRequiredException(Exception? innerException = null)
    : Exception("代登原週列有待對帳。", innerException);

/// <summary>同一週列的一場聚會純值。正數代表已出席，歷史匯入未保留時間時原樣為空。</summary>
/// <param name="Count">既有出席值。大於零代表已出席，舊系統可能有大於一的人次。</param>
/// <param name="RecordedAtUtc">既有 UserLocal 時間對應的 UTC 瞬間。缺少原時間時不以本次時鐘補值。</param>
internal sealed record D365AttendanceWeeklyMeeting(int Count, DateTimeOffset? RecordedAtUtc);

/// <summary>本週唯一合法資料列的純值快照。原 SDK 實體只活在當次呼叫。</summary>
/// <param name="Id">原週列的正式資料庫主鍵。</param>
/// <param name="RowVersion">用於已驗唯一舊列的原條件版本。</param>
/// <param name="WeekKey">原日期鍵。未補鍵的舊列仍保留來源缺值。</param>
/// <param name="DedupeKey">原替代鍵。舊列的 legacy 鍵不被升級成新週列鍵。</param>
/// <param name="GroupId">原列歸屬的正式小組。不能以目前 Contact 的小組覆蓋歷史。</param>
/// <param name="Sunday">主日出席原投影。</param>
/// <param name="SmallGroup">小組出席原投影。</param>
/// <param name="PrayerMeeting">教會禱告會出席原投影。</param>
internal sealed record D365AttendanceWeeklyRow(Guid Id, string RowVersion, string? WeekKey, string? DedupeKey,
    Guid? GroupId, D365AttendanceWeeklyMeeting Sunday, D365AttendanceWeeklyMeeting SmallGroup,
    D365AttendanceWeeklyMeeting PrayerMeeting);

/// <summary>單次出席回執或待守門的寫入候選。借入的資料連線與原資料列不會保留在結果。</summary>
/// <param name="RowId">現有週列主鍵，或正式唯一鍵對應的新週列主鍵。</param>
/// <param name="Existing">同一聚會已出席時交原結果。該情形沒有待寫入候選。</param>
/// <param name="Candidate">具原版本的 SDK UpdateRequest 或首次 CreateRequest，由後續交易 owner 重驗後決定是否提交。</param>
internal sealed record D365AttendanceWeeklyPlan(Guid RowId, D365AttendanceWeeklyMeeting? Existing, OrganizationRequest? Candidate);

/// <summary>定位並提交正式出席週列，SDK 租約由管理器短期借用且由固定組織守門完整歸還。</summary>
internal sealed class D365AttendanceWeeklyStore : IAttendanceWriter, ID365AttendanceSourceWriter
{
    private const string Table = "new_present_record";
    private const string ContactField = "new_contact_new_present_record";
    private const string GroupField = "new_list_new_present_record";
    private const string DateField = "new_sunday_date";
    private const string WeekField = "new_weekkey";
    private const string KeyField = "new_dedupekey";
    private const string SourceField = "new_source";
    private const string Taipei = "Asia/Taipei";
    private const int Yes = 100000001;
    private static readonly MeetingFields Sunday = new("new_sunday_present_this_week", "new_sunday_signing_time");
    private static readonly MeetingFields SmallGroup = new("new_group_present_this_week", "new_small_group_signing_time");
    private static readonly MeetingFields PrayerMeeting = new("new_prayer_meeting_number", "new_prayer_meeting_on_time");
    private readonly IChurchClock clock;
    private readonly IDataverseConnectionManager? manager;
    private readonly SchedulingOptions? deployment;

    /// <summary>供離線純查詢及候選測試使用，不註冊為正式寫入器。</summary>
    internal D365AttendanceWeeklyStore(IChurchClock clock)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>正式 Host 建構式，固定組織與租約管理器由啟動組態提供。</summary>
    internal D365AttendanceWeeklyStore(IChurchClock clock, IDataverseConnectionManager manager,
        SchedulingOptions deployment) : this(clock)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
    }

    /// <summary>在已驗固定組織的租約中提交一次出席；不明結果以新租約讀回原週列，不重送寫入。</summary>
    public Task<bool> TryRecordAsync(AttendanceRecord record, CancellationToken cancellationToken)
        => TryRecordAsync(record, D365AttendanceSource.CheckIn, cancellationToken);

    /// <summary>提交固定來源的出席週列；來源僅在首次建立時落欄，既有週列不會被錯誤改標。</summary>
    public Task<bool> TryRecordAsync(AttendanceRecord record, D365AttendanceSource source,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (manager is null || deployment is null || deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId == Guid.Empty || record.Scope.OrganizationId != deployment.OrganizationId ||
            !Enum.IsDefined(source))
            throw new InvalidOperationException("出席寫入器未設定為固定 GoodShepherd2 測試組織。");

        try
        {
            var written = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => Commit(service, record, source, cancellationToken), cancellationToken);
            return Task.FromResult(written);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AttendanceWriteOutcomeUnknownException unknown)
        {
            var writeFailure = unknown.InnerException ?? unknown;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => Read(service, record.Scope, record.ContactId, record.LocalSunday, cancellationToken),
                    cancellationToken);
                if (recovered is not null && recovered.Id == WeeklyRowId(record.Scope, record.ContactId, record.LocalSunday) &&
                    HasMeeting(recovered, record.Meeting))
                    return Task.FromResult(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                if (source == D365AttendanceSource.Proxy)
                    throw new AttendanceWriteReconciliationRequiredException(writeFailure);

                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(writeFailure).Throw();
            }

            if (source == D365AttendanceSource.Proxy)
                throw new AttendanceWriteReconciliationRequiredException(writeFailure);

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw new InvalidOperationException("出席原週列尚待對帳。");
        }
    }

    /// <summary>先重驗原候選，再執行單筆 SDK 寫入並在同一租約確認正式 ID 與場次欄位。</summary>
    internal bool Commit(IOrganizationService service, AttendanceRecord record, CancellationToken ct) =>
        Commit(service, record, D365AttendanceSource.CheckIn, ct);

    /// <summary>在已驗組織租約內以原週鍵提交，來源值只用於週列首建。</summary>
    internal bool Commit(IOrganizationService service, AttendanceRecord record, D365AttendanceSource source,
        CancellationToken ct)
    {
        var plan = Plan(service, record, source, ct);
        if (plan.Existing is not null)
            return false;
        var request = plan.Candidate ?? throw InvalidRow();
        OrganizationResponse response;
        try
        {
            response = service.Execute(request);
        }
        catch (Exception error)
        {
            throw new AttendanceWriteOutcomeUnknownException(error);
        }
        ct.ThrowIfCancellationRequested();
        if (request is CreateRequest && response is not CreateResponse ||
            request is UpdateRequest && response is not UpdateResponse)
            throw new AttendanceWriteOutcomeUnknownException(InvalidRow());

        D365AttendanceWeeklyRow? confirmed;
        try
        {
            confirmed = Read(service, record.Scope, record.ContactId, record.LocalSunday, ct);
        }
        catch (Exception error)
        {
            throw new AttendanceWriteOutcomeUnknownException(error);
        }
        if (confirmed is null || confirmed.Id != plan.RowId || !HasMeeting(confirmed, record.Meeting) ||
            MeetingTime(confirmed, record.Meeting) != record.RecordedAtUtc)
            throw new AttendanceWriteOutcomeUnknownException(
                new InvalidOperationException("出席提交結果無法由原週列讀回確認。"));
        return true;
    }

    /// <summary>讀取已授權會友的唯一合法週列。真正零列回空，任何歧義或錯誤保持拒絕。</summary>
    /// <param name="service">借入同組織已由 WhoAmI 證明的 SDK，呼叫端須持有唯一租約。</param>
    /// <param name="scope">上一層已核對的固定組織與教會，須在當次借用期間有效。</param>
    /// <param name="contactId">已授權的正式目標 Contact。</param>
    /// <param name="localSunday">伺服器計算的台北星期日午夜，Kind 必須為 Unspecified。</param>
    /// <param name="ct">沿用已驗操作的取消訊號，同步資料服務需先返回。</param>
    internal D365AttendanceWeeklyRow? Read(IOrganizationService service, AttendanceScope scope, Guid contactId,
        DateTime localSunday, CancellationToken ct) =>
        ReadContext(service, scope, contactId, localSunday, ct).Row;

    /// <summary>已出席交回原投影，非出席建候選。此方法不執行 Create、Update 或任何提交權限。</summary>
    /// <param name="service">本次已核對組織的同一個租約。正式寫入 owner 必須在使用候選前重新驗證。</param>
    /// <param name="record">由伺服器已授權的目標、聚會、週鍵及時間。聚會事件 ID 不作週列鍵。</param>
    /// <param name="source">僅首次建立才使用的受控來源。已存在的來源不得覆寫。</param>
    /// <param name="ct">原作業的取消。已開始的同步讀取返回後仍需再驗取消。</param>
    internal D365AttendanceWeeklyPlan Plan(IOrganizationService service, AttendanceRecord record, D365AttendanceSource source,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        var fields = record.Meeting switch
        {
            AttendanceMeeting.Sunday => Sunday,
            AttendanceMeeting.SmallGroup => SmallGroup,
            AttendanceMeeting.PrayerMeeting => PrayerMeeting,
            _ => throw new ArgumentOutOfRangeException(nameof(record))
        };
        if (record.Id == Guid.Empty || record.Id != EventId(record) || !Enum.IsDefined(source) ||
            record.RecordedAtUtc == default || record.RecordedAtUtc.Offset != TimeSpan.Zero ||
            (record.Meeting == AttendanceMeeting.SmallGroup ? record.GroupId is null || record.GroupId == Guid.Empty
                : record.GroupId.HasValue))
            throw new ArgumentException("出席候選的來源、時間或小組無效。", nameof(record));

        var (row, currentGroup, date, week, newId, newKey) = ReadContext(service, record.Scope, record.ContactId,
            record.LocalSunday, ct);
        if (record.GroupId is { } group &&
            (currentGroup is not { LogicalName: "list" } || currentGroup.Id != group ||
             row is not null && row.GroupId != group))
            throw InvalidRow();

        if (row is not null)
        {
            var original = record.Meeting switch
            {
                AttendanceMeeting.Sunday => row.Sunday,
                AttendanceMeeting.SmallGroup => row.SmallGroup,
                _ => row.PrayerMeeting
            };
            if (original.Count > 0)
                return new D365AttendanceWeeklyPlan(row.Id, original, null);

            var patch = new Entity(Table, row.Id)
            {
                RowVersion = row.RowVersion,
                [fields.Count] = 1,
                [fields.Time] = record.RecordedAtUtc.UtcDateTime
            };
            return new D365AttendanceWeeklyPlan(row.Id, null, new UpdateRequest
            {
                Target = patch,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        var capturedGroup = RequireOwnedGroup(service, currentGroup, record.Scope.ChurchId, ct);
        var target = new Entity(Table, newId)
        {
            [ContactField] = new EntityReference("contact", record.ContactId),
            [DateField] = date,
            [WeekField] = week,
            [KeyField] = newKey,
            [SourceField] = new OptionSetValue((int)source),
            [fields.Count] = 1,
            [fields.Time] = record.RecordedAtUtc.UtcDateTime
        };
        if (capturedGroup is { } groupId)
            target[GroupField] = new EntityReference("list", groupId);
        return new D365AttendanceWeeklyPlan(newId, null, new CreateRequest { Target = target });
    }

    /// <summary>先驗固定產品教會及目標，再一次查有界聯集以偵測新舊週列同時存在。</summary>
    private (D365AttendanceWeeklyRow? Row, EntityReference? CurrentGroup, DateTime Date, string Week, Guid Id, string Key)
        ReadContext(IOrganizationService service, AttendanceScope scope, Guid contactId, DateTime localSunday, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ct.ThrowIfCancellationRequested();
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty || contactId == Guid.Empty)
            throw new ArgumentException("出席週列必須指定正式組織、教會與會友。", nameof(scope));
        if (localSunday.Kind != DateTimeKind.Unspecified || localSunday.TimeOfDay != TimeSpan.Zero ||
            localSunday.DayOfWeek != DayOfWeek.Sunday)
            throw new ArgumentException("出席週列必須使用台北星期日午夜。", nameof(localSunday));

        var date = clock.ToUtc(new LocalDateTimeOfChurch(localSunday, Taipei));
        var end = clock.ToUtc(new LocalDateTimeOfChurch(localSunday.AddDays(1), Taipei));
        var week = localSunday.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var id = DeterministicGuid.Create("Gs2.CheckIn.WeeklyAttendance.v1", scope.OrganizationId, scope.ChurchId, contactId, week);
        var key = "gs2wk1-" + id.ToString("N");

        var contact = service.Retrieve("contact", contactId, new ColumnSet("statecode", "parentcustomerid", "new_cell_list_contact"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var church } ||
            church != scope.ChurchId)
            throw InvalidRow();

        var account = service.Retrieve("account", church, new ColumnSet("new_product", "statecode", "new_istenant", "new_istesttenant"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != church ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes })
            throw InvalidRow();

        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet(ContactField, GroupField, DateField, WeekField, KeyField, SourceField, "statecode",
                "versionnumber", Sunday.Count, Sunday.Time, SmallGroup.Count, SmallGroup.Time, PrayerMeeting.Count, PrayerMeeting.Time)
        };
        query.Criteria.AddCondition(ContactField, ConditionOperator.Equal, contactId);
        var matchingWeek = query.Criteria.AddFilter(LogicalOperator.Or);
        matchingWeek.AddCondition(WeekField, ConditionOperator.Equal, week);
        matchingWeek.AddCondition(KeyField, ConditionOperator.Equal, key);
        var matchingDay = matchingWeek.AddFilter(LogicalOperator.And);
        matchingDay.AddCondition(DateField, ConditionOperator.GreaterEqual, date);
        matchingDay.AddCondition(DateField, ConditionOperator.LessThan, end);

        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidRow();

        var contactGroup = contact.GetAttributeValue<EntityReference>("new_cell_list_contact");
        if (rows.Entities.Count == 0)
            return (null, contactGroup, date, week, id, key);

        var row = rows.Entities[0];
        if (row is not { LogicalName: Table, Id: var originalId } || originalId == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>(ContactField) is not { LogicalName: "contact", Id: var owner } ||
            owner != contactId ||
            row.RowVersion is not { Length: > 0 and <= 19 } version ||
            !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedVersion) || parsedVersion <= 0 ||
            row.GetAttributeValue<DateTime?>(DateField) is not { } originalDate ||
            originalDate.Kind == DateTimeKind.Local || originalDate < date || originalDate >= end)
            throw InvalidRow();

        var storedWeek = row.GetAttributeValue<string>(WeekField);
        var storedKey = row.GetAttributeValue<string>(KeyField);
        if (!string.IsNullOrEmpty(storedWeek) && storedWeek != week ||
            !string.IsNullOrEmpty(storedKey) && storedKey != $"legacy:{originalId:N}" &&
            (storedKey != key || originalId != id || storedWeek != week) ||
            row.GetAttributeValue<OptionSetValue>(SourceField) is { Value: var source } &&
            !Enum.IsDefined((D365AttendanceSource)source))
            throw InvalidRow();

        var storedGroup = RequireOwnedGroup(service, row.GetAttributeValue<EntityReference>(GroupField), church, ct);
        var sunday = ReadMeeting(row, Sunday);
        var smallGroup = ReadMeeting(row, SmallGroup);
        var prayerMeeting = ReadMeeting(row, PrayerMeeting);
        if (smallGroup.Count > 0 && storedGroup is null)
            throw InvalidRow();

        return (new D365AttendanceWeeklyRow(originalId, version, storedWeek, storedKey, storedGroup,
            sunday, smallGroup, prayerMeeting), contactGroup, date, week, id, key);
    }

    /// <summary>只接受由正式小組名單和牧養節點證明的本教會歸屬。已存舊列沿用自己的原 Lookup。</summary>
    private static Guid? RequireOwnedGroup(IOrganizationService service, EntityReference? reference, Guid church,
        CancellationToken ct) =>
        reference is null ? null : D365PastoralGroupAuthority.ReadGroup(service, reference, church, ct) ?? throw InvalidRow();

    /// <summary>1.5 匯入可只有旗標，時間存在而旗標為零則拒絕作為候選，避免覆寫原時點。</summary>
    private static D365AttendanceWeeklyMeeting ReadMeeting(Entity row, MeetingFields fields)
    {
        var count = row.GetAttributeValue<int?>(fields.Count) ?? 0;
        var date = row.GetAttributeValue<DateTime?>(fields.Time);
        if (count < 0 || date is { } time && (time == default || time.Kind == DateTimeKind.Local || count == 0))
            throw InvalidRow();

        return new D365AttendanceWeeklyMeeting(count,
            date is { } stored ? new DateTimeOffset(DateTime.SpecifyKind(stored, DateTimeKind.Utc)) : null);
    }

    /// <summary>原週列正式 ID 與業務事件 ID 分開計算，三聚會共用週列但不可互換事件。</summary>
    private static Guid EventId(AttendanceRecord record) => DeterministicGuid.Create("Gs2.CheckIn.Record.v1",
        record.Scope.OrganizationId, record.Scope.ChurchId, record.ContactId, (int)record.Meeting,
        record.LocalSunday);

    /// <summary>依同一週鍵規則重建新週列 ID，未知提交對帳不使用輸入端傳來的列主鍵。</summary>
    private static Guid WeeklyRowId(AttendanceScope scope, Guid contactId, DateTime localSunday) =>
        DeterministicGuid.Create("Gs2.CheckIn.WeeklyAttendance.v1", scope.OrganizationId, scope.ChurchId,
            contactId, localSunday.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    /// <summary>只有正式週列已記錄指定場次才確認原意圖，其他場次的出席不能代替。</summary>
    private static bool HasMeeting(D365AttendanceWeeklyRow row, AttendanceMeeting meeting) => meeting switch
    {
        AttendanceMeeting.Sunday => row.Sunday.Count > 0,
        AttendanceMeeting.SmallGroup => row.SmallGroup.Count > 0,
        AttendanceMeeting.PrayerMeeting => row.PrayerMeeting.Count > 0,
        _ => false
    };

    /// <summary>回讀指定場次原 UTC 時間，不接納伺服器本地時間或另一聚會欄位。</summary>
    private static DateTimeOffset? MeetingTime(D365AttendanceWeeklyRow row, AttendanceMeeting meeting) => meeting switch
    {
        AttendanceMeeting.Sunday => row.Sunday.RecordedAtUtc,
        AttendanceMeeting.SmallGroup => row.SmallGroup.RecordedAtUtc,
        AttendanceMeeting.PrayerMeeting => row.PrayerMeeting.RecordedAtUtc,
        _ => null
    };

    /// <summary>以固定原因拒絕整筆，診斷不得包含正式識別、教會、原資料欄位值或使用者內容。</summary>
    private static InvalidOperationException InvalidRow() => new("出席週列的身分、日期、版本或來源不一致。");

    /// <summary>寫入邊界已呼叫 SDK 後的未明結果標記，供外層丟棄租約並改用新租約讀回。</summary>
    private sealed class AttendanceWriteOutcomeUnknownException(Exception innerException)
        : Exception("出席原週列尚待對帳。", innerException);

    /// <summary>每場聚會由固定欄位表示，不能以請求文字或其他場次的旗標動態決定。</summary>
    private readonly record struct MeetingFields(string Count, string Time);
}
