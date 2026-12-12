/*
檔案整體說明
目的與定位：G2-1 代禱和小組代登的 LIFF 端點驗收，使用合成交件，不連 Dataverse 或 LINE。
主要功能與流程：交叉兩個有效 actor 與站內個人票證，檢查端點不能以請求身分替換正式教會。
原案重送需使用同一寫入意圖，已驗收件不含祈禱文字。同名資料分別以正式 ID 發布，重複 ID 則整批拒絕。
使用邊界與維護：每個 DefaultHttpContext、合成 actor、正文、儲存、固定時鐘與 Data Protection provider 都屬該測試。
Request 串流借給端點直到同步完成 await，using 由 fixture 釋放。無外部資源、秘密、跨測試狀態或背景工作。
*/
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>保護兩個只在本案驗身及正式資料擁有者接通時開放的 LIFF 操作。</summary>
public sealed class DailyEndpointsTests
{
    /// <summary>同票重送共用原鍵，外教會、換人、過期或未知寫入器不許借用該票。</summary>
    [Fact]
    public async Task PrayerTicket_IsBoundToTheVerifiedActorAndOriginalOperation()
    {
        var fixture = new Rig();
        var ticket = fixture.Tickets.Issue(fixture.Actor);
        using var original = Body(new { operationTicket = ticket, body = "同行" });
        using var replay = Body(new { operationTicket = ticket, body = "同行" });
        using var otherChurch = Body(new { operationTicket = ticket, body = "同行" });
        using var otherMember = Body(new { operationTicket = ticket, body = "同行" });
        using var invalid = Body(new { operationTicket = ticket, body = "同行", tenantId = Guid.NewGuid() });

        Assert.Equal(200, Status(await DailyEndpoints.SubmitPrayerAsync(Context(fixture.Actor, original), fixture.Tickets, fixture.Prayer)));
        Assert.Equal(200, Status(await DailyEndpoints.SubmitPrayerAsync(Context(fixture.Actor, replay), fixture.Tickets, fixture.Prayer)));
        Assert.Equal(403, Status(await DailyEndpoints.SubmitPrayerAsync(Context(new LiffActor(fixture.Actor.ContactId, Guid.NewGuid(), []), otherChurch), fixture.Tickets, fixture.Prayer)));
        Assert.Equal(403, Status(await DailyEndpoints.SubmitPrayerAsync(Context(new LiffActor(Guid.NewGuid(), fixture.Actor.TenantId, []), otherMember), fixture.Tickets, fixture.Prayer)));
        Assert.Equal(400, Status(await DailyEndpoints.SubmitPrayerAsync(Context(fixture.Actor, invalid), fixture.Tickets, fixture.Prayer)));
        Assert.Equal(503, Status(await DailyEndpoints.IssuePrayerTicketAsync(Context(fixture.Actor), fixture.Tickets, null)));
        Assert.Equal(2, fixture.Prayers.Count);
        Assert.Equal(fixture.Prayers[0].OperationId, fixture.Prayers[1].OperationId);
        Assert.Equal(fixture.Actor.TenantId, fixture.Prayers[0].Scope.ChurchId);
        Assert.Equal("1234", fixture.Prayers[0].Origin.ChannelId);
        Assert.Null(fixture.Prayers[0].Origin.LineUserId);
        Assert.Null(fixture.Prayers[0].Origin.WebhookEventId);
    }

    /// <summary>有效票證發出後若原配發已撤回，資料端拒絕應回 403 且不得保存申請。</summary>
    [Fact]
    public async Task Prayer_RevokedAtCommitReturnsForbidden()
    {
        var fixture = new Rig { Denied = true };
        using var form = Body(new { operationTicket = fixture.Tickets.Issue(fixture.Actor), body = "同行" });
        Assert.Equal(403, Status(await DailyEndpoints.SubmitPrayerAsync(
            Context(fixture.Actor, form), fixture.Tickets, fixture.Prayer)));
        Assert.Empty(fixture.Prayers);
    }

    /// <summary>來源明確未知時回 202、同一張票可以對帳；權威消失或授權改派時不得當成功。</summary>
    [Fact]
    public async Task PrayerResultUnknown_RemainsOnTheOriginalOperation()
    {
        var fixture = new Rig { Unknown = true };
        var ticket = fixture.Tickets.Issue(fixture.Actor);
        using var original = Body(new { operationTicket = ticket, body = "同行" });
        Assert.Equal(202, Status(await DailyEndpoints.SubmitPrayerAsync(Context(fixture.Actor, original), fixture.Tickets, fixture.Prayer)));
        fixture.Unknown = false;
        using var replay = Body(new { operationTicket = ticket, body = "同行" });
        var context = Context(fixture.Actor, replay);
        Assert.Equal(200, Status(await DailyEndpoints.SubmitPrayerAsync(context, fixture.Tickets, fixture.Prayer)));
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        Assert.Equal(fixture.Prayers[0].OperationId, fixture.Prayers[1].OperationId);
    }

    /// <summary>目錄只發布擁有者認可的正式同教會資料，合法同名保留，重複 ID 觸發 Host 診斷。</summary>
    [Fact]
    public async Task ProxyDirectory_DoesNotMergeNamesOrPublishDuplicateIds()
    {
        var fixture = new Rig();
        fixture.Members = [new(Guid.NewGuid(), "同名"), new(Guid.NewGuid(), "同名")];
        Assert.Equal(200, Status(await DailyEndpoints.ReadProxyDirectoryAsync(Context(fixture.Actor), fixture)));
        fixture.Members = [fixture.Members[0], fixture.Members[0]];
        await Assert.ThrowsAsync<InvalidOperationException>(() => DailyEndpoints.ReadProxyDirectoryAsync(Context(fixture.Actor), fixture));
        Assert.Null(fixture.LastProxy);
    }

    /// <summary>只承認正式目標與週日，真正資料擁有者拒絕異教會／已撤資格，回應不透露範圍。</summary>
    [Fact]
    public async Task ProxySubmission_RejectsUnverifiedDateOrTargetAndNeverTrustsRequestScope()
    {
        var fixture = new Rig();
        var contact = Guid.NewGuid();
        fixture.Members = [new(contact, "同名")];
        using var valid = Body(new { contactId = contact, localSunday = "2026-12-06" });
        using var wrongDay = Body(new { contactId = contact, localSunday = "2026-12-07" });
        using var wrongTarget = Body(new { contactId = Guid.NewGuid(), localSunday = "2026-12-06" });
        using var extra = Body(new { contactId = contact, localSunday = "2026-12-06", churchId = Guid.NewGuid() });
        Assert.Equal(400, Status(await DailyEndpoints.SubmitProxyAsync(Context(fixture.Actor, wrongDay), fixture)));
        Assert.Equal(400, Status(await DailyEndpoints.SubmitProxyAsync(Context(fixture.Actor, extra), fixture)));
        Assert.Null(fixture.LastProxy);
        Assert.Equal(403, Status(await DailyEndpoints.SubmitProxyAsync(Context(fixture.Actor, wrongTarget), fixture)));
        Assert.Equal(200, Status(await DailyEndpoints.SubmitProxyAsync(Context(fixture.Actor, valid), fixture)));
        Assert.Equal((fixture.Actor, contact, new DateTime(2026, 12, 6)), fixture.LastProxy);
    }

    /// <summary>同一 LINE Contact 換教會後，頁面舊 context 在領票或任何業務呼叫前得到 428。</summary>
    [Theory]
    [InlineData("same")]
    [InlineData("changed-church")]
    [InlineData("changed-contact")]
    [InlineData("missing")]
    [InlineData("wrong-purpose")]
    [InlineData("duplicate")]
    public async Task DailyContext_ProtectsEveryOperationAgainstStalePageScope(string scenario)
    {
        var fixture = new Rig();
        var filter = new DailyContextFilter();
        var actor = scenario switch
        {
            "changed-church" => new LiffActor(fixture.Actor.ContactId, Guid.NewGuid(), []),
            "changed-contact" => new LiffActor(Guid.NewGuid(), fixture.Actor.TenantId, []),
            _ => fixture.Actor
        };
        var http = Context(actor);
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Tickets);
        using var provider = services.BuildServiceProvider();
        http.RequestServices = provider;
        var contextTicket = fixture.Tickets.IssueContext(fixture.Actor);
        if (scenario != "missing")
            http.Request.Headers[DailyContextFilter.HeaderName] = scenario switch
            {
                "duplicate" => new Microsoft.Extensions.Primitives.StringValues(new[] { contextTicket, contextTicket }),
                "wrong-purpose" => new Microsoft.Extensions.Primitives.StringValues(fixture.Tickets.Issue(fixture.Actor)),
                _ => new Microsoft.Extensions.Primitives.StringValues(contextTicket)
            };

        var called = false;
        ValueTask<object?> Next(EndpointFilterInvocationContext current)
        {
            Assert.Same(http, current.HttpContext);
            called = true;
            return ValueTask.FromResult<object?>(Results.Ok());
        }

        var result = (IResult)(await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), Next))!;
        Assert.Equal(scenario == "same" ? 200 : 428, Status(result));
        Assert.Equal(scenario == "same", called);
        Assert.Equal("no-store", http.Response.Headers.CacheControl);
    }

    /// <summary>身份來源失去 actor 的 403 要清整頁，已驗頁面的業務 403 必須保留。</summary>
    [Theory]
    [InlineData(false, 428)]
    [InlineData(true, 403)]
    public async Task DailyContext_SeparatesLostIdentityFromRoleDenial(bool verified, int expected)
    {
        var rig = new Rig();
        var http = Context(rig.Actor);
        var services = new ServiceCollection();
        services.AddSingleton(rig.Tickets);
        using var provider = services.BuildServiceProvider();
        http.RequestServices = provider;
        http.Request.Headers[DailyContextFilter.HeaderName] = rig.Tickets.IssueContext(rig.Actor);
        var context = new DefaultEndpointFilterInvocationContext(http);
        var boundary = new DailyAccessBoundary();

        var result = await boundary.InvokeAsync(context, invocation => verified
            ? new DailyContextFilter().InvokeAsync(invocation,
                _ => ValueTask.FromResult<object?>(Results.StatusCode(403)))
            : ValueTask.FromResult<object?>(Results.StatusCode(403)));
        Assert.Equal(expected, Status(Assert.IsAssignableFrom<IResult>(result)));
    }

    /// <summary>產生測試擁有的記憶體串流，端點只有借用權。</summary>
    private static MemoryStream Body(object form) => new(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(form)));

    /// <summary>模擬剛從 F6 過濾器取得的當次身分；任何傳入正文都無法代替 actor。</summary>
    private static DefaultHttpContext Context(LiffActor actor, MemoryStream? body = null)
    {
        var context = new DefaultHttpContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        if (body is not null)
        {
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = body;
        }
        return context;
    }

    /// <summary>從實際結果介面讀 HTTP 狀態，沒有使用外部站台。</summary>
    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    /// <summary>每案保有唯一票證環與合成權威。測試完成後全部由 fixture 結束，沒有外部工作。</summary>
    private sealed class Rig : IPrayerSubmissionWriter, IDailyProxyAttendance, IClock
    {
        /// <summary>測試中固定教會與會友主鍵。</summary>
        public LiffActor Actor { get; } = new(Guid.NewGuid(), Guid.NewGuid(), []);
        /// <summary>固定事件時鐘，票證到期另依 Host 時鐘。</summary>
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        /// <summary>固定部署且以 F6 actor 隔離的測試票證。</summary>
        public DailyPrayerTickets Tickets { get; } = new(new EphemeralDataProtectionProvider(), Guid.NewGuid(), "1234");
        /// <summary>同一真實 Core 服務使用合成資料端。</summary>
        public PrayerService Prayer => new(new ChurchClock(this), this);
        /// <summary>各次委派只在本測試保留，供原作業對照。</summary>
        public List<PrayerSubmission> Prayers { get; } = [];
        /// <summary>模擬寫入前發生撤權。</summary>
        internal bool Denied { get; init; }
        /// <summary>第一次刻意製造寫入結果未知。</summary>
        public bool Unknown { get; set; }
        /// <summary>合成已授小組的單次目錄。</summary>
        public IReadOnlyList<DailyProxyMember> Members { get; set; } = [];
        /// <summary>最後核對的目標及正式操作人，用於證實未讀客戶端教會。</summary>
        public (LiffActor Actor, Guid Contact, DateTime Week)? LastProxy { get; private set; }

        /// <summary>寫入未知回報明確待對帳，再次用原操作返回原確定結果。</summary>
        public Task<bool> TrySubmitAsync(PrayerSubmission submission, DateTimeOffset replayFromUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Denied) throw new DailyPrayerDeniedException();
            var fresh = Prayers.All(entry => entry.OperationId != submission.OperationId);
            Prayers.Add(submission);
            if (Unknown)
                throw new DailyPrayerReconciliationRequiredException();
            return Task.FromResult(fresh);
        }

        /// <summary>只把本次合成權威資料交給端點，保留完整驗證的責任。</summary>
        public Task<IReadOnlyList<DailyProxyMember>?> ReadAsync(LiffActor actor, CancellationToken ct)
        {
            Assert.Equal(Actor, actor);
            return Task.FromResult<IReadOnlyList<DailyProxyMember>?>(Members);
        }

        /// <summary>同一組 actor／目標／週鍵才會記錄；錯目標不寫入。</summary>
        public Task<DailyProxyResult> SubmitAsync(LiffActor actor, Guid member, DateTime week, CancellationToken ct)
        {
            if (actor != Actor || Members.All(item => item.Id != member))
                return Task.FromResult(DailyProxyResult.Forbidden);
            LastProxy = (actor, member, week);
            return Task.FromResult(DailyProxyResult.RecordedOrExisting);
        }
    }
}
