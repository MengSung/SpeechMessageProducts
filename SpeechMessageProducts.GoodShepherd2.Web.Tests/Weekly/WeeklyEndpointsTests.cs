/*
檔案整體說明
目的與定位：驗證 G2-2 Web 端點在缺部署、假冒教會與區長越權情境的拒絕方式。
主要功能與流程：測試使用合成 LIFF actor、權威讀端與快照讀取計數器直接呼叫真正的處理器。
分別注入無身分、他教會資料、跨區、身分改變與偽造欄位，檢查拒絕狀態及讀取次數。
使用同教會兩區快照執行 HTTP JSON 結果，逐一確認回應欄位、路徑、計數及快取限制。
使用邊界與維護：測試不啟動網路、D365、SQL 或 LINE；每個 HttpContext 和資料端由各測試持有，
樣本只有合成識別與計數，非同步作業全部等待，測試釋放 HTTP 串流、JSON 文件與 DI 容器。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護 Web 查詢始終使用當次 LIFF 授權和固定部署組織的契約。</summary>
public sealed class WeeklyEndpointsTests
{
    /// <summary>無身分和未配置一律拒絕，處理器不能在 HTTP Context 沒有角色驗證時讀取資料。</summary>
    [Fact]
    public async Task Weekly_AnonymousOrUnconfigured_DoesNotLoadData()
    {
        var ctx = new DefaultHttpContext();
        Assert.Equal(403, Code(await WeeklyEndpoints.ReadAsync(ctx, null, null, null)));
        ctx.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        Assert.Equal(503, Code(await WeeklyEndpoints.ReadAsync(ctx, null, null, null)));
        Assert.Equal("no-store", ctx.Response.Headers.CacheControl);
    }

    /// <summary>即使看似權威的角色回傳其他教會，整份查詢仍拒絕，不向瀏覽器發布識別。</summary>
    [Fact]
    public async Task Weekly_AuthorityMismatchedChurch_FailsClosed()
    {
        var fixture = new Fixture();
        var ctx = fixture.Context();
        fixture.Access = fixture.Access with { Scope = new WeeklyScope(fixture.Deployment.Organization, Guid.NewGuid()) };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => WeeklyEndpoints.ReadAsync(ctx, fixture.Deployment, fixture, fixture.Clock));
        Assert.Equal("no-store", ctx.Response.Headers.CacheControl);
    }

    /// <summary>區長取得本區 JSON 列與計數，另一個確實存在的區在讀取資料前被拒絕。</summary>
    [Fact]
    public async Task Weekly_AreaEndpoint_UsesOnlyTheAuthorizedArea()
    {
        var fixture = new Fixture();
        var scope = fixture.Access.Scope;
        var period = new WeeklyPeriod(scope, new DateTime(2026, 12, 6));
        var otherArea = Guid.NewGuid();
        var allowedGroup = Guid.NewGuid();
        var otherGroup = Guid.NewGuid();
        var tree = new PastoralTreeSnapshot(scope.OrganizationId, scope.ChurchId,
            [new(fixture.Area, null, "甲區"), new(otherArea, null, "乙區"),
             new(allowedGroup, fixture.Area, "本區小組"), new(otherGroup, otherArea, "他區小組")]);
        fixture.Snapshot = new WeeklySnapshot(period, 7,
            [new(allowedGroup, fixture.Area, tree.FindPath(allowedGroup)!, 3, 2, 1),
             new(otherGroup, otherArea, tree.FindPath(otherGroup)!, 50, 25, 10)]);
        var query = new PastorDashboardQuery(fixture);
        await using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();

        var denied = fixture.Context($"?week=20261206&areaId={otherArea:D}");
        denied.RequestServices = services;
        using var deniedBody = new MemoryStream();
        denied.Response.Body = deniedBody;
        var deniedResult = await PastorDashboardEndpoints.ReadAsync(denied, fixture.Deployment, fixture, fixture.Clock,
            query, area: true);
        await deniedResult.ExecuteAsync(denied);
        Assert.Equal(403, denied.Response.StatusCode);
        Assert.Equal(0, deniedBody.Length);
        Assert.Equal(0, fixture.Reads);

        var allowed = fixture.Context($"?week=20261206&areaId={fixture.Area:D}");
        allowed.RequestServices = services;
        using var allowedBody = new MemoryStream();
        allowed.Response.Body = allowedBody;
        var allowedResult = await PastorDashboardEndpoints.ReadAsync(allowed, fixture.Deployment, fixture, fixture.Clock,
            query, area: true);
        await allowedResult.ExecuteAsync(allowed);
        Assert.Equal(200, allowed.Response.StatusCode);
        Assert.Equal("no-store", allowed.Response.Headers.CacheControl);
        Assert.Equal(1, fixture.Reads);
        Assert.Equal(period, fixture.LastPeriod);

        allowedBody.Position = 0;
        using var document = await JsonDocument.ParseAsync(allowedBody);
        var response = document.RootElement;
        Assert.Equal(4, response.EnumerateObject().Count());
        Assert.Equal("20261206", response.GetProperty("weekKey").GetString());
        Assert.Equal(7, response.GetProperty("version").GetInt64());
        var totals = response.GetProperty("totals");
        Assert.Equal(5, totals.EnumerateObject().Count());
        Assert.Equal(1, totals.GetProperty("uploaded").GetInt32());
        Assert.Equal(0, totals.GetProperty("unknown").GetInt32());
        Assert.Equal(3, totals.GetProperty("present").GetInt32());
        Assert.Equal(2, totals.GetProperty("newcomers").GetInt32());
        Assert.Equal(1, totals.GetProperty("linkedAttendance").GetInt32());
        var row = Assert.Single(response.GetProperty("rows").EnumerateArray());
        Assert.Equal(5, row.EnumerateObject().Count());
        Assert.Equal(allowedGroup, row.GetProperty("groupId").GetGuid());
        Assert.Collection(row.GetProperty("path").EnumerateArray(),
            area => Assert.Equal("甲區", area.GetString()),
            group => Assert.Equal("本區小組", group.GetString()));
        Assert.Equal(3, row.GetProperty("present").GetInt32());
        Assert.Equal(2, row.GetProperty("newcomers").GetInt32());
        Assert.Equal(1, row.GetProperty("linkedAttendance").GetInt32());
    }

    /// <summary>即使是當前牧師也拒絕由前端提交教會路由，標準週鍵查詢仍保留原本授權。</summary>
    [Fact]
    public async Task Weekly_DashboardRejectsClientChurchAndDoesNotReusePriorActor()
    {
        var fixture = new Fixture();
        fixture.Access = fixture.Access with { CanViewChurch = true };
        var attempted = fixture.Context($"?week=20261206&churchId={Guid.NewGuid():D}");
        var result = await PastorDashboardEndpoints.ReadAsync(attempted, fixture.Deployment, fixture, fixture.Clock,
            new PastorDashboardQuery(fixture), area: false);
        Assert.Equal(400, Code(result));
        Assert.Equal(0, fixture.Reads);

        var correct = fixture.Context("?week=20261206");
        Assert.Equal(404, Code(await PastorDashboardEndpoints.ReadAsync(correct, fixture.Deployment, fixture, fixture.Clock,
            new PastorDashboardQuery(fixture), area: false)));
        fixture.Access = fixture.Access with { CanViewChurch = false };
        Assert.Equal(403, Code(await PastorDashboardEndpoints.ReadAsync(correct, fixture.Deployment, fixture, fixture.Clock,
            new PastorDashboardQuery(fixture), area: false)));
        Assert.Equal(1, fixture.Reads);
    }

    /// <summary>同教會兩位均可操作的小組長，仍不能跨身分使用上一張表單的識別。</summary>
    [Fact]
    public async Task Weekly_PreviousActorFormCannotBeSubmittedByAnAuthorizedReplacement()
    {
        var fixture = new Fixture();
        fixture.Access = fixture.Access with
        {
            Groups = [new WeeklyGroupChoice(new WeeklyGroup(fixture.Access.Scope, Guid.NewGuid(), fixture.Area), "同組")]
        };
        var original = fixture.Context();
        Assert.Equal(200, Code(await WeeklyEndpoints.ReadAsync(original, fixture.Deployment, fixture, fixture.Clock)));
        string tag = original.Response.Headers.ETag.ToString();
        Assert.NotEmpty(tag);
        var replacement = Guid.NewGuid();
        fixture.Access = fixture.Access with { ContactId = replacement };
        var next = fixture.Context();
        next.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(replacement, fixture.Access.Scope.ChurchId, []);
        next.Request.Headers.IfMatch = tag;
        next.Request.ContentType = "application/json";
        using var body = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            groupId = fixture.Access.Groups[0].Group.GroupId, expectedWeek = "20261213",
            present = 0, newcomers = 0
        }));
        next.Request.Body = body;
        next.Request.ContentLength = body.Length;

        // 任何角色混用抵達服務都會解參考空替身而失敗，斷言明確拒絕在任何業務讀取前。
        var reportService = new WeeklyReportService(null!, null!, fixture.Clock, null!);
        Assert.Equal(412, Code(await WeeklyEndpoints.SubmitAsync(next, fixture.Deployment, fixture, reportService)));
        Assert.Equal(0, fixture.Reads);
    }

    /// <summary>確認預期拒絕以固定 HTTP 結果返回，不讀不可信的錯誤本文。</summary>
    private static int? Code(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    /// <summary>單一測試持有的 LIFF 權威和快照讀端；寫入完全無法執行。</summary>
    private sealed class Fixture : IWeeklyAccessAuthority, IWeeklySnapshotStore, IClock
    {
        private readonly Guid subject = Guid.NewGuid();
        internal Guid Area { get; } = Guid.NewGuid();
        internal WeeklyDeployment Deployment { get; } = new(Guid.NewGuid());
        internal WeeklyAccess Access { get; set; }
        internal IChurchClock Clock => new ChurchClock(this);
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 12, 2, 0, 0, TimeSpan.Zero);
        internal int Reads { get; private set; }
        internal WeeklyPeriod LastPeriod { get; private set; }

        /// <summary>測試明確放入的一份已發布快照，未設定時維持查無資料。</summary>
        internal WeeklySnapshot? Snapshot { get; set; }

        internal Fixture()
        {
            Access = new WeeklyAccess(new WeeklyScope(Deployment.Organization, Guid.NewGuid()), subject,
                false, [], [new WeeklyAreaChoice(Area, "甲區")]);
        }

        internal DefaultHttpContext Context(string? query = null)
        {
            var ctx = new DefaultHttpContext();
            ctx.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(subject, Access.Scope.ChurchId, []);
            if (query is not null) ctx.Request.QueryString = new QueryString(query);
            return ctx;
        }

        public Task<WeeklyAccess?> ResolveAsync(WeeklyScope scope, LiffActor actor, CancellationToken cancellationToken) =>
            Task.FromResult<WeeklyAccess?>(Access);
        public Task<WeeklySnapshot?> ReadAsync(WeeklyPeriod period, CancellationToken cancellationToken)
        {
            Reads++;
            LastPeriod = period;
            return Task.FromResult(Snapshot);
        }
        public Task<bool> TryPublishAsync(WeeklySnapshot candidate, long expectedVersion, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("唯讀測試不能寫入。");
    }
}
