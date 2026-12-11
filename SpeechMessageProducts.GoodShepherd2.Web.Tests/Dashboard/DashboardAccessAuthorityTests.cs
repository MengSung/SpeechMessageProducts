/*
檔案整體說明
目的與定位：G4-4 即時營運 F8 授權轉接的離線契約測試，保護固定平台 Contact 解析、Login audience 與專用 Tenant Read。
主要功能與流程：以真 DashboardAccessAuthority、合成 F6 actor resolver、合成 F8 policy、固定部署 LiffOptions 及假時鐘執行；不啟動 D365、LINE、SQL 或 F4 worker。
故障注入與決定性斷言：注入錯 audience、過期 F6 身分、異平台 Contact、Self／Group scope，並計數 F6／F8 呼叫。只有同一平台 Contact 及即時 Tenant Read 才發布 DashboardOperatorReadback；拒絕必須在不允許的資料層前停止。
資源與隔離：每個測試建立獨立 resolver、policy、Contact 及 Host 設定值；沒有背景 owner、連線、timer、token 快取或跨案例可變 singleton。測試不把離線結果描述成 goodshepherd20 F8 讀回。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Dashboard;

/// <summary>驗證營運讀取只接受仍有效的固定平台 Contact 與即時 Tenant 級 F8 Read。</summary>
public sealed class DashboardAccessAuthorityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid Organization = Guid.Parse("b667b07c-1111-4111-8111-111111111111");
    private static readonly Guid Platform = Guid.Parse("a667b07c-2222-4222-8222-222222222222");
    private static readonly Guid Contact = Guid.Parse("c667b07c-3333-4333-8333-333333333333");

    /// <summary>有效 F6 主體解析為平台 Contact，並由真正 F8 policy 回傳 Tenant Read 後才產生讀回。</summary>
    [Fact]
    public async Task Authorize_RequiresCurrentPlatformContactAndTenantRead()
    {
        var resolver = new Resolver(new LiffActor(Contact, Platform, Array.Empty<string>()));
        var policy = new Policy(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var authority = Create(resolver, policy);
        var request = Request();

        var readback = await authority.AuthorizeAsync(request, CancellationToken.None);

        Assert.NotNull(readback);
        Assert.Equal(request, readback.Request);
        Assert.Equal(Contact, readback.ContactId);
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(1, policy.Calls);
        Assert.Equal(Platform, policy.LastTarget?.TenantId);
        Assert.Equal("synthetic-sub", resolver.LastIdentity?.UserId);
        Assert.Equal(request.ExpiresAt, resolver.LastIdentity?.ExpiresAt);
    }

    /// <summary>過期 token、錯 Login Channel 或固定 feature 以外請求在 F6／F8 前拒絕。</summary>
    [Theory]
    [InlineData("expired")]
    [InlineData("channel")]
    [InlineData("feature")]
    public async Task InvalidRequest_IsRejectedBeforeIdentityOrPermissionRead(string fault)
    {
        var resolver = new Resolver(new LiffActor(Contact, Platform, Array.Empty<string>()));
        var policy = new Policy(new AccessDecision(true, ScopeLevel.Tenant, "Allowed"));
        var request = Request() switch
        {
            var value when fault == "expired" => value with { ExpiresAt = Now },
            var value when fault == "channel" => value with { LoginChannelId = "2012805182" },
            var value => value with { Feature = "billing.manage" }
        };

        Assert.Null(await Create(resolver, policy).AuthorizeAsync(request, CancellationToken.None));
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, policy.Calls);
    }

    /// <summary>異平台 Contact、無有效身份及 Self／Group F8 決策不得發布平台讀取證據。</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task NonPlatformOrNonTenantDecision_IsDenied(bool wrongPlatform, int scope)
    {
        var resolver = new Resolver(new LiffActor(Contact, wrongPlatform ? Guid.NewGuid() : Platform, Array.Empty<string>()));
        var policy = new Policy(new AccessDecision(true, (ScopeLevel)scope, "synthetic"));

        var readback = await Create(resolver, policy).AuthorizeAsync(Request(), CancellationToken.None);

        Assert.Null(readback);
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(wrongPlatform ? 0 : 1, policy.Calls);
    }

    /// <summary>建立單案 authority 與固定設定；假時鐘不保存或共用跨案例身分。</summary>
    private static DashboardAccessAuthority Create(Resolver resolver, Policy policy) =>
        new(resolver, policy, new LiffOptions("2012805181", "2012805182", "operations"), new Clock());

    /// <summary>只使用編譯期固定測試識別，不從 HTTP 或外部資料取得授權欄位。</summary>
    private static DashboardOperatorRequest Request() => new(
        new DashboardScope(GoodShepherd2Product.Name, Organization, Platform), "2012805181", "synthetic-sub",
        "operations.dashboard", AccessOperation.Read, Now.AddMinutes(5));

    /// <summary>測試專用固定時鐘，沒有 timer 或背景工作。</summary>
    private sealed class Clock : TimeProvider
    {
        /// <summary>回傳此測試唯一的 UTC 時刻。</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>記錄本次 F6 呼叫並回傳獨立不可變 actor，不保存 token 或 request context。</summary>
    private sealed class Resolver(LiffActor? result) : ILiffActorResolver
    {
        /// <summary>確認 F6 次數的單案計數。</summary>
        internal int Calls { get; private set; }
        /// <summary>僅供斷言固定主體與期限，不含 token。</summary>
        internal LiffIdentity? LastIdentity { get; private set; }

        /// <summary>按呼叫端提供的當次純值回傳假 actor。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastIdentity = identity;
            return Task.FromResult(result);
        }
    }

    /// <summary>只回傳固定 F8 決策並記錄目標；不模擬 D365 或保存使用者資料。</summary>
    private sealed class Policy(AccessDecision decision) : IAccessPolicy
    {
        /// <summary>確認 F8 是否只在已解析平台 Contact 後呼叫。</summary>
        internal int Calls { get; private set; }
        /// <summary>最近一次平台範圍候選，只屬本測試實例。</summary>
        internal DataScope? LastTarget { get; private set; }

        /// <summary>檢查固定 feature／Read／平台 Account 並回傳合成決策。</summary>
        public Task<AccessDecision> AuthorizeAsync(Actor actor, string feature, AccessOperation operation,
            DataScope target, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            LastTarget = target;
            Assert.Equal(Contact, actor.ContactId);
            Assert.Equal(Platform, actor.TenantId);
            Assert.Equal(GoodShepherd2Product.Name, actor.Product);
            Assert.Equal("operations.dashboard", feature);
            Assert.Equal(AccessOperation.Read, operation);
            return Task.FromResult(decision);
        }
    }
}
