/*
檔案整體說明
目的與定位：驗證 G2-4 純 Core 的祝福發送授權、年意圖、每日額度與同鍵查回。
主要功能與流程：以真規劃器與假時鐘帶入原候選，替代外部權威、交易及 F5，驗證停用與未同意、
日期變更、連兩年已接受卡片、平年閏日發送、每日略過、單一年度紀錄、跨教會額度與未知原案查回。
使用邊界與維護：所有狀態僅由測試具名 fixture 擁有，鎖只模擬持久層同交易契約。
每個合成讀回以原教會、Contact、事件類型及年份辨識；假時鐘及傳輸故障由各案擁有，沒有 SDK、SQL、LINE、計時器、背景任務或真實 ID。
*/
using System.Collections.Concurrent;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Greeting;

/// <summary>檢查候選直到原意圖結果的 Core 決策，所有持久化與發送均由有界合成 owner 提供。</summary>
public sealed class GreetingJobTests
{
    /// <summary>CX-029 要求本人明確開啟，所有其他授權要件必須一起通過。</summary>
    [Theory]
    [InlineData("unset")]
    [InlineData("disabled")]
    [InlineData("church")]
    [InlineData("consent")]
    [InlineData("binding")]
    [InlineData("role")]
    [InlineData("unknown-role")]
    [InlineData("changed-date")]
    [InlineData("missing-date")]
    [InlineData("future")]
    [InlineData("late")]
    public async Task RequiresAllLiveAuthorityAndOriginalDate(string scenario)
    {
        var rig = new Rig();
        var candidate = rig.Candidate();
        rig.Authority = rig.Authority with
        {
            Preference = scenario == "unset" ? GreetingPreference.Unset : scenario == "disabled"
                ? GreetingPreference.Disabled : GreetingPreference.Enabled,
            ChurchEnabled = scenario != "church",
            HasApplicableConsent = scenario != "consent",
            HasActiveBinding = scenario != "binding",
            RoleLevel = scenario == "unknown-role" ? null : scenario == "role" ? 10 : 50,
            OriginalDate = scenario == "missing-date" ? null : scenario == "changed-date"
                ? new DateTime(2000, 12, 8) : rig.Authority.OriginalDate
        };
        if (scenario == "future") rig.Now = candidate.RunAtUtc.AddTicks(-1);
        if (scenario == "late") rig.Now = candidate.RunAtUtc.AddDays(1);

        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(candidate, default));
        Assert.Equal(0, rig.Reservations);
        Assert.Empty(rig.Sends);
    }

    /// <summary>注入原生日改期。舊 F4 工作不得保留額度或送出，新工作送出後重播舊排程也只能讀同一年度紀錄。</summary>
    [Fact]
    public async Task Greeting_BirthdayChanged_OldJobVoid()
    {
        var rig = new Rig();
        var oldCandidate = rig.Candidate();
        var revisedDate = new DateTime(2000, 12, 8);
        rig.Authority = rig.Authority with { OriginalDate = revisedDate };

        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(oldCandidate, default));
        Assert.Equal(0, rig.Reservations);
        Assert.Empty(rig.Sends);

        var revised = rig.Candidate(oldCandidate.ContactId, revisedDate);
        Assert.NotEqual(oldCandidate.BusinessKey, revised.BusinessKey);
        rig.Now = revised.RunAtUtc;
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(revised, default));
        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(oldCandidate, default));
        Assert.Equal(revised, Assert.Single(rig.Sends).Schedule);
        Assert.Equal(1, rig.Reservations);
    }

    /// <summary>執行同一人連續兩年的實際 Core 工作。下一年權威取出已完成的上一年原意圖，並用另一張核定卡。</summary>
    [Fact]
    public async Task Greeting_TwoYears_DifferentContent()
    {
        var rig = new Rig();
        var first = rig.Candidate();

        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(first, default));
        var next = rig.Candidate(first.ContactId,
            plannedAtUtc: new DateTimeOffset(2027, 12, 5, 19, 0, 0, TimeSpan.Zero));
        rig.Now = next.RunAtUtc;
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(next, default));

        Assert.Collection(rig.Sends, firstSend =>
        {
            Assert.Equal(2026, firstSend.Claim.Intent.Year);
            Assert.Equal("cardA", firstSend.Claim.CardCode);
        }, nextSend =>
        {
            Assert.Equal(2027, nextSend.Claim.Intent.Year);
            Assert.Equal(first.ContactId, nextSend.Claim.Intent.ContactId);
            Assert.Equal(first.Scope, nextSend.Claim.Intent.Scope);
            Assert.Equal(first.Kind, nextSend.Claim.Intent.Kind);
            Assert.Equal("cardB", nextSend.Claim.CardCode);
        });
        Assert.Equal(2, rig.Used);
    }

    /// <summary>已開啟且其他授權均合格，但正式綁定讀回為無效時，不得取得額度、發送或查回未存在的操作。</summary>
    [Fact]
    public async Task Greeting_Unbound_NotSent()
    {
        var rig = new Rig();
        rig.Authority = rig.Authority with { HasActiveBinding = false };

        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(rig.Candidate(), default));
        Assert.Equal(0, rig.Reservations);
        Assert.Empty(rig.Sends);
        Assert.Empty(rig.Reconciliations);
    }

    /// <summary>用原 2/29 的權威日期與 2027 台北假時鐘走規劃、重驗及發送，驗原意圖在 2/28 只送一次。</summary>
    [Fact]
    public async Task Greeting_Feb29_SentFeb28()
    {
        var rig = new Rig();
        var original = new DateTime(2000, 2, 29);
        var candidate = rig.Candidate(original: original,
            plannedAtUtc: new DateTimeOffset(2027, 2, 27, 19, 0, 0, TimeSpan.Zero));
        rig.Authority = rig.Authority with { OriginalDate = original };
        rig.Now = new DateTimeOffset(2027, 2, 28, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(rig.Now, candidate.RunAtUtc);
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(candidate, default));
        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(candidate, default));

        var send = Assert.Single(rig.Sends);
        Assert.Equal(new DateTime(2027, 2, 28), send.Claim.LocalDate);
        Assert.Equal(2027, send.Claim.Intent.Year);
    }

    /// <summary>以同教會同日另一人的已接受意圖用完額度。次案與次案重播均應保留略過結果，沒有第二次傳輸。</summary>
    [Fact]
    public async Task Greeting_CapReached_NotSent()
    {
        var rig = new Rig();
        rig.Authority = rig.Authority with { MaximumPerDay = 1 };
        var accepted = rig.Candidate();
        var denied = rig.Candidate();
        var deniedIntent = new GreetingIntent(denied.Scope, denied.ContactId, denied.Kind, denied.OccurrenceDate.Year);

        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(accepted, default));
        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(denied, default));
        var skippedRow = await rig.ReadAsync(deniedIntent, default);
        Assert.Equal(GreetingReservationState.Skipped,
            (skippedRow ?? throw new InvalidOperationException("缺少原略過紀錄。")).State);
        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(denied, default));
        Assert.Equal(skippedRow, await rig.ReadAsync(deniedIntent, default));
        Assert.Equal(accepted, Assert.Single(rig.Sends).Schedule);
        Assert.Equal(2, rig.Reservations);
        Assert.Equal(1, rig.Used);
    }

    /// <summary>驗同一正式年度意圖與後來改期的工作共用原已接受列，重播保持同 claim、同額度與單次發送。</summary>
    [Fact]
    public async Task Greeting_SameYear_OneLog()
    {
        var rig = new Rig();
        var first = rig.Candidate();
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(first, default));
        var send = Assert.Single(rig.Sends);
        var original = await rig.ReadAsync(send.Claim.Intent, default);

        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(first, default));
        var revisedDate = new DateTime(2000, 12, 7);
        var revised = rig.Candidate(first.ContactId, revisedDate);
        rig.Authority = rig.Authority with { OriginalDate = revisedDate };
        rig.Now = revised.RunAtUtc;
        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(revised, default));

        Assert.Equal(new GreetingReservation(send.Claim, GreetingReservationState.Accepted), original);
        Assert.Equal(original, await rig.ReadAsync(send.Claim.Intent, default));
        Assert.Single(rig.Sends);
        Assert.Equal(1, rig.Reservations);
        Assert.Equal(1, rig.Used);
    }

    /// <summary>異教會權威回應屬範圍衝突，必須在保留名額與發送前拒絕。</summary>
    [Fact]
    public async Task WrongAuthorityScopeDoesNotCreateAReservation()
    {
        var rig = new Rig();
        var candidate = rig.Candidate();
        rig.Authority = rig.Authority with { Scope = new GreetingScope(candidate.Scope.OrganizationId, Guid.NewGuid()) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Job.ExecuteAsync(candidate, default));
        Assert.Equal(0, rig.Reservations);
        Assert.Empty(rig.Sends);
    }

    /// <summary>先有年意圖才允許發送。逾時與明確未知都保留額度，續辦只查同一 claim 和原發送鍵。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownOnlyReconcilesTheOriginalIntent(bool throwTransport)
    {
        var rig = new Rig { OnSend = _ => GreetingDeliveryOutcome.Unknown };
        var candidate = rig.Candidate();
        var failure = new TimeoutException("Synthetic transport failure.");
        if (throwTransport) rig.OnSend = _ => throw failure;
        if (throwTransport)
            Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => rig.Job.ExecuteAsync(candidate, default)));
        else
            Assert.Equal(GreetingJobOutcome.ReconciliationRequired, await rig.Job.ExecuteAsync(candidate, default));

        rig.OnReconcile = _ => GreetingDeliveryOutcome.Unknown;
        Assert.Equal(GreetingJobOutcome.ReconciliationRequired, await rig.Job.ExecuteAsync(candidate, default));
        Assert.Equal(1, rig.Reservations);
        Assert.Single(rig.Sends);
        Assert.Equal(1, rig.Used);

        rig.OnReconcile = _ => GreetingDeliveryOutcome.Accepted;
        rig.Now = rig.Now.AddDays(1); // 過期仍能查既有意圖，不准再發送。
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(candidate, default));
        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(candidate, default));
        var send = Assert.Single(rig.Sends);
        Assert.Equal(send.Claim, rig.Reconciliations.Last());
        Assert.Equal(send.Claim.Intent.GetRetryKey(), rig.Reconciliations.Last().Intent.GetRetryKey());
        Assert.Equal(1, rig.Used);
    }

    /// <summary>同一教會當地日最後一個保留額度只准一名勝者，同一年度改日也不能新增已存在的操作。</summary>
    [Fact]
    public async Task ConcurrentCallsReserveOneSlotAndOneAnnualIntent()
    {
        var rig = new Rig();
        var first = rig.Candidate();
        var second = rig.Candidate(Guid.NewGuid());
        rig.Authority = rig.Authority with { MaximumPerDay = 1 };
        var outcomes = await Task.WhenAll(new[] { first, first, second }.Select(candidate =>
            Task.Run(() => rig.Job.ExecuteAsync(candidate, default))));
        Assert.Single(rig.Sends);
        Assert.Equal(1, rig.Used);
        Assert.Contains(GreetingJobOutcome.Skipped, outcomes);
        Assert.Contains(GreetingJobOutcome.Accepted, outcomes);

        var winner = rig.Sends.Single().Claim.Intent.ContactId;
        var changed = rig.Candidate(winner, new DateTime(2000, 12, 7));
        rig.Now = changed.RunAtUtc;
        Assert.Equal(GreetingJobOutcome.AlreadyRecorded, await rig.Job.ExecuteAsync(changed, default));
        Assert.Single(rig.Sends);
    }

    /// <summary>同日不同教會各自計算額度；當下撤權且明確沒送時才釋放該次保留。</summary>
    [Fact]
    public async Task DefiniteNonSendReleasesOnlyItsOwnChurchSlot()
    {
        var rig = new Rig { OnSend = _ => GreetingDeliveryOutcome.AuthorizationRevoked };
        rig.Authority = rig.Authority with { MaximumPerDay = 1 };
        var first = rig.Candidate();
        Assert.Equal(GreetingJobOutcome.Skipped, await rig.Job.ExecuteAsync(first, default));
        Assert.Equal(0, rig.Used);

        rig.OnSend = _ => GreetingDeliveryOutcome.Accepted;
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(rig.Candidate(Guid.NewGuid()), default));
        var other = rig.Candidate(scope: new GreetingScope(rig.Authority.Scope.OrganizationId, Guid.NewGuid()));
        rig.Authority = rig.Authority with { Scope = other.Scope };
        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(other, default));
        Assert.Equal(2, rig.Used);
    }

    /// <summary>額度提交後發生取消，可保留原案查回而不得呼叫不觀察原取消的發送器。</summary>
    [Fact]
    public async Task CancellationAfterReservationPreventsStartingDelivery()
    {
        using var stop = new CancellationTokenSource();
        var rig = new Rig { AfterReserve = stop.Cancel };
        var candidate = rig.Candidate();

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Job.ExecuteAsync(candidate, stop.Token));
        Assert.Equal(stop.Token, canceled.CancellationToken);
        Assert.Empty(rig.Sends);
        Assert.Equal(GreetingJobOutcome.ReconciliationRequired, await rig.Job.ExecuteAsync(candidate, default));
        Assert.Single(rig.Reconciliations);
        Assert.Equal(1, rig.Used);
    }

    /// <summary>LINE 已接受後，即使原呼叫此刻被取消，也必須用具獨立期限的持久完成操作保存回執。</summary>
    [Fact]
    public async Task LateCallerCancellationDoesNotEraseAcceptedOutcome()
    {
        using var stop = new CancellationTokenSource();
        var rig = new Rig { OnSend = _ => { stop.Cancel(); return GreetingDeliveryOutcome.Accepted; } };

        Assert.Equal(GreetingJobOutcome.Accepted, await rig.Job.ExecuteAsync(rig.Candidate(), stop.Token));
        Assert.False(rig.CompletionToken.CanBeCanceled);
        Assert.Equal(1, rig.Used);
    }

    /// <summary>卡片選擇對清冊順序穩定，不重複上次實際已送卡；不足時不冒用重複內容。</summary>
    [Fact]
    public void CardSelectionIsStableAndExcludesLastAcceptedCard()
    {
        var fallback = GreetingCardPicker.Pick(["cardB", "cardA"], null);
        Assert.Equal("cardA", fallback);
        Assert.Equal("cardB", GreetingCardPicker.Pick(["cardA", "cardB"], fallback));
        Assert.Null(GreetingCardPicker.Pick(["cardA"], fallback));
        Assert.Throws<InvalidOperationException>(() => GreetingCardPicker.Pick(["cardA", "cardA"], null));
        Assert.Throws<InvalidOperationException>(() => GreetingCardPicker.Pick(["<invalid>"], null));
    }

    /// <summary>測試所用的合成跨程序交易 owner。測試離開即釋放全部以單案為單位的資料。</summary>
    private sealed class Rig : IClock, IGreetingAuthority, IGreetingCapStore, IGreetingDelivery
    {
        private readonly object gate = new();
        private readonly Dictionary<GreetingIntent, GreetingReservation> operations = new();
        private readonly HashSet<(GreetingScope Scope, DateTime Day, GreetingIntent Intent)> held = new();

        /// <summary>各測試自行注入受信任伺服器 UTC 時刻。</summary>
        public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

        /// <summary>由同一案例的固定假時鐘提供執行時刻。</summary>
        public DateTimeOffset UtcNow => Now;

        /// <summary>合成權益快照，正式 Contact 由該次查詢參數回填。</summary>
        internal GreetingAuthorization Authority { get; set; } = new(new GreetingScope(Guid.NewGuid(), Guid.NewGuid()),
            Guid.Empty, new DateTime(2000, 12, 6), GreetingPreference.Enabled, true, true, true, 50, 20, 2, 5,
            ["cardB", "cardA"], null);

        /// <summary>同一週期建立的 Core 處理器與真實時區工具。</summary>
        internal GreetingJob Job => new(new ChurchClock(this), this, new GreetingCap(this), this);

        /// <summary>留在本案的實際發送、查回與完成紀錄，便於斷言精確的同鍵處理。</summary>
        internal ConcurrentQueue<GreetingDeliveryCommand> Sends { get; } = new();

        /// <summary>只保存測試觀察的原 claim，無背景重送。</summary>
        internal ConcurrentQueue<GreetingClaim> Reconciliations { get; } = new();

        /// <summary>已呼叫成功的額度保留契約次數。</summary>
        internal int Reservations { get; private set; }

        /// <summary>完成時收到的取消參數，確認結果未被後來的 request 取消掩蔽。</summary>
        internal CancellationToken CompletionToken { get; private set; }

        /// <summary>可按測試注入接受、未明、故障或明確無送。</summary>
        internal Func<GreetingDeliveryCommand, GreetingDeliveryOutcome> OnSend { get; set; } =
            _ => GreetingDeliveryOutcome.Accepted;

        /// <summary>在合成帳本提交後立即注入取消，驗證 Core 自己保護下一步發送。</summary>
        internal Action? AfterReserve { get; set; }

        /// <summary>可按測試注入原意圖查回狀態。</summary>
        internal Func<GreetingClaim, GreetingDeliveryOutcome> OnReconcile { get; set; } =
            _ => GreetingDeliveryOutcome.Unknown;

        /// <summary>只查當前測試已保留及已接受的額度數。</summary>
        internal int Used => held.Count;

        /// <summary>透過真實規劃器生成一筆可驗的候選，會友、原日期及 03:00 台北規劃時刻可按情境調整。</summary>
        internal GreetingScheduleCandidate Candidate(Guid? contact = null, DateTime? original = null,
            GreetingScope? scope = null, DateTimeOffset? plannedAtUtc = null)
        {
            var selected = scope ?? Authority.Scope;
            return Assert.Single(new GreetingPlanner(new ChurchClock(this)).PlanPage(selected,
                plannedAtUtc ?? new DateTimeOffset(2026, 12, 5, 19, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(8),
                [new GreetingContact(selected, contact ?? Guid.NewGuid(), original ?? new DateTime(2000, 12, 6), null)], default));
        }

        /// <summary>合成原權威讀回；跨年時在單案鎖內按完整原鍵只取已接受卡，不取得租約或持久寫入。</summary>
        public Task<GreetingAuthorization?> ReadAsync(GreetingScheduleCandidate candidate, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var authority = Authority with { ContactId = candidate.ContactId };
            var prior = new GreetingIntent(candidate.Scope, candidate.ContactId, candidate.Kind, candidate.OccurrenceDate.Year - 1);
            lock (gate)
            {
                var priorCard = operations.TryGetValue(prior, out var row) && row.State == GreetingReservationState.Accepted
                    ? row.Claim.CardCode : null;
                return Task.FromResult<GreetingAuthorization?>(authority with { PreviousAcceptedCard = priorCard });
            }
        }

        /// <summary>查指定年意圖，保留中只供續查，不產生第二個發送者。</summary>
        public Task<GreetingReservation?> ReadAsync(GreetingIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate) return Task.FromResult(operations.TryGetValue(intent, out var known) ? (GreetingReservation?)known : null);
        }

        /// <summary>在同一合成側鎖內核對年鍵與教會日期槽位，等價於測試用的交易邊界。</summary>
        public Task<GreetingReservation> ReserveAsync(GreetingReserveRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                Reservations++;
                if (operations.TryGetValue(request.Intent, out var existing)) return Task.FromResult(existing);
                var claim = new GreetingClaim(request.Intent, Guid.NewGuid(), request.LocalDate, request.CardCode);
                if (request.MaximumPerDay is int limit &&
                    held.Count(item => item.Scope == request.Intent.Scope && item.Day == request.LocalDate) >= limit)
                {
                    var skipped = new GreetingReservation(claim, GreetingReservationState.Skipped);
                    operations.Add(request.Intent, skipped);
                    return Task.FromResult(skipped);
                }
                held.Add((request.Intent.Scope, request.LocalDate, request.Intent));
                operations.Add(request.Intent, new GreetingReservation(claim, GreetingReservationState.Pending));
                AfterReserve?.Invoke();
                return Task.FromResult(new GreetingReservation(claim, GreetingReservationState.Acquired));
            }
        }

        /// <summary>以原 claim 遷移結果，沒有明確結果不會呼叫此方法。</summary>
        public Task CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result, CancellationToken ct)
        {
            CompletionToken = ct;
            lock (gate)
            {
                Assert.Equal(operations[claim.Intent].Claim, claim);
                var state = result switch
                {
                    GreetingDeliveryOutcome.Accepted => GreetingReservationState.Accepted,
                    GreetingDeliveryOutcome.AuthorizationRevoked => GreetingReservationState.Skipped,
                    GreetingDeliveryOutcome.RejectedBeforeAcceptance => GreetingReservationState.Failed,
                    _ => throw new InvalidOperationException("Unconfirmed results cannot complete an operation.")
                };
                operations[claim.Intent] = new GreetingReservation(claim, state);
                if (state != GreetingReservationState.Accepted) held.Remove((claim.Intent.Scope, claim.LocalDate, claim.Intent));
                return Task.CompletedTask;
            }
        }

        /// <summary>記下原 claim 與發送決定，回覆只來自案例設定。</summary>
        public Task<GreetingDeliveryOutcome> SendAuthorizedAsync(GreetingDeliveryCommand command, CancellationToken ct)
        {
            Sends.Enqueue(command);
            return Task.FromResult(OnSend(command));
        }

        /// <summary>對既有同鍵執行合成純讀查核，無法呼叫發送器。</summary>
        public Task<GreetingDeliveryOutcome> ReconcileAsync(GreetingClaim claim, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reconciliations.Enqueue(claim);
            return Task.FromResult(OnReconcile(claim));
        }
    }
}
