/*
檔案整體說明
目的與定位：驗證 G4-3 D365 額度帳本 adapter 的分層 Published 守門、已讀回 Active key 欄序、跨程序唯一鍵、月額度 RowVersion fence 與 70／90 outbox 原子性。
主要流程：以合成 Dataverse metadata、測試 Account、Channel、slot、月額度列與可控 ExecuteTransactionRequest 執行正式 D365QuotaLedger；測試不連線 D365、F3 credential、LINE 或 F4 排程。
使用邊界與維護：每個案例建立獨立 SDK mock 與 adapter，資料只留在案例的記憶體 fixture；固定假時鐘提供可重現的 2026-12 月份，沒有連線、token、背景工作或跨案例共享狀態。
故障注入與決定性斷言：缺少月額度或帳本 Published 實體時，斷言任何業務列讀寫前即失敗；outbox 尚未讀回時，仍可使用已讀回月額度／帳本路徑，低於門檻的結算可完成，而將跨越門檻的結算必須在交易與 outbox 查詢前拒絕；合成 metadata 使用 D365 已讀回的 `(new_entrytype,new_eventkey)` Active 欄序，相反欄序會被正式 gate 拒絕。相同事件重播沿原 EventKey 回傳原 reservation，交易只提交一次；兩個不同事件同搶相同月 RowVersion 時只允許一個 ExecuteTransaction 提交；95％ 結算在一個交易中產生 70％、90％ Pending outbox，原結算重播不重建帳目或通知列。這些合成斷言不代表 goodshepherd20 已 Published、D365 原子能力已實機驗證或通知已發送。
測試輸入與清理：案例各自建構 EntityMetadata、Account／Channel／slot／month 和 OrganizationService mock，固定假時鐘只涵蓋 2026-12。同步 SDK 替身無連線或背景工作；Barrier 在月額度讀取後同步兩個 competing caller，單一 transaction gate 將合成 CAS 檢查及套用視為不可分割操作。Barrier 在測試結束即 Dispose，交易後只保留案例內記憶體列，沒有外部資料需要回收。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;

/// <summary>以合成 OrganizationService 驗證 F5 額度帳本的 metadata、冪等、CAS 與門檻 outbox 契約。</summary>
public sealed class D365QuotaLedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 4, 0, 0, TimeSpan.Zero);
    private static readonly int[] BothThresholds = [100000000, 100000001];

    /// <summary>缺少任何一張 Published 結構表時，在讀寫測試教會與帳本前封閉。</summary>
    [Fact]
    public async Task ReserveAsync_MissingPublishedEntity_FailsBeforeBusinessRows()
    {
        var scenario = new Scenario("new_quotaledger");

        await Assert.ThrowsAsync<InvalidOperationException>(() => scenario.Ledger.ReserveAsync(scenario.Debit(), CancellationToken.None));

        Assert.Equal(3, scenario.PublishedMetadataReads);
        Assert.Equal(0, scenario.BusinessReads);
        Assert.Equal(0, scenario.TransactionAttempts);
        Assert.Equal(0, scenario.TransactionCommits);
    }

    /// <summary>Published key 順序與現場回讀不同時，預扣在教會／帳本資料讀取前拒絕。</summary>
    [Fact]
    public async Task ReserveAsync_EventKeyColumnsInWrongOrder_FailsBeforeBusinessRows()
    {
        var scenario = new Scenario(reverseLedgerEventKey: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Ledger.ReserveAsync(scenario.Debit(), CancellationToken.None));

        Assert.Equal(3, scenario.PublishedMetadataReads);
        Assert.Equal(0, scenario.BusinessReads);
        Assert.Equal(0, scenario.TransactionAttempts);
    }

    /// <summary>通知 outbox 未發布時，仍可沿已讀回的月額度與帳本欄鍵完成安全預扣。</summary>
    [Fact]
    public async Task ReserveAsync_MissingOutboxSchema_UsesPublishedLedgerPath()
    {
        var scenario = new Scenario("new_quotaoutbox");

        var reservation = await scenario.Ledger.ReserveAsync(scenario.Debit(), CancellationToken.None);

        Assert.Equal(QuotaReservationStatus.Reserved, reservation.Status);
        Assert.Single(scenario.Entries.Values);
        Assert.Equal(1, scenario.TransactionCommits);
        Assert.Equal(0, scenario.OutboxReads);
    }

    /// <summary>outbox 未就緒且新結算會跨門檻時，在持久寫入與讀取未發布 outbox 前拒絕。</summary>
    [Fact]
    public async Task SettleAsync_MissingOutboxSchema_ThresholdCrossingFailsBeforeTransaction()
    {
        var scenario = new Scenario("new_quotaoutbox");
        var reservation = await scenario.Ledger.ReserveAsync(scenario.Debit(units: 100), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Ledger.SettleAsync(new QuotaSettlement(reservation, 95, 5), CancellationToken.None));

        Assert.Equal(1, scenario.TransactionAttempts);
        Assert.Equal(1, scenario.TransactionCommits);
        Assert.Single(scenario.Entries.Values);
        Assert.Empty(scenario.Outboxes);
        Assert.Equal(0, scenario.OutboxReads);
    }

    /// <summary>outbox 未就緒但本次結算未達通知門檻時，只持久化結算與退還，不碰 outbox。</summary>
    [Fact]
    public async Task SettleAsync_MissingOutboxSchema_BelowThresholdSettlesWithoutOutboxRead()
    {
        var scenario = new Scenario("new_quotaoutbox");
        var reservation = await scenario.Ledger.ReserveAsync(scenario.Debit(units: 100), CancellationToken.None);

        await scenario.Ledger.SettleAsync(new QuotaSettlement(reservation, 50, 50), CancellationToken.None);

        Assert.Equal(2, scenario.TransactionCommits);
        Assert.Equal(3, scenario.Entries.Count);
        Assert.Empty(scenario.Outboxes);
        Assert.Equal(0, scenario.OutboxReads);
    }

    /// <summary>實際跨越 5000 列 SDK 頁界仍完整讀取，超過可用額度時不建立任何帳目。</summary>
    [Fact]
    public async Task ReserveAsync_MonthLedgerPaginationReadsEveryPageBeforeBlocking()
    {
        var scenario = new Scenario();
        scenario.SeedReservations(5001);

        var result = await scenario.Ledger.ReserveAsync(scenario.Debit(units: 1), CancellationToken.None);

        Assert.Equal(QuotaReservationStatus.Blocked, result.Status);
        Assert.Equal(0, scenario.TransactionAttempts);
        Assert.Equal(5001, scenario.Entries.Count);
        Assert.Equal(2, scenario.LedgerPages);
    }

    /// <summary>相同 F5 EventKey 與 retry key 再次預扣只讀回原列，不建立第二筆預扣。</summary>
    [Fact]
    public async Task ReserveAsync_SameEventReplay_ReturnsOriginalReservation()
    {
        var scenario = new Scenario();
        var debit = scenario.Debit();

        var first = await scenario.Ledger.ReserveAsync(debit, CancellationToken.None);
        var replay = await scenario.Ledger.ReserveAsync(debit, CancellationToken.None);

        Assert.Equal(QuotaReservationStatus.Reserved, first.Status);
        Assert.Equal(first.EntryId, replay.EntryId);
        Assert.Equal(first.Month, replay.Month);
        Assert.Single(scenario.Entries.Values);
        Assert.Equal(1, scenario.TransactionAttempts);
        Assert.Equal(1, scenario.TransactionCommits);
    }

    /// <summary>兩個不同事件同時讀到同一月 RowVersion 時，只有一個同月 fence CAS 交易能提交。</summary>
    [Fact]
    public async Task ReserveAsync_TwoEventsCompetingForMonthFence_OnlyOneTransactionCommits()
    {
        using var barrier = new Barrier(2);
        var scenario = new Scenario(monthReadBarrier: barrier);
        var firstDebit = scenario.Debit();
        var secondDebit = scenario.Debit();

        var attempts = await Task.WhenAll(
            RunReserveAsync(scenario.Ledger, firstDebit),
            RunReserveAsync(scenario.Ledger, secondDebit));

        Assert.Equal(1, attempts.Count(value => value is not null));
        Assert.Equal(1, attempts.Count(value => value is null));
        Assert.Equal(2, scenario.TransactionAttempts);
        Assert.Equal(1, scenario.TransactionCommits);
        Assert.Single(scenario.Entries.Values);
        Assert.Equal("0000000000000000002", scenario.Month.GetAttributeValue<string>("new_fence"));
    }

    /// <summary>首次跨越 70％ 與 90％ 時將兩個 Pending 列和結算放進同一交易，原案重播不重建。</summary>
    [Fact]
    public async Task SettleAsync_CrossesBothThresholds_PersistsOutboxesOnceWithSettlement()
    {
        var scenario = new Scenario();
        var debit = scenario.Debit(units: 100);
        var reservation = await scenario.Ledger.ReserveAsync(debit, CancellationToken.None);
        var settlement = new QuotaSettlement(reservation, 95, 5);

        await scenario.Ledger.SettleAsync(settlement, CancellationToken.None);
        await scenario.Ledger.SettleAsync(settlement, CancellationToken.None);

        Assert.Equal(2, scenario.TransactionAttempts);
        Assert.Equal(2, scenario.TransactionCommits);
        Assert.Equal(3, scenario.Entries.Count);
        Assert.Equal(2, scenario.Outboxes.Count);
        Assert.Equal(BothThresholds, scenario.Outboxes
            .Select(row => row.GetAttributeValue<OptionSetValue>("new_threshold")!.Value).Order().ToArray());
        Assert.All(scenario.Outboxes, row =>
            Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_status")!.Value));
        Assert.Equal("0000000000000000003", scenario.Month.GetAttributeValue<string>("new_fence"));
    }

    private static async Task<QuotaReservation?> RunReserveAsync(D365QuotaLedger ledger, QuotaDebit debit)
    {
        try { return await Task.Run(() => ledger.ReserveAsync(debit, CancellationToken.None)).ConfigureAwait(false); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>每項 fixture 獨享一組 SDK 狀態；其可控 transaction handler 先驗 CAS 再整筆套用 request collection。</summary>
    private sealed class Scenario
    {
        private const string MonthKey = "2026-12";
        private const int NormalMonth = 100000000;
        /// <summary>原子保護合成 RowVersion compare-and-apply，模擬 Dataverse 交易不可分割的 CAS 邊界。</summary>
        private readonly object transactionGate = new();
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Mock<IDataverseConnectionManager> manager = new(MockBehavior.Strict);
        private readonly Guid tenantId = Guid.Parse("d9aa1111-1111-4111-8111-111111111111");
        private readonly Guid channelId = Guid.Parse("d9aa2222-2222-4222-8222-222222222222");
        private readonly Guid monthId = Guid.Parse("d9aa3333-3333-4333-8333-333333333333");
        private int eventSequence;

        /// <summary>按正式表欄位保存本案例內已提交列，可在交易提交後逐主鍵讀回。</summary>
        internal Dictionary<Guid, Entity> Entries { get; } = [];
        /// <summary>固定月額度列同時供所有 CAS 操作共用。</summary>
        internal Entity Month { get; }
        /// <summary>已提交的門檻待送列，測試不執行任何通知。</summary>
        internal List<Entity> Outboxes { get; } = [];
        /// <summary>非 AsIfPublished 的 metadata request 計數。</summary>
        internal int PublishedMetadataReads { get; private set; }
        /// <summary>所有測試教會、Channel、slot、月額度、帳本及 outbox SDK 查詢次數。</summary>
        internal int BusinessReads { get; private set; }
        /// <summary>對 Published 門檻 outbox 的業務查詢次數。</summary>
        internal int OutboxReads { get; private set; }
        /// <summary>收到的交易嘗試數，含被 RowVersion 拒絕的一次。</summary>
        internal int TransactionAttempts { get; private set; }
        /// <summary>通過月 RowVersion CAS 並整筆套用的交易數。</summary>
        internal int TransactionCommits { get; private set; }
        internal int LedgerPages { get; private set; }
        /// <summary>透過 production adapter 建立的 F5 quota ledger。</summary>
        internal D365QuotaLedger Ledger { get; }

        /// <summary>建立有效測試教會及 Published schema，選擇性注入缺表或並行月列讀取閘門。</summary>
        internal Scenario(string? missingEntity = null, Barrier? monthReadBarrier = null, bool reverseLedgerEventKey = false)
        {
            Month = new Entity("new_quotamonth", monthId)
            {
                ["new_name"] = MonthKey,
                ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_monthkey"] = MonthKey,
                ["new_allowance"] = 100,
                ["new_quotastatus"] = new OptionSetValue(NormalMonth),
                ["new_fence"] = "0000000000000000001"
            };
            Month.RowVersion = "1";
            ConfigureSdk(missingEntity, monthReadBarrier, reverseLedgerEventKey);
            Ledger = new D365QuotaLedger(sdk.Object, D365TenantApplicationAccountLookup.TestOrganizationId,
                new FixedTimeProvider(Now));
        }

        /// <summary>預置超過單頁的合法預扣，證明分頁彙總不會漏掉保留額度。</summary>
        internal void SeedReservations(int count)
        {
            for (var index = 0; index < count; index++)
            {
                var id = Guid.NewGuid();
                var row = new Entity("new_quotaledger", id)
                {
                    ["new_tenantid"] = new EntityReference("account", tenantId),
                    ["new_monthkey"] = MonthKey,
                    ["new_entrytype"] = new OptionSetValue(100000000),
                    ["new_points"] = 1,
                    ["new_retrykey"] = Guid.NewGuid().ToString("D"),
                    ["new_eventkey"] = Guid.NewGuid().ToString("N"),
                    ["new_operationhash"] = new string('a', 64),
                    ["new_channelid"] = new EntityReference("new_linechannel", channelId),
                    ["new_category"] = new OptionSetValue(100000000)
                };
                row.RowVersion = "1";
                Entries.Add(id, row);
            }
        }

        /// <summary>產生不同事件的有效 F5 對帳輸入，重播案例保留同一 record instance 及 key。</summary>
        internal QuotaDebit Debit(int units = 10)
        {
            int sequence = Interlocked.Increment(ref eventSequence);
            return new QuotaDebit(D365TenantApplicationAccountLookup.TestOrganizationId, GoodShepherd2Product.Name,
                tenantId, "1234567890123456789", Guid.Parse($"{sequence:x8}-0000-4000-8000-000000000001"),
                sequence.ToString("x64", CultureInfo.InvariantCulture), new string('a', 64),
                MessageCategory.Operational, units);
        }

        /// <summary>讓 API 只借用本 fixture 的 SDK，並逐一處理 metadata、業務查詢與原子交易。</summary>
        private void ConfigureSdk(string? missingEntity, Barrier? monthReadBarrier, bool reverseLedgerEventKey)
        {
            sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>()))
                .Returns((OrganizationRequest request) => Execute(request, missingEntity, reverseLedgerEventKey));
            sdk.Setup(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns((string entityName, Guid id, ColumnSet _) => Retrieve(entityName, id));
            sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns((QueryBase query) => RetrieveMultiple((QueryExpression)query, monthReadBarrier));
        }

        /// <summary>只有 goodshepherd20 身分、Published metadata 及 ExecuteTransactionRequest 可經此入口。</summary>
        private OrganizationResponse Execute(OrganizationRequest request, string? missingEntity, bool reverseLedgerEventKey)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail
                    {
                        UniqueName = "goodshepherd20",
                        OrganizationId = D365TenantApplicationAccountLookup.TestOrganizationId
                    } }
                };
            if (request is RetrieveEntityRequest metadata)
            {
                if (!metadata.RetrieveAsIfPublished) PublishedMetadataReads++;
                if (metadata.RetrieveAsIfPublished || metadata.LogicalName == missingEntity)
                    return new RetrieveEntityResponse();
                return Metadata(metadata.LogicalName, reverseLedgerEventKey);
            }
            if (request is ExecuteTransactionRequest transaction)
                return Apply(transaction);
            throw new InvalidOperationException("測試收到未預期的 SDK request。");
        }

        /// <summary>驗明每個 Create／CAS 目標後才改動本地候選，與 Dataverse transaction rollback 同為全有或全無。</summary>
        private ExecuteTransactionResponse Apply(ExecuteTransactionRequest request)
        {
            lock (transactionGate)
            {
                TransactionAttempts++;
                var fence = request.Requests.OfType<UpdateRequest>().Single().Target;
                if (fence.RowVersion != Month.RowVersion) throw new InvalidOperationException("Synthetic RowVersion conflict.");
                var creates = request.Requests.OfType<CreateRequest>().ToArray();
                if (creates.Any(create => create.Target.Id == Guid.Empty ||
                    create.Target.LogicalName == "new_quotaledger" && Entries.ContainsKey(create.Target.Id)))
                    throw new InvalidOperationException("Synthetic primary key conflict.");

                Month["new_fence"] = fence.GetAttributeValue<string>("new_fence");
                Month.RowVersion = (int.Parse(Month.RowVersion!, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                foreach (var create in creates)
                {
                    var committed = Clone(create.Target);
                    committed.RowVersion = "1";
                    if (committed.LogicalName == "new_quotaledger") Entries.Add(committed.Id, committed);
                    else if (committed.LogicalName == "new_quotaoutbox") Outboxes.Add(committed);
                    else throw new InvalidOperationException("交易包含未核定的合成資料表。");
                }
                TransactionCommits++;
                return new ExecuteTransactionResponse();
            }
        }

        /// <summary>只提供符合同交易候選的 account 與已提交正式主鍵，其餘資料表均拒絕。</summary>
        private Entity Retrieve(string entityName, Guid id)
        {
            BusinessReads++;
            if (entityName == "account" && id == tenantId)
                return new Entity("account", tenantId)
                {
                    ["new_product"] = GoodShepherd2Product.Name,
                    ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001)
                };
            if (entityName == "new_quotaledger" && Entries.TryGetValue(id, out var entry)) return Clone(entry);
            throw new InvalidOperationException("測試查詢了未提供的業務列。");
        }

        /// <summary>依正式 QueryExpression 條件回傳有界合成列，月讀取可同步等待兩個 competing caller。</summary>
        private EntityCollection RetrieveMultiple(QueryExpression query, Barrier? monthReadBarrier)
        {
            // 模擬 9.1 的查詢限制，舊版 TopCount=20001 必須在額度異動前被攔截。
            if (query.EntityName == "new_quotaledger" && query.Criteria.Conditions.Any(c => c.AttributeName == "new_monthkey"))
            {
                Assert.Null(query.TopCount);
                Assert.InRange(query.PageInfo.Count, 1, 5000);
                Assert.Equal("new_quotaledgerid", Assert.Single(query.Orders).AttributeName);
            }
            BusinessReads++;
            if (query.EntityName == "new_quotaoutbox") OutboxReads++;
            IEnumerable<Entity> rows = query.EntityName switch
            {
                "new_linechannel" => [Channel()],
                "new_channelslot" => [Slot()],
                "new_quotamonth" => [Clone(Month)],
                "new_quotaledger" => FilterEntries(query),
                "new_quotaoutbox" => FilterOutboxes(query),
                _ => throw new InvalidOperationException("測試查詢了未提供的 Dataverse 實體。")
            };
            if (query.EntityName == "new_quotamonth" && monthReadBarrier is not null &&
                !monthReadBarrier.SignalAndWait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("競爭月額度讀取未能同步。");
            var materialized = rows.Select(Clone).ToList();
            if (query.EntityName == "new_quotaledger" && query.Criteria.Conditions.Any(c => c.AttributeName == "new_monthkey"))
            {
                LedgerPages++;
                materialized = materialized.OrderBy(row => row.Id).ToList();
                int pageNumber = query.PageInfo.PageNumber;
                var page = materialized.Skip((pageNumber - 1) * query.PageInfo.Count).Take(query.PageInfo.Count).ToList();
                bool more = pageNumber * query.PageInfo.Count < materialized.Count;
                return new EntityCollection(page) { MoreRecords = more, PagingCookie = more ? $"page-{pageNumber}" : null };
            }
            return new EntityCollection(materialized);
        }

        /// <summary>回傳固定產品及 Channel 的可服務 F3 列。</summary>
        private Entity Channel() => new("new_linechannel", channelId)
        {
            ["new_product"] = GoodShepherd2Product.Name,
            ["new_channelid"] = "1234567890123456789",
            ["new_channelstatus"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0)
        };

        /// <summary>回傳唯一有效租戶至 Channel 配發列。</summary>
        private Entity Slot() => new("new_channelslot", Guid.Parse("d9aa4444-4444-4444-8444-444444444444"))
        {
            ["new_tenant"] = new EntityReference("account", tenantId),
            ["new_channel"] = new EntityReference("new_linechannel", channelId),
            ["new_slotstatus"] = new OptionSetValue(100000001)
        };

        /// <summary>套用本次 SDK 條件篩選，包含 EventKey、RetryKey、EntryType、租戶、月份及月額度主鍵。</summary>
        private IEnumerable<Entity> FilterEntries(QueryExpression query)
        {
            var conditions = query.Criteria.Conditions.ToDictionary(condition => condition.AttributeName,
                condition => condition.Values.FirstOrDefault());
            return Entries.Values.Where(row =>
                (!conditions.TryGetValue("new_eventkey", out var eventKey) || row.GetAttributeValue<string>("new_eventkey") == (string?)eventKey) &&
                (!conditions.TryGetValue("new_retrykey", out var retryKey) || row.GetAttributeValue<string>("new_retrykey") == (string?)retryKey) &&
                (!conditions.TryGetValue("new_entrytype", out var entryType) || row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value == (int?)entryType) &&
                (!conditions.TryGetValue("new_monthkey", out var monthKey) || row.GetAttributeValue<string>("new_monthkey") == (string?)monthKey) &&
                (!conditions.TryGetValue("new_tenantid", out var tenant) || Reference(row, "new_tenantid", "account") == (Guid)tenant!) &&
                (!conditions.TryGetValue("new_monthid", out var month) || Reference(row, "new_monthid", "new_quotamonth") == (Guid)month!));
        }

        /// <summary>依租戶及月額度主鍵回傳唯一 threshold outbox 候選。</summary>
        private IEnumerable<Entity> FilterOutboxes(QueryExpression query)
        {
            var conditions = query.Criteria.Conditions.ToDictionary(condition => condition.AttributeName,
                condition => condition.Values.FirstOrDefault());
            return Outboxes.Where(row =>
                (!conditions.TryGetValue("new_tenantid", out var tenant) || Reference(row, "new_tenantid", "account") == (Guid)tenant!) &&
                (!conditions.TryGetValue("new_monthid", out var month) || Reference(row, "new_monthid", "new_quotamonth") == (Guid)month!));
        }

        /// <summary>由測試合成 Publish metadata，生產 shape 仍由 D365QuotaSchemaCapability 實際檢查。</summary>
        private static RetrieveEntityResponse Metadata(string logicalName, bool reverseLedgerEventKey)
        {
            EntityMetadata metadata = Entity(logicalName, reverseLedgerEventKey);
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
        }

        /// <summary>建立正式 ID、Name、Owner、Audit、並行能力、欄位 RequiredLevel 與 Active keys。</summary>
        private static EntityMetadata Entity(string logicalName, bool reverseLedgerEventKey)
        {
            bool month = logicalName == "new_quotamonth";
            bool ledger = logicalName == "new_quotaledger";
            var metadata = new EntityMetadata
            {
                LogicalName = logicalName,
                OwnershipType = month || logicalName == "new_quotaoutbox" ? OwnershipTypes.UserOwned : OwnershipTypes.OrganizationOwned,
                IsAuditEnabled = new BooleanManagedProperty(true)
            };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), logicalName + "id");
            Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);

            var attributes = new List<AttributeMetadata>
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = logicalName + "id" },
                String("new_name", 100, true),
                Lookup("new_tenantid", "account", true)
            };
            if (month)
            {
                attributes.Add(String("new_monthkey", 7, true));
                attributes.Add(Integer("new_allowance", false));
                attributes.Add(Choice("new_quotastatus", [100000000, 100000001, 100000002, 100000003], false));
                attributes.Add(String("new_fence", 19, true));
                SetKey(metadata, "new_ak_quotamonth", ["new_monthkey", "new_tenantid"]);
            }
            else if (ledger)
            {
                attributes.Add(String("new_monthkey", 7, true));
                attributes.Add(Choice("new_entrytype", [100000000, 100000001, 100000002, 100000003, 100000004], true));
                attributes.Add(Integer("new_points", false));
                attributes.Add(String("new_retrykey", 100, true));
                attributes.Add(String("new_eventkey", 64, true));
                attributes.Add(String("new_operationhash", 64, true));
                attributes.Add(Lookup("new_channelid", "new_linechannel", true));
                attributes.Add(Choice("new_category", [100000000, 100000001], true));
                attributes.Add(Lookup("new_reservationid", "new_quotaledger", false));
                SetKey(metadata, "new_ak_quotaledger", ["new_entrytype", "new_retrykey"]);
                string[] eventKeyColumns = reverseLedgerEventKey
                    ? ["new_eventkey", "new_entrytype"]
                    : ["new_entrytype", "new_eventkey"];
                SetKey(metadata, "new_ak_quotaledger_eventtype", eventKeyColumns);
            }
            else
            {
                attributes.Add(Lookup("new_monthid", "new_quotamonth", true));
                attributes.Add(Choice("new_threshold", [100000000, 100000001], true));
                attributes.Add(String("new_operationid", 36, true));
                attributes.Add(Choice("new_status", [100000000, 100000001, 100000002, 100000003], true));
                attributes.Add(String("new_claimid", 36, false));
                attributes.Add(DateTime("new_claimuntil", false));
                attributes.Add(Integer("new_attemptcount", true));
                attributes.Add(String("new_lastfailurecode", 64, false));
                SetKey(metadata, "new_ak_quotaoutbox_threshold", ["new_tenantid", "new_monthid", "new_threshold"]);
            }
            Set(metadata, nameof(EntityMetadata.Attributes), attributes.ToArray());
            return metadata;
        }

        /// <summary>建立具有 Published index status 與精確屬性順序的合成 key。</summary>
        private static void SetKey(EntityMetadata metadata, string logicalName, string[] attributes)
        {
            var key = new EntityKeyMetadata { LogicalName = logicalName, KeyAttributes = attributes };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            var existing = metadata.Keys?.ToList() ?? [];
            existing.Add(key);
            Set(metadata, nameof(EntityMetadata.Keys), existing.ToArray());
        }

        /// <summary>建立指定長度及 RequiredLevel 的文字欄位。</summary>
        private static StringAttributeMetadata String(string name, int length, bool required) =>
            Required(new StringAttributeMetadata { LogicalName = name, MaxLength = length }, required);

        /// <summary>建立指定 lookup target 及 RequiredLevel 的關聯欄位。</summary>
        private static LookupAttributeMetadata Lookup(string name, string target, bool required) =>
            Required(new LookupAttributeMetadata { LogicalName = name, Targets = [target] }, required);

        /// <summary>建立 specified RequiredLevel 的 Whole Number 欄位。</summary>
        private static IntegerAttributeMetadata Integer(string name, bool required) =>
            Required(new IntegerAttributeMetadata { LogicalName = name }, required);

        /// <summary>建立具精確選項集合的 Published Choice 欄位。</summary>
        private static PicklistAttributeMetadata Choice(string name, int[] values, bool required)
        {
            var field = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
            foreach (int value in values)
                field.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
            return Required(field, required);
        }

        /// <summary>建立與 outbox claim until shape 相符的 UserLocal DateAndTime 欄位。</summary>
        private static DateTimeAttributeMetadata DateTime(string name, bool required) =>
            Required(new DateTimeAttributeMetadata
            {
                LogicalName = name,
                DateTimeBehavior = Microsoft.Xrm.Sdk.Metadata.DateTimeBehavior.UserLocal,
                Format = DateTimeFormat.DateAndTime
            }, required);

        /// <summary>使用 SDK metadata DTO 可寫入的 private setter 設定合成資料，不改產品 assembly metadata。</summary>
        private static T Required<T>(T field, bool required) where T : AttributeMetadata
        {
            Set(field, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None));
            return field;
        }

        /// <summary>只在合成測試建置 Published DTO 時使用反射，不在產品程式使用或讀取機密資料。</summary>
        private static void Set(object target, string name, object value) =>
            target.GetType().GetProperty(name)!.SetValue(target, value);

        /// <summary>回傳脫離合成儲存體的 Entity 副本，避免 SDK consumer 改動 fixture 原列。</summary>
        private static Entity Clone(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
            foreach (var (name, value) in row.Attributes) copy[name] = value;
            return copy;
        }

        /// <summary>讀取正確 entity reference，錯表或空 ID 都回空 GUID。</summary>
        private static Guid Reference(Entity row, string field, string target) =>
            row.GetAttributeValue<EntityReference>(field) is { LogicalName: var name, Id: var id } && name == target ? id : Guid.Empty;
    }

    /// <summary>不依主機時鐘的 immutable provider，固定產品月份並避免測試跨月波動。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
