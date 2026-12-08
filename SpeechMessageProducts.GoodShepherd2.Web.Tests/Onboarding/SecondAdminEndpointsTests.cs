/*
 * 檔案整體說明
 * 目的與定位：在正式 Kestrel 管線驗證 C-047 第二位管理員發碼的即時權限、範圍與重送。
 * 主要功能與流程：兩個 synthetic LIFF 帳號經真 F6 進入不同教會，以 Host-local F8 和 F3 替身注入即時撤權及改派。
 * 使用邊界與維護：所有識別均為當次合成資料，邀請 fake 只模擬原作業唯一性。沒有實機資料、LINE 或持久庫連線。
 * 資源與失敗：測試各自擁有 loopback Host 與回應，操作完成或失敗均確定關閉。驗證撤權、憑據跨教會或舊 Channel 使用均不接觸發碼服務；儲存等待時變更權限或配發亦不得公開原碼。
 * 驗證方式：同一憑據兩次只發一組碼，回應不回傳使用者、教會或 Channel。其他教會不能看到這組碼。另借用線 B 真實權威查核與合成 SDK，驗證目前名額反向教會、部署 Channel 與租約歸還。
 */
using System.Net;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以真實 Host 保護管理員發碼的身分、權限、Channel 與當次作業。</summary>
[Collection("F2Host")]
public sealed class SecondAdminEndpointsTests
{
    private const string IssuePath = "/api/onboarding/admin-invite";
    private const string HandoverIssuePath = "/api/onboarding/admin-handover";

    /// <summary>交接路由沿用即時教會管理權限，但使用獨立的七天單次邀請命令及不相容的操作憑據。</summary>
    [Fact]
    public async Task Handover_UsesSevenDaySingleUseInviteAndScopedOperation()
    {
        var actor = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var selected = new ScopeReader(actor.TenantId, Guid.NewGuid());
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(It.Is<Actor>(value => value.ContactId == actor.ContactId &&
                value.TenantId == actor.TenantId), "onboarding.admininvite", AccessOperation.Create,
                It.Is<DataScope>(value => value.TenantId == actor.TenantId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));

        var received = new List<InviteIssueRequest>();
        var issued = new IssuedInvite(Guid.NewGuid(), "ABCDEFGH", DateTimeOffset.UtcNow.AddDays(7));
        var invites = new Mock<IInviteCodeService>(MockBehavior.Strict);
        invites.Setup(service => service.IssueAsync(It.IsAny<InviteIssueRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InviteIssueRequest request, CancellationToken _) =>
            {
                received.Add(request);
                return issued;
            });

        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.RemoveAll<ILiffActorResolver>();
            services.AddScoped<ILiffActorResolver>(_ => new ActorReader(actor, actor));
            services.AddSingleton<IAdminInviteCurrentScope>(selected);
            services.AddSingleton(access.Object);
            services.AddSingleton(invites.Object);
        });
        await host.InitializeAsync();

        using var prepared = await host.GetAsync(HandoverIssuePath + "/operation", bearer: true, token: "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        Assert.True(prepared.Headers.CacheControl?.NoStore);
        using var preparedBody = JsonDocument.Parse(await prepared.Content.ReadAsStringAsync());
        string operation = preparedBody.RootElement.GetProperty("operation").GetString()!;

        using var wrongRoute = await IssueAsync(host, operation, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, wrongRoute.StatusCode);
        Assert.Empty(received);

        using var issuedResponse = await IssueHandoverAsync(host, operation, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, issuedResponse.StatusCode);
        Assert.True(issuedResponse.Headers.CacheControl?.NoStore);
        using var result = JsonDocument.Parse(await issuedResponse.Content.ReadAsStringAsync());
        Assert.Equal(issued.Code, result.RootElement.GetProperty("code").GetString());

        using var resumed = await IssueHandoverAsync(host, operation, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal(await issuedResponse.Content.ReadAsStringAsync(), await resumed.Content.ReadAsStringAsync());
        Assert.Equal(2, received.Count);
        Assert.All(received, request =>
        {
            Assert.True(request.IsAdministratorHandover);
            Assert.Equal(InvitePurpose.Administrator, request.Purpose);
            Assert.Equal(actor.ContactId, request.IssuerContactId);
            Assert.Equal(new InviteScope(actor.TenantId, selected.ActiveChannelA), request.Scope);
        });
        Assert.Equal(received[0].OperationId, received[1].OperationId);
        invites.Verify(service => service.IssueAsync(It.IsAny<InviteIssueRequest>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>核對 F8 撤權與 Channel 改派後舊操作立即被拒，兩人也不能互用憑據。只有同作業可取相同原邀請。</summary>
    [Fact]
    public async Task Issue_RechecksRoleTenantAndChannelAndReusesSameOperation()
    {
        var actorA = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var actorB = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var selected = new ScopeReader(actorA.TenantId, actorB.TenantId);
        bool authorizedA = true;
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        int accessChecks = 0;
        access.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "onboarding.admininvite",
                AccessOperation.Create, It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Actor actor, string _, AccessOperation _, DataScope scope, CancellationToken _) =>
            {
                Interlocked.Increment(ref accessChecks);
                Assert.Equal("GoodShepherd2", actor.Product);
                Assert.Equal(actor.TenantId, scope.TenantId);
                Assert.True(actor.ContactId == actorA.ContactId || actor.ContactId == actorB.ContactId);
                bool allowed = actor.ContactId == actorB.ContactId || authorizedA;
                return new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, "synthetic");
            });
        var invites = new Mock<IInviteCodeService>(MockBehavior.Strict);
        var initialScope = new InviteScope(actorA.TenantId, selected.ActiveChannelA);
        var issued = new IssuedInvite(Guid.NewGuid(), "ABCDEFGH", DateTimeOffset.UnixEpoch.AddDays(14));
        var issuedOperations = new Dictionary<Guid, IssuedInvite>();
        Action? beforeIssueReturn = null;
        invites.Setup(service => service.IssueAsync(It.IsAny<InviteIssueRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InviteIssueRequest request, CancellationToken _) =>
            {
                Assert.Equal(InvitePurpose.Administrator, request.Purpose);
                Assert.Equal(initialScope, request.Scope);
                Assert.Equal(actorA.ContactId, request.IssuerContactId);
                Assert.Null(request.TargetContactId);
                Assert.NotEqual(Guid.Empty, request.OperationId);
                beforeIssueReturn?.Invoke();
                return issuedOperations.TryGetValue(request.OperationId, out var existing)
                    ? existing : issuedOperations[request.OperationId] = issued;
            });

        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.RemoveAll<ILiffActorResolver>();
            services.AddScoped<ILiffActorResolver>(_ => new ActorReader(actorA, actorB));
            services.AddSingleton<IAdminInviteCurrentScope>(selected);
            services.AddSingleton(access.Object);
            services.AddSingleton(invites.Object);
        });
        await host.InitializeAsync();
        using var anonymous = await host.GetAsync(IssuePath + "/operation");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(0, accessChecks);
        using var prepared = await host.GetAsync(IssuePath + "/operation", bearer: true, token: "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        Assert.True(prepared.Headers.CacheControl?.NoStore);
        using var preparedBody = JsonDocument.Parse(await prepared.Content.ReadAsStringAsync());
        string credential = preparedBody.RootElement.GetProperty("operation").GetString()!;

        using var exchanged = await IssueAsync(host, credential, "synthetic-token-b");
        Assert.Equal(HttpStatusCode.Forbidden, exchanged.StatusCode);
        authorizedA = false;
        using var revoked = await IssueAsync(host, credential, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.Empty(invites.Invocations);

        authorizedA = true;
        using var first = await IssueAsync(host, credential, "synthetic-token-a");
        using var resumed = await IssueAsync(host, credential, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.True(resumed.Headers.CacheControl?.NoStore);
        var payload = await first.Content.ReadAsStringAsync();
        Assert.Equal(payload, await resumed.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(payload);
        Assert.Equal(issued.Code, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        Assert.Single(issuedOperations);

        beforeIssueReturn = () => authorizedA = false;
        using var revokedDuringIssue = await IssueAsync(host, credential, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, revokedDuringIssue.StatusCode);
        Assert.Empty(await revokedDuringIssue.Content.ReadAsStringAsync());
        authorizedA = true;

        beforeIssueReturn = () => selected.ActiveChannelA = Guid.NewGuid();
        using var reassignedDuringIssue = await IssueAsync(host, credential, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, reassignedDuringIssue.StatusCode);
        Assert.Empty(await reassignedDuringIssue.Content.ReadAsStringAsync());

        selected.ActiveChannelA = Guid.NewGuid();
        using var reassigned = await IssueAsync(host, credential, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, reassigned.StatusCode);
        Assert.Equal(12, accessChecks);
        Assert.Equal(4, invites.Invocations.Count);
    }

    /// <summary>
    /// 以真實發碼路由、線 B 的 F3 查核和嚴格 SDK 替身測試目前配發。
    /// 外教會反向歸屬或非登入部署的 Messaging Channel 不發操作憑據，三案都只辦一次查詢並歸還租約。
    /// </summary>
    [Theory]
    [InlineData(true, true, HttpStatusCode.OK)]
    [InlineData(false, true, HttpStatusCode.Forbidden)]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    public async Task Prepare_RequiresCurrentAuthoritativeTestChannel(bool sameChurch, bool sameChannel,
        HttpStatusCode expected)
    {
        var actor = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var other = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var organization = D365TenantApplicationAccountLookup.TestOrganizationId;
        var slot = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var messagingKey = "2012804957";
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var row = new Entity("account", actor.TenantId)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant",
                new EntityReference("account", sameChurch ? actor.TenantId : other.TenantId)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid",
                sameChannel ? messagingKey : "2012804958"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(item => item.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("account", read.EntityName);
            Assert.Equal(2, read.TopCount);
            var filter = Assert.Single(read.Criteria.Conditions);
            Assert.Equal("accountid", filter.AttributeName);
            Assert.Equal(actor.TenantId, Assert.IsType<Guid>(Assert.Single(filter.Values)));
            return new EntityCollection([row]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(item => item.Service).Returns(sdk.Object);
        lease.Setup(item => item.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(item => item.AuthorizeAsync(It.Is<Actor>(input => input.ContactId == actor.ContactId &&
                input.TenantId == actor.TenantId), "onboarding.admininvite", AccessOperation.Create,
                It.Is<DataScope>(input => input.TenantId == actor.TenantId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var invites = new Mock<IInviteCodeService>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.RemoveAll<ILiffActorResolver>();
            services.AddScoped<ILiffActorResolver>(_ => new ActorReader(actor, other));
            services.AddScoped(_ => new MenuJobChannelAuthority(manager.Object, deployment,
                new LiffOptions("2012805991", messagingKey, "synthetic-liff-id")));
            services.AddSingleton(access.Object);
            services.AddSingleton(invites.Object);
        });
        await host.InitializeAsync();
        using var response = await host.GetAsync(IssuePath + "/operation", bearer: true, token: "synthetic-token-a");
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        if (expected == HttpStatusCode.OK)
        {
            using var json = JsonDocument.Parse(body);
            var operation = Assert.Single(json.RootElement.EnumerateObject());
            Assert.Equal("operation", operation.Name);
            Assert.False(string.IsNullOrEmpty(operation.Value.GetString()));
        }
        else
            Assert.Empty(body);
        invites.VerifyNoOtherCalls();
        manager.Verify(item => item.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        sdk.Verify(item => item.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        sdk.Verify(item => item.Execute(It.IsAny<WhoAmIRequest>()), Times.Once);
        sdk.VerifyNoOtherCalls();
        lease.Verify(item => item.Dispose(), Times.Once);
        lease.Verify(item => item.MarkFaulted(), Times.Never);
    }

    /// <summary>持有短命憑據時也只在同源發碼請求標頭提供，不寫到 URL 及回應內容。</summary>
    private static async Task<HttpResponseMessage> IssueAsync(GoodShepherd2TestHost host, string operation, string bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, IssuePath);
        request.Headers.Authorization = new("Bearer", bearer);
        request.Headers.Add("X-Admin-Invite-Operation", operation);
        return await host.SendAsync(request);
    }

    /// <summary>只透過獨立交接標頭送出伺服器簽發的短期作業憑據。</summary>
    private static async Task<HttpResponseMessage> IssueHandoverAsync(GoodShepherd2TestHost host, string operation, string bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, HandoverIssuePath);
        request.Headers.Authorization = new("Bearer", bearer);
        request.Headers.Add("X-Admin-Handover-Operation", operation);
        return await host.SendAsync(request);
    }

    /// <summary>以各案自己的合成身分替換 F6 D365 查詢，仍使用 host 的真 token audience filter。</summary>
    private sealed class ActorReader(LiffActor a, LiffActor b) : ILiffActorResolver
    {
        /// <summary>只有兩個已驗的合成帳號能從本測試取得 scope，不持有 request 或憑據。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken cancellationToken) =>
            Task.FromResult(identity.UserId switch { "synthetic-a" => a, "synthetic-b" => b, _ => null });
    }

    /// <summary>當次測試持有的正式 F3 候選，改派透過替換合成 ID 重現。</summary>
    private sealed class ScopeReader(Guid churchA, Guid churchB) : IAdminInviteCurrentScope
    {
        private readonly Guid activeChannelB = Guid.NewGuid();

        /// <summary>測試可在兩個已完成請求間模擬正式 Channel 改派。</summary>
        internal Guid ActiveChannelA { get; set; } = Guid.NewGuid();

        /// <summary>本案例只按已驗伺服器 Actor 回候選，沒有跨案共用狀態或資料連線。</summary>
        public Task<InviteScope?> ResolveAsync(Actor actor, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<InviteScope?>(actor.TenantId == churchA
                ? new InviteScope(churchA, ActiveChannelA) : new InviteScope(churchB, activeChannelB));
        }
    }
}
