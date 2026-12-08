/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-5 會友報名名額與同一 Contact＋課程的原報名重用。
 * 主要流程：以已核身的合成會友操作真實報名服務，在最後一席的首次讀取設有界屏障；另以兩個獨立 Store
 * 重播相同教會／Contact／課程，驗證正式報名 ID、原收費列 ID 與商戶訂單號跨 Host 穩定。
 * 權威替身以版本及唯一鍵決定是否能提交，測試確認並行勝方、滿額理由、入口一致性與穩定列身分。
 * 使用邊界與維護：每案持有測試資料、假時鐘、鎖及屏障，無 SDK、HTTP、付款或背景工作。
 * 所有操作均由測試等候；記憶體的 CAS 僅模擬交易契約，不能當成 D365 已有同交易能力。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Enrollment;

/// <summary>鎖定可從課程與會友身份重放的報名操作。</summary>
public sealed class EnrollmentServiceTests
{
    /// <summary>最後一席取走後，第 N+1 位收到固定滿額理由，沒有新增第二筆。</summary>
    [Fact]
    public async Task Course_NPlusOne_RejectedWithReason()
    {
        var store = new Store();
        var service = new EnrollmentService(store);
        var first = await service.EnrollAsync(store.Member(), store.Course.Id, store.Now, CancellationToken.None);
        var overflow = await service.EnrollAsync(store.Member(), store.Course.Id, store.Now, CancellationToken.None);

        Assert.Equal(EnrollmentOutcome.Enrolled, first.Outcome);
        Assert.Equal(EnrollmentOutcome.CapacityReached, overflow.Outcome);
        Assert.Equal("課程名額已滿。", overflow.Reason);
        Assert.Null(overflow.Enrollment);
        Assert.Equal(1, store.Created);
    }

    /// <summary>兩個入口交同一核定身分時使用同一服務且回同一正式報名，來源不參與去重。</summary>
    [Fact]
    public async Task Course_TwoEntrances_SameResult()
    {
        var store = new Store();
        var service = new EnrollmentService(store);
        var member = store.Member();

        var menu = await service.EnrollAsync(member, store.Course.Id, store.Now, CancellationToken.None);
        var flex = await service.EnrollAsync(member, store.Course.Id, store.Now, CancellationToken.None);

        Assert.Equal(menu, flex);
        Assert.NotNull(menu.Enrollment);
        Assert.Equal(1, store.Created);
    }

    /// <summary>不同 Host 對相同已核驗教會、Contact 與課程產生相同資料庫主鍵、收費單及商戶單，資料列穩定 ID 承接冪等。</summary>
    [Fact]
    public async Task Course_ConcurrentHosts_ReuseStableEnrollmentAndOrderIdentity()
    {
        var firstStore = new Store();
        var member = firstStore.Member();
        var replayStore = new Store(course: firstStore.Course);
        var first = await new EnrollmentService(firstStore).EnrollAsync(member, firstStore.Course.Id,
            firstStore.Now, CancellationToken.None);
        var replay = await new EnrollmentService(replayStore).EnrollAsync(member, replayStore.Course.Id,
            replayStore.Now, CancellationToken.None);

        Assert.Equal(EnrollmentOutcome.Enrolled, first.Outcome);
        Assert.Equal(EnrollmentOutcome.Enrolled, replay.Outcome);
        Assert.Equal(first.Enrollment!.Id, replay.Enrollment!.Id);
        Assert.Equal(first.Enrollment.FeeId, replay.Enrollment.FeeId);
        Assert.Equal(first.Enrollment.OrderNumber, replay.Enrollment.OrderNumber);
        Assert.Equal(1, firstStore.Created);
        Assert.Equal(1, replayStore.Created);
    }

    /// <summary>兩個不同會友同讀最後一席，以交易版本原子裁決，敗者重讀後得到滿額。</summary>
    [Fact]
    public async Task Course_ConcurrentLastSeat_OneWins()
    {
        var store = new Store(synchronizeFirstReaders: true);
        var service = new EnrollmentService(store);

        var results = await Task.WhenAll(
            service.EnrollAsync(store.Member(), store.Course.Id, store.Now, CancellationToken.None),
            service.EnrollAsync(store.Member(), store.Course.Id, store.Now, CancellationToken.None));

        Assert.Single(results, item => item.Outcome == EnrollmentOutcome.Enrolled);
        Assert.Single(results, item => item.Outcome == EnrollmentOutcome.CapacityReached);
        Assert.Equal(1, store.Created);
    }

    /// <summary>同 Channel 不讓另一教會讀取課程或取得報名，不影響合法報名。</summary>
    [Fact]
    public async Task TenantIsolation_CourseEnrollment_ConcurrentAB()
    {
        var store = new Store();
        var service = new EnrollmentService(store);
        var a = store.Member();
        var b = store.Member() with { ChurchId = Guid.NewGuid() };

        var results = await Task.WhenAll(
            service.EnrollAsync(a, store.Course.Id, store.Now, CancellationToken.None),
            service.EnrollAsync(b, store.Course.Id, store.Now, CancellationToken.None));

        Assert.Equal(a, results[0].Enrollment!.Member);
        Assert.Equal(EnrollmentOutcome.Unavailable, results[1].Outcome);
        Assert.Null(results[1].Enrollment);
        Assert.Equal(1, store.Created);
    }

    /// <summary>單一測試持有的兩位會友與版本化課程。同步屏障以固定秒數失敗，不借用背景 owner。</summary>
    private sealed class Store(bool synchronizeFirstReaders = false, CourseDefinition? course = null) : ICourseEnrollmentStore
    {
        /// <summary>保護合成讀寫；不要求正式資料層實作程序內鎖。</summary>
        private readonly object gate = new();
        private readonly Dictionary<Guid, CourseEnrollment> enrollments = [];
        private readonly TaskCompletionSource<bool> firstReaders = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int readers;
        private int generation;

        /// <summary>固定單一合成 Channel，兩教會測試使用同一值驗證不能按頻道猜歸屬。</summary>
        private readonly Guid channel = Guid.NewGuid();

        /// <summary>本案權威測試時間。</summary>
        internal DateTimeOffset Now { get; } = new(2026, 12, 6, 7, 0, 0, TimeSpan.Zero);

        /// <summary>投影固定一席可報名的課程，回傳不可變快照。</summary>
        internal CourseDefinition Course { get; } = course ?? new(Guid.NewGuid(), Guid.NewGuid(), "測試課程", 1, 0,
            new DateTimeOffset(2026, 12, 6, 6, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero), CourseStatus.Published, false);

        /// <summary>已完成的合成持久寫入計數，僅於操作均已等待後讀取。</summary>
        internal int Created => enrollments.Count;

        /// <summary>建立已核定的合成會友，必要時由測試改為另一教會。</summary>
        internal CourseMemberScope Member() => new(Course.ChurchId, channel, Guid.NewGuid());

        /// <summary>依已驗教會查詢與會員報名鍵，首次雙讀以有界 Task 等候後放行。</summary>
        public async Task<CourseEnrollmentSnapshot?> ReadAsync(CourseMemberScope member, Guid courseId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (member.ChurchId != Course.ChurchId || courseId != Course.Id)
                return null;

            CourseEnrollmentSnapshot result;
            lock (gate)
            {
                enrollments.TryGetValue(member.ContactId, out var existing);
                result = new(Course, generation.ToString(System.Globalization.CultureInfo.InvariantCulture), enrollments.Count, existing);
            }
            if (synchronizeFirstReaders && result.Occupied == 0)
            {
                if (Interlocked.Increment(ref readers) == 2) firstReaders.TrySetResult(true);
                using var expiry = CancellationTokenSource.CreateLinkedTokenSource(ct);
                expiry.CancelAfter(TimeSpan.FromSeconds(5));
                var completed = await Task.WhenAny(firstReaders.Task, Task.Delay(Timeout.InfiniteTimeSpan, expiry.Token));
                if (completed != firstReaders.Task) expiry.Token.ThrowIfCancellationRequested();
                expiry.Cancel();
            }
            return result;
        }

        /// <summary>模擬課程版本與 Contact＋課程唯一鍵在同一次交易檢查及更新。</summary>
        public Task<CourseEnrollment?> TryCreateAsync(CourseEnrollmentSnapshot snapshot, CourseEnrollment candidate,
            DateTimeOffset utcNow, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (snapshot.Version != generation.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                    enrollments.Count >= Course.Capacity || !CourseCatalog.IsEnrollmentOpen(Course, utcNow) ||
                    enrollments.ContainsKey(candidate.Member.ContactId))
                    return Task.FromResult<CourseEnrollment?>(null);
                enrollments.Add(candidate.Member.ContactId, candidate);
                generation++;
                return Task.FromResult<CourseEnrollment?>(candidate);
            }
        }
    }
}
