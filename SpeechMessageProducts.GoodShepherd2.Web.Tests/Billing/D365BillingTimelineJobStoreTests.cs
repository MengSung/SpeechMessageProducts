/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G4-1 D365 durable F4 job adapter 的 Published gate、有限領取與 RowVersion lease CAS。
 * 主要流程：嚴格 SDK fake 提供固定 goodshepherd20 身分、合成帳期／工作列及當次 Published metadata，
 * 驗證到期 Pending 工作只在單一 ExecuteTransactionRequest 轉成 Processing、寫入隨機 owner／期限並遞增 claim 次數，
 * 逾期 Processing 可由新 owner 接手，且第八次 claim 耗盡時沿 CR-A-014 既有 Failed 四態保存 retry-limit，沒有擴增 Choice。
 * 非 D12 工作不能借用欠費／暫停租戶例外；ack 會重新比對持久原工作與 claim scope，阻擋跨教會偽造。
 * 租約 owner 是短命執行 fence，不是使用者／租戶授權。
 * 使用邊界與維護：測試不讀 User Secrets、不連 D365／SQL／F4、不建立付款或訊息；每案持有自己的 service、manager 與 lease。
 * 故障注入與斷言：Published metadata 缺 lease 欄時在 job 資料查詢前拒絕，並驗 fault 後 Dispose；正常 claim
 * 需用原 RowVersion CAS，若交易回覆遺失就拋例外而不以呼叫端狀態假定成功。最後確認租約歸零。
 * 這些 SDK 回放僅驗暫定映射，不代表 CR-A-014 已發布或 LiveGS2 實機通過。
 */
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>執行 D365BillingAuthority 的實際 lease／metadata／CAS 程式，資料只由本測試合成。</summary>
public sealed class D365BillingTimelineJobStoreTests
{
    private static readonly Guid Organization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly BillingCycleSnapshot CycleValue = CreateCycle();
    private static readonly Guid CycleId = CycleValue.Id;
    private static readonly Guid JobId = DeterministicGuid.Create("goodshepherd.billing.job", Church, CycleId,
        (int)BillingTimelineStage.Day5, Guid.Empty);

    /// <summary>到期 Pending 原工作一次以原 RowVersion 領取，寫入 owner、期限、次數並依原 GUID 讀回。</summary>
    [Fact]
    public async Task ClaimDueAsync_PendingJobUsesOwnerFenceAndRowVersionCas()
    {
        var cycle = Cycle();
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day5));
        var now = due.AddMinutes(1);
        var job = Job(cycle, BillingTimelineStage.Day5, due, attempts: 0, status: D365BillingAuthority.TimelineJobPending);
        var fixture = new Fixture(cycle, job);

        IReadOnlyList<BillingTimelineJobClaim> claims = await fixture.Authority.ClaimDueAsync(
            now, maximumCount: 8, leaseDuration: TimeSpan.FromMinutes(15), CancellationToken.None);

        var claim = Assert.Single(claims);
        Assert.Equal(JobId, claim.Intent.Id);
        Assert.Equal(Church, claim.Intent.Scope.TenantId);
        Assert.Equal(CycleId, claim.Intent.CycleId);
        Assert.Equal(BillingTimelineStage.Day5, claim.Intent.Stage);
        Assert.NotEqual(Guid.Empty, claim.LeaseOwner);
        Assert.Equal(1, claim.AttemptCount);
        Assert.Equal(now.AddMinutes(15), claim.LeaseExpiresAtUtc);
        Assert.Equal("row-2", claim.RowVersion);

        var request = Assert.Single(fixture.Transactions);
        var update = Assert.IsType<UpdateRequest>(Assert.Single(request.Requests));
        Assert.Equal(JobId, update.Target.Id);
        Assert.Equal("row-1", update.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.Parameters["ConcurrencyBehavior"]);
        Assert.Equal(D365BillingAuthority.TimelineJobProcessing,
            update.Target.GetAttributeValue<OptionSetValue>("new_status")?.Value);
        Assert.Equal(claim.LeaseOwner.ToString("D"), update.Target.GetAttributeValue<string>("new_claimoperationid"));
        Assert.Equal(1, update.Target.GetAttributeValue<int>("new_retrycount"));
        Assert.Equal(2, fixture.JobQueries.Count);
        Assert.Equal(2, fixture.PeriodQueries.Count);
        Assert.Single(fixture.Leases);
        fixture.Leases[0].Verify(lease => lease.Dispose(), Times.Once);
        fixture.Leases[0].Verify(lease => lease.MarkFaulted(), Times.Never);
    }

    /// <summary>D12 欠費核對工作須能重讀仍啟用的核定測試教會，否則付款恢復工作會被自身 lifecycle 擋住。</summary>
    [Fact]
    public async Task ClaimDueAsync_DelinquentTestTenantCanRunOnlyFromItsDueD12Job()
    {
        var cycle = Cycle();
        var stage = BillingTimelineStage.Day12;
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage));
        var now = due.AddMinutes(1);
        var job = Job(cycle, stage, due, attempts: 0, status: D365BillingAuthority.TimelineJobPending);
        var fixture = new Fixture(cycle, job, lifecycle: 100000007);

        IReadOnlyList<BillingTimelineJobClaim> claims = await fixture.Authority.ClaimDueAsync(
            now, maximumCount: 8, leaseDuration: TimeSpan.FromMinutes(15), CancellationToken.None);

        var claim = Assert.Single(claims);
        Assert.Equal(stage, claim.Intent.Stage);
        Assert.Equal(job.Id, claim.Intent.Id);
        Assert.Equal(100000007, fixture.Account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value);
    }

    /// <summary>前一主機租約已過期時，第二主機以原工作主鍵及 RowVersion 接手並產生新 owner fence。</summary>
    [Fact]
    public async Task ClaimDueAsync_ExpiredOwnerIsReplacedByNewLease()
    {
        var cycle = Cycle();
        var stage = BillingTimelineStage.Day5;
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage));
        var now = due.AddMinutes(1);
        var priorOwner = Guid.NewGuid();
        var job = Job(cycle, stage, due, attempts: 2, status: D365BillingAuthority.TimelineJobProcessing);
        job["new_claimoperationid"] = priorOwner.ToString("D");
        job["new_leaseexpireson"] = now.AddSeconds(-1).UtcDateTime;
        var fixture = new Fixture(cycle, job);

        var claim = Assert.Single(await fixture.Authority.ClaimDueAsync(
            now, maximumCount: 8, leaseDuration: TimeSpan.FromMinutes(15), CancellationToken.None));

        Assert.Equal(JobId, claim.Intent.Id);
        Assert.NotEqual(priorOwner, claim.LeaseOwner);
        Assert.Equal(3, claim.AttemptCount);
        Assert.Equal("row-1", Assert.Single(fixture.Transactions).Requests.OfType<UpdateRequest>().Single().Target.RowVersion);
        Assert.Equal(claim.LeaseOwner.ToString("D"), job.GetAttributeValue<string>("new_claimoperationid"));
        Assert.Equal(0, fixture.ActiveLeases);
    }

    /// <summary>第八次工作失敗已無自動重試次數，改為待人工核對並清除租約，不回傳可執行 claim。</summary>
    [Fact]
    public async Task ClaimDueAsync_ExhaustedRetryMovesJobToRequiresReview()
    {
        var cycle = Cycle();
        var stage = BillingTimelineStage.Day5;
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage));
        var job = Job(cycle, stage, due, attempts: D365BillingAuthority.MaximumTimelineJobAttempts,
            status: D365BillingAuthority.TimelineJobPending);
        var fixture = new Fixture(cycle, job);

        var claims = await fixture.Authority.ClaimDueAsync(due.AddMinutes(1), maximumCount: 8,
            leaseDuration: TimeSpan.FromMinutes(15), CancellationToken.None);

        Assert.Empty(claims);
        Assert.Equal(D365BillingAuthority.TimelineJobRequiresReview,
            job.GetAttributeValue<OptionSetValue>("new_status")?.Value);
        Assert.Equal("retry-limit", job.GetAttributeValue<string>("new_failurecode"));
        Assert.Null(job.GetAttributeValue<string>("new_claimoperationid"));
        Assert.Null(job.GetAttributeValue<DateTime?>("new_leaseexpireson"));
        Assert.Equal(8, job.GetAttributeValue<int>("new_retrycount"));
        var update = Assert.IsType<UpdateRequest>(Assert.Single(fixture.Transactions).Requests.Single());
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.Parameters["ConcurrencyBehavior"]);
        Assert.Equal(0, fixture.ActiveLeases);
    }

    /// <summary>欠費教會只可由到期 D12 工作進入恢復流程；其他帳務工作在 transaction 前拒絕。</summary>
    [Fact]
    public async Task ClaimDueAsync_DelinquentTenantRejectsNonD12Job()
    {
        var cycle = Cycle();
        var stage = BillingTimelineStage.Day5;
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage));
        var fixture = new Fixture(cycle,
            Job(cycle, stage, due, attempts: 0, status: D365BillingAuthority.TimelineJobPending), lifecycle: 100000007);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Authority.ClaimDueAsync(
            due.AddMinutes(1), maximumCount: 8, leaseDuration: TimeSpan.FromMinutes(15), CancellationToken.None));

        Assert.Empty(fixture.Transactions);
        Assert.Equal(0, fixture.ActiveLeases);
    }

    /// <summary>完成 ack 必須與 D365 原工作之完整教會／帳期／階段意圖相同，不能用偽造 claim 跨教會確認。</summary>
    [Fact]
    public async Task CompleteAsync_ForgedCrossTenantIntentCannotAcknowledgeOriginalJob()
    {
        var cycle = Cycle();
        var stage = BillingTimelineStage.Day5;
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage));
        var now = due.AddMinutes(1);
        var owner = Guid.NewGuid();
        var job = Job(cycle, stage, due, attempts: 1, status: D365BillingAuthority.TimelineJobProcessing);
        job["new_claimoperationid"] = owner.ToString("D");
        job["new_leaseexpireson"] = now.AddMinutes(10).UtcDateTime;
        var fixture = new Fixture(cycle, job);
        var forgedScope = new BillingTenantScope(Guid.NewGuid(), "Sinopac", "JesusTest");
        var forged = new BillingTimelineJobClaim(
            new BillingJobIntent(JobId, forgedScope, CycleId, stage, due), owner,
            now.AddMinutes(10), 1, job.RowVersion);

        bool completed = await fixture.Authority.CompleteAsync(forged, now, CancellationToken.None);

        Assert.False(completed);
        Assert.Empty(fixture.Transactions);
        Assert.Equal(D365BillingAuthority.TimelineJobProcessing,
            job.GetAttributeValue<OptionSetValue>("new_status")?.Value);
        Assert.Equal(0, fixture.ActiveLeases);
    }

    /// <summary>lease metadata 不完整時，必須在查詢工作列前拒絕並 fault／釋放唯一 SDK lease。</summary>
    [Fact]
    public async Task ClaimDueAsync_MissingLeaseMetadataFailsBeforeJobRows()
    {
        var cycle = Cycle();
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day5));
        var fixture = new Fixture(cycle, Job(cycle, BillingTimelineStage.Day5, due, 0,
            D365BillingAuthority.TimelineJobPending), omitLeaseUntil: true);

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => fixture.Authority.ClaimDueAsync(
            due.AddMinutes(1), 8, TimeSpan.FromMinutes(15), CancellationToken.None));

        Assert.Empty(fixture.JobQueries);
        Assert.Empty(fixture.Transactions);
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>建立與正式 Core 相同穩定帳期，時區只供合成 due 計算。</summary>
    private static BillingCycleSnapshot Cycle() => CycleValue;

    /// <summary>依正式 Core month ID 產生本 fixture 唯一帳期。</summary>
    private static BillingCycleSnapshot CreateCycle()
    {
        var scope = new BillingTenantScope(Church, "Sinopac", "JesusTest");
        var input = new BillingCycleInput(new BillingMonth(2026, 12), "trial-monthly-v1", 1,
            new SpeechMessage.Localization.Money(100m, "TWD"), "Asia/Taipei");
        var id = BillingCycleService.StableId(scope, input.Period);
        return new BillingCycleSnapshot(id, scope, input, id.ToString("N"));
    }

    /// <summary>建立具 deterministic GUID 與原始帳期／教會 Lookup 的持久 F4 工作列。</summary>
    private static Entity Job(BillingCycleSnapshot cycle, BillingTimelineStage stage, DateTimeOffset due,
        int attempts, int status)
    {
        Guid id = DeterministicGuid.Create("goodshepherd.billing.job", Church, CycleId, (int)stage, Guid.Empty);
        if (stage == BillingTimelineStage.Day5)
            Assert.Equal(JobId, id);
        return new Entity("new_gs2billingjob", id)
        {
            RowVersion = "row-1",
            ["new_name"] = "GS2BillingJob:" + id.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", Church),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", cycle.Id),
            ["new_jobkey"] = id.ToString("N"),
            ["new_stage"] = new OptionSetValue(Stage(stage)),
            ["new_dueon"] = due.UtcDateTime,
            ["new_status"] = new OptionSetValue(status),
            ["new_retrycount"] = attempts
        };
    }

    /// <summary>將合成 Core 階段映射到暫定 Published Choice 值。</summary>
    private static int Stage(BillingTimelineStage stage) => stage switch
    {
        BillingTimelineStage.Day1 => 100000000,
        BillingTimelineStage.Day5 => 100000001,
        BillingTimelineStage.Day8 => 100000002,
        BillingTimelineStage.Day11 => 100000003,
        BillingTimelineStage.Day12 => 100000004,
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    /// <summary>單案合成 SDK，保存唯一租約、帳期列、工作列及原子交易回放。</summary>
    private sealed class Fixture
    {
        internal List<Mock<IClientLease>> Leases { get; } = [];
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        internal List<QueryExpression> JobQueries { get; } = [];
        internal List<QueryExpression> PeriodQueries { get; } = [];
        internal int ActiveLeases => Leases.Count(lease => !lease.Invocations.Any(invocation =>
            invocation.Method.Name == nameof(IDisposable.Dispose)));
        internal Entity Account { get; }
        internal D365BillingAuthority Authority { get; }

        internal Fixture(BillingCycleSnapshot cycle, Entity job, bool omitLeaseUntil = false, int lifecycle = 100000003)
        {
            Entity period = CycleRow(cycle);
            Account = TestAccount(lifecycle);
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "account" => AccountMetadata(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingjob" => JobMetadata(omitLeaseUntil),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" => CycleMetadata(),
                ExecuteTransactionRequest transaction => Commit(transaction),
                _ => throw new InvalidOperationException("Unexpected synthetic SDK request.")
            });
            sdk.Setup(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(() => Account);
            sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase queryBase) =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                if (query.EntityName == "new_gs2billingjob")
                {
                    JobQueries.Add(query);
                    return new EntityCollection([job]);
                }
                if (query.EntityName == "new_billingperiod")
                {
                    PeriodQueries.Add(query);
                    return new EntityCollection([period]);
                }
                throw new InvalidOperationException("Unexpected synthetic query.");
            });

            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(value => value.Service).Returns(sdk.Object);
                lease.Setup(value => value.MarkFaulted());
                lease.Setup(value => value.Dispose());
                Leases.Add(lease);
                return lease.Object;
            });
            Authority = new D365BillingAuthority(manager.Object,
                new SchedulingOptions("GoodShepherd2", Organization,
                    "Server=synthetic.invalid;Database=GoodShepherd2;Integrated Security=true;Encrypt=true"),
                "Sinopac", "JesusTest");

            OrganizationResponse Commit(ExecuteTransactionRequest request)
            {
                Transactions.Add(request);
                foreach (var update in request.Requests.Cast<UpdateRequest>())
                {
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.Parameters["ConcurrencyBehavior"]);
                    foreach (var pair in update.Target.Attributes)
                        job[pair.Key] = pair.Value;
                    job.RowVersion = "row-2";
                }
                return new ExecuteTransactionResponse();
            }
        }

        /// <summary>建立含完整必填欄鍵與租約欄的 F4 metadata，可故意省略單一欄位。</summary>
        private static RetrieveEntityResponse JobMetadata(bool omitLeaseUntil)
        {
            var metadata = CreateEntityMetadata("new_gs2billingjob", "new_gs2billingjobid", "new_name", OwnershipTypes.OrganizationOwned);
            var fields = new List<AttributeMetadata>
            {
                RequiredString("new_name", 100), RequiredLookup("new_tenantid", "account"),
                RequiredLookup("new_billingperiodid", "new_billingperiod"), Lookup("new_contactid", "contact"),
                RequiredString("new_jobkey", 128), RequiredChoice("new_stage", 100000000, 100000001, 100000002, 100000003, 100000004),
                RequiredDate("new_dueon"), RequiredChoice("new_status", 100000000, 100000001, 100000002, 100000003),
                RequiredInteger("new_retrycount"), String("new_claimoperationid", 36), String("new_failurecode", 64),
                Lookup("new_channelid", "new_linechannel"), String("new_bindingversion", 64)
            };
            if (!omitLeaseUntil)
                fields.Add(UserLocalDate("new_leaseexpireson"));
            Set(metadata, nameof(EntityMetadata.Attributes), fields.ToArray());
            Set(metadata, nameof(EntityMetadata.Keys), new[] { ActiveKey("new_ak_gs2billingjob_jobkey", "new_jobkey") });
            return Response(metadata);
        }

        /// <summary>建立帳期 Published metadata 與 Active key，供工作意圖重算原時區截止點。</summary>
        private static RetrieveEntityResponse CycleMetadata()
        {
            var metadata = CreateEntityMetadata("new_billingperiod", "new_billingperiodid", "new_name", OwnershipTypes.OrganizationOwned);
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                RequiredString("new_name", 100), RequiredLookup("new_tenantid", "account"), RequiredString("new_periodkey", 7),
                String("new_plancode", 32), Integer("new_membercount"), Integer("new_amount"), String("new_currency", 3),
                RequiredDate("new_dueon"), RequiredString("new_timezoneid", 80), RequiredBigInt("new_businessversion"),
                RequiredBoolean("new_timelineopened"), Choice("new_periodstatus", 100000000, 100000001, 100000002, 100000003, 100000004, 100000005)
            });
            Set(metadata, nameof(EntityMetadata.Keys), new[] { ActiveKey("new_ak_billingperiod", "new_periodkey", "new_tenantid") });
            return Response(metadata);
        }

        /// <summary>建立固定租戶 Published 欄型。</summary>
        private static RetrieveEntityResponse AccountMetadata()
        {
            var metadata = new EntityMetadata { LogicalName = "account" };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "accountid");
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                String("new_product", 100), Choice("new_istenant", 100000000, 100000001),
                Choice("new_istesttenant", 100000000, 100000001), Choice("new_lifecyclestatus", 100000002, 100000003, 100000007, 100000008),
                State("statecode", 0, 1)
            });
            return Response(metadata);
        }

        /// <summary>建立同一固定測試教會帳期列。</summary>
        private static Entity CycleRow(BillingCycleSnapshot cycle) => new("new_billingperiod", cycle.Id)
        {
            RowVersion = "period-row-1",
            ["new_name"] = cycle.OrderNo,
            ["new_tenantid"] = new EntityReference("account", cycle.Scope.TenantId),
            ["new_periodkey"] = "2026-12",
            ["new_plancode"] = cycle.Input.PlanCode,
            ["new_membercount"] = cycle.Input.BillableContacts,
            ["new_amount"] = 100,
            ["new_currency"] = "TWD",
            ["new_dueon"] = D365BillingAuthority.BillingCycleDueAt(cycle),
            ["new_timezoneid"] = cycle.Input.TimeZoneId,
            ["new_periodstatus"] = new OptionSetValue(100000000),
            ["new_businessversion"] = 1L,
            ["new_timelineopened"] = true
        };

        /// <summary>核定測試教會帳戶的必要租戶與 lifecycle 值。</summary>
        private static Entity TestAccount(int lifecycle) => new("account", Church)
        {
            ["new_product"] = "GoodShepherd2", ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001), ["new_lifecyclestatus"] = new OptionSetValue(lifecycle),
            ["statecode"] = new OptionSetValue(0)
        };

        /// <summary>固定 WhoAmI 身分，避免 fake 以空 user 或空 business unit 冒充成功租約。</summary>
        private static WhoAmIResponse Identity() => new()
        {
            Results = { ["OrganizationId"] = Organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid() }
        };

        /// <summary>建立 RowVersion、Audit 與 OptimisticConcurrency 正式 metadata 容器。</summary>
        private static EntityMetadata CreateEntityMetadata(string name, string id, string primaryName, OwnershipTypes ownership)
        {
            var metadata = new EntityMetadata
            {
                LogicalName = name, OwnershipType = ownership, IsAuditEnabled = new BooleanManagedProperty(true)
            };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), id);
            Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), primaryName);
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            return metadata;
        }

        /// <summary>建立 RequiredLevel ApplicationRequired 的字串 metadata。</summary>
        private static StringAttributeMetadata RequiredString(string name, int length) => new()
        {
            LogicalName = name, MaxLength = length,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立選填字串 metadata。</summary>
        private static StringAttributeMetadata String(string name, int length) => new() { LogicalName = name, MaxLength = length };

        /// <summary>建立指向單一正式實體的必填 Lookup metadata。</summary>
        private static LookupAttributeMetadata RequiredLookup(string name, string target) => new()
        {
            LogicalName = name, Targets = [target],
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立選填 Lookup metadata。</summary>
        private static LookupAttributeMetadata Lookup(string name, string target) => new()
        {
            LogicalName = name, Targets = [target],
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
        };

        /// <summary>建立整數 metadata。</summary>
        private static IntegerAttributeMetadata Integer(string name) => new() { LogicalName = name };

        /// <summary>建立 ApplicationRequired 整數 metadata。</summary>
        private static IntegerAttributeMetadata RequiredInteger(string name) => new()
        {
            LogicalName = name,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立 Int64 業務版次 metadata。</summary>
        private static BigIntAttributeMetadata RequiredBigInt(string name) => new()
        {
            LogicalName = name,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立必填 Boolean metadata。</summary>
        private static BooleanAttributeMetadata RequiredBoolean(string name) => new()
        {
            LogicalName = name,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立 RequiredLevel ApplicationRequired UserLocal DateAndTime metadata。</summary>
        private static DateTimeAttributeMetadata RequiredDate(string name) => new()
        {
            LogicalName = name, Format = DateTimeFormat.DateAndTime, DateTimeBehavior = DateTimeBehavior.UserLocal,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
        };

        /// <summary>建立選填 UserLocal DateAndTime metadata。</summary>
        private static DateTimeAttributeMetadata UserLocalDate(string name) => new()
        {
            LogicalName = name, Format = DateTimeFormat.DateAndTime, DateTimeBehavior = DateTimeBehavior.UserLocal
        };

        /// <summary>建立包含精確選項值的 RequiredLevel Picklist metadata。</summary>
        private static PicklistAttributeMetadata RequiredChoice(string name, params int[] values)
        {
            var field = Choice(name, values);
            field.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
            return field;
        }

        /// <summary>建立選項值 metadata。</summary>
        private static PicklistAttributeMetadata Choice(string name, params int[] values)
        {
            var field = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
            foreach (var value in values) field.OptionSet.Options.Add(new OptionMetadata(
                new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
            return field;
        }

        /// <summary>建立標準 state metadata。</summary>
        private static StateAttributeMetadata State(string name, params int[] values)
        {
            var field = new StateAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
            foreach (var value in values) field.OptionSet.Options.Add(new OptionMetadata(
                new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
            return field;
        }

        /// <summary>建立具名 Active key metadata。</summary>
        private static EntityKeyMetadata ActiveKey(string name, params string[] fields)
        {
            var key = new EntityKeyMetadata { LogicalName = name, KeyAttributes = fields };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            return key;
        }

        /// <summary>包裝 metadata 回應。</summary>
        private static RetrieveEntityResponse Response(EntityMetadata metadata) => new() { Results = { ["EntityMetadata"] = metadata } };

        /// <summary>設定 SDK metadata getter-only property。</summary>
        private static void Set(object target, string name, object value) => target.GetType().GetProperty(name)!.SetValue(target, value);
    }
}
