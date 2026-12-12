/*
檔案整體說明
目的與定位：驗證 G2-1 出席簽到的已驗事件 handler，分開宮格選擇、完整關鍵字及拒絕。
主要功能與流程：合成事件不開 LINE 或網站，使用有限記憶體正式鍵儲存測試重送、會友範圍、VersePicker 與 Reply。
使用邊界與維護：JsonDocument 由案例擁有，WebhookEnvelope 僅保存一次事件快照，無使用者狀態或背景程序。
以二十筆合成投遞驗完整 await Reply 的本機延遲，並核對部分關鍵字零寫入。代禱測原事件鍵、超過限額及缺寫入器。第二輪保留現場量測。
*/
using System.Diagnostics;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>從產品的固定入口測當次事件，唯一正式寫入與 Reply 均為案例自有。</summary>
public sealed class CheckInHandlerTests
{
    /// <summary>部分關鍵字、前綴或額外空白均不產生寫入或回覆。</summary>
    [Theory]
    [InlineData("這週沒辦法主日出席")]
    [InlineData("主日出席 ")]
    [InlineData("小組")]
    public async Task Attend_PartialKeyword_NotRecorded(string text)
    {
        var fixture = new Fixture();
        var envelope = Text(text, "evt-partial");
        Assert.False(fixture.Handler.CanHandle(envelope));
        await fixture.Handler.HandleAsync(envelope, default);
        Assert.Empty(fixture.Replies);
        Assert.Equal(0, fixture.Reads);
    }

    /// <summary>宮格的既有 action=attend 只回選項。點擊小組與輸入完整關鍵字共用週鍵。</summary>
    [Fact]
    public async Task Attend_MenuPromptAndTextShareTheSameBusinessRecord()
    {
        var fixture = new Fixture();
        await fixture.Handler.HandleAsync(Postback("action=attend", "evt-menu"), default);
        await fixture.Handler.HandleAsync(Postback("action=attend-small-group", "evt-select"), default);
        await fixture.Handler.HandleAsync(Text("小組出席", "evt-text"), default);
        Assert.Equal(new[] { CheckInReply.Prompt, CheckInReply.Recorded, CheckInReply.AlreadyRecorded }, fixture.Replies);
        Assert.Single(await fixture.Store.ReadWeekAsync(fixture.Scope, new DateTime(2026, 12, 6), null, fixture.Group, default));
    }

    /// <summary>使用本機有界替身測二十次端到端 await，斷言 p95 不超過兩秒。T01 網路與 D365 延遲另驗。</summary>
    [Fact]
    public async Task Attend_ReplyWithin2s()
    {
        var fixture = new Fixture();
        var samples = new List<TimeSpan>();
        for (var index = 0; index < 20; index++)
        {
            var start = Stopwatch.GetTimestamp();
            await fixture.Handler.HandleAsync(Text("主日出席", $"evt-reply-{index}"), default);
            samples.Add(Stopwatch.GetElapsedTime(start));
        }

        Assert.Equal(20, fixture.Replies.Count);
        Assert.Equal(CheckInReply.Recorded, fixture.Replies[0]);
        Assert.All(fixture.Replies.Skip(1), response => Assert.Equal(CheckInReply.AlreadyRecorded, response));
        Assert.True(samples.Order().ElementAt(18) < TimeSpan.FromSeconds(2));
    }

    /// <summary>原簽章事件重送沿相同鍵恢復經文正式 ID，避免簽到結果改搭不同經文。</summary>
    [Fact]
    public async Task Attend_OriginalEventReplayReusesPickedVerse()
    {
        var fixture = new Fixture();
        var original = Text("主日出席", "evt-verse-replay");
        await fixture.Handler.HandleAsync(original, default);
        await fixture.Handler.HandleAsync(original, default);

        Assert.Equal(new[] { CheckInReply.Recorded, CheckInReply.AlreadyRecorded }, fixture.Replies);
        Assert.Equal(2, fixture.VerseOperationIds.Count);
        Assert.NotEqual(Guid.Empty, fixture.VerseOperationIds[0]);
        Assert.Equal(fixture.VerseOperationIds[0], fixture.VerseOperationIds[1]);
        Assert.NotNull(fixture.ReplyVerses[0]);
        Assert.Equal(fixture.ReplyVerses[0], fixture.ReplyVerses[1]);
        Assert.Equal(fixture.VerseCandidates[10], fixture.ReplyVerses[0]!.Id);
        Assert.Equal(2, fixture.VerseChannelIds.Count);
        Assert.All(fixture.VerseChannelIds, channelId => Assert.Equal("1234", channelId));
    }

    /// <summary>同一簽章事件在會員綁定改變後仍帶原 OperationId，來源必須拒絕跨 Contact 重播。</summary>
    [Fact]
    public async Task Attend_OriginalEventReplayAfterBindingChangeKeepsEventKeyAndRejectsScopeChange()
    {
        var fixture = new Fixture();
        var original = Text("主日出席", "evt-verse-binding-change");
        await fixture.Handler.HandleAsync(original, default);
        var originalOperation = Assert.Single(fixture.VerseOperationIds);
        fixture.ChangeContactBinding();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.HandleAsync(original, default).AsTask());

        Assert.Equal(originalOperation, fixture.VerseOperationIds[1]);
        Assert.Single(fixture.Replies);
    }

    /// <summary>資料端重驗發現已換綁時，原 Webhook 應結束且不發成功回覆。</summary>
    [Fact]
    public async Task Prayer_RevokedAtCommitDoesNotReply()
    {
        var fixture = new Fixture { Denied = true };
        await fixture.Handler.HandleAsync(Text("代禱：同行", "evt-denied"), default);
        Assert.Empty(fixture.Replies);
        Assert.Empty(fixture.Submissions);
    }

    /// <summary>代禱的重送必須帶同一訊息作業鍵。超長或空白不交交易，也不污染簽到資料。</summary>
    [Fact]
    public async Task Prayer_OriginalEventDeduplicatesAndLongTextUsesForm()
    {
        var fixture = new Fixture();
        var original = Text("代禱：同行與平安", "evt-prayer");
        Assert.True(fixture.Handler.CanHandle(original));
        await fixture.Handler.HandleAsync(original, default);
        await fixture.Handler.HandleAsync(original, default);
        await fixture.Handler.HandleAsync(Text("代禱：" + new string('願', 501), "evt-long-prayer"), default);
        await fixture.Handler.HandleAsync(Text("代禱：　", "evt-empty-prayer"), default);
        await fixture.Handler.HandleAsync(Text("想代禱：同行", "evt-unrelated"), default);

        Assert.Equal(new[] { CheckInReply.PrayerReceived, CheckInReply.PrayerReceived, CheckInReply.PrayerUseForm }, fixture.Replies);
        Assert.Equal(2, fixture.Submissions.Count);
        Assert.NotEqual(Guid.Empty, fixture.Submissions[0].OperationId);
        Assert.Equal(fixture.Submissions[0].OperationId, fixture.Submissions[1].OperationId);
        Assert.All(fixture.Submissions, item =>
        {
            Assert.Equal(fixture.Scope, item.Scope);
            Assert.Equal(fixture.Contact, item.ContactId);
            Assert.Equal("同行與平安", item.Body);
            Assert.Equal("1234", item.Origin.ChannelId);
            Assert.Equal("U" + new string('a', 32), item.Origin.LineUserId);
            Assert.Equal("evt-prayer", item.Origin.WebhookEventId);
        });
        Assert.Empty(await fixture.Store.ReadWeekAsync(fixture.Scope, new DateTime(2026, 12, 6), null, null, default));
    }

    /// <summary>原代禱事件重播時綁定改到另一 Contact 必須帶原 OperationId 並由交易 owner 拒絕。</summary>
    [Fact]
    public async Task Prayer_OriginalEventReplayAfterBindingChangeKeepsOriginalIdentityAndIsRejected()
    {
        var fixture = new Fixture();
        var original = Text("代禱：同行與平安", "evt-prayer-binding-change");
        await fixture.Handler.HandleAsync(original, default);
        var originalSubmission = Assert.Single(fixture.Submissions);
        fixture.ChangeContactBinding();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.HandleAsync(original, default).AsTask());

        Assert.Equal(2, fixture.Submissions.Count);
        Assert.Equal(originalSubmission.OperationId, fixture.Submissions[1].OperationId);
        Assert.NotEqual(originalSubmission.ContactId, fixture.Submissions[1].ContactId);
        Assert.Equal(originalSubmission.Origin, fixture.Submissions[1].Origin);
        Assert.Single(fixture.Replies);
    }

    /// <summary>未配置專用交易時完全不分派代禱，也不要求讀會友或提供成功回覆。</summary>
    [Fact]
    public async Task Prayer_NoWriterDoesNotReadOrReply()
    {
        var fixture = new Fixture(prayerEnabled: false);
        var envelope = Text("代禱：同行", "evt-no-prayer-store");
        Assert.False(fixture.Handler.CanHandle(envelope));
        await fixture.Handler.HandleAsync(envelope, default);
        Assert.Equal(0, fixture.Reads);
        Assert.Empty(fixture.Submissions);
        Assert.Empty(fixture.Replies);
    }

    /// <summary>建立合成文字事件，交事件邊界複製且歸還來源 JsonDocument。</summary>
    private static WebhookEnvelope Text(string text, string id) => Event(new
    {
        type = "message", webhookEventId = id, replyToken = "test-token",
        source = User(), message = new { type = "text", text }
    });

    /// <summary>建立已解析的宮格或 Quick Reply 動作。</summary>
    private static WebhookEnvelope Postback(string action, string id) => Event(new
    {
        type = "postback", webhookEventId = id, replyToken = "test-token", source = User(), postback = new { data = action }
    });

    /// <summary>每案固定合成 LINE 身分，不使用外部會員資料。</summary>
    private static object User() => new { type = "user", userId = "U" + new string('a', 32) };

    /// <summary>建立一次不可變 envelope；來源文件在返回前釋放。</summary>
    private static WebhookEnvelope Event(object body)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(body));
        return new WebhookEnvelope("1234", document.RootElement);
    }

    /// <summary>同案唯一時間、權威、教會與儲存；全部回覆已 await，沒有背景或外部連線。</summary>
    private sealed class Fixture : ICheckInEventAuthority, ICheckInReplySender, ICheckInVerseReplySource,
        IClock, IPrayerSubmissionWriter
    {
        /// <summary>虛擬正式教會範圍。</summary>
        public AttendanceScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        /// <summary>測試班別只包含同教會小組。</summary>
        public Guid Group { get; } = Guid.NewGuid();
        /// <summary>當前會友正式主鍵。</summary>
        public Guid Contact { get; private set; } = Guid.NewGuid();
        /// <summary>不依機器時區的固定時間。</summary>
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        /// <summary>記錄本次假實作的有限狀態。</summary>
        public InMemoryAttendanceStore Store { get; } = new(32);
        /// <summary>供測試確認實際送出的 Reply。</summary>
        public List<CheckInReply> Replies { get; } = [];
        /// <summary>被原事件鍵保存的候選 ID；前十節視為本人近期歷史。</summary>
        public Guid[] VerseCandidates { get; } = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        /// <summary>記錄選經文原鍵，用於檢查原事件重送穩定性。</summary>
        public List<Guid> VerseOperationIds { get; } = [];
        /// <summary>檢查持久收據核對原 Channel，不能只依賴不可逆 operation key 推測。</summary>
        public List<string> VerseChannelIds { get; } = [];
        /// <summary>保留每次 Reply 收到的純值，不保存經文歷史以外的請求資料。</summary>
        public List<CheckInVerseReply?> ReplyVerses { get; } = [];
        private readonly Dictionary<Guid, (Guid ContactId, CheckInVerseReply Reply)> verseReceipts = [];
        /// <summary>可驗證未命中原事件時零權威讀取。</summary>
        public int Reads { get; private set; }
        /// <summary>入口使用同一份 Core 寫入及權威接點。</summary>
        public CheckInHandler Handler { get; }

        /// <summary>建立合成 handler，所有依賴屬本案例。</summary>
        public Fixture(bool prayerEnabled = true)
        {
            var clock = new ChurchClock(this);
            Handler = new CheckInHandler(this, new CheckInService(clock, Store), this,
                prayerEnabled ? new PrayerService(clock, this) : null, this);
        }

        /// <summary>保留各次合成的委派以便比對重送的固定鍵，資料只在本案例存活。</summary>
        public List<PrayerSubmission> Submissions { get; } = [];
        private readonly List<PrayerSubmission> persistedSubmissions = [];

        /// <summary>模擬原 webhook 重送前，現在的 LINE 主體已綁到另一筆正式 Contact。</summary>
        public void ChangeContactBinding() => Contact = Guid.NewGuid();

        /// <summary>模擬事件解析後原教會綁定遭撤回。</summary>
        internal bool Denied { get; init; }

        /// <summary>已見過相同原操作即回假，並確認滑動時間窗由伺服器時鐘傳入。</summary>
        public Task<bool> TrySubmitAsync(PrayerSubmission submission, DateTimeOffset replayFromUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(UtcNow.AddMinutes(-10), replayFromUtc);
            if (Denied) throw new DailyPrayerDeniedException();
            Submissions.Add(submission);
            var original = persistedSubmissions.SingleOrDefault(item => item.OperationId == submission.OperationId);
            if (original is not null)
            {
                if (original.Scope != submission.Scope || original.ContactId != submission.ContactId ||
                    original.Body != submission.Body || original.Origin != submission.Origin)
                    throw new InvalidOperationException("Prayer origin or scope changed for the original operation.");
                return Task.FromResult(false);
            }

            if (persistedSubmissions.Any(item => item.Scope == submission.Scope && item.ContactId == submission.ContactId &&
                item.Body == submission.Body && item.SubmittedAtUtc >= replayFromUtc))
                return Task.FromResult(false);

            persistedSubmissions.Add(submission);
            return Task.FromResult(true);
        }

        /// <summary>以固定已確認的正式教會與同 Channel 會友回應當次授權要求。</summary>
        public ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal("1234", envelope.ChannelId);
            Assert.Equal("U" + new string('a', 32), subject);
            Reads++;
            return ValueTask.FromResult<CheckInMember?>(new CheckInMember(Scope, Contact, Group));
        }

        /// <summary>只保存回覆類型，不保存原事件或一次性 token。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
            CheckInVerseReply? verse, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Scope, member.Scope);
            Assert.NotNull(envelope.ReplyToken);
            Replies.Add(reply);
            ReplyVerses.Add(verse);
            return ValueTask.CompletedTask;
        }

        /// <summary>使用產品 VersePicker 排除十節合成歷史，並以原 operation 保存可重播回執。</summary>
        public Task<CheckInVerseReply?> GetOrCreateAsync(AttendanceScope scope, string channelId, Guid contactId, Guid operationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(Scope, scope);
            VerseChannelIds.Add(channelId);
            VerseOperationIds.Add(operationId);
            if (contactId != Contact)
                throw new InvalidOperationException("Synthetic current binding mismatch.");
            if (verseReceipts.TryGetValue(operationId, out var saved))
            {
                if (saved.ContactId != contactId)
                    throw new InvalidOperationException("Synthetic receipt Contact mismatch.");
                return Task.FromResult<CheckInVerseReply?>(saved.Reply);
            }

            var recent = VerseCandidates.Take(10).ToArray();
            var id = VersePicker.Pick(VerseCandidates, recent, selection: 0);
            if (id is null)
                return Task.FromResult<CheckInVerseReply?>(null);
            var receipt = new CheckInVerseReply(id.Value, "約翰福音 1:1", "太初有道，道與神同在，道就是神。 ");
            verseReceipts.Add(operationId, (contactId, receipt));
            return Task.FromResult<CheckInVerseReply?>(receipt);
        }
    }
}
