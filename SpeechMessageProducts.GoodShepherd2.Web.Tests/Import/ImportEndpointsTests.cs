/*
檔案整體說明
目的與定位：保護 G1-8 匯入入口的 F8 權限和預覽票據隔離。
主要流程：真實 HTTP 與 LIFF 驗證 filter 使用合成官方回應，注入兩個教會與不同 F8 權限，
測試甲的預覽不能轉交乙確認，並核對拒絕時未借用業務 SDK、通知故障不改變已提交結果及重送沿用原事件。
使用邊界與維護：每案擁有 loopback 主機、兩個 HTTP client 與短效資料保護 provider。
停止主機後處置資料保護服務及 client。業務 SDK 為記憶體替身，不開 D365 或 LINE 連線。
*/
using System.Net;
using System.Text;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Import;
using SpeechMessageProducts.GoodShepherd2.Web.Import;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Import;

/// <summary>以真實 HTTP 觀察另一個教會的憑證拒絕及完成後的租約歸還。</summary>
public sealed class ImportEndpointsTests
{
    /// <summary>F8 小組權限不足。異教會、不同檔案及無授權都不能提交，原操作者仍可完成。</summary>
    [Fact]
    public async Task Authorization_MemberImport_WrongRoleRejected_AndPreviewBoundToActor()
    {
        var org = Guid.NewGuid();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var actorA = Guid.NewGuid();
        var actorB = Guid.NewGuid();
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(p => p.AuthorizeAsync(It.IsAny<Actor>(), ImportEndpoints.Feature, It.IsAny<AccessOperation>(),
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Actor subject, string feature, AccessOperation operation, DataScope target, CancellationToken ct) =>
            {
                Assert.Equal(subject.TenantId, target.TenantId);
                Assert.Equal("GoodShepherd2", subject.Product);
                return new AccessDecision(true, ScopeLevel.Tenant, "allowed");
            });
        var scopeLimited = new Mock<IAccessPolicy>(MockBehavior.Strict);
        scopeLimited.Setup(p => p.AuthorizeAsync(It.IsAny<Actor>(), ImportEndpoints.Feature, AccessOperation.Read,
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Group, "group-only"));
        var groupOnly = false;
        var isTestChurch = true;
        var active = 0;
        var released = 0;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity? publishedJob = null;
        var commits = 0;
        sdk.Setup(s => s.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = org, ["UserId"] = actorA, ["BusinessUnitId"] = Guid.NewGuid() } };
            var transaction = Assert.IsType<Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest>(request);
            publishedJob = Assert.IsType<Microsoft.Xrm.Sdk.Messages.CreateRequest>(transaction.Requests[0]).Target;
            commits++;
            return new Microsoft.Xrm.Sdk.Messages.ExecuteTransactionResponse();
        });
        sdk.Setup(s => s.Retrieve("contact", actorA, It.IsAny<ColumnSet>())).Returns(
            new Entity("contact", actorA) { ["parentcustomerid"] = new EntityReference("account", tenantA) });
        sdk.Setup(s => s.Retrieve("account", tenantA, It.IsAny<ColumnSet>())).Returns(() =>
            new Entity("account", tenantA)
            {
                ["new_istesttenant"] = new OptionSetValue(isTestChurch ? 100000001 : 100000000),
                ["new_tenantcode"] = "g001"
            });
        var adminRole = Guid.NewGuid();
        var lineId = "U" + new string('a', 32);
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var expression = Assert.IsType<QueryExpression>(query);
            if (expression.EntityName == "new_importjob" && publishedJob is not null)
                return new EntityCollection([publishedJob]);
            if (expression.EntityName == "new_roleassignment")
                return new EntityCollection([ImportNotifierTests.Row(tenantA, actorA, lineId, adminRole)]);
            return new EntityCollection();
        });
        var eventKeys = new List<string>();
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        gateway.Setup(push => push.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Operational, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((PushScope scope, IReadOnlyList<string> users, IReadOnlyList<ISendMessage> messages, MessageCategory category,
                string eventKey, CancellationToken ct) =>
            {
                Assert.Equal(tenantA, scope.TenantId);
                Assert.Equal(lineId, Assert.Single(users));
                Assert.Single(messages);
                Assert.Equal(0, active);
                eventKeys.Add(eventKey);
                return Task.FromException<LinePushGatewayResult>(new TimeoutException("Synthetic push failure."));
            });

        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref active);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(l => l.Service).Returns(sdk.Object);
            lease.Setup(l => l.Dispose()).Callback(() =>
            {
                Interlocked.Increment(ref released);
                Interlocked.Decrement(ref active);
            });
            return lease.Object;
        });

        using var verifier = new HttpClient(new VerificationTransport());
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new ExceptionOutputOptions(false, false));
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Channels:OrganizationId"] = org.ToString("D");
        builder.Services.AddSingleton(diagnostics);
        builder.Services.AddSingleton(manager.Object);
        builder.Services.AddSingleton(gateway.Object);
        builder.Services.AddScoped<IAccessPolicy>(_ => groupOnly ? scopeLimited.Object : policy.Object);
        builder.Services.AddSingleton(new LiffOptions("12345", "67890", "synthetic"));
        builder.Services.AddSingleton(new LiffIdTokenVerifier(verifier, new ChurchClock()));
        builder.Services.AddSingleton<ILiffActorResolver>(new ActorResolver(new LiffActor(actorA, tenantA, []),
            new LiffActor(actorB, tenantB, [])));
        ImportEndpoints.Add(builder);
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        await using var app = builder.Build();
        ImportEndpoints.Map(app);
        await app.StartAsync();
        try
        {
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            const string source = MemberImportTemplate.Header + "\r\n甲,0900000001,";
            groupOnly = true;
            using var groupDenied = await Post(client, "preview", "user-a", source);
            Assert.Equal(HttpStatusCode.Forbidden, groupDenied.StatusCode);
            Assert.Equal(0, released);
            groupOnly = false;

            using var preview = await Post(client, "preview", "user-a", source);
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.True(preview.Headers.CacheControl?.NoStore);
            using var parsed = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
            var receipt = parsed.RootElement.GetProperty("previewReceipt").GetString();
            Assert.NotNull(receipt);
            Assert.Equal(1, released);

            using var differentActor = await Post(client, "confirm", "user-b", source, receipt);
            Assert.Equal(HttpStatusCode.BadRequest, differentActor.StatusCode);
            Assert.Equal(1, released);
            using var changedFile = await Post(client, "confirm", "user-a", source.Replace("0001", "0002", StringComparison.Ordinal), receipt);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, changedFile.StatusCode);
            using var confirmed = await Post(client, "confirm", "user-a", source, receipt);
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using var confirmedBody = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync());
            Assert.Equal("unavailable", confirmedBody.RootElement.GetProperty("notification").GetString());
            Assert.Equal($"member-import:{publishedJob!.Id:N}", Assert.Single(eventKeys));
            using var replay = await Post(client, "confirm", "user-a", source, receipt);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var replayBody = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.True(replayBody.RootElement.GetProperty("isReplay").GetBoolean());
            Assert.Equal(1, commits);
            Assert.Equal(2, eventKeys.Count);
            Assert.Equal(eventKeys[0], eventKeys[1]);
            Assert.Equal(0, active);
            Assert.Equal(6, released);

            using var invalidCode = await Post(client, "preview", "user-a", source, church: "g050");
            Assert.Equal(HttpStatusCode.BadRequest, invalidCode.StatusCode);
            Assert.Equal(6, released);
            using var wrongChurch = await Post(client, "preview", "user-a", source, church: "g002");
            Assert.Equal(HttpStatusCode.Forbidden, wrongChurch.StatusCode);
            using var rehearsal = await Post(client, "preview", "user-a", source, church: "g001");
            Assert.Equal(HttpStatusCode.OK, rehearsal.StatusCode);
            using var rehearsalJson = JsonDocument.Parse(await rehearsal.Content.ReadAsStringAsync());
            var rehearsalReceipt = rehearsalJson.RootElement.GetProperty("previewReceipt").GetString();
            Assert.NotNull(rehearsalReceipt);
            using var omittedChurch = await Post(client, "confirm", "user-a", source, rehearsalReceipt);
            Assert.Equal(HttpStatusCode.BadRequest, omittedChurch.StatusCode);
            isTestChurch = false;
            using var revoked = await Post(client, "confirm", "user-a", source, rehearsalReceipt, "g001");
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
            Assert.Equal(9, released);
            Assert.Equal(0, active);
        }
        finally { await app.StopAsync(); }
    }

    /// <summary>每次只在當次 HTTP 請求寫入合成 Bearer，請求完成後即釋放原檔內容。</summary>
    private static async Task<HttpResponseMessage> Post(HttpClient client, string route, string token, string csv, string? receipt = null, string? church = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/gs2/import/" + route)
            { Content = new StringContent(csv, Encoding.UTF8, "text/csv") };
        request.Headers.Authorization = new("Bearer", token);
        if (receipt is not null) request.Headers.Add("X-Import-Preview", receipt);
        if (church is not null) request.Headers.Add("X-Import-Rehearsal-Church", church);
        return await client.SendAsync(request);
    }

    /// <summary>由當案合成身分映射兩個不可變的教會 actor，沒有額外的連線或資源。</summary>
    private sealed class ActorResolver(LiffActor first, LiffActor second) : ILiffActorResolver
    {
        /// <summary>只有兩種合成使用者，由真實 verifier 輸出身分鍵。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken cancellationToken) =>
            Task.FromResult<LiffActor?>(identity.UserId == "user-a" ? first : second);
    }

    /// <summary>由當案 HttpClient 擁有。只回應共用 verifier 所需的官方格式，無外部 I/O。</summary>
    private sealed class VerificationTransport : HttpMessageHandler
    {
        /// <summary>回當次合成 actor 的官方驗證形狀。應答物件交給呼叫端 dispose。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var subject = body.StartsWith("id_token=user-a&", StringComparison.Ordinal) ? "user-a" : "user-b";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { aud = "12345", sub = subject, exp = 1893456000L }),
                    Encoding.UTF8, "application/json")
            };
        }
    }
}
