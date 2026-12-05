/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 付款成功後建立 F3 名額申請的重送與教會隔離契約。
 * 主要流程：以真實付款確認與回呼處理器串接 F3，透過案例獨有的意圖儲存、SDK 與租約替身捕捉 Create 欄位及讀回條件。同一意圖重送保留正式主鍵，第二次沿既有申請讀回。
 * 使用邊界與維護：識別為合成 GUID，不取得任何遠端連線。每次操作歸還自己的租約，manager 仍屬測試容器。
 * 失敗與驗證：注入建立後回覆中斷、其他教會的讀回、唯一鍵競爭、滿額與取消。F10 查找後更換教會不得確認付款。兩教會共用回呼處理器並在生命週期提交點重疊，讀回各自的配發與宮格作業，全部短期租約歸零。驗證同一付款事件不建立第二張單，已失效的名額不能進入生命週期，轉換後名額異動不得接續試用排程或宮格。租約清理失敗時保留原始逾時，沿原鍵讀回原申請。宮格替身以教會、Channel 與原意圖主鍵重用同一作業。 首次邀請只在宮格作業受理後接續，交付中斷依原配發主鍵重送。
 */
using System.Collections.Concurrent;
using System.ServiceModel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Payments.Models;
using SpeechMessage.Payments.Workflows;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Money = SpeechMessage.Localization.Money;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以合成 SDK 驗證 F3 三欄唯一事件與資源清理。</summary>
public sealed class ActivationSlotRequestTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly string[] CreateFields = ["new_correlationid", "new_operation", "new_tenant"];
    private readonly ExceptionDiagnostics diagnostics = new(
        Path.Combine(Path.GetTempPath(), "gs2-activation-slot"), outputOptions: new(false, false));

    /// <summary>診斷輸出均關閉，測試開始時無須建立檔案、HTTP 或背景工作。</summary>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>每個案例結束時歸還自己的診斷 owner，不共用上一個案例的狀態。</summary>
    public ValueTask DisposeAsync() => diagnostics.DisposeAsync();

    /// <summary>xUnit 在案例完成後等候同一個診斷 owner 完成清理。</summary>
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    /// <summary>共用 F10 查單及產品工作流程只接受同一意圖。注入查找後切換教會的結果，驗證零付款或名額寫入。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task F10Workflow_BindsOrderLookupToOriginalIntent(bool replaceTenant)
    {
        var fixture = new Fixture(diagnostics);
        fixture.Allocation["new_result"] = new OptionSetValue(100000001);
        fixture.Allocation.Attributes.Remove("new_slot");
        fixture.Allocation.Attributes.Remove("new_channel");
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(new EntityCollection([fixture.Allocation]));
        var pending = new ActivationIntent(fixture.Event, fixture.Tenant, "synthetic-order", 1m, "TWD",
            ActivationPaymentStatus.Unknown, "1", ActivationPaymentMethod.TrialCardBinding);
        var paid = pending with { Status = ActivationPaymentStatus.Succeeded, Version = "2" };
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        store.SetupSequence(item => item.FindByOrderAsync(pending.OrderNumber, CancellationToken.None))
            .ReturnsAsync(pending)
            .ReturnsAsync(replaceTenant ? pending with { TenantId = Guid.NewGuid() } : pending)
            .ReturnsAsync(paid).ReturnsAsync(paid);
        if (!replaceTenant)
            store.Setup(item => item.TryRecordAsync(pending, ActivationPaymentStatus.Succeeded,
                It.IsAny<ActivationPaymentEvidence>(), CancellationToken.None)).ReturnsAsync(paid);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var lifecycle = new Mock<ITenantLifecycleService>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        var callback = new ActivationCallbackHandler(new ActivationService(store.Object, gateway.Object), fixture.Store,
            lifecycle.Object, new TrialExpiryJob(Guid.NewGuid(), scheduler.Object, NullLogger<TrialExpiryJob>.Instance),
            fixture.Manager.Object, menus.Object);
        var hooks = new ActivationPaymentWorkflowHooks("synthetic-profile", store.Object, callback);
        var status = new PaymentStatusResult
        {
            ProductOrderId = pending.OrderNumber, Status = PaymentStatus.Succeeded, PaidAmount = new Money(1m, "TWD")
        };
        var workflow = new PaymentPostPaymentWorkflow([hooks], []);

        var order = await hooks.FindAsync(status, CancellationToken.None);
        Assert.NotNull(order);
        Assert.Equal("synthetic-profile", order.ProfileName);
        Assert.False(order.AlreadySettled);
        Assert.Equal(pending.OrderNumber, Assert.Single(order.OrderNumbers));
        var payment = new PaymentWorkflowResult
        {
            ProductOrderId = status.ProductOrderId, Status = status.Status, PaidAmount = status.PaidAmount
        };
        if (replaceTenant)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                workflow.ExecuteAsync(new PaymentPostPaymentContext(payment, order.Items)));
            Assert.Empty(fixture.Manager.Invocations);
        }
        else
        {
            Assert.True((await workflow.ExecuteAsync(new PaymentPostPaymentContext(payment, order.Items))).RecordUpdated);
            var replay = await hooks.FindAsync(status, CancellationToken.None);
            Assert.NotNull(replay);
            Assert.False(replay.AlreadySettled);
            Assert.True((await workflow.ExecuteAsync(new PaymentPostPaymentContext(payment, replay.Items))).RecordUpdated);
            fixture.Lease.Verify(item => item.Dispose(), Times.Exactly(2));
        }
        store.Verify(item => item.TryRecordAsync(pending, ActivationPaymentStatus.Succeeded,
            It.IsAny<ActivationPaymentEvidence>(), CancellationToken.None), replaceTenant ? Times.Never() : Times.Once());
        fixture.Sdk.Verify(item => item.Create(It.IsAny<Entity>()), Times.Never);
        gateway.VerifyNoOtherCalls();
        lifecycle.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();
    }

    /// <summary>正常完成或 F3 已提交但回覆中斷時，回呼重送均依原三欄鍵查回，付款確認及名額建立各一次。</summary>
    [Theory]
    [InlineData(false, ActivationPaymentMethod.TrialCardBinding, TenantLifecycleStatus.Trial, TenantLifecycleStatus.PendingActivation, false, false)]
    [InlineData(true, ActivationPaymentMethod.TrialCardBinding, TenantLifecycleStatus.Trial, TenantLifecycleStatus.PendingActivation, false, false)]
    [InlineData(false, ActivationPaymentMethod.DirectPayment, TenantLifecycleStatus.Active, TenantLifecycleStatus.PendingSlot, false, false)]
    [InlineData(false, ActivationPaymentMethod.TrialCardBinding, TenantLifecycleStatus.PendingSlot, TenantLifecycleStatus.PendingActivation, false, false)]
    [InlineData(false, ActivationPaymentMethod.DirectPayment, TenantLifecycleStatus.Active, TenantLifecycleStatus.PendingSlot, true, false)]
    [InlineData(false, ActivationPaymentMethod.DirectPayment, TenantLifecycleStatus.Active, TenantLifecycleStatus.PendingActivation, false, true)]
    public async Task Callback_Replayed_NoDuplicateSlot(bool loseCreateResponse, ActivationPaymentMethod method,
        TenantLifecycleStatus target, TenantLifecycleStatus current, bool slotOwnershipLost, bool loseInviteResponse)
    {
        var fixture = new Fixture(diagnostics);
        Entity? submitted = null;
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            fixture.AssertKey(query);
            return submitted is null ? new EntityCollection() : new EntityCollection([fixture.Allocation]);
        });
        fixture.Sdk.Setup(sdk => sdk.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            submitted = row;
            fixture.Allocation.Id = row.Id;
            if (loseCreateResponse) throw new TimeoutException("Synthetic lost F3 response after commit.");
            return row.Id;
        });

        if (target == TenantLifecycleStatus.PendingSlot)
        {
            fixture.Allocation["new_result"] = new OptionSetValue(100000001);
            fixture.Allocation.Attributes.Remove("new_slot");
            fixture.Allocation.Attributes.Remove("new_channel");
        }
        const string order = "synthetic-activation-order";
        var pending = new ActivationIntent(fixture.Event, fixture.Tenant, order, 1m, "TWD",
            ActivationPaymentStatus.Unknown, "1", method);
        var confirmed = pending with { Status = ActivationPaymentStatus.Succeeded, Version = "2" };
        var evidence = new ActivationPaymentEvidence(true, order, 1m, "TWD", ActivationPaymentStatus.Succeeded, false);
        var intents = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        intents.SetupSequence(store => store.FindByOrderAsync(order, CancellationToken.None))
            .ReturnsAsync(pending).ReturnsAsync(confirmed);
        intents.Setup(store => store.TryRecordAsync(pending, ActivationPaymentStatus.Succeeded, evidence, CancellationToken.None))
            .ReturnsAsync(confirmed);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var lifecycle = new Mock<ITenantLifecycleStore>(MockBehavior.Strict);
        var slotId = fixture.Allocation.GetAttributeValue<EntityReference>("new_slot")?.Id;
        var transition = new TenantLifecycleChange(fixture.Tenant, fixture.Event, current, target, slotId);
        if (target != TenantLifecycleStatus.PendingSlot)
        {
            if (current == TenantLifecycleStatus.PendingSlot)
            {
                var previous = transition with { Expected = TenantLifecycleStatus.PendingActivation };
                lifecycle.Setup(store => store.CompareAndRecordAsync(previous, CancellationToken.None))
                    .ReturnsAsync(TenantLifecycleResult.Conflict);
            }
            lifecycle.SetupSequence(store => store.CompareAndRecordAsync(transition, CancellationToken.None))
                .ReturnsAsync(TenantLifecycleResult.Applied)
                .ReturnsAsync(slotOwnershipLost ? TenantLifecycleResult.Conflict : TenantLifecycleResult.AlreadyApplied);
        }
        Guid organization = Guid.NewGuid();
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var jobKey = new JobKey("GoodShepherd2", "trial-expiry", fixture.Tenant.ToString("N"));
        var jobScope = new JobScope("GoodShepherd2", organization, fixture.Tenant);
        var deadline = new DateTimeOffset(2027, 1, 3, 10, 0, 0, TimeSpan.Zero);
        if (target == TenantLifecycleStatus.Trial)
        {
            fixture.Sdk.Setup(sdk => sdk.Retrieve("account", fixture.Tenant,
                It.Is<ColumnSet>(columns => columns.Columns.Contains("new_trialenddate"))))
                .Returns(new Entity("account", fixture.Tenant)
                {
                    ["new_product"] = "GoodShepherd2", ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["new_lifecyclestatus"] = new OptionSetValue(100000002),
                    ["new_channelslot"] = new EntityReference("new_channelslot", slotId!.Value),
                    ["new_trialenddate"] = deadline.UtcDateTime
                });
            scheduler.Setup(value => value.ScheduleAsync(jobKey, deadline, jobScope, "{}", CancellationToken.None))
                .Returns(Task.CompletedTask);
        }
        var channelId = fixture.Allocation.GetAttributeValue<EntityReference>("new_channel")?.Id;
        using var menuFake = new InMemoryMenuSetService();
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        if (slotId is { } allocatedSlot && channelId is { } allocatedChannel)
        {
            fixture.Sdk.Setup(sdk => sdk.Retrieve("new_channelslot", allocatedSlot, It.IsAny<ColumnSet>()))
                .Returns(new Entity("new_channelslot", allocatedSlot)
                {
                    ["new_tenant"] = new EntityReference("account", fixture.Tenant),
                    ["new_channel"] = new EntityReference("new_linechannel", allocatedChannel),
                    ["new_slotstatus"] = new OptionSetValue(100000001)
                });
            menus.Setup(service => service.BuildForChurchAsync(It.Is<MenuSetOperationRequest>(request =>
                    request.ChannelId == allocatedChannel && request.ChurchId == fixture.Tenant &&
                    request.IdempotencyKey == fixture.Event), CancellationToken.None))
                .Returns((MenuSetOperationRequest request, CancellationToken ct) => menuFake.BuildForChurchAsync(request, ct));
        }
        var invites = new RecordingActivationInvites(loseInviteResponse);
        var callback = new ActivationCallbackHandler(new ActivationService(intents.Object, gateway.Object),
            fixture.Store, new TenantLifecycleService(lifecycle.Object),
            new TrialExpiryJob(organization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance), fixture.Manager.Object,
            menus.Object, invites);

        Assert.Null(await callback.HandleConfirmedAsync(evidence with { Authenticated = false }, CancellationToken.None));
        Assert.Empty(fixture.Manager.Invocations);
        Assert.Empty(lifecycle.Invocations);
        Assert.Empty(scheduler.Invocations);
        Assert.Empty(menus.Invocations);
        ActivationCallbackResult? first = null;
        if (loseCreateResponse || loseInviteResponse)
            await Assert.ThrowsAsync<TimeoutException>(() => callback.HandleConfirmedAsync(evidence, CancellationToken.None));
        else
            first = await callback.HandleConfirmedAsync(evidence, CancellationToken.None);
        if (slotOwnershipLost)
            await Assert.ThrowsAsync<InvalidOperationException>(() => callback.HandleConfirmedAsync(evidence, CancellationToken.None));
        else
        {
            var replay = await callback.HandleConfirmedAsync(evidence, CancellationToken.None);
            Assert.NotNull(replay);
            if (!loseCreateResponse && !loseInviteResponse) Assert.Equal(first, replay);
            Assert.Equal(confirmed, replay.Payment);
            Assert.Equal(fixture.Allocation.Id, replay.Slot.RequestId);
            Assert.Equal(target, replay.LifecycleStatus);
            Assert.Equal(target != TenantLifecycleStatus.PendingSlot, replay.MenuOperationId.HasValue);
        }
        Assert.NotNull(submitted);
        Assert.Equal("new_slotrequest", submitted.LogicalName);
        Assert.Equal(CreateFields, submitted.Attributes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(fixture.Tenant, submitted.GetAttributeValue<EntityReference>("new_tenant").Id);
        Assert.Equal(100000000, submitted.GetAttributeValue<OptionSetValue>("new_operation").Value);
        Assert.Equal(fixture.Event.ToString("D"), submitted.GetAttributeValue<string>("new_correlationid"));
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Once);
        fixture.Lease.Verify(lease => lease.MarkFaulted(), loseCreateResponse ? Times.Once() : Times.Never());
        int schedules = target == TenantLifecycleStatus.Trial ? (loseCreateResponse ? 1 : 2) : 0;
        scheduler.Verify(value => value.ScheduleAsync(jobKey, deadline, jobScope, "{}", CancellationToken.None),
            Times.Exactly(schedules));
        scheduler.VerifyNoOtherCalls();
        int menuRequests = target == TenantLifecycleStatus.PendingSlot ? 0
            : loseCreateResponse || slotOwnershipLost ? 1 : 2;
        menus.Verify(service => service.BuildForChurchAsync(It.IsAny<MenuSetOperationRequest>(), CancellationToken.None),
            Times.Exactly(menuRequests));
        menus.VerifyNoOtherCalls();
        Assert.Equal(menuRequests, invites.Attempts.Count);
        Assert.All(invites.Attempts, sent =>
        {
            Assert.Equal(confirmed, sent.Payment);
            Assert.Equal(fixture.Allocation.Id, sent.Slot.RequestId);
            Assert.Equal(channelId, sent.Slot.ChannelId);
            Assert.Equal(target, sent.LifecycleStatus);
            Assert.NotNull(sent.MenuOperationId);
            Assert.Equal(invites.Attempts[0], sent);
        });
        int allocationChecksBeforeTransition = target == TenantLifecycleStatus.PendingSlot ? 0 : loseCreateResponse ? 1 : 2;
        int totalLeases = 2 + allocationChecksBeforeTransition + menuRequests + 2 * schedules;
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Exactly(totalLeases));
        intents.Verify(store => store.TryRecordAsync(pending, ActivationPaymentStatus.Succeeded, evidence, CancellationToken.None),
            Times.Once);
        gateway.VerifyNoOtherCalls();
        if (target == TenantLifecycleStatus.PendingSlot) Assert.Empty(lifecycle.Invocations);
        else lifecycle.Verify(store => store.CompareAndRecordAsync(transition, CancellationToken.None),
            loseCreateResponse ? Times.Once() : Times.Exactly(2));
    }

    /// <summary>單一測試擁有的邀請替身，捕捉已完成的啟用結果並可中斷首次回覆。無外部傳輸。</summary>
    private sealed class RecordingActivationInvites(bool loseFirstResponse) : IActivationInviteNotifier
    {
        /// <summary>只保存此案例的合成付款及名額投影，測試結束後釋放。</summary>
        internal List<ActivationCallbackResult> Attempts { get; } = [];

        /// <summary>記錄原作業，首次注入通知逾時並保留後續重播機會。</summary>
        public Task SendAsync(ActivationCallbackResult activation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Attempts.Add(activation);
            return loseFirstResponse && Attempts.Count == 1
                ? Task.FromException(new TimeoutException("Synthetic lost invitation response."))
                : Task.CompletedTask;
        }
    }

    /// <summary>讀回其他教會的資料時立即拒絕，既不回傳該名額也不寫第二張單。</summary>
    [Fact]
    public void ForeignSlotResponse_StopsBeforeCreate()
    {
        var fixture = new Fixture(diagnostics);
        fixture.Allocation["new_tenant"] = new EntityReference("account", Guid.NewGuid());
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(new EntityCollection([fixture.Allocation]));

        Assert.Throws<InvalidOperationException>(() => fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None));
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Never);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>宮格送出前重驗名額歸屬，當前教會、Channel 或配發狀態不符時拒絕回傳 Channel 並歸還租約。</summary>
    [Theory]
    [InlineData("tenant")]
    [InlineData("channel")]
    [InlineData("released")]
    public void RequireCurrentChannel_RejectsStaleAllocation(string fault)
    {
        var fixture = new Fixture(diagnostics);
        Guid slot = Guid.NewGuid();
        Guid channel = Guid.NewGuid();
        var allocation = new ActivationSlotResult(Guid.NewGuid(), slot, channel);
        fixture.Sdk.Setup(sdk => sdk.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_channelslot", slot)
            {
                ["new_tenant"] = new EntityReference("account", fault == "tenant" ? Guid.NewGuid() : fixture.Tenant),
                ["new_channel"] = new EntityReference("new_linechannel", fault == "channel" ? Guid.NewGuid() : channel),
                ["new_slotstatus"] = new OptionSetValue(fault == "released" ? 100000000 : 100000001)
            });

        Assert.Throws<InvalidOperationException>(() => fixture.Store.RequireCurrentChannel(
            fixture.Tenant, allocation, CancellationToken.None));
        fixture.Lease.Verify(lease => lease.MarkFaulted(), Times.Once);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>同一筆成功付款重播時，歷史名額屬於其他教會就停止。若轉換中才異動，也不得排程、建宮格或再建單。</summary>
    [Theory]
    [InlineData(ActivationPaymentMethod.TrialCardBinding, false)]
    [InlineData(ActivationPaymentMethod.DirectPayment, false)]
    [InlineData(ActivationPaymentMethod.TrialCardBinding, true)]
    [InlineData(ActivationPaymentMethod.DirectPayment, true)]
    public async Task Callback_StaleSlotStopsActivationSideEffects(ActivationPaymentMethod method, bool changesDuringTransition)
    {
        var fixture = new Fixture(diagnostics);
        Guid slot = fixture.Allocation.GetAttributeValue<EntityReference>("new_slot").Id;
        var row = new Entity("new_channelslot", slot)
        {
            ["new_tenant"] = new EntityReference("account", changesDuringTransition ? fixture.Tenant : Guid.NewGuid()),
            ["new_channel"] = fixture.Allocation["new_channel"],
            ["new_slotstatus"] = new OptionSetValue(100000001)
        };
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(new EntityCollection([fixture.Allocation]));
        fixture.Sdk.Setup(sdk => sdk.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>())).Returns(row);
        var lifecycle = new Mock<ITenantLifecycleService>(MockBehavior.Strict);
        var target = method == ActivationPaymentMethod.TrialCardBinding ? TenantLifecycleStatus.Trial : TenantLifecycleStatus.Active;
        var change = new TenantLifecycleChange(fixture.Tenant, fixture.Event, TenantLifecycleStatus.PendingActivation, target, slot);
        lifecycle.Setup(service => service.TransitionAsync(change, CancellationToken.None)).Returns(() =>
        {
            row["new_tenant"] = new EntityReference("account", Guid.NewGuid());
            return Task.FromResult(TenantLifecycleResult.Applied);
        });
        var intents = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        var callback = new ActivationCallbackHandler(new ActivationService(intents.Object, gateway.Object), fixture.Store,
            lifecycle.Object, new TrialExpiryJob(Guid.NewGuid(), scheduler.Object, NullLogger<TrialExpiryJob>.Instance),
            fixture.Manager.Object, menus.Object);
        var confirmed = new ActivationIntent(fixture.Event, fixture.Tenant, "synthetic-confirmed-order", 1m, "TWD",
            ActivationPaymentStatus.Succeeded, "2", method);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            callback.ResumeConfirmedAsync(confirmed, CancellationToken.None));

        Assert.Equal("The activation allocation is no longer current.", failure.Message);
        lifecycle.Verify(service => service.TransitionAsync(change, CancellationToken.None),
            changesDuringTransition ? Times.Once() : Times.Never());
        intents.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Never);
        fixture.Sdk.Verify(sdk => sdk.Retrieve("account", fixture.Tenant,
            It.Is<ColumnSet>(columns => columns.Columns.Contains("new_trialenddate"))), Times.Never);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Exactly(changesDuringTransition ? 3 : 2));
    }

    /// <summary>
    /// 同一處理器接續兩筆已確認的正式付款。用有期限的屏障讓生命週期提交重疊，
    /// 核對各自的 F3 申請、配發、Channel、宮格作業及租約歸還。無銀行、D365 或 LINE 連線。
    /// </summary>
    [Fact]
    public async Task Activation_TwoChurchesConcurrent_DistinctSlots_Offline()
    {
        var first = new Fixture(diagnostics);
        var second = new Fixture(diagnostics);
        var churches = new[] { first, second }.ToDictionary(fixture => fixture.Tenant);
        var savedRequests = new ConcurrentDictionary<Guid, Entity>();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var owner = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        int borrowed = 0;
        int released = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        owner.Setup(manager => manager.Acquire(ct)).Returns(() =>
        {
            Interlocked.Increment(ref borrowed);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.Dispose()).Callback(() => Interlocked.Increment(ref released));
            return lease.Object;
        });
        var lifecycle = new Mock<ITenantLifecycleService>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        var bothReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int transitions = 0;
        var menuOperations = churches.Values.ToDictionary(fixture => fixture.Tenant, _ => Guid.NewGuid());
        foreach (var fixture in churches.Values)
        {
            Guid tenant = fixture.Tenant;
            Guid slot = fixture.Allocation.GetAttributeValue<EntityReference>("new_slot").Id;
            Guid channel = fixture.Allocation.GetAttributeValue<EntityReference>("new_channel").Id;
            sdk.Setup(item => item.Retrieve("account", tenant, It.IsAny<ColumnSet>()))
                .Returns(fixture.Account);
            sdk.Setup(item => item.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>()))
                .Returns(new Entity("new_channelslot", slot)
                {
                    ["new_tenant"] = new EntityReference("account", tenant),
                    ["new_channel"] = new EntityReference("new_linechannel", channel),
                    ["new_slotstatus"] = new OptionSetValue(100000001)
                });
            var change = new TenantLifecycleChange(tenant, fixture.Event, TenantLifecycleStatus.PendingActivation,
                TenantLifecycleStatus.Active, slot);
            lifecycle.Setup(service => service.TransitionAsync(change, ct)).Returns(async () =>
            {
                if (Interlocked.Increment(ref transitions) == churches.Count) bothReady.SetResult(true);
                await bothReady.Task.WaitAsync(ct);
                return TenantLifecycleResult.Applied;
            });
            menus.Setup(service => service.BuildForChurchAsync(It.Is<MenuSetOperationRequest>(request =>
                    request.ChannelId == channel && request.ChurchId == tenant &&
                    request.IdempotencyKey == fixture.Event), ct))
                .ReturnsAsync(menuOperations[tenant]);
        }
        sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            var fixture = churches[(Guid)query.Criteria.Conditions.Single(item => item.AttributeName == "new_tenant").Values[0]];
            fixture.AssertKey(query);
            return savedRequests.TryGetValue(fixture.Tenant, out var saved) ? new EntityCollection([saved]) : new EntityCollection();
        });
        sdk.Setup(item => item.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            Guid tenant = row.GetAttributeValue<EntityReference>("new_tenant").Id;
            var fixture = churches[tenant];
            Assert.Equal(CreateFields, row.Attributes.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(fixture.Event.ToString("D"), row.GetAttributeValue<string>("new_correlationid"));
            fixture.Allocation.Id = row.Id;
            Assert.True(savedRequests.TryAdd(tenant, fixture.Allocation));
            return row.Id;
        });
        var intents = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var callback = new ActivationCallbackHandler(new ActivationService(intents.Object, gateway.Object),
            new ActivationSlotRequest(owner.Object, diagnostics), lifecycle.Object,
            new TrialExpiryJob(Guid.NewGuid(), scheduler.Object, NullLogger<TrialExpiryJob>.Instance), owner.Object,
            menus.Object);
        var payments = churches.Values.Select(fixture => new ActivationIntent(fixture.Event, fixture.Tenant,
            fixture.Event.ToString("N"), 1m, "TWD", ActivationPaymentStatus.Succeeded, "2",
            ActivationPaymentMethod.DirectPayment)).ToArray();

        var results = await Task.WhenAll(payments.Select(payment => callback.ResumeConfirmedAsync(payment, ct)));

        Assert.Equal(2, transitions);
        Assert.Equal(2, savedRequests.Count);
        Assert.Equal(2, results.Select(result => result.Slot.SlotId).Distinct().Count());
        Assert.Equal(2, results.Select(result => result.MenuOperationId).Distinct().Count());
        for (int index = 0; index < results.Length; index++)
        {
            var result = results[index];
            var fixture = churches[payments[index].TenantId];
            Assert.Equal(payments[index], result.Payment);
            Assert.Equal(fixture.Allocation.Id, result.Slot.RequestId);
            Assert.Equal(fixture.Allocation.GetAttributeValue<EntityReference>("new_slot").Id, result.Slot.SlotId);
            Assert.Equal(fixture.Allocation.GetAttributeValue<EntityReference>("new_channel").Id, result.Slot.ChannelId);
            Assert.Equal(TenantLifecycleStatus.Active, result.LifecycleStatus);
            Assert.Equal(menuOperations[fixture.Tenant], result.MenuOperationId);
        }
        Assert.Equal(6, borrowed);
        Assert.Equal(borrowed, released);
        Assert.Equal(2, menus.Invocations.Count);
        sdk.Verify(item => item.Create(It.IsAny<Entity>()), Times.Exactly(2));
        intents.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>共通 SDK 與 D365 9.1 的重複鍵回覆都只依完整替代鍵讀回勝者，建立動作只送出一次。</summary>
    [Theory]
    [InlineData(unchecked((int)0x80060892))]
    [InlineData(unchecked((int)0x80040237))]
    public void ConcurrentCreate_ConfirmsWinningRequest(int errorCode)
    {
        var fixture = new Fixture(diagnostics);
        var responses = new Queue<EntityCollection>([new(), new([fixture.Allocation])]);
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            fixture.AssertKey(query);
            return responses.Dequeue();
        });
        fixture.Sdk.Setup(sdk => sdk.Create(It.IsAny<Entity>())).Throws(new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = errorCode }));

        var result = fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None);

        Assert.Equal(fixture.Allocation.Id, result.RequestId);
        Assert.Empty(responses);
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Once);
        fixture.Lease.Verify(lease => lease.MarkFaulted(), Times.Never);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>已知重複回覆查無完整鍵勝者時，保留原始 D365 錯誤並歸還租約，不能提交第二次。</summary>
    [Theory]
    [InlineData(unchecked((int)0x80060892))]
    [InlineData(unchecked((int)0x80040237))]
    public void ConcurrentCreate_WithoutExactWinnerPreservesFault(int errorCode)
    {
        var fixture = new Fixture(diagnostics);
        var primary = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = errorCode });
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            fixture.AssertKey(query);
            return new EntityCollection();
        });
        fixture.Sdk.Setup(sdk => sdk.Create(It.IsAny<Entity>())).Throws(primary);

        var observed = Record.Exception(() => fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None));

        Assert.Same(primary, observed);
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Once);
        fixture.Sdk.Verify(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Exactly(2));
        fixture.Lease.Verify(lease => lease.MarkFaulted(), Times.Once);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>名額申請已建立但回覆遺失，淘汰及歸還又同時報錯時，仍保留原始逾時。重送按原三欄鍵查回，不新增第二張申請。</summary>
    [Fact]
    public void Request_LostCreateResponseAndCleanupFailure_ResumesOriginalAllocation()
    {
        var fixture = new Fixture(diagnostics);
        var primary = new TimeoutException("Synthetic lost slot create response.");
        var cleanup = new List<string>();
        bool submitted = false;
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            fixture.AssertKey(query);
            return submitted ? new EntityCollection([fixture.Allocation]) : new EntityCollection();
        });
        fixture.Sdk.Setup(sdk => sdk.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            fixture.Allocation.Id = row.Id;
            submitted = true;
            throw primary;
        });
        fixture.Lease.Setup(lease => lease.MarkFaulted()).Callback(() => cleanup.Add("fault"))
            .Throws(new IOException("Synthetic fault-mark failure."));
        fixture.Lease.Setup(lease => lease.Dispose()).Callback(() => cleanup.Add("release"))
            .Throws(new IOException("Synthetic release failure."));

        var observed = Record.Exception(() => fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None));

        Assert.True(submitted);
        Assert.Same(primary, observed);
        Assert.Collection(cleanup, step => Assert.Equal("fault", step), step => Assert.Equal("release", step));
        var nextLease = new Mock<IClientLease>(MockBehavior.Strict);
        nextLease.SetupGet(lease => lease.Service).Returns(fixture.Sdk.Object);
        nextLease.Setup(lease => lease.Dispose());
        fixture.Manager.Setup(manager => manager.Acquire(CancellationToken.None)).Returns(nextLease.Object);
        var recovered = fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None);
        Assert.Equal(fixture.Allocation.Id, recovered.RequestId);
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Once);
        nextLease.Verify(lease => lease.Dispose(), Times.Once);
        nextLease.Verify(lease => lease.MarkFaulted(), Times.Never);
    }

    /// <summary>重查當前 Channel 遇到逾時及歸還故障時，保留原查詢例外，且無名額寫入。</summary>
    [Fact]
    public void RequireCurrentChannel_TimeoutAndReleaseFailure_PreservesTimeout()
    {
        var fixture = new Fixture(diagnostics);
        Guid slot = Guid.NewGuid();
        var primary = new TimeoutException("Synthetic slot ownership lookup timeout.");
        fixture.Sdk.Setup(sdk => sdk.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>())).Throws(primary);
        fixture.Lease.Setup(lease => lease.Dispose()).Throws(new IOException("Synthetic release failure."));
        var allocation = new ActivationSlotResult(Guid.NewGuid(), slot, Guid.NewGuid());

        var observed = Record.Exception(() => fixture.Store.RequireCurrentChannel(fixture.Tenant, allocation, CancellationToken.None));

        Assert.Same(primary, observed);
        fixture.Lease.Verify(lease => lease.MarkFaulted(), Times.Once);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>池滿的確定結果可以重播，且不得帶出任何名額或 Channel。</summary>
    [Fact]
    public void PoolFull_ReturnsTheOriginalWaitingRequest()
    {
        var fixture = new Fixture(diagnostics);
        fixture.Allocation["new_result"] = new OptionSetValue(100000001);
        fixture.Allocation.Attributes.Remove("new_slot");
        fixture.Allocation.Attributes.Remove("new_channel");
        fixture.Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryExpression>()))
            .Returns(new EntityCollection([fixture.Allocation]));

        var result = fixture.Store.Request(fixture.Tenant, fixture.Event, CancellationToken.None);

        Assert.Equal(fixture.Allocation.Id, result.RequestId);
        Assert.Null(result.SlotId);
        Assert.Null(result.ChannelId);
        fixture.Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Never);
        fixture.Lease.Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>寫入前已取消時，不能借連線、查詢或建立名額申請。</summary>
    [Fact]
    public void CancelledBeforeRequest_NeverLeasesConnection()
    {
        var fixture = new Fixture(diagnostics);
        var ct = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(() => fixture.Store.Request(fixture.Tenant, fixture.Event, ct));
        Assert.Empty(fixture.Manager.Invocations);
        Assert.Empty(fixture.Sdk.Invocations);
    }

    /// <summary>營運續配取得原配發時，已確認付款只進入生命週期與宮格，不從普通入口重建名額或叫銀行。</summary>
    [Fact]
    public async Task Activation_ManualContinuationUsesF3ResultWithoutReissuingAllocation()
    {
        var fixture = new Fixture(diagnostics);
        var ct = CancellationToken.None;
        var paid = new ActivationIntent(fixture.Event, fixture.Tenant, "manual-resume-sample", 499m, "TWD",
            ActivationPaymentStatus.Succeeded, "7", ActivationPaymentMethod.DirectPayment);
        var slot = fixture.Allocation.GetAttributeValue<EntityReference>("new_slot").Id;
        var channel = fixture.Allocation.GetAttributeValue<EntityReference>("new_channel").Id;
        var result = new ActivationSlotContinuationResult(
            new ActivationSlotContinuationKey(fixture.Tenant, ActivationSlotRequest.Allocate, fixture.Event),
            Guid.NewGuid(), fixture.Allocation.Id, slot, channel);
        fixture.Sdk.Setup(x => x.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_channelslot", slot)
            {
                ["new_tenant"] = new EntityReference("account", fixture.Tenant),
                ["new_channel"] = new EntityReference("new_linechannel", channel),
                ["new_slotstatus"] = new OptionSetValue(100000001)
            });
        var paymentStore = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        var bank = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var lifecycle = new Mock<ITenantLifecycleService>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        var change = new TenantLifecycleChange(paid.TenantId, paid.Id, TenantLifecycleStatus.PendingActivation,
            TenantLifecycleStatus.Active, slot);
        lifecycle.Setup(x => x.TransitionAsync(change, ct)).ReturnsAsync(TenantLifecycleResult.Conflict);
        var resumeChange = change with { Expected = TenantLifecycleStatus.PendingSlot };
        lifecycle.Setup(x => x.TransitionAsync(resumeChange, ct))
            .ReturnsAsync(TenantLifecycleResult.Applied);
        Guid menu = Guid.NewGuid();
        menus.Setup(x => x.BuildForChurchAsync(It.Is<MenuSetOperationRequest>(option => option.ChannelId == channel &&
            option.ChurchId == fixture.Tenant && option.IdempotencyKey == paid.Id), ct)).ReturnsAsync(menu);
        var callback = new ActivationCallbackHandler(new ActivationService(paymentStore.Object, bank.Object),
            fixture.Store, lifecycle.Object, new TrialExpiryJob(Guid.NewGuid(), scheduler.Object, NullLogger<TrialExpiryJob>.Instance),
            fixture.Manager.Object, menus.Object);

        Guid operatorId = Guid.NewGuid();
        var operatorLookup = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        operatorLookup.Setup(x => x.IsOperatorAsync(operatorId, ct)).ReturnsAsync(true);
        paymentStore.Setup(x => x.FindByTenantAsync(paid.TenantId, ct)).ReturnsAsync(paid);
        var continuation = new SlotContinuationFake(result);
        var service = new ActivationPaidSlotResume(operatorLookup.Object, paymentStore.Object, continuation);

        var completed = await service.ContinueAsync(operatorId, paid.TenantId, paid.Id, callback, ct);

        Assert.NotNull(completed);
        Assert.Equal(result.Key, continuation.Observed);
        Assert.Equal(fixture.Allocation.Id, completed.Slot.RequestId);
        Assert.Equal(TenantLifecycleStatus.Active, completed.LifecycleStatus);
        Assert.Equal(menu, completed.MenuOperationId);
        fixture.Sdk.Verify(x => x.Create(It.IsAny<Entity>()), Times.Never());
        fixture.Sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Never());
        fixture.Lease.Verify(x => x.Dispose(), Times.Exactly(2));
        paymentStore.Verify(x => x.FindByTenantAsync(paid.TenantId, ct), Times.Once());
        paymentStore.VerifyNoOtherCalls();
        bank.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>本案的權威 F3 回覆。只保存一次原作業鍵，無 I/O、憑證或背景資源。</summary>
    private sealed class SlotContinuationFake(ActivationSlotContinuationResult originalResult) : IF3ActivationSlotContinuation
    {
        /// <summary>續配收到的原作業鍵，測試用來核對帳戶及付款意圖未被切換。</summary>
        internal ActivationSlotContinuationKey? Observed { get; private set; }

        /// <summary>保留當次作業鍵並回合成 F3 正式事件，不自行改寫原付款。</summary>
        public Task<ActivationSlotContinuationResult> ResumeAsync(ActivationSlotContinuationKey original, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Null(Observed);
            Observed = original;
            return Task.FromResult(originalResult);
        }
    }

    /// <summary>每案獨立的權威教會與申請替身，以 SDK 形狀模擬 F3 讀回。</summary>
    private sealed class Fixture
    {
        /// <summary>本案已授權的教會識別。</summary>
        internal Guid Tenant { get; } = Guid.NewGuid();
        /// <summary>已核驗付款的伺服器事件識別。</summary>
        internal Guid Event { get; } = Guid.NewGuid();
        /// <summary>本案唯一 SDK 替身。</summary>
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        /// <summary>記錄本案租約借用和回收。</summary>
        internal Mock<IClientLease> Lease { get; } = new(MockBehavior.Strict);
        /// <summary>固定組織的連線 owner，記錄借用而不建立真實連線。</summary>
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        /// <summary>本案使用的真實產品轉接器。</summary>
        internal ActivationSlotRequest Store { get; }
        /// <summary>只供合成 SDK 讀回本案啟用中的測試教會。</summary>
        internal Entity Account { get; }
        /// <summary>F3 的合成配發回應。</summary>
        internal Entity Allocation { get; }

        /// <summary>建立合成教會及已配發回應。每案可覆寫 SDK 動作注入競爭。</summary>
        internal Fixture(ExceptionDiagnostics diagnostics)
        {
            Manager.Setup(owner => owner.Acquire(CancellationToken.None)).Returns(Lease.Object);
            Lease.SetupGet(lease => lease.Service).Returns(Sdk.Object);
            Lease.Setup(lease => lease.Dispose());
            Lease.Setup(lease => lease.MarkFaulted());
            Account = new Entity("account", Tenant)
            {
                ["statecode"] = new OptionSetValue(0), ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001), ["new_product"] = "GoodShepherd2"
            };
            Sdk.Setup(sdk => sdk.Retrieve("account", Tenant, It.IsAny<ColumnSet>())).Returns(Account);
            Allocation = new Entity("new_slotrequest", Guid.NewGuid())
            {
                ["new_tenant"] = new EntityReference("account", Tenant), ["new_operation"] = new OptionSetValue(100000000),
                ["new_correlationid"] = Event.ToString("D"), ["new_result"] = new OptionSetValue(100000000),
                ["new_slot"] = new EntityReference("new_channelslot", Guid.NewGuid()),
                ["new_channel"] = new EntityReference("new_linechannel", Guid.NewGuid())
            };
            Store = new ActivationSlotRequest(Manager.Object, diagnostics);
        }

        /// <summary>確認查詢條件精確包含 F3 替代鍵的三欄。</summary>
        internal void AssertKey(QueryExpression query)
        {
            Assert.Equal("new_slotrequest", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.Equal(3, query.Criteria.Conditions.Count);
            Assert.Equal(Tenant, Value("new_tenant"));
            Assert.Equal(100000000, Value("new_operation"));
            Assert.Equal(Event.ToString("D"), Value("new_correlationid"));

            object Value(string name)
            {
                var condition = Assert.Single(query.Criteria.Conditions, item => item.AttributeName == name);
                Assert.Equal(ConditionOperator.Equal, condition.Operator);
                return Assert.Single(condition.Values);
            }
        }
    }
}
