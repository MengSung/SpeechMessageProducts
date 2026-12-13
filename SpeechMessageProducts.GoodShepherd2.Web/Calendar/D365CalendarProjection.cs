/*
檔案整體說明
目的與定位：G3-1 把經同交易證明的事件與封鎖日寫進 D365，核對主鍵、替代鍵和原生 RowVersion 防重及控制併行。
主要功能與流程：核對來源、範圍及候選欄位，查至多二列，辨別舊版、原事件重送或內容衝突。新增用正式唯一鍵，
更新用 IfRowVersionMatches。由各來源權威把提交時撤權與來源版次條件放進同一 ExecuteTransactionRequest。
寫入後依原鍵讀回完整內容。只有正式交易故障指向投影請求時才分類重複鍵或 CAS 衝突；來源拒絕或傳輸未知保留原例外。
使用邊界與維護：本檔的來源介面只供組合根注入。它必須驗產品、同教會、Contact、原案及當前授權，準備不能改寫
業務內容的交易條件；只在提交前查資料或空條件不算授權。缺已發布結構時不接觸資料列。
資源與驗證：同步請求只借當次 SDK；租約由呼叫端處置。候選與中繼資料不跨工作保留，本檔無連線及背景工作。
*/
using System.Globalization;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>固定來源 owner 依權威原案準備同交易保護。只可回傳能令撤權或版本漂移時整筆回滾的條件。</summary>
internal interface ICalendarProjectionCommitFence
{
    /// <summary>查同一正式來源與受眾，傳回本次 SDK 交易可執行的原子條件，無權回空。</summary>
    IReadOnlyList<OrganizationRequest>? PrepareEvent(IOrganizationService sdk, CalendarEventChange change, CancellationToken ct);

    /// <summary>查同一個人及核准請假明細或本人授權，傳回原子條件，無權回空。</summary>
    IReadOnlyList<OrganizationRequest>? PrepareBlockedDate(IOrganizationService sdk, BlockedDateChange change, CancellationToken ct);
}

/// <summary>在單次已核對組織及 schema 的租約內維護 Calendar 兩種 D365 投影。</summary>
internal static class D365CalendarProjection
{
    private const string Tenant = "new_tenantid";
    private const string Contact = "new_contactid";
    private const string SourceKind = "new_sourcekind";
    private const string SourceId = "new_sourceid";
    private const string Version = "new_sourceversion";
    private const string State = "statecode";
    private const string BlockKey = "new_blockeddatekey";
    private const string EventKey = "new_eventkey";
    private const string EventTable = "new_calendarevent";
    private const string BlockTable = "new_blockeddate";
    private const int Active = 0;
    private const int Inactive = 1;
    private const int VersionMismatch = unchecked((int)0x80060882);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicatePrimaryId = unchecked((int)0x80040237);

    /// <summary>沿用組織租約的排空及回收規則。SDK 已確認提交並完成同鍵讀回後，原 caller 晚到取消仍回確定結果。</summary>
    internal static CalendarWriteReceipt ExecuteInLease(IDataverseConnectionManager manager,
        Func<IOrganizationService, CalendarWriteReceipt> apply, CancellationToken ct)
    {
        CalendarWriteReceipt? confirmed = null;
        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute(manager, D365CalendarAuthority.GoodsShepherd20Organization, sdk =>
            {
                var receipt = apply(sdk);
                if (receipt.Outcome == CalendarWriteOutcome.Applied)
                    confirmed = receipt;
                return receipt;
            }, ct);
        }
        catch (OperationCanceledException cancellation) when (
            cancellation.CancellationToken == ct && ct.IsCancellationRequested && confirmed.HasValue)
        {
            return confirmed.GetValueOrDefault();
        }
    }

    /// <summary>使用 CR-B-007 既有事件鍵與固定 D／D19 欄位。本人 Lookup 僅在 Self 受眾使用，角色及小組由來源驗證。</summary>
    internal static CalendarWriteReceipt ApplyEvent(IOrganizationService sdk, CalendarEventChange change,
        (DateTimeOffset Start, DateTimeOffset End) interval, IReadOnlyList<OrganizationRequest>? fence, CancellationToken ct)
    {
        if (fence is not { Count: > 0 })
            return new(CalendarWriteOutcome.Forbidden);

        var candidate = SourceRow(EventTable, change.GetEventId(), change.Scope, change.Source, change.SourceVersion);
        candidate[EventKey] = change.GetEventKey();
        candidate["new_name"] = change.Name;
        candidate["new_eventtype"] = new OptionSetValue((int)change.Type);
        candidate["new_audience"] = new OptionSetValue((int)change.Audience);
        candidate[Contact] = change.Audience == CalendarAudience.Self ? new EntityReference("contact", change.Scope.ContactId) : null;
        candidate["new_audiencelistid"] = change.GroupId is { } group ? new EntityReference("list", group) : null;
        candidate["new_ismandatory"] = new OptionSetValue(change.Type == CalendarEventType.CancellationNotice ? 100000001 : 100000000);
        candidate["new_eventstatus"] = new OptionSetValue((int)change.Status);
        candidate["new_starton"] = interval.Start.UtcDateTime;
        candidate["new_endon"] = interval.End.UtcDateTime;

        return Apply(sdk, candidate, change.Scope.ChurchId, change.SourceVersion, change.ExpectedRowVersion,
            fence, EventKey, ct);
    }

    /// <summary>停用保留原主鍵與業務版次，日期在 SDK 輸入保留年月日，不轉教會午夜瞬間。</summary>
    internal static CalendarWriteReceipt ApplyBlockedDate(IOrganizationService sdk, BlockedDateChange change,
        IReadOnlyList<OrganizationRequest>? fence, CancellationToken ct)
    {
        if (fence is not { Count: > 0 })
            return new(CalendarWriteOutcome.Forbidden);

        var candidate = SourceRow(BlockTable, change.GetBlockedDateId(), change.Scope, change.Source, change.SourceVersion);
        // CR-A-012 沿原組織、教會、同工及來源產生的固定主鍵，改期、撤除與重送均不換鍵。
        candidate[BlockKey] = candidate.Id.ToString("D");
        candidate["new_name"] = "服事日期限制";
        candidate[Contact] = new EntityReference("contact", change.Scope.ContactId);
        candidate["new_startdate"] = change.StartsOn.ToDateTime();
        candidate["new_enddate"] = change.EndsOn.ToDateTime();
        candidate[State] = new OptionSetValue(change.Active ? Active : Inactive);
        candidate["statuscode"] = new OptionSetValue(change.Active ? 1 : 2);
        return Apply(sdk, candidate, change.Scope.ChurchId, change.SourceVersion, change.ExpectedRowVersion,
            fence, BlockKey, ct);
    }

    /// <summary>以原鍵決定 Create 或版本條件 Update。權威條件及投影共用同一 Dataverse 原子交易。</summary>
    private static CalendarWriteReceipt Apply(IOrganizationService sdk, Entity candidate, Guid church,
        long sourceVersion, long? expectedRowVersion, IReadOnlyList<OrganizationRequest> fence, string alternateField,
        CancellationToken ct)
    {
        var prior = Read(sdk, candidate, church, alternateField, ct);
        if (prior is not null)
        {
            if (!Same(prior, candidate, Tenant, SourceKind, SourceId) ||
                !Same(prior, candidate, Contact))
                return new(CalendarWriteOutcome.Forbidden);
            if (prior.Id != candidate.Id || !Same(prior, candidate, alternateField))
                return new(CalendarWriteOutcome.PayloadConflict);
            long priorSource = ReadSourceVersion(prior);
            long priorVersion = ReadRowVersion(prior);
            if (sourceVersion < priorSource)
                return new(CalendarWriteOutcome.StaleSource);
            if (sourceVersion == priorSource)
                return Same(prior, candidate, candidate.Attributes.Keys)
                    ? new(CalendarWriteOutcome.AlreadyApplied, prior.Id, priorVersion)
                    : new(CalendarWriteOutcome.PayloadConflict);
            if (expectedRowVersion.HasValue && expectedRowVersion != priorVersion)
                return new(CalendarWriteOutcome.VersionConflict);
            candidate.RowVersion = priorVersion.ToString(CultureInfo.InvariantCulture);
        }
        else if (expectedRowVersion.HasValue)
        {
            return new(CalendarWriteOutcome.VersionConflict);
        }

        if (fence.Count > 16)
            throw new InvalidOperationException("日曆來源交易條件超過單次上限。");
        var requests = new OrganizationRequestCollection();
        foreach (OrganizationRequest condition in fence)
        {
            if (condition is null || requests.Count >= 16)
                throw new InvalidOperationException("日曆來源交易條件無效。");
            requests.Add(condition);
        }
        if (requests.Count == 0)
            return new(CalendarWriteOutcome.Forbidden);
        requests.Add(prior is null
            ? new CreateRequest { Target = candidate }
            : new UpdateRequest { Target = candidate, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });

        ct.ThrowIfCancellationRequested();
        try
        {
            if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests }) is not ExecuteTransactionResponse)
                throw new InvalidOperationException("日曆投影交易沒有正式回執，請以原鍵對帳。");
        }
        catch (FaultException<OrganizationServiceFault> fault) when (IsProjectionConflict(fault.Detail, requests.Count - 1))
        {
            // SDK 明確指出競爭落在投影，且該筆原子交易已回滾。留給原呼叫先重驗權威，再沿原鍵續作。
            return new(CalendarWriteOutcome.VersionConflict);
        }

        // SDK 已確認交易。相同租約只做原鍵讀回，外層若收到取消仍不重新提交投影。
        var confirmed = Read(sdk, candidate, church, alternateField, CancellationToken.None);
        if (confirmed is null || confirmed.Id != candidate.Id || !Same(confirmed, candidate, candidate.Attributes.Keys))
            throw new InvalidOperationException("日曆投影提交後讀回不符，請以原鍵對帳。");
        return new(CalendarWriteOutcome.Applied, confirmed.Id, ReadRowVersion(confirmed));
    }

    /// <summary>事件與封鎖日同時查替代鍵與伺服器產生的主鍵，停用墓碑同樣可被讀回。</summary>
    private static Entity? Read(IOrganizationService sdk, Entity candidate, Guid church, string alternateField, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string idField = candidate.LogicalName + "id";
        var columns = candidate.Attributes.Keys.Append(State).Append("versionnumber").Distinct(StringComparer.Ordinal).ToArray();
        var query = new QueryExpression(candidate.LogicalName) { TopCount = 2, ColumnSet = new ColumnSet(columns) };
        query.Criteria.AddCondition(Tenant, ConditionOperator.Equal, church);
        var keys = new FilterExpression(LogicalOperator.Or);
        keys.AddCondition(idField, ConditionOperator.Equal, candidate.Id);
        keys.AddCondition(alternateField, ConditionOperator.Equal, candidate[alternateField]);
        query.Criteria.AddFilter(keys);
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("日曆投影原鍵不唯一。");
        if (result.Entities.Count == 0)
            return null;
        var row = result.Entities[0];
        if (row.LogicalName != candidate.LogicalName || row.Id == Guid.Empty ||
            !Same(row, candidate, Tenant) ||
            row.GetAttributeValue<OptionSetValue>(State) is not { Value: Active or Inactive } ||
            candidate.LogicalName == EventTable && row.GetAttributeValue<OptionSetValue>(State).Value != Active)
            throw new InvalidOperationException("日曆投影讀回的教會或資料狀態不符。");
        return row;
    }

    /// <summary>建立不含 SDK 連線、目前操作者或請假原因的作業區域候選。</summary>
    private static Entity SourceRow(string logicalName, Guid id, CalendarScope scope, CalendarSource source, long version) => new(logicalName, id)
    {
        [Tenant] = new EntityReference("account", scope.ChurchId),
        [SourceKind] = new OptionSetValue(100000000 + (int)source.Kind - 1),
        [SourceId] = source.Id.ToString("D"),
        [Version] = version.ToString("D19", CultureInfo.InvariantCulture)
    };

    /// <summary>比較完全正規化的屬性；Lookup 比正式實體與主鍵，忽略 SDK 顯示名。</summary>
    private static bool Same(Entity actual, Entity expected, params string[] fields) =>
        Same(actual, expected, (IEnumerable<string>)fields);

    /// <summary>比較候選完整欄位，日期依先前已驗 DateOnly／UserLocal metadata 使用 SDK 的標準時間值。</summary>
    private static bool Same(Entity actual, Entity expected, IEnumerable<string> fields) => fields.All(field =>
    {
        actual.Attributes.TryGetValue(field, out var saved);
        expected.Attributes.TryGetValue(field, out var incoming);
        return saved is EntityReference link && incoming is EntityReference expectedLink
            ? link.LogicalName == expectedLink.LogicalName && link.Id == expectedLink.Id
            : Equals(saved, incoming);
    });

    /// <summary>只接受正的固定十九位來源版次，禁止回填或從原生資料列版本推定業務版本。</summary>
    private static long ReadSourceVersion(Entity row)
    {
        var value = row.GetAttributeValue<string>(Version);
        return value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long version) &&
            version > 0 && value == version.ToString("D19", CultureInfo.InvariantCulture) ? version :
            throw new InvalidOperationException("日曆投影讀回缺有效業務版本。");
    }

    /// <summary>只接受可歸因於投影請求的明確拒絕。來源的撤權或未知故障須保留原始例外。</summary>
    private static bool IsProjectionConflict(OrganizationServiceFault? fault, int projectionIndex) =>
        fault is ExecuteTransactionFault transaction && transaction.FaultedRequestIndex == projectionIndex &&
        transaction.ErrorCode is VersionMismatch or DuplicateKey or DuplicatePrimaryId;

    /// <summary>讀原生 RowVersion；舊版 SDK 查詢若只傳回 versionnumber 則沿同一原生版本續作，兩者歧異須拒絕。</summary>
    private static long ReadRowVersion(Entity row)
    {
        long nativeVersion = row.GetAttributeValue<long>("versionnumber");
        if (row.RowVersion is null && nativeVersion > 0)
            return nativeVersion;
        if (long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long value) &&
            value > 0 && (!row.Contains("versionnumber") || value == nativeVersion))
            return value;
        throw new InvalidOperationException("日曆投影讀回缺有效列版本或版本不一致。");
    }
}
