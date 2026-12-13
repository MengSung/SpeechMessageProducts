/*
檔案整體說明
目的與定位：G2-1 在 goodshepherd20 的 F12 g201 驗證 Prayer、週出席與 Proxy audit 正式資料層的自有列回讀契約。
主要流程：持有專屬組織鎖，先驗已發布結構及清冊，建立本輪合成牧養節點、名單與會友，透過 Prayer writer 的
LiveGS2 專用自有列驗證接縫，以及 D365AttendanceWeeklyStore 與 D365ProxyAttendanceWriter 的正式持久方法，
寫入 Prayer submission/window、週出席與 Proxy audit。驗證事件重送無新列並逐表讀回。
測試專用持久接縫只驗證固定測試組織中的本包自有資料，不驗證或授予 F6、Channel 或代登權限。
使用邊界與維護：預存本輪隨機識別，連線故障後以獨立租約按原鍵對帳。清理只接受本輪識別及欄位相符
的列，逐列帶版本反序刪除並讀回歸零。測試擁有組態、服務容器及期限，歸還同步租約後才反序釋放。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>僅可由指定工作包選取，所有識別均屬本次執行且只使用測試教會。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-1-Rows")]
public sealed class DailyRowsLiveTests(ITestOutputHelper output)
{
    private static readonly System.Text.Json.JsonSerializerOptions IntentJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>用本輪名單、會友、Prayer writer、週列 store 與 Proxy writer 驗證自有列重送及清理。</summary>
    [Fact]
    public async Task PrayerAndAttendance_CreateReplayAndCleanup()
    {
        using var gate = AttendanceLiveTests.D365LiveLock.Acquire();
        var scope = new AttendanceScope(D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization,
            AttendanceLiveTests.ReadF12Account());
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        var node = Guid.NewGuid();
        var group = Guid.NewGuid();
        var member = Guid.NewGuid();
        var leader = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var prefix = $"GS2B-G21-{operation:N}";
        var church = new EntityReference("account", scope.ChurchId);
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new ChurchClock(new TestClock(now));
        var localDate = clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date;
        var week = DateTime.SpecifyKind(localDate.AddDays(1 - ((int)localDate.DayOfWeek + 1) % 7), DateTimeKind.Unspecified);
        var attendanceOperation = DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId,
            scope.ChurchId, member, (int)AttendanceMeeting.SmallGroup, week);
        var intent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-1", prefix + ".json");
        var intentCreated = false;
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId, sdk =>
            {
                AttendanceLiveTests.VerifyTestChurch(sdk, scope.ChurchId, token);
                ReconcilePendingRuns(sdk, scope.ChurchId, output, token);
                Assert.True(D365PrayerSubmissionSchemaCapability.Read(sdk, scope.OrganizationId).IsReady);
                return true;
            }, token);

            Directory.CreateDirectory(Path.GetDirectoryName(intent)!);
            using (var file = new FileStream(intent, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(file,
                    new { node, group, member, leader, operation, attendanceOperation, prefix });
                file.Flush(true);
            }
            intentCreated = true;

            GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId, sdk =>
            {
                AttendanceLiveTests.VerifyTestChurch(sdk, scope.ChurchId, token);
                var pastoral = new Entity("new_pastoralnode", node)
                {
                    ["new_tenantid"] = church, ["new_name"] = prefix, ["new_code"] = node.ToString("N"),
                    ["new_level"] = 0, ["new_isactive"] = new OptionSetValue(100000001)
                };
                var list = new Entity("list", group)
                {
                    ["new_pastoralnodeid"] = pastoral.ToEntityReference(),
                    ["listname"] = prefix, ["createdfromcode"] = new OptionSetValue(2), ["type"] = false
                };
                var fixtures = new[] { pastoral, list, Contact(member, "M"), Contact(leader, "L") };
                Commit(sdk, token, fixtures);
                var prayer = new PrayerSubmission(scope, member, operation, prefix, now,
                    PrayerSubmissionOrigin.FromLiff("1234567890", operation));
                var from = now.AddMinutes(-10);
                var plan = D365PrayerSubmissionWriter.PlanRows(sdk, prayer, from, token)
                    ?? throw new InvalidOperationException("首筆代禱應產生兩列。");
                var window = Assert.IsType<CreateRequest>(plan.Window);
                D365PrayerSubmissionWriter.PersistOwnedRowsForVerification(sdk, plan.Value, plan.Window,
                    plan.Submission, token);
                Assert.Null(D365PrayerSubmissionWriter.PlanRows(sdk, prayer, from, token));
                var stored = D365PrayerSubmissionWriter.ReadWindow(sdk, scope.ChurchId, member, token);
                Assert.Equal(plan.Value.Generation, stored?.Generation);
                Assert.NotEqual(Guid.Empty, stored?.Id);
                output.WriteLine("Prayer writer persistence: submission=1 window=1 replay=0; authority intentionally not exercised");

                D365ProxyAttendanceSchemaCapability.Verify(sdk, token);
                var record = new AttendanceRecord(attendanceOperation, scope, member, group,
                    AttendanceMeeting.SmallGroup, week, now);
                var context = new D365ProxyAuthorityContext("1234567890", leader, group, record);
                var weekly = new D365AttendanceWeeklyStore(clock);
                var first = weekly.Plan(sdk, record, D365AttendanceSource.Proxy, token);
                Assert.IsType<CreateRequest>(first.Candidate);
                Assert.True(D365ProxyAttendanceWriter.PersistOwnedRowsForVerification(sdk, context,
                    first.Candidate!, weekly, token));
                var replay = weekly.Plan(sdk, record, D365AttendanceSource.Proxy, token);
                Assert.True(replay.RowId == first.RowId && replay.Candidate is null &&
                    replay.Existing?.Count == 1 && replay.Existing.RecordedAtUtc == now);
                Assert.True(D365ProxyAttendanceWriter.ReadAudit(sdk, context, token));
                output.WriteLine("Proxy-owned persistence: weekly=1 audit=1 replay=0; authority not exercised");
                return true;
            }, token);
        }
        catch (Exception error)
        {
            operationFailure = error;
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            if (intentCreated)
            {
                try
                {
                    var cleanupVerified = GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId, sdk =>
                    {
                        AttendanceLiveTests.VerifyTestChurch(sdk, scope.ChurchId, cleanup.Token);
                        var runIntent = DeserializeIntent(intent);
                        var ownedRows = ReadOwnedRows(sdk, scope.ChurchId, runIntent, cleanup.Token);
                        foreach (var row in ownedRows)
                        {
                            cleanup.Token.ThrowIfCancellationRequested();
                            output.WriteLine("精確清理列 {0}/{1}", row.LogicalName, row.Id);
                            DeleteExact(sdk, row);
                        }
                        if (ReadOwnedRows(sdk, scope.ChurchId, runIntent, cleanup.Token).Count != 0)
                            return false;
                        output.WriteLine("g201 exact cleanup verified={0} residual=0", ownedRows.Count);
                        MarkCleaned(intent);
                        return true;
                    }, cleanup.Token);
                    if (!cleanupVerified)
                        cleanupFailure = new InvalidOperationException("G2-1 本輪精確清理後仍有資料列。");
                }
                catch (Exception error)
                {
                    cleanupFailure = error;
                }
            }
        }

        if (operationFailure is not null && cleanupFailure is not null)
            throw new AggregateException("G2-1 LiveGS2 操作與後續精確清理均失敗。", operationFailure, cleanupFailure);
        if (operationFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationFailure).Throw();
        if (cleanupFailure is not null)
            throw new InvalidOperationException("G2-1 LiveGS2 的自有資料列尚待對帳與清理。", cleanupFailure);

        // 名單與姓名只含本輪前綴，合成會友歸屬清冊中的唯一教會。
        Entity Contact(Guid id, string suffix) => new("contact", id)
        {
            ["firstname"] = prefix + suffix, ["lastname"] = "合成資料驗收",
            ["parentcustomerid"] = church, ["new_cell_list_contact"] = new EntityReference("list", group)
        };
    }

    /// <summary>只送首建交易。逐列先查零筆，保存原識別供未知結果對帳，逾時不重送。</summary>
    private static void Commit(IOrganizationService sdk, CancellationToken token, params Entity[] rows)
    {
        var requests = new OrganizationRequestCollection();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Id == Guid.Empty) row.Id = Guid.NewGuid();
            Assert.Null(Find(sdk, row));
            requests.Add(new CreateRequest { Target = row });
        }
        token.ThrowIfCancellationRequested();
        Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(new ExecuteTransactionRequest
        {
            Requests = requests, ReturnResponses = true
        }));
        foreach (var row in rows) Assert.NotNull(Find(sdk, row));
    }

    /// <summary>以正式主鍵查回整筆身分與名稱，最多兩列，任何多筆或分頁均拒絕。</summary>
    private static Entity? Find(IOrganizationService sdk, Entity row)
    {
        var query = new QueryExpression(row.LogicalName)
        {
            TopCount = 2, ColumnSet = new ColumnSet(row.Attributes.Keys.Append("versionnumber").ToArray())
        };
        query.Criteria.AddCondition(row.LogicalName + "id", ConditionOperator.Equal, row.Id);
        var result = sdk.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        return result.Entities.SingleOrDefault();
    }

    /// <summary>只接受原鍵、原前綴及原歸屬。數值與日期由正式讀回驗證，刪除前重新取得版本防止競爭。</summary>
    private static void DeleteExact(IOrganizationService sdk, Entity expected)
    {
        var current = Find(sdk, expected);
        if (current is null) return;
        Assert.True(current.Id == expected.Id && current.LogicalName == expected.LogicalName &&
            !string.IsNullOrWhiteSpace(current.RowVersion));
        foreach (var (key, value) in expected.Attributes)
        {
            if (value is EntityReference link)
            {
                var actual = current.GetAttributeValue<EntityReference>(key);
                Assert.True(actual?.Id == link.Id && actual.LogicalName == link.LogicalName);
            }
            if (value is string text) Assert.True(current.GetAttributeValue<string>(key) == text);
        }
        sdk.Execute(new DeleteRequest
        {
            Target = new EntityReference(expected.LogicalName, expected.Id) { RowVersion = current.RowVersion },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });
        Assert.Null(Find(sdk, expected));
    }

    /// <summary>
    /// 先處理本測試過往未留下完成標記的意圖檔。只按其中的隨機主鍵、OperationId、教會與本輪前綴讀回，
    /// 全部欄位及關聯一致才依子列到父列清理；歧義、外部關聯或版本競爭一律停止，不清理未知資料。
    /// </summary>
    private static void ReconcilePendingRuns(IOrganizationService sdk, Guid churchId, ITestOutputHelper output,
        CancellationToken token)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-1");
        if (!Directory.Exists(directory)) return;

        foreach (var intentPath in Directory.EnumerateFiles(directory, "GS2B-G21-*.json", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(intentPath + ".cleaned")) continue;
            var intent = DeserializeIntent(intentPath);
            if (intent.Group == Guid.Empty || intent.Member == Guid.Empty ||
                intent.Operation == Guid.Empty || intent.Prefix != $"GS2B-G21-{intent.Operation:N}")
                throw new InvalidOperationException("G2-1 清理意圖檔的所有權識別不一致。");

            var ownedRows = ReadOwnedRows(sdk, churchId, intent, token);
            if (ownedRows.Count > 0)
                output.WriteLine("對帳前次 G2-1 意圖 {0}，讀回自有列 {1}", intent.Prefix, ownedRows.Count);
            foreach (var row in ownedRows)
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine("對帳清理列 {0}/{1}", row.LogicalName, row.Id);
                DeleteExact(sdk, row);
            }

            if (ReadOwnedRows(sdk, churchId, intent, token).Count != 0)
                throw new InvalidOperationException("G2-1 原意圖清理後仍有本輪資料列。");
            MarkCleaned(intentPath);
        }
    }

    /// <summary>按已保存識別讀回唯一相關列，確認每列仍屬原前綴與原教會後按依賴順序交回刪除。</summary>
    private static List<Entity> ReadOwnedRows(IOrganizationService sdk, Guid churchId, OwnedRunIntent intent,
        CancellationToken token)
    {
        var rows = new List<Entity>();
        var submission = QueryOne(sdk, "new_gs2prayersubmission", "new_operationid",
            intent.Operation.ToString("D"), token);
        if (submission is not null)
        {
            RequireLookup(submission, "new_tenantid", "account", churchId);
            RequireLookup(submission, "new_contactid", "contact", intent.Member);
            Assert.Equal(intent.Prefix, submission.GetAttributeValue<string>("new_body"));
            Assert.Equal("1234567890", submission.GetAttributeValue<string>("new_channelid"));
            rows.Add(submission);
        }

        var window = QueryWindow(sdk, churchId, intent.Member, token);
        if (window is not null)
        {
            RequireLookup(window, "new_tenantid", "account", churchId);
            RequireLookup(window, "new_contactid", "contact", intent.Member);
            rows.Add(window);
        }

        var attendance = QueryAttendance(sdk, intent.Member, token);
        if (attendance is not null)
        {
            RequireLookup(attendance, "new_contact_new_present_record", "contact", intent.Member);
            RequireLookup(attendance, "new_list_new_present_record", "list", intent.Group);
            rows.Add(attendance);
        }

        if (intent.Leader is { } leaderId)
        {
            var audit = intent.AttendanceOperation is { } attendanceId
                ? QueryOne(sdk, "new_gs2proxyattendanceaudit", "new_operationid", attendanceId.ToString("D"), token)
                : QueryProxyAudit(sdk, churchId, intent, leaderId, token);
            if (audit is not null)
            {
                RequireLookup(audit, "new_tenantid", "account", churchId);
                RequireLookup(audit, "new_contactid", "contact", intent.Member);
                RequireLookup(audit, "new_leadercontactid", "contact", leaderId);
                RequireLookup(audit, "new_groupid", "list", intent.Group);
                Assert.Equal("1234567890", audit.GetAttributeValue<string>("new_channelid"));
                var operationText = audit.GetAttributeValue<string>("new_operationid");
                Assert.True(Guid.TryParseExact(operationText, "D", out var eventId));
                Assert.Equal($"Gs2ProxyAttendance:{eventId:N}", audit.GetAttributeValue<string>("new_name"));
                rows.Add(audit);
            }
        }

        var contact = QueryById(sdk, "contact", intent.Member, token);
        if (contact is not null)
        {
            Assert.Equal(intent.Prefix + "M", contact.GetAttributeValue<string>("firstname"));
            Assert.Equal("合成資料驗收", contact.GetAttributeValue<string>("lastname"));
            RequireLookup(contact, "parentcustomerid", "account", churchId);
            RequireLookup(contact, "new_cell_list_contact", "list", intent.Group);
            rows.Add(contact);
        }

        if (intent.Leader is { } leaderContactId)
        {
            var leader = QueryById(sdk, "contact", leaderContactId, token);
            if (leader is not null)
            {
                Assert.Equal(intent.Prefix + "L", leader.GetAttributeValue<string>("firstname"));
                Assert.Equal("合成資料驗收", leader.GetAttributeValue<string>("lastname"));
                RequireLookup(leader, "parentcustomerid", "account", churchId);
                RequireLookup(leader, "new_cell_list_contact", "list", intent.Group);
                rows.Add(leader);
            }
        }

        var group = QueryById(sdk, "list", intent.Group, token);
        if (group is not null)
        {
            Assert.Equal(intent.Prefix, group.GetAttributeValue<string>("listname"));
            var nodeLink = group.GetAttributeValue<EntityReference>("new_pastoralnodeid");
            if (intent.Node is { } nodeId)
                RequireLookup(group, "new_pastoralnodeid", "new_pastoralnode", nodeId);
            else if (nodeLink is not null)
                throw new InvalidOperationException("舊版 G2-1 意圖未保存牧養節點 ID，拒絕清理未知關聯。");
            rows.Add(group);
        }

        if (intent.Node is { } ownedNodeId)
        {
            var node = QueryById(sdk, "new_pastoralnode", ownedNodeId, token);
            if (node is not null)
            {
                Assert.Equal(intent.Prefix, node.GetAttributeValue<string>("new_name"));
                Assert.Equal(ownedNodeId.ToString("N"), node.GetAttributeValue<string>("new_code"));
                RequireLookup(node, "new_tenantid", "account", churchId);
                rows.Add(node);
            }
        }

        return rows;
    }

    /// <summary>只讀取此測試自己建立的 JSON 意圖，並驗證 OperationId 與唯一名稱前綴一致。</summary>
    private static OwnedRunIntent DeserializeIntent(string intentPath)
    {
        var intent = System.Text.Json.JsonSerializer.Deserialize<OwnedRunIntent>(File.ReadAllText(intentPath),
            IntentJsonOptions)
            ?? throw new InvalidOperationException("G2-1 清理意圖檔格式無效。");
        if (intent.Group == Guid.Empty || intent.Member == Guid.Empty ||
            intent.Operation == Guid.Empty || intent.Prefix != $"GS2B-G21-{intent.Operation:N}")
            throw new InvalidOperationException("G2-1 清理意圖檔的所有權識別不一致。");
        return intent;
    }

    /// <summary>以固定主鍵作零筆／唯一列讀回，超過一筆時拒絕任何清理動作。</summary>
    private static Entity? QueryById(IOrganizationService sdk, string table, Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        var result = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("G2-1 清理主鍵讀回不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>依唯一操作鍵讀回 Prayer 列，供原意圖未知結果對帳及精確清理。</summary>
    private static Entity? QueryOne(IOrganizationService sdk, string table, string field, string value,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition(field, ConditionOperator.Equal, value);
        var result = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("G2-1 原操作鍵讀回不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>以教會與會友組成的 Published Active key 讀回唯一 Prayer Window。</summary>
    private static Entity? QueryWindow(IOrganizationService sdk, Guid churchId, Guid memberId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_gs2prayerwindow") { TopCount = 2, ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, memberId);
        var result = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("G2-1 Prayer Window Active key 讀回不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>本輪 Contact 是新建隨機主體，最多允許一筆對應週列，並拒絕任何其他小組歸屬。</summary>
    private static Entity? QueryAttendance(IOrganizationService sdk, Guid memberId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_present_record") { TopCount = 2, ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition("new_contact_new_present_record", ConditionOperator.Equal, memberId);
        var result = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("G2-1 本輪會友關聯週列不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>舊版代登意圖未保存週列事件 ID，改以本輪三個隨機主體鍵限制唯一稽核讀回。</summary>
    private static Entity? QueryProxyAudit(IOrganizationService sdk, Guid churchId, OwnedRunIntent intent,
        Guid leaderId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_gs2proxyattendanceaudit")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet(true)
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, intent.Member);
        query.Criteria.AddCondition("new_leadercontactid", ConditionOperator.Equal, leaderId);
        query.Criteria.AddCondition("new_groupid", ConditionOperator.Equal, intent.Group);
        var result = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        if (result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("G2-1 本輪代登稽核讀回不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>只接受 D365 讀回的精確父列型別與主鍵，不用顯示文字推定關聯。</summary>
    private static void RequireLookup(Entity row, string field, string logicalName, Guid id)
    {
        if (row.GetAttributeValue<EntityReference>(field) is not { LogicalName: var actualName, Id: var actualId } ||
            actualName != logicalName || actualId != id)
            throw new InvalidOperationException("G2-1 清理列關聯與原意圖不符。");
    }

    /// <summary>以獨立 CreateNew 完成標記封存清理結果，保留原意圖檔供後續稽核。</summary>
    private static void MarkCleaned(string intentPath)
    {
        var marker = intentPath + ".cleaned";
        using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false, true));
        writer.Write(DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        writer.Write("\r\n");
        writer.Flush();
        stream.Flush(true);
    }

    /// <summary>保存同一個 G2-1 LiveGS2 執行所需的最小自有識別，不包含秘密或個人真實資料。</summary>
    private sealed record OwnedRunIntent(Guid? Node, Guid Group, Guid Member, Guid? Leader, Guid Operation,
        Guid? AttendanceOperation, string Prefix);

    /// <summary>本案固定 UTC 秒級時點，僅提供週列鍵推算，無背景工作。</summary>
    private sealed class TestClock(DateTimeOffset now) : IClock
    {
        /// <summary>讀取本輪唯一的伺服器時間，消除跨週測試競爭。</summary>
        public DateTimeOffset UtcNow { get; } = now;
    }
}
