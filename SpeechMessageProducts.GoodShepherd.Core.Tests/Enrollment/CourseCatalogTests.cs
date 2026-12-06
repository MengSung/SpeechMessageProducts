/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-5 課程目錄對應 C-033 已發布的三態與報名窗口。
 * 主要流程：建立兩間合成教會的課程，使用明確 UTC 邊界比較公開候選。先從草稿上架，
 * 上架後才能結束，並注入逆向轉移、錯教會、重複正式主鍵及不完整時段。
 * 資源與隔離：所有輸入均由個別案例擁有，沒有 SDK、LINE、銀行、計時器或背景工作。
 * 回傳快照的決定性斷言包含穩定主鍵、同名兩列、重複主鍵整份拒絕及開始／結束邊界。
 */
using System;
using System.Linq;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Enrollment;

/// <summary>鎖定課程上架、停止與公開候選的產品規則。</summary>
public sealed class CourseCatalogTests
{
    /// <summary>保持 D365 已發布代碼、只允許前進，結束後不因仍在報名日期而可報名。</summary>
    [Fact]
    public void CourseCatalog_ThreePublishedValuesAndForwardOnly()
    {
        DateTimeOffset now = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        var draft = Create(Guid.NewGuid(), now, CourseStatus.Draft);

        Assert.Equal(100000000, (int)CourseStatus.Draft);
        Assert.Equal(100000001, (int)CourseStatus.Published);
        Assert.Equal(100000002, (int)CourseStatus.Ended);
        Assert.False(CourseCatalog.IsEnrollmentOpen(draft, now));

        var published = CourseCatalog.Transition(draft, CourseStatus.Published);
        Assert.True(CourseCatalog.IsEnrollmentOpen(published, now));
        Assert.False(CourseCatalog.IsEnrollmentOpen(published, now.AddTicks(-1)));
        Assert.False(CourseCatalog.IsEnrollmentOpen(published, now.AddHours(1)));
        Assert.Throws<InvalidOperationException>(() => CourseCatalog.Transition(draft, CourseStatus.Ended));
        Assert.Throws<InvalidOperationException>(() => CourseCatalog.Transition(published, CourseStatus.Draft));

        var ended = CourseCatalog.Transition(published, CourseStatus.Ended);
        Assert.False(CourseCatalog.IsEnrollmentOpen(ended, now));
        Assert.Throws<InvalidOperationException>(() => CourseCatalog.Transition(ended, CourseStatus.Published));
    }

    /// <summary>公開候選限已核身的同教會。相同名稱但不同主鍵須完整保留，重複正式主鍵一律拒絕。</summary>
    [Fact]
    public void CourseCatalog_ChurchScopeAndStableKeys()
    {
        DateTimeOffset now = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        Guid church = Guid.NewGuid();
        var first = Create(church, now, CourseStatus.Published);
        var second = Create(church, now, CourseStatus.Published);
        var draft = Create(church, now, CourseStatus.Draft);
        var another = Create(Guid.NewGuid(), now, CourseStatus.Published);

        var results = CourseCatalog.OpenCourses(church, [first, second, draft], now);

        Assert.Equal(new[] { first.Id, second.Id }, results.Select(item => item.Id));
        Assert.Throws<InvalidOperationException>(() => CourseCatalog.OpenCourses(church, [first, another], now));
        Assert.Throws<InvalidOperationException>(() => CourseCatalog.OpenCourses(church, [first, first], now));
    }

    /// <summary>收到無完整時段或容量的候選時禁止上架，保持伺服器的輸入權威。</summary>
    [Fact]
    public void CourseCatalog_InvalidEnrollmentWindowOrCapacityCannotPublish()
    {
        DateTimeOffset now = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        var draft = Create(Guid.NewGuid(), now, CourseStatus.Draft);

        Assert.Throws<ArgumentException>(() => CourseCatalog.Transition(draft with { EnrollUntilUtc = now },
            CourseStatus.Published));
        Assert.Throws<ArgumentException>(() => CourseCatalog.Transition(draft with { Capacity = 0 },
            CourseStatus.Published));
    }

    /// <summary>建立具有獨立正式主鍵的合成課程，名稱固定相同以驗證不以顯示文字去重。</summary>
    private static CourseDefinition Create(Guid church, DateTimeOffset now, CourseStatus status) =>
        new(Guid.NewGuid(), church, "測試課程", 2, 0, now, now.AddHours(1), status, false);
}
