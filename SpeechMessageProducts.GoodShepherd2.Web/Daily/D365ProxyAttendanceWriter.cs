/*
檔案整體說明
目的與定位：G2-1 小組代登的測試組織資料端，將核心的伺服器事件鍵交給既有週列規劃器。
主要流程：先驗組織、台北週窗及 Published 稽核契約，依當次 F6 與部署 Channel 重讀十筆可撤權資料。
同一交易依序提交權威列版本條件、週列建立或條件更新、唯一稽核建立。重送查原週列及稽核，不覆蓋既有出席。
另提供不可由 Host 解析的內部 LiveGS2 自有資料列接縫，只提交正式週列與稽核，不接受或製造授權 fence。
使用邊界與維護：每次操作只借固定組織的同步 SDK 租約，候選與主體只在當次呼叫中使用。
呼叫端負責取消，租約執行器在同步呼叫結束後淘汰故障連線並歸還，未知結果另借一次唯讀對帳。
逾時、原鍵缺漏或結果矛盾交既有對帳流程。合成測試覆蓋撤權條件、回應遺失、回讀衝突及租約排空。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>每個請求使用一個代登協調器，原業務事件同時決定週列內容及全組織唯一稽核鍵。</summary>
internal sealed class D365ProxyAttendanceWriter : IProxyAttendanceWriter
{
    private const string Audit = "new_gs2proxyattendanceaudit";
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;
    private readonly ID365ProxyAttendanceAuthorityFenceReader authority;
    private readonly Action<IOrganizationService, CancellationToken> verifySchema;
    private readonly D365AttendanceWeeklyStore weekly;

    /// <summary>限制固定產品與組織。Host 注入已發布結構讀取器，合成測試以同簽章追蹤每次租約的重驗。</summary>
    internal D365ProxyAttendanceWriter(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IChurchClock clock, ID365ProxyAttendanceAuthorityFenceReader authority,
        Action<IOrganizationService, CancellationToken> verifySchema)
    {
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("代登限指定的好牧人測試組織。");
        this.manager = manager;
        this.deployment = deployment;
        this.clock = clock;
        this.authority = authority;
        this.verifySchema = verifySchema;
        weekly = new D365AttendanceWeeklyStore(clock);
    }

    /// <summary>只准本週及前兩週。完成新交易回 true，原週已有出席回 false，結果不明只沿原鍵再查一次。</summary>
    public Task<bool> TryRecordAsync(string channelId, Guid leaderId, AttendanceRecord record,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (record?.GroupId is not { } group || record.Scope.OrganizationId != deployment.OrganizationId ||
            record.Scope.ChurchId == Guid.Empty || record.ContactId == Guid.Empty || group == Guid.Empty ||
            leaderId == Guid.Empty || leaderId == record.ContactId || record.Meeting != AttendanceMeeting.SmallGroup ||
            record.LocalSunday.Kind != DateTimeKind.Unspecified || record.LocalSunday.DayOfWeek != DayOfWeek.Sunday ||
            record.LocalSunday.TimeOfDay != TimeSpan.Zero)
            throw new ProxyAttendanceDeniedException();
        var context = new D365ProxyAuthorityContext(channelId, leaderId, group, record);
        CheckWindow(record);
        Guid? submitted = null;
        try
        {
            return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, sdk =>
            {
                var fences = Authorize(sdk, context, cancellationToken);
                var plan = weekly.Plan(sdk, record, D365AttendanceSource.Proxy, cancellationToken);
                var hasAudit = ReadAudit(sdk, context, cancellationToken);
                if (plan.Existing is not null)
                    return false;
                if (hasAudit || plan.Candidate is null)
                    throw new AttendanceWriteReconciliationRequiredException();

                var transaction = D365G2WriterTransactionCandidates.BuildProxyAttendance(context, fences,
                    plan.Candidate, new CreateRequest { Target = AuditRow(context) },
                    plan.Candidate is UpdateRequest ? plan.RowId : null);
                CheckWindow(record);
                cancellationToken.ThrowIfCancellationRequested();
                submitted = plan.RowId;
                PersistOwnedTransaction(sdk, transaction, context, plan.RowId, weekly, cancellationToken);
                return true;
            }, cancellationToken));
        }
        catch (Exception failure) when (submitted.HasValue && !cancellationToken.IsCancellationRequested)
        {
            // 可能已提交。只有原週主鍵、原聚會瞬間及唯一的本人稽核同時符合才可確認。
            try
            {
                if (GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, sdk =>
                {
                    Authorize(sdk, context, cancellationToken);
                    return Confirmed(sdk, context, submitted.Value, weekly, cancellationToken);
                }, cancellationToken))
                    return Task.FromResult(true);
            }
            catch (ProxyAttendanceDeniedException) { throw; }
            catch (Exception readFailure) when (!cancellationToken.IsCancellationRequested)
            {
                failure = new AggregateException(failure, readFailure);
            }

            cancellationToken.ThrowIfCancellationRequested();
            ExceptionReporting.Report(failure, "GoodShepherd2.ProxyAttendance.Reconcile", cancellationToken);
            throw new AttendanceWriteReconciliationRequiredException(failure);
        }
    }

    /// <summary>
    /// 僅供持有 test-env-d365.lock 的 G2-1 LiveGS2 驗證週列與代登稽核自有資料表。
    /// 此方法不讀權威、不建立或接受假 fence，亦不註冊 Host；正式產品仍必須先經 TryRecordAsync 的 F6／Channel
    /// authority 檢查，並以包含真實 RowVersion fences 的同一交易提交。SDK service 由測試借用，不由此方法處置。
    /// </summary>
    internal static bool PersistOwnedRowsForVerification(IOrganizationService sdk,
        D365ProxyAuthorityContext context, OrganizationRequest weeklyMutation,
        D365AttendanceWeeklyStore weekly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sdk);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(weeklyMutation);
        ArgumentNullException.ThrowIfNull(weekly);
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Attendance.Scope.OrganizationId != D365VerseReplySchemaCapability.GoodsShepherd20Organization ||
            context.Attendance.Scope.ChurchId == Guid.Empty || context.Attendance.ContactId == Guid.Empty ||
            weeklyMutation is not CreateRequest and not UpdateRequest ||
            ReadAudit(sdk, context, cancellationToken))
            throw new AttendanceWriteReconciliationRequiredException();

        var transaction = new ExecuteTransactionRequest
        {
            Requests = new OrganizationRequestCollection
            {
                weeklyMutation,
                new CreateRequest { Target = AuditRow(context) }
            },
            ReturnResponses = false
        };
        PersistOwnedTransaction(sdk, transaction, context,
            weeklyMutation is UpdateRequest update ? update.Target.Id : ((CreateRequest)weeklyMutation).Target.Id,
            weekly, cancellationToken);
        return true;
    }

    /// <summary>提交已組成的交易並由原始週列 ID、事件時間及操作稽核確認，任何不符仍視為未知結果。</summary>
    private static bool PersistOwnedTransaction(IOrganizationService sdk, ExecuteTransactionRequest transaction,
        D365ProxyAuthorityContext context, Guid rowId, D365AttendanceWeeklyStore weekly,
        CancellationToken cancellationToken)
    {
        if (sdk.Execute(transaction) is not ExecuteTransactionResponse ||
            !Confirmed(sdk, context, rowId, weekly, cancellationToken))
            throw new AttendanceWriteReconciliationRequiredException();
        return true;
    }

    /// <summary>與核心採相同台北週鍵，避免同步讀取跨週後仍寫入超窗事件。</summary>
    private void CheckWindow(AttendanceRecord record)
    {
        var now = clock.UtcNow.ToUniversalTime();
        var date = clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date;
        var sunday = date.AddDays(1 - ((int)date.DayOfWeek + 1) % 7);
        if ((sunday - record.LocalSunday).TotalDays is < 0 or > 14 || record.RecordedAtUtc > now)
            throw new ProxyAttendanceDeniedException();
    }

    /// <summary>先驗證當前租約的稽核結構與撤權條件，才能查詢指定會友的原週出席。</summary>
    private IReadOnlyList<D365ProxyAuthorityFence> Authorize(IOrganizationService sdk,
        D365ProxyAuthorityContext context, CancellationToken ct)
    {
        verifySchema(sdk, ct);
        var fences = authority.ReadFences(sdk, context, ct);
        D365G2WriterTransactionCandidates.EnsureProxyAuthority(context, fences);
        return fences;
    }

    /// <summary>原事件與週列是不同主鍵。回讀時核對小組及秒級時間，避免其他管道同週出席被當成本次成功。</summary>
    private static bool Confirmed(IOrganizationService sdk, D365ProxyAuthorityContext context, Guid rowId,
        D365AttendanceWeeklyStore weekly, CancellationToken ct)
    {
        var record = context.Attendance;
        var audit = ReadAudit(sdk, context, ct);
        var row = weekly.Read(sdk, record.Scope, record.ContactId, record.LocalSunday, ct);
        return audit && row?.Id == rowId && row.GroupId == context.GroupId && row.SmallGroup.Count == 1 &&
            row.SmallGroup.RecordedAtUtc == DateTimeOffset.FromUnixTimeSeconds(record.RecordedAtUtc.ToUnixTimeSeconds());
    }

    /// <summary>只用全域原事件鍵查至多兩列，再逐欄核對身分，避免跨租戶碰撞被條件查詢掩蓋。</summary>
    internal static bool ReadAudit(IOrganizationService sdk, D365ProxyAuthorityContext context, CancellationToken ct)
    {
        var expected = AuditRow(context);
        var query = new QueryExpression(Audit)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet(expected.Attributes.Keys.Append("statecode").ToArray())
        };
        query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, context.Attendance.Id.ToString("D"));
        ct.ThrowIfCancellationRequested();
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is { MoreRecords: false, Entities.Count: 0 })
            return false;
        if (result is not { MoreRecords: false, Entities.Count: 1 } ||
            result.Entities[0] is not { LogicalName: Audit } row || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new AttendanceWriteReconciliationRequiredException();
        foreach (var (field, value) in expected.Attributes)
        {
            if (!row.Attributes.TryGetValue(field, out var actual) ||
                !(value is EntityReference target
                    ? actual is EntityReference lookup && target.LogicalName == lookup.LogicalName && target.Id == lookup.Id
                    : Equals(value, actual)))
                throw new AttendanceWriteReconciliationRequiredException();
        }
        return true;
    }

    /// <summary>稽核只含固定部署與正式業務識別，原事件 GUID 使用標準 D 格式，週日鍵固定八位。</summary>
    internal static Entity AuditRow(D365ProxyAuthorityContext context)
    {
        var record = context.Attendance;
        return new Entity(Audit)
        {
            ["new_name"] = $"Gs2ProxyAttendance:{record.Id:N}",
            ["new_operationid"] = record.Id.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", record.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", record.ContactId),
            ["new_leadercontactid"] = new EntityReference("contact", context.LeaderContactId),
            ["new_groupid"] = new EntityReference("list", context.GroupId),
            ["new_channelid"] = context.ChannelId,
            ["new_weekkey"] = record.LocalSunday.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
        };
    }
}
