/*
 * 檔案整體說明
 * 目的與定位：G4-2 透過正式生命週期資料端驗證已入帳的同教會換版才可退役原宮格。
 * 主要流程：共用既有測試的合成組織、Published 欄鍵與嚴格租約，每案獨立準備原扣款與換版工作，
 * 以合成權威模擬外部確認或延期，逐次檢查交易包含四個共用版本及一筆換版建立或更新。
 * 故障注入與驗證：跨教會、未入帳、重複工作、過時欄標、遺失權威或交易衝突不得推進；另以兩個
 * Published lifecycle 選項向量保護試用與正式啟用均可進入換版準備。成功重入不得二次退役。
 * 每次等待外部動作之前都應歸還先前的 SDK 租約。
 * 使用邊界與維護：物件僅由單一案例擁有，無背景工作、真實憑證、LINE、D365 或付款操作。
 */
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>只使用嚴格的合成資料，驗證工作列、外部權威與 Core 的階段契約。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    /// <summary>
    /// 驗證已發布生命週期的兩個合法值都能進入宮格工作準備階段。這是離線合成測試，
    /// 只使用本案例擁有的 SDK 替身，確保 G1-3 寫入的「試用中」與既有「進行中」
    /// 都符合 G4-2 的同教會、同 Channel 及版本欄守門，且不代表 D365 實機讀回；兩個資料列分別
    /// 驗證成功準備交易與工作計畫，避免只測得其中一個合法選項。
    /// </summary>
    [Theory]
    [InlineData(100000002)]
    [InlineData(100000003)]
    public async Task TrialMenu_AcceptsPublishedTrialAndActiveLifecycleStates(int lifecycleStatus)
    {
        var fixture = new MenuFixture("success", lifecycleStatus);

        var claim = await fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default);

        Assert.Equal(TrialLifecycleOutcome.Processing, claim.Outcome);
        Assert.NotNull(claim.Plan);
        Assert.Equal(1, fixture.Transactions);
        Assert.Equal(lifecycleStatus, fixture.LifecycleStatus);
    }

    /// <summary>未入帳或同租戶雙鍵有歧義時不能交由權威選版。錯誤目的地與交易衝突也不能回傳可執行的計畫。</summary>
    [Theory]
    [InlineData("unpaid")]
    [InlineData("duplicate")]
    [InlineData("tenant")]
    [InlineData("channel")]
    [InlineData("missing")]
    [InlineData("conflict")]
    public async Task TrialMenu_RejectsInvalidAuthorityBeforeLink(string fault)
    {
        var fixture = new MenuFixture(fault);
        if (fault == "conflict")
            await Assert.ThrowsAsync<TimeoutException>(() => fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default));
        else
            await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() =>
                fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default));
        Assert.Null(fixture.Swap);
        Assert.Equal(fault == "conflict" ? 1 : 0, fixture.Transactions);
        Assert.Equal(fault is "tenant" or "channel" or "conflict" ? 2 : 1, fixture.Data.LeaseDisposals);
        fixture.Authority.Verify(a => a.LinkAndVerifyAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Never);
        fixture.Authority.Verify(a => a.RetireOriginalAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>同一工作重入不能借用別人的有效租約。竄改欄標與提前退役都遭拒絕，延期仍保留原狀態。</summary>
    [Fact]
    public async Task TrialMenu_RequiresCurrentFenceAndVerifiedDestination()
    {
        var fixture = new MenuFixture("deferred");
        var plan = Assert.IsType<TrialMenuSwapPlan>((await fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default)).Plan);
        var concurrent = await fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default);
        Assert.Equal(TrialLifecycleOutcome.Processing, concurrent.Outcome);
        Assert.Null(concurrent.Plan);
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() =>
            fixture.Store.LinkAndVerifyAsync(plan with { Fence = plan.Fence + 1 }, default));
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => fixture.Store.RetireOriginalAsync(plan, default));
        Assert.Equal(TrialLifecycleOutcome.Processing, await fixture.Store.LinkAndVerifyAsync(plan, default));
        Assert.Equal(100000000, fixture.Swap!.GetAttributeValue<OptionSetValue>("new_swapstatus").Value);
        Assert.Equal(1, fixture.Transactions);
        Assert.Equal(6, fixture.Data.LeaseDisposals);
        fixture.Authority.Verify(a => a.RetireOriginalAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>模擬原工作逾期後重新取得執行權。必須沿用兩版及原列主鍵，舊計畫即使改寫期限也不能執行。</summary>
    [Fact]
    public async Task TrialMenu_TakeoverKeepsOriginalOperationAndRejectsFormerWorker()
    {
        var fixture = new MenuFixture("takeover");
        var first = Assert.IsType<TrialMenuSwapPlan>((await fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default)).Plan);
        var expiry = DateTime.UtcNow.AddMinutes(-1);
        fixture.Swap!["new_preparedon"] = expiry.AddMinutes(-1);
        fixture.Swap!["new_leaseexpireson"] = fixture.Job["new_leaseexpireson"] = expiry;
        var next = Assert.IsType<TrialMenuSwapPlan>((await fixture.Store.PrepareDestinationAsync(Scope, Scope.TenantId, default)).Plan);
        Assert.Equal(first with { Fence = first.Fence + 1, LeaseExpiresAtUtc = next.LeaseExpiresAtUtc }, next);
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => fixture.Store.LinkAndVerifyAsync(first, default));
        fixture.Authority.Verify(a => a.LinkAndVerifyAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(2, fixture.Transactions);
        Assert.Equal(5, fixture.Data.LeaseDisposals);
    }

    /// <summary>由 Core 跑過準備、連結與退役，工作及換版同交易完成。重跑原案只能回覆已完成，不可重做外部動作。</summary>
    [Fact]
    public async Task TrialMenu_CompletesAndReplaysWithoutAdditionalExternalCalls()
    {
        var fixture = new MenuFixture("success");
        var service = new TrialMenuSwapService(fixture.Store);
        Assert.Equal(TrialLifecycleOutcome.Applied, await service.RunAsync(Scope, Scope.TenantId, default));
        Assert.Equal(TrialLifecycleOutcome.AlreadyApplied, await service.RunAsync(Scope, Scope.TenantId, default));
        Assert.Equal(100000003, fixture.Swap!.GetAttributeValue<OptionSetValue>("new_swapstatus").Value);
        Assert.Equal(100000002, fixture.Job.GetAttributeValue<OptionSetValue>("new_jobstatus").Value);
        Assert.False(fixture.Job.Contains("new_leaseexpireson"));
        Assert.Equal(3, fixture.Transactions);
        Assert.Equal(7, fixture.Data.LeaseDisposals);
        fixture.Authority.Verify(a => a.ResolveAsync(It.IsAny<TrialMenuBinding>(), It.IsAny<CancellationToken>()), Times.Once);
        fixture.Authority.Verify(a => a.LinkAndVerifyAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Once);
        fixture.Authority.Verify(a => a.RetireOriginalAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>每案自行擁有 SDK 雙替身與資料列，資料端歸還租約時記數。沒有共用可變快照或須背景清理的資源。</summary>
    private sealed class MenuFixture
    {
        /// <summary>具備 CR-A-021 的完整排程與固定組織身分，沿用既有租約計數。</summary>
        internal Scenario Data { get; } = new(string.Empty, "reconcile-ready");
        /// <summary>只允許預期的操作與兩個宮格主鍵，避免測試意外放行錯誤外部要求。</summary>
        internal Mock<ITrialMenuDestinationAuthority> Authority { get; } = new(MockBehavior.Strict);
        /// <summary>被測正式入口，外部權威缺件時仍須維持原工作。</summary>
        internal D365TrialLifecycleStore Store { get; }
        /// <summary>原扣款同交易建立的待執行工作，與換版列共享欄標。</summary>
        internal Entity Job { get; }
        /// <summary>只在建立交易通過後可讀回，期間不替換正式主鍵。</summary>
        internal Entity? Swap { get; private set; }
        /// <summary>外送交易次數含逾時，供驗證禁止盲目重試。</summary>
        internal int Transactions { get; private set; }
        /// <summary>本案例注入的 account lifecycle 原始選項，讓兩個 Published 向量各自可辨識。</summary>
        internal int LifecycleStatus { get; }

        /// <summary>每個故障只改變一項假設，讓交易、權威及租約的斷言能定位錯誤。</summary>
        internal MenuFixture(string fault, int lifecycleStatus = 100000003)
        {
            LifecycleStatus = lifecycleStatus;
            var tenant = Scope.TenantId;
            var channel = Guid.NewGuid();
            var operation = Guid.NewGuid();
            var original = Guid.NewGuid();
            var destination = Guid.NewGuid();
            var slot = new Entity("new_channelslot", Guid.NewGuid())
            {
                RowVersion = "2", ["statecode"] = new OptionSetValue(0), ["new_tenant"] = new EntityReference("account", tenant),
                ["new_channel"] = new EntityReference("new_linechannel", channel),
                ["new_slotstatus"] = new OptionSetValue((int)SlotStatus.Allocated)
            };
            var account = new Entity("account", tenant)
            {
                RowVersion = "1", ["statecode"] = new OptionSetValue(0), ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
                ["new_lifecyclestatus"] = new OptionSetValue(lifecycleStatus), ["new_channelslot"] = slot.ToEntityReference(),
                ["new_trialgeneration"] = "0000000000000000007"
            };
            Entity Work(string table) => new(table, Guid.NewGuid())
            {
                RowVersion = "3", ["statecode"] = new OptionSetValue(0), ["new_tenantid"] = account.ToEntityReference(),
                ["new_trialid"] = account.ToEntityReference(), ["new_generation"] = account["new_trialgeneration"],
                ["new_operationid"] = operation.ToString("D"), ["new_fence"] = "0000000000000000001"
            };
            var claim = Work("new_gs2trialclaim");
            claim["new_claimstatus"] = new OptionSetValue(100000002);
            claim["new_action"] = new OptionSetValue(100000000);
            claim["new_providerstatus"] = fault == "unpaid" ? "unknown" : "1C400";
            Job = Work("new_gs2trialjob");
            Job["new_jobkind"] = new OptionSetValue(100000008);
            Job["new_jobkey"] = "trial-menu-swap-" + operation.ToString("D");
            Job["new_jobstatus"] = new OptionSetValue(100000000);
            Job["new_dueon"] = DateTime.UtcNow.AddMinutes(-5);
            Store = new D365TrialLifecycleStore(Data.Manager.Object, new SchedulingOptions("GoodShepherd2",
                Scope.OrganizationId, "Server=localhost;Database=G4CandidateTests;Encrypt=True;TrustServerCertificate=False"),
                trialMenus: fault == "missing" ? null : Authority.Object);
            Data.Sdk.Setup(s => s.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns((string table, Guid id, ColumnSet _) => table switch
                {
                    "account" when id == tenant => account,
                    "new_channelslot" when id == slot.Id => slot,
                    "new_menuset" when id == original || id == destination => new Entity(table, id)
                    {
                        ["statecode"] = new OptionSetValue(0),
                        ["new_tenantid"] = new EntityReference("account", fault == "tenant" ? Guid.NewGuid() : tenant),
                        ["new_channelid"] = new EntityReference("new_linechannel", fault == "channel" ? Guid.NewGuid() : channel)
                    },
                    _ => throw new InvalidOperationException()
                });
            Data.Sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase raw) =>
            {
                var query = Assert.IsType<QueryExpression>(raw);
                Assert.Equal(2, query.TopCount);
                Assert.Equal(tenant, Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
                var row = query.EntityName switch
                {
                    "new_gs2trialclaim" => claim, "new_gs2trialjob" => Job, "new_gs2menuswap" => Swap,
                    _ => throw new InvalidOperationException()
                };
                var result = new EntityCollection();
                if (row != null) result.Entities.Add(row);
                if (fault == "duplicate" && row == Job) result.Entities.Add(Job);
                return result;
            });
            Data.Sdk.Setup(s => s.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
            {
                Transactions++;
                var transaction = Assert.IsType<ExecuteTransactionRequest>(raw);
                Assert.Equal(5, transaction.Requests.Count);
                if (fault == "conflict") throw new TimeoutException();
                foreach (var request in transaction.Requests)
                {
                    if (request is CreateRequest create)
                    {
                        Assert.Null(Swap);
                        Swap = create.Target;
                        Swap.RowVersion = "4";
                        Swap["statecode"] = new OptionSetValue(0);
                        continue;
                    }
                    var update = Assert.IsType<UpdateRequest>(request);
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                    var target = update.Target.LogicalName switch
                    {
                        "account" => account, "new_channelslot" => slot, "new_gs2trialclaim" => claim,
                        "new_gs2trialjob" => Job, "new_gs2menuswap" => Swap!,
                        _ => throw new InvalidOperationException()
                    };
                    Assert.Equal(target.Id, update.Target.Id);
                    Assert.Equal(target.RowVersion, update.Target.RowVersion);
                    foreach (var field in update.Target.Attributes)
                    {
                        if (field.Value == null) target.Attributes.Remove(field.Key);
                        else target[field.Key] = field.Value;
                    }
                }
                return new ExecuteTransactionResponse();
            });
            Authority.Setup(a => a.ResolveAsync(new TrialMenuBinding(Scope, slot.Id, channel, 7, operation), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    Assert.Equal(fault == "takeover" && Swap != null ? 3 : 1, Data.LeaseDisposals);
                    return (original, destination);
                });
            Authority.Setup(a => a.LinkAndVerifyAsync(It.Is<TrialMenuSwapPlan>(p => p.OperationId == operation &&
                p.TrialMenuSetId == original && p.ActiveMenuSetId == destination), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    Assert.Equal(fault == "deferred" ? 6 : 3, Data.LeaseDisposals);
                    return fault != "deferred";
                });
            Authority.Setup(a => a.RetireOriginalAsync(It.IsAny<TrialMenuSwapPlan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    Assert.Equal(5, Data.LeaseDisposals);
                    Assert.Equal(100000002, Swap!.GetAttributeValue<OptionSetValue>("new_swapstatus").Value);
                    return true;
                });
        }
    }
}
