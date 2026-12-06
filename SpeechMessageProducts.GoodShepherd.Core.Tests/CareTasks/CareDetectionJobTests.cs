/*
檔案整體說明
目的與定位：以純合成資料覆蓋 G2-3 關懷預警核心，讓 F4 接線前可驗證排程時間、出席規則與失敗邊界。
主要功能與流程：以固定 UTC 和實際教會時鐘驗證台北週鍵，再組合正式範圍與十二週分類，注入未上傳、缺週、
重複週、錯教會、錯人及已回訪等情形。斷言只產生符合原因的候選，資料契約失敗時整次拒絕評估。
使用邊界與維護：每案資料只由測試持有，並行案例等候全部工作；無連線、計時器、憑證或共享快取，無需排空外部資源。
測試證明分類模型與純規則，不代替上傳來源驗證、F4 接線、任務唯一索引或 D365／LINE 實機驗收。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using Xunit;
using static SpeechMessageProducts.GoodShepherd.Core.CareTasks.CareAttendanceState;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.CareTasks;

/// <summary>保護 F4 傳入的日期與範圍，以及只有權威出席分類可以改變的候選結果。</summary>
public sealed class CareDetectionJobTests
{
    private static readonly DateTime Week = new(2026, 12, 6);

    // 測試明確帶入兩個等長比較區間與門檻；這些值屬測試樣本，產品設定由呼叫端提供。
    private static readonly CareDetectionPolicy Policy = new(3, 3, 75m, 2);

    /// <summary>在台北 06:00 前後各偏一秒，僅正式排程瞬間轉成既有出席週鍵。</summary>
    [Theory]
    [InlineData(21, 59, 59, false)]
    [InlineData(22, 0, 0, true)]
    [InlineData(22, 0, 1, false)]
    public void Care_TaipeiMondayAtSix_UsesAttendanceWeek(int hour, int minute, int second, bool scheduled)
    {
        var utc = new DateTimeOffset(2026, 12, 6, hour, minute, second, TimeSpan.Zero);
        Assert.Equal(scheduled ? Week : (DateTime?)null, CareDetectionJob.GetTriggerWeek(new ChurchClock(), utc));
    }

    /// <summary>固定六週出席；最近三週皆須明確缺席，未上傳插入任一週就中斷。</summary>
    [Theory]
    [InlineData(Unknown, Absent, Absent)]
    [InlineData(Absent, Unknown, Absent)]
    [InlineData(Absent, Absent, Unknown)]
    public void Care_UnknownAttendance_NotCountedAsAbsent(
        CareAttendanceState first, CareAttendanceState second, CareAttendanceState third)
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, first, second, third, Present, Present, Present, Present, Present, Present);
        Assert.Equal(CareDetectionReason.None, Evaluate(subject, snapshot));
    }

    /// <summary>比對十二週內五次與六次的邊界，避免偶爾出席者即使連缺三次也產生常態缺席候選。</summary>
    [Theory]
    [InlineData(Unknown, CareDetectionReason.None)]
    [InlineData(Present, CareDetectionReason.ConsecutiveAbsences)]
    public void Care_ThreeAbsences_RequiresSixAttendancesInTwelveWeeks(
        CareAttendanceState twelfth, CareDetectionReason expected)
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Absent, Absent, Absent, Present, Present, Present,
            Present, Present, Unknown, Unknown, twelfth);
        Assert.Equal(expected, Evaluate(subject, snapshot));
    }

    /// <summary>歷史三次缺席隨最近一次已出席而中斷，舊缺席不能再成為新觸發原因。</summary>
    [Fact]
    public void Care_RecentAttendance_EndsAbsenceStreak()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Present, Absent, Absent, Absent, Present, Present, Present, Present, Present);
        Assert.Equal(CareDetectionReason.None, Evaluate(subject, snapshot));
    }

    /// <summary>官方確認停辦不代表缺席，也不切斷最接近三場實際應出席聚會的連續性。</summary>
    [Fact]
    public void Care_CancelledMeeting_IsNotAnAbsenceAndDoesNotBreakStreak()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, NotScheduled, Absent, Absent, Present, Present, Present,
            Present, Present, Present);
        Assert.Equal(CareDetectionReason.ConsecutiveAbsences, Evaluate(subject, snapshot));
    }

    /// <summary>前一區間出席一半，最近區間未出席；三個百分點門檻驗證使用明確設定及等號邊界。</summary>
    [Theory]
    [InlineData(49, CareDetectionReason.FrequencyDecline)]
    [InlineData(50, CareDetectionReason.FrequencyDecline)]
    [InlineData(51, CareDetectionReason.None)]
    public void Care_FrequencyDecline_UsesConfiguredPointDrop(int points, CareDetectionReason expected)
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Absent, Present, Absent, Present, Absent, Present, Present,
            Present, Present);
        Assert.Equal(expected, Evaluate(subject, snapshot, new CareDetectionPolicy(2, 4, points, 2)));
    }

    /// <summary>比較窗口一個未知即無法量出下滑，最近的已知缺席與舊出席仍維持各自分類。</summary>
    [Fact]
    public void Care_FrequencyDecline_WaitsForClassifiedWeeks()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Unknown, Present, Present, Present, Present, Present, Present);
        Assert.Equal(CareDetectionReason.None, Evaluate(subject, snapshot, new CareDetectionPolicy(2, 4, 50m, 2)));
    }

    /// <summary>數據足量的一般會友可以同時命中兩個原因，避免 F4 無法識別不同候選。</summary>
    [Fact]
    public void Care_MultipleReasons_AreReportedTogether()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Absent, Absent, Present, Present, Present, Present, Present, Present);
        Assert.Equal(CareDetectionReason.ConsecutiveAbsences | CareDetectionReason.FrequencyDecline,
            Evaluate(subject, snapshot));
    }

    /// <summary>新朋友候選須達設定觀察週數，最近一週確定缺席且自初訪起無回訪或未知。</summary>
    [Theory]
    [InlineData(Absent, 2, CareDetectionReason.NewVisitorDidNotReturn)]
    [InlineData(Absent, 3, CareDetectionReason.None)]
    [InlineData(Present, 2, CareDetectionReason.None)]
    [InlineData(Unknown, 2, CareDetectionReason.None)]
    [InlineData(NotScheduled, 2, CareDetectionReason.None)]
    public void Care_NewVisitor_UsesConfirmedVisitAndConfiguredFollowUp(
        CareAttendanceState latest, int followUpWeeks, CareDetectionReason expected)
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, latest, NotScheduled, Present) with { FirstVisitWeek = Week.AddDays(-14) };
        Assert.Equal(expected, Evaluate(subject, snapshot, new CareDetectionPolicy(3, 3, 75m, followUpWeeks)));
    }

    /// <summary>缺初訪權威分類時即使存在單次出席，規則也不能將該人猜成新朋友。</summary>
    [Fact]
    public void Care_AbsentWithoutFirstVisitEvidence_DoesNotIdentifyNewVisitor()
    {
        var subject = Subject();
        Assert.Equal(CareDetectionReason.None, Evaluate(subject, Snapshot(subject, Absent, Absent, Present)));
    }

    /// <summary>十二週資料若與宣稱初訪週的分類矛盾，不能發布任何候選。</summary>
    [Fact]
    public void Care_ContradictoryFirstVisit_RejectsSnapshot()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Absent, Unknown) with { FirstVisitWeek = Week.AddDays(-14) };
        Assert.Throws<InvalidOperationException>(() => Evaluate(subject, snapshot));
    }

    /// <summary>排程窗口之外的初訪不作「始終未回訪」推論，因為 snapshot 無法證明完整後續歷史。</summary>
    [Fact]
    public void Care_FirstVisitOutsideWindow_DoesNotInferNoReturn()
    {
        var subject = Subject();
        var snapshot = Snapshot(subject, Absent, Absent, Absent) with { FirstVisitWeek = Week.AddDays(-84) };
        Assert.Equal(CareDetectionReason.None, Evaluate(subject, snapshot));
    }

    /// <summary>每次只改動一個正式範圍欄位，確認任何一週異範圍皆拒絕整個候選。</summary>
    [Theory]
    [InlineData("org")]
    [InlineData("church")]
    [InlineData("contact")]
    [InlineData("group")]
    [InlineData("meeting")]
    public void Care_CrossScopeEvidence_RejectsSnapshot(string field)
    {
        var subject = Subject();
        var foreign = field switch
        {
            "org" => subject with { Scope = subject.Scope with { OrganizationId = Guid.NewGuid() } },
            "church" => subject with { Scope = subject.Scope with { ChurchId = Guid.NewGuid() } },
            "contact" => subject with { ContactId = Guid.NewGuid() },
            "group" => subject with { GroupId = Guid.NewGuid() },
            _ => subject with { Meeting = AttendanceMeeting.Sunday, GroupId = null }
        };
        var snapshot = Snapshot(subject, Absent, Absent, Absent, Present, Present, Present, Present, Present, Present);
        var rows = snapshot.Weeks.ToArray();
        rows[11] = rows[11] with { Subject = foreign };
        Assert.Throws<InvalidOperationException>(() => Evaluate(subject, snapshot with { Weeks = rows }));
    }

    /// <summary>測試重播上一週、缺一週、重複週、未來週及不明分類，應整次拒絕且同一組資料可重新評估。</summary>
    [Theory]
    [InlineData("stale")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("order")]
    [InlineData("oversized")]
    [InlineData("future")]
    [InlineData("utc")]
    [InlineData("invalid-state")]
    public void Care_InvalidSnapshot_DoesNotPublishOrPoisonRetry(string fault)
    {
        var subject = Subject();
        var good = Snapshot(subject, Absent, Absent, Absent, Present, Present, Present, Present, Present, Present);
        var rows = good.Weeks.ToArray();
        var snapshot = fault switch
        {
            "stale" => good with { TriggerWeek = Week.AddDays(-7) },
            "missing" => good with { Weeks = rows.Take(11).ToArray() },
            "duplicate" => good with { Weeks = rows.Take(11).Concat(new[] { rows[10] }).ToArray() },
            "order" => good with { Weeks = Enumerable.Reverse(rows).ToArray() },
            "oversized" => good with { Weeks = rows.Append(rows[11]).ToArray() },
            "future" => good with { Weeks = rows.Take(11).Append(rows[11] with { LocalSunday = Week.AddDays(7) }).ToArray() },
            "utc" => good with { Weeks = rows.Take(11).Append(rows[11] with
                { LocalSunday = DateTime.SpecifyKind(rows[11].LocalSunday, DateTimeKind.Utc) }).ToArray() },
            _ => good with { Weeks = rows.Take(11).Append(rows[11] with { State = (CareAttendanceState)99 }).ToArray() }
        };
        Assert.Throws<InvalidOperationException>(() => Evaluate(subject, snapshot));
        Assert.Equal(CareDetectionReason.ConsecutiveAbsences | CareDetectionReason.FrequencyDecline, Evaluate(subject, good));
    }

    /// <summary>以超出十二週或預設零值執行各項未核定的規則，明確拒絕無效設定。</summary>
    [Theory]
    [InlineData(0, 3, 75, 2)]
    [InlineData(3, 0, 75, 2)]
    [InlineData(6, 7, 75, 2)]
    [InlineData(3, 3, 0, 2)]
    [InlineData(3, 3, 101, 2)]
    [InlineData(3, 3, 75, 0)]
    [InlineData(3, 3, 75, 12)]
    public void Care_InvalidPolicy_CannotSupplyImplicitThresholds(int recent, int baseline, int points, int visits)
    {
        var subject = Subject();
        Assert.Throws<ArgumentException>(() => Evaluate(subject, Snapshot(subject),
            new CareDetectionPolicy(recent, baseline, points, visits)));
    }

    /// <summary>交錯評估同一教會的兩位合法會友及重複同一範圍，所有結果皆與當次資料一致。</summary>
    [Fact]
    public async Task Care_ConcurrentSnapshots_KeepCandidateResultsIndependent()
    {
        var first = Subject();
        var second = first with { ContactId = Guid.NewGuid() };
        var firstSnapshot = Snapshot(first, Absent, Absent, Absent, Absent,
            Present, Present, Present, Present, Present, Present);
        var secondSnapshot = Snapshot(second, Unknown, Unknown, Unknown, Present,
            Present, Present, Present, Present, Present);
        var jobs = Enumerable.Range(0, 64).Select(i => Task.Run(() => i % 2 == 0
            ? Evaluate(first, firstSnapshot)
            : Evaluate(second, secondSnapshot)));
        var results = await Task.WhenAll(jobs);
        for (var i = 0; i < results.Length; i++)
            Assert.Equal(i % 2 == 0 ? CareDetectionReason.ConsecutiveAbsences : CareDetectionReason.None, results[i]);
    }

    private static CareDetectionReason Evaluate(CareDetectionSubject subject, CareDetectionSnapshot snapshot) =>
        Evaluate(subject, snapshot, Policy);

    private static CareDetectionReason Evaluate(CareDetectionSubject subject, CareDetectionSnapshot snapshot,
        CareDetectionPolicy policy) => CareDetectionJob.Evaluate(subject, Week, snapshot, policy);

    private static CareDetectionSubject Subject() =>
        new(new AttendanceScope(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(), AttendanceMeeting.SmallGroup, Guid.NewGuid());

    private static CareDetectionSnapshot Snapshot(CareDetectionSubject subject, params CareAttendanceState[] states) =>
        new(subject, Week, Enumerable.Range(0, 12)
            .Select(i => new CareAttendanceWeek(subject, Week.AddDays(-7 * i), i < states.Length ? states[i] : Unknown))
            .ToArray(), null);
}
