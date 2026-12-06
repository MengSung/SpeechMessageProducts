/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 週報正式原列的唯讀定位，供未來權威 writer 在建立前查舊列、
送交結果未知時重查原案。僅投影資料庫身分與可核對的新鍵時間。
主要功能與流程：先核對固定部署組織、已授權教會與臺北週鍵。向權威來源取得該歷史週唯一
List 與牧養節點的對照，再借用已驗 WhoAmI 的短期 SDK 租約。以正式新鍵與原 List 日期聯集找候選，
逐列重驗主鍵、來源欄與原時間，零列保持未知，重複、錯範圍及矛盾欄位拒絕。
使用邊界與維護：歷史來源必須證明原週歸屬，現行 List 或會友指派不能替代。呼叫端先驗角色。
SDK 由租約擁有者等待同步操作返回後歸還或淘汰，本檔只回傳分離的純值。資料和取消限制於當次
呼叫，沒有寫入、跨請求快取、背景工作、週報原文或憑證。原列存在僅證明身分，後續仍須驗內容、
出席關聯與整批交易。離線測試以 SDK 替身重現跨域及故障，正式歷史來源與實機驗收仍獨立。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>單次原列查回的分離純值，只證明正式識別和欄位一致性。</summary>
/// <param name="Id">D365 回報原列的正式資料庫 ID。</param>
/// <param name="Period">經確認的組織、教會及臺北週鍵。</param>
/// <param name="NodeId">該歷史週的正式牧養節點。</param>
/// <param name="ListId">原週報 Lookup 指向的正式 List。</param>
/// <param name="IsLegacy">原列使用已發布的 legacy 鍵，需另核對是否實際提交。</param>
/// <param name="SubmittedAtUtc">新鍵列可核對的提交時間，舊列保持未知。</param>
internal sealed record D365WeeklyReportIdentity(Guid Id, WeeklyPeriod Period, Guid NodeId, Guid ListId,
    bool IsLegacy, DateTimeOffset? SubmittedAtUtc)
{
    /// <summary>一般診斷只顯示型別，避免展開教會、原案與時間。</summary>
    public override string ToString() => nameof(D365WeeklyReportIdentity);
}

/// <summary>依已驗歷史對照在固定部署內定位原案，並將未具權威的歷史或未知結果留給原作業處理。</summary>
/// <param name="manager">由主機持有的固定產品租約管理器，僅借用一次且必須歸還。</param>
/// <param name="deployment">主機配置的正式組織 ID，呼叫者不能置換。</param>
/// <param name="clock">主機持有的教會時鐘，用於臺北半開日界及提交週鍵比對。</param>
/// <param name="mappings">只接受依同組織、教會與歷史週查證的權威來源，每次返回分離對照。</param>
internal sealed class D365WeeklyReportIdentityReader(IDataverseConnectionManager manager, WeeklyDeployment deployment,
    IChurchClock clock, IWeeklyAttendanceListMappingSource mappings)
{
    private const string Table = "new_group_present_weekly_report";
    private const string ListField = "new_list_group_present_weekly_report";
    private const string DateField = "new_sunday_date";
    private const string WeekField = "new_weekkey";
    private const string KeyField = "new_dedupekey";
    private const string SubmittedField = "new_submittedon";
    private const string Taipei = "Asia/Taipei";
    private const int Yes = 100000001;

    /// <summary>
    /// 已授權呼叫者傳入伺服器週鍵及小組正式節點。真零列回空，舊列回原正式 ID 供辨識衝突；
    /// SDK 回傳的資料與歷史來源有任何不一致就停止。
    /// </summary>
    /// <param name="period">當次已核權教會與臺北星期日午夜。</param>
    /// <param name="nodeId">正式牧養小組節點，與 List 的識別種類不同。</param>
    /// <param name="ct">原呼叫期限。同步 SDK 返回並排空租約後才傳遞取消。</param>
    internal async ValueTask<D365WeeklyReportIdentity?> FindAsync(WeeklyPeriod period, Guid nodeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sunday = period.LocalSunday;
        if (deployment.Organization == Guid.Empty || period.Scope.OrganizationId != deployment.Organization ||
            period.Scope.ChurchId == Guid.Empty || nodeId == Guid.Empty || sunday.Kind != DateTimeKind.Unspecified ||
            sunday.DayOfWeek != DayOfWeek.Sunday || sunday.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("週報定位需要已驗組織、教會、節點與臺北星期日午夜。", nameof(period));

        var dayStart = clock.ToUtc(new LocalDateTimeOfChurch(sunday, Taipei));
        var dayEnd = clock.ToUtc(new LocalDateTimeOfChurch(sunday.AddDays(1), Taipei));
        var history = await mappings.ReadAsync(period, nodeId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (history is null || history.Period != period || history.Period.LocalSunday.Kind != DateTimeKind.Unspecified ||
            history.SelectedNodeId != nodeId || history.Rows is not { Count: 1 } ||
            history.Rows[0] is not { } mapping || mapping.Period != period ||
            mapping.Period.LocalSunday.Kind != DateTimeKind.Unspecified || mapping.NodeId != nodeId || mapping.ListId == Guid.Empty)
            throw InvalidIdentity();

        var key = $"{period.Scope.ChurchId:N}_{nodeId:N}_{period.WeekKey}";
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.Organization,
            service => Read(service, mapping, key, dayStart, dayEnd, ct), ct);
    }

    /// <summary>
    /// 送交結果未知後，只在新租約按原業務鍵查回。僅精確命中新鍵及預定原 ID 回可核身分，
    /// 零列保持未知。後續仍須獨立重驗同一原案的內容與出席關聯，不能據此宣稱交易完成。
    /// </summary>
    /// <param name="period">送交時的原正式教會和週鍵。</param>
    /// <param name="nodeId">送交時的正式節點 ID。</param>
    /// <param name="attemptId">首次送交前已固定的正式原案候選 ID。</param>
    /// <param name="recoveryToken">呼叫端給本次回讀的有界期限，持有不明狀態的原租約須已釋放或淘汰。</param>
    internal async ValueTask<D365WeeklyReportIdentity?> FindAttemptAsync(WeeklyPeriod period, Guid nodeId,
        Guid attemptId, CancellationToken recoveryToken)
    {
        recoveryToken.ThrowIfCancellationRequested();
        if (attemptId == Guid.Empty) throw new ArgumentException("回讀必須提供首次送交的原案識別。", nameof(attemptId));
        var identity = await FindAsync(period, nodeId, recoveryToken).ConfigureAwait(false);
        if (identity is not null && (identity.IsLegacy || identity.Id != attemptId))
            throw InvalidIdentity();
        return identity;
    }

    /// <summary>在同一短期租約重驗教會並用精確的新鍵與舊週聯集定位，禁止單用週鍵掃全組織。</summary>
    private D365WeeklyReportIdentity? Read(IOrganizationService service, WeeklyAttendanceListMapping mapping, string key,
        DateTime dayStart, DateTime dayEnd, CancellationToken ct)
    {
        var period = mapping.Period;
        var church = period.Scope.ChurchId;
        var account = service.Retrieve("account", church, new ColumnSet("new_product", "statecode", "new_istenant", "new_istesttenant"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != church ||
            account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes })
            throw InvalidIdentity();

        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet(ListField, DateField, WeekField, KeyField, SubmittedField, "statecode"),
            Criteria = new FilterExpression(LogicalOperator.Or)
        };
        query.Criteria.AddCondition(KeyField, ConditionOperator.Equal, key);
        var originalListWeek = query.Criteria.AddFilter(LogicalOperator.And);
        originalListWeek.AddCondition(ListField, ConditionOperator.Equal, mapping.ListId);
        var weekOrDay = originalListWeek.AddFilter(LogicalOperator.Or);
        weekOrDay.AddCondition(WeekField, ConditionOperator.Equal, period.WeekKey);
        var day = weekOrDay.AddFilter(LogicalOperator.And);
        day.AddCondition(DateField, ConditionOperator.GreaterEqual, dayStart);
        day.AddCondition(DateField, ConditionOperator.LessThan, dayEnd);

        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidIdentity();
        return rows.Entities.Count == 0 ? null : Project(rows.Entities[0], mapping, key, dayStart, dayEnd);
    }

    /// <summary>按歷史 List、台北週與正式鍵逐列驗證，舊列識別絕不推定已回報。</summary>
    private D365WeeklyReportIdentity Project(Entity row, WeeklyAttendanceListMapping mapping, string key,
        DateTime dayStart, DateTime dayEnd)
    {
        var period = mapping.Period;
        if (row is not { LogicalName: Table } || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>(ListField) is not { LogicalName: "list", Id: var listId } ||
            listId != mapping.ListId || row.GetAttributeValue<DateTime?>(DateField) is not { } date ||
            date.Kind == DateTimeKind.Local || date < dayStart || date >= dayEnd)
            throw InvalidIdentity();

        var week = row.GetAttributeValue<string>(WeekField);
        var storedKey = row.GetAttributeValue<string>(KeyField);
        if (storedKey == $"legacy:{row.Id:N}" && (string.IsNullOrEmpty(week) || week == period.WeekKey))
            return new D365WeeklyReportIdentity(row.Id, period, mapping.NodeId, listId, true, null);

        if (storedKey != key || week != period.WeekKey ||
            row.GetAttributeValue<DateTime?>(SubmittedField) is not { } submitted || submitted == default ||
            submitted.Kind == DateTimeKind.Local)
            throw InvalidIdentity();

        var submittedAtUtc = new DateTimeOffset(DateTime.SpecifyKind(submitted, DateTimeKind.Utc));
        if (WeeklyPeriod.At(period.Scope, clock, submittedAtUtc) != period)
            throw InvalidIdentity();
        return new D365WeeklyReportIdentity(row.Id, period, mapping.NodeId, listId, false, submittedAtUtc);
    }

    /// <summary>固定診斷不展開他教會資料、原案識別或週報內文。</summary>
    private static InvalidOperationException InvalidIdentity() => new("週報原列與已驗歷史範圍、原鍵或原案識別不一致。");
}
