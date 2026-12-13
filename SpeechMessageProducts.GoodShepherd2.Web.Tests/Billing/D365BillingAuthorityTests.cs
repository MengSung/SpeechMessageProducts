/*
 * 檔案整體說明
 * 目的與定位：驗證 G4-1 Dataverse 候選交易在權威欄位及 F4／F5 耐久契約不足時 fail closed，並驗證帳期 Create／同鍵讀回、D1 marker 與 durable F4 工作同交易、付款事件原子建列、唯一異常收據及既有 outbox 來源核對／ack。
 * D12 合成核對欠費投影的世代、同教會過濾與不完整資料拒絕，所有 SDK 替身均由單一案例持有。
 * D8／D11 重播原意圖並核對兩次拒絕時序，金額或幣別差異則驗原收據、雙列版本與異教會拒絕。
 * D5 合成排程另驗原鍵首次建立、回應遺失後重播及未開帳拒絕，全程無銀行傳輸。
 * 主要流程：以固定 goodshepherd20 組織、合成 account 與嚴格 SDK 替身執行實際 adapter，
 * 故障注入 Published account 租戶欄位缺失／錯型、獨立帳期 String(19) 業務版次缺失／錯型、付款事件 outbox 或 durable F4 工作儲存，並確認不完整欄位不會送出交易；另核對本人帳單雙次 F8、同教會 billing-contact 指派、帳期及付款嘗試投影、虛擬帳號、
 * F8 Tenant Read 聯絡人投影及其 Published metadata／Active key gate，並驗證 F5 收件人介面的權限、資料隔離和 fail-closed 邊界。
 * 使用邊界與不變條件：測試只使用候選 schema 欄位與合成主鍵，不連線 D365、LINE、銀行或 SQL。
 * 帳期案例以同一 Core 穩定主鍵和合成 Published metadata 故障驗 Create 後原鍵讀回且只有一次 Create；付款事件案例逐欄驗 `new_businessversion` 與系統 RowVersion 分離及原子交易拒絕不變。
 * 這些離線測試不代表 CR-A-014 欄鍵已發布或可在 LiveGS2 使用。
 * 失敗處理與資源生命週期：每個案例擁有 Strict IOrganizationService、manager 與 lease 替身；
 * 即使 delegate 失敗，仍斷言租約 fault／Dispose；只有來源 outbox、付款嘗試及帳期逐欄吻合後才允許單一 Dispatched CAS，
 * 本人帳單使用合成 D365 metadata／資料及假 F8 權限，決定性斷言是只發布已驗證帳期、同教會 Contact 與結果未知狀態，接受既有有界 ASCII 商戶單號、不讀虛擬帳號欄，並在返回前重查權限及釋放唯一 lease。
 * 候選付款 CAS 與 outbox Create 尚須完整 SDK 故障注入及 goodshepherd20 已發布讀回，才能證明可正式使用。
 */
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>保護帳務資料層在缺少耐久交易邊界時不發布部分寫入，並確保聯絡人唯讀資料只在 Published metadata 與 Active key 欄序吻合時查詢。</summary>
public sealed class D365BillingAuthorityTests
{
    private static readonly Guid Organization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly string[] BillingReadAttemptColumns =
    [
        "new_tenantid", "new_billingperiodid", "new_merchantorderno", "new_attemptno", "new_outcome"
    ];

    /// <summary>錯誤產品組織不得取得 lease，更不得依呼叫端提供的 scope 讀取另一個 D365 組織。</summary>
    [Fact]
    public async Task ExecuteAsync_WrongDeploymentOrganization_RejectsBeforeLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var authority = CreateAuthority(manager.Object, Guid.NewGuid());

        await Assert.ThrowsAsync<InvalidOperationException>(() => authority.ExecuteAsync(Scope(), _ => true,
            CancellationToken.None));

        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>outbox 讀取與確認都先驗固定 goodshepherd20 組態，錯誤組織不得先取得 SDK lease。</summary>
    [Fact]
    public async Task PaidEventOutbox_WrongDeployment_RejectsBeforeLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var authority = CreateAuthority(manager.Object, Guid.NewGuid());
        var message = PaidEvent();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authority.ReadAsync(message, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authority.MarkDispatchedAsync(message, CancellationToken.None));

        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// 租戶 account 的 Published metadata 缺失或型別漂移時，必須在讀取業務列前拒絕。
    /// 故障注入缺少實體、租戶旗標錯型或生命週期狀態錯型；決定性斷言是固定契約錯誤、零 account Retrieve 並釋放 lease。
    /// 本案例只使用合成 SDK 與短效 lease，不連線測試組織或建立資料。
    /// </summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("tenant-flag-type")]
    [InlineData("lifecycle-type")]
    public async Task ExecuteAsync_InvalidPublishedTenantShape_RejectsBeforeTenantRow(string fault)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is WhoAmIRequest ? Identity() :
                request is RetrieveEntityRequest metadataRequest && metadataRequest.LogicalName == "account"
                    ? TenantMetadata(fault) : throw new InvalidOperationException("Unexpected SDK request."));
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>()))
            .Throws(new InvalidOperationException("Tenant business row must not be read before metadata validation."));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            authority.ExecuteAsync(Scope(), _ => true, CancellationToken.None));

        sdk.Verify(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>
    /// 帳期列先進入交易候選後，缺少已發布付款事件 outbox 必須令整次 callback 中止；
    /// 決定性斷言是沒有送出 ExecuteTransactionRequest，且 lease 已 fault 並歸還。
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_MissingPaidEventOutbox_RejectsBeforeTransaction()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is WhoAmIRequest ? Identity() :
                request is RetrieveEntityRequest metadataRequest && metadataRequest.LogicalName == "account"
                    ? TenantMetadata() : throw new InvalidOperationException("Unexpected SDK request."));
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>()))
            .Returns(TestAccount());
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.StagePaidEvent(new BillingPaidEvent(Guid.NewGuid(), Church, Guid.NewGuid(),
                "GS2BILLINGORDER0001", 100m, "TWD", DateTimeOffset.UtcNow));
            return true;
        }, CancellationToken.None));

        sdk.Verify(value => value.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>
    /// 帳期 Active key 須依 goodshepherd20 已發布欄序 `(new_periodkey,new_tenantid)` 精確比對。
    /// 故障注入候選程式曾預期的相反欄序，決定性斷言是在任何資料列查詢或交易前拒絕；只用合成 metadata。
    /// </summary>
    [Fact]
    public void BillingCycleMetadata_CandidateKeyOrderDrift_RejectsBeforeRows()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is RetrieveEntityRequest metadata &&
                metadata.LogicalName == "new_billingperiod"
                    ? BillingCycleMetadataForTransaction(wrongKeyOrder: true)
                    : throw new InvalidOperationException("Unexpected SDK request."));

        Assert.Throws<BillingPersistenceContractException>(() =>
            D365BillingAuthority.RequirePublishedBillingCycleShape(sdk.Object));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>沒有可驗證的 F4 耐久 job storage 時，已暫存的帳期列不得單獨寫入。</summary>
    [Fact]
    public async Task ExecuteAsync_MissingF4JobStorage_RejectsBeforeTransaction()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is WhoAmIRequest ? Identity() :
                request is RetrieveEntityRequest metadataRequest && metadataRequest.LogicalName == "account"
                    ? TenantMetadata() : throw new InvalidOperationException("Unexpected SDK request."));
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>()))
            .Returns(TestAccount());
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);
        var intent = new BillingJobIntent(Guid.NewGuid(), Scope(), Guid.NewGuid(), BillingTimelineStage.Day5,
            DateTimeOffset.UtcNow.AddDays(5));

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.StageJob(intent);
            return true;
        }, CancellationToken.None));

        sdk.Verify(value => value.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>
    /// 已暫存 D1 marker 後，缺少 Published durable F4 工作實體仍須在 ExecuteTransactionRequest 前拒絕。
    /// 合成 SDK 故障注入缺表，決定性斷言是 zero writes、固定契約錯誤且 lease fault／Dispose 各一次。
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_MissingPublishedBillingJobEntity_RejectsTimelineBeforeTransaction()
    {
        var cycle = Cycle();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "account" => TenantMetadata(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" => BillingCycleMetadataForTransaction(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingjob" => new RetrieveEntityResponse(),
                _ => throw new InvalidOperationException("Unexpected SDK request.")
            });
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);
        var intent = new BillingJobIntent(Guid.NewGuid(), Scope(), cycle.Id, BillingTimelineStage.Day1,
            D365BillingAuthority.ToUtc(D365BillingAuthority.BillingCycleDueAt(cycle)),
            Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc"),
            Guid.Parse("12121212-1212-4212-8212-121212121212"), "account-v1:contact-v1");

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.CreateCycle(cycle);
            Assert.True(transaction.TryMarkTimelineOpened(cycle.Id));
            transaction.StageJob(intent);
            return true;
        }, CancellationToken.None));

        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>
    /// D1 marker 與五種帳期 F4 工作必須原子提交，避免 marker 成功但工作漏建，或工作重送而重複通知。
    /// Strict SDK 注入已發布的暫定工作表形狀並回傳交易後帳期；決定性斷言是 marker 已設為 true，且同一
    /// ExecuteTransactionRequest 只含帳期 Create 加五筆固定原鍵工作 Create。此測試不連線 D365 或 F4 worker。
    /// </summary>
    [Fact]
    public void TimelineOpening_D1MarkerAndFiveDurableJobsShareOneTransaction()
    {
        var cycle = Cycle();
        var contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var dueAt = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingCycleDueAt(cycle));
        BillingJobIntent[] intents =
        [
            new(DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id, (int)BillingTimelineStage.Day1, contactId),
                Scope(), cycle.Id, BillingTimelineStage.Day1, dueAt, contactId,
                Guid.Parse("12121212-1212-4212-8212-121212121212"), "account-v1:contact-v1"),
            new(DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id, (int)BillingTimelineStage.Day5, Guid.Empty),
                Scope(), cycle.Id, BillingTimelineStage.Day5, dueAt.AddDays(4)),
            new(DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id, (int)BillingTimelineStage.Day8, Guid.Empty),
                Scope(), cycle.Id, BillingTimelineStage.Day8, dueAt.AddDays(7)),
            new(DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id, (int)BillingTimelineStage.Day11, Guid.Empty),
                Scope(), cycle.Id, BillingTimelineStage.Day11, dueAt.AddDays(10)),
            new(DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id, (int)BillingTimelineStage.Day12, Guid.Empty),
                Scope(), cycle.Id, BillingTimelineStage.Day12, dueAt.AddDays(11))
        ];
        Entity? persisted = null;
        var persistedJobs = new List<Entity>();
        ExecuteTransactionRequest? submitted = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" => BillingCycleMetadataForTransaction(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingjob" => BillingJobMetadata(),
                ExecuteTransactionRequest transaction => CommitTimeline(transaction),
                _ => throw new InvalidOperationException("Unexpected SDK request.")
            });
        sdk.Setup(service => service.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>()))
            .Returns(() => persisted!);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                if (query.EntityName == "new_billingperiod")
                    return new EntityCollection(persisted is null ? [] : [persisted]);
                Assert.Equal("new_gs2billingjob", query.EntityName);
                var jobKeyCondition = query.Criteria.Conditions.SingleOrDefault(condition =>
                    condition.AttributeName == "new_jobkey");
                if (jobKeyCondition is null)
                    return new EntityCollection(persistedJobs.ToArray());
                string jobKey = jobKeyCondition.Values.Single().ToString()!;
                return new EntityCollection(persistedJobs.Where(job => job.GetAttributeValue<string>("new_jobkey") == jobKey).ToArray());
            });

        var transaction = new D365BillingTransaction(sdk.Object, Scope());
        transaction.CreateCycle(cycle);
        Assert.True(transaction.TryMarkTimelineOpened(cycle.Id));
        foreach (var intent in intents)
            transaction.StageJob(intent);
        transaction.Commit();

        Assert.NotNull(submitted);
        Assert.Equal(6, submitted!.Requests.Count);
        var billingPeriod = Assert.IsType<CreateRequest>(submitted.Requests[0]).Target;
        Assert.Equal("new_billingperiod", billingPeriod.LogicalName);
        Assert.True(billingPeriod.GetAttributeValue<bool>("new_timelineopened"));
        var savedJobs = submitted.Requests.Skip(1).Select(request => Assert.IsType<CreateRequest>(request).Target).ToArray();
        Assert.All(savedJobs, job => Assert.Equal("new_gs2billingjob", job.LogicalName));
        Assert.Equal(intents.Select(intent => intent.Id.ToString("N")).Order(),
            savedJobs.Select(job => job.GetAttributeValue<string>("new_jobkey")).Order());
        Assert.All(savedJobs, job => Assert.Equal(cycle.Id,
            job.GetAttributeValue<EntityReference>("new_billingperiodid")?.Id));
        var savedD1 = Assert.Single(savedJobs.Where(job => job.GetAttributeValue<OptionSetValue>("new_stage")?.Value == 100000000));
        Assert.Equal(Guid.Parse("12121212-1212-4212-8212-121212121212"),
            savedD1.GetAttributeValue<EntityReference>("new_channelid")?.Id);
        Assert.Equal("account-v1:contact-v1", savedD1.GetAttributeValue<string>("new_bindingversion"));
        var replay = new D365BillingTransaction(sdk.Object, Scope());
        Assert.False(replay.TryMarkTimelineOpened(cycle.Id));
        replay.Commit();
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);

        OrganizationResponse CommitTimeline(ExecuteTransactionRequest request)
        {
            submitted = request;
            var create = Assert.IsType<CreateRequest>(request.Requests[0]);
            persisted = new Entity(create.Target.LogicalName, create.Target.Id)
            {
                RowVersion = "timeline-row-1"
            };
            foreach (var pair in create.Target.Attributes)
                persisted[pair.Key] = pair.Value;
            foreach (var jobRequest in request.Requests.Skip(1).Cast<CreateRequest>())
            {
                var job = new Entity(jobRequest.Target.LogicalName, jobRequest.Target.Id)
                {
                    RowVersion = "job-row-1"
                };
                foreach (var pair in jobRequest.Target.Attributes)
                    job[pair.Key] = pair.Value;
                persistedJobs.Add(job);
            }
            return new ExecuteTransactionResponse();
        }
    }

    /// <summary>
    /// 既有帳期首次 D1 開帳必須用帳期原 RowVersion CAS，並與五個工作 Create 保持同一交易。
    /// 合成 SDK 保留既有帳期主鍵、月份及租戶後，只在交易成功時更新 marker；斷言 CAS 版本、工作數及交易後 marker 讀回。
    /// </summary>
    [Fact]
    public void TimelineOpening_ExistingCycleUsesRowVersionCasWithDurableJobs()
    {
        var cycle = Cycle();
        var contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var dueAt = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingCycleDueAt(cycle));
        var intents = new[]
        {
            TimelineIntent(cycle, BillingTimelineStage.Day1, dueAt, contactId),
            TimelineIntent(cycle, BillingTimelineStage.Day5, dueAt.AddDays(4)),
            TimelineIntent(cycle, BillingTimelineStage.Day8, dueAt.AddDays(7)),
            TimelineIntent(cycle, BillingTimelineStage.Day11, dueAt.AddDays(10)),
            TimelineIntent(cycle, BillingTimelineStage.Day12, dueAt.AddDays(11))
        };
        var persisted = BillingCycleEntity(cycle, timelineOpened: false);
        var persistedJobs = new List<Entity>();
        ExecuteTransactionRequest? submitted = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" => BillingCycleMetadataForTransaction(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingjob" => BillingJobMetadata(),
                ExecuteTransactionRequest transaction => CommitTimeline(transaction),
                _ => throw new InvalidOperationException("Unexpected SDK request.")
            });
        sdk.Setup(service => service.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>()))
            .Returns(() => persisted);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                if (query.EntityName == "new_billingperiod")
                    return new EntityCollection([persisted]);
                Assert.Equal("new_gs2billingjob", query.EntityName);
                string key = Assert.Single(query.Criteria.Conditions,
                    condition => condition.AttributeName == "new_jobkey").Values.Single().ToString()!;
                return new EntityCollection(persistedJobs.Where(job =>
                    job.GetAttributeValue<string>("new_jobkey") == key).ToArray());
            });

        var transaction = new D365BillingTransaction(sdk.Object, Scope());
        Assert.True(transaction.TryMarkTimelineOpened(cycle.Id));
        foreach (var intent in intents)
            transaction.StageJob(intent);
        transaction.Commit();

        var update = Assert.IsType<UpdateRequest>(submitted!.Requests[0]);
        Assert.Equal(cycle.Id, update.Target.Id);
        Assert.Equal("billing-row-7", update.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.Parameters["ConcurrencyBehavior"]);
        Assert.True(persisted.GetAttributeValue<bool>("new_timelineopened"));
        Assert.Equal(5, persistedJobs.Count);

        OrganizationResponse CommitTimeline(ExecuteTransactionRequest request)
        {
            submitted = request;
            persisted["new_timelineopened"] = true;
            foreach (var jobRequest in request.Requests.Skip(1).Cast<CreateRequest>())
            {
                var job = new Entity(jobRequest.Target.LogicalName, jobRequest.Target.Id) { RowVersion = "job-row-1" };
                foreach (var pair in jobRequest.Target.Attributes)
                    job[pair.Key] = pair.Value;
                persistedJobs.Add(job);
            }
            return new ExecuteTransactionResponse();
        }
    }

    /// <summary>帳期 metadata 缺少 CR-A-014 持久欄鍵時，Create 必須在 ExecuteTransactionRequest 前拒絕。</summary>
    [Fact]
    public async Task ExecuteAsync_CycleTimezoneCannotRoundTrip_RejectsBeforeTransaction()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is WhoAmIRequest ? Identity() :
                request is RetrieveEntityRequest metadataRequest && metadataRequest.LogicalName == "account"
                    ? TenantMetadata() : request is RetrieveEntityRequest cycleRequest &&
                        cycleRequest.LogicalName == "new_billingperiod"
                            ? new RetrieveEntityResponse() : throw new InvalidOperationException("Unexpected SDK request."));
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>()))
            .Returns(TestAccount());
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.CreateCycle(Cycle());
            return true;
        }, CancellationToken.None));

        sdk.Verify(value => value.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>CR-A-014 持久欄鍵未發布時，未完成操作須拒絕；付款查詢必須先走 metadata gate。</summary>
    [Fact]
    public void UnpublishedBillingTransactionMethods_FailClosedWithoutSdkRequests()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var transaction = new D365BillingTransaction(sdk.Object, Scope());
        var cycle = Cycle();
        var billId = cycle.Id;
        var operationId = Guid.NewGuid();
        var orderNo = cycle.OrderNo;
        var money = new SpeechMessage.Localization.Money(100m, "TWD");
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(_ => new RetrieveEntityResponse());
        Action[] refusedOperations =
        [
            () => transaction.FindOrder(orderNo),
            () => transaction.TryUpdateOrder(new BillingOrder(billId, Scope(), orderNo, money, 1), 1),
            () => transaction.StagePaidEvent(new BillingPaidEvent(operationId, Church, billId, orderNo,
                100m, "TWD", DateTimeOffset.UnixEpoch)),
            () => transaction.RecordIncident(new BillingIncident(operationId, Church, orderNo,
                BillingPaymentStatus.Unknown, "P", "P001", "合成未知結果"), alert: false),
            () => transaction.FindCycle(billId),
            () => transaction.CreateCycle(cycle),
            () => transaction.TryMarkTimelineOpened(billId),
            () => transaction.StageJob(new BillingJobIntent(operationId, Scope(), billId,
                BillingTimelineStage.Day5, DateTimeOffset.UnixEpoch.AddDays(5))),
            () => transaction.StageAttempt(new BillingAttemptIntent(operationId, Scope(), billId, orderNo,
                1, "REGULAR", DateTimeOffset.UnixEpoch.AddDays(30))),
            () => transaction.MarkUnpaidPeriod(cycle.Input.Period, billId),
            () => transaction.HasUnpaidDelinquency(),
            () => transaction.ReadDelinquency(),
            () => transaction.SaveDelinquency(new BillingDelinquencyState(null, 0, 1, BillingAccessStatus.Active))
        ];

        foreach (var operation in refusedOperations)
            Assert.Throws<BillingPersistenceContractException>(operation);

        Assert.False(transaction.IsAttemptTransportClosed(billId, 1));
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>異常收據依固定事件 ID Create 並讀回；同一事件重播只讀原列，不新增重複診斷。</summary>
    [Fact]
    public async Task BillingIncident_CreateAndReplay_UsesOriginalEventKeyOnce()
    {
        var incident = new BillingIncident(DeterministicGuid.Create("goodshepherd.billing.incident", Church, "Sinopac", "JesusTest",
            "GS2BILLINGORDER0001", (int)BillingPaymentStatus.Unknown, "F", "F123", "核對結果未知"), Church,
            "GS2BILLINGORDER0001", BillingPaymentStatus.Unknown, "F", "F123", "核對結果未知");
        Entity? persisted = null;
        int transactionCount = 0;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "account" => TenantMetadata(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingincident" => IncidentMetadata(),
                ExecuteTransactionRequest transaction => SaveIncident(transaction),
                _ => throw new InvalidOperationException("Unexpected synthetic SDK request.")
            });
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase queryBase) =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                Assert.Equal("new_gs2billingincident", query.EntityName);
                Assert.Equal(2, query.TopCount);
                return new EntityCollection(persisted is null ? [] : [persisted]);
            });

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        await authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.RecordIncident(incident, alert: true);
            return true;
        }, CancellationToken.None);
        await authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.RecordIncident(incident, alert: true);
            return true;
        }, CancellationToken.None);

        Assert.Equal(1, transactionCount);
        Assert.NotNull(persisted);
        Assert.Equal(incident.Id.ToString("D"), persisted!.GetAttributeValue<string>("new_eventid"));
        Assert.Equal(incident.TenantId, persisted.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
        Assert.Equal(incident.OrderNo, persisted.GetAttributeValue<string>("new_merchantorderno"));
        Assert.Equal(100000000, persisted.GetAttributeValue<OptionSetValue>("new_incidentstatus")?.Value);
        Assert.True(persisted.GetAttributeValue<bool?>("new_alertrequested"));
        Assert.Equal("核對結果未知", persisted.GetAttributeValue<string>("new_providermessage"));
        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => authority.ExecuteAsync(Scope(), transaction =>
        {
            transaction.RecordIncident(incident with { Description = "不同觀察" }, alert: true);
            return true;
        }, CancellationToken.None));
        Assert.Equal(1, transactionCount);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Exactly(3));

        OrganizationResponse SaveIncident(ExecuteTransactionRequest request)
        {
            transactionCount++;
            var create = Assert.IsType<CreateRequest>(Assert.Single(request.Requests));
            var target = Assert.IsType<Entity>(create.Target);
            Assert.Equal("new_gs2billingincident", target.LogicalName);
            persisted = new Entity(target.LogicalName, Guid.NewGuid());
            foreach (var attribute in target.Attributes)
                persisted[attribute.Key] = attribute.Value;
            return new ExecuteTransactionResponse();
        }
    }

    /// <summary>
    /// 以合成 D365 SDK 驗證 F4 原 claim owner、D1 原 Channel 及帳戶／Contact 綁定世代，並保證 F5 只在 lease 歸還後執行。
    /// 測試以過期 claim owner 與變更後的綁定世代注入授權失敗，另以符合快照的案例驗證成功；每案都斷言授權結果、delegate 呼叫狀態、lease Dispose，以及 WhoAmI、四種 Published metadata、四類投影查詢和四筆權威資料讀取的精確次數。
    /// Strict SDK 對未配置的操作直接失敗，避免測試把額外或未預期的資料存取誤認為成功；此測試不連線 D365 或呼叫 F5 外部服務。
    /// </summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("stale-owner")]
    [InlineData("changed-binding")]
    public async Task D1RecipientAuthority_RechecksOriginalOwnerChannelAndBinding(string scenario)
    {
        var cycle = Cycle();
        var contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var channelId = Guid.Parse("12121212-1212-4212-8212-121212121212");
        var owner = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
        var rowVersion = "account-v1:contact-v1";
        var due = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingCycleDueAt(cycle));
        var now = due.AddMinutes(2);
        var jobId = DeterministicGuid.Create("goodshepherd.billing.job", Church, cycle.Id,
            (int)BillingTimelineStage.Day1, contactId);
        var intent = new BillingJobIntent(jobId, Scope(), cycle.Id, BillingTimelineStage.Day1, due,
            contactId, channelId, rowVersion);
        var userId = "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var accountRow = CurrentChannelProjection(Church, channelId, rowVersion: "account-v1");
        var contactRow = new Entity("contact", contactId)
        {
            RowVersion = "contact-v1",
            ["new_lineid"] = userId,
            ["parentcustomerid"] = new EntityReference("account", Church),
            ["statecode"] = new OptionSetValue(0)
        };
        var job = new Entity("new_gs2billingjob", jobId)
        {
            RowVersion = "job-row-v1",
            ["new_name"] = "GS2BillingJob:" + jobId.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", Church),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", cycle.Id),
            ["new_contactid"] = new EntityReference("contact", contactId),
            ["new_jobkey"] = jobId.ToString("N"),
            ["new_stage"] = new OptionSetValue(100000000),
            ["new_dueon"] = due.UtcDateTime,
            ["new_status"] = new OptionSetValue(D365BillingAuthority.TimelineJobProcessing),
            ["new_retrycount"] = 1,
            ["new_claimoperationid"] = (scenario == "stale-owner" ? Guid.NewGuid() : owner).ToString("D"),
            ["new_leaseexpireson"] = now.AddMinutes(10).UtcDateTime,
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_bindingversion"] = scenario == "changed-binding" ? "account-v0:contact-v0" : rowVersion
        };

        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request => request switch
        {
            WhoAmIRequest => Identity(),
            RetrieveEntityRequest metadata when metadata.LogicalName == "account" => TenantMetadata(),
            RetrieveEntityRequest metadata when metadata.LogicalName == "new_gs2billingjob" => BillingJobMetadata(),
            RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" => BillingCycleMetadataForTransaction(),
            RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingcontact" =>
                BillingContactMetadata(EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid"),
            _ => throw new InvalidOperationException("Unexpected synthetic metadata request.")
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(queryBase =>
        {
            var query = Assert.IsType<QueryExpression>(queryBase);
            if (query.EntityName == "account") return new EntityCollection([accountRow]);
            if (query.EntityName == "new_billingcontact") return new EntityCollection([BillingContactRow(contactId, Church)]);
            Assert.Equal("contact", query.EntityName);
            return new EntityCollection(query.LinkEntities.Count == 0
                ? [contactRow]
                : [CurrentChannelContactProjection(contactRow, channelId)]);
        });
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>())).Returns(contactRow);
        sdk.Setup(service => service.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>()))
            .Returns(BillingCycleEntity(cycle, timelineOpened: true));
        sdk.Setup(service => service.Retrieve("new_gs2billingjob", jobId, It.IsAny<ColumnSet>())).Returns(job);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        var released = false;
        lease.Setup(value => value.Dispose()).Callback(() => released = true);
        lease.Setup(value => value.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var deployment = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var billing = CreateAuthority(manager.Object, Organization);
        var channels = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", "1234", ""));
        var authority = new D365BillingD1RecipientAuthority(manager.Object, deployment, billing, channels,
            new FixedClock(now));
        bool delivered = false;

        var outcome = await authority.WithCurrentRecipientAsync(new JobScope("GoodShepherd2", Organization, Church),
            intent, owner, (proof, ct) =>
            {
                Assert.True(released);
                Assert.Equal(owner.ToString("D"), job.GetAttributeValue<string>("new_claimoperationid"));
                Assert.Equal(channelId, proof.Contact.ChannelId);
                Assert.Equal(rowVersion, proof.BindingVersion);
                Assert.Equal(now.AddMinutes(1), proof.AuthorizedUntilUtc);
                ct.ThrowIfCancellationRequested();
                delivered = true;
                return Task.FromResult(BillingD1DeliveryOutcome.Accepted);
            }, CancellationToken.None);

        Assert.Equal(scenario == "valid" ? BillingD1DeliveryOutcome.Accepted : BillingD1DeliveryOutcome.NotAuthorized, outcome);
        Assert.Equal(scenario == "valid", delivered);
        Assert.True(released);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        sdk.Verify(value => value.Execute(It.Is<OrganizationRequest>(request => request.GetType() == typeof(WhoAmIRequest))), Times.Once);
        sdk.Verify(value => value.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(RetrieveEntityRequest) && ((RetrieveEntityRequest)request).LogicalName == "account")), Times.Once);
        sdk.Verify(value => value.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(RetrieveEntityRequest) && ((RetrieveEntityRequest)request).LogicalName == "new_billingcontact")), Times.Once);
        sdk.Verify(value => value.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(RetrieveEntityRequest) && ((RetrieveEntityRequest)request).LogicalName == "new_billingperiod")), Times.Once);
        sdk.Verify(value => value.Execute(It.Is<OrganizationRequest>(request =>
            request.GetType() == typeof(RetrieveEntityRequest) && ((RetrieveEntityRequest)request).LogicalName == "new_gs2billingjob")), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "account")), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "new_billingcontact")), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "contact" && ((QueryExpression)query).LinkEntities.Count == 0)), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "contact" && ((QueryExpression)query).LinkEntities.Count == 1)), Times.Once);
        sdk.Verify(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>()), Times.Once);
        sdk.Verify(value => value.Retrieve("contact", contactId, It.IsAny<ColumnSet>()), Times.Once);
        sdk.Verify(value => value.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>()), Times.Once);
        sdk.Verify(value => value.Retrieve("new_gs2billingjob", jobId, It.IsAny<ColumnSet>()), Times.Once);
    }

    /// <summary>沒有已配置的測試 Channel 權威時不取得 lease，也不呼叫 F5 委派。</summary>
    [Fact]
    public async Task D1RecipientAuthority_MissingFence_ReturnsUnavailableWithoutDelivery()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var deployment = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=synthetic;Integrated Security=true;Encrypt=true");
        var authority = new D365BillingD1RecipientAuthority(manager.Object, deployment,
            CreateAuthority(manager.Object, Organization), channels: null, TimeProvider.System);
        var delivered = false;
        var intent = new BillingJobIntent(Guid.NewGuid(), Scope(), Guid.NewGuid(), BillingTimelineStage.Day1,
            DateTimeOffset.UtcNow.AddMinutes(-1), Guid.NewGuid(), Guid.NewGuid(), "synthetic-binding-v1");

        var outcome = await authority.WithCurrentRecipientAsync(new JobScope("GoodShepherd2", Organization, Church),
            intent, Guid.NewGuid(), (_, _) =>
            {
                delivered = true;
                return Task.FromResult(BillingD1DeliveryOutcome.Accepted);
            }, CancellationToken.None);

        Assert.Equal(BillingD1DeliveryOutcome.Unavailable, outcome);
        Assert.False(delivered);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>以已發布三態收據以外的明確拒絕驗證原付款列 CAS。重播不得再次寫入，讀回異動或跨教會則必須中止。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rejection_UsesOriginalAttemptCasAndChecksReadback(bool corrupt)
    {
        var message = PaidEvent();
        var attempt = PaidAttemptForTransaction(message, Guid.NewGuid());
        var period = BillingPeriodForTransaction(message);
        var incident = new BillingIncident(DeterministicGuid.Create("goodshepherd.billing.incident", Church, "Sinopac", "JesusTest",
            message.OrderNumber, (int)BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕"), Church,
            message.OrderNumber, BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentattempt")))
            .Returns(() => PaymentAttemptMetadataForTransaction());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(() => BillingPeriodMetadataForTransaction());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(() => new EntityCollection([attempt]));
        sdk.Setup(s => s.Retrieve("new_billingperiod", period.Id, It.IsAny<ColumnSet>())).Returns(period);
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var update = Assert.IsType<UpdateRequest>(Assert.Single(((ExecuteTransactionRequest)request).Requests));
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(attempt.Id, update.Target.Id);
            Assert.Equal("attempt-rv1", update.Target.RowVersion);
            Assert.Equal(100000001, update.Target.GetAttributeValue<OptionSetValue>("new_outcome").Value);
            foreach (var field in update.Target.Attributes)
                attempt[field.Key] = field.Value;
            if (corrupt)
                attempt["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
            return new ExecuteTransactionResponse();
        });
        sdk.Setup(s => s.Retrieve("new_paymentattempt", attempt.Id, It.IsAny<ColumnSet>())).Returns(() => attempt);

        var transaction = new D365BillingTransaction(sdk.Object, Scope());
        Assert.Equal(BillingPaymentStatus.Unknown, transaction.FindOrder(message.OrderNumber)?.Status);
        // 以同一筆合成原單注入在途、跨序及不相符的結束時點，確保只有同序已結束能放行。
        Assert.False(transaction.IsAttemptTransportClosed(message.BillId, 1));
        attempt["new_transportstate"] = new OptionSetValue(100000002);
        attempt["new_attemptedon"] = DateTime.UtcNow.AddMinutes(-5);
        attempt["new_transportclosedon"] = DateTime.UtcNow.AddMinutes(-10);
        Assert.False(transaction.IsAttemptTransportClosed(message.BillId, 1));
        attempt["new_transportclosedon"] = DateTime.UtcNow.AddMinutes(-1);
        Assert.False(transaction.IsAttemptTransportClosed(message.BillId, 2));
        Assert.False(transaction.IsAttemptTransportClosed(Guid.NewGuid(), 1));
        Assert.True(transaction.IsAttemptTransportClosed(message.BillId, 1));
        transaction.RecordIncident(incident, false);
        if (corrupt)
            Assert.Throws<BillingPersistenceContractException>(transaction.Commit);
        else
        {
            transaction.Commit();
            var replay = new D365BillingTransaction(sdk.Object, Scope());
            Assert.Equal(BillingPaymentStatus.KnownRejected, replay.FindOrder(message.OrderNumber)?.Status);
            replay.RecordIncident(incident, false);
            replay.Commit();
        }
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>以嚴格合成 F10 驗證只查本教會已保存金額，缺幣別與未驗簽不能入帳，錯誤環境不得查詢。</summary>
    [Theory]
    [InlineData("Sandbox", true, null, BillingProviderOutcome.Unknown)]
    [InlineData("Sandbox", true, "TWD", BillingProviderOutcome.Paid)]
    [InlineData("Sandbox", true, "TWD", BillingProviderOutcome.Unknown, true)]
    [InlineData("Sandbox", false, "TWD", BillingProviderOutcome.Unknown)]
    [InlineData("Production", true, "TWD", BillingProviderOutcome.Unknown)]
    public async Task BillingOriginalQuery_VerifiesScopeAndCurrency(string environment, bool verified,
        string? currency, BillingProviderOutcome expected, bool error = false)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = Organization.ToString("D"),
            ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
            ["Payment:Profiles:JesusTest:Environment"] = environment,
            ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = Scope().MerchantId,
            ["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/QPay.WebAPI/api"
        }).Build();
        using var owner = (IDisposable)settings;
        var original = new BillingOrder(Guid.NewGuid(), Scope(), "GS2BILLINGORDER0001",
            new SpeechMessage.Localization.Money(100, "TWD"), 1);
        var transaction = new Mock<IBillingTransaction>(MockBehavior.Strict);
        transaction.SetupGet(t => t.Scope).Returns(Scope());
        transaction.Setup(t => t.FindOrder(original.OrderNo)).Returns(original);
        var authority = new Mock<IBillingAuthority>(MockBehavior.Strict);
        authority.Setup(a => a.ExecuteAsync(Scope(), It.IsAny<Func<IBillingTransaction, BillingOrder?>>(),
            It.IsAny<CancellationToken>())).Returns((BillingTenantScope _, Func<IBillingTransaction, BillingOrder?> read,
                CancellationToken _) => Task.FromResult(read(transaction.Object)));
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var request = new PaymentMerchantOrderQueryRequest("JesusTest", original.OrderNo, "C", original.Due);
        gateway.Setup(g => g.QueryByMerchantOrderAsync(request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(verified, "1C400",
                error ? new PaymentError { Kind = PaymentErrorKind.RequestInvalid } : PaymentError.None)
                { VerifiedCurrency = currency });
        var query = new D365BillingOrderQuery(authority.Object, gateway.Object, settings);
        var result = await query.QueryOriginalAsync(Scope(), original.OrderNo, CancellationToken.None);
        Assert.Equal(expected, result.Outcome);
        gateway.Verify(g => g.QueryByMerchantOrderAsync(request, It.IsAny<CancellationToken>()),
            environment == "Sandbox" ? Times.Once() : Times.Never());
    }

    /// <summary>尚未配置經核定 F10 原單查詢時只能回未知，且不呼叫外部支付供應商。</summary>
    [Fact]
    public async Task QueryOriginal_WithoutVerifiedGateway_ReturnsUnknown()
    {
        var query = new D365BillingOrderQuery();

        var evidence = await query.QueryOriginalAsync(Scope(), "GS2BILLINGORDER0001", CancellationToken.None);

        Assert.Equal(BillingProviderOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.SignatureVerified);
        Assert.False(evidence.CorrelationVerified);
        Assert.Null(evidence.Amount);
        Assert.Null(evidence.Currency);
    }

    /// <summary>未配置本人帳單 F8 policy 時先拒絕讀取，並確認原單查證仍不會繞過未完成的權威契約。</summary>
    [Fact]
    public async Task BillingReadStore_MissingF8PolicyRejectsBeforePublishingData()
    {
        var store = new D365BillingReadStore();
        var actor = Actor();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            store.ReadMineAsync(actor, CancellationToken.None));
        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            store.ReconcileOriginalAsync(actor, Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.ReadMineAsync(actor, new CancellationToken(canceled: true)));
    }

    /// <summary>
    /// 驗證本人帳單讀取只在兩次 F8 Tenant Read、固定 goodshepherd20 組織、Published 欄位及同教會啟用 Contact 全部相符後發布。
    /// 合成 SDK 回傳單一帳期與零付款嘗試，故障注入以「未知」帳期狀態保護付款判定；決定性斷言檢查本教會投影、未推定成功、F8 重查兩次及唯一 lease 確實 Dispose。
    /// 測試不連 D365、銀行或 LINE，假服務與 lease 由本測試擁有並在結束時釋放。
    /// </summary>
    [Fact]
    public async Task BillingReadStore_RequiresCurrentF8AndPublishesOnlyVerifiedTenantProjection()
    {
        var actor = Actor();
        var billId = Guid.Parse("abababab-abab-4bab-8bab-abababababab");
        var contact = new Entity("contact", actor.ContactId)
        {
            ["parentcustomerid"] = new EntityReference("account", actor.TenantId),
            ["statecode"] = new OptionSetValue(0)
        };
        var period = new Entity("new_billingperiod", billId)
        {
            ["new_tenantid"] = new EntityReference("account", actor.TenantId),
            ["new_periodkey"] = "2026-12",
            ["new_amount"] = 100,
            ["new_currency"] = "TWD",
            ["new_dueon"] = new DateTime(2026, 12, 31, 16, 0, 0, DateTimeKind.Utc),
            ["new_timezoneid"] = "Asia/Taipei",
            ["new_periodstatus"] = new OptionSetValue(100000000)
        };
        var attempt = new Entity("new_paymentattempt",
            Guid.Parse("acacacac-acac-4cac-8cac-acacacacacac"))
        {
            ["new_tenantid"] = new EntityReference("account", actor.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", billId),
            ["new_attemptno"] = 1,
            ["new_merchantorderno"] = "GS2BILLINGORDER0001",
            ["new_outcome"] = new OptionSetValue(100000003)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "account" => TenantMetadata(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingcontact" =>
                    BillingContactMetadata(EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid"),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" =>
                    BillingCycleMetadataForTransaction(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_paymentattempt" =>
                    PaymentAttemptMetadataForTransaction(),
                _ => throw new InvalidOperationException("Unexpected synthetic metadata request.")
            });
        sdk.Setup(service => service.Retrieve("account", actor.TenantId, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.Retrieve("contact", actor.ContactId, It.IsAny<ColumnSet>())).Returns(contact);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                return query.EntityName switch
                {
                    "new_billingcontact" => new EntityCollection([BillingContactRow(actor.ContactId, actor.TenantId)]),
                    "new_billingperiod" => new EntityCollection([period]),
                    "new_paymentattempt" => new EntityCollection([attempt]),
                    _ => throw new InvalidOperationException("Unexpected synthetic billing query.")
                };
            });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        lease.Setup(value => value.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(value => value.AuthorizeAsync(actor, "billing.account.read", AccessOperation.Read,
                new DataScope(actor.TenantId, null, null), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "Synthetic"));
        var deployment = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var store = new D365BillingReadStore(manager.Object, deployment, policy.Object);

        var result = await store.ReadMineAsync(actor, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(billId, result.BillId);
        Assert.Equal(actor.TenantId, result.TenantId);
        Assert.Equal(actor.ContactId, result.ContactId);
        Assert.Equal(new DateOnly(2027, 1, 1), result.DueDate);
        Assert.Equal("Unknown", result.Status);
        Assert.False(result.CanUseVirtualAccount);
        policy.Verify(value => value.AuthorizeAsync(actor, "billing.account.read", AccessOperation.Read,
            new DataScope(actor.TenantId, null, null), It.IsAny<CancellationToken>()), Times.Exactly(2));
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "new_billingperiod" &&
            ((QueryExpression)query).Criteria.Conditions.Any(condition =>
                condition.AttributeName == "new_tenantid" && condition.Values.Contains(actor.TenantId)))), Times.Once);
        sdk.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            ((QueryExpression)query).EntityName == "new_paymentattempt" &&
            ((QueryExpression)query).ColumnSet.Columns.SequenceEqual(BillingReadAttemptColumns) &&
            ((QueryExpression)query).Criteria.Conditions.Any(condition =>
                condition.AttributeName == "new_billingperiodid" && condition.Values.Contains(billId)))), Times.Once);

        // 同一原單依序注入未知、明確拒絕、過期及在途狀態，每次讀取必須重驗授權及最新傳輸狀態。
        var accounts = new D365VirtualAccountBilling(store);
        attempt["new_transportstate"] = new OptionSetValue(100000002);
        attempt["new_transportclosedon"] = DateTime.UtcNow.AddHours(-1);
        attempt["new_virtualbankcode"] = "807";
        attempt["new_virtualaccount"] = "00000000001234";
        attempt["new_virtualaccountexpireson"] = DateTime.UtcNow.AddHours(1);
        period["new_periodstatus"] = new OptionSetValue(100000003);
        Assert.Null(await accounts.ReadOriginalAsync(actor, billId, CancellationToken.None));
        attempt["new_outcome"] = new OptionSetValue(100000001);
        Assert.Null(await accounts.ReadOriginalAsync(actor, billId, CancellationToken.None));
        attempt["new_attemptedon"] = DateTime.UtcNow.AddHours(-2);
        var account = await accounts.ReadOriginalAsync(actor, billId, CancellationToken.None);
        Assert.NotNull(account);
        Assert.Equal("00000000001234", account.Account);
        Assert.Equal(actor.ContactId, account.ContactId);
        Assert.Equal(actor.TenantId, account.TenantId);
        Assert.DoesNotContain(account.Account, account.ToString(), StringComparison.Ordinal);
        attempt["new_virtualaccountexpireson"] = DateTime.UtcNow.AddMinutes(-1);
        Assert.Null(await accounts.ReadOriginalAsync(actor, billId, CancellationToken.None));
        attempt["new_virtualaccountexpireson"] = DateTime.UtcNow.AddMinutes(1);
        attempt["new_transportstate"] = new OptionSetValue(100000001);
        Assert.Null(await accounts.ReadOriginalAsync(actor, billId, CancellationToken.None));
        lease.Verify(value => value.Dispose(), Times.Exactly(6));
    }

    /// <summary>沒有原帳單、本人授權與有效期讀回時，不建立或回傳虛擬帳號。</summary>
    [Fact]
    public async Task VirtualAccountBilling_IncompleteReadbackContract_RejectsBeforeReturningAccount()
    {
        var store = new D365VirtualAccountBilling();

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            store.ReadOriginalAsync(Actor(), Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.ReadOriginalAsync(Actor(), Guid.NewGuid(), new CancellationToken(canceled: true)));
    }

    /// <summary>未讀回 F8 專用 feature 與範圍時拒絕讀寫帳務聯絡人，不以 Contact 資料替代授權。</summary>
    [Fact]
    public async Task BillingContactAdministration_MissingF8Authority_DeniesAndRejectsDirectAccess()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var administration = new D365BillingContactAdministration(CreateAuthority(manager.Object, Organization));
        var actor = Actor();

        Assert.False(await administration.CanReadAsync(actor, CancellationToken.None));
        Assert.False(await administration.CanEditAsync(actor, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            administration.ReadAsync(actor, CancellationToken.None));
        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            administration.SaveAsync(actor, [Guid.NewGuid()], CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            administration.CanReadAsync(actor, new CancellationToken(canceled: true)));
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// F8 必須明確授予同教會 Tenant Read，且固定 goodshepherd20 account Published metadata 與帳務聯絡人 Active key 都符合後，資料 adapter 才能回傳正式 Contact 主鍵及同次讀回姓名。
    /// 合成 SDK 只提供 WhoAmI、account／帳務聯絡人 metadata、同教會帳戶列、聯絡人投影與 Contact 欄位；決定性斷言是 adapter 回傳單筆 detached projection、存取政策只授權一次，且 SDK lease 確實歸還。
    /// 測試不連線 D365，也不保留跨測試的 Entity、身份或租約。
    /// </summary>
    [Fact]
    public async Task BillingContactAdministration_TenantF8Read_ReturnsDetachedSameTenantProjection()
    {
        Guid contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var actor = Actor();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "account" => TenantMetadata(),
                _ => throw new InvalidOperationException("Unexpected SDK request.")
            });
        SetupBillingContactMetadata(sdk, EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid");
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase _) => new EntityCollection([BillingContactRow(contactId, Church)]));
        sdk.Setup(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", contactId)
            {
                ["parentcustomerid"] = new EntityReference("account", Church),
                ["statecode"] = new OptionSetValue(0),
                ["fullname"] = "測試帳務聯絡人"
            });

        int released = 0;
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose()).Callback(() => released++);
        lease.Setup(value => value.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);

        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(value => value.AuthorizeAsync(actor, "billing.contacts", AccessOperation.Read,
                new DataScope(Church, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var administration = new D365BillingContactAdministration(CreateAuthority(manager.Object, Organization), policy.Object);

        var result = await administration.ReadAsync(actor, CancellationToken.None);

        var row = Assert.Single(result);
        Assert.Equal(contactId, row.ContactId);
        Assert.Equal(Church, row.TenantId);
        Assert.Equal("測試帳務聯絡人", row.DisplayName);
        policy.Verify(value => value.AuthorizeAsync(actor, "billing.contacts", AccessOperation.Read,
            new DataScope(Church, null, null), CancellationToken.None), Times.Once);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        Assert.Equal(1, released);
    }

    /// <summary>F8 Allow 若只有 Self 範圍，不能讀取全教會帳務聯絡人集合，也不得開啟 D365 lease。</summary>
    [Fact]
    public async Task BillingContactAdministration_SelfF8Read_DeniesBeforeD365Lease()
    {
        var actor = Actor();
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(value => value.AuthorizeAsync(actor, "billing.contacts", AccessOperation.Read,
                new DataScope(Church, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Self, "Allowed"));
        var administration = new D365BillingContactAdministration(CreateAuthority(manager.Object, Organization), policy.Object);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            administration.ReadAsync(actor, CancellationToken.None));

        policy.Verify(value => value.AuthorizeAsync(actor, "billing.contacts", AccessOperation.Read,
            new DataScope(Church, null, null), CancellationToken.None), Times.Once);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// 已發布帳務聯絡人欄鍵必須符合新鮮 goodshepherd20 讀回的 Active 順序。
    /// 故障注入 Pending key 與反序欄位；決定性斷言是任何資料列查詢前以固定契約錯誤拒絕。
    /// SDK 與 metadata 均由本測試擁有，不連線 D365，也不持有需跨案例清理的資源。
    /// </summary>
    [Theory]
    [InlineData(EntityKeyIndexStatus.Pending, "new_contactid", "new_tenantid")]
    [InlineData(EntityKeyIndexStatus.Active, "new_tenantid", "new_contactid")]
    public void ReadBillingContacts_UnpublishedOrDriftedActiveKey_FailsBeforeRows(
        EntityKeyIndexStatus keyStatus, string firstKeyField, string secondKeyField)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupBillingContactMetadata(sdk, keyStatus, firstKeyField, secondKeyField);
        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        Assert.Throws<BillingPersistenceContractException>(() => transaction.ReadBillingContacts());

        sdk.Verify(service => service.Execute(It.IsAny<RetrieveEntityRequest>()), Times.Once);
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
    }

    /// <summary>
    /// 驗證已發布帳務聯絡人 Lookup 只投影同教會、仍啟用且具穩定主鍵的 Contact。
    /// 故障注入使用跨教會 Contact；決定性斷言為整批拒絕，而非把越界聯絡人從結果中靜默移除。
    /// 測試僅持有嚴格 SDK mock，無連線、背景工作或需額外清理的資源。
    /// </summary>
    [Fact]
    public void ReadBillingContacts_CrossTenantContact_FailsClosed()
    {
        var contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var otherTenantId = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupBillingContactMetadata(sdk, EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid");
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase _) => new EntityCollection(new List<Entity>
            {
                BillingContactRow(contactId, Church)
            }));
        sdk.Setup(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", contactId)
            {
                ["parentcustomerid"] = new EntityReference("account", otherTenantId),
                ["statecode"] = new OptionSetValue(0)
            });
        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        Assert.Throws<InvalidOperationException>(() => transaction.ReadBillingContacts());

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        sdk.Verify(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>()), Times.Once);
    }

    /// <summary>
    /// 已發布帳務聯絡人及 Contact 欄位一致時，只發布該教會的啟用 Contact 主鍵。
    /// 嚴格 SDK 替身核對查詢範圍；投影不包含 SDK Entity 或名稱等額外個資。
    /// 案例只使用記憶體物件，沒有外部連線、背景工作或跨測試保留狀態。
    /// </summary>
    [Fact]
    public void ReadBillingContacts_ValidSameTenantContact_ReturnsDetachedIdentity()
    {
        var contactId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupBillingContactMetadata(sdk, EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid");
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase queryBase) =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                Assert.Equal("new_billingcontact", query.EntityName);
                Assert.Equal(4, query.TopCount);
                Assert.Contains(query.Criteria.Conditions, condition =>
                    condition.AttributeName == "new_tenantid" && condition.Values.Contains(Church));
                Assert.Contains(query.Criteria.Conditions, condition =>
                    condition.AttributeName == "statecode" && condition.Values.Contains(0));
                return new EntityCollection(new List<Entity> { BillingContactRow(contactId, Church) });
            });
        sdk.Setup(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", contactId)
            {
                ["parentcustomerid"] = new EntityReference("account", Church),
                ["statecode"] = new OptionSetValue(0),
                ["fullname"] = "測試帳務聯絡人"
            });
        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        var contacts = transaction.ReadBillingContacts();

        var contact = Assert.Single(contacts);
        Assert.Equal(new BillingContact(Church, contactId, IsBillingContact: true, IsActive: true)
        {
            DisplayName = "測試帳務聯絡人"
        }, contact);
        Assert.Equal("測試帳務聯絡人", contact.DisplayName);
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        sdk.Verify(service => service.Retrieve("contact", contactId, It.IsAny<ColumnSet>()), Times.Once);
    }

    /// <summary>
    /// 帳務聯絡人集合上限為三；以四筆 SDK 回應故障注入超量，確認 adapter 不截斷或發布部分名單。
    /// 測試只建立案例本地 Entity 集合，不保留共享狀態或外部資源。
    /// </summary>
    [Fact]
    public void ReadBillingContacts_MoreThanThreeRows_RejectsWholeProjection()
    {
        var rows = Enumerable.Range(1, 4)
            .Select(index => BillingContactRow(Guid.NewGuid(), Church, index))
            .ToList();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupBillingContactMetadata(sdk, EntityKeyIndexStatus.Active, "new_contactid", "new_tenantid");
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase _) => new EntityCollection(rows));
        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        Assert.Throws<InvalidOperationException>(() => transaction.ReadBillingContacts());

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        sdk.Verify(service => service.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
    }

    /// <summary>
    /// outbox、原商戶單對應的付款嘗試與原帳期三者完全相符時，才接受事件投遞讀回。
    /// 合成 SDK 逐筆回傳不同 owner Entity，決定性斷言是方法完成且原付款嘗試查詢以完整商戶單號為條件。
    /// 測試不建立 Host、lease 或外部連線。
    /// </summary>
    [Fact]
    public void VerifyOutboxContents_MatchesOriginalAttemptAndBillingPeriod()
    {
        var message = PaidEvent();
        var attempt = PaidAttempt(message);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(query =>
            {
                var lookup = Assert.IsType<QueryExpression>(query);
                Assert.Equal("new_paymentattempt", lookup.EntityName);
                Assert.Equal(2, lookup.TopCount);
                Assert.Contains(lookup.Criteria.Conditions, condition =>
                    condition.AttributeName == "new_merchantorderno" &&
                    Equals(condition.Values.Single(), message.OrderNumber));
                return new EntityCollection(new List<Entity> { attempt });
            });
        sdk.Setup(service => service.Retrieve("new_billingperiod", message.BillId, It.IsAny<ColumnSet>()))
            .Returns(PaidPeriod(message));

        D365BillingAuthority.VerifyOutboxContents(sdk.Object, PaidOutboxRow(message, attempt.Id), message);

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        sdk.Verify(service => service.Retrieve("new_billingperiod", message.BillId, It.IsAny<ColumnSet>()), Times.Once);
    }

    /// <summary>
    /// 保護 G4-1 已付款事件 outbox 的新列形狀，確保事件、教會、帳期及原付款嘗試均使用穩定主鍵，
    /// 且建立時處於 Pending。小數 TWD 金額和空付款嘗試主鍵必須在任何 SDK 寫入前拒絕。
    /// 測試只組合本案例持有的不可變事件與 Entity，不建立連線、背景工作或跨測試狀態。
    /// </summary>
    [Fact]
    public void CreatePaidOutboxRequest_UsesOriginalEventAndPendingState()
    {
        var message = PaidEvent();
        var attemptId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");

        var request = D365BillingAuthority.CreatePaidOutboxRequest(message, attemptId);

        Assert.Equal("new_gs2billingeventoutbox", request.Target.LogicalName);
        Assert.Equal(message.EventId.ToString("D"), request.Target.GetAttributeValue<string>("new_eventid"));
        Assert.Equal(new EntityReference("account", message.TenantId),
            request.Target.GetAttributeValue<EntityReference>("new_tenantid"));
        Assert.Equal(new EntityReference("new_billingperiod", message.BillId),
            request.Target.GetAttributeValue<EntityReference>("new_billingperiodid"));
        Assert.Equal(new EntityReference("new_paymentattempt", attemptId),
            request.Target.GetAttributeValue<EntityReference>("new_paymentattemptid"));
        Assert.Equal(100, request.Target.GetAttributeValue<int>("new_amount"));
        Assert.Equal("TWD", request.Target.GetAttributeValue<string>("new_currency"));
        Assert.Equal(message.PaidAtUtc.UtcDateTime,
            request.Target.GetAttributeValue<DateTime>("new_paidon"));
        Assert.Equal(D365BillingAuthority.PaidOutboxPending,
            request.Target.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value);
        Assert.Equal(message.EventId.ToString("N"), request.Target.GetAttributeValue<string>("new_name"));
    }

    /// <summary>outbox 只接受能由已發布 Whole Number 欄位無損保存的金額與正式付款嘗試主鍵。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreatePaidOutboxRequest_InvalidIdentityOrFractionalAmount_Rejects(bool emptyAttempt)
    {
        var message = PaidEvent() with { Amount = emptyAttempt ? 100m : 100.5m };

        Assert.Throws<BillingPersistenceContractException>(() =>
            D365BillingAuthority.CreatePaidOutboxRequest(message, emptyAttempt ? Guid.Empty : Guid.NewGuid()));
    }

    /// <summary>
    /// 保護 G4-1 新帳期 Create 投影使用同一穩定帳期 GUID、教會／月份唯一鍵、整數金額、原 IANA 時區、
    /// UserLocal 到期時間及初始業務版次。決定性斷言會逐欄檢查實際 SDK CreateRequest。
    /// 這是純 Entity 建構測試，不連線 D365 或建立外部資源。
    /// </summary>
    [Fact]
    public void CreateBillingPeriodRequest_PersistsImmutablePeriodAndSeparateBusinessVersion()
    {
        var cycle = Cycle();

        var request = D365BillingAuthority.CreateBillingPeriodRequest(cycle);

        Assert.Equal("new_billingperiod", request.Target.LogicalName);
        Assert.Equal(cycle.Id, request.Target.Id);
        Assert.Equal(cycle.Id.ToString("N"), request.Target.GetAttributeValue<string>("new_name"));
        Assert.Equal("2026-12", request.Target.GetAttributeValue<string>("new_periodkey"));
        Assert.Equal(cycle.Input.TimeZoneId, request.Target.GetAttributeValue<string>("new_timezoneid"));
        Assert.Equal(100, request.Target.GetAttributeValue<int>("new_amount"));
        Assert.Equal("TWD", request.Target.GetAttributeValue<string>("new_currency"));
        Assert.Equal("0000000000000000001", request.Target.GetAttributeValue<string>("new_businessversion"));
        Assert.Equal(DateTimeKind.Utc, request.Target.GetAttributeValue<DateTime>("new_dueon").Kind);
    }

    /// <summary>Whole Number 帳期金額不能截斷小數；無損保存失敗時 CreateRequest 不得產生。</summary>
    [Fact]
    public void CreateBillingPeriodRequest_FractionalAmount_RejectsWithoutLoss()
    {
        var cycle = Cycle() with
        {
            Input = Cycle().Input with { Due = new SpeechMessage.Localization.Money(100.5m, "TWD") }
        };

        Assert.Throws<BillingPersistenceContractException>(() =>
            D365BillingAuthority.CreateBillingPeriodRequest(cycle));
    }

    /// <summary>
    /// 保護單一教會月份帳期的跨程序冪等 Create／讀回。合成 SDK 首輪回零列，原子 Create 後回同一主鍵，
    /// 重送只讀回該列且不再建立第二張帳單。故障注入只由測試案例持有的 SDK Entity 狀態模擬，
    /// 並逐筆核對月鍵、IANA 時區、UTC 到期時間、業務版次及帳期狀態；不連 D365、銀行、LINE 或 SQL。
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_BillingCycleCreateAndReplay_UsesOneOriginalIdempotentRow()
    {
        var cycle = Cycle();
        Entity? persisted = null;
        var transactionCount = 0;
        OrganizationResponse CommitCycle(ExecuteTransactionRequest commit)
        {
            transactionCount++;
            Assert.Single(commit.Requests);
            var create = Assert.IsType<CreateRequest>(commit.Requests.Single());
            Assert.Equal(cycle.Id, create.Target.Id);
            Assert.Equal("2026-12", create.Target.GetAttributeValue<string>("new_periodkey"));
            var row = new Entity(create.Target.LogicalName, create.Target.Id) { RowVersion = "cycle-rv1" };
            foreach (var attribute in create.Target.Attributes)
                row[attribute.Key] = attribute.Value;
            persisted = row;
            return new ExecuteTransactionResponse();
        }
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "account" => TenantMetadata(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "new_billingperiod" => BillingCycleMetadataForTransaction(),
                ExecuteTransactionRequest commit => CommitCycle(commit),
                _ => throw new InvalidOperationException("Unexpected organization request.")
            });
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                Assert.Equal("new_billingperiod", query.EntityName);
                Assert.Equal(2, query.TopCount);
                Assert.Contains(query.Criteria.Conditions, condition =>
                    condition.AttributeName == "new_billingperiodid" && condition.Values.Contains(cycle.Id));
                Assert.DoesNotContain(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid");
                return new EntityCollection(persisted is null ? [] : [persisted]);
            });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        var created = await authority.ExecuteAsync(Scope(), transaction =>
        {
            var existing = transaction.FindCycle(cycle.Id);
            Assert.Null(existing);
            transaction.CreateCycle(cycle);
            return cycle;
        }, CancellationToken.None);
        var replayed = await authority.ExecuteAsync(Scope(), transaction => transaction.FindCycle(cycle.Id),
            CancellationToken.None);

        Assert.Equal(cycle, created);
        Assert.Equal(cycle, replayed);
        Assert.Equal(1, transactionCount);
        Assert.Equal(DateTimeKind.Utc, persisted?.GetAttributeValue<DateTime>("new_dueon").Kind);
        Assert.Equal("0000000000000000001", persisted?.GetAttributeValue<string>("new_businessversion"));
        Assert.Equal("Asia/Taipei", persisted?.GetAttributeValue<string>("new_timezoneid"));
        Assert.Equal(new OptionSetValue(100000000), persisted?.GetAttributeValue<OptionSetValue>("new_periodstatus"));
        persisted!["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            authority.ExecuteAsync(Scope(), transaction => transaction.FindCycle(cycle.Id), CancellationToken.None));
        sdk.Verify(service => service.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Exactly(3));
    }

    /// <summary>
    /// 保護已驗付款入帳的交易原子性。合成 SDK 先讀回同教會原付款嘗試與帳期，再接受唯一的三請求交易，
    /// 並在交易後讀回 Pending outbox、成功付款嘗試及已付款帳期。決定性斷言是兩個 RowVersion CAS 更新和
    /// EventId 唯一 Create 位於同一 ExecuteTransactionRequest，回傳失敗時任何一列都不會先送出。
    /// 測試僅以 Strict SDK／lease 替身模擬 goodshepherd20，不連線 D365、銀行、LINE 或 SQL。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_PaidEvent_StagesRowVersionCasAndOutboxInOneTransaction(bool failCommit)
    {
        var message = PaidEvent();
        var attemptId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
        var attempt = PaidAttemptForTransaction(message, attemptId);
        var period = BillingPeriodForTransaction(message);
        Entity? outbox = null;
        ExecuteTransactionRequest? submitted = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => Identity(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "account" => TenantMetadata(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "new_paymentattempt" =>
                    PaymentAttemptMetadataForTransaction(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "new_billingperiod" =>
                    BillingPeriodMetadataForTransaction(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == D365BillingAuthority.PaidOutboxEntity =>
                    PaidOutboxMetadataForTransaction(),
                ExecuteTransactionRequest transactionRequest => CommitSyntheticBillingTransaction(
                    transactionRequest, attempt, period, message, attemptId, failCommit,
                    value => outbox = value, value => submitted = value),
                _ => throw new InvalidOperationException("Unexpected organization request.")
            });
        sdk.Setup(service => service.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(TestAccount());
        sdk.Setup(service => service.Retrieve("new_billingperiod", message.BillId, It.IsAny<ColumnSet>()))
            .Returns(() => period);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                return query.EntityName switch
                {
                    "new_paymentattempt" => new EntityCollection([attempt]),
                    D365BillingAuthority.PaidOutboxEntity when outbox is not null => new EntityCollection([outbox]),
                    _ => throw new InvalidOperationException("The requested billing source row is unavailable.")
                };
            });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);

        Func<IBillingTransaction, bool> applyPayment = transaction =>
        {
            var found = transaction.FindOrder(message.OrderNumber);
            Assert.True(found.HasValue);
            var order = found.Value;
            Assert.Equal(8L, order.Version);
            Assert.True(transaction.TryUpdateOrder(order with
            {
                Status = BillingPaymentStatus.Paid,
                Version = order.Version + 1
            }, order.Version));
            transaction.StagePaidEvent(message);
            return true;
        };

        if (failCommit)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                authority.ExecuteAsync(Scope(), applyPayment, CancellationToken.None));

            Assert.Null(outbox);
            Assert.Null(submitted);
            Assert.Equal(100000001, period.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value);
            Assert.Equal(100000002, attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value);
            lease.Verify(value => value.MarkFaulted(), Times.Once);
            lease.Verify(value => value.Dispose(), Times.Once);
            return;
        }

        var completed = await authority.ExecuteAsync(Scope(), applyPayment, CancellationToken.None);

        Assert.True(completed);
        Assert.NotNull(submitted);
        Assert.Equal(3, submitted!.Requests.Count);
        Assert.Equal(2, submitted.Requests.OfType<UpdateRequest>().Count());
        Assert.Single(submitted.Requests.OfType<CreateRequest>().Where(request =>
            request.Target.LogicalName == D365BillingAuthority.PaidOutboxEntity));
        Assert.Equal("new_eventid", Assert.IsType<CreateRequest>(submitted.Requests[2]).Target.Attributes.Keys
            .Single(name => name == "new_eventid"));
        Assert.Equal(message.EventId.ToString("D"), outbox?.GetAttributeValue<string>("new_eventid"));
        Assert.Equal(D365BillingAuthority.PaidOutboxPending,
            outbox?.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value);
        Assert.Equal(100000000, attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value);
        Assert.Equal(100000002, period.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>
    /// 保護 BillingOrder.Version 與 Dataverse 系統版本欄位分離。缺少 CR-A-014 的必填 String(19)，
    /// 或同名欄位被錯設為 Whole Number 時，必須在付款資料列查詢前拒絕。
    /// 故障注入只改合成 Published metadata，並以 Strict SDK 驗證沒有資料列讀取。
    /// </summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-type")]
    public void FindOrder_MissingIndependentBusinessVersion_RejectsBeforeRows(string fault)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "new_paymentattempt" =>
                    PaymentAttemptMetadataForTransaction(),
                RetrieveEntityRequest metadataRequest when metadataRequest.LogicalName == "new_billingperiod" =>
                    BillingPeriodMetadataForTransaction(fault),
                _ => throw new InvalidOperationException("Unexpected metadata request.")
            });
        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        Assert.Throws<BillingPersistenceContractException>(() => transaction.FindOrder(PaidEvent().OrderNumber));

        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        sdk.Verify(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
    }

    /// <summary>
    /// 商戶訂單號是跨教會唯一索引。查詢先只按該唯一鍵讀回，再驗證教會歸屬，避免把其他教會占用的原單誤當不存在。
    /// 故障注入以同訂單號及不同教會的付款列回覆；決定性斷言是 adapter 拒絕原單、沒有讀帳期，且查詢沒有教會篩選。
    /// 測試只使用合成 Published metadata 與 SDK 替身，不建立資料或連線 D365。
    /// </summary>
    [Fact]
    public void FindOrder_CrossTenantMerchantOrderConflict_FailsClosedByGlobalKey()
    {
        var message = PaidEvent();
        var foreignAttempt = PaidAttempt(message, "attempt-tenant");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_paymentattempt" =>
                    PaymentAttemptMetadataForTransaction(),
                RetrieveEntityRequest metadata when metadata.LogicalName == "new_billingperiod" =>
                    BillingPeriodMetadataForTransaction(),
                _ => throw new InvalidOperationException("Unexpected metadata request.")
            });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                Assert.Equal("new_paymentattempt", query.EntityName);
                Assert.Equal(2, query.TopCount);
                Assert.Collection(query.Criteria.Conditions,
                    condition =>
                    {
                        Assert.Equal("new_merchantorderno", condition.AttributeName);
                        Assert.Equal(message.OrderNumber, condition.Values.Single());
                    });
                return new EntityCollection([foreignAttempt]);
            });
        sdk.Setup(service => service.Retrieve("new_billingperiod", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Throws(new InvalidOperationException("A foreign original order must be rejected before reading its cycle."));

        var transaction = new D365BillingTransaction(sdk.Object, Scope());

        Assert.Throws<BillingPersistenceContractException>(() => transaction.FindOrder(message.OrderNumber));

        sdk.Verify(service => service.Retrieve("new_billingperiod", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
    }

    /// <summary>
    /// 對付款嘗試及帳期的教會、帳期、商戶單、成功狀態、金額、幣別與入帳時間逐一注入衝突。
    /// 任一來源不吻合都必須在 publisher 前拒絕，不得讓 outbox 自己宣稱的 Lookup 重新歸屬付款。
    /// </summary>
    [Theory]
    [InlineData("outbox-attempt")]
    [InlineData("attempt-tenant")]
    [InlineData("attempt-bill")]
    [InlineData("attempt-order")]
    [InlineData("attempt-outcome")]
    [InlineData("period-tenant")]
    [InlineData("period-status")]
    [InlineData("period-amount")]
    [InlineData("period-currency")]
    [InlineData("period-paidon")]
    public void VerifyOutboxContents_SourceMismatch_Rejects(string fault)
    {
        var message = PaidEvent();
        var attempt = PaidAttempt(message, fault);
        var paidPeriod = PaidPeriod(message, fault);
        var linkedAttemptId = fault == "outbox-attempt" ? Guid.NewGuid() : attempt.Id;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { attempt }));
        sdk.Setup(service => service.Retrieve("new_billingperiod", message.BillId, It.IsAny<ColumnSet>()))
            .Returns(paidPeriod);

        Assert.Throws<BillingPersistenceContractException>(() =>
            D365BillingAuthority.VerifyOutboxContents(sdk.Object, PaidOutboxRow(message, linkedAttemptId), message));
    }

    /// <summary>模擬 ExecuteTransactionRequest 原子提交，並在回傳前更新案例本地付款及 outbox 投影。</summary>
    private static ExecuteTransactionResponse CommitSyntheticBillingTransaction(ExecuteTransactionRequest request,
        Entity attempt, Entity period, BillingPaidEvent message, Guid attemptId, bool failCommit,
        Action<Entity> setOutbox, Action<ExecuteTransactionRequest> setSubmitted)
    {
        Assert.Equal(3, request.Requests.Count);
        var periodUpdate = Assert.IsType<UpdateRequest>(request.Requests[0]);
        var attemptUpdate = Assert.IsType<UpdateRequest>(request.Requests[1]);
        var outboxCreate = Assert.IsType<CreateRequest>(request.Requests[2]);
        Assert.Equal("period-rv1", periodUpdate.Target.RowVersion);
        Assert.Equal("attempt-rv1", attemptUpdate.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches,
            periodUpdate.Parameters["ConcurrencyBehavior"]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches,
            attemptUpdate.Parameters["ConcurrencyBehavior"]);
        Assert.Equal("0000000000000000009", periodUpdate.Target.GetAttributeValue<string>("new_businessversion"));
        Assert.Equal(attemptId, outboxCreate.Target.GetAttributeValue<EntityReference>("new_paymentattemptid")?.Id);
        Assert.Equal(message.EventId.ToString("D"), outboxCreate.Target.GetAttributeValue<string>("new_eventid"));

        if (failCommit)
            throw new InvalidOperationException("The synthetic atomic billing transaction was rejected.");

        period["new_periodstatus"] = new OptionSetValue(100000002);
        period["new_paidon"] = message.PaidAtUtc.UtcDateTime;
        period.RowVersion = "period-rv2";
        attempt["new_outcome"] = new OptionSetValue(100000000);
        attempt.RowVersion = "attempt-rv2";
        var persistedOutbox = new Entity(D365BillingAuthority.PaidOutboxEntity,
            Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff"))
        {
            RowVersion = "outbox-rv1"
        };
        foreach (var attribute in outboxCreate.Target.Attributes)
            persistedOutbox[attribute.Key] = attribute.Value;
        setOutbox(persistedOutbox);
        setSubmitted(request);
        return new ExecuteTransactionResponse();
    }

    /// <summary>建立同教會、同商戶單的合成付款嘗試，初始仍為未知並帶可用 RowVersion。</summary>
    private static Entity PaidAttemptForTransaction(BillingPaidEvent message, Guid attemptId) =>
        new("new_paymentattempt", attemptId)
        {
            RowVersion = "attempt-rv1",
            ["new_name"] = "測試付款嘗試",
            ["new_merchantorderno"] = message.OrderNumber,
            ["new_tenantid"] = new EntityReference("account", message.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", message.BillId),
            ["new_attemptno"] = 1,
            ["new_outcome"] = new OptionSetValue(100000002)
        };

    /// <summary>建立原帳期投影；成功付款只可從已出帳狀態推進並保存同一 UTC 入帳時間。</summary>
    private static Entity BillingPeriodForTransaction(BillingPaidEvent message) =>
        new("new_billingperiod", message.BillId)
        {
            RowVersion = "period-rv1",
            ["versionnumber"] = 1L,
            ["new_businessversion"] = "0000000000000000008",
            ["new_tenantid"] = new EntityReference("account", message.TenantId),
            ["new_amount"] = 100,
            ["new_currency"] = "TWD",
            ["new_periodstatus"] = new OptionSetValue(100000001)
        };

    /// <summary>
    /// 模擬銀行已驗明確拒絕且送出結束，核對同原單兩次 CAS 更新與遺失回覆後的時槽讀回。
    /// 無發布欄、傳輸未結束或舊第二序缺證明時，禁止重試與新增付款列。
    /// </summary>
    [Theory]
    [InlineData("normal")]
    [InlineData("legacy")]
    [InlineData("open")]
    [InlineData("missing")]
    [InlineData("lost")]
    [InlineData("foreign")]
    [InlineData("settlement")]
    [InlineData("skip8")]
    [InlineData("rejected")]
    public void RetryProof_OriginalRowAndSlotSurviveReplay(string fault)
    {
        var cycle = Cycle();
        var period = BillingCycleEntity(cycle, true);
        period["new_periodstatus"] = new OptionSetValue(100000001);
        period["new_businessversion"] = D365BillingAuthority.FormatD19(2);
        var message = new BillingPaidEvent(Guid.NewGuid(), Church, cycle.Id, cycle.OrderNo, 100m, "TWD", DateTimeOffset.UtcNow);
        var attempt = PaidAttemptForTransaction(message, Guid.NewGuid());
        var incident = new BillingIncident(DeterministicGuid.Create("goodshepherd.billing.incident", Church, "Sinopac", "JesusTest",
            cycle.OrderNo, (int)BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕"), Church,
            cycle.OrderNo, BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentattempt")))
            .Returns(PaymentAttemptMetadataForTransaction(fault != "missing"));
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(BillingCycleMetadataForTransaction());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(q =>
            new EntityCollection([((QueryExpression)q).EntityName == "new_paymentattempt" ? attempt : period]));
        sdk.Setup(s => s.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>())).Returns(period);
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var writes = ((ExecuteTransactionRequest)request).Requests;
            Assert.Equal(2, writes.Count);
            foreach (var change in writes)
            {
                var update = Assert.IsType<UpdateRequest>(change);
                var row = update.Target.Id == attempt.Id ? attempt : period;
                Assert.Equal(row.Id, update.Target.Id);
                Assert.Equal(row.RowVersion, update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                foreach (var field in update.Target.Attributes)
                {
                    if (field.Value is null) row.Attributes.Remove(field.Key);
                    else row[field.Key] = field.Value;
                }
            }
            if (fault == "lost") throw new TimeoutException();
            return new ExecuteTransactionResponse();
        });
        if (fault == "legacy") attempt["new_attemptno"] = 2;
        if (fault == "rejected")
        {
            attempt["new_outcome"] = new OptionSetValue(100000001);
            attempt["new_providerstatus"] = incident.StatusText;
            attempt["new_providercode"] = incident.Code;
            attempt["new_providermessage"] = incident.Description;
        }
        foreach (int day in new[] { 8, 11 })
        {
            if (day == 8 && fault == "skip8")
                continue;
            attempt["new_transportstate"] = new OptionSetValue(fault == "open" ? 100000001 : 100000002);
            attempt["new_attemptedon"] = DateTime.UtcNow.AddMinutes(day == 8 ? -20 : -10);
            attempt["new_transportclosedon"] = DateTime.UtcNow.AddMinutes(day == 8 ? -15 : -1);
            var tx = new D365BillingTransaction(sdk.Object, Scope(), settlementOnly: fault == "settlement");
            var order = tx.FindScheduledOrder(cycle);
            tx.RecordIncident(incident, false);
            var next = order with
            {
                Version = order.Version + 1, Attempts = order.Attempts + 1,
                LastAttemptDay = day, Status = BillingPaymentStatus.Unknown
            };
            if (fault is "open" or "missing" or "legacy" or "settlement")
            {
                Assert.Throws<BillingPersistenceContractException>(() => tx.TryUpdateOrder(next, order.Version));
                sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
                return;
            }
            Assert.True(tx.TryUpdateOrder(next, order.Version));
            var id = DeterministicGuid.Create("goodshepherd.billing.attempt", Church, cycle.Id, next.Attempts);
            var cutoff = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day12));
            tx.StageAttempt(new BillingAttemptIntent(id, Scope(), cycle.Id, cycle.OrderNo, next.Attempts, "REGULAR", cutoff));
            if (fault == "lost") Assert.Throws<TimeoutException>(tx.Commit);
            else tx.Commit();
            Assert.Equal(next, new D365BillingTransaction(sdk.Object, Scope()).FindScheduledOrder(cycle));
            Assert.Equal(100000000, attempt.GetAttributeValue<OptionSetValue>("new_transportstate").Value);
            Assert.Contains("R01", attempt.GetAttributeValue<string>("new_retryhistory"), StringComparison.Ordinal);
            Assert.False(attempt.Contains("new_transportclosedon"));
            if (fault == "foreign")
            {
                attempt["new_retryhistory"] = attempt.GetAttributeValue<string>("new_retryhistory")
                    .Replace(id.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
                Assert.Throws<BillingPersistenceContractException>(() =>
                    new D365BillingTransaction(sdk.Object, Scope()).FindScheduledOrder(cycle));
                return;
            }
        }
    }

    /// <summary>
    /// 以合成 SDK 注入不符收據、提交失聯及異教會收據。只有付款與帳期兩個版本和收據均一致才可讀回，
    /// 原單不得再進拒絕重試。所有列均由測試區域持有，無實機資料或外部資源。
    /// </summary>
    [Theory]
    [InlineData("normal")]
    [InlineData("lost")]
    [InlineData("foreign")]
    [InlineData("missing")]
    public void MismatchProof_RequiresSameTransactionAndOriginalReceipt(string fault)
    {
        var cycle = Cycle();
        var period = BillingCycleEntity(cycle, true);
        period["new_periodstatus"] = new OptionSetValue(100000001);
        period["new_businessversion"] = D365BillingAuthority.FormatD19(2);
        var message = new BillingPaidEvent(Guid.NewGuid(), Church, cycle.Id, cycle.OrderNo, 100m, "TWD", DateTimeOffset.UtcNow);
        var attempt = PaidAttemptForTransaction(message, Guid.NewGuid());
        const BillingPaymentStatus mismatch = BillingPaymentStatus.RejectedForMismatch;
        var incident = new BillingIncident(DeterministicGuid.Create("goodshepherd.billing.incident", Church, "Sinopac", "JesusTest",
            cycle.OrderNo, (int)mismatch, "S", "1C400", "合成差異"), Church, cycle.OrderNo, mismatch, "S", "1C400", "合成差異");
        Entity? receipt = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentattempt")))
            .Returns(PaymentAttemptMetadataForTransaction(fault != "missing"));
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(BillingCycleMetadataForTransaction());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_gs2billingincident")))
            .Returns(IncidentMetadata());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(q =>
            ((QueryExpression)q).EntityName == "new_paymentattempt" ? new EntityCollection([attempt]) :
            new EntityCollection(receipt is null ? [] : [receipt]));
        sdk.Setup(s => s.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>())).Returns(period);
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var writes = ((ExecuteTransactionRequest)request).Requests;
            Assert.Equal(3, writes.Count);
            receipt = Assert.IsType<CreateRequest>(writes[0]).Target;
            receipt.Id = Guid.NewGuid();
            foreach (var change in writes.Skip(1))
            {
                var update = Assert.IsType<UpdateRequest>(change);
                var row = update.Target.Id == attempt.Id ? attempt : period;
                Assert.Equal(row.Id, update.Target.Id);
                Assert.Equal(row.RowVersion, update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                foreach (var field in update.Target.Attributes)
                    row[field.Key] = field.Value;
            }
            if (fault == "lost") throw new TimeoutException();
            if (fault == "foreign") receipt["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
            return new ExecuteTransactionResponse();
        });
        var tx = new D365BillingTransaction(sdk.Object, Scope(), settlementOnly: true);
        var order = tx.FindOrder(cycle.OrderNo)!.Value;
        tx.RecordIncident(incident, true);
        var next = order with { Status = mismatch, Version = order.Version + 1 };
        if (fault == "missing")
        {
            Assert.Throws<BillingPersistenceContractException>(() => tx.TryUpdateOrder(next, order.Version));
            sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
            return;
        }
        Assert.True(tx.TryUpdateOrder(next, order.Version));
        if (fault == "foreign")
        {
            Assert.Throws<BillingPersistenceContractException>(tx.Commit);
            return;
        }
        if (fault == "lost") Assert.Throws<TimeoutException>(tx.Commit);
        else tx.Commit();
        var replay = new D365BillingTransaction(sdk.Object, Scope());
        Assert.Equal(next, replay.FindOrder(cycle.OrderNo));
        Assert.Throws<BillingPersistenceContractException>(() =>
            replay.TryUpdateOrder(next with { Version = next.Version + 1, Status = BillingPaymentStatus.Paid }, next.Version));
        replay.RecordIncident(incident, true);
        replay.Commit();
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>建立付款嘗試 Published metadata，包含兩把既有 Active key 的欄序與全部已知結果選項。</summary>
    private static RetrieveEntityResponse PaymentAttemptMetadataForTransaction(bool retry = false)
    {
        var metadata = BillingEntityMetadata("new_paymentattempt", "new_paymentattemptid", "new_name",
            OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            RequiredStringField("new_name", 100), RequiredStringField("new_merchantorderno", 40),
            RequiredLookupField("new_tenantid", "account"), RequiredLookupField("new_billingperiodid", "new_billingperiod"),
            StringField("new_providerstatus", 50), StringField("new_providercode", 50), StringField("new_providermessage", 400),
            ChoiceField("new_transportstate", 100000000, 100000001, 100000002, 100000003),
            UserLocalDateField("new_attemptedon"), UserLocalDateField("new_transportclosedon"), UserLocalDateField("new_virtualaccountexpireson"),
            StringField("new_virtualbankcode", 10), StringField("new_virtualaccount", 32),
            RequiredIntegerField("new_attemptno"), ChoiceField("new_outcome", 100000000, 100000001, 100000002, 100000003)
        });
        if (retry)
            SetMetadata(metadata, nameof(EntityMetadata.Attributes), metadata.Attributes
                .Append(StringField("new_retryhistory", 4000)).Append(StringField("new_mismatchid", 36)).ToArray());
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[]
        {
            ActiveKey("new_ak_paymentattempt_orderno", "new_merchantorderno"),
            ActiveKey("new_ak_paymentattempt_sequence", "new_attemptno", "new_billingperiodid")
        });
        return MetadataResponse(metadata);
    }

    /// <summary>建立帳期 Published metadata，只包含 adapter 付款讀回所需的教會、金額、幣別、狀態及 UserLocal 時間。</summary>
    private static RetrieveEntityResponse BillingPeriodMetadataForTransaction(string? fault = null)
    {
        var metadata = BillingEntityMetadata("new_billingperiod", "new_billingperiodid", "new_name",
            OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        var attributes = new List<AttributeMetadata>
        {
            RequiredLookupField("new_tenantid", "account"), IntegerField("new_amount"), StringField("new_currency", 3),
            UserLocalDateField("new_paidon"), ChoiceField("new_periodstatus", 100000000, 100000001, 100000002,
                100000003, 100000004, 100000005)
        };
        if (fault == "wrong-type")
            attributes.Add(RequiredIntegerField("new_businessversion"));
        else if (fault != "missing")
            attributes.Add(RequiredStringField("new_businessversion", 19));
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), attributes.ToArray());
        return MetadataResponse(metadata);
    }

    /// <summary>建立完整 CR-A-014 帳期 Published metadata 及既有教會／月份 Active key。</summary>
    private static RetrieveEntityResponse BillingCycleMetadataForTransaction(bool wrongKeyOrder = false)
    {
        var metadata = BillingEntityMetadata("new_billingperiod", "new_billingperiodid", "new_name",
            OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            RequiredStringField("new_name", 100), RequiredLookupField("new_tenantid", "account"),
            RequiredStringField("new_periodkey", 7), StringField("new_plancode", 32), IntegerField("new_membercount"),
            IntegerField("new_amount"), StringField("new_currency", 3), UserLocalDateField("new_dueon"),
            RequiredStringField("new_timezoneid", 80), RequiredStringField("new_businessversion", 19),
            RequiredBooleanField("new_timelineopened"), UserLocalDateField("new_paidon"),
            ChoiceField("new_periodstatus", 100000000, 100000001, 100000002, 100000003, 100000004, 100000005)
        });
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[]
        {
            wrongKeyOrder
                ? ActiveKey("new_ak_billingperiod", "new_tenantid", "new_periodkey")
                : ActiveKey("new_ak_billingperiod", "new_periodkey", "new_tenantid")
        });
        return MetadataResponse(metadata);
    }

    /// <summary>建立 F4 耐久工作暫定 Published metadata，精確限制教會、帳期、階段及原鍵的持久形狀。</summary>
    private static RetrieveEntityResponse BillingJobMetadata()
    {
        var metadata = BillingEntityMetadata("new_gs2billingjob", "new_gs2billingjobid", "new_name",
            OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            RequiredStringField("new_name", 100), RequiredLookupField("new_tenantid", "account"),
            RequiredLookupField("new_billingperiodid", "new_billingperiod"),
            LookupField("new_contactid", "contact"), RequiredStringField("new_jobkey", 128),
            LookupField("new_channelid", "new_linechannel"), StringField("new_bindingversion", 64),
            RequiredChoiceField("new_stage", 100000000, 100000001, 100000002, 100000003, 100000004),
            RequiredUserLocalDateField("new_dueon"),
            RequiredChoiceField("new_status", 100000000, 100000001, 100000002, 100000003),
            RequiredIntegerField("new_retrycount"), StringField("new_claimoperationid", 36), UserLocalDateField("new_leaseexpireson")
        });
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[]
        {
            ActiveKey("new_ak_gs2billingjob_jobkey", "new_jobkey")
        });
        return MetadataResponse(metadata);
    }

    /// <summary>建立異常收據 Published metadata，精確驗證 EventId Active key 與不含憑證的診斷欄位。</summary>
    private static RetrieveEntityResponse IncidentMetadata()
    {
        var metadata = BillingEntityMetadata(D365BillingAuthority.IncidentEntity, "new_gs2billingincidentid",
            "new_name", OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            RequiredStringField("new_name", 100), RequiredStringField("new_eventid", 36),
            RequiredLookupField("new_tenantid", "account"), RequiredStringField("new_merchantorderno", 40),
            RequiredChoiceField("new_incidentstatus", 100000000, 100000001, 100000002),
            StringField("new_providerstatus", 50), StringField("new_providercode", 50),
            StringField("new_providermessage", 400), RequiredBooleanField("new_alertrequested")
        });
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[]
        {
            ActiveKey("new_ak_gs2billingincident_event", "new_eventid")
        });
        return MetadataResponse(metadata);
    }

    /// <summary>建立付款事件 outbox Published metadata 與原 EventId Active key。</summary>
    private static RetrieveEntityResponse PaidOutboxMetadataForTransaction()
    {
        var metadata = BillingEntityMetadata(D365BillingAuthority.PaidOutboxEntity,
            "new_gs2billingeventoutboxid", "new_name", OwnershipTypes.OrganizationOwned, audit: true, concurrency: true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            RequiredStringField("new_name", 100), RequiredStringField("new_eventid", 36),
            RequiredLookupField("new_tenantid", "account"), RequiredLookupField("new_billingperiodid", "new_billingperiod"),
            RequiredLookupField("new_paymentattemptid", "new_paymentattempt"), IntegerField("new_amount"),
            StringField("new_currency", 3), UserLocalDateField("new_paidon"),
            RequiredChoiceField("new_deliverystatus", 100000000, 100000001)
        });
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[]
        {
            ActiveKey("new_ak_gs2billingeventoutbox_event", "new_eventid")
        });
        return MetadataResponse(metadata);
    }

    /// <summary>建立共用 Published Entity metadata 主鍵、Owner、Audit 及樂觀並行屬性。</summary>
    private static EntityMetadata BillingEntityMetadata(string logicalName, string primaryId, string primaryName,
        OwnershipTypes ownership, bool audit, bool concurrency)
    {
        var metadata = new EntityMetadata { LogicalName = logicalName, OwnershipType = ownership,
            IsAuditEnabled = new BooleanManagedProperty(audit) };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute), primaryName);
        SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), concurrency);
        return metadata;
    }

    /// <summary>建立 ApplicationRequired String 欄位 metadata。</summary>
    private static StringAttributeMetadata RequiredStringField(string logicalName, int length) => new()
    {
        LogicalName = logicalName,
        MaxLength = length,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
    };

    /// <summary>建立只有單一正式目標且 ApplicationRequired 的 Lookup metadata。</summary>
    private static LookupAttributeMetadata RequiredLookupField(string logicalName, string target) => new()
    {
        LogicalName = logicalName,
        Targets = [target],
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
    };

    /// <summary>建立選填且只指向指定實體的 Lookup metadata。</summary>
    private static LookupAttributeMetadata LookupField(string logicalName, string target) => new()
    {
        LogicalName = logicalName,
        Targets = [target],
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
    };

    /// <summary>建立 Whole Number 欄位 metadata。</summary>
    private static IntegerAttributeMetadata IntegerField(string logicalName) => new() { LogicalName = logicalName };

    /// <summary>建立指定固定長度的 String 欄位 metadata。</summary>
    private static StringAttributeMetadata StringField(string logicalName, int length) => new()
    {
        LogicalName = logicalName,
        MaxLength = length,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
    };

    /// <summary>建立 ApplicationRequired Whole Number 欄位 metadata。</summary>
    private static IntegerAttributeMetadata RequiredIntegerField(string logicalName) => new()
    {
        LogicalName = logicalName,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
    };

    /// <summary>建立必填 Dataverse Boolean 欄，供持久 D1 開帳 marker 讀回。</summary>
    private static BooleanAttributeMetadata RequiredBooleanField(string logicalName) => new()
    {
        LogicalName = logicalName,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
    };

    /// <summary>建立必填 UserLocal／DateAndTime 欄位 metadata。</summary>
    private static DateTimeAttributeMetadata RequiredUserLocalDateField(string logicalName) => new()
    {
        LogicalName = logicalName,
        DateTimeBehavior = DateTimeBehavior.UserLocal,
        Format = DateTimeFormat.DateAndTime,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
    };

    /// <summary>建立符合付款回讀契約的 UserLocal／DateAndTime metadata。</summary>
    private static DateTimeAttributeMetadata UserLocalDateField(string logicalName) => new()
    {
        LogicalName = logicalName,
        DateTimeBehavior = DateTimeBehavior.UserLocal,
        Format = DateTimeFormat.DateAndTime
    };

    /// <summary>建立唯一選項集合，選項值必須與已發布帳務契約精確相符。</summary>
    private static PicklistAttributeMetadata ChoiceField(string logicalName, params int[] values)
    {
        var attribute = new PicklistAttributeMetadata { LogicalName = logicalName, OptionSet = new OptionSetMetadata() };
        foreach (int value in values)
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
        return attribute;
    }

    /// <summary>建立每個選項值都須唯一存在的 ApplicationRequired Choice metadata。</summary>
    private static PicklistAttributeMetadata RequiredChoiceField(string logicalName, params int[] values)
    {
        var attribute = ChoiceField(logicalName, values);
        attribute.RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
        return attribute;
    }

    /// <summary>建立 Active 替代鍵 metadata，原樣保留其欄位順序。</summary>
    private static EntityKeyMetadata ActiveKey(string logicalName, params string[] fields)
    {
        var key = new EntityKeyMetadata { LogicalName = logicalName, KeyAttributes = fields };
        SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
        return key;
    }

    /// <summary>包裝本測試專用 Published metadata 回應。</summary>
    private static RetrieveEntityResponse MetadataResponse(EntityMetadata metadata) => new()
    {
        Results = { ["EntityMetadata"] = metadata }
    };

    /// <summary>建立此測試類別專屬的不可變付款事件 fixture，時間採明確 UTC。</summary>
    private static BillingPaidEvent PaidEvent() => new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"),
        Church,
        Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
        "GS2BILLINGORDER0001",
        100m,
        "TWD",
        new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero));

    /// <summary>建立合成原付款嘗試，可獨立改變每一項原單關聯。</summary>
    private static Entity PaidAttempt(BillingPaidEvent message, string? fault = null) =>
        new("new_paymentattempt", Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc"))
        {
            ["new_merchantorderno"] = fault == "attempt-order" ? "GS2BILLINGORDER0002" : message.OrderNumber,
            ["new_tenantid"] = new EntityReference("account", fault == "attempt-tenant" ? Guid.NewGuid() : message.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod",
                fault == "attempt-bill" ? Guid.NewGuid() : message.BillId),
            ["new_outcome"] = new OptionSetValue(fault == "attempt-outcome" ? 100000001 : 100000000)
        };

    /// <summary>建立 outbox 投影，付款嘗試 Lookup 由各測試明確指定，不能以 event payload 代替讀回。</summary>
    private static Entity PaidOutboxRow(BillingPaidEvent message, Guid attemptId) =>
        new(D365BillingAuthority.PaidOutboxEntity, Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"))
        {
            ["new_eventid"] = message.EventId.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", message.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", message.BillId),
            ["new_paymentattemptid"] = new EntityReference("new_paymentattempt", attemptId),
            ["new_amount"] = 100,
            ["new_currency"] = "TWD",
            ["new_paidon"] = message.PaidAtUtc.UtcDateTime
        };

    /// <summary>建立原帳期回讀，可注入教會、狀態、金額、幣別或入帳時間衝突。</summary>
    private static Entity PaidPeriod(BillingPaidEvent message, string? fault = null) =>
        new("new_billingperiod", message.BillId)
        {
            ["new_tenantid"] = new EntityReference("account", fault == "period-tenant" ? Guid.NewGuid() : message.TenantId),
            ["new_amount"] = fault == "period-amount" ? 101 : 100,
            ["new_currency"] = fault == "period-currency" ? "USD" : "TWD",
            ["new_periodstatus"] = new OptionSetValue(fault == "period-status" ? 100000001 : 100000002),
            ["new_paidon"] = fault == "period-paidon" ? message.PaidAtUtc.AddMinutes(1).UtcDateTime : message.PaidAtUtc.UtcDateTime
        };

    /// <summary>建立固定測試部署的候選資料端；組織錯置應在取得任何 lease 前拒絕。</summary>
    private static D365BillingAuthority CreateAuthority(IDataverseConnectionManager manager, Guid organizationId) =>
        new(manager, new SchedulingOptions("GoodShepherd2", organizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            "Sinopac", "JesusTest");

    /// <summary>合成同教會、供應商與商店範圍。</summary>
    private static BillingTenantScope Scope() => new(Church, "Sinopac", "JesusTest");

    /// <summary>固定合成 F6 伺服器主體，不代表實際測試教會或其授權。</summary>
    private static Actor Actor() => new(Guid.NewGuid(), Church, "GoodShepherd2");

    /// <summary>
    /// 用單次 SDK 替身驗證只有 D1 已開帳才可建立首次意圖，且外部查詢看不到未建的單。
    /// 模擬提交後回應遺失，另一個交易必須還原同一單的序號，不能再次建立。
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Day5_FirstIntent_ReplaysOriginalAfterCommit(bool opened, bool lost)
    {
        var cycle = Cycle();
        var period = BillingCycleEntity(cycle, opened);
        Entity? attempt = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentattempt")))
            .Returns(() => PaymentAttemptMetadataForTransaction());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(() => BillingCycleMetadataForTransaction());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(q =>
        {
            if (((QueryExpression)q).EntityName == "new_billingperiod")
                return new EntityCollection([period]);
            return attempt is null ? new EntityCollection() : new EntityCollection([attempt]);
        });
        sdk.Setup(s => s.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>())).Returns(period);
        var id = DeterministicGuid.Create("goodshepherd.billing.attempt", cycle.Scope.TenantId, cycle.Id, 1);
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var writes = ((ExecuteTransactionRequest)request).Requests;
            Assert.Equal(2, writes.Count);
            var update = Assert.IsType<UpdateRequest>(writes[0]);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(period.RowVersion, update.Target.RowVersion);
            Assert.Equal(cycle.Id, update.Target.Id);
            foreach (var field in update.Target.Attributes)
                period[field.Key] = field.Value;
            attempt = Assert.IsType<CreateRequest>(writes[1]).Target;
            Assert.Equal(id, attempt.Id);
            Assert.Equal(100000000, attempt.GetAttributeValue<OptionSetValue>("new_transportstate").Value);
            Assert.False(attempt.Contains("new_attemptedon"));
            if (lost)
                throw new TimeoutException();
            return new ExecuteTransactionResponse();
        });
        Assert.Null(new D365BillingTransaction(sdk.Object, Scope()).FindOrder(cycle.OrderNo));
        var tx = new D365BillingTransaction(sdk.Object, Scope());
        if (!opened)
        {
            Assert.Throws<BillingPersistenceContractException>(() => tx.FindScheduledOrder(cycle));
            sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
            return;
        }
        var order = tx.FindScheduledOrder(cycle);
        Assert.Equal(0, order.Attempts);
        var next = order with { Attempts = 1, LastAttemptDay = 5, Version = 2 };
        Assert.True(tx.TryUpdateOrder(next, 1));
        var cutoff = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day12));
        var intent = new BillingAttemptIntent(id, Scope(), cycle.Id, cycle.OrderNo, 1, "REGULAR", cutoff);
        Assert.Throws<BillingPersistenceContractException>(() => tx.StageAttempt(intent with { Id = Guid.NewGuid() }));
        tx.StageAttempt(intent);
        if (lost)
            Assert.Throws<TimeoutException>(tx.Commit);
        else
            tx.Commit();
        var replay = new D365BillingTransaction(sdk.Object, Scope());
        Assert.Equal(next, replay.FindScheduledOrder(cycle));
        replay.Commit();
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>模擬原帳戶已有一個欠費期，注入缺版次、跨教會欠費或錯誤月份，確認任何歧義均不解除欠費。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("cross")]
    [InlineData("month")]
    [InlineData("version")]
    public void Delinquency_RequiresCompleteAccountAndScopedUnpaidPeriod(string fault)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var account = TestAccount();
        account.RowVersion = "987";
        account["new_lifecyclestatus"] = new OptionSetValue(100000007);
        account["new_lastdelinquencyperiod"] = fault == "month" ? "2026-13" : "2026-12";
        account["new_consecutivedelinquency"] = 1;
        if (fault != "version")
            account["new_delinquencyversion"] = "0000000000000000004";
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "account"))).Returns(TenantMetadata());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(BillingCycleMetadataForTransaction());
        sdk.Setup(s => s.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(account);
        var cycle = Cycle();
        var row = BillingCycleEntity(cycle, true);
        row["new_periodstatus"] = new OptionSetValue(100000003);
        if (fault == "cross")
            row["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
        {
            var filter = Assert.IsType<QueryExpression>(query);
            Assert.Equal(1, filter.TopCount);
            Assert.Contains(filter.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], Church));
            return new EntityCollection([row]);
        });
        var tx = new D365BillingTransaction(sdk.Object, Scope());
        if (fault is "version" or "month")
            Assert.Throws<BillingPersistenceContractException>(() => tx.ReadDelinquency());
        else
        {
            Assert.Equal(new BillingDelinquencyState(cycle.Input.Period, 1, 4, BillingAccessStatus.Delinquent),
                tx.ReadDelinquency());
            if (fault == "cross")
                Assert.Throws<BillingPersistenceContractException>(() => tx.HasUnpaidDelinquency());
            else
                Assert.True(tx.HasUnpaidDelinquency(cycle.Input.Period));
        }
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>
    /// 模擬欠費、暫停及無關生命週期。一般入口一律拒絕，清償入口只准前兩者，
    /// 並核對每次借用都歸還，未因權限拒絕保留 SDK 租約。
    /// </summary>
    [Theory]
    [InlineData(100000007, true)]
    [InlineData(100000008, true)]
    [InlineData(100000005, false)]
    public async Task Delinquency_SettlementScopeIsSeparate(int lifecycle, bool allowed)
    {
        var account = TestAccount();
        account["new_lifecyclestatus"] = new OptionSetValue(lifecycle);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.IsAny<WhoAmIRequest>())).Returns(Identity());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "account"))).Returns(TenantMetadata());
        sdk.Setup(s => s.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(account);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(l => l.Service).Returns(sdk.Object);
        lease.Setup(l => l.MarkFaulted());
        lease.Setup(l => l.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var authority = CreateAuthority(manager.Object, Organization);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authority.ExecuteAsync(Scope(), _ => true, CancellationToken.None));
        if (allowed)
            Assert.Equal(Scope(), await authority.ExecuteSettlementAsync(Scope(), tx => tx.Scope, CancellationToken.None));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                authority.ExecuteSettlementAsync(Scope(), _ => true, CancellationToken.None));
        lease.Verify(l => l.Dispose(), Times.Exactly(2));
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>以合成原單證明 D12 同時更新拒絕、帳期與帳戶。缺傳輸結束或帳戶回讀漂移時，禁止發布完成結果。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("open")]
    [InlineData("trial")]
    [InlineData("period-drift")]
    [InlineData("drift")]
    public void Delinquency_AtomicRejectionAndAccountCas(string fault)
    {
        var cycle = Cycle();
        var period = BillingCycleEntity(cycle, true);
        period["new_periodstatus"] = new OptionSetValue(100000001);
        var account = TestAccount();
        account.RowVersion = "account-7";
        if (fault == "trial")
            account["new_lifecyclestatus"] = new OptionSetValue(100000002);
        var message = new BillingPaidEvent(Guid.NewGuid(), Church, cycle.Id, cycle.OrderNo, 100m, "TWD", DateTimeOffset.UtcNow);
        var attempt = PaidAttemptForTransaction(message, Guid.NewGuid());
        attempt["new_transportstate"] = new OptionSetValue(fault == "open" ? 100000001 : 100000002);
        attempt["new_attemptedon"] = DateTime.UtcNow.AddMinutes(-10);
        attempt["new_transportclosedon"] = DateTime.UtcNow.AddMinutes(-1);
        var incident = new BillingIncident(DeterministicGuid.Create("goodshepherd.billing.incident", Church, "Sinopac", "JesusTest",
            cycle.OrderNo, (int)BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕"), Church,
            cycle.OrderNo, BillingPaymentStatus.KnownRejected, "F", "R01", "合成拒絕");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "account"))).Returns(TenantMetadata());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentattempt")))
            .Returns(PaymentAttemptMetadataForTransaction());
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_billingperiod")))
            .Returns(BillingCycleMetadataForTransaction());
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(q =>
            new EntityCollection([((QueryExpression)q).EntityName == "new_paymentattempt" ? attempt : period]));
        sdk.Setup(s => s.Retrieve("account", Church, It.IsAny<ColumnSet>())).Returns(account);
        sdk.Setup(s => s.Retrieve("new_paymentattempt", attempt.Id, It.IsAny<ColumnSet>())).Returns(attempt);
        sdk.Setup(s => s.Retrieve("new_billingperiod", cycle.Id, It.IsAny<ColumnSet>())).Returns(period);
        sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var writes = ((ExecuteTransactionRequest)request).Requests;
            Entity[] expected = [attempt, period, account];
            Assert.Equal(expected.Length, writes.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                var update = Assert.IsType<UpdateRequest>(writes[i]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(expected[i].Id, update.Target.Id);
                Assert.Equal(expected[i].RowVersion, update.Target.RowVersion);
                foreach (var field in update.Target.Attributes)
                    expected[i][field.Key] = field.Value;
            }
            if (fault == "period-drift")
                period["new_businessversion"] = "0000000000000000001";
            if (fault == "drift")
                account["new_consecutivedelinquency"] = 0;
            return new ExecuteTransactionResponse();
        });
        var tx = new D365BillingTransaction(sdk.Object, Scope());
        var original = tx.FindScheduledOrder(cycle);
        tx.RecordIncident(incident, false);
        Assert.Equal(0, tx.ReadDelinquency().Version);
        Assert.Equal(original, tx.FindOrder(cycle.OrderNo));
        if (fault == "open")
        {
            Assert.Throws<BillingPersistenceContractException>(() => tx.MarkUnpaidPeriod(cycle.Input.Period, cycle.Id));
            sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
            return;
        }
        tx.MarkUnpaidPeriod(cycle.Input.Period, cycle.Id);
        Assert.True(tx.HasUnpaidDelinquency());
        var state = new BillingDelinquencyState(cycle.Input.Period, 1, 1, BillingAccessStatus.Delinquent);
        if (fault == "trial")
        {
            Assert.Throws<BillingPersistenceContractException>(() => tx.SaveDelinquency(state));
            sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
            return;
        }
        tx.SaveDelinquency(state);
        if (fault is "drift" or "period-drift")
            Assert.Throws<BillingPersistenceContractException>(tx.Commit);
        else
            tx.Commit();
        Assert.Equal(100000003, period.GetAttributeValue<OptionSetValue>("new_periodstatus").Value);
        Assert.Equal(100000007, account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
        sdk.Verify(s => s.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>合成候選月帳期，金額與幣別只由 Core 輸入提供，不由本 adapter 計價。</summary>
    private static BillingCycleSnapshot Cycle()
    {
        var scope = Scope();
        var input = new BillingCycleInput(new BillingMonth(2026, 12), "trial-monthly-v1", 1,
            new SpeechMessage.Localization.Money(100m, "TWD"), "Asia/Taipei");
        var id = BillingCycleService.StableId(scope, input.Period);
        return new BillingCycleSnapshot(id, scope, input, id.ToString("N"));
    }

    /// <summary>建立測試用既有帳期列，明確保留 D365 RowVersion 以驗證 D1 開帳 CAS。</summary>
    private static Entity BillingCycleEntity(BillingCycleSnapshot cycle, bool timelineOpened) =>
        new("new_billingperiod", cycle.Id)
        {
            RowVersion = "billing-row-7",
            ["new_name"] = cycle.OrderNo,
            ["new_tenantid"] = new EntityReference("account", cycle.Scope.TenantId),
            ["new_periodkey"] = string.Create(CultureInfo.InvariantCulture,
                $"{cycle.Input.Period.Year:D4}-{cycle.Input.Period.Month:D2}"),
            ["new_plancode"] = cycle.Input.PlanCode,
            ["new_membercount"] = cycle.Input.BillableContacts,
            ["new_amount"] = decimal.ToInt32(cycle.Input.Due.Amount),
            ["new_currency"] = cycle.Input.Due.Currency,
            ["new_dueon"] = D365BillingAuthority.BillingCycleDueAt(cycle),
            ["new_timezoneid"] = cycle.Input.TimeZoneId,
            ["new_periodstatus"] = new OptionSetValue(100000000),
            ["new_businessversion"] = "0000000000000000001",
            ["new_timelineopened"] = timelineOpened
        };

    /// <summary>使用 Core 同一 deterministic job key 建立測試工作，防止只測無關的隨機操作 ID。</summary>
    private static BillingJobIntent TimelineIntent(BillingCycleSnapshot cycle, BillingTimelineStage stage,
        DateTimeOffset dueAt, Guid? contactId = null)
    {
        var id = DeterministicGuid.Create("goodshepherd.billing.job", cycle.Scope.TenantId, cycle.Id, (int)stage,
            contactId ?? Guid.Empty);
        return stage == BillingTimelineStage.Day1
            ? new BillingJobIntent(id, cycle.Scope, cycle.Id, stage, dueAt, contactId,
                Guid.Parse("12121212-1212-4212-8212-121212121212"), "account-v1:contact-v1")
            : new BillingJobIntent(id, cycle.Scope, cycle.Id, stage, dueAt, contactId);
    }

    /// <summary>模擬固定 goodshepherd20 的 WhoAmI，所有 SDK 物件均由單一測試案例擁有。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = Organization,
            ["UserId"] = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"),
            ["BusinessUnitId"] = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee")
        }
    };

    /// <summary>只含候選契約核對需要的測試組織欄位，不模擬真實 D365 狀態。</summary>
    private static Entity TestAccount() => new("account", Church)
    {
        ["new_product"] = "GoodShepherd2",
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001),
        ["new_lifecyclestatus"] = new OptionSetValue(100000003),
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>建立只含 billing scope 所讀 account 欄位的合成 Published metadata，可注入缺表與錯型。</summary>
    private static RetrieveEntityResponse TenantMetadata(string? fault = null)
    {
        if (fault == "missing")
            return new RetrieveEntityResponse();

        var metadata = new EntityMetadata { LogicalName = "account" };
        SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "accountid");
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "new_product" },
            fault == "tenant-flag-type"
                ? new StringAttributeMetadata { LogicalName = "new_istenant" }
                : new PicklistAttributeMetadata { LogicalName = "new_istenant" },
            new PicklistAttributeMetadata { LogicalName = "new_istesttenant" },
            fault == "lifecycle-type"
                ? new IntegerAttributeMetadata { LogicalName = "new_lifecyclestatus" }
                : ChoiceField("new_lifecyclestatus", 100000000, 100000001, 100000002, 100000003,
                    100000004, 100000005, 100000006, 100000007, 100000008),
            StringField("new_lastdelinquencyperiod", 7), IntegerField("new_consecutivedelinquency"),
            StringField("new_delinquencyversion", 19),
            new StateAttributeMetadata { LogicalName = "statecode" }
        });
        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
    }

    /// <summary>建立一筆合成帳務聯絡人列，其 Lookup 與排序值只由測試案例持有。</summary>
    private static Entity BillingContactRow(Guid contactId, Guid tenantId, int rank = 1) =>
        new("new_billingcontact", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", tenantId),
            ["new_contactid"] = new EntityReference("contact", contactId),
            ["new_rank"] = rank,
            ["statecode"] = new OptionSetValue(0)
        };

    /// <summary>為 D1 合成讀回建構固定測試教會、Active Channel 配發及明確 account RowVersion。</summary>
    private static Entity CurrentChannelProjection(Guid tenantId, Guid channelId, string rowVersion)
    {
        var slotId = Guid.Parse("34343434-3434-4434-8434-343434343434");
        return new Entity("account", tenantId)
        {
            RowVersion = rowVersion,
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_channelslot"] = new EntityReference("new_channelslot", slotId),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slotId),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", tenantId)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channelId)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channelId),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "1234"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
    }

    /// <summary>補上 same-Channel contact roster 所需的反向租戶、名額及 Channel 別名來源。</summary>
    private static Entity CurrentChannelContactProjection(Entity source, Guid channelId)
    {
        var row = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var attribute in source.Attributes) row[attribute.Key] = attribute.Value;
        var slotId = Guid.Parse("34343434-3434-4434-8434-343434343434");
        row["tenant.accountid"] = new AliasedValue("account", "accountid", Church);
        row["tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0));
        row["tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001));
        row["tenant.new_channelslot"] = new AliasedValue("account", "new_channelslot", new EntityReference("new_channelslot", slotId));
        row["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slotId);
        row["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0));
        row["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001));
        row["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", Church));
        row["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channelId));
        return row;
    }

    /// <summary>不建立 Timer 的假時鐘，D1 測試能精確控制 F4 due 與一分鐘通知授權邊界。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>回傳合成 Published metadata，欄位只涵蓋帳務聯絡人唯讀查詢依賴的實際契約。</summary>
    private static void SetupBillingContactMetadata(Mock<IOrganizationService> sdk, EntityKeyIndexStatus status,
        string firstKeyField, string secondKeyField)
    {
        var response = BillingContactMetadata(status, firstKeyField, secondKeyField);
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request => request.LogicalName == "new_billingcontact")))
            .Returns<RetrieveEntityRequest>(request =>
            {
                Assert.Equal(EntityFilters.Entity | EntityFilters.Attributes, request.EntityFilters);
                Assert.False(request.RetrieveAsIfPublished);
                return response;
            });
    }

    /// <summary>建立可由單一 strict SDK 回呼組合使用的帳務聯絡人 Published metadata 回應。</summary>
    private static RetrieveEntityResponse BillingContactMetadata(EntityKeyIndexStatus status,
        string firstKeyField, string secondKeyField)
    {
        var metadata = new EntityMetadata
        {
            LogicalName = "new_billingcontact",
            OwnershipType = OwnershipTypes.UserOwned,
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_billingcontactid");
        SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            new LookupAttributeMetadata
            {
                LogicalName = "new_tenantid",
                Targets = ["account"],
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
            },
            new LookupAttributeMetadata
            {
                LogicalName = "new_contactid",
                Targets = ["contact"],
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
            },
            new IntegerAttributeMetadata { LogicalName = "new_rank" },
            new StateAttributeMetadata { LogicalName = "statecode" }
        });
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_billingcontact",
            KeyAttributes = [firstKeyField, secondKeyField]
        };
        SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), status);
        SetMetadata(metadata, nameof(EntityMetadata.Keys), new[] { key });
        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
    }

    /// <summary>以反射設定 Dataverse SDK 的唯讀 metadata 屬性，避免測試資料與產品邏輯共用判讀 helper。</summary>
    private static void SetMetadata(object target, string propertyName, object value) =>
        target.GetType().GetProperty(propertyName)!.SetValue(target, value);
}
