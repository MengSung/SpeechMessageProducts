/*
檔案整體說明
目的與定位：G5-1 二十教會離線回合的 G1-3 啟用生命週期、G2-1 簽到與出席讀回。
主要功能與流程：沿真 TenantLifecycleService、CheckInHandler、CheckInService 和出席查詢契約，
以同一批 g050–g069、固定週與名額運行。資料與身分替身只供這個測試。兩個閘門讓每間
教會都在啟用與簽到授權邊界進場後才繼續。交叉名額、其他 Channel、異教會會友與週鍵均需拒絕。
使用邊界與維護：回合擁有固定大小的索引、暫存回覆及出席清冊。呼叫端等待全部工作，再釋放兩個
閘門與儲存參照。不啟動背景工作、不保留請求、Reply token 或真實身分，不連任何實機服務。
*/
using System.Collections.Concurrent;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;

/// <summary>同一離線回合的產品服務、最小資料邊界及可核對收據。</summary>
internal sealed class StressBusinessRound : ITenantLifecycleStore, ICheckInEventAuthority, ICheckInReplySender, IClock, IDisposable
{
    /// <summary>固定台北週日鍵，與已安排的模擬出席時刻一致。</summary>
    internal static readonly DateTime Week = new(2026, 12, 6);
    private static readonly Guid SourceEvent = new("a42ee249-bcf0-4004-9c5f-803f63561001");
    private readonly Guid organization;
    private readonly Dictionary<Guid, StressChurch> byChurch;
    private readonly Dictionary<string, StressChurch> bySubject;
    private readonly Dictionary<Guid, Guid> groups;
    private readonly RoundWave activation;
    private readonly RoundWave checkIn;
    private readonly TenantLifecycleService lifecycle;
    private readonly ConcurrentDictionary<(Guid Church, Guid Event), TenantLifecycleChange> saved = new();
    private readonly ConcurrentDictionary<(Guid Church, string Event), CheckInReply> replies = new();
    private IAttendanceQuery? attendance;
    private CheckInHandler? handler;

    /// <summary>重用 F6 與 F5 的同一批具名教會，每教會只在此次測試取得一個名額和一個正式小組純值。</summary>
    internal StressBusinessRound(Guid organization, IReadOnlyList<StressChurch> churches)
    {
        this.organization = organization;
        byChurch = churches.ToDictionary(item => item.ChurchId);
        bySubject = churches.ToDictionary(item => item.LineId, StringComparer.Ordinal);
        groups = churches.ToDictionary(item => item.ChurchId, _ => Guid.NewGuid());
        activation = new RoundWave(churches.Count);
        checkIn = new RoundWave(churches.Count);
        lifecycle = new TenantLifecycleService(this);
        var store = new InMemoryAttendanceStore(churches.Count * 3);
        attendance = store;
        handler = new CheckInHandler(this, new CheckInService(new ChurchClock(this), store), this);
    }

    /// <summary>同一組固定 UTC 時刻供產品台北時鐘計算週首，不依賴執行機器時區。</summary>
    public DateTimeOffset UtcNow { get; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);

    /// <summary>已套用的合成啟用事件數，每個教會必須有自己的唯一狀態。</summary>
    internal int ActivatedCount => saved.Count;

    /// <summary>本案收到的具名回覆數，沒有保存任何 Reply token 或原始事件。</summary>
    internal int ReplyCount => replies.Count;

    /// <summary>計算實際到達啟用與簽到邊界的最大同行數，每個閘門先收齊再放行。</summary>
    internal (int Activation, int CheckIn) Reached => (activation.Entered, checkIn.Entered);

    /// <summary>所有 handler 完成後驗證資料端、handler 與教會索引都由回合釋放。</summary>
    internal bool AttendanceReleased => attendance is null && handler is null &&
        byChurch.Count == 0 && bySubject.Count == 0 && groups.Count == 0;

    /// <summary>一間教會執行自己的啟用、三類簽到及出席查詢，同時從各讀取邊界試探鄰教會。</summary>
    internal async Task RunAsync(StressChurch church, StressChurch neighbor, CancellationToken ct)
    {
        var change = new TenantLifecycleChange(church.ChurchId, SourceEvent, TenantLifecycleStatus.PendingActivation,
            TenantLifecycleStatus.Active, church.SlotId);
        Assert.Equal(TenantLifecycleResult.Conflict,
            await lifecycle.TransitionAsync(change with { ExpectedSlotId = neighbor.SlotId }, ct));
        Assert.Equal(TenantLifecycleResult.Applied, await lifecycle.TransitionAsync(change, ct));
        Assert.Equal(TenantLifecycleResult.AlreadyApplied, await lifecycle.TransitionAsync(change, ct));

        await SendPostbackAsync(church, "group", "action=attend-small-group", StressFixture.ChannelKey, ct);
        await SendTextAsync(church, "group-replay", "小組出席", ct);
        await SendTextAsync(church, "sunday", "主日出席", ct);
        await SendPostbackAsync(church, "prayer", "action=attend-prayer", StressFixture.ChannelKey, ct);
        await SendPostbackAsync(church, "foreign-channel", "action=attend-small-group", "1000000003", ct);
        Assert.Equal(CheckInReply.Recorded, replies[(church.ChurchId, EventId(church, "group"))]);
        Assert.Equal(CheckInReply.AlreadyRecorded, replies[(church.ChurchId, EventId(church, "group-replay"))]);
        Assert.Equal(CheckInReply.Recorded, replies[(church.ChurchId, EventId(church, "sunday"))]);
        Assert.Equal(CheckInReply.Recorded, replies[(church.ChurchId, EventId(church, "prayer"))]);
        Assert.False(replies.ContainsKey((church.ChurchId, EventId(church, "foreign-channel"))));

        var scope = new AttendanceScope(organization, church.ChurchId);
        var query = attendance ?? throw new ObjectDisposedException(nameof(StressBusinessRound));
        var rows = await query.ReadWeekAsync(scope, Week, null, null, ct);
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(row => row.Id).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.Equal(scope, row.Scope);
            Assert.Equal(church.ContactId, row.ContactId);
            Assert.Equal(Week, row.LocalSunday);
            Assert.Equal(UtcNow, row.RecordedAtUtc);
        });
        var group = Assert.Single(await query.ReadWeekAsync(scope, Week, church.ContactId, groups[church.ChurchId], ct));
        Assert.Equal(AttendanceMeeting.SmallGroup, group.Meeting);
        Assert.Contains(rows, row => row.Meeting == AttendanceMeeting.Sunday && row.GroupId is null);
        Assert.Contains(rows, row => row.Meeting == AttendanceMeeting.PrayerMeeting && row.GroupId is null);
        Assert.Empty(await query.ReadWeekAsync(scope, Week, neighbor.ContactId, null, ct));
        Assert.Empty(await query.ReadWeekAsync(scope, Week, null, groups[neighbor.ChurchId], ct));
        Assert.Empty(await query.ReadWeekAsync(scope, Week.AddDays(-7), church.ContactId, null, ct));
    }

    /// <summary>固定組織測試資料端以教會、名額與來源事件做原子儲存，其他教會名額在進場前即拒絕。</summary>
    public async Task<TenantLifecycleResult> CompareAndRecordAsync(TenantLifecycleChange change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!byChurch.TryGetValue(change.TenantId, out var church) || change.ExpectedSlotId != church.SlotId ||
            change.EventId != SourceEvent || change.Expected != TenantLifecycleStatus.PendingActivation ||
            change.Target != TenantLifecycleStatus.Active)
            return TenantLifecycleResult.Conflict;

        var key = (change.TenantId, change.EventId);
        if (saved.TryGetValue(key, out var prior))
            return prior == change ? TenantLifecycleResult.AlreadyApplied : TenantLifecycleResult.Conflict;

        await activation.EnterAsync(cancellationToken);
        return saved.TryAdd(key, change) ? TenantLifecycleResult.Applied : TenantLifecycleResult.Conflict;
    }

    /// <summary>只以當次驗證的 Channel 和合成 LINE 身分取得成員，不採用使用者提供的教會提示。</summary>
    public async ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (envelope.ChannelId != StressFixture.ChannelKey || !bySubject.TryGetValue(subject, out var church))
            return null;
        if (envelope.Event.GetProperty("webhookEventId").GetString() == EventId(church, "group"))
            await checkIn.EnterAsync(ct);

        return new CheckInMember(new AttendanceScope(organization, church.ChurchId), church.ContactId, groups[church.ChurchId]);
    }

    /// <summary>將真 handler 回覆分類存入本案純值收據，驗證使用原事件與同一組織成員。</summary>
    public ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
        CheckInVerseReply? verse, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Null(verse);
        Assert.Equal(organization, member.Scope.OrganizationId);
        var church = byChurch[member.Scope.ChurchId];
        Assert.Equal(church.ContactId, member.ContactId);
        var eventId = envelope.Event.GetProperty("webhookEventId").GetString()!;
        Assert.StartsWith(church.Marker + "-", eventId, StringComparison.Ordinal);
        Assert.True(replies.TryAdd((church.ChurchId, eventId), reply));
        return ValueTask.CompletedTask;
    }

    /// <summary>交現有簽到 handler 一筆合成的已驗事件。此測項從 handler 入口驗證。</summary>
    private ValueTask SendPostbackAsync(StressChurch church, string operation, string action, string channel, CancellationToken ct) =>
        HandleAsync(channel, new
        {
            type = "postback", webhookEventId = EventId(church, operation), replyToken = "synthetic",
            source = new { type = "user", userId = church.LineId }, postback = new { data = action }
        }, ct);

    /// <summary>將明確的原有文字命令交同一 handler，驗證文字與宮格共用同一週的業務鍵。</summary>
    private ValueTask SendTextAsync(StressChurch church, string operation, string text, CancellationToken ct) =>
        HandleAsync(StressFixture.ChannelKey, new
        {
            type = "message", webhookEventId = EventId(church, operation), replyToken = "synthetic",
            source = new { type = "user", userId = church.LineId }, message = new { type = "text", text }
        }, ct);

    /// <summary>以 detached envelope 交 handler 進行真正分類，在呼叫開始前釋放來源 JSON。</summary>
    private ValueTask HandleAsync<T>(string channel, T value, CancellationToken ct)
    {
        var dispatch = handler ?? throw new ObjectDisposedException(nameof(StressBusinessRound));
        var envelope = new WebhookEnvelope(channel, JsonSerializer.SerializeToElement(value));
        Assert.True(dispatch.CanHandle(envelope));
        return dispatch.HandleAsync(envelope, ct);
    }

    /// <summary>一次回合中的事件鍵只含具名合成教會和固定操作。</summary>
    private static string EventId(StressChurch church, string operation) => church.Marker + "-" + operation;

    /// <summary>呼叫端等待所有工作後歸還純值收據和清冊。共享以外沒有延遲工作或資源。</summary>
    public void Dispose()
    {
        handler = null;
        attendance = null;
        saved.Clear();
        replies.Clear();
        byChurch.Clear();
        bySubject.Clear();
        groups.Clear();
    }

    /// <summary>本回合每間教會僅到一次的非阻塞同步點，不為等待者另開計時器或工作執行緒。</summary>
    private sealed class RoundWave(int size)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int entered;

        /// <summary>無複製或重入的累計到達數。</summary>
        internal int Entered => Volatile.Read(ref entered);

        /// <summary>第 N 位進場後開閘，等待接受外部回合逾時或取消。</summary>
        internal Task EnterAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref entered) == size) release.TrySetResult();
            return release.Task.WaitAsync(ct);
        }
    }
}
