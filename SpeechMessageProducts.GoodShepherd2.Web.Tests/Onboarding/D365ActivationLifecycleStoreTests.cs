/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 確認原付款後，教會生命週期及來源事件在同一 SDK 交易保存。
 * 主要流程：合成付款意圖、測試教會、F3 名額與 SDK 交易；以固定 UTC 時鐘核對初次試用世代與期限及同事件讀回。
 * 使用邊界與維護：各案例獨佔替身和租約計數，不連 CRM、銀行、LINE 或排程，不修改任何中繼資料。
 * 失敗與驗證：注入其他教會名額及列版本競爭，確認交易零寫入或只嘗試一次。同事件重播不得更改期限，
 * 權威帳戶改派之後不可從舊事件取得已處理結果；全部操作結束先歸還 SDK 租約。
 */
using System.ServiceModel;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證試用及直接開通只接受來源付款與正確名額，保存原事件且正確歸還借用資源。</summary>
public sealed class D365ActivationLifecycleStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);

    /// <summary>以單次交易保存帳戶 CAS 與來源事件。同事件重播沿用原期限，失去名額後不再交付成功。</summary>
    [Fact]
    public async Task Trial_UpdatesAccountAndEventAtomically_ReplayKeepsOriginalExpiry()
    {
        var rig = new Scenario();
        rig.ExpectTransaction((transaction) =>
        {
            var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            Assert.Equal(2, transaction.Requests.Count);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal("31", update.Target.RowVersion);
            Assert.Equal(rig.Change.TenantId, update.Target.Id);
            Assert.Equal("0000000000000000001", update.Target.GetAttributeValue<string>("new_trialgeneration"));
            Assert.Equal(Start.UtcDateTime.AddDays(30), update.Target.GetAttributeValue<DateTime>("new_trialenddate"));
            Assert.Equal(100000002, update.Target.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            Assert.Equal(rig.Change.EventId.ToString("D"), audit.GetAttributeValue<string>("new_eventid"));
            Assert.Equal(rig.Change.TenantId, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.False(update.Target.Contains("new_channelslot"));
            Assert.False(update.Target.Contains("new_istesttenant"));
            foreach (var pair in update.Target.Attributes) rig.Account[pair.Key] = pair.Value;
            rig.Event = audit;
            rig.Account.RowVersion = "32";
            return new ExecuteTransactionResponse();
        });

        Assert.Equal(TenantLifecycleResult.Applied, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        Assert.Equal(TenantLifecycleResult.AlreadyApplied, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        rig.Account["new_channelslot"] = new EntityReference("new_channelslot", Guid.NewGuid());
        Assert.Equal(TenantLifecycleResult.Conflict, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        rig.Sdk.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        Assert.Equal(3, rig.Released);
    }

    /// <summary>首次啟動前已有試用痕跡時不得覆寫，避免把舊世代工作重新授權給新的付款事件。</summary>
    [Theory]
    [InlineData("new_trialgeneration")]
    [InlineData("new_trialenddate")]
    public async Task Trial_ExistingHistoryCannotBeReinitialized(string field)
    {
        var rig = new Scenario();
        rig.Account[field] = field == "new_trialgeneration" ? "0000000000000000002" : Start.UtcDateTime;
        Assert.Equal(TenantLifecycleResult.Conflict, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        rig.Sdk.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        Assert.Equal(1, rig.Released);
    }

    /// <summary>故障注入模擬歷史列缺世代、非標準表示或已跨世代。原事件不能確認新世代，也不能補寫。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("1")]
    [InlineData("0000000000000000002")]
    public async Task Trial_ReplayRequiresOriginalGeneration(string? generation)
    {
        var rig = new Scenario();
        rig.ExpectTransaction(transaction =>
        {
            rig.Event = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            rig.Account["new_lifecyclestatus"] = new OptionSetValue(100000002);
            rig.Account["new_trialenddate"] = Start.UtcDateTime.AddDays(30);
            if (generation != null) rig.Account["new_trialgeneration"] = generation;
            return new ExecuteTransactionResponse();
        });
        Assert.Equal(TenantLifecycleResult.Applied, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        Assert.Equal(TenantLifecycleResult.Conflict, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        rig.Sdk.Verify(item => item.Retrieve("account", rig.Change.TenantId,
            It.Is<ColumnSet>(columns => columns.Columns.Contains("new_trialgeneration"))), Times.Exactly(2));
        rig.Sdk.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        Assert.Equal(2, rig.Released);
    }

    /// <summary>原付款跨教會、付款方式不符，或 F3 名額轉手時均不得送出 SDK 更新交易。</summary>
    [Theory]
    [InlineData("tenant")]
    [InlineData("mode")]
    [InlineData("slot")]
    public async Task WrongPaymentOrSlot_CannotAdvanceLifecycle(string fault)
    {
        var rig = new Scenario();
        if (fault == "tenant") rig.Payment = rig.Payment with { TenantId = Guid.NewGuid() };
        if (fault == "mode") rig.Payment = rig.Payment with { Method = ActivationPaymentMethod.DirectPayment };
        if (fault == "slot") rig.Slot["new_tenant"] = new EntityReference("account", Guid.NewGuid());

        Assert.Equal(TenantLifecycleResult.Conflict, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        rig.Sdk.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        Assert.Equal(fault == "slot" ? 1 : 0, rig.Released);
    }

    /// <summary>在權威名額已讀取後注入帳戶版本衝突，交易不能新增事件或複寫目前狀態。</summary>
    [Fact]
    public async Task F3ReassignRace_RowVersionConflictRejectsBothWrites()
    {
        var rig = new Scenario();
        rig.ExpectTransaction(_ => throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
        {
            FaultedRequestIndex = 0,
            ErrorCode = unchecked((int)0x80060882)
        }));
        Assert.Equal(TenantLifecycleResult.Conflict, await rig.Store.CompareAndRecordAsync(rig.Change, default));
        Assert.Null(rig.Event);
        Assert.Equal(100000001, rig.Account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
        Assert.Equal(1, rig.Released);
    }

    /// <summary>模擬直接付款交易已提交但回應逾時。沿原來源事件重播只讀回已處理，無第二次交易或試用期限。</summary>
    [Fact]
    public async Task DirectActivation_LostTransactionResponse_ResumesOriginalEvent()
    {
        var rig = new Scenario();
        var change = rig.Change with { Target = TenantLifecycleStatus.Active };
        rig.Payment = rig.Payment with { Method = ActivationPaymentMethod.DirectPayment };
        var originalTimeout = new TimeoutException("Synthetic committed lifecycle transaction lost its response.");
        rig.ExpectTransaction(transaction =>
        {
            var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal(100000003, update.Target.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            Assert.False(update.Target.Contains("new_trialenddate"));
            Assert.False(update.Target.Contains("new_trialgeneration"));
            rig.Account["new_lifecyclestatus"] = update.Target["new_lifecyclestatus"];
            rig.Account.RowVersion = "32";
            rig.Event = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            throw originalTimeout;
        });

        Assert.Same(originalTimeout, await Assert.ThrowsAsync<TimeoutException>(() => rig.Store.CompareAndRecordAsync(change, default)));
        Assert.Equal(TenantLifecycleResult.AlreadyApplied, await rig.Store.CompareAndRecordAsync(change, default));
        rig.Sdk.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        rig.Sdk.Verify(item => item.Retrieve("account", change.TenantId,
            It.Is<ColumnSet>(columns => columns.Columns.Contains("new_trialgeneration"))), Times.Never);
        Assert.Equal(2, rig.Released);
    }

    /// <summary>供單次測試借用的 SDK 與原單投影。不存在真正連線、跨案例狀態或長命資源。</summary>
    private sealed class Scenario
    {
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        /// <summary>只接收本案例預先核定的操作，包括 D365 交易內容驗證。</summary>
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        /// <summary>本案例的正式測試教會、付款及名額識別。</summary>
        internal TenantLifecycleChange Change { get; }
        /// <summary>使用本案例已隔離的資料來源及時間執行真實轉接。</summary>
        internal D365ActivationLifecycleStore Store { get; }
        /// <summary>代表目前教會、生命週期與名額的純合成列。</summary>
        internal Entity Account { get; }
        /// <summary>代表目前分配的 F3 權威列，故障測試可替換教會歸屬。</summary>
        internal Entity Slot { get; }
        /// <summary>每次操作重讀的原單，未確認或改用其他教會均須拒絕。</summary>
        internal ActivationIntent Payment { get; set; }
        /// <summary>提交後唯一的原事件，空值表示本案例尚未保存交易。</summary>
        internal Entity? Event { get; set; }
        /// <summary>追蹤所有操作歸還的合成租約總數。</summary>
        internal int Released { get; private set; }

        /// <summary>資料投影含獨立權威識別，付款與帳戶查詢分開，只有 SDK transaction 可更新替身。</summary>
        internal Scenario()
        {
            var tenant = Guid.NewGuid();
            var source = Guid.NewGuid();
            var slot = Guid.NewGuid();
            Change = new(tenant, source, TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.Trial, slot);
            Payment = new(source, tenant, source.ToString("N"), 1m, "TWD", ActivationPaymentStatus.Succeeded, "12",
                ActivationPaymentMethod.TrialCardBinding);
            Account = new Entity("account", tenant)
            {
                RowVersion = "31",
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["new_lifecyclestatus"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0),
                ["new_channelslot"] = new EntityReference("new_channelslot", slot)
            };
            Slot = new Entity("new_channelslot", slot)
            {
                ["new_slotstatus"] = new OptionSetValue((int)SlotStatus.Allocated),
                ["new_tenant"] = new EntityReference("account", tenant),
                ["new_channel"] = new EntityReference("new_linechannel", Guid.NewGuid())
            };
            var org = new RetrieveCurrentOrganizationResponse();
            org.Results["Detail"] = new OrganizationDetail { UniqueName = "goodshepherd20",
                OrganizationId = D365TenantApplicationAccountLookup.TestOrganizationId };
            Sdk.Setup(item => item.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>())).Returns(org);
            Sdk.Setup(item => item.Retrieve("account", tenant, It.IsAny<ColumnSet>())).Returns(Account);
            Sdk.Setup(item => item.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>())).Returns(Slot);
            Sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryBase query) =>
            {
                var rows = new EntityCollection();
                Assert.Equal("new_auditentry", Assert.IsType<QueryExpression>(query).EntityName);
                if (Event is { } persisted) rows.Entities.Add(persisted);
                return rows;
            });
            lease.SetupGet(item => item.Service).Returns(Sdk.Object);
            lease.Setup(item => item.Dispose()).Callback(() => Released++);
            lease.Setup(item => item.MarkFaulted());
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
            var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
            store.Setup(item => item.FindByTenantAsync(tenant, It.IsAny<CancellationToken>())).ReturnsAsync(() => Payment);
            var clock = new Mock<TimeProvider>(MockBehavior.Strict);
            clock.Setup(item => item.GetUtcNow()).Returns(Start);
            Store = new D365ActivationLifecycleStore(manager.Object, store.Object, clock.Object, 30);
        }

        /// <summary>設定本案唯一的交易結果或故障，用實際 SDK request 驗所有條件。</summary>
        internal void ExpectTransaction(Func<ExecuteTransactionRequest, OrganizationResponse> transaction) =>
            Sdk.Setup(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()))
                .Returns((OrganizationRequest request) => transaction(Assert.IsType<ExecuteTransactionRequest>(request)));
    }
}
