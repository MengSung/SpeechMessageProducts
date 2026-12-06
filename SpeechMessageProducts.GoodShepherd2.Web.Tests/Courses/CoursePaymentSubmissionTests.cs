/*
 * 檔案整體說明
 * 目的與定位：保護 G2-5 首次課程付款只能由持久保留勝者送出，並保持付款結果未知時不可重新建單。
 * 主要流程：以固定 UTC 時鐘、原報名付款快照、CAS 合成資料端及 F10 替身執行送出流程。
 * 使用邊界與維護：不連 D365、永豐或 LINE；每個案例自行擁有付款替身及資料快照，不保存付款憑證。
 * 失敗與驗證：注入回覆逾時、無效付款導向與正常待付款回應，斷言只呼叫一次建單、沿用原商戶單號，
 * 且付款服務只保留 Unknown。所有非同步呼叫均等待完成，案例結束即釋放替身。
 */
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Access;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>驗證課程首次付款的持久保留、未知結果與付款頁來源守門。</summary>
[Collection("F2Host")]
public sealed class CoursePaymentSubmissionTests
{
    private static readonly Uri CheckoutOrigin = new("https://sandbox.sinopac.com/");
    private static readonly IChurchClock Clock = new ChurchClock(new FixedClock());

    /// <summary>真實 Program、Kestrel、認證 filter 與路由只在 Host 注入合成付款服務後送出一次原單。</summary>
    [Fact]
    public async Task CheckoutEndpoint_UsesAuthenticatedProgramPipelineAndPreservesUnknownIntent()
    {
        var fixture = new Fixture(CoursePaymentStage.NotSubmitted);
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic lost response"));
        var identity = new TestIdentity(fixture.Member);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.RemoveAll<ILiffActorResolver>();
            services.AddSingleton<ILiffActorResolver>(identity);
            services.AddSingleton<ICourseScopeResolver>(identity);
            services.AddSingleton(new CoursePaymentSubmission(fixture, gateway.Object, Clock, CheckoutOrigin));
        });
        await host.InitializeAsync();

        using var anonymousRequest = new HttpRequestMessage(HttpMethod.Post,
            $"/api/courses/enrollments/{fixture.Current.Enrollment.Id:D}/checkout");
        using var anonymous = await host.SendAsync(anonymousRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"/api/courses/enrollments/{fixture.Current.Enrollment.Id:D}/checkout");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");
        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Unknown", body.RootElement.GetProperty("status").GetString());
        Assert.True(body.RootElement.TryGetProperty("paymentPage", out var paymentPage));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, paymentPage.ValueKind);
        Assert.Equal(CoursePaymentStage.Unknown, fixture.Current.Stage);
        gateway.Verify(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>銀行建單回覆遺失時保留原付款意圖為 Unknown，重播不得再次呼叫 F10。</summary>
    [Fact]
    public async Task Start_LostResponse_OriginalIntentRemainsUnknownAndIsNeverResubmitted()
    {
        var fixture = new Fixture(CoursePaymentStage.NotSubmitted);
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(bank => bank.CreatePaymentAsync(It.Is<PaymentCreateRequest>(request =>
                request.ProfileName == "JesusTest" && request.ProductOrderId == fixture.Current.Enrollment.OrderNumber &&
                request.Total.Currency == "TWD" && request.Total.Amount == 30m), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic lost response"));
        var submission = new CoursePaymentSubmission(fixture, gateway.Object, Clock, CheckoutOrigin);

        var first = await submission.StartAsync(fixture.Member, fixture.Current.Enrollment.Id, CancellationToken.None);
        var replay = await submission.StartAsync(fixture.Member, fixture.Current.Enrollment.Id, CancellationToken.None);

        Assert.True(first.Found);
        Assert.Null(first.Checkout);
        Assert.True(replay.Found);
        Assert.Null(replay.Checkout);
        Assert.Equal(CoursePaymentStage.Unknown, fixture.Current.Stage);
        Assert.Equal(fixture.Original.Enrollment.OrderNumber, fixture.Current.Enrollment.OrderNumber);
        gateway.Verify(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>即使銀行回傳頁面，建立回應也只代表待處理；缺幣別時不能標示付款成功。</summary>
    [Fact]
    public async Task Start_PaymentPageReturned_LeavesOriginalPaymentUnknown()
    {
        var fixture = new Fixture(CoursePaymentStage.NotSubmitted);
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentCreateResult
            {
                Status = PaymentStatus.Pending,
                ProductOrderId = fixture.Current.Enrollment.OrderNumber!,
                PaymentPageUrl = "https://sandbox.sinopac.com/pay/transaction"
            });
        var submission = new CoursePaymentSubmission(fixture, gateway.Object, Clock, CheckoutOrigin);

        var result = await submission.StartAsync(fixture.Member, fixture.Current.Enrollment.Id, CancellationToken.None);

        Assert.True(result.Found);
        Assert.Equal("https://sandbox.sinopac.com/pay/transaction", result.Checkout?.AbsoluteUri);
        Assert.Equal(CoursePaymentStage.Unknown, fixture.Current.Stage);
        Assert.Equal(CourseEnrollmentStatus.Unpaid, fixture.Current.Enrollment.Status);
        gateway.Verify(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>不屬核定付款來源的 HTTPS 導向不得交給瀏覽器，原單仍維持可查證狀態。</summary>
    [Fact]
    public async Task Start_WrongCheckoutOrigin_IsNotPublished()
    {
        var fixture = new Fixture(CoursePaymentStage.NotSubmitted);
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentCreateResult
            {
                Status = PaymentStatus.Pending,
                ProductOrderId = fixture.Current.Enrollment.OrderNumber!,
                PaymentPageUrl = "https://attacker.example/pay/transaction"
            });
        var submission = new CoursePaymentSubmission(fixture, gateway.Object, Clock, CheckoutOrigin);

        var result = await submission.StartAsync(fixture.Member, fixture.Current.Enrollment.Id, CancellationToken.None);

        Assert.True(result.Found);
        Assert.Null(result.Checkout);
        Assert.Equal(CoursePaymentStage.Unknown, fixture.Current.Stage);
        gateway.Verify(bank => bank.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>案例內資料端以版本比對模擬正式資料庫條件更新，且只擁有一筆固定原意圖。</summary>
    private sealed class Fixture : ICoursePaymentStore
    {
        private readonly object sync = new();
        private CoursePaymentSnapshot current;

        /// <summary>以不重用的教會、Channel、Contact、報名及收費單建立本案例快照。</summary>
        internal Fixture(CoursePaymentStage stage)
        {
            Member = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var feeId = Guid.NewGuid();
            var enrollment = new CourseEnrollment(Guid.NewGuid(), Member, Guid.NewGuid(),
                CourseEnrollmentStatus.Unpaid, 30, feeId, feeId.ToString("N"));
            Original = current = new(enrollment, "version-1", stage,
                new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), false);
        }

        /// <summary>本案例唯一已核驗會友範圍。</summary>
        internal CourseMemberScope Member { get; }

        /// <summary>付款操作前的權威原始快照。</summary>
        internal CoursePaymentSnapshot Original { get; }

        /// <summary>經 CAS 更新後的權威快照副本。</summary>
        internal CoursePaymentSnapshot Current { get { lock (sync) return current; } }

        /// <summary>只依本案例身分回傳原報名，跨教會或跨會友讀取一律沒有結果。</summary>
        public Task<CoursePaymentSnapshot?> ReadForMemberAsync(CourseMemberScope member, Guid enrollmentId,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = Current;
            return Task.FromResult<CoursePaymentSnapshot?>(snapshot.Enrollment.Member == member &&
                snapshot.Enrollment.Id == enrollmentId ? snapshot : null);
        }

        /// <summary>此送出測試不允許改用訂單查找作為第二次建單的依據。</summary>
        public Task<CoursePaymentSnapshot?> ReadForOrderAsync(string order, CancellationToken ct) =>
            throw new InvalidOperationException("The submission test must not perform an order lookup.");

        /// <summary>依快照版本原子保留 Unknown；競爭失敗不會覆寫已保存的原單。</summary>
        public Task<CoursePaymentSnapshot?> TryUpdateAsync(CoursePaymentSnapshot expected, CoursePaymentStage stage,
            CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (sync)
            {
                if (current != expected || returnSeat) return Task.FromResult<CoursePaymentSnapshot?>(null);
                current = expected with
                {
                    Version = "version-2",
                    Stage = stage,
                    Enrollment = expected.Enrollment with { Status = status }
                };
                return Task.FromResult<CoursePaymentSnapshot?>(current);
            }
        }
    }

    /// <summary>本測試類別共用的無狀態 UTC 時間來源固定在原付款截止前。</summary>
    private sealed class FixedClock : IClock
    {
        /// <summary>回傳固定 UTC 時間，不建立 timer、task 或共享可變資料。</summary>
        public DateTimeOffset UtcNow => new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    }

    /// <summary>只對本 Host 的合成 token 回傳一個固定教會、Channel 與 Contact，不使用外部 LIFF。</summary>
    private sealed class TestIdentity(CourseMemberScope member) : ILiffActorResolver, ICourseScopeResolver
    {
        /// <summary>在真實認證 filter 後投影本案例唯一身分。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<LiffActor?>(identity.UserId == "synthetic-a"
                ? new LiffActor(member.ContactId, member.ChurchId, [])
                : null);
        }

        /// <summary>只接受 filter 已驗證的本案例教會及 Contact，避免輸入主體轉換教會範圍。</summary>
        public Task<CourseMemberScope?> ReadAsync(Actor actor, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<CourseMemberScope?>(actor.ContactId == member.ContactId &&
                actor.TenantId == member.ChurchId ? member : null);
        }
    }
}
