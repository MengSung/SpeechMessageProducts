/*
 * 檔案整體說明
 * 目的與定位：G3-4 在 goodshepherd20 的 g201 使用合成申請、員工、假別及簽核關聯，驗證最長 366 日的自有表交易。
 * 主要流程：以正式帳本、派送與雙投遞組裝器建立實體，十四筆原範圍及案件做版本更新，其餘新增。
 * 第一次在末端追加過期版本要求，確認前 750 項全回滾，再獨立送出有效的 750 項，按原主鍵逐欄讀回。
 * 使用邊界與維護：不呼叫 F9 簽署、F4 派送、F5 推播或 LINE，不以合成前置代表正式跨包流程。僅依本輪
 * 預存清冊、教會、原主鍵及列版本反序清理，先結果再前置，清理後重新查空。測試借每階段獨立的短租約，
 * 取消或異常由 finally 另取限時租約核對，未知交易不重送。設定、容器及協作鎖由本案例依反序釋放。
 */
using System.ServiceModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>合成資料只屬一次測試，離線也能核對實際 SDK 要求形狀與相依順序。</summary>
public sealed class LeaveAnnualCloseLiveTests
{
    private readonly Guid org = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private readonly string marker = "GS2A-" + Guid.NewGuid().ToString("N");
    private readonly List<Entity> seeds = [];
    private readonly List<Entity> results = [];
    private readonly List<Entity> fences = [];
    private readonly DateTime now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcDateTime;
    private Entity request = null!;

    /// <summary>不連線，固定斷言十五個條件更新、七百三十五個實際新增與兩組互不相依的子事件。</summary>
    [Fact]
    public void AnnualClose_ExactTransactionShape()
    {
        Build(Guid.NewGuid());
        foreach (var row in seeds) row.RowVersion = "101";
        var tx = Close(seeds.ToDictionary(r => r.Id));
        Assert.Equal(750, tx.Count);
        Assert.Equal(15, tx.OfType<UpdateRequest>().Count());
        Assert.Equal(735, tx.OfType<CreateRequest>().Count());
        Assert.Equal(366, results.Count(r => r.LogicalName == "new_leaveledger"));
        Assert.Equal(366, results.Count(r => r.Contains("new_blockedpayload") && r.Contains("new_calendarpayload")));
        Assert.Equal(367, results.Count(r => r.LogicalName == "new_leaveoutbox"));
        Assert.Equal(366, seeds.Count(r => r.LogicalName == "new_leavedetail"));
        Assert.Equal(14, fences.Count);
        Assert.Equal(seeds.Count + results.Count, seeds.Concat(results).ToDictionary(r => r.Id).Count);
    }

    /// <summary>建立本輪依賴清冊，不借用既有員工、假別或其他人的簽核。日期從一月二日至次年一月一日，跨十三個月份。</summary>
    private void Build(Guid tenant)
    {
        var account = new EntityReference("account", tenant);
        Entity NewRow(string table, List<Entity> owner)
        {
            var row = new Entity(table, Guid.NewGuid());
            row[table == "contact" ? "lastname" : "new_name"] = marker;
            row[table == "contact" ? "parentcustomerid" : "new_tenantid"] = account;
            owner.Add(row);
            return row;
        }

        var person = NewRow("contact", seeds);
        var reviewer = NewRow("contact", seeds);
        var staff = NewRow("new_staffprofile", seeds);
        staff["new_contactid"] = person.ToEntityReference();
        var type = NewRow("new_leavetype", seeds);
        type["new_code"] = "T" + type.Id.ToString("N")[..24];
        type["new_version"] = 1;
        var first = new DateTime(2024, 1, 2);
        var scope = new CalendarScope(org, tenant, person.Id, "Asia/Taipei");
        var approval = NewRow("new_approval", seeds);
        request = NewRow("new_leaverequest", seeds);
        approval["new_subjectentity"] = request.LogicalName;
        approval["new_subjectid"] = request.Id.ToString("N");
        approval["new_approverfeature"] = "gs2.synthetic";
        approval["new_type"] = "gs2.synthetic";
        approval["new_status"] = new OptionSetValue(100000001);
        approval["new_expiresat"] = now.AddDays(-1);
        approval["new_rejectreasons"] = "[]";
        approval["new_tokenhash"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        request["new_staffprofileid"] = staff.ToEntityReference();
        request["new_leavetypeid"] = type.ToEntityReference();
        request["new_requestkey"] = request.Id.ToString("N");
        request["new_businessversion"] = D365LeaveSchema.FormatVersion(1);
        request["new_timezoneid"] = scope.IanaTimeZoneId;
        request["new_starton"] = DateTime.SpecifyKind(first, DateTimeKind.Utc);
        request["new_endon"] = DateTime.SpecifyKind(first.AddDays(365).AddHours(8), DateTimeKind.Utc);
        request["new_startdate"] = first;
        request["new_enddate"] = first.AddDays(365);
        request["new_minutes"] = 366 * 480;
        request["new_requeststatus"] = new OptionSetValue(100000002);
        request["new_approvalid"] = approval.ToEntityReference();
        for (int i = 0; i < 14; i++)
        {
            var fence = NewRow("new_leavescopefence", seeds);
            fence["new_scopekey"] = FormattableString.Invariant($"{marker}-{i:D2}");
            fence["new_touchtoken"] = Guid.NewGuid().ToString("D");
            fences.Add(fence);
        }
        for (int i = 0; i < 366; i++)
        {
            var day = first.AddDays(i);
            var detail = NewRow("new_leavedetail", seeds);
            detail["new_leaverequestid"] = request.ToEntityReference();
            detail["new_date"] = day;
            detail["new_minutes"] = 480;
            detail["new_detailstatus"] = new OptionSetValue(100000000);
            var ledger = DeterministicGuid.Create("goodshepherd.leave.ledger", tenant, request.Id, detail.Id, (int)LeaveLedgerKind.Use);
            results.Add(D365LeaveAuthority.CreateLedgerRow(tenant, staff.Id, type.Id, ledger, 100000001, 480, now));
            var operation = DeterministicGuid.Create("gs2.leave.ledger.event", ledger);
            var row = D365LeaveAuthority.CreateOutboxRow(tenant, request.Id, operation, 100000001, 100000001,
                JsonSerializer.Serialize(new { version = 1, kind = "leave-ledger", entryId = ledger.ToString("D") }));
            var date = ChurchDate.FromDateOnly(day);
            var source = new CalendarSource(CalendarSourceKind.ApprovedLeave, detail.Id);
            D365LeaveAuthority.AttachProjection(row, new CombinedLeaveProjectionIntent(
                new(Guid.NewGuid(), request.Id, new BlockedDateChange(scope, source, date, date, 2, true)),
                new(Guid.NewGuid(), request.Id, new CalendarEventChange(scope, source, CalendarEventType.Personal,
                    CalendarAudience.Self, "請假", new LocalDateTimeOfChurch(day.AddHours(8), scope.IanaTimeZoneId),
                    new LocalDateTimeOfChurch(day.AddHours(16), scope.IanaTimeZoneId), 2, CalendarEventStatus.Scheduled))));
            results.Add(row);
        }
        var receipt = NewRow("new_leavef9receipt", results);
        receipt["new_leaverequestid"] = request.ToEntityReference();
        receipt["new_f9approvalid"] = approval.ToEntityReference();
        receipt["new_requestversion"] = D365LeaveSchema.FormatVersion(1);
        receipt["new_stage"] = new OptionSetValue(100000002);
        receipt["new_decision"] = new OptionSetValue(100000000);
        receipt["new_decidingcontactid"] = reviewer.ToEntityReference();
        receipt["new_decidedon"] = now;
        var audit = NewRow("new_auditentry", results);
        audit["new_actorcontactid"] = reviewer.ToEntityReference();
        audit["new_at"] = now;
        audit["new_entity"] = request.LogicalName;
        audit["new_recordid"] = request.Id.ToString("D");
        audit["new_eventid"] = audit.Id.ToString("D");
        audit["new_correlationid"] = audit.Id.ToString("D");
        results.Add(D365LeaveAuthority.CreateOutboxRow(tenant, request.Id, Guid.NewGuid(), 100000002, 100000005,
            JsonSerializer.Serialize(new { version = 1, kind = "leave-notification", contactId = person.Id.ToString("D"),
                notification = 1, date = (string?)null, returnedMinutes = 0 })));
    }

    /// <summary>以實際讀回版本組裝十四筆欄標與原案更新，不重寫已存在的明細。末端測試衝突另外追加。</summary>
    private OrganizationRequestCollection Close(Dictionary<Guid, Entity> prior)
    {
        var tx = new OrganizationRequestCollection();
        foreach (var original in fences.Append(request))
        {
            var patch = new Entity(original.LogicalName, original.Id) { RowVersion = prior[original.Id].RowVersion };
            if (original == request)
            {
                patch["new_requeststatus"] = new OptionSetValue(100000003);
                patch["new_businessversion"] = D365LeaveSchema.FormatVersion(2);
                patch["new_approvalid"] = null;
            }
            else patch["new_touchtoken"] = Guid.NewGuid().ToString("D");
            tx.Add(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }
        foreach (var row in results) tx.Add(new CreateRequest { Target = row });
        Assert.Equal(750, tx.Count);
        return tx;
    }

    /// <summary>每批僅查本輪同一張表的原始主鍵，禁止跨教會或同名混入。缺版次時不能交付清理。</summary>
    private static Dictionary<Guid, Entity> Read(IOrganizationService sdk, IEnumerable<Entity> expected, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Entity>();
        foreach (var table in expected.GroupBy(row => row.LogicalName))
        {
            var columns = table.SelectMany(row => row.Attributes.Keys).Append("versionnumber").Distinct(StringComparer.Ordinal).ToArray();
            foreach (var batch in table.Chunk(100))
            {
                var keys = batch.ToDictionary(row => row.Id);
                var query = new QueryExpression(table.Key) { ColumnSet = new ColumnSet(columns), TopCount = batch.Length + 1 };
                query.Criteria.AddCondition(table.Key + "id", ConditionOperator.In, keys.Keys.Cast<object>().ToArray());
                ct.ThrowIfCancellationRequested();
                var page = sdk.RetrieveMultiple(query);
                Assert.False(page.MoreRecords);
                foreach (var actual in page.Entities)
                {
                    var original = keys[actual.Id];
                    Assert.Equal(original.LogicalName, actual.LogicalName);
                    var tenant = table.Key == "contact" ? "parentcustomerid" : "new_tenantid";
                    var name = table.Key == "contact" ? "lastname" : "new_name";
                    Assert.Equal(original.GetAttributeValue<EntityReference>(tenant).Id, actual.GetAttributeValue<EntityReference>(tenant).Id);
                    Assert.Equal("account", actual.GetAttributeValue<EntityReference>(tenant).LogicalName);
                    Assert.Equal(original[name], actual[name]);
                    Assert.False(string.IsNullOrWhiteSpace(actual.RowVersion));
                    found.Add(actual.Id, actual);
                }
            }
        }
        return found;
    }

    /// <summary>逐欄核對實際持久值，查閱只比較實體與主鍵，不將 SDK 補上的顯示名稱當作身分。</summary>
    private static void Verify(Entity expected, Entity actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        foreach (var (key, value) in expected.Attributes)
        {
            actual.Attributes.TryGetValue(key, out var saved);
            if (value is EntityReference reference)
            {
                var lookup = Assert.IsType<EntityReference>(saved);
                Assert.Equal(reference.LogicalName, lookup.LogicalName);
                Assert.Equal(reference.Id, lookup.Id);
            }
            else Assert.True(Equals(value, saved), $"{expected.LogicalName}.{key}");
        }
    }

    /// <summary>實際的末筆版本衝突必須來自第 751 項。首次故障整批查空後，才驗正常單批提交及完整讀回。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G3-4-Annual")]
    public void AnnualClose_LastConflictAndSingleCommit()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G3-4-Annual");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var tenant = QuotaLedgerLiveTests.ReadTenant(root);
        Build(tenant);
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        using var services = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var folder = Path.Combine(root, "evidence", "gs2", "G3-4", marker);
        T01WebhookProbe.RequireOrdinaryPath(folder);
        Directory.CreateDirectory(folder);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));

        T Use<T>(Func<IOrganizationService, T> action, CancellationToken ct) =>
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                QuotaLedgerLiveTests.VerifyOrganization(sdk);
                QuotaLedgerLiveTests.VerifyTestTenant(sdk, tenant);
                ct.ThrowIfCancellationRequested();
                return action(sdk);
            }, ct);

        void Save(string name, object data)
        {
            var path = Path.Combine(folder, name);
            T01WebhookProbe.RequireOrdinaryPath(path);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(file, data);
            file.Flush(true);
        }

        void Send(OrganizationRequestCollection tx) => Use(sdk =>
        {
            D365LeaveAuthority.ExecuteBoundedTransaction(sdk, tx);
            return true;
        }, limit.Token);

        var all = seeds.Concat(results).ToArray();
        Assert.Equal(all.Length, all.ToDictionary(row => row.Id).Count);
        Use(sdk =>
        {
            D365LeaveSchema.VerifyPublished(sdk);
            Assert.Empty(Read(sdk, all, limit.Token));
            return true;
        }, limit.Token);
        Save("intent.json", new { org, tenant, marker, rows = all.Select(r => new { r.LogicalName, r.Id }) });
        try
        {
            var prep = new OrganizationRequestCollection();
            foreach (var seed in seeds) prep.Add(new CreateRequest { Target = seed });
            Send(prep);
            var initial = Use(sdk => Read(sdk, seeds, limit.Token), limit.Token);
            Assert.Equal(seeds.Count, initial.Count);
            foreach (var row in seeds) Verify(row, initial[row.Id]);
            var broken = Close(initial);
            Assert.NotEqual("1", initial[request.Id].RowVersion);
            broken.Add(new UpdateRequest
            {
                Target = new Entity(request.LogicalName, request.Id) { RowVersion = "1", ["new_minutes"] = 1 },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            var fault = Assert.Throws<FaultException<OrganizationServiceFault>>(() => Send(broken));
            var afterFault = Use(sdk => Read(sdk, all, limit.Token), limit.Token);
            Assert.Equal(seeds.Count, afterFault.Count);
            foreach (var row in seeds)
            {
                Verify(row, afterFault[row.Id]);
                Assert.Equal(initial[row.Id].RowVersion, afterFault[row.Id].RowVersion);
            }
            int? index = (fault.Detail as ExecuteTransactionFault)?.FaultedRequestIndex;
            Save("rollback.json", new { requests = broken.Count, index, fault.Detail.ErrorCode, unchanged = afterFault.Count, created = 0 });
            Assert.Equal(-2147088254, fault.Detail.ErrorCode);
            Assert.Equal(750, index);
            var success = Close(initial);
            Send(success);
            var final = Use(sdk => Read(sdk, all, limit.Token), limit.Token);
            Assert.Equal(all.Length, final.Count);
            foreach (var patch in success.OfType<UpdateRequest>())
            {
                Verify(patch.Target, final[patch.Target.Id]);
                Assert.NotEqual(patch.Target.RowVersion, final[patch.Target.Id].RowVersion);
            }
            foreach (var row in results) Verify(row, final[row.Id]);
            foreach (var row in seeds.Where(r => r.LogicalName == "new_leavedetail"))
                Assert.Equal(initial[row.Id].RowVersion, final[row.Id].RowVersion);
            Save("readback.json", new { requests = success.Count, updated = 15,
                created = results.GroupBy(r => r.LogicalName).ToDictionary(g => g.Key, g => g.Count()),
                rows = final.Values.Select(r => new { r.LogicalName, r.Id, r.RowVersion }) });
        }
        finally
        {
            using var drain = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            int removed = 0;
            foreach (var group in new[] { results, seeds })
            {
                removed += Use(sdk =>
                {
                    var current = Read(sdk, group, drain.Token);
                    var deletes = new OrganizationRequestCollection();
                    foreach (var row in group.AsEnumerable().Reverse())
                        if (current.TryGetValue(row.Id, out var live))
                            deletes.Add(new DeleteRequest
                            {
                                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = live.RowVersion },
                                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                            });
                    if (deletes.Count != 0) D365LeaveAuthority.ExecuteBoundedTransaction(sdk, deletes);
                    Assert.Empty(Read(sdk, group, drain.Token));
                    return deletes.Count;
                }, drain.Token);
            }
            Save("cleanup.json", new { removed, remaining = 0 });
        }
    }
}
