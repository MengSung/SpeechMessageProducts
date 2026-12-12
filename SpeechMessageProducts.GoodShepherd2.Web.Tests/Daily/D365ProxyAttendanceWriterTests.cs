/*
檔案整體說明
目的與定位：保護 G2-1 小組代登寫入器的交易範圍、原事件重送與逾時對帳契約。
主要功能與流程：以固定台北週界呼叫 IProxyAttendanceWriter，使用實際週列規劃器及合成 SDK，
核對每種授權版本條件、出席週列與稽核列同批提交。逐一移除授權條件、替換稽核教會，
並在交易套用前後注入逾時，斷言拒絕錯誤範圍、只查原鍵及提交次數上限。
使用邊界與維護：每案獨立保有合成教會、使用者及記憶體資料，結構檢查只追蹤呼叫時機。
每次借用都給予獨立 SDK 替身，由寫入器同步歸還，檢查故障租約先淘汰再釋放及全部歸還。
驗證範圍限離線交易協定，實際授權列、已發布結構與實機競爭仍需另行驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>以合成組織模擬原子提交及回應遺失，從寫入器公開契約檢查回傳分類與服務租約。</summary>
public sealed class D365ProxyAttendanceWriterTests
{
    /// <summary>首次代登須提交一次完整交易，沿原事件重送僅回報已存在並重新核對結構。</summary>
    [Fact]
    public async Task FirstSubmissionAndReplay_CommitAllFencesWeeklyRowAndAuditOnce()
    {
        var fixture = new Fixture();

        Assert.True(await fixture.RecordAsync());
        fixture.AssertTransaction();
        Assert.False(await fixture.RecordAsync());

        Assert.Single(fixture.Transactions);
        Assert.Equal(["借用", "歸還", "借用", "歸還"], fixture.Lifecycle);
        Assert.Equal(2, fixture.SchemaChecks);
    }

    /// <summary>舊匯入週列已有主日出席，代登須條件更新原列的兩個小組欄位並保留原來源及主日。</summary>
    [Fact]
    public async Task ExistingLegacyWeek_UpdatesOriginalVersionWithoutReplacingSundayOrSource()
    {
        var fixture = new Fixture();
        var id = fixture.SeedSunday();
        Assert.True(await fixture.RecordAsync());
        var request = Assert.Single(fixture.Transactions);
        var update = Assert.IsType<UpdateRequest>(request.Requests[^2]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal(id, update.Target.Id);
        Assert.Equal("123", update.Target.RowVersion);
        Assert.Equal(2, update.Target.Attributes.Count);
        Assert.Equal(1, update.Target["new_group_present_this_week"]);
        Assert.True(update.Target.Contains("new_small_group_signing_time"));
        Assert.IsType<CreateRequest>(request.Requests[^1]);
        Assert.False(await fixture.RecordAsync());
        Assert.Single(fixture.Transactions);
    }

    /// <summary>輪流抽掉每一種撤權邊界，確認缺少任一條件都在執行交易前失敗並歸還租約。</summary>
    [Fact]
    public async Task MissingFence_RejectsEachIncompleteAuthoritySetBeforeCommit()
    {
        foreach (var kind in Enum.GetValues<D365ProxyFenceKind>())
        {
            var fixture = new Fixture { MissingFence = kind };

            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.RecordAsync());

            Assert.Empty(fixture.Transactions);
            Assert.Equal(["借用", "故障", "歸還"], fixture.Lifecycle);
        }
    }

    /// <summary>模擬資料已落地但回覆遺失，必須先釋放原租約，再以新租約同時核對原事件及週列。</summary>
    [Fact]
    public async Task TimeoutAfterCommit_ReadsBothKeysOnFreshLeaseWithoutResubmitting()
    {
        var fixture = new Fixture { TimeoutAfterCommit = true };

        Assert.True(await fixture.RecordAsync());

        fixture.AssertTransaction();
        Assert.Equal(["借用", "故障", "歸還", "借用", "歸還"], fixture.Lifecycle);
        Assert.Equal(2, fixture.SchemaChecks);
        Assert.Contains((2, "new_present_record"), fixture.Reads);
        Assert.Contains((2, "new_gs2proxyattendanceaudit"), fixture.Reads);
    }

    /// <summary>逾時後查無原件，或只有相同事件鍵卻歸屬其他教會，均須交由對帳且不可再提交。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownCommit_MissingOrConflictingReceiptRequiresReconciliation(bool wrongChurch)
    {
        var fixture = new Fixture
        {
            TimeoutBeforeCommit = !wrongChurch,
            TimeoutAfterCommit = wrongChurch,
            WrongAuditChurch = wrongChurch
        };

        await Assert.ThrowsAsync<AttendanceWriteReconciliationRequiredException>(() => fixture.RecordAsync());

        Assert.Single(fixture.Transactions);
        Assert.Contains((2, "new_gs2proxyattendanceaudit"), fixture.Reads);
        Assert.Equal(["借用", "故障", "歸還", "借用"], fixture.Lifecycle.Take(4));
        Assert.Equal("歸還", fixture.Lifecycle[^1]);
        Assert.Equal(2, fixture.Lifecycle.Count(entry => entry == "歸還"));
    }

    /// <summary>單一個案內共用持久列，每次租約各自建立 SDK，交易期間所有權限、ID 與時鐘均限本案。</summary>
    private sealed class Fixture
    {
        private const string Channel = "1234";
        private const string AuditTable = "new_gs2proxyattendanceaudit";
        private const string WeekTable = "new_present_record";
        private readonly Guid leader = Guid.NewGuid();
        private readonly Guid group = Guid.NewGuid();
        private readonly Guid node = Guid.NewGuid();
        private readonly AttendanceRecord record;
        private readonly D365ProxyAttendanceWriter writer;
        private readonly List<D365ProxyAuthorityFence> fences = [];
        private Entity? weekly;
        private Entity? audit;
        private int acquired;

        /// <summary>指定本案缺少的權威版本，空值代表整套授權候選齊全。</summary>
        internal D365ProxyFenceKind? MissingFence { get; init; }
        /// <summary>模擬交易未抵達資料庫就逾時，查回時兩列都不存在。</summary>
        internal bool TimeoutBeforeCommit { get; init; }
        /// <summary>模擬兩列皆已儲存但 SDK 未取得回應。</summary>
        internal bool TimeoutAfterCommit { get; init; }
        /// <summary>保留原 OperationId，將持久稽核的教會替換成另一個正式識別。</summary>
        internal bool WrongAuditChurch { get; init; }
        /// <summary>保留合成請求供測試在寫入器完成例外分類後核對實際提交次數與順序。</summary>
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        /// <summary>記下租約釋放順序，避免僅比對總數而漏掉新舊租約重疊。</summary>
        internal List<string> Lifecycle { get; } = [];
        /// <summary>以租約序號區分首次讀取及結果未知後的新租約讀回。</summary>
        internal List<(int Lease, string Table)> Reads { get; } = [];
        /// <summary>合成結構驗證次數，確認新租約重新通過檢查。</summary>
        internal int SchemaChecks { get; private set; }

        /// <summary>用實際時區轉換及核心確定性事件鍵建構同週請求，所有服務均由本案注入。</summary>
        internal Fixture()
        {
            var scope = new AttendanceScope(D365VerseReplySchemaCapability.GoodsShepherd20Organization, Guid.NewGuid());
            var member = Guid.NewGuid();
            var sunday = new DateTime(2026, 12, 6);
            var now = new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.Zero);
            var operation = DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, scope.ChurchId,
                member, (int)AttendanceMeeting.SmallGroup, sunday);
            record = new AttendanceRecord(operation, scope, member, group, AttendanceMeeting.SmallGroup, sunday, now);
            var clock = new Mock<SpeechMessage.Localization.IClock>(MockBehavior.Strict);
            clock.SetupGet(value => value.UtcNow).Returns(now);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(Acquire);
            var authority = new Mock<ID365ProxyAttendanceAuthorityFenceReader>(MockBehavior.Strict);
            authority.Setup(value => value.ReadFences(It.IsAny<IOrganizationService>(),
                new D365ProxyAuthorityContext(Channel, leader, group, record), It.IsAny<CancellationToken>()))
                .Returns(BuildFences);
            var deployment = new SchedulingOptions("GoodShepherd2", scope.OrganizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
            writer = new D365ProxyAttendanceWriter(manager.Object, deployment, new ChurchClock(clock.Object),
                authority.Object, (_, _) => SchemaChecks++);
        }

        /// <summary>建立與新週鍵不同的正式舊列主鍵，確保不會以確定性新鍵覆蓋匯入資料。</summary>
        internal Guid SeedSunday()
        {
            var id = Guid.NewGuid();
            weekly = Snapshot(new Entity(WeekTable)
            {
                ["new_contact_new_present_record"] = new EntityReference("contact", record.ContactId),
                ["new_list_new_present_record"] = new EntityReference("list", group),
                ["new_sunday_date"] = new DateTime(2026, 12, 5, 16, 0, 0, DateTimeKind.Utc),
                ["new_sunday_present_this_week"] = 1,
                ["new_source"] = new OptionSetValue(100000000),
                ["new_dedupekey"] = $"legacy:{id:N}"
            }, id);
            return id;
        }

        /// <summary>重送使用相同部署 Channel、操作者及完整出席鍵，避免以新鍵掩蓋重複提交。</summary>
        internal Task<bool> RecordAsync() => writer.TryRecordAsync(Channel, leader, record, CancellationToken.None);

        /// <summary>每種權威來源各有獨立主鍵與版本，僅模擬撤權競爭所需的條件更新外形。</summary>
        private IReadOnlyList<D365ProxyAuthorityFence> BuildFences()
        {
            var result = Enum.GetValues<D365ProxyFenceKind>().Where(kind => kind != MissingFence)
                .Select(kind => new D365ProxyAuthorityFence(kind, new UpdateRequest
                {
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                    Target = new Entity("new_syntheticfence", Guid.NewGuid()) { RowVersion = "71", ["new_marker"] = 1 }
                })).ToArray();
            if (fences.Count == 0)
                fences.AddRange(result);
            return result;
        }

        /// <summary>每次建立新的服務與租約，固定 WhoAmI 組織，記錄故障及歸還的實際呼叫順序。</summary>
        private IClientLease Acquire()
        {
            var index = ++acquired;
            Lifecycle.Add("借用");
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = record.Scope.OrganizationId,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            });
            sdk.Setup(value => value.Execute(It.IsAny<ExecuteTransactionRequest>()))
                .Returns<OrganizationRequest>(request => Commit((ExecuteTransactionRequest)request));
            sdk.Setup(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((table, id, _) => Retrieve(table, id));
            sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(query => Query(index, Assert.IsType<QueryExpression>(query)));
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(sdk.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => Lifecycle.Add("故障"));
            lease.Setup(value => value.Dispose()).Callback(() => Lifecycle.Add("歸還"));
            return lease.Object;
        }

        /// <summary>提供同教會的啟用會友、測試教會、小組與牧養節點，拒絕任何未列入本案的識別。</summary>
        private Entity Retrieve(string table, Guid id)
        {
            var church = new EntityReference("account", record.Scope.ChurchId);
            var row = new Entity(table, id) { ["statecode"] = new OptionSetValue(0) };
            switch (table)
            {
                case "contact" when id == record.ContactId:
                    row["parentcustomerid"] = church;
                    row["new_cell_list_contact"] = new EntityReference("list", group);
                    break;
                case "account" when id == church.Id:
                    row["new_product"] = "GoodShepherd2";
                    row["new_istenant"] = new OptionSetValue(100000001);
                    row["new_istesttenant"] = new OptionSetValue(100000001);
                    break;
                case "list" when id == group:
                    row["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node);
                    break;
                case "new_pastoralnode" when id == node:
                    row["new_tenantid"] = church;
                    row["new_isactive"] = new OptionSetValue(100000001);
                    break;
                default:
                    throw new InvalidOperationException("讀取超出本案範圍。");
            }
            return row;
        }

        /// <summary>只接受原事件單欄鍵或本人週列查詢，讓查錯原鍵的實作無法取得預設成功結果。</summary>
        private EntityCollection Query(int index, QueryExpression query)
        {
            Reads.Add((index, query.EntityName));
            var key = Assert.Single(query.Criteria.Conditions);
            Assert.Equal(ConditionOperator.Equal, key.Operator);
            if (query.EntityName == AuditTable)
            {
                Assert.Equal("new_operationid", key.AttributeName);
                Assert.Equal(record.Id.ToString("D"), Assert.Single(key.Values));
                return audit is null ? new EntityCollection() : new EntityCollection([audit]);
            }
            Assert.Equal(WeekTable, query.EntityName);
            Assert.Equal("new_contact_new_present_record", key.AttributeName);
            Assert.Equal(record.ContactId, Assert.Single(key.Values));
            var week = Assert.Single(query.Criteria.Filters).Conditions.Single(item => item.AttributeName == "new_weekkey");
            Assert.Equal("20261206", Assert.Single(week.Values));
            return weekly is null ? new EntityCollection() : new EntityCollection([weekly]);
        }

        /// <summary>以獨立持久快照模擬提交前後斷線，確保稽核錯置不會同時污染原始提交請求。</summary>
        private ExecuteTransactionResponse Commit(ExecuteTransactionRequest transaction)
        {
            Transactions.Add(transaction);
            if (TimeoutBeforeCommit)
                throw new TimeoutException("合成交易送達前逾時。");
            if (transaction.Requests[^2] is UpdateRequest patch && weekly is not null)
            {
                Assert.Equal(weekly.RowVersion, patch.Target.RowVersion);
                Assert.Equal(weekly.Id, patch.Target.Id);
                foreach (var field in patch.Target.Attributes)
                    weekly[field.Key] = field.Value;
                weekly.RowVersion = "124";
            }
            else
            {
                var week = ((CreateRequest)transaction.Requests[^2]).Target;
                weekly = Snapshot(week, week.Id);
            }
            var receipt = ((CreateRequest)transaction.Requests[^1]).Target;
            audit = Snapshot(receipt, Guid.NewGuid());
            if (WrongAuditChurch)
                audit["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
            if (TimeoutAfterCommit)
                throw new TimeoutException("合成交易提交後逾時。");
            return new ExecuteTransactionResponse();
        }

        /// <summary>資料列另建屬性集合，由合成資料庫補上持久識別、原生版本與啟用狀態。</summary>
        private static Entity Snapshot(Entity target, Guid id)
        {
            var row = new Entity(target.LogicalName, id) { RowVersion = "123", ["statecode"] = new OptionSetValue(0) };
            foreach (var field in target.Attributes)
                row[field.Key] = field.Value;
            return row;
        }

        /// <summary>核對所有權威列的原版本與主鍵，以及同一交易最後兩筆的週列來源和稽核範圍。</summary>
        internal void AssertTransaction()
        {
            var transaction = Assert.Single(Transactions);
            Assert.Equal(Enum.GetValues<D365ProxyFenceKind>(), fences.Select(item => item.Kind));
            Assert.Equal(fences.Count + 2, transaction.Requests.Count);
            for (var index = 0; index < fences.Count; index++)
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[index]);
                Assert.Equal(fences[index].Request.Target.Id, update.Target.Id);
                Assert.Equal("71", update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            }
            var week = Assert.IsType<CreateRequest>(transaction.Requests[^2]).Target;
            Assert.Equal(WeekTable, week.LogicalName);
            Assert.Equal(100000001, Assert.IsType<OptionSetValue>(week["new_source"]).Value);
            Assert.Equal(1, week["new_group_present_this_week"]);
            var receipt = Assert.IsType<CreateRequest>(transaction.Requests[^1]).Target;
            Assert.Equal(AuditTable, receipt.LogicalName);
            Assert.Equal(record.Id.ToString("D"), receipt["new_operationid"]);
            Assert.Equal(Channel, receipt["new_channelid"]);
            Assert.Equal("20261206", receipt["new_weekkey"]);
            Assert.Equal(leader, Assert.IsType<EntityReference>(receipt["new_leadercontactid"]).Id);
            Assert.Equal(record.ContactId, Assert.IsType<EntityReference>(receipt["new_contactid"]).Id);
            Assert.Equal(record.Scope.ChurchId, Assert.IsType<EntityReference>(receipt["new_tenantid"]).Id);
            Assert.Equal(group, Assert.IsType<EntityReference>(receipt["new_groupid"]).Id);
        }
    }
}
