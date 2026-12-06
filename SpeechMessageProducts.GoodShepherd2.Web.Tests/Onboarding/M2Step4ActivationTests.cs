/*
 * 檔案整體說明
 * 目的與定位：好牧人 2.0 M2 第 4 步的雙教會離線串接，兩教會同名、同測試形狀的 Channel，各驗原案至試用啟用。
 * 主要流程：從真實申請、核驗、F9 開通決定處理、付款與名額轉接服務，到試用及宮格排程。兩個有界同步點
 * 固定送件和啟用重疊。重播原送件、核驗、審核與付款，從同一來源查回 Account、名額和原宮格作業。
 * 使用邊界與維護：上游 F9、F12 帳戶寫入、付款來源、D365 SDK、啟用寫入、F4 及 LINE 皆採單案合成替身。
 * 宮格讀回取正式模板規劃的四個 alias，核對各格來自原作業。無真實 Webhook、外部帳號、SQL 或供應商回執。
 * 失敗與驗證：單案取消上限涵蓋兩道同步點，每個 SDK 租約確定歸還。案例終了確認兩案排空、筆數及代碼隔離。
 */
using LineMessagingProcessor.RichMenus;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using System.Text.Json;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護共用 Channel 中兩教會從原申請到啟用的各自識別，以及原事件重送不重配。</summary>
public sealed class M2Step4ActivationTests
{
    internal const string Product = "GoodShepherd2";
    internal const string ChannelKey = "1234";
    private const string ReviewerLineId = "U33333333333333333333333333333333";
    private static readonly string[] AliasSuffixes = ["-lead-a", "-lead-m", "-staff-a", "-staff-m"];
    private static readonly DateTimeOffset ScheduledAt = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TrialEnd = ScheduledAt.AddDays(30);
    private readonly ITestOutputHelper output;

    /// <summary>xUnit 收錄每教會的純合成讀回與執行時窗，不寫入產品或受限清冊。</summary>
    public M2Step4ActivationTests(ITestOutputHelper output) => this.output = output;

    /// <summary>讓甲乙同時進場，讀回每格後重送原付款，確認兩案各只產生一組資源。</summary>
    [Fact]
    public async Task M2Step4_SameChannel_OriginalApplicationsReachTrialAndReplayOriginalAssets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));
        var sdk = new M2Step4SyntheticSdk();
        var store = new D365TenantApplicationStore(sdk.Manager);
        var accountLookup = new D365TenantApplicationAccountLookup(sdk.Manager, diagnostics);
        var slots = new ActivationSlotRequest(sdk.Manager, diagnostics);
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        var reviewer = new Actor(Guid.NewGuid(), Guid.NewGuid(), Product);
        roster.Setup(value => value.IsOperatorAsync(reviewer.ContactId, ct)).ReturnsAsync(true);
        var clock = new TestClock();
        var apply = new ApplyService(store, clock, clock, clock, Product, "v1");
        var verification = new VerificationService(store, roster.Object, clock, Product);
        var reviews = new ReviewPostbackHandler(new ReviewService(store, roster.Object, sdk.Provisioning, clock, Product),
            reviewer.TenantId, new ReviewRejectionFollowUp(store,
                new UnexpectedRejectionPush(),
                new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict).Object, reviewer.TenantId, ChannelKey));
        var jobs = new M2Step4MenuLedger(sdk);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var callback = new ActivationCallbackHandler(new ActivationService(sdk.Payments, gateway.Object),
            slots, new TenantLifecycleService(sdk.Lifecycle),
            new TrialExpiryJob(sdk.Organization, jobs.Scheduler, NullLogger<TrialExpiryJob>.Instance), sdk.Manager,
            new MenuSetService(jobs.Scheduler, new SchedulingOptions(Product, sdk.Organization,
                "Server=offline.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict"), clock));

        var start = new M2Step4TwoChurchGate();
        var results = await Task.WhenAll(RunChurchAsync("g001", "U11111111111111111111111111111111"),
            RunChurchAsync("g002", "U22222222222222222222222222222222"));
        Assert.Equal(2, start.Arrivals);
        Assert.Equal(2, sdk.TrialArrivals);
        Assert.True(results[0].Started <= results[1].Finished && results[1].Started <= results[0].Finished);
        Assert.NotEqual(results[0].Approved.Id, results[1].Approved.Id);
        Assert.NotEqual(results[0].Event.ApprovalId, results[1].Event.ApprovalId);
        Assert.NotEqual(results[0].Result.Payment.TenantId, results[1].Result.Payment.TenantId);
        Assert.NotEqual(results[0].Result.Slot.RequestId, results[1].Result.Slot.RequestId);
        Assert.NotEqual(results[0].Result.Slot.SlotId, results[1].Result.Slot.SlotId);
        Assert.NotEqual(results[0].Result.MenuOperationId, results[1].Result.MenuOperationId);
        var initialMenus = jobs.DrainMenuJobs(ct);
        Assert.Equal(14, initialMenus.Count);
        Assert.Equal(14, initialMenus.Select(item => item.ProviderId).Distinct().Count());
        Assert.Equal(8, initialMenus.Where(item => item.Alias is not null).Select(item => item.Alias).Distinct().Count());

        foreach (var church in results)
        {
            var result = church.Result;
            var accountId = result.Payment.TenantId;
            var row = Assert.IsType<TenantApplication>(await store.FindByIdAsync(Product, church.Approved.Id, ct));
            Assert.Equal(church.Approved.Version, row.Version);
            Assert.Equal(church.Event.SubjectId, row.Id);
            Assert.Equal(ApplicationStatus.Approved, row.Status);
            Assert.Equal(reviewer.ContactId, row.ReviewerContactId);
            Assert.Equal(row.Id, accountLookup.RequireApplicationForTestAccount(accountId, ct));
            Assert.Equal(accountId, accountLookup.FindByApplication(row.Id, ct));
            var reservation = sdk.ReadReservation(row.Id);
            Assert.Equal(sdk.Round, reservation.Round);
            Assert.Equal(church.Code, reservation.Code);
            Assert.Equal(accountId, reservation.AccountId);

            var slot = slots.Request(accountId, result.Payment.Id, ct);
            Assert.Equal(result.Slot, slot);
            Assert.Equal(sdk.Channel, slot.ChannelId);
            Assert.Equal(sdk.Channel, slots.RequireCurrentChannel(accountId, slot, ct));
            Assert.Equal(TenantLifecycleStatus.Trial, result.LifecycleStatus);
            var job = jobs.ReadTrialJob(accountId);
            Assert.Equal(TrialEnd, job.RunAt);
            Assert.Equal(new JobScope(Product, sdk.Organization, accountId), job.Scope);
            var menus = initialMenus.Where(item => item.ChurchId == accountId).ToArray();
            Assert.Equal(7, menus.Length);
            Assert.Equal(7, menus.Select(item => item.Role).Distinct().Count());
            Assert.All(menus, item =>
            {
                Assert.Equal(sdk.Channel, item.ChannelId);
                Assert.Equal(result.MenuOperationId, item.OperationId);
            });
            Assert.Equal(AliasSuffixes.Select(suffix => church.Code + suffix),
                menus.Where(item => item.Alias is not null).Select(item => item.Alias!).Order(StringComparer.Ordinal));

            Assert.Equal(result, await callback.HandleConfirmedAsync(church.Evidence, ct));
            output.WriteLine(JsonSerializer.Serialize(new
            {
                church.Code, church.Started, church.Finished, round = sdk.Round, application = row.Id, row.Version,
                f9 = church.Event.ApprovalId, reservation = reservation.Id, accountId, payment = result.Payment.Id,
                slot.RequestId, slot.SlotId, slot.ChannelId, result.MenuOperationId, job.RunAt, menus
            }));
        }

        Assert.Equal(initialMenus.ToArray(), jobs.DrainMenuJobs(ct).ToArray());
        Assert.Equal(4, jobs.JobCount);
        Assert.Equal(2, sdk.ApplicationCount);
        Assert.Equal(2, sdk.AccountCount);
        Assert.Equal(2, sdk.SlotRequestCount);
        Assert.Equal(8, sdk.ApplicationWrites);
        Assert.Equal(2, sdk.PaymentWrites);
        Assert.Equal(2, sdk.TrialWrites);
        Assert.Equal(sdk.Borrowed, sdk.Released);
        Assert.True(sdk.Borrowed > 0);
        gateway.VerifyNoOtherCalls();

        async Task<ChurchRun> RunChurchAsync(string code, string applicant)
        {
            var correlation = apply.IssueCorrelationId();
            var started = DateTimeOffset.UtcNow;
            await start.ArriveAsync(ct);
            var submission = new ApplicationSubmission("合成同名教會", "合成地址", 20, null, "M2-" + code,
                "合成聯絡人", "0000000000", null, true);
            var applied = await apply.ApplyAsync(applicant, correlation, submission, ct);
            Assert.Equal(ApplyOutcome.Created, applied.Outcome);
            var submitted = Assert.IsType<TenantApplication>(await store.FindByCorrelationIdAsync(Product, correlation, ct));
            Assert.Equal(applied.CaseNumber, submitted.CaseNumber);
            Assert.Equal(ApplicationStatus.Submitted, submitted.Status);
            sdk.Reserve(submitted.Id, code, TrialEnd);

            var repeated = await apply.ApplyAsync(applicant, correlation, submission, ct);
            Assert.Equal(ApplyOutcome.AlreadySubmitted, repeated.Outcome);
            Assert.Equal(applied.CaseNumber, repeated.CaseNumber);
            foreach (var item in Enum.GetValues<VerificationItem>())
            {
                var command = new VerificationCommand(submitted.Id, 1, item, true, "M2-" + code + "-" + item, 0);
                Assert.Equal(new VerificationResult(VerificationResultKind.Applied, submitted.Id),
                    await verification.SetVerificationAsync(command, reviewer.ContactId, ReviewerLineId, ct));
                Assert.Equal(new VerificationResult(VerificationResultKind.AlreadyProcessed, submitted.Id),
                    await verification.SetVerificationAsync(command, reviewer.ContactId, ReviewerLineId, ct));
            }

            var approval = new ApprovalTypedEvent(Guid.NewGuid(), reviewer.TenantId, VerificationEventType.CreateReview(submitted.ReviewVersion!.Value),
                "new_tenantapplication",
                submitted.Id, GoodShepherd2OnboardingFeatures.Review);
            var precheck = await reviews.ValidateAsync(approval, reviewer, ApprovalDecision.Approve, null, ct);
            Assert.Equal(ReviewResultKind.Ready, precheck.Kind);
            var decision = await reviews.ApplyAsync(approval, reviewer, ApprovalDecision.Approve, null, ct);
            Assert.Equal(ReviewResultKind.Applied, decision.Kind);
            var accountId = Assert.IsType<Guid>(decision.TenantAccountId);
            Assert.Equal(new ReviewResult(ReviewResultKind.AlreadyProcessed, submitted.Id, accountId),
                await reviews.ApplyAsync(approval, reviewer, ApprovalDecision.Approve, null, ct));
            var approved = Assert.IsType<TenantApplication>(await store.FindByIdAsync(Product, submitted.Id, ct));
            Assert.True(approved.VerificationChecklist.IsComplete);
            Assert.NotEqual(submitted.Version, approved.Version);
            Assert.Equal(submitted.ReviewVersion, approved.ReviewVersion);

            var evidence = sdk.SeedOriginalPayment(accountId);
            var confirmed = Assert.IsType<ActivationCallbackResult>(await callback.HandleConfirmedAsync(evidence, ct));
            Assert.Equal(accountId, confirmed.Payment.TenantId);
            return new ChurchRun(code, started, DateTimeOffset.UtcNow, approval, approved, evidence, confirmed);
        }
    }

    /// <summary>核准路徑如果誤入駁回推播立即失敗。沒有外部依賴或可寫狀態。</summary>
    private sealed class UnexpectedRejectionPush : IPlatformApplicationPush
    {
        /// <summary>不允許本案例的核准路徑執行駁回通知。</summary>
        public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId,
            string text, string operationKey, CancellationToken ct) =>
            throw new InvalidOperationException("A synthetic approval cannot send a rejection notice.");
    }

    /// <summary>同一合成教會從原送件至確認付款的純值回執。</summary>
    private sealed record ChurchRun(string Code, DateTimeOffset Started, DateTimeOffset Finished,
        ApprovalTypedEvent Event, TenantApplication Approved, ActivationPaymentEvidence Evidence,
        ActivationCallbackResult Result);

    /// <summary>固定資料 UTC，讓重播工作可按完整純值比對。以執行緒安全序號產生不同案件編號。</summary>
    private sealed class TestClock : TimeProvider, IOnboardingClock, ICorrelationIdGenerator, ICaseNumberGenerator
    {
        private int caseNumber;
        /// <summary>供核驗及審核服務保存固定 UTC。</summary>
        public DateTime UtcNow => ScheduledAt.UtcDateTime;
        /// <summary>供正式申請服務簽發不同表單關聯鍵。</summary>
        public Guid Create() => Guid.NewGuid();
        /// <summary>在本測試中給兩筆申請不同案件編號。</summary>
        public string Create(DateTime utcNow) => $"M2-{Interlocked.Increment(ref caseNumber):D4}";
        /// <summary>固定排程時計，與觀測的實際時窗分開。</summary>
        public override DateTimeOffset GetUtcNow() => ScheduledAt;
    }
}
