/*
 * 檔案整體說明
 * 目的與定位：F9 正式 DataverseApprovalService 的離線契約，保護跨程序唯一勝者、憑證、過期、F8 即時授權、平台／教會 scope 分流、typed event 重播及同租戶決定者資訊。
 * 主要功能與流程：合成 SDK 僅替換外部邊界，兩個獨立服務透過共同資料模型及真實 UpdateRequest 的 RowVersion 條件競爭；Barrier 強制同時到達 CAS，不能靠同一服務的應用鎖取得綠燈。
 * 故障注入與斷言：專用用途攔截、偽 token、過期、撤權、metadata、CAS回讀及雙清理故障均須拒絕或保留原例外；另重現 D365 只在 Entity|Attributes 回覆中提供已發布的唯一鍵。100個同時在途候選只能接受32個，其餘立即拒絕且不借lease，排空後計數歸零。不同教會同用 Channel 時按原 account 與 Contact 分流；typed F9 handler 中斷後，僅相同原事件可續作。
 * 使用邊界與維護：資料只在 fixture 存續，SDK 不開網路、不讀 Secrets；診斷雙關不建立檔案或 LINE consumer。每案先 drain 服務再關診斷與 Barrier，失敗路徑仍 await 清理；這些結果不是實機 CAS 或手機投遞證據。
 */
using System.Globalization;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Approvals.Tests;

/// <summary>直接測正式服務的安全與原子性；合成邊界不實作產品的授權或決定演算法。</summary>
public sealed class ApprovalServiceTests
{
    /// <summary>兩服務同時送出相同版本，只有資料庫 CAS 勝者 Applied，另一人取得完整已決定終態。</summary>
    [Fact]
    public async Task Decide_TwoConcurrent_OnlyOneApplied()
    {
        await using var f = new Fixture();
        using var barrier = new Barrier(2);
        f.BeforeUpdate = () => Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
        var results = await Task.WhenAll(Task.Run(() => f.First.DecideAsync(f.Input, f.Actor)), Task.Run(() => f.Second.DecideAsync(f.Input, f.Other)));
        Assert.Single(results, x => x.Kind == ApprovalOutcomeKind.Applied);
        Assert.Single(results, x => x.Kind == ApprovalOutcomeKind.AlreadyDecided);
        Assert.Equal(2, f.UpdateAttempts);
        Assert.Equal(1, f.AppliedUpdates);
        Assert.Equal(2, f.PolicyCalls);
    }

    /// <summary>第二個已授權 Actor 取得真正第一決定者與 UTC 時間，不能把目前 Actor 名稱套上既有結果。</summary>
    [Fact]
    public async Task Decide_SecondActor_GetsAlreadyDecidedWithName()
    {
        await using var f = new Fixture();
        Assert.Equal(ApprovalOutcomeKind.Applied, (await f.First.DecideAsync(f.Input, f.Actor)).Kind);
        var result = await f.Second.DecideAsync(f.Input, f.Other);
        Assert.Equal(ApprovalOutcomeKind.AlreadyDecided, result.Kind);
        Assert.Equal("第一決定者", result.ByName);
        Assert.Equal(Fixture.Now, result.At);
        Assert.Equal(1, f.AppliedUpdates);
    }

    /// <summary>本 Host 專用用途沿原卡核憑證後拒絕通用提交；同服務的其他用途仍走原 CAS。</summary>
    [Theory]
    [InlineData("memberregistration", ApprovalOutcomeKind.Forbidden, 0)]
    [InlineData("expense", ApprovalOutcomeKind.Applied, 1)]
    public async Task Decide_DedicatedTypeCannotUseGenericDecision(string type, ApprovalOutcomeKind expected, int writes)
    {
        await using var fixture = new Fixture();
        fixture.Row["new_type"] = type;
        await using var service = fixture.CreateDedicatedDecisionService();
        var result = await service.DecideAsync(fixture.Input, fixture.Actor);

        Assert.Equal(expected, result.Kind);
        Assert.Equal(writes, fixture.UpdateAttempts);
        Assert.Equal(writes, fixture.PolicyCalls);
    }

    /// <summary>偽造同長度 token 必須 Invalid 且不得更新或輸出姓名；固定時間 hash 比對由正式服務執行。</summary>
    [Fact]
    public async Task Decide_ForgedToken_Invalid()
    {
        await using var f = new Fixture();
        var result = await f.First.DecideAsync(f.Input with { Token = new string('a', 64) }, f.Actor);
        Assert.Equal(new ApprovalOutcome(ApprovalOutcomeKind.Invalid), result);
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>到期邊界不允許寫入，預期拒絕仍須歸還全部 lease。</summary>
    [Fact]
    public async Task Decide_Expired_Expired()
    {
        await using var f = new Fixture();
        f.Row["new_expiresat"] = Fixture.Now.UtcDateTime;
        Assert.Equal(new ApprovalOutcome(ApprovalOutcomeKind.Expired), await f.First.DecideAsync(f.Input, f.Actor));
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>權限於同服務兩次呼叫間撤回，第二次必須重新走 F8，不能由 token 或先前結果放行。</summary>
    [Fact]
    public async Task Decide_ActorLacksPermission_Forbidden()
    {
        await using var f = new Fixture();
        f.Allowed = false;
        Assert.Equal(new ApprovalOutcome(ApprovalOutcomeKind.Forbidden), await f.First.DecideAsync(f.Input, f.Actor));
        Assert.Equal(1, f.PolicyCalls);
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>跨產品及跨租戶 Actor 不能從有效 token 得到原審核內容，甚至不能呼叫 F8。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Decide_WrongBoundary_Forbidden(bool product)
    {
        await using var f = new Fixture();
        var actor = product ? f.Actor with { Product = "GoodButler" } : f.Actor with { TenantId = Guid.NewGuid() };
        Assert.Equal(new ApprovalOutcome(ApprovalOutcomeKind.Forbidden), await f.First.DecideAsync(f.Input, actor));
        Assert.Equal(0, f.PolicyCalls);
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>未知 SDK fault 不能變成 Invalid；同一例外物件向外傳遞且 fault 後確定歸還租約。</summary>
    [Fact]
    public async Task Decide_UnknownFault_PreservesFailureAndReleases()
    {
        await using var f = new Fixture();
        var expected = new IOException("synthetic");
        f.BeforeQuery = () => throw expected;
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(() => f.First.DecideAsync(f.Input, f.Actor)));
        Assert.Equal(1, f.Faulted);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>metadata 的 CAS 或 Active 唯一鍵不完整時，任何寫入前拒絕；不降級成應用鎖。</summary>
    [Theory]
    [InlineData("concurrency")]
    [InlineData("key")]
    [InlineData("organization")]
    public async Task Decide_UnprovenCapability_ThrowsBeforeWrite(string fault)
    {
        await using var f = new Fixture();
        if (fault == "concurrency") Fixture.Set(f.Metadata, "IsOptimisticConcurrencyEnabled", false);
        else if (fault == "key") Fixture.Set(f.Metadata.Keys[0], "EntityKeyIndexStatus", EntityKeyIndexStatus.Pending);
        else f.ActualOrganization = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.First.DecideAsync(f.Input, f.Actor));
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>
    /// 模擬 D365 9.1 在 Entity-only 回覆中不附 Keys。正式決定流程必須要求已發布欄位範圍，
    /// 找到精確的 Active 唯一鍵後才執行一次 CAS，且租約仍全部歸還。
    /// </summary>
    [Fact]
    public async Task Decide_PublishedKeysReturnedOnlyWithAttributes_AppliesOnce()
    {
        await using var f = new Fixture { OmitKeysUnlessAttributesRequested = true };
        Assert.Equal(ApprovalOutcomeKind.Applied, (await f.First.DecideAsync(f.Input, f.Actor)).Kind);
        Assert.Equal(1, f.UpdateAttempts);
        Assert.Equal(1, f.AppliedUpdates);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>SDK 正在讀取時關閉服務，必須等待它完成且歸還租約；關閉後新操作立即拒絕，沒有背景遺留。</summary>
    [Fact]
    public async Task Dispose_InFlightRead_DrainsBeforeCompletionAndRefusesNewWork()
    {
        await using var f = new Fixture();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        f.BeforeQuery = () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); };
        var operation = Task.Run(() => f.First.DecideAsync(f.Input, f.Actor));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        var close = f.First.DisposeAsync().AsTask();
        try
        {
            Assert.False(close.IsCompleted);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => f.First.DecideAsync(f.Input, f.Actor));
            Assert.Equal(0, f.Released);
        }
        finally { release.Set(); await operation; await close; }
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>呼叫端在 SDK 讀取中取消不能提前歸還仍在執行的租約；讀取返回後拒絕更新且淘汰不確定服務。</summary>
    [Fact]
    public async Task Decide_CancellationDuringRead_WaitsAndReturnsLease()
    {
        await using var f = new Fixture(); using var cancel = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        f.BeforeQuery = () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); };
        var operation = Task.Run(() => f.First.DecideAsync(f.Input, f.Actor, cancel.Token));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); cancel.Cancel();
        try { Assert.False(operation.IsCompleted); Assert.Equal(0, f.Released); }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.Equal(0, f.UpdateAttempts); Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>CAS 已完成後才取消，必須回 Applied；不能以後到取消掩蓋已提交事實，讓 caller 誤認可重送。</summary>
    [Fact]
    public async Task Decide_CancelAfterCommit_ReportsApplied()
    {
        await using var f = new Fixture(); using var cancel = new CancellationTokenSource();
        f.AfterUpdate = cancel.Cancel;
        Assert.Equal(ApprovalOutcomeKind.Applied, (await f.First.DecideAsync(f.Input, f.Actor, cancel.Token)).Kind);
        Assert.Equal(1, f.AppliedUpdates); Assert.Equal(0, f.Faulted);
    }

    /// <summary>建立使用正式事件唯一鍵，資料庫只保存三十二位元組亂數的 SHA-256；卡片可被真 parser 解析且第二次同事件不能重建。</summary>
    [Fact]
    public async Task Create_HashOnlyAndUniqueEvent_CardUsesCanonicalAction()
    {
        await using var f = new Fixture();
        var card = await f.First.CreateAsync(f.Request);
        var input = InputFrom(card);
        Assert.Equal(card.ApprovalId, input.ApprovalId); Assert.Equal(Fixture.Now.AddMinutes(5), card.ExpiresAt);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(input.Token))), f.Row.GetAttributeValue<string>("new_tokenhash"));
        Assert.DoesNotContain(f.Row.Attributes, p => p.Value is string text && text.Contains(input.Token, StringComparison.Ordinal));
        Assert.DoesNotContain(input.Token, card.ToString(), StringComparison.Ordinal);
        await Assert.ThrowsAsync<ApprovalEventAlreadyExistsException>(() => f.Second.CreateAsync(f.Request));
        Assert.Equal(2, f.CreateCalls); Assert.Equal(1, f.Created);
    }

    /// <summary>傳輸在提交後逾時，只能換新租約依同正式 ID 讀回；不得重送 Create 或換 token，且最後可安全決定。</summary>
    [Fact]
    public async Task Create_UnknownCommitted_ReadsSameIdWithNewLeaseAndNeverResends()
    {
        await using var f = new Fixture(); f.CreateFaultAfterCommit = true;
        var card = await f.First.CreateAsync(f.Request);
        Assert.Equal(f.Row.Id, card.ApprovalId); Assert.Equal(1, f.CreateCalls); Assert.Equal(1, f.Created);
        Assert.Equal(2, f.Acquired); Assert.Equal(2, f.Released); Assert.Equal(1, f.Faulted);
        Assert.Equal(ApprovalOutcomeKind.Applied, (await f.First.DecideAsync(InputFrom(card), f.Actor)).Kind);
    }

    /// <summary>未知提交但新租約找不到同 ID，仍保留原 timeout，不能默認成功、重建或發布未持久化卡片。</summary>
    [Fact]
    public async Task Create_UnknownNotCommitted_PreservesOriginalAndNeverResends()
    {
        await using var f = new Fixture(); var expected = new TimeoutException("synthetic");
        f.BeforeCreate = () => throw expected;
        Assert.Same(expected, await Assert.ThrowsAsync<TimeoutException>(() => f.First.CreateAsync(f.Request)));
        Assert.Equal(1, f.CreateCalls); Assert.Equal(0, f.Created); Assert.Equal(2, f.Acquired); Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>建立已獲 SDK 確認後才取消仍須讀回完整持久化事實，不能回報可安全重送的取消。</summary>
    [Fact]
    public async Task Create_CancelAfterCommit_ReturnsConfirmedCard()
    {
        await using var f = new Fixture(); using var cancel = new CancellationTokenSource(); f.AfterCreate = cancel.Cancel;
        var card = await f.First.CreateAsync(f.Request, cancel.Token);
        Assert.Equal(f.Row.Id, card.ApprovalId); Assert.Equal(1, f.Created); Assert.Equal(1, f.CreateCalls); Assert.Equal(0, f.Faulted);
    }

    /// <summary>模擬首張卡已建立但發送前 Host 中斷。跨實例重建同一憑證、正式 ID 和原效期，無第二次 Create 或更新。</summary>
    [Fact]
    public async Task CreateOrRecover_PlatformRestartUsesSameCardAndOriginalExpiry()
    {
        await using var f = new Fixture();
        using var signer = new SyntheticCardProtector();
        await using var original = f.CreateService(PlatformPolicy(f, f.Request), signer);
        var first = await original.CreateOrRecoverAsync(f.Request);
        await original.DisposeAsync();

        await using var restarted = f.CreateService(PlatformPolicy(f, f.Request), signer);
        var resumed = await restarted.CreateOrRecoverAsync(f.Request);
        Assert.Equal(InputFrom(first), InputFrom(resumed));
        Assert.Equal(first.ExpiresAt, resumed.ExpiresAt);
        Assert.Equal(1, f.CreateCalls);
        Assert.Equal(1, f.Created);
        Assert.Equal(0, f.UpdateAttempts);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>注入教會範圍、舊版、到期、結案及摘要不符，全部拒絕且不增加已建立的審核或消耗現有憑證。</summary>
    [Theory]
    [InlineData("church")]
    [InlineData("stale")]
    [InlineData("expired")]
    [InlineData("decided")]
    [InlineData("hash")]
    public async Task CreateOrRecover_RejectsInvalidPlatformRowWithoutWrite(string scenario)
    {
        await using var f = new Fixture();
        using var signer = new SyntheticCardProtector();
        await using var original = f.CreateService(PlatformPolicy(f, f.Request), signer);
        await original.CreateOrRecoverAsync(f.Request);
        if (scenario == "hash") f.Row["new_tokenhash"] = new string('0', 64);
        if (scenario == "expired") f.Row["new_expiresat"] = Fixture.Now.UtcDateTime;
        if (scenario == "decided") f.Row["new_status"] = new OptionSetValue(100000003);
        var recoveryPolicy = PlatformPolicy(f, f.Request, scenario != "church", scenario != "stale");
        await using var restarted = f.CreateService(recoveryPolicy, signer);

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => restarted.CreateOrRecoverAsync(f.Request));
        Assert.Equal(1, f.CreateCalls);
        Assert.Equal(0, f.UpdateAttempts);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>本案例固定平台與權威同版判定，拒絕兩種情境時不能退回教會建立。</summary>
    private static IApprovalScopePolicy PlatformPolicy(Fixture f, ApprovalRequest request,
        bool isPlatform = true, bool isCurrent = true)
    {
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(p => p.IsPlatformTenant(f.TenantId)).Returns(isPlatform);
        scope.Setup(p => p.ValidatePlatformCreateAsync(It.IsAny<IOrganizationService>(), request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(isCurrent);
        return scope.Object;
    }

    /// <summary>本案例專用短命測試密碼學 owner。測試結束清除金鑰，從不讀取 Host 或機器密鑰。</summary>
    private sealed class SyntheticCardProtector : IPlatformApprovalCardProtector, IDisposable
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

        /// <summary>產生確定性的同案憑證，寄存器上的正式 ID 變化時必須產生不同結果。</summary>
        public void Derive(Guid organizationId, Guid approvalId, ApprovalRequest request, Span<byte> credential)
        {
            Span<byte> input = stackalloc byte[48];
            organizationId.TryWriteBytes(input[..16]);
            approvalId.TryWriteBytes(input[16..32]);
            request.SubjectId.TryWriteBytes(input[32..]);
            HMACSHA256.HashData(key, input, credential);
        }

        /// <summary>確定性清除測試 owner 所持有的複本。</summary>
        public void Dispose() => CryptographicOperations.ZeroMemory(key);
    }

    /// <summary>固定平台 account 的建立必須經選擇性權威 policy，且 Create 完成後只由 service 歸還租約。</summary>
    [Fact]
    public async Task Create_PlatformTenant_UsesScopePolicyAndReleasesLease()
    {
        await using var f = new Fixture();
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(p => p.IsPlatformTenant(f.TenantId)).Returns(true);
        scope.Setup(p => p.ValidatePlatformCreateAsync(It.IsAny<IOrganizationService>(), f.Request,
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var service = f.CreateService(scope.Object);

        ApprovalCard card = await service.CreateAsync(f.Request);
        await service.DisposeAsync();

        Assert.Equal(f.Row.Id, card.ApprovalId);
        scope.Verify(p => p.ValidatePlatformCreateAsync(It.IsAny<IOrganizationService>(), f.Request,
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>平台決定須先以權威案件與 Actor policy 驗證，再走既有即時 F8，並完成 CAS 及租約歸還。</summary>
    [Fact]
    public async Task Decide_PlatformTenant_ValidatesScopeBeforeF8AndReleasesLease()
    {
        await using var f = new Fixture();
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(p => p.IsPlatformTenant(f.TenantId)).Returns(true);
        scope.Setup(p => p.ValidatePlatformDecisionAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "expense", "new_event", It.IsAny<Guid>(), f.Actor, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var service = f.CreateService(scope.Object);

        ApprovalOutcome outcome = await service.DecideAsync(f.Input, f.Actor);
        await service.DisposeAsync();

        Assert.Equal(ApprovalOutcomeKind.Applied, outcome.Kind);
        scope.Verify(p => p.ValidatePlatformDecisionAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "expense", "new_event", It.IsAny<Guid>(), f.Actor, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, f.PolicyCalls);
        Assert.Equal(1, f.AppliedUpdates);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>平台 postback Actor 只由 policy 根據已驗 Channel 與來源解析，不落入教會名額／Contact 路徑。</summary>
    [Fact]
    public async Task Resolve_PlatformTenant_UsesScopePolicyAndReleasesLease()
    {
        await using var f = new Fixture();
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(p => p.IsPlatformTenant(f.TenantId)).Returns(true);
        scope.Setup(p => p.ResolvePlatformActorAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "expense", "new_event", It.IsAny<Guid>(), "1", Fixture.LineUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(f.Actor);
        var service = f.CreateService(scope.Object);

        Actor? actor = await service.ResolveAsync(f.Input.ApprovalId, "1", Fixture.LineUserId);
        await service.DisposeAsync();

        Assert.Equal(f.Actor, actor);
        scope.Verify(p => p.ResolvePlatformActorAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "expense", "new_event", It.IsAny<Guid>(), "1", Fixture.LineUserId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>F9 CAS 已提交而產品處理中斷時，只能以同一 token／事件 ID 重播；F9 不重做 CAS，產品 handler 可冪等補完。</summary>
    [Fact]
    public async Task Dispatch_TypedEvent_HandlerFailure_ReplaySameEventResumesAfterSingleF9Cas()
    {
        await using var f = new Fixture();
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(p => p.IsPlatformTenant(f.TenantId)).Returns(true);
        scope.Setup(p => p.ValidatePlatformCreateAsync(It.IsAny<IOrganizationService>(), It.IsAny<ApprovalRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        Guid subjectId = Guid.NewGuid();
        scope.Setup(p => p.ResolvePlatformActorAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "tenantapplication_v1", "new_tenantapplication", subjectId, "1", Fixture.LineUserId,
            It.IsAny<CancellationToken>())).ReturnsAsync(f.Actor);
        scope.Setup(p => p.ValidatePlatformDecisionAsync(It.IsAny<IOrganizationService>(), f.TenantId,
            "tenantapplication_v1", "new_tenantapplication", subjectId, f.Actor,
            It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var request = new ApprovalRequest("tenantapplication_v1", f.TenantId, "new_tenantapplication",
            subjectId, "開通審核", [], ["資料不足", "資格不符"], TimeSpan.FromMinutes(5), "onboarding_review");
        await using var service = f.CreateService(scope.Object);
        ApprovalCard card = await service.CreateAsync(request);
        ApprovalDecisionInput input = InputFrom(card);
        var processor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict);
        processor.Setup(x => x.CanHandle(It.Is<ApprovalTypedEvent>(e => e.ApprovalId == card.ApprovalId && e.Type == request.Type)))
            .Returns(true);
        processor.SetupSequence(x => x.ValidateAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Approve, null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApprovalTypedDispatchStatus.ChecklistIncomplete)
            .ReturnsAsync(ApprovalTypedDispatchStatus.Ready);
        int calls = 0;
        processor.Setup(x => x.HandleAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Approve, null,
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Assert.Equal(f.Acquired, f.Released);
                return ++calls == 1
                    ? Task.FromException<ApprovalTypedDispatchStatus>(new IOException("synthetic product CAS interruption"))
                    : Task.FromResult(ApprovalTypedDispatchStatus.Applied);
            });

        var incomplete = await service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.ChecklistIncomplete, incomplete.Status);
        Assert.Equal(0, f.UpdateAttempts);
        await Assert.ThrowsAsync<IOException>(() => service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object));
        var differentDecision = await service.DispatchAsync(input with { Decision = ApprovalDecision.Reject, ReasonIndex = 0 },
            "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.AlreadyProcessed, differentDecision.Status);
        ApprovalTypedDispatchResult resumed = await service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object);

        Assert.Equal(ApprovalTypedDispatchStatus.Applied, resumed.Status);
        Assert.Equal(1, f.AppliedUpdates);
        Assert.Equal(1, f.UpdateAttempts);
        Assert.Equal(f.Acquired, f.Released);
        processor.Verify(x => x.HandleAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Approve, null,
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>未註冊的業務型別回 NotHandled 且不消耗 F9；呼叫端仍可走原有核准／駁回流程。</summary>
    [Fact]
    public async Task Dispatch_UnregisteredType_DoesNotChangeExistingF9State()
    {
        await using var f = new Fixture();
        var processor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict);
        processor.Setup(x => x.CanHandle(It.IsAny<ApprovalTypedEvent>())).Returns(false);
        var service = f.CreateService(null);
        ApprovalCard card = await service.CreateAsync(f.Request);

        ApprovalTypedDispatchResult result = await service.DispatchAsync(InputFrom(card), "1", Fixture.LineUserId,
            processor.Object);

        Assert.Equal(ApprovalTypedDispatchStatus.NotHandled, result.Status);
        Assert.Equal(100000000, f.Row.GetAttributeValue<OptionSetValue>("new_status").Value);
        Assert.Equal(0, f.UpdateAttempts);
        processor.Verify(x => x.HandleAsync(It.IsAny<ApprovalTypedEvent>(), It.IsAny<Actor>(), It.IsAny<ApprovalDecision>(), It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>教會 typed F9 必須沿已驗 Channel、來源 Contact 與即時 F8 分派，且同 Channel 的兩教會各自保留原租戶；handler 中斷後只可用同卡續作。</summary>
    [Fact]
    public async Task Dispatch_TypedChurchEvents_ResolvesEachOriginalTenantAndReplaysSameEvent()
    {
        await using var first = new Fixture();
        await using var second = new Fixture();
        var firstScope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        var secondScope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        firstScope.Setup(policy => policy.IsPlatformTenant(first.TenantId)).Returns(false);
        secondScope.Setup(policy => policy.IsPlatformTenant(second.TenantId)).Returns(false);
        await using var firstService = first.CreateService(firstScope.Object);
        await using var secondService = second.CreateService(secondScope.Object);
        const string type = "gs2_leave_v1";
        const string entity = "new_leaverequest";
        var firstRequest = new ApprovalRequest(type, first.TenantId, entity, Guid.NewGuid(), "差勤申請 A", [],
            ["資料不足"], TimeSpan.FromMinutes(5), "leave_approve");
        var secondRequest = new ApprovalRequest(type, second.TenantId, entity, Guid.NewGuid(), "差勤申請 B", [],
            ["資料不足"], TimeSpan.FromMinutes(5), "leave_approve");
        ApprovalCard firstCard = await firstService.CreateAsync(firstRequest);
        ApprovalCard secondCard = await secondService.CreateAsync(secondRequest);
        Assert.Equal(first.Actor, await firstService.ResolveAsync(firstCard.ApprovalId, "2012804957", Fixture.LineUserId));
        Assert.Equal(second.Actor, await secondService.ResolveAsync(secondCard.ApprovalId, "2012804957", Fixture.LineUserId));
        var firstProcessor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict);
        var secondProcessor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict);
        Configure(firstProcessor, first, firstCard, firstRequest, failOnce: true);
        Configure(secondProcessor, second, secondCard, secondRequest);

        var firstInput = InputFrom(firstCard);
        await Assert.ThrowsAsync<IOException>(() => firstService.DispatchAsync(
            firstInput, "2012804957", Fixture.LineUserId, firstProcessor.Object));
        ApprovalTypedDispatchResult firstResult = await firstService.DispatchAsync(
            firstInput, "2012804957", Fixture.LineUserId, firstProcessor.Object);
        ApprovalTypedDispatchResult secondResult = await secondService.DispatchAsync(
            InputFrom(secondCard), "2012804957", Fixture.LineUserId, secondProcessor.Object);

        firstProcessor.Verify(handler => handler.CanHandle(It.IsAny<ApprovalTypedEvent>()), Times.Exactly(2));
        firstProcessor.Verify(handler => handler.ValidateAsync(It.IsAny<ApprovalTypedEvent>(), It.IsAny<Actor>(),
            It.IsAny<ApprovalDecision>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        firstProcessor.Verify(handler => handler.HandleAsync(It.IsAny<ApprovalTypedEvent>(), It.IsAny<Actor>(),
            It.IsAny<ApprovalDecision>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Equal(ApprovalTypedDispatchStatus.Applied, firstResult.Status);
        Assert.Equal(first.TenantId, firstResult.AuthorizedEvent!.TenantId);
        Assert.Equal(ApprovalTypedDispatchStatus.Applied, secondResult.Status);
        Assert.Equal(second.TenantId, secondResult.AuthorizedEvent!.TenantId);
        Assert.NotEqual(firstResult.AuthorizedEvent.TenantId, secondResult.AuthorizedEvent.TenantId);
        Assert.Equal(100000001, first.Row.GetAttributeValue<OptionSetValue>("new_status").Value);
        Assert.Equal(100000001, second.Row.GetAttributeValue<OptionSetValue>("new_status").Value);
        firstProcessor.Verify(processor => processor.HandleAsync(
            It.Is<ApprovalTypedEvent>(approvalEvent => approvalEvent.TenantId == first.TenantId &&
                approvalEvent.SubjectId == firstRequest.SubjectId), first.Actor, ApprovalDecision.Approve, null,
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        secondProcessor.Verify(processor => processor.HandleAsync(
            It.Is<ApprovalTypedEvent>(approvalEvent => approvalEvent.TenantId == second.TenantId &&
                approvalEvent.SubjectId == secondRequest.SubjectId), second.Actor, ApprovalDecision.Approve, null,
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(first.Acquired, first.Released);
        Assert.Equal(second.Acquired, second.Released);

        static void Configure(Mock<IApprovalTypedEventProcessor> processor, Fixture fixture, ApprovalCard card,
            ApprovalRequest request, bool failOnce = false)
        {
            processor.Setup(handler => handler.CanHandle(It.Is<ApprovalTypedEvent>(approvalEvent =>
                approvalEvent.ApprovalId == card.ApprovalId && approvalEvent.TenantId == fixture.TenantId &&
                approvalEvent.Type == request.Type && approvalEvent.SubjectEntity == request.SubjectEntity &&
                approvalEvent.SubjectId == request.SubjectId && approvalEvent.ApproverFeature == request.ApproverFeature)))
                .Returns(true);
            processor.Setup(handler => handler.ValidateAsync(It.IsAny<ApprovalTypedEvent>(), fixture.Actor,
                ApprovalDecision.Approve, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApprovalTypedDispatchStatus.Ready);
            if (failOnce)
                processor.SetupSequence(handler => handler.HandleAsync(It.IsAny<ApprovalTypedEvent>(), fixture.Actor,
                    ApprovalDecision.Approve, null, It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new IOException("synthetic leave persistence interruption"))
                    .ReturnsAsync(ApprovalTypedDispatchStatus.Applied);
            else
                processor.Setup(handler => handler.HandleAsync(It.IsAny<ApprovalTypedEvent>(), fixture.Actor,
                    ApprovalDecision.Approve, null, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(ApprovalTypedDispatchStatus.Applied);
        }
    }

    /// <summary>駁回使用權威理由。F9 已保存後中斷時，換理由或換審核人不得續作原產品決定。</summary>
    [Fact]
    public async Task Dispatch_RejectionReplay_RequiresOriginalActorAndReason()
    {
        await using var f = new Fixture();
        const string type = "tenantapplication_v2";
        const string subject = "new_tenantapplication";
        const string reason = "資格不符";
        Guid caseId = Guid.NewGuid();
        var scope = new Mock<IApprovalScopePolicy>(MockBehavior.Strict);
        scope.Setup(x => x.IsPlatformTenant(f.TenantId)).Returns(true);
        scope.Setup(x => x.ValidatePlatformCreateAsync(It.IsAny<IOrganizationService>(), It.IsAny<ApprovalRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        Actor currentActor = f.Actor;
        scope.Setup(x => x.ResolvePlatformActorAsync(It.IsAny<IOrganizationService>(), f.TenantId, type, subject, caseId,
            "1", Fixture.LineUserId, It.IsAny<CancellationToken>())).ReturnsAsync(() => currentActor);
        scope.Setup(x => x.ValidatePlatformDecisionAsync(It.IsAny<IOrganizationService>(), f.TenantId, type, subject, caseId,
            It.IsAny<Actor>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await using var service = f.CreateService(scope.Object);
        var request = new ApprovalRequest(type, f.TenantId, subject, caseId, "開通審核", [], ["資料不足", reason],
            TimeSpan.FromMinutes(5), "onboarding_review");
        ApprovalCard card = await service.CreateAsync(request);
        var input = InputFrom(card) with { Decision = ApprovalDecision.Reject, ReasonIndex = 1 };
        var processor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict);
        f.PolicyWait = () =>
        {
            Assert.Equal(f.Acquired, f.Released);
            return Task.CompletedTask;
        };
        processor.Setup(x => x.CanHandle(It.Is<ApprovalTypedEvent>(value =>
            value.ApprovalId == card.ApprovalId && value.SubjectId == caseId && value.Type == type))).Returns(true);
        processor.Setup(x => x.ValidateAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Reject, reason,
            It.IsAny<CancellationToken>())).Returns(() =>
            {
                Assert.Equal(f.Acquired, f.Released);
                Assert.Equal(0, f.UpdateAttempts);
                return Task.FromResult(ApprovalTypedDispatchStatus.Ready);
            });
        processor.SetupSequence(x => x.HandleAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Reject, reason,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("synthetic product interruption"))
            .ReturnsAsync(ApprovalTypedDispatchStatus.Applied);

        var invalidReason = await service.DispatchAsync(input with { ReasonIndex = 2 }, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.Invalid, invalidReason.Status);
        f.AllowedScope = ScopeLevel.Group;
        var wrongScope = await service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.Forbidden, wrongScope.Status);
        Assert.Equal(0, f.UpdateAttempts);
        f.AllowedScope = ScopeLevel.Tenant;
        await Assert.ThrowsAsync<IOException>(() => service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object));
        Assert.Equal(reason, f.Row.GetAttributeValue<string>("new_rejectreason"));

        var changedReason = await service.DispatchAsync(input with { ReasonIndex = 0 }, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.AlreadyProcessed, changedReason.Status);
        currentActor = f.Other;
        var changedActor = await service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.AlreadyProcessed, changedActor.Status);
        currentActor = f.Actor;
        var resumed = await service.DispatchAsync(input, "1", Fixture.LineUserId, processor.Object);
        Assert.Equal(ApprovalTypedDispatchStatus.Applied, resumed.Status);
        Assert.Equal(1, f.AppliedUpdates);
        Assert.Equal(1, f.UpdateAttempts);
        Assert.Equal(f.Acquired, f.Released);
        processor.Verify(x => x.ValidateAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Reject, reason,
            It.IsAny<CancellationToken>()), Times.Once);
        processor.Verify(x => x.HandleAsync(It.IsAny<ApprovalTypedEvent>(), f.Actor, ApprovalDecision.Reject, reason,
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>修改一份 SDK Flex 不能影響另一份快照，來源欄位與原因清單也不能在建立候選後改動它。</summary>
    [Fact]
    public async Task Card_CallerMutation_DoesNotChangeNextSnapshot()
    {
        await using var f = new Fixture();
        var fields = new List<KeyValuePair<string, string>> { new("同名", "第一值"), new("同名", "第二值") };
        var reasons = new List<string> { "資料不足" };
        var request = new ApprovalRequest("expense", f.TenantId, "new_event", Guid.NewGuid(), "標題", fields, reasons, TimeSpan.FromMinutes(5), "members");
        fields.Clear(); reasons[0] = "被改動";
        var card = await f.First.CreateAsync(request);
        var message = Assert.IsType<Line.Messaging.FlexMessage>(Assert.Single(card.Messages));
        var bubble = Assert.IsType<Line.Messaging.BubbleContainer>(message.Contents);
        Assert.Equal(3, bubble.Body.Contents.Count);
        bubble.Body.Contents.Clear(); bubble.Footer.Contents.Clear(); message.AltText = "caller mutation";
        var fresh = Assert.IsType<Line.Messaging.FlexMessage>(Assert.Single(card.Messages));
        var freshBubble = Assert.IsType<Line.Messaging.BubbleContainer>(fresh.Contents);
        Assert.Equal(3, freshBubble.Body.Contents.Count); Assert.Equal(2, freshBubble.Footer.Contents.Count); Assert.Equal("標題", fresh.AltText);
        Assert.Equal("資料不足", Assert.IsType<Line.Messaging.PostbackTemplateAction>(Assert.IsType<Line.Messaging.ButtonComponent>(freshBubble.Footer.Contents[1]).Action).Label);
    }

    /// <summary>Actor 只由審核單租戶內的已驗 Channel 與 userId 解析，不使用目前選擇租戶或 caller 提供的 Contact 主鍵。</summary>
    [Fact]
    public async Task Resolve_VerifiedChannelAndSource_ReturnsUniqueTenantContact()
    {
        await using var f = new Fixture();
        Assert.Equal(f.Actor, await f.First.ResolveAsync(f.Input.ApprovalId, "2012804957", Fixture.LineUserId));
        Assert.Equal(0, f.PolicyCalls); Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>來源 Channel 不符配發、Contact 不存在或綁定不一致皆不產生 Actor，不能拿 token 切換租戶。</summary>
    [Theory]
    [InlineData("channel")]
    [InlineData("slot")]
    [InlineData("missing")]
    public async Task Resolve_WrongSourceOrAllocation_ReturnsNoActor(string fault)
    {
        await using var f = new Fixture();
        f.WrongSlot = fault == "slot"; f.MissingContact = fault == "missing";
        Assert.Null(await f.First.ResolveAsync(f.Input.ApprovalId, fault == "channel" ? "2012804966" : "2012804957", Fixture.LineUserId));
    }

    /// <summary>同一 userId 有兩筆候選或重複正式 ID，必須拒絕並診斷，不按名稱選一筆或靜默去重。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resolve_AmbiguousOrDuplicateIdentity_Throws(bool duplicateId)
    {
        await using var f = new Fixture(); f.DuplicateContact = true; f.DuplicateContactId = duplicateId;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.First.ResolveAsync(f.Input.ApprovalId, "2012804957", Fixture.LineUserId));
        Assert.Equal(0, f.UpdateAttempts);
    }

    /// <summary>一百候選同時在途時只有32個可入場，其餘即時拒絕且不借租約；停止仍等待全部已接受F8工作及CAS歸還。</summary>
    [Fact]
    public async Task Capacity_100ConcurrentCandidates_Only32LeasesAndCompleteDrain()
    {
        await using var f = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.PolicyWait = () => release.Task;
        var admitted = Enumerable.Range(0, 32).Select(_ => f.First.DecideAsync(f.Input, f.Actor)).ToArray();
        Task? close = null;
        try
        {
            Assert.All(admitted, t => Assert.False(t.IsCompleted));
            var rejected = Enumerable.Range(0, 68).Select(_ => f.First.DecideAsync(f.Input, f.Other)).ToArray();
            Assert.All(rejected, t => Assert.True(t.IsCompleted));
            foreach (var candidate in rejected) await Assert.ThrowsAsync<InvalidOperationException>(() => candidate);
            Assert.Equal(32, f.Acquired); Assert.Equal(0, f.Released);
            close = f.First.DisposeAsync().AsTask(); Assert.False(close.IsCompleted);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => f.First.DecideAsync(f.Input, f.Actor));
        }
        finally { release.TrySetResult(); await Task.WhenAll(admitted).WaitAsync(TimeSpan.FromSeconds(10)); if (close is not null) await close; }
        _ = Assert.Single(admitted, t => t.Result.Kind == ApprovalOutcomeKind.Applied);
        Assert.Equal(31, admitted.Count(t => t.Result.Kind == ApprovalOutcomeKind.AlreadyDecided));
        Assert.Equal(32, f.UpdateAttempts); Assert.Equal(1, f.AppliedUpdates); Assert.Equal(32, f.Released);
    }

    /// <summary>兩租戶各50個相同標題的不同事件都必須保存；交錯建立與決定後不能借另一租戶Actor或卡片，所有租約排空。</summary>
    [Fact]
    public async Task Create_100SameNameDistinctEvents_KeepIdsAndIsolateTenants()
    {
        await using var a = new Fixture(); await using var b = new Fixture();
        var all = new List<Guid>();
        for (int batch = 0; batch < 5; batch++)
        {
            var candidates = new[] { a, b }.SelectMany(f => Enumerable.Range(0, 10).Select(_ => (Owner: f,
                Request: new ApprovalRequest("expense", f.TenantId, "new_event", Guid.NewGuid(), "完全同名卡片", [], ["資料不足"], TimeSpan.FromMinutes(5), "members")))).ToArray();
            var cards = await Task.WhenAll(candidates.Select(c => Task.Run(() => c.Owner.First.CreateAsync(c.Request))));
            all.AddRange(cards.Select(c => c.ApprovalId));
            var results = await Task.WhenAll(cards.Select((card, index) => Task.Run(async () =>
            {
                var owner = candidates[index].Owner; var other = ReferenceEquals(owner, a) ? b : a;
                var input = InputFrom(card);
                Assert.Equal(ApprovalOutcomeKind.Forbidden, (await owner.First.DecideAsync(input, other.Actor)).Kind);
                Assert.Equal(ApprovalOutcomeKind.Invalid, (await other.First.DecideAsync(input, other.Actor)).Kind);
                return await owner.Second.DecideAsync(input, owner.Actor);
            })));
            Assert.All(results, result => Assert.Equal(ApprovalOutcomeKind.Applied, result.Kind));
        }
        Assert.Equal(100, all.Count); Assert.Equal(100, all.ToHashSet().Count);
        Assert.Equal(50, a.Created); Assert.Equal(50, b.Created); Assert.Equal(50, a.AppliedUpdates); Assert.Equal(50, b.AppliedUpdates);
        Assert.Equal(a.Acquired, a.Released); Assert.Equal(b.Acquired, b.Released);
    }

    /// <summary>SDK給出重複正式ID或無效RowVersion不能被發布為一般Invalid，更不能進CAS；故障保留且租約歸還。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("empty")]
    [InlineData("zero")]
    [InlineData("space")]
    [InlineData("overflow")]
    public async Task Decide_MalformedPublishedRow_ThrowsBeforeWrite(string fault)
    {
        await using var f = new Fixture();
        if (fault == "duplicate") f.DuplicateApproval = true;
        else f.Row.RowVersion = fault switch { "empty" => "", "zero" => "0", "space" => " 1", _ => "18446744073709551616" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.First.DecideAsync(f.Input, f.Actor));
        Assert.Equal(0, f.UpdateAttempts); Assert.Equal(1, f.Faulted); Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>CAS輸家回讀的不可變安全欄位若被換掉，就算已有決定也不能洩露決定者或冒稱正常競爭結果。</summary>
    [Theory]
    [InlineData("new_tokenhash")]
    [InlineData("new_type")]
    [InlineData("new_subjectentity")]
    [InlineData("new_subjectid")]
    [InlineData("new_approverfeature")]
    [InlineData("new_expiresat")]
    [InlineData("new_rejectreasons")]
    [InlineData("new_tenantid")]
    public async Task Decide_ConflictReadbackChangedSafetyField_RefusesPublication(string attribute)
    {
        await using var f = new Fixture();
        f.BeforeUpdate = () =>
        {
            f.Row.RowVersion = "2"; f.Row["new_status"] = new OptionSetValue(100000001);
            f.Row["new_decidedby"] = new EntityReference("contact", f.Other.ContactId); f.Row["new_decidedat"] = Fixture.Now.UtcDateTime;
            f.Row[attribute] = attribute switch
            {
                "new_tokenhash" => new string('a', 64), "new_subjectid" => Guid.NewGuid().ToString("N"),
                "new_expiresat" => Fixture.Now.AddMinutes(6).UtcDateTime, "new_rejectreasons" => "[]",
                "new_tenantid" => new EntityReference("account", Guid.NewGuid()), _ => "different"
            };
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.First.DecideAsync(f.Input, f.Actor));
        Assert.Equal(1, f.UpdateAttempts); Assert.Equal(0, f.AppliedUpdates); Assert.Equal(1, f.Faulted);
    }

    /// <summary>未知更新fault不屬版本衝突，不能重讀假成功或重送；原始例外及租約淘汰歸還都是必要證據。</summary>
    [Fact]
    public async Task Decide_UnknownUpdateFailure_PreservesOriginalWithoutRetry()
    {
        await using var f = new Fixture(); var expected = new IOException("synthetic"); f.BeforeUpdate = () => throw expected;
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(() => f.First.DecideAsync(f.Input, f.Actor)));
        Assert.Equal(1, f.UpdateAttempts); Assert.Equal(0, f.AppliedUpdates); Assert.Equal(1, f.Faulted); Assert.Equal(f.Acquired, f.Released);
    }

    /// <summary>呼叫端取消同時fault標記及Dispose都拋例外，仍保留原取消物件且完成底層歸還，不因次生診斷遺棄owner。</summary>
    [Fact]
    public async Task Decide_CancellationWithTwoCleanupFaults_PreservesPrimaryAndDrains()
    {
        await using var f = new Fixture(); using var cancel = new CancellationTokenSource();
        var expected = new OperationCanceledException(cancel.Token); f.CleanupFault = true;
        f.BeforeQuery = () => { cancel.Cancel(); throw expected; };
        Assert.Same(expected, await Assert.ThrowsAsync<OperationCanceledException>(() => f.First.DecideAsync(f.Input, f.Actor, cancel.Token)));
        Assert.Equal(1, f.Acquired); Assert.Equal(1, f.Released); Assert.Equal(1, f.Faulted); Assert.Equal(0, f.UpdateAttempts);
        await f.First.DisposeAsync();
    }

    /// <summary>從正式 Flex 讀取可點按 action 並經真 parser 解析，不從服務私有常數反推成功。</summary>
    private static ApprovalDecisionInput InputFrom(ApprovalCard card)
    {
        var message = Assert.IsType<Line.Messaging.FlexMessage>(Assert.Single(card.Messages));
        var bubble = Assert.IsType<Line.Messaging.BubbleContainer>(message.Contents);
        var action = Assert.IsType<Line.Messaging.PostbackTemplateAction>(Assert.IsType<Line.Messaging.ButtonComponent>(bubble.Footer.Contents[0]).Action);
        Assert.True(ApprovalPostbackParser.TryParse(action.Data, out var input)); return input;
    }

    /// <summary>純值時間來源只固定 UTC，不啟動 timer 或背景程序。</summary>
    private sealed class Clock : TimeProvider
    {
        /// <summary>固定可重現的邊界時間，產品仍透過 TimeProvider 取得而非從輸入信任。</summary>
        public override DateTimeOffset GetUtcNow() => Fixture.Now;
    }

    /// <summary>每案獨占合成資料及借用依賴，只有 SDK 原子更新處使用鎖模擬資料庫；服務之間沒有應用互斥。</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        internal static readonly DateTimeOffset Now = new(2026, 11, 28, 16, 0, 0, TimeSpan.Zero);
        internal const string LineUserId = "U11111111111111111111111111111111";
        private static readonly string[] EventColumns = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"];
        private readonly object sync = new();
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Dictionary<Guid, Entity> contacts = new();
        private readonly Dictionary<Guid, Entity> rows = new();
        private readonly Guid slotId = Guid.NewGuid(), channelId = Guid.NewGuid();
        private readonly ExceptionDiagnostics diagnostics = new(Path.Combine(Path.GetTempPath(), "approval-" + Guid.NewGuid().ToString("N")), outputOptions: new(false, false));
        private IAccessPolicy accessPolicy = null!;
        private int acquired, released, faulted, policyCalls, updates, applied, createCalls, created;
        private Entity row = null!;

        /// <summary>啟用時以窄回應重現 D365 9.1 在未要求 Attributes 時省略 Keys，不改動共用合成 metadata。</summary>
        internal bool OmitKeysUnlessAttributesRequested { get; init; }

        /// <summary>建立明確 published metadata、租戶及兩名不同 ID 的 Actor；Moq 只轉接 SDK，不提供決定結果。</summary>
        internal Fixture()
        {
            TenantId = Guid.NewGuid(); OrganizationId = Guid.NewGuid(); ActualOrganization = OrganizationId;
            Actor = new Actor(Guid.NewGuid(), TenantId, "GoodShepherd2"); Other = new Actor(Guid.NewGuid(), TenantId, "GoodShepherd2");
            contacts.Add(Actor.ContactId, Contact(Actor.ContactId, "第一決定者")); contacts.Add(Other.ContactId, Contact(Other.ContactId, "第二決定者"));
            Request = new("expense", TenantId, "new_event", Guid.NewGuid(), "合成卡片", [], ["資料不足"], TimeSpan.FromMinutes(5), "members");
            Input = new(Guid.NewGuid(), new string('1', 64), ApprovalDecision.Approve, null);
            row = new Entity("new_approval", Input.ApprovalId) { RowVersion = "1",
                ["new_tenantid"] = new EntityReference("account", TenantId), ["new_type"] = "expense", ["new_subjectentity"] = "new_event",
                ["new_subjectid"] = Guid.NewGuid().ToString("N"), ["new_name"] = "合成審核", ["new_status"] = new OptionSetValue(100000000),
                ["new_tokenhash"] = Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(Input.Token))),
                ["new_expiresat"] = Now.AddMinutes(5).UtcDateTime, ["new_approverfeature"] = "members", ["new_rejectreasons"] = "[\"資料不足\"]", ["statecode"] = new OptionSetValue(0) };
            rows.Add(row.Id, row);
            Metadata = new EntityMetadata { LogicalName = "new_approval", OwnershipType = OwnershipTypes.UserOwned };
            Set(Metadata, "IsOptimisticConcurrencyEnabled", true);
            var key = new EntityKeyMetadata { LogicalName = "new_ak_approval_event", KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"] };
            Set(key, "EntityKeyIndexStatus", EntityKeyIndexStatus.Active); Set(Metadata, "Keys", new[] { key });
            sdk.Setup(s => s.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(Execute);
            sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(Query);
            sdk.Setup(s => s.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>())).Returns<string, Guid, ColumnSet>(Read);
            sdk.Setup(s => s.Create(It.IsAny<Entity>())).Returns<Entity>(Create);
            var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
            policy.Setup(p => p.AuthorizeAsync(It.IsAny<Actor>(), It.IsAny<string>(), It.IsAny<AccessOperation>(), It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
                .Returns<Actor, string, AccessOperation, DataScope, CancellationToken>((actor, feature, operation, scope, _) =>
                {
                    Interlocked.Increment(ref policyCalls); Assert.Equal(TenantId, scope.TenantId); Assert.True(feature is "members" or "onboarding_review" or "leave_approve"); Assert.Equal(AccessOperation.Update, operation);
                    return AuthorizeAsync();
                });
            accessPolicy = policy.Object;
            First = new(Acquire, accessPolicy, diagnostics, "GoodShepherd2", OrganizationId, new Clock());
            Second = new(Acquire, accessPolicy, diagnostics, "GoodShepherd2", OrganizationId, new Clock());
        }

        /// <summary>為單一測試建立獨立服務並注入該案 policy；SDK、組織、Access 與 lease factory 仍由本 fixture 控管。</summary>
        internal DataverseApprovalService CreateService(IApprovalScopePolicy? scopePolicy,
            IPlatformApprovalCardProtector? protector = null) =>
            new(Acquire, accessPolicy, diagnostics, "GoodShepherd2", OrganizationId, new Clock(), scopePolicy, protector);

        /// <summary>模擬產品組合根保留某正式用途給同案交易，沿同一 SDK 租約與隔離。</summary>
        internal DataverseApprovalService CreateDedicatedDecisionService() =>
            new(Acquire, accessPolicy, diagnostics, "GoodShepherd2", OrganizationId, new Clock(), null, null, "memberregistration");

        /// <summary>固定權威租戶，只有本案資料具有此關係。</summary>
        internal Guid TenantId { get; }
        /// <summary>組合根預期組織，不由 Actor 改動。</summary>
        internal Guid OrganizationId { get; }
        /// <summary>故障注入可改 WhoAmI 組織，必須使正式服務拒絕。</summary>
        internal Guid ActualOrganization { get; set; }
        /// <summary>第一個權威 Contact 候選。</summary>
        internal Actor Actor { get; }
        /// <summary>相同租戶第二個正式 ID，沒有靠姓名合併。</summary>
        internal Actor Other { get; }
        /// <summary>原始待審列，只由故障注入或 SDK 原子模型改動。</summary>
        internal Entity Row => row;
        /// <summary>與預先待審列不同的權威業務事件，每次取值維持同一事件主鍵供唯一鍵測試。</summary>
        internal ApprovalRequest Request { get; private set; } = null!;
        /// <summary>固定合成 token 的合法候選，測試本身不讀 Secrets。</summary>
        internal ApprovalDecisionInput Input { get; }
        /// <summary>發布能力候選，可注入未啟用鍵或 CAS。</summary>
        internal EntityMetadata Metadata { get; }
        /// <summary>第一個正式服務，與第二個不共享應用鎖。</summary>
        internal DataverseApprovalService First { get; }
        /// <summary>獨立服務模擬另一程序的決定。</summary>
        internal DataverseApprovalService Second { get; }
        /// <summary>當次 F8 結果可被撤回，服務不得快取。</summary>
        internal bool Allowed { get; set; } = true;
        /// <summary>可模擬 F8 回傳已允許但範圍不足，產品操作仍須在寫入之前停止。</summary>
        internal ScopeLevel AllowedScope { get; set; } = ScopeLevel.Tenant;
        /// <summary>非同步 F8 接縫用於決定性容量驗證，owner 必須在 finally 解除。</summary>
        internal Func<Task>? PolicyWait { get; set; }
        /// <summary>清理 fault 注入仍先更新歸還計數，模擬底層已歸還但回報異常。</summary>
        internal bool CleanupFault { get; set; }
        /// <summary>查詢正式 ID 重複時不能靜默取第一列。</summary>
        internal bool DuplicateApproval { get; set; }
        /// <summary>CAS 之前才阻擋，用來讓兩份已讀候選同時更新。</summary>
        internal Action? BeforeUpdate { get; set; }
        /// <summary>只在資料模型已提交後執行，用來注入後到取消而非未知提交。</summary>
        internal Action? AfterUpdate { get; set; }
        /// <summary>任意讀取故障保持原例外，不取決定的產品判斷捷徑。</summary>
        internal Action? BeforeQuery { get; set; }
        /// <summary>尚未提交就注入傳輸故障，正式引擎只能唯讀查證。</summary>
        internal Action? BeforeCreate { get; set; }
        /// <summary>提交後注入 caller 取消。</summary>
        internal Action? AfterCreate { get; set; }
        /// <summary>提交後拋 timeout，模擬未知結果而不是可重送失敗。</summary>
        internal bool CreateFaultAfterCommit { get; set; }
        /// <summary>配發反向 tenant 不符時不得解析 Actor。</summary>
        internal bool WrongSlot { get; set; }
        /// <summary>模擬查無目前 source user 的有效 Contact。</summary>
        internal bool MissingContact { get; set; }
        /// <summary>查詢回兩列測試 ambiguous 身分，不能做名字去重。</summary>
        internal bool DuplicateContact { get; set; }
        /// <summary>第二列也使用相同正式 ID，測試發布前重複身分護欄。</summary>
        internal bool DuplicateContactId { get; set; }
        /// <summary>實際送 SDK 的建立次數，恢復不得增加。</summary>
        internal int CreateCalls => Volatile.Read(ref createCalls);
        /// <summary>資料模型真正建立數，資料庫唯一鍵限制同事件一筆。</summary>
        internal int Created => Volatile.Read(ref created);
        /// <summary>取得計數與歸還必須相同。</summary>
        internal int Acquired => Volatile.Read(ref acquired);
        /// <summary>唯一 Dispose 成功計數。</summary>
        internal int Released => Volatile.Read(ref released);
        /// <summary>故障淘汰次數，SDK 完成才可呼叫。</summary>
        internal int Faulted => Volatile.Read(ref faulted);
        /// <summary>真正經過注入 F8 的次數。</summary>
        internal int PolicyCalls => Volatile.Read(ref policyCalls);
        /// <summary>所有 CAS 嘗試數，條件衝突也計入。</summary>
        internal int UpdateAttempts => Volatile.Read(ref updates);
        /// <summary>資料庫模型唯一成功的變更次數。</summary>
        internal int AppliedUpdates => Volatile.Read(ref applied);

        /// <summary>只在 F8 邊界阻擋，不替正式引擎實作容量、排空或決定判斷。</summary>
        private async Task<AccessDecision> AuthorizeAsync()
        {
            if (PolicyWait is not null) await PolicyWait();
            return new AccessDecision(Allowed, Allowed ? AllowedScope : null, "synthetic");
        }

        /// <summary>每次返回不同 lease owner，禁止雙重 Dispose；既有 SDK 是 fixture 借用依賴。</summary>
        private IApprovalDataverseLease Acquire(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Interlocked.Increment(ref acquired); int closed = 0;
            var lease = new Mock<IApprovalDataverseLease>(MockBehavior.Strict);
            lease.SetupGet(l => l.Service).Returns(sdk.Object);
            lease.Setup(l => l.MarkFaulted()).Callback(() => { Interlocked.Increment(ref faulted); if (CleanupFault) throw new IOException("synthetic mark fault"); });
            lease.Setup(l => l.Dispose()).Callback(() => { Assert.Equal(0, Interlocked.Exchange(ref closed, 1)); Interlocked.Increment(ref released); if (CleanupFault) throw new IOException("synthetic dispose"); });
            return lease.Object;
        }

        /// <summary>WhoAmI／published metadata 與原子 CAS 的唯一替身；必須收到真正 IfRowVersionMatches 及精確正式主鍵。</summary>
        private OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is WhoAmIRequest)
            {
                var result = new WhoAmIResponse(); result.Results["OrganizationId"] = ActualOrganization; result.Results["UserId"] = Guid.NewGuid(); result.Results["BusinessUnitId"] = Guid.NewGuid(); return result;
            }
            if (request is RetrieveEntityRequest metadata)
            {
                Assert.Equal("new_approval", metadata.LogicalName); Assert.False(metadata.RetrieveAsIfPublished);
                var returnedMetadata = Metadata;
                if (OmitKeysUnlessAttributesRequested)
                {
                    Assert.True(metadata.EntityFilters is EntityFilters.Entity or (EntityFilters.Entity | EntityFilters.Attributes));
                    if (metadata.EntityFilters == EntityFilters.Entity)
                    {
                        returnedMetadata = new EntityMetadata { LogicalName = Metadata.LogicalName, OwnershipType = Metadata.OwnershipType };
                        Set(returnedMetadata, "IsOptimisticConcurrencyEnabled", Metadata.IsOptimisticConcurrencyEnabled);
                        Set(returnedMetadata, "Keys", null);
                    }
                }
                var result = new RetrieveEntityResponse(); result.Results["EntityMetadata"] = returnedMetadata; return result;
            }
            var update = Assert.IsType<UpdateRequest>(request); Interlocked.Increment(ref updates); BeforeUpdate?.Invoke();
            lock (sync)
            {
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal("new_approval", update.Target.LogicalName);
                Entity target = rows[update.Target.Id];
                if (update.Target.RowVersion != target.RowVersion) throw new FaultException<OrganizationServiceFault>(new() { ErrorCode = -2147088254, Message = "synthetic" });
                Assert.NotNull(update.Target.RowVersion);
                foreach (var pair in update.Target.Attributes) target[pair.Key] = CopyValue(pair.Value);
                target.RowVersion = (long.Parse(target.RowVersion, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                Interlocked.Increment(ref applied); AfterUpdate?.Invoke(); return new UpdateResponse();
            }
        }

        /// <summary>只回本案精確審核 ID 的分離列；查詢必須有界，不能掃表或發布重複 ID。</summary>
        private EntityCollection Query(QueryBase query)
        {
            BeforeQuery?.Invoke(); var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal(2, expression.TopCount); Assert.False(expression.ColumnSet.AllColumns);
            if (expression.EntityName == "contact")
            {
                Assert.Contains(expression.Criteria.Conditions, c => c.AttributeName == "parentcustomerid" && Equals(c.Values.Single(), TenantId));
                Assert.Contains(expression.Criteria.Conditions, c => c.AttributeName == "new_lineid" && Equals(c.Values.Single(), LineUserId));
                if (MissingContact) return new EntityCollection();
                var result = new EntityCollection([Copy(contacts[Actor.ContactId])]);
                if (DuplicateContact) result.Entities.Add(Copy(contacts[DuplicateContactId ? Actor.ContactId : Other.ContactId]));
                return result;
            }
            Assert.Equal("new_approval", expression.EntityName);
            if (expression.Criteria.Conditions.Count == 4)
            {
                Assert.Equal(EventColumns, expression.Criteria.Conditions.Select(c => c.AttributeName));
                Assert.All(expression.Criteria.Conditions, c => Assert.Equal(ConditionOperator.Equal, c.Operator));
                lock (sync)
                {
                    var matches = rows.Values.Where(entity => expression.Criteria.Conditions.All(c =>
                    {
                        object actual = entity[c.AttributeName];
                        return Equals(actual is EntityReference reference ? reference.Id : actual, c.Values.Single());
                    })).Take(2).Select(Copy).ToArray();
                    return new EntityCollection(matches);
                }
            }
            var condition = Assert.Single(expression.Criteria.Conditions);
            Assert.Equal("new_approvalid", condition.AttributeName); Assert.Equal(ConditionOperator.Equal, condition.Operator);
            lock (sync)
            {
                if (!rows.TryGetValue((Guid)condition.Values.Single(), out Entity? found)) return new EntityCollection();
                var result = new EntityCollection([Copy(found)]);
                if (DuplicateApproval) result.Entities.Add(Copy(found));
                return result;
            }
        }

        /// <summary>測試資料庫唯一鍵僅依四個正式欄位，不按姓名或內容去重；同一事件衝突送精確 SDK fault。</summary>
        private Guid Create(Entity entity)
        {
            Interlocked.Increment(ref createCalls); BeforeCreate?.Invoke();
            lock (sync)
            {
                Assert.Equal("new_approval", entity.LogicalName); Assert.NotEqual(Guid.Empty, entity.Id);
                if (rows.Values.Any(existing => EventColumns.All(key => Equals(entity[key], existing[key]))))
                    throw new FaultException<OrganizationServiceFault>(new() { ErrorCode = unchecked((int)0x80060892), Message = "synthetic" });
                row = Copy(entity); row.RowVersion = "1"; row["statecode"] = new OptionSetValue(0);
                rows.Add(row.Id, row);
                Interlocked.Increment(ref created); AfterCreate?.Invoke();
                if (CreateFaultAfterCommit) throw new TimeoutException("synthetic");
                return entity.Id;
            }
        }

        /// <summary>正式主鍵讀回；故障不能由 fallback 名稱或另一租戶列掩蓋。</summary>
        private Entity Read(string logicalName, Guid id, ColumnSet columns)
        {
            Assert.False(columns.AllColumns);
            lock (sync)
            {
                if (logicalName == "new_approval") return Copy(rows[id]);
                if (logicalName == "contact") return Copy(contacts[id]);
                if (logicalName == "new_channelslot")
                {
                    Assert.Equal(slotId, id);
                    return new Entity(logicalName, id) { ["statecode"] = new OptionSetValue(0), ["new_slotstatus"] = new OptionSetValue(100000001),
                        ["new_tenant"] = new EntityReference("account", WrongSlot ? Guid.NewGuid() : TenantId), ["new_channel"] = new EntityReference("new_linechannel", channelId) };
                }
                if (logicalName == "new_linechannel")
                {
                    Assert.Equal(channelId, id);
                    return new Entity(logicalName, id) { ["statecode"] = new OptionSetValue(0), ["new_product"] = "GoodShepherd2", ["new_channelid"] = "2012804957", ["new_channelstatus"] = new OptionSetValue(100000001) };
                }
                Assert.Equal("account", logicalName); Assert.Equal(TenantId, id);
                return new Entity("account", id) { ["statecode"] = new OptionSetValue(0), ["new_istenant"] = new OptionSetValue(100000001), ["new_channelslot"] = new EntityReference("new_channelslot", slotId) };
            }
        }

        /// <summary>Contact 的名稱與正式 ID 分開，parent 與 active 供正式服務重驗。</summary>
        private Entity Contact(Guid id, string name) => new("contact", id) { ["fullname"] = name, ["statecode"] = new OptionSetValue(0), ["parentcustomerid"] = new EntityReference("account", TenantId), ["new_lineid"] = LineUserId };
        /// <summary>metadata 只有測試允許以反射填 SDK 唯讀資料，不修改產品的能力驗證。</summary>
        internal static void Set(object target, string name, object? value) => target.GetType().GetProperty(name)!.SetValue(target, value);
        /// <summary>每次讀回都分離 mutable lookup 與 choice，避免 fixture 意外替服務掩蓋共享狀態。</summary>
        private static object CopyValue(object value) => value switch { EntityReference r => new EntityReference(r.LogicalName, r.Id), OptionSetValue o => new OptionSetValue(o.Value), _ => value };
        /// <summary>完整候選才返回，沒有向外發布正在填寫的物件。</summary>
        private static Entity Copy(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
            foreach (var pair in row.Attributes) copy[pair.Key] = CopyValue(pair.Value);
            return copy;
        }

        /// <summary>兩服務全部 drain 後才清診斷，finally 仍檢查租約精確歸還，不將 owner 錯誤當環境問題。</summary>
        public async ValueTask DisposeAsync()
        {
            try { await First.DisposeAsync(); await Second.DisposeAsync(); }
            finally { await diagnostics.DisposeAsync(); Assert.Equal(Acquired, Released); }
        }
    }
}
