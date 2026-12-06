/*
檔案整體說明
目的與定位：保護 G2-3 關懷 LINE 候選與 LIFF API 的本機邊界。
主要功能與流程：合成權威配發和正式任務，注入本人、換人、跨組織、跨教會、錯組、終態及不明狀態。
斷言僅當前同組受指派的帶領者取得固定無個資卡片，且已驗 F6 actor 的目錄保持唯一正式 ID 與精確版次。
使用真實的短期資料保護配合單案金鑰環，注入缺票、重複標頭、不同教會、Contact、Channel、組織、用途
及過期，斷言回 428 時業務讀寫計數不增加且 body 尚未讀取。有效票也必須重驗現行授權。
使用邊界與維護：每案擁有合成資料、記憶體金鑰環、stream 及 HttpContext，全部等待完成後由 using 清理 stream。
離線直接執行 endpoints 與 builder，測試不啟動 LINE、F5、D365 或外部 OAuth，無跨測試狀態或背景工作。
*/
using System.Text;
using System.Text.Json;
using Line.Messaging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>檢查關懷的通知候選與操作回應不會由前端參數擴權或洩漏其他會友。</summary>
public sealed class CareWebTests
{
    /// <summary>逐一破壞現任指派、角色及權威範圍，任何不符均不提供可供 F5 發送的卡片。</summary>
    [Theory]
    [InlineData("self")]
    [InlineData("changed-owner")]
    [InlineData("role")]
    [InlineData("group")]
    [InlineData("church")]
    [InlineData("organization")]
    [InlineData("closed")]
    [InlineData("stale-stage")]
    [InlineData("unknown")]
    public async Task Care_NeverPushesAbsenceToMember(string fault)
    {
        var fixture = new Fixture();
        var assignment = fixture.Assignment!.Value;
        var intent = fixture.Intent;
        switch (fault)
        {
            case "self":
                var member = assignment.Recipient with { ContactId = assignment.Task.Key.ContactId };
                intent = intent with { Recipient = member };
                assignment = assignment with { Recipient = member, Task = assignment.Task with { AssigneeContactId = member.ContactId } };
                break;
            case "changed-owner":
                var other = assignment.Recipient with { ContactId = Guid.NewGuid() };
                assignment = assignment with { Recipient = other, Task = assignment.Task with { AssigneeContactId = other.ContactId } };
                break;
            case "role":
                assignment = assignment with { Recipient = assignment.Recipient with { Role = CareWorkerRole.AreaLeader } };
                break;
            case "group":
                assignment = assignment with { Task = assignment.Task with { GroupId = Guid.NewGuid() } };
                break;
            case "church":
                assignment = assignment with { Recipient = assignment.Recipient with
                    { Scope = assignment.Recipient.Scope with { ChurchId = Guid.NewGuid() } } };
                break;
            case "organization":
                assignment = assignment with { Recipient = assignment.Recipient with
                    { Scope = assignment.Recipient.Scope with { OrganizationId = Guid.NewGuid() } } };
                break;
            case "closed":
                assignment = assignment with { Task = assignment.Task with { Status = CareTaskStatus.AutoClosed } };
                break;
            case "stale-stage":
                assignment = assignment with { Task = assignment.Task with
                    { Level = CareEscalationLevel.Area, Status = CareTaskStatus.Escalated } };
                break;
        }

        fixture.Assignment = fault == "unknown" ? null : assignment;
        Assert.Null(await CareFlexBuilder.BuildAsync(intent, fixture, default));
    }

    /// <summary>目前仍受權的指派人只收到固定文字及無識別的 /care 路徑，沒有把理由、姓名或任務 ID 帶入卡片。</summary>
    [Fact]
    public async Task Care_NoticeContainsOnlyFixedPromptAndCarePage()
    {
        var fixture = new Fixture();
        var notice = Assert.IsType<CareFlexNotice>(
            await CareFlexBuilder.BuildAsync(fixture.Intent, fixture, default));
        Assert.Equal(fixture.Intent.Id, notice.EventId);
        Assert.Equal(fixture.Actor.ContactId, notice.RecipientContactId);
        Assert.Equal(fixture.Task.Key.Scope, notice.Scope);
        Assert.Equal("您有待處理的關懷任務", notice.Message.AltText);
        var bubble = Assert.IsType<BubbleContainer>(notice.Message.Contents);
        var text = Assert.IsType<TextComponent>(Assert.Single(bubble.Body.Contents));
        Assert.Equal("您有待處理的關懷任務", text.Text);
        var button = Assert.IsType<ButtonComponent>(Assert.Single(bubble.Footer.Contents));
        var link = Assert.IsType<UriTemplateAction>(button.Action);
        Assert.Equal("https://liff.line.me/12345-acmeZ/care", link.Uri);
    }

    /// <summary>可被解讀為 URI 組成元件的偽造 LIFF 值全部拒絕，不形成跨站或攜帶其他用途的連結。</summary>
    [Theory]
    [InlineData("../care")]
    [InlineData("valid?unexpected=1")]
    [InlineData("valid%2Fbad")]
    [InlineData("valid#target")]
    public async Task Care_NoticeRejectsUntrustedLiffDestinations(string invalid)
    {
        var fixture = new Fixture();
        fixture.Assignment = fixture.Assignment!.Value with { LiffId = invalid };
        Assert.Null(await CareFlexBuilder.BuildAsync(fixture.Intent, fixture, default));
    }

    /// <summary>列出正式 ID、必要狀態與期限，並以精確字串保留大於 JavaScript 安全整數的版次。</summary>
    [Fact]
    public async Task Care_ListReturnsDetachedStableIdsAndPreciseVersions()
    {
        var fixture = new Fixture();
        var key = fixture.Task.Key with { ContactId = Guid.NewGuid() };
        var other = fixture.Task with { Id = key.GetTaskId(), Key = key };
        var rows = new[] { fixture.Task, other };
        fixture.Tasks = rows;
        var context = Context(fixture.Actor);
        var result = await CareEndpoints.OpenAsync(context, fixture, fixture.Tickets);
        Assert.Equal(200, Status(result));
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        rows[1] = default;
        var json = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value,
            JsonSerializerOptions.Web);
        var issued = json.GetProperty("pageTicket").GetString();
        Assert.False(string.IsNullOrEmpty(issued));
        Assert.True(fixture.Tickets.Matches(fixture.Actor, issued));
        var items = json.GetProperty("tasks").EnumerateArray().ToArray();
        Assert.Equal(new[] { fixture.Task.Id, other.Id }, items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.All(items, item =>
        {
            Assert.Equal("9007199254740993", item.GetProperty("version").GetString());
            Assert.False(item.TryGetProperty("contactId", out _));
            Assert.False(item.TryGetProperty("reason", out _));
        });
    }

    /// <summary>錯教會、非本次指派、重複主鍵及超過上限均拒絕整份來源，不先回部分列。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("assignee")]
    [InlineData("church")]
    [InlineData("organization")]
    [InlineData("too-many")]
    public async Task Care_ListRejectsConflictedOrForeignSnapshot(string fault)
    {
        var fixture = new Fixture();
        var row = fixture.Task;
        if (fault is "church" or "organization")
        {
            var scope = fault == "church" ? row.Key.Scope with { ChurchId = Guid.NewGuid() }
                : row.Key.Scope with { OrganizationId = Guid.NewGuid() };
            var key = row.Key with { Scope = scope };
            row = row with { Key = key, Id = key.GetTaskId() };
        }
        fixture.Tasks = fault switch
        {
            "duplicate" => [row, row],
            "assignee" => [row with { AssigneeContactId = Guid.NewGuid() }],
            "too-many" => Enumerable.Repeat(row, 201).ToArray(),
            _ => [row]
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CareEndpoints.OpenAsync(Context(fixture.Actor), fixture, fixture.Tickets));
    }

    /// <summary>同版同決定重送且第一次未知時沿用原鍵；不同決定分開，衝突與異教會不被當成功。</summary>
    [Fact]
    public async Task Care_ResultRequiresSameActorAndReusesValidatedDecision()
    {
        var fixture = new Fixture { DecisionResult = CareOperationResult.Unknown };
        const string json = """{"version":"9007199254740993","code":100000001,"close":false}""";
        var ticket = fixture.Tickets.Issue(fixture.Actor);
        using var initial = Body(json);
        Assert.Equal(503, Status(await CareEndpoints.SubmitAsync(
            Context(fixture.Actor, initial, ticket), fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        fixture.DecisionResult = CareOperationResult.RecordedOrExisting;
        using var replay = Body(json);
        Assert.Equal(200, Status(await CareEndpoints.SubmitAsync(
            Context(fixture.Actor, replay, ticket), fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        Assert.Equal(fixture.Decisions[0].OperationId, fixture.Decisions[1].OperationId);

        fixture.DecisionResult = CareOperationResult.VersionConflict;
        using var otherDecision = Body(json.Replace("false", "true", StringComparison.Ordinal));
        Assert.Equal(409, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, otherDecision, ticket),
            fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        Assert.NotEqual(fixture.Decisions[0].OperationId, fixture.Decisions[2].OperationId);
        using var foreign = Body(json);
        Assert.Equal(428, Status(await CareEndpoints.SubmitAsync(
            Context(new LiffActor(fixture.Actor.ContactId, Guid.NewGuid(), []), foreign, ticket),
            fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        Assert.Equal(3, fixture.WriteCalls);
        Assert.Equal(3, fixture.Decisions.Count);
    }

    /// <summary>結果端點只接受精確版次字串、白名單數字結果碼及結案布林值，其他欄位不交給資料擁有者。</summary>
    [Theory]
    [InlineData("""{"version":"1","code":100000001,"close":false,"diagnosis":"secret"}""")]
    [InlineData("""{"version":"1","code":100000001,"close":false,"tenantId":"test"}""")]
    [InlineData("""{"version":"1","code":99,"close":false}""")]
    [InlineData("""{"version":"1","code":"100000001","close":false}""")]
    [InlineData("""{"version":"1","code":100000001,"code":100000001,"close":false}""")]
    [InlineData("""{"version":1,"code":100000001,"close":false}""")]
    [InlineData("""{"version":"01","code":100000001,"close":false}""")]
    [InlineData("""{"version":"1\u0000","code":100000001,"close":false}""")]
    [InlineData("""{"version":"9223372036854775808","code":100000001,"close":false}""")]
    [InlineData("""{"version":"1","code":100000001}""")]
    public async Task Care_ResultCodeOnly_NoFreeTextDiagnosis(string input)
    {
        var fixture = new Fixture();
        using var body = Body(input);
        Assert.Equal(400, Status(await CareEndpoints.SubmitAsync(
            Context(fixture.Actor, body, fixture.Tickets.Issue(fixture.Actor)), fixture.Task.Id.ToString("D"),
            fixture, fixture.Tickets)));
        Assert.Empty(fixture.Decisions);
    }

    /// <summary>無通過 F6 的 actor、正式擁有者未接線與超長 chunked 輸入都不執行寫入。</summary>
    [Fact]
    public async Task Care_ActorAndBoundedInputAreRequired()
    {
        var fixture = new Fixture();
        Assert.Equal(403, Status(await CareEndpoints.OpenAsync(Context(), fixture, fixture.Tickets)));
        Assert.Equal(503, Status(await CareEndpoints.OpenAsync(Context(fixture.Actor), null, fixture.Tickets)));
        using var oversized = Body(new string('x', 1024));
        var context = Context(fixture.Actor, oversized, fixture.Tickets.Issue(fixture.Actor));
        context.Request.ContentLength = null;
        Assert.Equal(413, Status(await CareEndpoints.SubmitAsync(
            context, fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        Assert.Empty(fixture.Decisions);
    }

    /// <summary>以真實保護的原頁票注入範圍異動或失效，四項斷言證明 428 發生在業務查寫與 body 讀取之前。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("church")]
    [InlineData("contact")]
    [InlineData("organization")]
    [InlineData("channel")]
    [InlineData("purpose")]
    [InlineData("expired")]
    [InlineData("malformed")]
    public async Task Care_InvalidPageTicketRejectsBeforeReadingOrWriting(string scenario)
    {
        var fixture = new Fixture();
        var original = fixture.Actor;
        var ticket = scenario switch
        {
            "missing" => null,
            "organization" => new CarePageTickets(fixture.Protection, Guid.NewGuid(), Fixture.Channel).Issue(original),
            "channel" => new CarePageTickets(fixture.Protection, fixture.OrganizationId, "other-channel").Issue(original),
            "purpose" => new DailyPrayerTickets(fixture.Protection, fixture.OrganizationId, Fixture.Channel)
                .IssueContext(original),
            "expired" => new CarePageTickets(fixture.Protection, fixture.OrganizationId, Fixture.Channel,
                new ExpiredPageClock()).Issue(original),
            "malformed" => "not a valid base64url ticket",
            _ => fixture.Tickets.Issue(original)
        };
        var current = scenario switch
        {
            "church" => new LiffActor(original.ContactId, Guid.NewGuid(), []),
            "contact" => new LiffActor(Guid.NewGuid(), original.TenantId, []),
            _ => original
        };
        using var stream = Body("""{"version":"9007199254740993","code":100000001,"close":false}""");
        var read = Context(current, pageTicket: ticket);
        var submit = Context(current, stream, ticket);
        if (scenario == "duplicate")
        {
            read.Request.Headers.Append(CarePageTickets.HeaderName, ticket!);
            submit.Request.Headers.Append(CarePageTickets.HeaderName, ticket!);
        }

        var readResult = await CareEndpoints.ReadAsync(read, fixture, fixture.Tickets);
        var submitResult = await CareEndpoints.SubmitAsync(submit, fixture.Task.Id.ToString("D"), fixture, fixture.Tickets);
        Assert.Equal(428, Status(readResult));
        Assert.Equal(428, Status(submitResult));
        Assert.Equal("no-store", read.Response.Headers.CacheControl);
        Assert.Equal("no-store", submit.Response.Headers.CacheControl);
        Assert.Equal(0, stream.Position);
        Assert.Equal(0, fixture.ReadCalls);
        Assert.Equal(0, fixture.WriteCalls);
    }

    /// <summary>讀取成功才核發頁票，後續不續期。現行 F8 讀取或寫入遭撤銷後，即使原票仍有效也回 403。</summary>
    [Fact]
    public async Task Care_OpeningIssuesTicketOnceAndValidTicketStillRequiresCurrentAssignment()
    {
        var fixture = new Fixture();
        var opening = await CareEndpoints.OpenAsync(Context(fixture.Actor), fixture, fixture.Tickets);
        var original = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(opening).Value,
            JsonSerializerOptions.Web).GetProperty("pageTicket").GetString();
        var refresh = await CareEndpoints.ReadAsync(Context(fixture.Actor, pageTicket: original), fixture, fixture.Tickets);
        Assert.Equal(200, Status(refresh));
        var refreshed = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(refresh).Value,
            JsonSerializerOptions.Web);
        Assert.False(refreshed.TryGetProperty("pageTicket", out _));

        fixture.Tasks = null;
        fixture.DecisionResult = CareOperationResult.Forbidden;
        var deniedOpening = await CareEndpoints.OpenAsync(Context(fixture.Actor), fixture, fixture.Tickets);
        Assert.Equal(403, Status(deniedOpening));
        Assert.IsNotAssignableFrom<IValueHttpResult>(deniedOpening);
        Assert.Equal(403, Status(await CareEndpoints.ReadAsync(
            Context(fixture.Actor, pageTicket: original), fixture, fixture.Tickets)));
        using var stream = Body("""{"version":"9007199254740993","code":100000001,"close":false}""");
        Assert.Equal(403, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, stream, original),
            fixture.Task.Id.ToString("D"), fixture, fixture.Tickets)));
        Assert.Equal(4, fixture.ReadCalls);
        Assert.Equal(1, fixture.WriteCalls);
    }

    private static MemoryStream Body(string json) => new(Encoding.UTF8.GetBytes(json));

    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private static DefaultHttpContext Context(LiffActor? actor = null, Stream? body = null, string? pageTicket = null)
    {
        var context = new DefaultHttpContext();
        if (actor is not null) context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        if (pageTicket is not null) context.Request.Headers[CarePageTickets.HeaderName] = pageTicket;
        if (body is not null)
        {
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = body;
        }
        return context;
    }

    /// <summary>以固定的過去時間核發已過期的真實 Data Protection 憑據，驗證端仍使用真實 UTC。</summary>
    private sealed class ExpiredPageClock : TimeProvider
    {
        /// <summary>回傳固定的 Unix 起點以測試期限檢查，無捨入、等待或外部時鐘相依。</summary>
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    /// <summary>單案持有的合成權威負責固定組織與 F6 actor，不觸真實來源。有限提交留作本案斷言。</summary>
    private sealed class Fixture : ICareNotificationAuthority, ICareOperations
    {
        /// <summary>合成原 Channel，頁票的其他用途重放案例沿用相同原組織與 actor。</summary>
        internal const string Channel = "synthetic-channel";

        /// <summary>建構本案唯一的保護金鑰環、權威任務及送達意圖，避免跨測試共享資料。</summary>
        public Fixture()
        {
            Tickets = new CarePageTickets(Protection, OrganizationId, Channel);
            var member = Guid.NewGuid();
            var group = Guid.NewGuid();
            var scope = new AttendanceScope(OrganizationId, Actor.TenantId);
            var worker = new CareWorker(scope, group, Actor.ContactId, CareWorkerRole.GroupLeader);
            var key = new CareTaskKey(scope, member, CareTaskReason.FrequencyDecline, new DateTime(2026, 12, 6));
            var opened = new DateTimeOffset(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
            Task = new CareTaskSnapshot(key.GetTaskId(), key, group, worker.ContactId, CareTaskStatus.Pending,
                CareEscalationLevel.Group, opened, opened.AddDays(7), 9_007_199_254_740_993L);
            Intent = new CareDeliveryIntent(Guid.NewGuid(), Task.Id, CareEscalationLevel.Group, worker);
            Assignment = new CareNotificationAssignment(Task, worker, "12345-acmeZ");
            Tasks = [Task];
        }

        /// <summary>本案例獨享的可估算測試金鑰環，不寫入主機金鑰目錄。</summary>
        public IDataProtectionProvider Protection { get; } = new EphemeralDataProtectionProvider();

        /// <summary>來源清冊和原頁重讀應共用的固定部署頁票服務。</summary>
        public CarePageTickets Tickets { get; }

        /// <summary>待驗的權威查閱次數，包含被合成 F8 拒絕的呼叫。</summary>
        public int ReadCalls { get; private set; }

        /// <summary>待驗的權威結果提交次數，用於確認失配時從未到達擁有者。</summary>
        public int WriteCalls { get; private set; }

        /// <summary>本次模擬的部署組織，不從表單或路由取得。</summary>
        public Guid OrganizationId { get; } = Guid.NewGuid();
        public LiffActor Actor { get; } = new(Guid.NewGuid(), Guid.NewGuid(), []);
        public CareTaskSnapshot Task { get; }
        public CareDeliveryIntent Intent { get; }
        public CareNotificationAssignment? Assignment { get; set; }
        public IReadOnlyList<CareTaskSnapshot>? Tasks { get; set; }
        public List<CareOperationDecision> Decisions { get; } = [];
        public CareOperationResult DecisionResult { get; set; }

        public ValueTask<CareNotificationAssignment?> ReadCurrentAsync(CareDeliveryIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Assignment);
        }

        public Task<IReadOnlyList<CareTaskSnapshot>?> ReadAssignedAsync(LiffActor actor, int maximumItems, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalls++;
            Assert.Equal(200, maximumItems);
            return System.Threading.Tasks.Task.FromResult(actor == Actor ? Tasks : null);
        }

        /// <summary>收到通過端點驗證的決定後，依合成權威回傳已配置的結果。</summary>
        public Task<CareOperationResult> RecordResultAsync(LiffActor actor, CareOperationDecision decision, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            WriteCalls++;
            if (actor != Actor || decision.TaskId != Task.Id)
                return System.Threading.Tasks.Task.FromResult(CareOperationResult.Forbidden);
            Assert.True(Decisions.Count < 10);
            Decisions.Add(decision);
            return System.Threading.Tasks.Task.FromResult(DecisionResult);
        }
    }
}
