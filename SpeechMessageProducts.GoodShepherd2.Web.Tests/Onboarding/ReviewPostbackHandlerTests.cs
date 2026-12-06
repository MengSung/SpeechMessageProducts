/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-2 開通審核從已驗 F9 記錄進入產品端時，必須使用固定案件、內容版本、平台與 F8 身分。
 * 主要流程：用真實 ReviewService 搭配嚴格 IReviewStore、營運名單與配發替身，供轉接器執行唯讀預檢及最終決定。
 * 故障注入：舊卡、錯主體、跨平台及未完整核驗均不得寫入或配發。駁回續作核對收件人與固定發送鍵，發送未知或權威收件人變動時禁止 A0 指派。配發或 A0 指派中斷後，以原決定恢復並驗證只保存一次決定。
 * 並行隔離：兩間尚未開通的教會在同一平台 Channel 核准，A 的發送回覆遺失時按原案重播；核對兩個帳戶、各自收件人、宮格及固定事件鍵。
 * 生命週期：每案持有自己的合成資料與替身，所有 Task 由案例等待，無 SDK 租約、外部 LINE 或 D365 操作。這些測試不代替 F9 token／Webhook 實機驗收。
 */
using System.Collections.Concurrent;
using Moq;
using LineMessagingProcessor.RichMenus;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護產品端審核與共用 F9 記錄間的身分及版本契約。</summary>
public sealed class ReviewPostbackHandlerTests
{
    private const string Product = "GoodShepherd2";
    private const string RejectionReason = "立案資訊不符";

    /// <summary>核驗未完整時，預檢與決定均不得開啟案件寫入或配發。</summary>
    [Fact]
    public async Task IncompleteChecklist_BlocksApprovalBeforeAndAfterPreflight()
    {
        var fixture = new Fixture(complete: false);

        var preflight = await fixture.Handler.ValidateAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Approve, null, CancellationToken.None);
        var result = await fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(ReviewResultKind.ChecklistIncomplete, preflight.Kind);
        Assert.Equal(ReviewResultKind.ChecklistIncomplete, result.Kind);
        fixture.AssertNoMutation();
    }

    /// <summary>F9 必須得到可保留原憑證的核驗未完成結果。外平台事件不得由本處理器接收。</summary>
    [Fact]
    public async Task TypedDispatch_PreflightPreservesChecklistResultAndPlatformScope()
    {
        var fixture = new Fixture(complete: false);
        var processor = Assert.IsAssignableFrom<IApprovalTypedEventProcessor>(fixture.Handler);

        Assert.True(processor.CanHandle(fixture.Event));
        Assert.False(processor.CanHandle(fixture.Event with { TenantId = Guid.NewGuid() }));
        Assert.False(processor.CanHandle(fixture.Event with { Type = "tenantapplication_v2_i1_r0" }));
        var preflight = await processor.ValidateAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Approve, null,
            CancellationToken.None);
        Assert.Equal(ApprovalTypedDispatchStatus.ChecklistIncomplete, preflight);
        fixture.AssertNoMutation();
    }

    /// <summary>舊卡的案件內容版本來自 F9 記錄，不能以目前資料版本補正。</summary>
    [Fact]
    public async Task OlderF9Version_CannotDecideCurrentApplication()
    {
        var fixture = new Fixture(complete: true);
        var oldEvent = fixture.Event with { Type = "tenantapplication_v1" };

        var result = await fixture.Handler.ApplyAsync(oldEvent, fixture.Reviewer, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(ReviewResultKind.StaleVersion, result.Kind);
        fixture.AssertNoMutation();
    }

    /// <summary>錯實體、用途與平台資料均須拒絕，且在讀取案件或查權限前停止。</summary>
    [Theory]
    [InlineData("entity")]
    [InlineData("feature")]
    [InlineData("event-tenant")]
    [InlineData("actor-tenant")]
    [InlineData("actor-product")]
    [InlineData("approval")]
    [InlineData("version")]
    public async Task InvalidF9Scope_IsRejectedBeforeReadingCase(string invalid)
    {
        var fixture = new Fixture(complete: true);
        var approvalEvent = invalid switch
        {
            "entity" => fixture.Event with { SubjectEntity = "account" },
            "feature" => fixture.Event with { ApproverFeature = "onboarding_other" },
            "event-tenant" => fixture.Event with { TenantId = Guid.NewGuid() },
            "approval" => fixture.Event with { ApprovalId = Guid.Empty },
            "version" => fixture.Event with { Type = "tenantapplication_v02" },
            _ => fixture.Event
        };
        var actor = invalid switch
        {
            "actor-tenant" => fixture.Reviewer with { TenantId = Guid.NewGuid() },
            "actor-product" => fixture.Reviewer with { Product = "Other" },
            _ => fixture.Reviewer
        };

        var result = await fixture.Handler.ValidateAsync(approvalEvent, actor, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.True(result.Kind is ReviewResultKind.Invalid or ReviewResultKind.Forbidden);
        fixture.Store.VerifyNoOtherCalls();
        fixture.Roster.VerifyNoOtherCalls();
        fixture.AssertNoMutation();
    }

    /// <summary>駁回預檢不寫入，正式決定只接受 F9 的已解析原因，並沿權威案件版本保存。</summary>
    [Fact]
    public async Task Rejection_UsesResolvedReasonAndMatchingCase()
    {
        var fixture = new Fixture(complete: false);

        var invalid = await fixture.Handler.ValidateAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject, null, CancellationToken.None);
        var preflight = await fixture.Handler.ValidateAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject, RejectionReason, CancellationToken.None);
        Assert.Equal(ReviewResultKind.Invalid, invalid.Kind);
        Assert.Equal(ReviewResultKind.Ready, preflight.Kind);
        fixture.AssertNoMutation();

        fixture.Store.Setup(store => store.TryUpdateReviewAsync(It.Is<ReviewMutation>(mutation =>
            mutation.ApplicationId == fixture.Event.SubjectId && mutation.ExpectedVersion == "rv-2" &&
            mutation.ReviewerContactId == fixture.Reviewer.ContactId && mutation.TargetStatus == ApplicationStatus.Rejected &&
            mutation.RejectionReason == RejectionReason), CancellationToken.None))
            .ReturnsAsync((ReviewMutation mutation, CancellationToken _) =>
            {
                fixture.Application = fixture.Application.WithReview(mutation, "rv-3");
                return true;
            });
        fixture.Push.Handle = _ => true;
        fixture.Menus.Setup(menu => menu.AssignOrThrowAsync(Fixture.Applicant, "A0", CancellationToken.None))
            .Returns(Task.CompletedTask);

        var result = await fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject, RejectionReason, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Applied, result.Kind);
        Assert.True(result.RejectionConfirmed);
        var replay = await fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject, RejectionReason, CancellationToken.None);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, replay.Kind);
        Assert.True(replay.RejectionConfirmed);
        var differentReason = await fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject, "資格不符", CancellationToken.None);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, differentReason.Kind);
        Assert.False(differentReason.RejectionConfirmed);
        Assert.Equal(2, fixture.Push.Calls.Count);
        fixture.Store.Verify(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None), Times.Once);
        fixture.Provisioning.VerifyNoOtherCalls();
    }

    /// <summary>模擬 F5 已接受但首次 A0 指派中斷。原決定重播須帶相同發送鍵，且只更新當案申請人的宮格。</summary>
    [Fact]
    public async Task Review_Reject_MenuBackToA0AndNotified()
    {
        var fixture = new Fixture(complete: false);
        fixture.CommitReview();
        int accepted = 0;
        var operations = new HashSet<string>();
        fixture.Push.Handle = call =>
        {
            Assert.Equal(fixture.Reviewer.TenantId, call.PlatformId);
            Assert.Equal("1234", call.ChannelId);
            Assert.Equal(fixture.Event.SubjectId, call.ApplicationId);
            Assert.Equal(Fixture.Applicant, call.ApplicantId);
            Assert.Contains(RejectionReason, call.Text, StringComparison.Ordinal);
            if (operations.Add(call.OperationKey)) accepted++;
            return true;
        };
        fixture.Menus.SetupSequence(menu => menu.AssignOrThrowAsync(Fixture.Applicant, "A0", CancellationToken.None))
            .ThrowsAsync(new IOException("Synthetic A0 link interruption."))
            .Returns(Task.CompletedTask);
        var handler = fixture.Handler;

        await Assert.ThrowsAsync<IOException>(() => handler.ApplyAsync(fixture.Event, fixture.Reviewer,
            ApprovalDecision.Reject, RejectionReason, CancellationToken.None));
        var resumed = await handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Reject,
            RejectionReason, CancellationToken.None);

        Assert.True(resumed.RejectionConfirmed);
        Assert.Equal(1, accepted);
        Assert.Single(operations);
        fixture.Store.Verify(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None), Times.Once);
        fixture.Menus.Verify(menu => menu.AssignOrThrowAsync(Fixture.Applicant, "A0", CancellationToken.None), Times.Exactly(2));
        fixture.Menus.VerifyNoOtherCalls();
        fixture.Provisioning.VerifyNoOtherCalls();
    }

    /// <summary>F5 結果不明時禁止切換宮格。若已接受後讀回申請人變動，仍禁止切換原申請人的宮格。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectionFollowUp_DoesNotChangeMenuWithoutMatchingConfirmedRecipient(bool accepted)
    {
        var fixture = new Fixture(complete: false);
        fixture.CommitReview();
        fixture.Push.Handle = _ =>
        {
            fixture.ReplaceApplicant();
            return accepted;
        };
        var handler = fixture.Handler;

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ApplyAsync(fixture.Event, fixture.Reviewer,
            ApprovalDecision.Reject, RejectionReason, CancellationToken.None));

        fixture.Menus.VerifyNoOtherCalls();
    }

    /// <summary>核准寫入後若配發中斷，相同 F9 決定可用同一案件讀回並配發，無需重寫核准。</summary>
    [Fact]
    public async Task SameF9Decision_ResumesProvisioningAfterInterruptedApproval()
    {
        var fixture = new Fixture(complete: true);
        var accountId = Guid.NewGuid();
        fixture.Store.Setup(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None))
            .ReturnsAsync((ReviewMutation mutation, CancellationToken _) =>
            {
                fixture.Application = fixture.Application.WithReview(mutation, "rv-3");
                return true;
            });
        fixture.Provisioning.SetupSequence(provisioning => provisioning.EnsureTenantAsync(
                It.Is<TenantApplication>(row => row.Id == fixture.Event.SubjectId && row.ReviewVersion == 2 &&
                    row.Status == ApplicationStatus.Approved), CancellationToken.None))
            .ThrowsAsync(new IOException("Synthetic provisioning interruption."))
            .ReturnsAsync(accountId);

        var preflight = await fixture.Handler.ValidateAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Approve, null, CancellationToken.None);
        Assert.Equal(ReviewResultKind.Ready, preflight.Kind);
        fixture.AssertNoMutation();

        await Assert.ThrowsAsync<IOException>(() => fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer,
            ApprovalDecision.Approve, null, CancellationToken.None));
        var resumed = await fixture.Handler.ApplyAsync(fixture.Event, fixture.Reviewer, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(ReviewResultKind.AlreadyProcessed, resumed.Kind);
        Assert.Equal(accountId, resumed.TenantAccountId);
        fixture.Store.Verify(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None), Times.Once);
        fixture.Provisioning.Verify(provisioning => provisioning.EnsureTenantAsync(It.IsAny<TenantApplication>(),
            CancellationToken.None), Times.Exactly(2));
    }

    /// <summary>
    /// 同一 T00 並行核准兩個獨立申請。A 的通知回覆遺失時，只能重用 A 原案、帳戶、收件人及發送鍵；B 不受影響。
    /// 兩個首次讀取以有界屏障重疊。替身保存獨立案件快照，跨平台重播在讀寫前拒絕。
    /// </summary>
    [Fact]
    public async Task TenantIsolation_TenantReview_ConcurrentAB()
    {
        const string channel = "1234";
        const string liff = "synthetic-speechmessage-liff";
        const string applicantA = "U11111111111111111111111111111111";
        const string applicantB = "U22222222222222222222222222222222";
        var reviewer = new Actor(Guid.NewGuid(), Guid.NewGuid(), Product);
        var clock = new FixedClock();
        TenantApplication a = CreateConcurrentApplication(applicantA, "A", clock.UtcNow);
        TenantApplication b = CreateConcurrentApplication(applicantB, "B", clock.UtcNow);
        var rows = new ConcurrentDictionary<Guid, TenantApplication>();
        Assert.True(rows.TryAdd(a.Id, a));
        Assert.True(rows.TryAdd(b.Id, b));
        var accounted = new ConcurrentDictionary<Guid, Guid>();
        var writes = new ConcurrentQueue<Guid>();
        var assignments = new ConcurrentQueue<string>();
        var firstReads = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int readers = 0;
        int loseFirstA = 1;

        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        store.Setup(item => item.FindByIdAsync(Product, It.IsAny<Guid>(), CancellationToken.None))
            .Returns(async (string _, Guid id, CancellationToken ct) =>
            {
                var row = rows[id];
                if (row.Status == ApplicationStatus.UnderReview)
                {
                    if (Interlocked.Increment(ref readers) == 2) firstReads.SetResult();
                    await firstReads.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                }
                return row;
            });
        store.Setup(item => item.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None))
            .ReturnsAsync((ReviewMutation mutation, CancellationToken _) =>
            {
                var prior = rows[mutation.ApplicationId];
                Assert.Equal(prior.Version, mutation.ExpectedVersion);
                Assert.Equal(reviewer.ContactId, mutation.ReviewerContactId);
                Assert.True(rows.TryUpdate(prior.Id, prior.WithReview(mutation, "rv-3"), prior));
                writes.Enqueue(prior.Id);
                return true;
            });
        var roster = new Mock<IReviewOperatorRoster>(MockBehavior.Strict);
        roster.Setup(item => item.IsOperatorAsync(reviewer.ContactId, CancellationToken.None)).ReturnsAsync(true);
        var provisioning = new Mock<ITenantProvisioning>(MockBehavior.Strict);
        provisioning.Setup(item => item.EnsureTenantAsync(It.IsAny<TenantApplication>(), CancellationToken.None))
            .ReturnsAsync((TenantApplication row, CancellationToken _) =>
            {
                Assert.Same(rows[row.Id], row);
                Assert.Equal(ApplicationStatus.Approved, row.Status);
                return accounted.GetOrAdd(row.Id, static _ => Guid.NewGuid());
            });
        var menus = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        menus.Setup(item => item.AssignOrThrowAsync(It.IsAny<string>(), "3a", CancellationToken.None))
            .Callback((string recipient, string _, CancellationToken __) => assignments.Enqueue(recipient))
            .Returns(Task.CompletedTask);
        var push = new RecordingPush
        {
            Handle = call =>
            {
                Assert.Equal(reviewer.TenantId, call.PlatformId);
                Assert.Equal(channel, call.ChannelId);
                return call.ApplicationId != a.Id || Interlocked.Exchange(ref loseFirstA, 0) == 0;
            },
        };
        var service = new ReviewService(store.Object, roster.Object, provisioning.Object, clock, Product);
        var rejection = new ReviewRejectionFollowUp(store.Object, push, menus.Object, reviewer.TenantId, channel);
        var approval = new ReviewApprovalFollowUp(store.Object, push, menus.Object, reviewer.TenantId, channel, liff);
        var handler = new ReviewPostbackHandler(service, reviewer.TenantId, rejection, approval);
        var eventA = new ApprovalTypedEvent(Guid.NewGuid(), reviewer.TenantId, "tenantapplication_v2",
            "new_tenantapplication", a.Id, GoodShepherd2OnboardingFeatures.Review);
        var eventB = eventA with { ApprovalId = Guid.NewGuid(), SubjectId = b.Id };

        var unknown = Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.ApplyAsync(eventA, reviewer, ApprovalDecision.Approve, null, CancellationToken.None));
        var successful = handler.ApplyAsync(eventB, reviewer, ApprovalDecision.Approve, null, CancellationToken.None);
        await Task.WhenAll(unknown, successful);
        var applied = await successful;
        var resumed = await handler.ApplyAsync(eventA, reviewer, ApprovalDecision.Approve, null, CancellationToken.None);
        var forbidden = await handler.ApplyAsync(eventA with { TenantId = accounted[b.Id] }, reviewer,
            ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(2, readers);
        Assert.Equal(ReviewResultKind.Applied, applied.Kind);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, resumed.Kind);
        Assert.Equal(ReviewResultKind.Forbidden, forbidden.Kind);
        Assert.Null(forbidden.TenantAccountId);
        Assert.Equal(accounted[a.Id], resumed.TenantAccountId);
        Assert.Equal(accounted[b.Id], applied.TenantAccountId);
        Assert.NotEqual(resumed.TenantAccountId, applied.TenantAccountId);
        Assert.Equal(2, accounted.Count);
        Assert.Equal(new[] { a.Id, b.Id }.Order(), writes.Order());
        Assert.Equal(new[] { applicantA, applicantA, applicantB }, assignments.Order(StringComparer.Ordinal));
        Assert.Equal(3, push.Calls.Count);
        foreach (var delivery in push.Calls)
        {
            var original = delivery.ApplicationId == a.Id ? a : b;
            var other = original.Id == a.Id ? b : a;
            Assert.Equal(original.ApplicantLineUserId, delivery.ApplicantId);
            Assert.Equal($"onboarding-approved:{original.Id:N}:2", delivery.OperationKey);
            Assert.Contains($"applicationId={original.Id:D}", delivery.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(other.Id.ToString("D"), delivery.Text, StringComparison.Ordinal);
        }
    }

    /// <summary>建立同一平台中各自獨立、已完成三項資格核驗的合成申請快照。</summary>
    private static TenantApplication CreateConcurrentApplication(string applicant, string identity, DateTime utc)
    {
        const ApplicationStatus status = ApplicationStatus.UnderReview;
        var number = $"GS2-REVIEW-{identity}";
        var taxId = identity == "A" ? "12345678" : "87654321";
        return new TenantApplication(Guid.NewGuid(), Product, Guid.NewGuid(), number, $"合成教會{identity}", null, null,
            taxId, null, $"合成申請人{identity}", "0000000000", null, applicant, status,
            new VerificationChecklist(true, true, true), new ApplicationConsent("v1", utc),
            OpenGuard.Create(status, number, taxId, null), "rv-2", reviewVersion: 2);
    }

    /// <summary>供測試個別持有的審核資料、固定平台身分與嚴格替身。</summary>
    private sealed class Fixture
    {
        internal const string Applicant = "U0123456789abcdef0123456789abcdef";
        /// <summary>模擬 F5 已驗平台案件發送，案例獨占發送結果及事件鍵。</summary>
        internal RecordingPush Push { get; } = new();
        /// <summary>模擬固定 T00 的 A0 宮格指派，測試不建立外部 LINE 傳輸。</summary>
        internal Mock<ILineRichMenuAssignmentWorkflow> Menus { get; } = new(MockBehavior.Strict);
        /// <summary>本案權威審核資料讀寫替身。</summary>
        internal Mock<IReviewStore> Store { get; } = new(MockBehavior.Strict);
        /// <summary>本案即時 F8 名單替身。</summary>
        internal Mock<IReviewOperatorRoster> Roster { get; } = new(MockBehavior.Strict);
        /// <summary>本案教會帳戶配發替身。</summary>
        internal Mock<ITenantProvisioning> Provisioning { get; } = new(MockBehavior.Strict);
        /// <summary>本案固定平台的營運者。</summary>
        internal Actor Reviewer { get; }
        /// <summary>本案合成的權威 F9 資料列投影。</summary>
        internal ApprovalTypedEvent Event { get; }
        /// <summary>由真實服務組裝的產品端處理器。</summary>
        internal ReviewPostbackHandler Handler { get; }
        /// <summary>這一案例的已發布列，CAS 替身可在寫入後替換快照。</summary>
        internal TenantApplication Application { get; set; }

        /// <summary>建構固定內容版本 2 的案件，並選擇是否具有完整核驗。</summary>
        internal Fixture(bool complete)
        {
            Reviewer = new Actor(Guid.NewGuid(), Guid.NewGuid(), Product);
            var applicationId = Guid.NewGuid();
            Event = new ApprovalTypedEvent(Guid.NewGuid(), Reviewer.TenantId, "tenantapplication_v2", "new_tenantapplication",
                applicationId, GoodShepherd2OnboardingFeatures.Review);
            var clock = new FixedClock();
            const string caseNumber = "GS2-REVIEW-TEST";
            const string taxId = "12345678";
            Application = new TenantApplication(applicationId, Product, Guid.NewGuid(), caseNumber, "合成教會", null, null,
                taxId, null, "合成申請人", "0000000000", null, Applicant, ApplicationStatus.UnderReview,
                new VerificationChecklist(complete, complete, complete), new ApplicationConsent("v1", clock.UtcNow),
                OpenGuard.Create(ApplicationStatus.UnderReview, caseNumber, taxId, null), "rv-2", reviewVersion: 2);
            Store.Setup(store => store.FindByIdAsync(Product, applicationId, CancellationToken.None)).ReturnsAsync(() => Application);
            Roster.Setup(roster => roster.IsOperatorAsync(Reviewer.ContactId, CancellationToken.None)).ReturnsAsync(true);
            Handler = new ReviewPostbackHandler(new ReviewService(Store.Object, Roster.Object, Provisioning.Object, clock, Product),
                Reviewer.TenantId, new ReviewRejectionFollowUp(Store.Object, Push, Menus.Object, Reviewer.TenantId, "1234"));
        }

        /// <summary>讓寫入替身確實發布可供後續讀回與重播的決定。</summary>
        internal void CommitReview() =>
            Store.Setup(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), CancellationToken.None))
                .ReturnsAsync((ReviewMutation mutation, CancellationToken _) =>
                {
                    Application = Application.WithReview(mutation, "rv-3");
                    return true;
                });

        /// <summary>模擬外部作業期間讀回已變成不同申請人，必須停止繼續派送。</summary>
        internal void ReplaceApplicant()
        {
            var row = Application;
            Application = new TenantApplication(row.Id, row.Product, row.CorrelationId, row.CaseNumber,
                row.OrganizationName, row.OrganizationAddress, row.EstimatedMemberCount, row.TaxId, row.RegistrationNumber,
                row.ContactName, row.ContactPhone, row.ContactEmail, "Uffffffffffffffffffffffffffffffff", row.Status,
                row.VerificationChecklist, row.Consent, row.OpenGuard, "rv-4", row.ReviewerContactId,
                row.ReviewedAtUtc, row.RejectionReason, row.ReviewVersion);
        }

        /// <summary>確認預檢或拒絕未執行任何案件或教會寫入。</summary>
        internal void AssertNoMutation()
        {
            Store.Verify(store => store.TryUpdateReviewAsync(It.IsAny<ReviewMutation>(), It.IsAny<CancellationToken>()), Times.Never);
            Provisioning.VerifyNoOtherCalls();
        }
    }

    /// <summary>單一案例保存的合成發送參數，只供測試檢查目標與重送鍵。</summary>
    private sealed record PushCall(Guid PlatformId, string ChannelId, Guid ApplicationId, string ApplicantId,
        string Text, string OperationKey);

    /// <summary>單案 F5 替身。未配置發送結果時拋錯，避免忽略未預期的呼叫。</summary>
    private sealed class RecordingPush : IPlatformApplicationPush
    {
        /// <summary>指定當次呼叫是否被合成傳輸接受，也可注入資料變動。</summary>
        public Func<PushCall, bool>? Handle { get; set; }

        /// <summary>只保存案例中的合成呼叫，沒有跨測試資料或外部資源。</summary>
        public ConcurrentQueue<PushCall> Calls { get; } = new();

        /// <summary>記錄當次發送參數與受控結果，傳遞呼叫端取消。</summary>
        public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string applicantId,
            string text, string operationKey, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var call = new PushCall(platformId, channelId, applicationId, applicantId, text, operationKey);
            Calls.Enqueue(call);
            return Task.FromResult((Handle ?? throw new InvalidOperationException("Unexpected push."))(call));
        }
    }

    /// <summary>產生固定 UTC 時間，無計時器、共用資源或外部服務。</summary>
    private sealed class FixedClock : IOnboardingClock
    {
        /// <summary>測試重播沿用同一時點。</summary>
        public DateTime UtcNow { get; } = new(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
    }
}
