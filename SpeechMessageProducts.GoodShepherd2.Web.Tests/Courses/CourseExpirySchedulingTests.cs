/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-5 未繳費到期工作交給既有 F4，並沿同一正式報名讀回後再回補。
 * 主要功能與流程：合成 F4 記錄固定 JobKey、保存的 UTC 期限與最小 payload，注入已知未付款或未知。
 * 使用邊界與維護：固定假時鐘、產品與組織，異教會讀回必須拒絕。沒有 Hangfire、D365、銀行、LINE
 * 或背景工作。所有呼叫同步或由測試等待，資料及計數在單一案例生命週期釋放。
 * 驗證同一工作重播只釋放一次、已可能送銀行時不釋放，以及錯範圍零讀取付款資料。
 */
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>F4 排程參數使用正式識別，原報名的付款並行由 Core 與權威儲存條件處理。</summary>
public sealed class CourseExpirySchedulingTests
{
    /// <summary>從未提交才回補，未知不做任何狀態或座位異動。</summary>
    [Theory]
    [InlineData(CoursePaymentStage.NotSubmitted, 1)]
    [InlineData(CoursePaymentStage.Unknown, 0)]
    public async Task OriginalSchedule_DueAndReplay_OnlyReturnsDefinitelyUnpaidSeat(CoursePaymentStage stage, int updates)
    {
        var original = CreatePayment(stage);
        var row = original.Enrollment;
        var scope = new JobScope(GoodShepherd2Product.Name, D365TenantApplicationAccountLookup.TestOrganizationId,
            row.Member.ChurchId);
        string payload = "\"" + row.Id.ToString("N") + "\"";
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        scheduler.Setup(x => x.ScheduleAsync(new JobKey(GoodShepherd2Product.Name, "course-unpaid-expiry", row.Id.ToString("N")),
            original.DueAtUtc, scope, payload, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var store = new Mock<ICoursePaymentStore>(MockBehavior.Strict);
        var current = original;
        store.Setup(x => x.ReadForMemberAsync(row.Member, row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        store.Setup(x => x.TryUpdateAsync(original, CoursePaymentStage.Cancelled, CourseEnrollmentStatus.Cancelled, true,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current = original with
            {
                Version = "2",
                Stage = CoursePaymentStage.Cancelled,
                Enrollment = row with { Status = CourseEnrollmentStatus.Cancelled }
            });
        var clock = new Mock<IChurchClock>(MockBehavior.Strict);
        clock.SetupGet(x => x.UtcNow).Returns(original.DueAtUtc);
        var handler = new CourseExpiryScheduling(scheduler.Object, store.Object,
            new ScopeReader(row.Member, row.Id), clock.Object);

        await handler.ScheduleAsync(row, CancellationToken.None);
        await handler.ExecuteAsync(scope, payload, CancellationToken.None);
        await handler.ExecuteAsync(scope, payload, CancellationToken.None);

        Assert.Single(scheduler.Invocations);
        store.Verify(x => x.TryUpdateAsync(original, CoursePaymentStage.Cancelled, CourseEnrollmentStatus.Cancelled, true,
            It.IsAny<CancellationToken>()), Times.Exactly(updates));
    }

    /// <summary>偽造異教會會友的到期讀回，在任何付款讀取與回補之前拒絕。</summary>
    [Fact]
    public async Task WrongChurchProjection_RejectsBeforePayments()
    {
        var row = CreatePayment(CoursePaymentStage.NotSubmitted).Enrollment;
        var scope = new JobScope(GoodShepherd2Product.Name, D365TenantApplicationAccountLookup.TestOrganizationId, Guid.NewGuid());
        var store = new Mock<ICoursePaymentStore>(MockBehavior.Strict);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var clock = new Mock<IChurchClock>(MockBehavior.Strict);
        var handler = new CourseExpiryScheduling(scheduler.Object, store.Object,
            new ScopeReader(row.Member, row.Id), clock.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.ExecuteAsync(scope, "\"" + row.Id.ToString("N") + "\"", CancellationToken.None));
        Assert.Empty(store.Invocations);
        Assert.Empty(scheduler.Invocations);
        Assert.Empty(clock.Invocations);
    }

    /// <summary>每次獨立建立正式報名、收費單及固定 UTC 期限，無共享會友或排程狀態。</summary>
    private static CoursePaymentSnapshot CreatePayment(CoursePaymentStage stage)
    {
        Guid fee = Guid.NewGuid();
        var member = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var row = new CourseEnrollment(Guid.NewGuid(), member, Guid.NewGuid(),
            CourseEnrollmentStatus.Unpaid, 30, fee, fee.ToString("N"));
        return new(row, "1", stage, DateTimeOffset.UnixEpoch.AddDays(60), false);
    }

    /// <summary>單一合成讀回的被測契約允許注入異範圍結果，測試由 handler 獨立拒絕。</summary>
    private sealed class ScopeReader(CourseMemberScope member, Guid enrollment) : ICourseExpiryScopeReader
    {
        /// <summary>以原正式報名 ID 回傳測試指定的會友範圍，無 I/O 或延後工作。</summary>
        public Task<CourseMemberScope?> ReadAsync(Guid churchId, Guid enrollmentId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<CourseMemberScope?>(enrollmentId == enrollment ? member : null);
        }
    }
}
