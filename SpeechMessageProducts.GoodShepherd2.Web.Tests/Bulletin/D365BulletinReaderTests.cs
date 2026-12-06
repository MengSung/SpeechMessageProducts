/*
檔案整體說明
目的與定位：驗證 G1-9 的佈告讀取器沿用固定組織租約，並且只讀取同教會、有效期限內的公告。
主要功能與流程：以嚴格合成 SDK 注入錯組織、會友轉籍、非測試教會、非同教會公告、重複正式列及
分頁截斷。全文另外驗證正式主鍵、範圍拒絕、缺席、重複及欄位大小。LIFF 測試注入缺 actor、缺來源及不一致的會友權威。正常案例核對查詢條件及租約歸還。
使用邊界與維護：合成依賴只有當次操作的生命週期，測試不連 D365 或 LINE，例外時驗證先作故障標記再釋放。
*/
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>使用有界合成 SDK 回應驗證佈告讀取的正式邊界。</summary>
public sealed class D365BulletinReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    /// <summary>故障時拒絕回傳部分候選，成功只保留同教會和當次受眾，所有路徑歸還原租約。</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("other-organization")]
    [InlineData("other-contact")]
    [InlineData("not-test-church")]
    [InlineData("foreign-row")]
    [InlineData("duplicate-row")]
    [InlineData("more-records")]
    [InlineData("detail-allowed")]
    [InlineData("detail-missing")]
    [InlineData("detail-other-audience")]
    [InlineData("detail-foreign-id")]
    [InlineData("detail-too-long")]
    [InlineData("detail-duplicate")]
    [InlineData("detail-liff-allowed")]
    [InlineData("detail-liff-missing")]
    [InlineData("liff-summary")]
    public async Task Read_VerifiesScopeAndReturnsLease(string scenario)
    {
        var detail = scenario.StartsWith("detail-", StringComparison.Ordinal);
        var faults = scenario is not ("success" or "detail-allowed" or "detail-missing" or "detail-other-audience" or
            "detail-liff-allowed" or "detail-liff-missing" or "liff-summary");
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "other-organization" ? Guid.NewGuid() : organization,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", scenario == "other-contact" ? Guid.NewGuid() : church)
        });
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(new Entity("account", church)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(scenario == "not-test-church" ? 100000000 : 100000001),
            ["new_product"] = "GoodShepherd2"
        });

        var own = Announcement(church, BulletinAudience.Everyone);
        var scoped = Announcement(church, BulletinAudience.GroupLeaders);
        var foreign = Announcement(Guid.NewGuid(), BulletinAudience.Everyone);
        var detailId = scenario == "detail-other-audience" ? scoped.Id : own.Id;
        own["new_body"] = scenario == "detail-too-long" ? new string('文', 4001) : "佈告全文";
        scoped["new_body"] = "受限全文";
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_bulletin", query.EntityName);
            Assert.Equal(detail ? 2 : AudienceFilter.MaximumCandidates + 1, query.TopCount);
            Assert.Equal(detail, query.ColumnSet.Columns.Contains("new_body"));
            if (detail)
                Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_bulletinid" &&
                    c.Operator == ConditionOperator.Equal && Equals(c.Values[0], detailId));
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" &&
                c.Operator == ConditionOperator.Equal && Equals(c.Values[0], church));
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_publishon" &&
                c.Operator == ConditionOperator.LessEqual && Equals(c.Values[0], Now.UtcDateTime));
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_bulletinstatus" &&
                c.Operator == ConditionOperator.Equal && Equals(c.Values[0], (int)BulletinStatus.Published));
            return new EntityCollection(scenario switch
            {
                "detail-allowed" or "detail-liff-allowed" or "detail-too-long" => [own],
                "detail-missing" or "detail-liff-missing" => [],
                "detail-other-audience" or "detail-foreign-id" => [scoped],
                "detail-duplicate" => [own, own],
                "foreign-row" => [own, foreign],
                "duplicate-row" => [own, own],
                _ => [own, scoped]
            }) { MoreRecords = scenario == "more-records" };
        });

        var sequence = new MockSequence();
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        if (faults)
            lease.InSequence(sequence).Setup(value => value.MarkFaulted());
        lease.InSequence(sequence).Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var reader = new D365BulletinReader(manager.Object, organization);
        var viewer = new BulletinViewer(church, contact, false, false, null);
        if (scenario is "detail-liff-allowed" or "detail-liff-missing" or "liff-summary")
        {
            var context = new DefaultHttpContext();
            var actor = new LiffActor(contact, church, []);
            context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
            context.Request.QueryString = new QueryString($"?tenantId={Guid.NewGuid():D}&role=admin");
            var result = await BulletinReadEndpoints.ReadAsync(context, detail ? detailId : null,
                new ViewerSource(actor, viewer), reader, new FixedClock(Now));
            Assert.Equal(scenario == "detail-liff-missing" ? 404 : 200,
                Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (scenario == "detail-liff-allowed")
            {
                var value = Assert.IsType<BulletinDetail>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                Assert.Equal(own.Id, value.Id);
                Assert.Equal("佈告全文", value.Body);
            }
            if (scenario == "liff-summary")
            {
                var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
                var json = System.Text.Json.JsonSerializer.Serialize(value);
                Assert.Contains(own.Id.ToString("D"), json, StringComparison.Ordinal);
                Assert.DoesNotContain(scoped.Id.ToString("D"), json, StringComparison.Ordinal);
                Assert.DoesNotContain("佈告全文", json, StringComparison.Ordinal);
                Assert.DoesNotContain(church.ToString("D"), json, StringComparison.Ordinal);
            }
        }
        else if (detail)
        {
            if (faults)
                Assert.ThrowsAny<InvalidOperationException>(() => { _ = reader.ReadDetail(viewer, detailId, Now, default); });
            else
            {
                var result = reader.ReadDetail(viewer, detailId, Now, default);
                if (scenario == "detail-allowed")
                {
                    Assert.NotNull(result);
                    Assert.Equal(own.Id, result.Id);
                    Assert.Equal("佈告全文", result.Body);
                }
                else
                    Assert.Null(result);
            }
        }
        else if (scenario == "success")
            Assert.Equal(own.Id, Assert.Single(reader.ReadLatest(viewer, Now, default)).Id);
        else
            Assert.ThrowsAny<InvalidOperationException>(() => reader.ReadLatest(viewer, Now, default));

        sdk.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()),
            scenario is "other-organization" or "other-contact" or "not-test-church" ? Times.Never() : Times.Once());
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), faults ? Times.Once() : Times.Never());
    }

    /// <summary>HTTP 邊界缺有效 actor 或權威範圍時回固定狀態且不進入 D365；請求參數無法補正身分。</summary>
    [Theory]
    [InlineData("missing-actor", 403)]
    [InlineData("missing-authority", 503)]
    [InlineData("unresolved-viewer", 403)]
    [InlineData("foreign-church", 403)]
    [InlineData("foreign-contact", 403)]
    [InlineData("empty-id", 404)]
    public async Task DetailEndpoint_RejectsMissingOrMismatchedViewerBeforeDataAccess(string scenario, int expected)
    {
        var actor = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString($"?tenantId={actor.TenantId:D}&contactId={actor.ContactId:D}&role=admin");
        if (scenario != "missing-actor")
            context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        var viewer = new BulletinViewer(
            scenario == "foreign-church" ? Guid.NewGuid() : actor.TenantId,
            scenario == "foreign-contact" ? Guid.NewGuid() : actor.ContactId, false, false, null);
        var source = new ViewerSource(actor, scenario == "unresolved-viewer" ? null : viewer);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var result = await BulletinReadEndpoints.ReadAsync(context,
            scenario == "empty-id" ? Guid.Empty : Guid.NewGuid(),
            scenario == "missing-authority" ? null : source,
            new D365BulletinReader(manager.Object, Guid.NewGuid()), TimeProvider.System);

        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(scenario is "missing-actor" or "missing-authority" or "empty-id" ? 0 : 1, source.Calls);
        manager.VerifyNoOtherCalls();
    }

    /// <summary>真實路由對摘要、全文及公告管理均先驗 Bearer，匿名回應禁止快取且沒有官方驗證或 SDK 呼叫。</summary>
    [Fact]
    public async Task BulletinRoutes_RejectAnonymousWithoutOpeningAuthority()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var identityResolver = new Mock<ILiffActorResolver>(MockBehavior.Strict);
        using var verifierHttp = new HttpClient(new NoVerificationTransport());
        builder.Services.AddSingleton(new LiffIdTokenVerifier(verifierHttp, new ChurchClock()));
        builder.Services.AddSingleton(new LiffOptions("123", "456", "synthetic"));
        builder.Services.AddSingleton(identityResolver.Object);
        builder.Services.AddSingleton(_ => new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false)));
        await using var app = builder.Build();
        BulletinReadEndpoints.MapEndpoints(app);
        BulletinAdminEndpoints.MapEndpoints(app);
        await app.StartAsync();
        try
        {
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(addresses)), Timeout = TimeSpan.FromSeconds(5) };
            foreach (var route in new[] { "api/gs2/admin/bulletin", "api/gs2/admin/bulletin/groups", "api/gs2/bulletin", $"api/gs2/bulletin/{Guid.NewGuid():D}", "api/gs2/bulletin/invalid-id" })
            {
                using var result = await client.GetAsync(new Uri(route, UriKind.Relative));
                Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
                Assert.True(result.Headers.CacheControl?.NoStore);
            }
            foreach (var route in new[] { "api/gs2/admin/bulletin/operation-ticket", "api/gs2/admin/bulletin/operations" })
            {
                using var result = await client.PostAsync(new Uri(route, UriKind.Relative), null);
                Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
                Assert.True(result.Headers.CacheControl?.NoStore);
            }
            identityResolver.VerifyNoOtherCalls();
        }
        finally { await app.StopAsync(); }
    }

    /// <summary>固定單次 SQL／SDK 邊界驗證所用時刻，不啟動計時器。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>維持整個測試的發布期限基線，不讀實際系統時間。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>解析器替身只保存當案合成 actor 與投影，驗證端點交付的不是 URL 裡的身分。</summary>
    private sealed class ViewerSource(LiffActor expected, BulletinViewer? result) : IBulletinViewerSource
    {
        /// <summary>用於斷言拒絕發生於權威讀取前或後。</summary>
        internal int Calls { get; private set; }

        /// <summary>檢查當案的 server actor 原實例，回傳該案預設的合法或錯配資料。</summary>
        public ValueTask<BulletinViewer?> ResolveAsync(LiffActor actor, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Same(expected, actor);
            Calls++;
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>測試擁有的離線傳輸。匿名請求若進入驗證會立即失敗，無任何外部連線或自有資源。</summary>
    private sealed class NoVerificationTransport : HttpMessageHandler
    {
        /// <summary>任何傳輸皆為此匿名案例的失敗，保留原呼叫直到傳輸正式歸還。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Anonymous bulletin request reached token verification.");
    }

    /// <summary>建立一筆未到期的正式佈告形狀，讓測試只改動權威範圍及受眾。</summary>
    private static Entity Announcement(Guid church, BulletinAudience audience) =>
        new("new_bulletin", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["statecode"] = new OptionSetValue(0),
            ["new_bulletinstatus"] = new OptionSetValue((int)BulletinStatus.Published),
            ["new_audience"] = new OptionSetValue((int)audience),
            ["new_name"] = "合成公告",
            ["new_publishon"] = Now.UtcDateTime
        };
}
