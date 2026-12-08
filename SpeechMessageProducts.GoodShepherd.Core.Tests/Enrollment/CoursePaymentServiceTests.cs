/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-5 繳費狀態永遠綁在原收費單，並保護名額回補與付款之間的邊界。
 * 主要流程：建立一筆已保存的合成報名及原商戶單號，注入已驗簽的成功、未確認幣別與重送。
 * 到期測試區分從未送銀行的未繳費與銀行結果不明，只有前者可直接取消及回補。
 * 使用邊界與維護：固定假時鐘、假付款及資料端屬每個案例；保存結果不涉及 SQL、銀行或 LINE。
 * 測試逐項斷言原交易識別、零重複寫入及名額釋放次數，所有呼叫隨測試生命週期等候完成。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Enrollment;

/// <summary>用純離線資料端重現付款重送、未知及逾期回補。</summary>
public sealed class CoursePaymentServiceTests
{
    /// <summary>已核驗金額、幣別與原單且確認請款，只推進並持久保存一次。</summary>
    [Fact]
    public async Task Course_CallbackReplay_NoDoubleAdvance()
    {
        var fixture = new Fixture(CoursePaymentStage.Unknown);
        var service = new CoursePaymentService(fixture, fixture);
        var verified = new CoursePaymentEvidence(fixture.Original.Enrollment.OrderNumber!, 30, "TWD", true,
            CoursePaymentOutcome.Confirmed, false);

        var first = await service.ApplyAsync(verified, CancellationToken.None);
        var replay = await service.ApplyAsync(verified, CancellationToken.None);

        Assert.Equal(CoursePaymentStage.Confirmed, first!.Stage);
        Assert.Equal(CourseEnrollmentStatus.Enrolled, first.Enrollment.Status);
        Assert.Equal(first, replay);
        Assert.Equal(1, fixture.Writes);
        Assert.Equal(0, fixture.ReturnedSeats);
    }

    /// <summary>缺幣別的銀行成功字樣維持未知，查詢只用保存的同一訂單，無終態或新單。</summary>
    [Fact]
    public async Task Course_UnknownPayment_NoNewOrder()
    {
        var fixture = new Fixture(CoursePaymentStage.Unknown);
        var service = new CoursePaymentService(fixture, fixture);
        fixture.BankEvidence = new(fixture.Original.Enrollment.OrderNumber!, 30, null, true,
            CoursePaymentOutcome.Confirmed, false);

        var query = await service.ReadOriginalAsync(fixture.Original.Enrollment.Member,
            fixture.Original.Enrollment.Id, CancellationToken.None);

        Assert.Equal(fixture.Original, query);
        Assert.Equal(fixture.Original.Enrollment.OrderNumber, fixture.QueriedOrder);
        Assert.Equal(1, fixture.Queries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(0, fixture.ReturnedSeats);
    }

    /// <summary>F10 已驗簽回跳但 §8.5 未提供幣別時仍保持未知，不入帳、不回補且不重建原單。</summary>
    [Fact]
    public async Task Course_CallbackWithoutCurrency_LeavesOriginalUnknown()
    {
        var fixture = new Fixture(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(fixture.Original.Enrollment.OrderNumber!, 30, null, true,
            CoursePaymentOutcome.Unknown, false, "1C400", "CURRENCY_MISSING", "原單回應未提供幣別");

        var service = new CoursePaymentService(fixture, fixture);
        var result = await service.ApplyAsync(evidence, CancellationToken.None);
        var replay = await service.ApplyAsync(evidence, CancellationToken.None);

        Assert.Equal(CoursePaymentStage.Unknown, result!.Stage);
        Assert.Equal("CURRENCY_MISSING", result.ProviderCode);
        Assert.Equal("原單回應未提供幣別", result.ProviderMessage);
        Assert.Equal(result, replay);
        Assert.Equal(1, fixture.Writes);
        Assert.Equal(0, fixture.ReturnedSeats);
    }

    /// <summary>已驗簽、同原單、同金額且帶已知拒絕碼可在沒有幣別時確認拒絕；不以拒絕結果回補已經確認付款的席位。</summary>
    [Fact]
    public async Task Course_SignedKnownRejection_DoesNotRequireCurrency()
    {
        var fixture = new Fixture(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(fixture.Original.Enrollment.OrderNumber!, 30, null, true,
            CoursePaymentOutcome.Rejected, true, "F", "R001", "授權拒絕");

        var result = await new CoursePaymentService(fixture, fixture).ApplyAsync(evidence, CancellationToken.None);

        Assert.Equal(CoursePaymentStage.Rejected, result!.Stage);
        Assert.Equal(CourseEnrollmentStatus.Unpaid, result.Enrollment.Status);
        Assert.Equal(evidence, fixture.LastEvidence);
        Assert.Equal(1, fixture.Writes);
        Assert.Equal(0, fixture.ReturnedSeats);
    }

    /// <summary>從未提交的未繳費過期才直接釋出，未知交易只保留原單且同一取消事件不能回補兩次。</summary>
    [Theory]
    [InlineData(CoursePaymentStage.NotSubmitted, 1)]
    [InlineData(CoursePaymentStage.Unknown, 0)]
    public async Task Course_UnpaidExpired_CancelledAndSeatReturned(CoursePaymentStage stage, int returned)
    {
        var fixture = new Fixture(stage);
        var service = new UnpaidExpiryJob(fixture);
        var at = fixture.Original.DueAtUtc;

        await service.ExpireAsync(fixture.Original.Enrollment.Member, fixture.Original.Enrollment.Id,
            at.AddTicks(-1), CancellationToken.None);
        Assert.Equal(0, fixture.Writes);
        var first = await service.ExpireAsync(fixture.Original.Enrollment.Member, fixture.Original.Enrollment.Id,
            at, CancellationToken.None);
        var replay = await service.ExpireAsync(fixture.Original.Enrollment.Member, fixture.Original.Enrollment.Id,
            at, CancellationToken.None);

        Assert.Equal(first, replay);
        Assert.Equal(returned, fixture.ReturnedSeats);
        Assert.Equal(returned, fixture.Writes);
        Assert.Equal(returned == 1 ? CourseEnrollmentStatus.Cancelled : CourseEnrollmentStatus.Unpaid,
            replay!.Enrollment.Status);
    }

    /// <summary>只有單一合成報名與銀行唯讀回應，計數由該次測試所有。</summary>
    private sealed class Fixture : ICoursePaymentStore, ICourseOriginalPaymentQuery
    {
        private CoursePaymentSnapshot current;

        /// <summary>測試開始時已保存的正規付款意圖。</summary>
        internal CoursePaymentSnapshot Original { get; }

        /// <summary>用已核定的合成狀態建立一筆保留座位及固定收費單。</summary>
        internal Fixture(CoursePaymentStage stage)
        {
            Guid feeId = Guid.NewGuid();
            var member = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var enrollment = new CourseEnrollment(Guid.NewGuid(), member, Guid.NewGuid(),
                CourseEnrollmentStatus.Unpaid, 30, feeId, feeId.ToString("N"));
            Original = current = new(enrollment, "version-1", stage,
                new DateTimeOffset(2026, 12, 6, 7, 0, 0, TimeSpan.Zero), false);
        }

        /// <summary>單次合成銀行資料，測試明確決定是否有幣別證據。</summary>
        internal CoursePaymentEvidence? BankEvidence { get; set; }
        /// <summary>本案權威查詢次數。</summary>
        internal int Queries { get; private set; }
        /// <summary>本案正式狀態更新次數。</summary>
        internal int Writes { get; private set; }
        /// <summary>只計與取消同提交的名額回補。</summary>
        internal int ReturnedSeats { get; private set; }
        /// <summary>原單查詢實際使用的商戶單號。</summary>
        internal string? QueriedOrder { get; private set; }
        /// <summary>確認資料端收到非成功原文的結構化投影，不包含任何付款秘密。</summary>
        internal CoursePaymentEvidence? LastEvidence { get; private set; }

        /// <summary>透過相同教會與本人的原報名讀取。</summary>
        public Task<CoursePaymentSnapshot?> ReadForMemberAsync(CourseMemberScope member, Guid enrollmentId, CancellationToken ct) =>
            Task.FromResult<CoursePaymentSnapshot?>(member == current.Enrollment.Member &&
                enrollmentId == current.Enrollment.Id ? current : null);

        /// <summary>供已驗簽付款回呼採原單唯一索引查找。</summary>
        public Task<CoursePaymentSnapshot?> ReadForOrderAsync(string order, CancellationToken ct) =>
            Task.FromResult<CoursePaymentSnapshot?>(order == current.Enrollment.OrderNumber ? current : null);

        /// <summary>模擬付款狀態、報名狀態及回補同交易並回傳新快照。</summary>
        public Task<CoursePaymentSnapshot?> TryUpdateAsync(CoursePaymentSnapshot expected, CoursePaymentStage stage,
            CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct, CoursePaymentEvidence? evidence = null)
        {
            Assert.Equal(current, expected);
            LastEvidence = evidence;
            Writes++;
            if (returnSeat) ReturnedSeats++;
            current = current with { Version = "version-2", Stage = stage,
                Enrollment = current.Enrollment with { Status = status },
                ProviderStatus = evidence?.ProviderStatus, ProviderCode = evidence?.ProviderCode,
                ProviderMessage = evidence?.ProviderMessage };
            return Task.FromResult<CoursePaymentSnapshot?>(current);
        }

        /// <summary>只接受原商戶單號，無建立或重送付款的接點。</summary>
        public Task<CoursePaymentEvidence?> ReadAsync(string order, int amountTwd, CancellationToken ct)
        {
            Assert.Equal(Original.Enrollment.FeeTwd, amountTwd);
            Queries++;
            QueriedOrder = order;
            return Task.FromResult(BankEvidence);
        }
    }
}
