/*
檔案整體說明
目的與定位：把 G2-5 正式報名端點接入 G5-1 二十個具名教會的離線回合。
主要功能與流程：沿既有 CourseEndpointsTests 的權威讀回／條件建立契約，以同一個假資料端
服務各教會、課程與會友。二十間首次讀取同時進場，重送沿原報名，跨教會課程查無。
使用邊界與維護：僅存本案指定二十個課程、各自一席及一個報名。所有資料由本案 Host 擁有。
等待讀取閘門、取消及關閉後清冊歸零，不持有 D365、LINE、SQL、付款或背景工作。
*/
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;

/// <summary>離線回合的具名課程及其原報名，依已核實的教會、Channel、Contact 和課程分區。</summary>
internal sealed class StressCourseStore : ICourseEnrollmentStore, ICourseScopeResolver
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entry> entries;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int churchCount;
    private int entered;
    private int activeReads;
    private int commits;
    private int createAttempts;
    private int foreignReads;

    /// <summary>每間教會只置入一筆同 Channel 的免費課程，對照使用此次固定會友與伺服器時基。</summary>
    internal StressCourseStore(Guid channel, IReadOnlyList<StressChurch> churches, DateTimeOffset now)
    {
        churchCount = churches.Count;
        entries = churches.ToDictionary(church => church.ChurchId, church => new Entry(
            new CourseMemberScope(church.ChurchId, channel, church.ContactId),
            new CourseDefinition(Guid.NewGuid(), church.ChurchId, "合成課程 " + church.Marker, 1, 0,
                now.AddHours(-1), now.AddHours(1), CourseStatus.Published, false)));
    }

    /// <summary>回合擁有的正式課程純值，測試用其主鍵從真 HTTP 入口請求。</summary>
    internal CourseDefinition CourseFor(Guid church)
    {
        lock (gate) return entries[church].Course;
    }

    /// <summary>在同一狀態取得已占席和已提交原報名，不借出可變儲存。</summary>
    internal (int Courses, int Occupied, int Committed, int CreateAttempts) State
    {
        get
        {
            lock (gate) return (entries.Count, entries.Values.Count(row => row.Enrollment is not null), commits, createAttempts);
        }
    }

    /// <summary>已到達第一波同步點、有在途租用與明確查無的資料條件。</summary>
    internal (int Entered, int Active, int Foreign) Reads =>
        (Volatile.Read(ref entered), Volatile.Read(ref activeReads), Volatile.Read(ref foreignReads));

    /// <summary>讀回原報名的純值，供測試比對 HTTP 主鍵和租戶識別。</summary>
    internal CourseEnrollment? EnrollmentFor(Guid church)
    {
        lock (gate) return entries[church].Enrollment;
    }

    /// <summary>真 F6 actor 已完成驗證。再用同教會正式 Contact 確定本回合共同 Channel。</summary>
    public Task<CourseMemberScope?> ReadAsync(Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(entries.TryGetValue(actor.TenantId, out var row) &&
                actor.Product == GoodShepherd2Product.Name && actor.ContactId == row.Member.ContactId ? row.Member : null);
    }

    /// <summary>只回同教會指定課程。每位合成會友第一次有效讀取先在讀取屏障集合。</summary>
    public async Task<CourseEnrollmentSnapshot?> ReadAsync(CourseMemberScope member, Guid courseId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref activeReads);
        try
        {
            bool first;
            lock (gate)
            {
                if (!entries.TryGetValue(member.ChurchId, out var row) || row.Member != member || row.Course.Id != courseId)
                {
                    Interlocked.Increment(ref foreignReads);
                    return null;
                }
                first = !row.Entered;
                row.Entered = true;
            }
            if (first)
            {
                if (Interlocked.Increment(ref entered) == churchCount) ready.TrySetResult();
                await ready.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                var row = entries[member.ChurchId];
                return new CourseEnrollmentSnapshot(row.Course, row.Enrollment is null ? "1" : "2",
                    row.Enrollment is null ? 0 : 1, row.Enrollment);
            }
        }
        finally { Interlocked.Decrement(ref activeReads); }
    }

    /// <summary>模擬同交易比較原教會、會友、課程、版本及名額。原列保存後不能再占一席。</summary>
    public Task<CourseEnrollment?> TryCreateAsync(CourseEnrollmentSnapshot snapshot, CourseEnrollment candidate,
        DateTimeOffset utcNow, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            createAttempts++;
            if (!entries.TryGetValue(candidate.Member.ChurchId, out var row) ||
                candidate.Member != row.Member || candidate.CourseId != row.Course.Id || snapshot.Course != row.Course ||
                snapshot.Version != "1" || snapshot.Occupied != 0 || row.Enrollment is not null ||
                utcNow < row.Course.EnrollFromUtc || utcNow >= row.Course.EnrollUntilUtc)
                return Task.FromResult<CourseEnrollment?>(null);
            row.Enrollment = candidate;
            commits++;
            return Task.FromResult<CourseEnrollment?>(candidate);
        }
    }

    /// <summary>主機已停止且測試已等待所有呼叫，才能釋放課程和報名的合成識別。</summary>
    internal void Clear()
    {
        lock (gate)
        {
            if (Volatile.Read(ref activeReads) != 0)
                throw new InvalidOperationException("合成課程來源仍有在途讀取。");
            entries.Clear();
        }
    }

    /// <summary>僅在此回合鎖內修改的正式課程區分及一次報名狀態。</summary>
    private sealed class Entry(CourseMemberScope member, CourseDefinition course)
    {
        internal CourseMemberScope Member { get; } = member;
        internal CourseDefinition Course { get; } = course;
        internal CourseEnrollment? Enrollment { get; set; }
        internal bool Entered { get; set; }
    }
}
