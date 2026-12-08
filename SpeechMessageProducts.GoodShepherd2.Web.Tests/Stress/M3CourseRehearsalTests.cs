/*
檔案整體說明
目的與定位：在單一合成回合重演 M3 第 7 步的付費課程、三席及四個原報名意圖。
主要功能與流程：以 G2-5 真報名、付款送出／查原單與到期回補服務，接有界合成版本、
名額與銀行邊界。四份初查在同一版本進場，按受控順序釋放寫入競爭。故意遺失一次
已提交的報名回覆及一次銀行回覆，逐項核對原報名／收費單、異教會拒絕、到期只回補一席。
使用邊界與維護：資料庫、時鐘及銀行皆為單案替身。本案直呼服務，不啟動 HTTP Host、
Hangfire、D365、SQL、LINE 或沙箱。所有等待都由案例取消與排空，再依精確已建清冊回收。
*/
using System.Globalization;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress;

/// <summary>將名額、報名與付款重送放在同一 M3 付費課程的離線情境。</summary>
public sealed class M3CourseRehearsalTests
{
    /// <summary>三席、四意圖競爭，已提交但失聯的報名仍用原列，銀行失聯只查原單。</summary>
    [Fact]
    [Trait("Category", "Gs2StressOffline")]
    [Trait("WP", "G2-5")]
    public async Task M3_Course_ThreeSeats_OriginalIntents_AndOneExpiry()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var fixture = new Fixture();
        var service = new EnrollmentService(fixture);
        var expiry = new UnpaidExpiryJob(fixture);
        var payment = new CoursePaymentService(fixture, fixture);
        var baseline = fixture.Foreign;

        var intents = fixture.Members.Select(RunIntentAsync).ToArray();
        try
        {
            var results = await Task.WhenAll(intents);
            Assert.Equal(4, fixture.InitialReadCount);
            Assert.All(results.Take(3), result => Assert.Equal(EnrollmentOutcome.Enrolled, result.Outcome));
            Assert.Equal(EnrollmentOutcome.CapacityReached, results[3].Outcome);
            Assert.Equal("課程名額已滿。", results[3].Reason);
            Assert.Null(results[3].Enrollment);
            Assert.Equal((3, 3, 0), fixture.State);

            var originals = results.Take(3).Select(result => Assert.IsType<CourseEnrollment>(result.Enrollment)).ToArray();
            Assert.Equal(3, originals.Select(row => row.Id).Distinct().Count());
            Assert.Equal(3, originals.Select(row => row.FeeId).Distinct().Count());
            Assert.Equal(3, originals.Select(row => row.OrderNumber).Distinct().Count());
            for (var index = 0; index < originals.Length; index++)
            {
                var row = originals[index];
                Assert.Equal(fixture.Members[index], row.Member);
                Assert.Equal(fixture.Course.Id, row.CourseId);
                Assert.Equal(CourseEnrollmentStatus.Unpaid, row.Status);
                Assert.Equal(row.FeeId!.Value.ToString("N"), row.OrderNumber);
                Assert.Equal(row, (await service.EnrollAsync(row.Member, row.CourseId, fixture.UtcNow, ct)).Enrollment);
            }
            Assert.Equal((3, 3, 0), fixture.State);

            var expires = originals[0];
            var awaitingBank = originals[1];
            var alreadyPaid = originals[2];
            var foreignEnrollment = await service.EnrollAsync(baseline.Enrollment.Member, fixture.Course.Id, fixture.UtcNow, ct);
            Assert.Equal(EnrollmentOutcome.Unavailable, foreignEnrollment.Outcome);
            Assert.Null(foreignEnrollment.Enrollment);
            Assert.Null(await payment.ReadOriginalAsync(baseline.Enrollment.Member, awaitingBank.Id, ct));
            Assert.Null(await expiry.ExpireAsync(baseline.Enrollment.Member, expires.Id, fixture.DueAt, ct));
            Assert.Equal((3, 3, 0), fixture.State);

            var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
            bank.Setup(gateway => gateway.CreatePaymentAsync(It.Is<PaymentCreateRequest>(request =>
                    request.ProductOrderId == awaitingBank.OrderNumber && request.Total.Currency == "TWD" &&
                    request.Total.Amount == fixture.Course.FeeTwd), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("合成銀行已收到原單但回覆遺失。"));
            var submission = new CoursePaymentSubmission(fixture, bank.Object, new ChurchClock(fixture),
                new Uri("https://sandbox.sinopac.com/"));
            Assert.Equal((true, (Uri?)null), await submission.StartAsync(awaitingBank.Member, awaitingBank.Id, ct));
            Assert.Equal((true, (Uri?)null), await submission.StartAsync(awaitingBank.Member, awaitingBank.Id, ct));
            bank.Verify(gateway => gateway.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            var pending = Assert.IsType<CoursePaymentSnapshot>(
                await payment.ReadOriginalAsync(awaitingBank.Member, awaitingBank.Id, ct));
            Assert.Equal(CoursePaymentStage.Unknown, pending.Stage);
            Assert.Equal(awaitingBank, pending.Enrollment);
            Assert.Equal(awaitingBank.OrderNumber, Assert.Single(fixture.QueriedOrders));

            var paidIntent = await CoursePaymentService.TryReserveSubmissionAsync(fixture, alreadyPaid.Member,
                alreadyPaid.Id, fixture.UtcNow, ct);
            Assert.NotNull(paidIntent.Reserved);
            var paid = await payment.ApplyAsync(new CoursePaymentEvidence(alreadyPaid.OrderNumber!, alreadyPaid.FeeTwd,
                "TWD", true, CoursePaymentOutcome.Confirmed, false), ct);
            Assert.Equal(CoursePaymentStage.Confirmed, paid!.Stage);
            Assert.Equal(alreadyPaid.Id, paid.Enrollment.Id);
            Assert.Equal(alreadyPaid.FeeId, paid.Enrollment.FeeId);
            Assert.Equal(alreadyPaid.OrderNumber, paid.Enrollment.OrderNumber);

            Assert.Equal(CoursePaymentStage.NotSubmitted, (await expiry.ExpireAsync(expires.Member, expires.Id,
                fixture.DueAt.AddTicks(-1), ct))!.Stage);
            Assert.Equal((3, 3, 0), fixture.State);
            Assert.Equal(pending, await expiry.ExpireAsync(awaitingBank.Member, awaitingBank.Id, fixture.DueAt, ct));
            Assert.Equal(paid, await expiry.ExpireAsync(alreadyPaid.Member, alreadyPaid.Id, fixture.DueAt, ct));
            var canceled = Assert.IsType<CoursePaymentSnapshot>(
                await expiry.ExpireAsync(expires.Member, expires.Id, fixture.DueAt, ct));
            Assert.Equal(CoursePaymentStage.Cancelled, canceled.Stage);
            Assert.Equal(expires with { Status = CourseEnrollmentStatus.Cancelled }, canceled.Enrollment);
            Assert.Equal(canceled, await expiry.ExpireAsync(expires.Member, expires.Id, fixture.DueAt, ct));
            Assert.Equal(canceled.Enrollment, (await service.EnrollAsync(expires.Member, expires.CourseId, fixture.DueAt, ct)).Enrollment);
            Assert.Equal((true, (Uri?)null), await submission.StartAsync(awaitingBank.Member, awaitingBank.Id, ct));
            bank.Verify(gateway => gateway.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal((3, 2, 1), fixture.State);
            Assert.Equal(baseline, fixture.Foreign);

            fixture.Clean([.. originals.Select(row => row.Id)]);
            Assert.Equal((0, 0, 1), fixture.State);
            Assert.Equal(baseline, fixture.Foreign);
        }
        finally
        {
            await deadline.CancelAsync();
            try { await Task.WhenAll(intents); }
            catch (OperationCanceledException) { }
            finally { fixture.Clear(); }
        }

        // 第一筆在替身提交後遺失回覆。服務重新讀回同一會員與課程的原列。
        async Task<EnrollmentResult> RunIntentAsync(CourseMemberScope member)
        {
            if (member == fixture.Members[0])
            {
                var lost = await Assert.ThrowsAsync<TimeoutException>(
                    () => service.EnrollAsync(member, fixture.Course.Id, fixture.UtcNow, ct));
                Assert.Same(fixture.LostEnrollmentReply, lost);
                var saved = fixture.ReadOriginal(member);
                var recovered = await service.EnrollAsync(member, fixture.Course.Id, fixture.UtcNow, ct);
                Assert.Equal(saved, recovered.Enrollment);
                return recovered;
            }

            return await service.EnrollAsync(member, fixture.Course.Id, fixture.UtcNow, ct);
        }
    }

    /// <summary>模擬同一課程的原子課程版次、席位與原付款資料。只含四個既定會員的純值。</summary>
    private sealed class Fixture : ICourseEnrollmentStore, ICoursePaymentStore, ICourseOriginalPaymentQuery, IClock
    {
        private readonly object gate = new();
        private readonly Dictionary<Guid, CoursePaymentSnapshot> rows = [];
        private readonly Guid foreignContact;
        private readonly TaskCompletionSource firstReads = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource[] committed = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly List<string> queriedOrders = [];
        private int generation;
        private int initialReads;
        private int occupied;
        private int returned;

        /// <summary>建立同 Channel 內的固定四個正式合成成員及外教會旁證。</summary>
        internal Fixture()
        {
            var channel = Guid.NewGuid();
            Members = Enumerable.Range(0, 4).Select(_ => new CourseMemberScope(Course.ChurchId, channel, Guid.NewGuid())).ToArray();
            var foreignMember = new CourseMemberScope(Guid.NewGuid(), channel, Guid.NewGuid());
            var fee = Guid.NewGuid();
            foreignContact = foreignMember.ContactId;
            rows.Add(foreignContact, new(new CourseEnrollment(Guid.NewGuid(), foreignMember, Guid.NewGuid(),
                CourseEnrollmentStatus.Unpaid, Course.FeeTwd, fee, fee.ToString("N")), "1",
                CoursePaymentStage.NotSubmitted, DueAt, false));
        }

        /// <summary>固定本回合 UTC，以同一時間計算上架窗口與付款狀態。</summary>
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 6, 7, 0, 0, TimeSpan.Zero);
        internal DateTimeOffset DueAt => UtcNow.AddMinutes(15);
        internal CourseMemberScope[] Members { get; }
        internal CoursePaymentSnapshot Foreign { get { lock (gate) return rows[foreignContact]; } }
        internal TimeoutException LostEnrollmentReply { get; } = new("合成已提交報名的回應遺失。");
        internal int InitialReadCount => Volatile.Read(ref initialReads);
        internal IReadOnlyList<string> QueriedOrders => queriedOrders.AsReadOnly();
        internal CourseDefinition Course { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "合成三席付費課程", 3, 30,
            new DateTimeOffset(2026, 12, 6, 6, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero), CourseStatus.Published, false);

        /// <summary>回合快照的確切持久筆數、占席及已回補次數。</summary>
        internal (int Rows, int Occupied, int Returned) State
        {
            get { lock (gate) return (rows.Values.Count(row => row.Enrollment.CourseId == Course.Id), occupied, returned); }
        }

        /// <summary>用原正式會員身分讀回已提交但回應遺失的唯一報名。</summary>
        internal CourseEnrollment ReadOriginal(CourseMemberScope member)
        {
            lock (gate) return rows[member.ContactId].Enrollment;
        }

        /// <summary>所有首讀取得相同課程版本，惟下一輪依序釋放重試，讓三次競爭序列可重現。</summary>
        public async Task<CourseEnrollmentSnapshot?> ReadAsync(CourseMemberScope member, Guid courseId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var index = Array.IndexOf(Members, member);
            if (index < 0 || courseId != Course.Id) return null;
            CourseEnrollmentSnapshot snapshot;
            lock (gate) snapshot = Current(member);
            if (snapshot.Occupied == 0)
            {
                if (Interlocked.Increment(ref initialReads) == Members.Length) firstReads.TrySetResult();
                await firstReads.Task.WaitAsync(ct).ConfigureAwait(false);
                return snapshot;
            }
            if (index > 0 && snapshot.Existing is null)
                await committed[index - 1].Task.WaitAsync(ct).ConfigureAwait(false);
            lock (gate) return Current(member);
        }

        /// <summary>原子驗證課程版本、同教會會員、收費單及名額。首波指定一個候選先提交。</summary>
        public async Task<CourseEnrollment?> TryCreateAsync(CourseEnrollmentSnapshot snapshot, CourseEnrollment candidate,
            DateTimeOffset utcNow, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (snapshot.Version == "0" && candidate.Member != Members[0])
                await committed[0].Task.WaitAsync(ct).ConfigureAwait(false);
            lock (gate)
            {
                if (snapshot != Current(candidate.Member) || occupied >= Course.Capacity ||
                    !Members.Contains(candidate.Member) || candidate.CourseId != Course.Id || candidate.FeeTwd != Course.FeeTwd ||
                    utcNow != UtcNow || rows.ContainsKey(candidate.Member.ContactId))
                    return null;

                rows.Add(candidate.Member.ContactId, new CoursePaymentSnapshot(candidate, "1",
                    CoursePaymentStage.NotSubmitted, DueAt, false));
                occupied++;
                generation++;
                var member = Array.IndexOf(Members, candidate.Member);
                committed[member].TrySetResult();
                if (member == 0) throw LostEnrollmentReply;
                return candidate;
            }
        }

        /// <summary>付款及到期工作僅能按完整已驗會員與原報名主鍵取得狀態。</summary>
        public Task<CoursePaymentSnapshot?> ReadForMemberAsync(CourseMemberScope member, Guid enrollmentId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(rows.TryGetValue(member.ContactId, out var row) &&
                    row.Enrollment.Member == member && row.Enrollment.Id == enrollmentId ? row : null);
        }

        /// <summary>只按正式唯一原單查找已保存快照，供權威已驗證回呼或條件衝突讀回。</summary>
        public Task<CoursePaymentSnapshot?> ReadForOrderAsync(string order, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(rows.Values.SingleOrDefault(row => row.Enrollment.OrderNumber == order));
        }

        /// <summary>同一原子操作比較原列版，設定付款、報名狀態與可用席位，返回新版本。</summary>
        public Task<CoursePaymentSnapshot?> TryUpdateAsync(CoursePaymentSnapshot expected, CoursePaymentStage stage,
            CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct, CoursePaymentEvidence? evidence = null)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                var key = expected.Enrollment.Member.ContactId;
                if (!rows.TryGetValue(key, out var saved) || saved != expected || saved.Enrollment.CourseId != Course.Id)
                    return Task.FromResult<CoursePaymentSnapshot?>(null);
                var updated = saved with { Stage = stage, Enrollment = saved.Enrollment with { Status = status },
                    Version = (int.Parse(saved.Version, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture) };
                rows[key] = updated;
                if (returnSeat)
                {
                    occupied--;
                    returned++;
                    generation++;
                }
                return Task.FromResult<CoursePaymentSnapshot?>(updated);
            }
        }

        /// <summary>合成銀行只允許查已保存原單，回傳未知，從不建立或送出付款。</summary>
        public Task<CoursePaymentEvidence?> ReadAsync(string order, int amountTwd, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                Assert.Equal(Course.FeeTwd, amountTwd);
                Assert.Single(rows.Values, row => row.Enrollment.OrderNumber == order);
                queriedOrders.Add(order);
                return Task.FromResult<CoursePaymentEvidence?>(null);
            }
        }

        /// <summary>用本回合精確主鍵回收，不會碰同 Channel 其他教會的旁證。</summary>
        internal void Clean(IReadOnlyList<Guid> ids)
        {
            lock (gate)
            {
                var owned = rows.Values.Where(row => row.Enrollment.CourseId == Course.Id).ToArray();
                Assert.Equal(ids.Order(), owned.Select(row => row.Enrollment.Id).Order());
                foreach (var row in owned)
                    Assert.True(rows.Remove(row.Enrollment.Member.ContactId));
                occupied = 0;
            }
        }

        /// <summary>故障也先等待所有工作，才釋放本回合的合成資料。</summary>
        internal void Clear()
        {
            lock (gate)
            {
                rows.Clear();
                queriedOrders.Clear();
                occupied = 0;
            }
        }

        /// <summary>呼叫端持有操作閘門時讀完整課程版本與原會員意圖。</summary>
        private CourseEnrollmentSnapshot Current(CourseMemberScope member) =>
            new(Course, generation.ToString(CultureInfo.InvariantCulture), occupied,
                rows.TryGetValue(member.ContactId, out var row) ? row.Enrollment : null);
    }
}
