/*
 * 檔案整體說明
 * 目的與定位：驗證線 A Web OperatorRoster 將已驗 F9 Contact 候選轉成固定平台 account 的 F8 即時授權查詢。
 * 主要功能與流程：使用可記錄呼叫參數的合成 IAccessPolicy，透過正式 OperatorRoster 驗證固定 Actor、feature、Update 操作和 tenant-only DataScope；另注入空 Contact、較窄 scope、取消與原始 SDK 故障。
 * 故障注入與決定性斷言：只有 Allowed 且 ScopeLevel.Tenant 才授權；Self／Group／拒絕均回 false。空 Contact 在取用 F8 前拒絕，取消不呼叫 policy，policy fault 保留同一 Exception 物件。
 * 使用邊界與維護：所有 Contact／Tenant ID 為單案合成值，不讀 Secrets、不連 D365 或 LINE。假 policy 不建立 lease／背景工作，無待排空資源；這些結果不代表線 C 角色建立或 U1 實機授權。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護 F8 roster 的固定平台範圍與 fail-closed／故障傳遞契約。</summary>
public sealed class OperatorRosterTests
{
    private static readonly Guid PlatformTenant = Guid.NewGuid();
    private static readonly Guid ReviewerContact = Guid.NewGuid();

    /// <summary>只有 F8 對固定 account/product/feature 的 tenant scope 允許時才回報營運審核角色。</summary>
    [Fact]
    public async Task Roster_UsesFixedPlatformScopeAndRequiresTenantPermission()
    {
        var policy = new CapturingAccessPolicy(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var roster = new OperatorRoster(policy, PlatformTenant, "GoodShepherd2", GoodShepherd2OnboardingFeatures.Review);

        bool allowed = await roster.IsOperatorAsync(ReviewerContact, CancellationToken.None);

        Assert.True(allowed);
        Assert.Equal(new Actor(ReviewerContact, PlatformTenant, "GoodShepherd2"), policy.Actor);
        Assert.Equal(GoodShepherd2OnboardingFeatures.Review, policy.Feature);
        Assert.Equal(AccessOperation.Update, policy.Operation);
        Assert.Equal(new DataScope(PlatformTenant, null, null), policy.Target);
        Assert.Equal(1, policy.Calls);
    }

    /// <summary>較窄權限、拒絕或空 Contact 不能提升為營運審核角色。</summary>
    [Theory]
    [InlineData(false, ScopeLevel.Tenant)]
    [InlineData(true, ScopeLevel.Self)]
    [InlineData(true, ScopeLevel.Group)]
    public async Task Roster_RejectsDeniedOrNarrowScope(bool allowed, ScopeLevel scope)
    {
        var policy = new CapturingAccessPolicy(new AccessDecision(allowed, scope, "synthetic"));
        var roster = new OperatorRoster(policy, PlatformTenant, "GoodShepherd2", GoodShepherd2OnboardingFeatures.Review);

        Assert.False(await roster.IsOperatorAsync(ReviewerContact, CancellationToken.None));
    }

    /// <summary>空 Contact 在進入 F8 前拒絕，取消權杖亦不得建立或等待 SDK 工作。</summary>
    [Fact]
    public async Task Roster_EmptyOrCancelledContact_DoesNotCallPolicy()
    {
        var policy = new CapturingAccessPolicy(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var roster = new OperatorRoster(policy, PlatformTenant, "GoodShepherd2", GoodShepherd2OnboardingFeatures.Review);
        using var cancellation = new CancellationTokenSource();

        Assert.False(await roster.IsOperatorAsync(Guid.Empty, CancellationToken.None));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            roster.IsOperatorAsync(ReviewerContact, cancellation.Token));
        Assert.Equal(0, policy.Calls);
    }

    /// <summary>真正 F8 故障保留原例外物件，不轉成權限拒絕或造成錯誤授權。</summary>
    [Fact]
    public async Task Roster_PolicyFault_PreservesOriginalException()
    {
        var expected = new InvalidOperationException("synthetic F8 fault");
        var policy = new CapturingAccessPolicy(expected);
        var roster = new OperatorRoster(policy, PlatformTenant, "GoodShepherd2", GoodShepherd2OnboardingFeatures.Review);

        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            roster.IsOperatorAsync(ReviewerContact, CancellationToken.None)));
    }

    /// <summary>只模擬 F8 外部邊界並記錄固定查詢，不代替 OperatorRoster 的授權判斷。</summary>
    private sealed class CapturingAccessPolicy : IAccessPolicy
    {
        private readonly AccessDecision? decision;
        private readonly Exception? fault;
        private int calls;

        internal CapturingAccessPolicy(AccessDecision decision) => this.decision = decision;
        internal CapturingAccessPolicy(Exception fault) => this.fault = fault;
        internal Actor? Actor { get; private set; }
        internal string? Feature { get; private set; }
        internal AccessOperation? Operation { get; private set; }
        internal DataScope? Target { get; private set; }
        internal int Calls => Volatile.Read(ref calls);

        public Task<AccessDecision> AuthorizeAsync(Actor actor, string feature, AccessOperation operation,
            DataScope target, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref calls);
            Actor = actor;
            Feature = feature;
            Operation = operation;
            Target = target;
            if (fault is not null) throw fault;
            return Task.FromResult(decision!);
        }
    }
}
