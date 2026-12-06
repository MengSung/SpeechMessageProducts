/*
 * 檔案整體說明
 * 目的與定位：只為 M3 第 4–6 步同一離線案例保留正式形狀的純值資料。讓出席、關懷與祝福的產品入口可互相讀回。
 * 主要功能與流程：十二週分類由簽到正證與明確發布缺席組合，其他週保持未知；原任務與投遞一併入帳。
 * 下一週有效會期和已存正式出席才能條件結案。白名單式的 Channel 綁定、原 F4 排程及年意圖只用核定範圍。
 * 使用邊界與維護：所有狀態由單一測試 owner 序列化使用，沒有可跨案例的快取。近端 F5、F4 和原子交易皆為
 * 合成替身，無真實 SDK、連線、SQL、HTTP、計時器或憑證。入場使用呼叫端取消，已完成回執為純值。
 * 測試維護者須保留完全不同的乙分區，與受關懷會友的合成識別重用反例，確保各次讀取以完整鍵受限。
 */
using System.Reflection;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>單案例的權威、記憶體交易和工作帳。每個方法只處理固定的教會或受限的探查。</summary>
internal sealed class M3CareGreetingFixture : IClock, ICareDetectionSource, ICareTaskTransactions,
    ICareDispatchAuthority, ILinePushGateway, IJobScheduler, IGreetingPlanAuthority, IGreetingAuthority,
    IGreetingCapStore, IGreetingDelivery
{
    private const string Channel = "12345";
    private const string Liff = "67890-rehearsal";
    private const string LeaderLineId = "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const int PolicyVersion = 1;
    private static readonly DateTime Birthday = new(1970, 12, 14);
    private static readonly string[] BirthdayCards = ["birthday-m3"];
    private static readonly ConstructorInfo GatewayResult = typeof(LinePushGatewayResult).GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic, null,
        [typeof(int), typeof(bool), typeof(PushRejectedReason), typeof(IEnumerable<SendBatchSummary>)], null)!;
    private readonly Dictionary<Guid, CareTaskSnapshot> tasks = new();
    private readonly Dictionary<Guid, CareDeliveryIntent> deliveries = new();
    private readonly Dictionary<Guid, DateTimeOffset> occurred = new();
    private readonly HashSet<(AttendanceScope Scope, Guid Contact, DateTime Week)> absences = new();
    private readonly Dictionary<JobKey, JobEntry> jobs = new();
    private readonly Dictionary<GreetingIntent, GreetingReservation> greeting = new();
    private readonly Dictionary<(AttendanceScope Scope, string Key), PushReceipt> pushes = new();
    private readonly Dictionary<Guid, (GreetingPreference Preference, bool Bound)> preferences;

    /// <summary>同一正式識別可存在於不同合成分區，測試序列與副作用不得以單人或 Channel 名稱出現。</summary>
    internal M3CareGreetingFixture()
    {
        ForeignScope = Scope with { ChurchId = Guid.NewGuid() };
        Leader = new CareWorker(Scope, Guid.NewGuid(), Guid.NewGuid(), CareWorkerRole.GroupLeader);
        ForeignLeader = new CareWorker(ForeignScope, Guid.NewGuid(), Guid.NewGuid(), CareWorkerRole.GroupLeader);
        preferences = new()
        {
            [ReturningMember] = (GreetingPreference.Enabled, true),
            [OtherMemberSubject.ContactId] = (GreetingPreference.Unset, true),
            [Guid.NewGuid()] = (GreetingPreference.Enabled, false)
        };
    }

    /// <summary>合成時鐘只在下一個工作開始前向前更新。</summary>
    public DateTimeOffset UtcNow { get; set; }
    /// <summary>關懷、出席與祝福的同一輪合成識別。</summary>
    internal Guid Round { get; } = Guid.NewGuid();
    /// <summary>正式組織及主教會合成識別。</summary>
    internal AttendanceScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
    /// <summary>同組織、同 Channel 形狀但完全不同教會的對照。</summary>
    internal AttendanceScope ForeignScope { get; }
    /// <summary>三週缺席後回來簽到、並已明確開啟生日祝福的同一會友。</summary>
    internal Guid ReturningMember { get; } = Guid.NewGuid();
    private Guid OtherMember { get; } = Guid.NewGuid();
    /// <summary>本教會內的已綁定、未設定祝福偏好會友，並持有另一原關懷任務。</summary>
    internal CareTaskSubject OtherMemberSubject => new(Scope, OtherMember, Leader.GroupId);
    /// <summary>乙教會用同一合成 Contact ID 驗證完整分區鍵。</summary>
    internal CareTaskSubject ForeignSubject => new(ForeignScope, ReturningMember, ForeignLeader.GroupId);
    /// <summary>本教會現任受權小組長，與關懷對象不同。</summary>
    internal CareWorker Leader { get; }
    /// <summary>對照教會的獨立同工。</summary>
    internal CareWorker ForeignLeader { get; }
    /// <summary>本輪主教會的 F4 範圍。</summary>
    internal JobScope Job => new("GoodShepherd2", Scope.OrganizationId, Scope.ChurchId);
    /// <summary>用來嘗試讀取甲原事件的對照範圍。</summary>
    internal JobScope ForeignJob => Job with { TenantId = ForeignScope.ChurchId };
    /// <summary>沿用既有有界離線出席實作，所有資料由產品簽到入口建立。</summary>
    internal InMemoryAttendanceStore Attendance { get; } = new(32);
    /// <summary>案例保留的回讀任務，包括甲乙上輪原案。</summary>
    internal IReadOnlyCollection<CareTaskSnapshot> Tasks => tasks.Values;
    /// <summary>原任務的合成通知記錄，由同一替身充當讀回權威。</summary>
    internal IReadOnlyCollection<CareDeliveryIntent> Deliveries => deliveries.Values;
    /// <summary>F4 待執行的不同 JobKey；完全相同的重送沿用原列。</summary>
    internal IReadOnlyCollection<JobEntry> Jobs => jobs.Values;
    /// <summary>已獲接受的原年意圖與其固定卡碼。</summary>
    internal IReadOnlyCollection<GreetingReservation> GreetingReceipts => greeting.Values;
    /// <summary>關懷與生日得到接受的原推播回執。</summary>
    internal IReadOnlyCollection<PushReceipt> Pushes => pushes.Values;
    /// <summary>只計未完成的工作與原年意圖，已對帳歷史留供本測試查回。</summary>
    internal int ActiveCount => jobs.Count + greeting.Values.Count(row => row.State == GreetingReservationState.Pending);
    /// <summary>只計實際變更關懷狀態的 CAS。</summary>
    internal int CloseWrites { get; private set; }
    /// <summary>可重播關懷委派，傳輸只收一次。</summary>
    internal int CareGatewayCalls { get; private set; }
    /// <summary>祝福傳輸應只收到唯一已開啟會友的一次。</summary>
    internal int GreetingSendCalls { get; private set; }
    /// <summary>正常接受後重播不應對帳未明的原年意圖。</summary>
    internal int GreetingReconciliations { get; private set; }

    /// <summary>合成已發布回報，與僅無簽到列明確分開。</summary>
    internal void PublishAbsence(DateTime week) => Assert.True(absences.Add((Scope, ReturningMember, week)));

    /// <summary>確認本輪實際主日會期時間，作為交易重查來源。原出席列仍來自真正簽到查詢。</summary>
    internal CareConfirmedAttendance ConfirmAttendance(AttendanceRecord row, DateTimeOffset occurrence)
    {
        Assert.Equal(Scope, row.Scope);
        Assert.Equal(ReturningMember, row.ContactId);
        Assert.Equal(AttendanceMeeting.Sunday, row.Meeting);
        Assert.Equal(UtcNow, occurrence);
        occurred.Add(row.Id, occurrence);
        return new CareConfirmedAttendance(row, occurrence);
    }

    /// <summary>由產品出席讀回正證，由明確的三週已發布回報決定缺席，其餘為未知。</summary>
    public async Task<CareDetectionBatch?> ReadAsync(AttendanceScope scope, DateTimeOffset scheduledForUtc,
        DateTime triggerWeek, int maximumSeries, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(Scope, scope);
        Assert.True(maximumSeries >= 1);
        var subject = new CareDetectionSubject(scope, ReturningMember, AttendanceMeeting.Sunday, null);
        var history = new CareAttendanceWeek[12];
        for (var i = 0; i < history.Length; i++)
        {
            var week = triggerWeek.AddDays(-7 * i);
            var rows = await Attendance.ReadWeekAsync(scope, week, ReturningMember, null, ct);
            bool publishedAbsence = absences.Contains((scope, ReturningMember, week));
            Assert.InRange(rows.Count, 0, 1);
            if (rows.Count == 1)
            {
                Assert.False(publishedAbsence);
                Assert.Equal(AttendanceMeeting.Sunday, rows[0].Meeting);
                Assert.True(rows[0].RecordedAtUtc <= scheduledForUtc);
            }
            var state = rows.Count == 1 ? CareAttendanceState.Present :
                publishedAbsence ? CareAttendanceState.Absent : CareAttendanceState.Unknown;
            history[i] = new CareAttendanceWeek(subject, week, state);
        }
        return new CareDetectionBatch(scope, scheduledForUtc, triggerWeek,
            [new CareDetectionCandidate(new(scope, ReturningMember, Leader.GroupId), Leader,
                new CareDetectionSnapshot(subject, triggerWeek, history, null))], false);
    }

    /// <summary>驗現任小組長與同輪唯一鍵，待處理任務和投遞同一次提交。</summary>
    public Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var worker = command.Delivery.Recipient;
        Assert.Equal(command.Key.Scope == Scope ? Leader : ForeignLeader, worker);
        Assert.Equal(command.Key.Scope, worker.Scope);
        var id = command.Key.GetTaskId();
        Assert.Equal(id, command.Delivery.TaskId);
        if (tasks.TryGetValue(id, out var saved))
        {
            Assert.Equal(command.Key, saved.Key);
            Assert.Equal(command.Delivery, deliveries[command.Delivery.Id]);
            return Task.FromResult(CareMutationResult.AlreadyApplied);
        }
        tasks.Add(id, new CareTaskSnapshot(id, command.Key, worker.GroupId, worker.ContactId, CareTaskStatus.Pending,
            CareEscalationLevel.Group, command.OpenedAtUtc, command.DueAtUtc, 1));
        deliveries.Add(command.Delivery.Id, command.Delivery);
        return Task.FromResult(CareMutationResult.Applied);
    }

    /// <summary>同次提交中重查本案的正式原出席與會期，重送不再改版本。</summary>
    public async Task<CareMutationResult> AutoCloseAsync(CareAutoCloseWrite command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var record = command.Attendance.Record;
        var actual = Assert.Single(await Attendance.ReadWeekAsync(record.Scope, record.LocalSunday,
            record.ContactId, null, cancellationToken));
        Assert.Equal(record, actual);
        Assert.Equal(occurred[record.Id], command.Attendance.OccurredAtUtc);
        var current = tasks[command.Expected.Id];
        Assert.Equal(record.Scope, current.Key.Scope);
        Assert.Equal(record.ContactId, current.Key.ContactId);
        if (current.Status == CareTaskStatus.AutoClosed)
            return CareMutationResult.NoChange;
        Assert.Equal(current, command.Expected);
        tasks[current.Id] = current with { Status = CareTaskStatus.AutoClosed, Version = current.Version + 1 };
        CloseWrites++;
        return CareMutationResult.Applied;
    }

    /// <summary>本試驗只由真實出席觸發，不提供人工結果路徑。</summary>
    public Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>本試驗只重播原期次與結案，不排其他層級工作。</summary>
    public Task<CareMutationResult> EscalateAsync(CareEscalationWrite command, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>原事件只在完整組織和教會中可讀，同一 Channel 不足以取得甲的投遞。</summary>
    public ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult<CareDispatchReservation?>(
            deliveries.TryGetValue(eventId, out var intent) && intent.Recipient.Scope == scope
                ? new CareDispatchReservation(scope, intent, Channel, Liff) : null);
    }

    /// <summary>綁定及任務狀態取自同一來源；甲原案結案後停止後續推播。</summary>
    public ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(Scope, reservation.Scope);
        var task = tasks[reservation.Intent.TaskId];
        return ValueTask.FromResult<CareDispatchBinding?>(task.Status == CareTaskStatus.Pending
            ? new CareDispatchBinding(Scope, reservation.Intent.Id, Leader.ContactId, Channel, LeaderLineId,
                new CareNotificationAssignment(task, Leader, Liff)) : null);
    }

    /// <summary>真正關懷產品派送只委派小組長、同 Channel、固定 Flex；重送沿用相同合成回執。</summary>
    public Task<LinePushGatewayResult> SendAsync(PushScope pushScope, IReadOnlyList<string> recipients,
        IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(Job.Product, pushScope.Product);
        Assert.Equal(Scope.ChurchId, pushScope.TenantId);
        Assert.Equal(Channel, pushScope.ChannelKey);
        Assert.Equal(LeaderLineId, Assert.Single(recipients));
        Assert.Equal(MessageCategory.Transactional, category);
        Assert.Equal("您有待處理的關懷任務", Assert.IsType<FlexMessage>(Assert.Single(messages)).AltText);
        CareGatewayCalls++;
        var accepted = Accept(Scope, correlationId, Leader.ContactId);
        SendBatchSummary[] batches = [new(accepted.Receipt, 1, SendRecordOutcome.Accepted)];
        return Task.FromResult((LinePushGatewayResult)GatewayResult.Invoke([1, false, PushRejectedReason.None, batches]));
    }

    /// <summary>保存當次產品命令，拒絕同 JobKey 變更期限、範圍或 payload。</summary>
    public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pending = new JobEntry(key, runAtUtc, scope, payloadJson);
        if (!jobs.TryAdd(key, pending))
            Assert.Equal(pending, jobs[key]);
        return Task.CompletedTask;
    }

    /// <summary>本案以一次性日週期排下一次，沒有常駐排程。</summary>
    public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson,
        CancellationToken ct) => throw new NotSupportedException();

    /// <summary>由測試 owner 明確移除已完成或首末對帳需撤回的原工作。</summary>
    public Task CancelAsync(JobKey key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.True(jobs.Remove(key));
        return Task.CompletedTask;
    }

    /// <summary>從同一教會權威提供三人，使用相同的假生日與政策以單獨驗證各自的綁定和個別偏好。</summary>
    public Task<GreetingPlanPage?> ReadPageAsync(GreetingScope scope, DateTimeOffset scheduledUtc, Guid afterContactId,
        int maximumRows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(new GreetingScope(Scope.OrganizationId, Scope.ChurchId), scope);
        Assert.Equal(Guid.Empty, afterContactId);
        Assert.True(maximumRows >= preferences.Count);
        var contacts = preferences.Keys.Order().Select(id => new GreetingContact(scope, id, Birthday, null)).ToArray();
        return Task.FromResult<GreetingPlanPage?>(new GreetingPlanPage(scope, scheduledUtc, TimeSpan.FromHours(8), contacts, false));
    }

    /// <summary>派送執行仍從同一組織和教會讀原日期、本人三態、同意、角色與生效的綁定資料。</summary>
    public Task<GreetingAuthorization?> ReadAsync(GreetingScheduleCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(new GreetingScope(Scope.OrganizationId, Scope.ChurchId), candidate.Scope);
        var member = preferences[candidate.ContactId];
        return Task.FromResult<GreetingAuthorization?>(new GreetingAuthorization(candidate.Scope, candidate.ContactId, Birthday,
            member.Preference, true, true, member.Bound, 30, 20, 1, PolicyVersion, BirthdayCards, null));
    }

    /// <summary>只有指定原年鍵的已存在狀態可讀，重送不覆蓋原回執。</summary>
    public Task<GreetingReservation?> ReadAsync(GreetingIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<GreetingReservation?>(greeting.TryGetValue(intent, out var entry) ? entry : null);
    }

    /// <summary>以本案一格合成額度保存原意圖，任何額外占用即失敗。</summary>
    public Task<GreetingReservation> ReserveAsync(GreetingReserveRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Empty(greeting);
        Assert.Equal(PolicyVersion, request.PolicyVersion);
        Assert.Equal(1, request.MaximumPerDay);
        var claim = new GreetingClaim(request.Intent, Guid.NewGuid(), request.LocalDate, request.CardCode);
        greeting.Add(request.Intent, new GreetingReservation(claim, GreetingReservationState.Pending));
        return Task.FromResult(new GreetingReservation(claim, GreetingReservationState.Acquired));
    }

    /// <summary>將已確認的合成發送狀態寫回同一原 claim，終止待完成活動。</summary>
    public Task CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Assert.Equal(GreetingDeliveryOutcome.Accepted, result);
        Assert.Equal(new GreetingReservation(claim, GreetingReservationState.Pending), greeting[claim.Intent]);
        greeting[claim.Intent] = new GreetingReservation(claim, GreetingReservationState.Accepted);
        return Task.CompletedTask;
    }

    /// <summary>F5 合成邊界重驗當下授權、原卡片及候選後，僅記同一原年意圖的一筆接受回執。</summary>
    public async Task<GreetingDeliveryOutcome> SendAuthorizedAsync(GreetingDeliveryCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var authorized = Assert.IsType<GreetingAuthorization>(await ReadAsync(command.Schedule, ct));
        var intent = command.Claim.Intent;
        Assert.Equal(authorized.Scope, intent.Scope);
        Assert.Equal(authorized.ContactId, intent.ContactId);
        Assert.Equal(authorized.PolicyVersion, command.PolicyVersion);
        Assert.Equal(GreetingPreference.Enabled, authorized.Preference);
        Assert.True(authorized.HasApplicableConsent && authorized.HasActiveBinding);
        Assert.Equal("birthday-m3", command.Claim.CardCode);
        GreetingSendCalls++;
        Accept(Scope, $"greeting:{intent.GetRetryKey():N}", intent.ContactId);
        return GreetingDeliveryOutcome.Accepted;
    }

    /// <summary>正常接收後若意外重跑未明對帳，計數讓案例可偵測。</summary>
    public Task<GreetingDeliveryOutcome> ReconcileAsync(GreetingClaim claim, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        GreetingReconciliations++;
        return Task.FromResult(GreetingDeliveryOutcome.Unknown);
    }

    /// <summary>同一租戶與原鍵最多一筆接受，且不能把原鍵改送給另一對象。</summary>
    private PushReceipt Accept(AttendanceScope scope, string key, Guid recipient)
    {
        var partition = (scope, key);
        if (!pushes.TryGetValue(partition, out var saved))
        {
            saved = new PushReceipt(scope, key, recipient, Guid.NewGuid());
            pushes.Add(partition, saved);
        }
        Assert.Equal(recipient, saved.ContactId);
        return saved;
    }

    /// <summary>只保存本案例的已入帳一次性工作純值。</summary>
    internal sealed record JobEntry(JobKey Key, DateTimeOffset At, JobScope Scope, string Payload);

    /// <summary>通過合成傳輸的原事件回執，沒有 LINE 使用者或憑證。</summary>
    internal sealed record PushReceipt(AttendanceScope Scope, string Key, Guid ContactId, Guid Receipt);
}
