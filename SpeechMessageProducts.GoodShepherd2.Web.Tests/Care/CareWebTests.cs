/*
檔案整體說明
目的與定位：保護 G2-3 關懷 LINE 候選與 LIFF API 的本機邊界。
主要功能與流程：合成權威配發和正式任務，注入本人、換人、跨組織、跨教會、錯組、終態及不明狀態。
斷言僅當前同組受指派的帶領者取得固定無個資卡片，且已驗 F6 actor 的目錄保持唯一正式 ID 與精確版次。
使用邊界與維護：每案各自擁有合成資料、記憶體 stream 及 HttpContext，全部等待完成後由 using 清理 stream。
離線直接執行 endpoints 與 builder，測試不啟動 LINE、F5、D365 或外部 OAuth，無跨測試狀態或背景工作。
*/
using System.Text;
using System.Text.Json;
using Line.Messaging;
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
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
        var result = await CareEndpoints.ReadAsync(context, fixture);
        Assert.Equal(200, Status(result));
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        rows[1] = default;
        var json = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value,
            JsonSerializerOptions.Web);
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
            () => CareEndpoints.ReadAsync(Context(fixture.Actor), fixture));
    }

    /// <summary>同版同決定重送且第一次未知時沿用原鍵；不同決定分開，衝突與異教會不被當成功。</summary>
    [Fact]
    public async Task Care_ResultRequiresSameActorAndReusesValidatedDecision()
    {
        var fixture = new Fixture { DecisionResult = CareOperationResult.Unknown };
        const string json = """{"version":"9007199254740993","code":100000001,"close":false}""";
        using var initial = Body(json);
        Assert.Equal(503, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, initial), fixture.Task.Id.ToString("D"), fixture)));
        fixture.DecisionResult = CareOperationResult.RecordedOrExisting;
        using var replay = Body(json);
        Assert.Equal(200, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, replay), fixture.Task.Id.ToString("D"), fixture)));
        Assert.Equal(fixture.Decisions[0].OperationId, fixture.Decisions[1].OperationId);

        fixture.DecisionResult = CareOperationResult.VersionConflict;
        using var otherDecision = Body(json.Replace("false", "true", StringComparison.Ordinal));
        Assert.Equal(409, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, otherDecision),
            fixture.Task.Id.ToString("D"), fixture)));
        Assert.NotEqual(fixture.Decisions[0].OperationId, fixture.Decisions[2].OperationId);
        using var foreign = Body(json);
        Assert.Equal(403, Status(await CareEndpoints.SubmitAsync(
            Context(new LiffActor(fixture.Actor.ContactId, Guid.NewGuid(), []), foreign), fixture.Task.Id.ToString("D"), fixture)));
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
        Assert.Equal(400, Status(await CareEndpoints.SubmitAsync(Context(fixture.Actor, body), fixture.Task.Id.ToString("D"), fixture)));
        Assert.Empty(fixture.Decisions);
    }

    /// <summary>無通過 F6 的 actor、正式擁有者未接線與超長 chunked 輸入都不執行寫入。</summary>
    [Fact]
    public async Task Care_ActorAndBoundedInputAreRequired()
    {
        var fixture = new Fixture();
        Assert.Equal(403, Status(await CareEndpoints.ReadAsync(Context(), fixture)));
        Assert.Equal(503, Status(await CareEndpoints.ReadAsync(Context(fixture.Actor), null)));
        using var oversized = Body(new string('x', 1024));
        var context = Context(fixture.Actor, oversized);
        context.Request.ContentLength = null;
        Assert.Equal(413, Status(await CareEndpoints.SubmitAsync(context, fixture.Task.Id.ToString("D"), fixture)));
        Assert.Empty(fixture.Decisions);
    }

    private static MemoryStream Body(string json) => new(Encoding.UTF8.GetBytes(json));

    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private static DefaultHttpContext Context(LiffActor? actor = null, Stream? body = null)
    {
        var context = new DefaultHttpContext();
        if (actor is not null) context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        if (body is not null)
        {
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = body;
        }
        return context;
    }

    /// <summary>單案持有的合成權威負責固定組織與 F6 actor，不觸真實來源。有限提交留作本案斷言。</summary>
    private sealed class Fixture : ICareNotificationAuthority, ICareOperations
    {
        public Fixture()
        {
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
            Assert.Equal(200, maximumItems);
            return System.Threading.Tasks.Task.FromResult(actor == Actor ? Tasks : null);
        }

        public Task<CareOperationResult> RecordResultAsync(LiffActor actor, CareOperationDecision decision, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (actor != Actor || decision.TaskId != Task.Id)
                return System.Threading.Tasks.Task.FromResult(CareOperationResult.Forbidden);
            Assert.True(Decisions.Count < 10);
            Decisions.Add(decision);
            return System.Threading.Tasks.Task.FromResult(DecisionResult);
        }
    }
}
