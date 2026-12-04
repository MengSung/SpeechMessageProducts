/*
 * 檔案整體說明
 * 目的與定位：保護 G1-2 開通審核 Core service 的資格核驗、F8 營運角色、RowVersion CAS、核驗事件冪等與租戶配發契約。
 * 主要流程：每案建立獨立 TenantApplication、review store、F8 roster fake 與 provisioning fake，經正式 ReviewService 決定審核或核驗；Barrier 令多個 service 都讀到相同資料列版本後才進入 fake store 的原子 CAS。
 * 故障注入與決定性斷言：測試包含未完成清單、非營運角色、舊版本、核准重播、核驗 CAS 中斷與同事件重播、不同核驗項目並行及核准／駁回競爭。在決定寫入前插入同版核驗操作，確認只保存一次決定並保留最新稽核。回報成功但讀回核驗結果或稽核不符時，不得確認駁回或配發帳戶。並行工作均完整等待。
 * 使用邊界與維護：所有識別、聯絡資料、時間及 account ID 都是單案合成值，不讀 Secrets、不連 D365／LINE；fake 無外部資源，測試 owner 在案例結束後由 GC 回收純記憶體物件，沒有未等待的背景工作。這些結果不代表 D365 CAS、唯一鍵或手機驗收。
 */
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Onboarding;

/// <summary>驗證正式 ReviewService 的授權、條件轉移與冪等租戶配發，不以測試替身取代產品判斷。</summary>
public sealed class ReviewServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 2, 0, 0, 500, TimeSpan.Zero);
    private static readonly DateTimeOffset ReviewTime = new(2026, 12, 4, 2, 0, 0, TimeSpan.Zero);

    /// <summary>未完成三項核驗不可核准，拒絕必須先於 CAS 和 account 配發。</summary>
    [Fact]
    public async Task Review_ChecklistIncomplete_CannotApprove()
    {
        var fixture = new Fixture();

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.ChecklistIncomplete, result.Kind);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>完整值只出現在 caller command 不可覆寫案件的權威未完成 checklist。</summary>
    [Fact]
    public async Task Review_CommandChecklistCannotOverrideApplicationState()
    {
        var fixture = new Fixture();

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.ChecklistIncomplete, result.Kind);
        Assert.All(fixture.Store.Current.VerificationChecklist.Items, Assert.False);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>F9 決定前的唯讀預檢應擋下 checklist 不完整，且不寫入或配發以保留一次性 token。</summary>
    [Fact]
    public async Task Review_PreflightChecklistIncomplete_DoesNotWrite()
    {
        var fixture = new Fixture();

        ReviewResult result = await fixture.Service.ValidateAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.ChecklistIncomplete, result.Kind);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>預檢後如有核驗取消，案件 CAS 必須拒絕舊快照。相同內容版本補齊後才可再核准。</summary>
    [Fact]
    public async Task Review_VerificationRevokedBeforeDecision_CannotUseStaleChecklist()
    {
        var fixture = new Fixture(checklistComplete: true);
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);
        var preflight = await fixture.Service.ValidateAsync(command, fixture.OperatorContactId, CancellationToken.None);
        Assert.Equal(ReviewResultKind.Ready, preflight.Kind);
        const string operatorLineId = "U11111111111111111111111111111111";
        var cancelVerification = new VerificationCommand(command.ApplicationId, 1, VerificationItem.PublicPhoneCallback,
            false, "verification-cancel", 0);
        fixture.Store.BeforeUpdate = () =>
        {
            fixture.Store.BeforeUpdate = null;
            var cancelled = fixture.Verifier.SetVerificationAsync(cancelVerification, fixture.OperatorContactId, operatorLineId,
                CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(VerificationResultKind.Applied, cancelled.Kind);
        };

        var rejected = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.ChecklistIncomplete, rejected.Kind);
        Assert.Equal(ApplicationStatus.UnderReview, fixture.Store.Current.Status);
        Assert.Equal(0, fixture.Store.SuccessfulUpdates);
        Assert.Equal(0, fixture.Provisioning.CreateCount);

        var restoreVerification = cancelVerification with { Verified = true, WebhookEventId = "verification-restore", ExpectedItemRevision = 1 };
        var restored = await fixture.Verifier.SetVerificationAsync(restoreVerification, fixture.OperatorContactId, operatorLineId,
            CancellationToken.None);
        Assert.Equal(VerificationResultKind.Applied, restored.Kind);
        var retried = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);
        Assert.Equal(ReviewResultKind.Applied, retried.Kind);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(1, fixture.Provisioning.CreateCount);
    }

    /// <summary>F8 不允許的候選不得讀案件、嘗試 CAS 或看到已存在的申請資料。</summary>
    [Fact]
    public async Task Review_ByNonOperator_Rejected()
    {
        var fixture = new Fixture(operatorAllowed: false);

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Forbidden, result.Kind);
        Assert.Equal(0, fixture.Store.ReadCount);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>補件使內容版本成為 2，先前版本 1 的卡片即使持有人仍有 F8 權限也不能更新或配發。</summary>
    [Fact]
    public async Task Review_StaleVersion_Rejected()
    {
        var fixture = new Fixture(checklistComplete: true, reviewVersion: 2, rowVersion: "v2");

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.StaleVersion, result.Kind);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
        Assert.Equal(ApplicationStatus.UnderReview, fixture.Store.Current.Status);
    }

    /// <summary>核驗更新後資料列版本可變動，原卡內容版本相符時仍以目前資料列版本原子核准。</summary>
    [Fact]
    public async Task Review_ChecklistRowVersionChange_ExistingCardCanApprove()
    {
        var fixture = new Fixture(checklistComplete: true, rowVersion: "v9");
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        ReviewResult result = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Applied, result.Kind);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(1, fixture.Store.Current.ReviewVersion);
    }

    /// <summary>
    /// 在決定首次條件寫入前插入同版核驗操作，原核准或駁回應以重新授權後的權威清單續作。
    /// 只保存一次決定，且不得用原卡的清單覆蓋較晚的核驗稽核。
    /// </summary>
    [Theory]
    [InlineData(ReviewDecision.Approve)]
    [InlineData(ReviewDecision.Reject)]
    public async Task Review_SameContentVerificationRace_UsesCurrentAudit(ReviewDecision decision)
    {
        var fixture = new Fixture(checklistComplete: true);
        const string operatorLineId = "U11111111111111111111111111111111";
        var command = new ReviewCommand(fixture.Application.Id, 1, decision,
            decision == ReviewDecision.Reject ? "資料不符" : null);
        var clear = new VerificationCommand(command.ApplicationId, 1, VerificationItem.PublicPhoneCallback,
            false, "other-event-clear", 0);
        fixture.Store.BeforeUpdate = () =>
        {
            fixture.Store.BeforeUpdate = null;
            var cleared = fixture.Verifier.SetVerificationAsync(clear, fixture.OperatorContactId, operatorLineId,
                CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(VerificationResultKind.Applied, cleared.Kind);
            if (decision == ReviewDecision.Approve)
            {
                var restore = clear with { Verified = true, WebhookEventId = "other-event-restore", ExpectedItemRevision = 1 };
                var restored = fixture.Verifier.SetVerificationAsync(restore, fixture.OperatorContactId, operatorLineId,
                    CancellationToken.None).GetAwaiter().GetResult();
                Assert.Equal(VerificationResultKind.Applied, restored.Kind);
            }
        };

        var result = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        bool approved = decision == ReviewDecision.Approve;
        Assert.Equal(ReviewResultKind.Applied, result.Kind);
        Assert.Equal(!approved, result.RejectionConfirmed);
        Assert.Equal(2, fixture.Store.UpdateCount);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(approved ? 1 : 0, fixture.Provisioning.CreateCount);
        Assert.Equal(1, fixture.Store.Current.ReviewVersion);
        Assert.Equal(approved ? ApplicationStatus.Approved : ApplicationStatus.Rejected, fixture.Store.Current.Status);
        Assert.Equal(approved, fixture.Store.Current.VerificationChecklist.PublicPhoneCallbackVerified);
        Assert.Equal(approved ? "other-event-restore" : "other-event-clear",
            fixture.Store.Current.VerificationChecklist.CallbackAudit?.EventId);
    }

    /// <summary>送出成功但讀回為另一位審核者或另一時刻，拒絕從該快照申請教會帳戶。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Review_MismatchedCommitAudit_DoesNotProvision(bool replaceReviewer)
    {
        var fixture = new Fixture(checklistComplete: true);
        fixture.Store.ReadCommittedReview = mutation => replaceReviewer
            ? mutation with { ReviewerContactId = Guid.NewGuid() }
            : mutation with { ReviewedAtUtc = mutation.ReviewedAtUtc.AddSeconds(1) };
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None));

        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>模擬同一 CAS 的 detached 讀回。僅清單旗標及核驗稽核皆完整相符時可確認決定或配發。</summary>
    [Theory]
    [InlineData(ReviewDecision.Approve, "同值")]
    [InlineData(ReviewDecision.Reject, "同值")]
    [InlineData(ReviewDecision.Approve, "事件不同")]
    [InlineData(ReviewDecision.Approve, "稽核缺失")]
    [InlineData(ReviewDecision.Reject, "時間不同")]
    [InlineData(ReviewDecision.Reject, "旗標不同")]
    public async Task Review_CommittedChecklistMustMatchSnapshot(ReviewDecision decision, string readback)
    {
        const string operatorLineId = "U11111111111111111111111111111111";
        var audit = new VerificationAudit("line-review-verified", 1, operatorLineId, ReviewTime);
        var checklist = new VerificationChecklist(true, true, true, callbackAudit: audit);
        var fixture = new Fixture(verificationChecklist: checklist);
        var returnedAudit = readback == "稽核缺失" ? null : new VerificationAudit(
            readback == "事件不同" ? "line-different-event" : audit.EventId, audit.Revision, operatorLineId,
            readback == "時間不同" ? audit.RecordedAtUtc.AddSeconds(1) : audit.RecordedAtUtc);
        fixture.Store.ReadCommittedReview = mutation => mutation with
        {
            Checklist = new VerificationChecklist(true, true, readback != "旗標不同", callbackAudit: returnedAudit)
        };
        var command = new ReviewCommand(fixture.Application.Id, 1, decision,
            decision == ReviewDecision.Reject ? "資料不符" : null);

        if (readback == "同值")
        {
            ReviewResult result = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);
            Assert.Equal(ReviewResultKind.Applied, result.Kind);
            Assert.Equal(decision == ReviewDecision.Reject, result.RejectionConfirmed);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None));
        }

        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(readback == "同值" && decision == ReviewDecision.Approve ? 1 : 0, fixture.Provisioning.CreateCount);
    }

    /// <summary>舊資料缺審核內容版本時無法可靠核對建卡狀態，拒絕寫入與配發。</summary>
    [Fact]
    public async Task Review_MissingContentVersion_RejectsWithoutWrite()
    {
        var fixture = new Fixture(checklistComplete: true, reviewVersion: null);
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        ReviewResult result = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Invalid, result.Kind);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>同一個已核准案件重送必須回既有結果，並可安全重試唯一 account 的確認。</summary>
    [Fact]
    public async Task Review_SameApplicationTwice_ProcessedOnce()
    {
        var fixture = new Fixture(checklistComplete: true);
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        ReviewResult first = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);
        ReviewResult retry = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Applied, first.Kind);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, retry.Kind);
        Assert.Equal(first.TenantAccountId, retry.TenantAccountId);
        Assert.Equal(1, fixture.Store.UpdateCount);
        Assert.Equal(1, fixture.Provisioning.CreateCount);
        Assert.Equal(ApplicationStatus.Approved, fixture.Store.Current.Status);
        Assert.Equal(fixture.OperatorContactId, fixture.Store.Current.ReviewerContactId);
        Assert.Equal(ReviewTime, fixture.Store.Current.ReviewedAtUtc);
        Assert.Null(fixture.Store.Current.RejectionReason);
    }

    /// <summary>駁回可保留未完成核驗，但需保存核定原因、審核者與 UTC 時間並以案件 ID 關閉重複申請 guard。</summary>
    [Fact]
    public async Task Review_Reject_RecordsReasonAndClosesOpenGuard()
    {
        var fixture = new Fixture();

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Reject,
                "資料不符"), fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Applied, result.Kind);
        Assert.Equal(ApplicationStatus.Rejected, fixture.Store.Current.Status);
        Assert.Equal("資料不符", fixture.Store.Current.RejectionReason);
        Assert.Equal(fixture.OperatorContactId, fixture.Store.Current.ReviewerContactId);
        Assert.Equal(ReviewTime, fixture.Store.Current.ReviewedAtUtc);
        Assert.Equal("case:GS-2026-0001", fixture.Store.Current.OpenGuard.Value);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>注入與當次駁回不同的理由或審核時間。即使 CAS 回成功，也不得確認該次駁回。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Review_RejectionReadbackMismatch_FailsClosed(bool differentReason)
    {
        var fixture = new Fixture();
        fixture.Store.ReadCommittedReview = mutation => differentReason
            ? mutation with { RejectionReason = "資格不符" }
            : mutation with { ReviewedAtUtc = mutation.ReviewedAtUtc.AddSeconds(1) };
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Reject, "資料不符");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None));

        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>已駁回案件只允許相符的原審核人及理由取得續作確認，重播不重寫案件。</summary>
    [Theory]
    [InlineData(true, "資料不符", true)]
    [InlineData(false, "資料不符", false)]
    [InlineData(true, "資格不符", false)]
    public async Task Review_RejectionReplay_ConfirmsOnlyMatchingDecision(bool sameReviewer, string reason, bool expected)
    {
        var fixture = new Fixture(initialStatus: ApplicationStatus.Rejected, includeReviewAudit: true);
        Guid reviewer = sameReviewer ? fixture.OperatorContactId : Guid.NewGuid();
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Reject, reason);

        var preflight = await fixture.Service.ValidateAsync(command, reviewer, CancellationToken.None);
        var decision = await fixture.Service.DecideAsync(command, reviewer, CancellationToken.None);

        Assert.False(preflight.RejectionConfirmed);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, decision.Kind);
        Assert.Equal(expected, decision.RejectionConfirmed);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>Approved 列欠缺審核者或 UTC 時間時不視為可恢復的合法配發狀態。</summary>
    [Fact]
    public async Task Review_ApprovedWithoutAudit_IsInvalid()
    {
        var fixture = new Fixture(initialStatus: ApplicationStatus.Approved, checklistComplete: true);

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null),
            fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.Invalid, result.Kind);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>對已核准案件收到駁回重播不應執行核准的 tenant provisioning 副作用。</summary>
    [Fact]
    public async Task Review_RejectAgainstApproved_DoesNotEnsureTenant()
    {
        var fixture = new Fixture(initialStatus: ApplicationStatus.Approved, checklistComplete: true,
            includeReviewAudit: true);

        ReviewResult result = await fixture.Service.DecideAsync(
            new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Reject,
                "資料不符"), fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.AlreadyProcessed, result.Kind);
        Assert.Null(result.TenantAccountId);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>已駁回案件收到核准重播時維持原駁回與理由，不得恢復成核准或配發教會帳戶。</summary>
    [Fact]
    public async Task Review_ApproveAgainstRejected_DoesNotEnsureTenantOrChangeDecision()
    {
        var fixture = new Fixture(initialStatus: ApplicationStatus.Rejected, includeReviewAudit: true);
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        ReviewResult first = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);
        ReviewResult retry = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.AlreadyProcessed, first.Kind);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, retry.Kind);
        Assert.Null(first.TenantAccountId);
        Assert.Null(retry.TenantAccountId);
        Assert.Equal(ApplicationStatus.Rejected, fixture.Store.Current.Status);
        Assert.Equal("資料不符", fixture.Store.Current.RejectionReason);
        Assert.Equal(0, fixture.Store.UpdateCount);
        Assert.Equal(0, fixture.Provisioning.CreateCount);
    }

    /// <summary>Approved CAS 後配發暫時失敗，重播同一案件 ID 必須能恢復且不再更新審核列。</summary>
    [Fact]
    public async Task Review_ProvisioningFault_RetryEnsuresSameTenant()
    {
        var fixture = new Fixture(checklistComplete: true);
        fixture.Provisioning.FailNext();
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);

        await Assert.ThrowsAsync<IOException>(() =>
            fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None));
        Assert.Equal(ApplicationStatus.Approved, fixture.Store.Current.Status);

        ReviewResult retry = await fixture.Service.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None);

        Assert.Equal(ReviewResultKind.AlreadyProcessed, retry.Kind);
        Assert.NotEqual(Guid.Empty, retry.TenantAccountId);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(1, fixture.Store.Current.ReviewVersion);
        Assert.Equal(1, fixture.Provisioning.CreateCount);
    }

    /// <summary>注入核准已提交但配發中斷。另一位已授權營運者或內容不同的核准只能讀到已處理，原決定才能接續配發。</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "資料不符")]
    public async Task Review_ProvisioningFault_MismatchedReplayCannotResume(bool differentOperator, string? reason)
    {
        var fixture = new Fixture(checklistComplete: true);
        fixture.Provisioning.FailNext();
        Guid reviewer = fixture.OperatorContactId;
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);
        await Assert.ThrowsAsync<IOException>(() =>
            fixture.Service.DecideAsync(command, reviewer, CancellationToken.None));

        ReviewResult ignored = await fixture.Service.DecideAsync(command with { RejectionReason = reason },
            differentOperator ? Guid.NewGuid() : reviewer, CancellationToken.None);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, ignored.Kind);
        Assert.Null(ignored.TenantAccountId);
        Assert.Equal(0, fixture.Provisioning.CreateCount);

        ReviewResult original = await fixture.Service.DecideAsync(command, reviewer, CancellationToken.None);
        Assert.Equal(ReviewResultKind.AlreadyProcessed, original.Kind);
        Assert.NotNull(original.TenantAccountId);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(1, fixture.Provisioning.CreateCount);
    }

    /// <summary>Barrier 確認兩個 service 都讀完同一版本才競爭 CAS；輸家重讀已核准狀態並沿 application ID 確認同一 account。</summary>
    [Fact]
    public async Task Review_Approve_CreatesTenantOnce()
    {
        var fixture = new Fixture(checklistComplete: true);
        var first = fixture.CreateService();
        var second = fixture.CreateService();
        var command = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);
        using var bothAtCompareAndSwap = new Barrier(2);
        fixture.Store.BeforeUpdate = () => Assert.True(
            bothAtCompareAndSwap.SignalAndWait(TimeSpan.FromSeconds(10)));

        ReviewResult[] results = await Task.WhenAll(
            Task.Run(() => first.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None)),
            Task.Run(() => second.DecideAsync(command, fixture.OperatorContactId, CancellationToken.None)));

        Assert.Single(results, result => result.Kind == ReviewResultKind.Applied);
        Assert.Single(results, result => result.Kind == ReviewResultKind.AlreadyProcessed);
        Assert.All(results, result => Assert.Equal(results[0].TenantAccountId, result.TenantAccountId));
        Assert.Equal(2, fixture.Store.UpdateCount);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        Assert.Equal(1, fixture.Store.Current.ReviewVersion);
        Assert.Equal(1, fixture.Provisioning.CreateCount);
        Assert.Equal(1, fixture.Provisioning.UniqueAccounts);
        Assert.Equal(ApplicationStatus.Approved, fixture.Store.Current.Status);
    }

    /// <summary>核准與駁回都讀到同一待審版後競爭 CAS；唯一勝者決定終態，輸家的相反動作不得執行或配發。</summary>
    [Fact]
    public async Task Review_ApproveAndRejectCompete_OnlyCasWinnerDeterminesFinalState()
    {
        var fixture = new Fixture(checklistComplete: true);
        var approver = fixture.CreateService();
        var rejecter = fixture.CreateService();
        var approve = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Approve, null);
        var reject = new ReviewCommand(fixture.Application.Id, 1, ReviewDecision.Reject, "資料不符");
        using var bothAtCompareAndSwap = new Barrier(2);
        fixture.Store.BeforeUpdate = () => Assert.True(
            bothAtCompareAndSwap.SignalAndWait(TimeSpan.FromSeconds(10)));

        Task<ReviewResult> approveTask = Task.Run(() =>
            approver.DecideAsync(approve, fixture.OperatorContactId, CancellationToken.None));
        Task<ReviewResult> rejectTask = Task.Run(() =>
            rejecter.DecideAsync(reject, fixture.OperatorContactId, CancellationToken.None));
        ReviewResult[] results = await Task.WhenAll(approveTask, rejectTask);

        Assert.Single(results, result => result.Kind == ReviewResultKind.Applied);
        Assert.Single(results, result => result.Kind == ReviewResultKind.AlreadyProcessed);
        Assert.Equal(2, fixture.Store.UpdateCount);
        Assert.Equal(1, fixture.Store.SuccessfulUpdates);
        if (fixture.Store.Current.Status == ApplicationStatus.Approved)
        {
            Assert.Equal(ReviewResultKind.Applied, results[0].Kind);
            Assert.Equal(ReviewResultKind.AlreadyProcessed, results[1].Kind);
            Assert.NotNull(results[0].TenantAccountId);
            Assert.Null(results[1].TenantAccountId);
            Assert.Null(fixture.Store.Current.RejectionReason);
            Assert.Equal(1, fixture.Provisioning.CreateCount);
            Assert.Equal(1, fixture.Provisioning.UniqueAccounts);
        }
        else
        {
            Assert.Equal(ApplicationStatus.Rejected, fixture.Store.Current.Status);
            Assert.Equal(ReviewResultKind.AlreadyProcessed, results[0].Kind);
            Assert.Equal(ReviewResultKind.Applied, results[1].Kind);
            Assert.Null(results[0].TenantAccountId);
            Assert.Null(results[1].TenantAccountId);
            Assert.Equal("資料不符", fixture.Store.Current.RejectionReason);
            Assert.Equal(0, fixture.Provisioning.CreateCount);
        }
    }

    /// <summary>F8 拒絕、偽造項目／事件序號及空事件 ID 都必須在任何核驗 CAS 前 fail closed。</summary>
    [Fact]
    public async Task Verification_InvalidOrUnauthorizedCandidate_DoesNotWrite()
    {
        var fixture = new Fixture();
        var unauthorizedFixture = new Fixture(operatorAllowed: false);
        string eventId = "line-event";
        var valid = new VerificationCommand(fixture.Application.Id, 1, VerificationItem.IdentityAndName, true, eventId, 0);

        VerificationResult unauthorized = await unauthorizedFixture.Verifier.SetVerificationAsync(
            valid with { ApplicationId = unauthorizedFixture.Application.Id },
            unauthorizedFixture.OperatorContactId, "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult forgedItem = await fixture.Verifier.SetVerificationAsync(
            valid with { Item = (VerificationItem)999 }, fixture.OperatorContactId,
            "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult forgedRevision = await fixture.Verifier.SetVerificationAsync(
            valid with { ExpectedItemRevision = -1 }, fixture.OperatorContactId,
            "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult malformedEvent = await fixture.Verifier.SetVerificationAsync(
            valid with { WebhookEventId = "bad event" }, fixture.OperatorContactId,
            "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult missingEvent = await fixture.Verifier.SetVerificationAsync(
            valid with { WebhookEventId = "" }, fixture.OperatorContactId,
            "U11111111111111111111111111111111", CancellationToken.None);

        Assert.Equal(VerificationResultKind.Forbidden, unauthorized.Kind);
        Assert.Equal(VerificationResultKind.Invalid, forgedItem.Kind);
        Assert.Equal(VerificationResultKind.Invalid, forgedRevision.Kind);
        Assert.Equal(VerificationResultKind.Invalid, malformedEvent.Kind);
        Assert.Equal(VerificationResultKind.Invalid, missingEvent.Kind);
        Assert.Equal(0, fixture.Store.VerificationUpdateCount);
        Assert.Equal(0, unauthorizedFixture.Store.ReadCount);
    }

    /// <summary>同一 LINE 事件 ID 在案件 CAS 已提交後重播只回既有結果，不再次反轉 checklist。</summary>
    [Fact]
    public async Task Verification_SameEventReplayAfterCas_ReturnsAlreadyProcessed()
    {
        var fixture = new Fixture();
        var command = new VerificationCommand(fixture.Application.Id, 1,
            VerificationItem.IdentityAndName, true, "line-identity", 0);

        VerificationResult first = await fixture.Verifier.SetVerificationAsync(command,
            fixture.OperatorContactId, "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult replay = await fixture.Verifier.SetVerificationAsync(command,
            fixture.OperatorContactId, "U11111111111111111111111111111111", CancellationToken.None);

        Assert.Equal(VerificationResultKind.Applied, first.Kind);
        Assert.Equal(VerificationResultKind.AlreadyProcessed, replay.Kind);
        Assert.True(fixture.Store.Current.VerificationChecklist.IdentityAndNameVerified);
        Assert.Equal(command.WebhookEventId, fixture.Store.Current.VerificationChecklist.IdentityAudit!.EventId);
        Assert.Equal(1, fixture.Store.SuccessfulVerificationUpdates);
        Assert.Equal(1, fixture.Store.VerificationUpdateCount);
    }

    /// <summary>案件 CAS 中斷時原事件可重試。另一次設定相同目標不會再寫入。</summary>
    [Fact]
    public async Task Verification_CasInterrupted_SameEventRecoversAndSameTargetIsIdempotent()
    {
        var fixture = new Fixture();
        var command = new VerificationCommand(fixture.Application.Id, 1,
            VerificationItem.IdentityAndName, true, "line-identity", 0);
        int failBeforeCommit = 1;
        fixture.Store.BeforeVerificationUpdate = () =>
        {
            if (Interlocked.Exchange(ref failBeforeCommit, 0) == 1)
                throw new IOException("synthetic verification CAS interruption");
        };

        await Assert.ThrowsAsync<IOException>(() => fixture.Verifier.SetVerificationAsync(command,
            fixture.OperatorContactId, "U11111111111111111111111111111111", CancellationToken.None));
        VerificationResult recovered = await fixture.Verifier.SetVerificationAsync(command,
            fixture.OperatorContactId, "U11111111111111111111111111111111", CancellationToken.None);
        VerificationResult differentEvent = await fixture.Verifier.SetVerificationAsync(
            command with { WebhookEventId = "line-other" }, fixture.OperatorContactId,
            "U11111111111111111111111111111111", CancellationToken.None);

        Assert.Equal(VerificationResultKind.Applied, recovered.Kind);
        Assert.Equal(VerificationResultKind.AlreadyProcessed, differentEvent.Kind);
        Assert.True(fixture.Store.Current.VerificationChecklist.IdentityAndNameVerified);
        Assert.Equal(command.WebhookEventId, fixture.Store.Current.VerificationChecklist.IdentityAudit!.EventId);
        Assert.Equal(1, fixture.Store.SuccessfulVerificationUpdates);
    }

    /// <summary>指定明確狀態可依序核驗和取消，舊案件版本無法覆寫結果。</summary>
    [Fact]
    public async Task Verification_SetAndClear_RequireCurrentReviewVersion()
    {
        var fixture = new Fixture();
        const string operatorId = "U11111111111111111111111111111111";
        var command = new VerificationCommand(fixture.Application.Id, 1, VerificationItem.IdentityAndName, true, "line-set", 0);
        Assert.Equal(VerificationResultKind.Applied,
            (await fixture.Verifier.SetVerificationAsync(command, fixture.OperatorContactId, operatorId, CancellationToken.None)).Kind);
        var clear = command with { Verified = false, WebhookEventId = "line-clear", ExpectedItemRevision = 1 };
        Assert.Equal(VerificationResultKind.StaleVersion,
            (await fixture.Verifier.SetVerificationAsync(clear with { ExpectedReviewVersion = 2 },
                fixture.OperatorContactId, operatorId, CancellationToken.None)).Kind);
        Assert.Equal(VerificationResultKind.Applied,
            (await fixture.Verifier.SetVerificationAsync(clear, fixture.OperatorContactId, operatorId, CancellationToken.None)).Kind);
        Assert.False(fixture.Store.Current.VerificationChecklist.IdentityAndNameVerified);
        Assert.Equal("line-clear", fixture.Store.Current.VerificationChecklist.IdentityAudit!.EventId);
        Assert.Equal(2, fixture.Store.SuccessfulVerificationUpdates);
    }

    /// <summary>另一事件已取消核驗後，重建服務仍拒絕舊按鈕再次改變同一項。</summary>
    [Fact]
    public async Task Verification_SupersededAction_DoesNotModifyCurrentChecklist()
    {
        var fixture = new Fixture();
        const string operatorId = "U11111111111111111111111111111111";
        var set = new VerificationCommand(fixture.Application.Id, 1, VerificationItem.IdentityAndName, true, "line-original", 0);
        var clear = set with { Verified = false, WebhookEventId = "line-cancel", ExpectedItemRevision = 1 };
        Assert.Equal(VerificationResultKind.Applied,
            (await fixture.Verifier.SetVerificationAsync(set, fixture.OperatorContactId, operatorId, CancellationToken.None)).Kind);
        Assert.Equal(VerificationResultKind.Applied,
            (await fixture.Verifier.SetVerificationAsync(clear, fixture.OperatorContactId, operatorId, CancellationToken.None)).Kind);

        var result = await fixture.CreateVerifier().SetVerificationAsync(set,
            fixture.OperatorContactId, operatorId, CancellationToken.None);

        Assert.Equal(VerificationResultKind.StaleVersion, result.Kind);
        Assert.False(fixture.Store.Current.VerificationChecklist.IdentityAndNameVerified);
        Assert.Equal(2, fixture.Store.SuccessfulVerificationUpdates);
    }

    /// <summary>兩個不同核驗項目同時 CAS 時，輸家重讀權威清單後保存自己的明確目標。</summary>
    [Fact]
    public async Task Verification_ConcurrentDifferentItems_PreservesBothUpdates()
    {
        var fixture = new Fixture();
        var first = fixture.CreateVerifier();
        var second = fixture.CreateVerifier();
        var identity = new VerificationCommand(fixture.Application.Id, 1,
            VerificationItem.IdentityAndName, true, "line-identity", 0);
        var callback = new VerificationCommand(fixture.Application.Id, 1,
            VerificationItem.PublicPhoneCallback, true, "line-callback", 0);
        using var bothAtCompareAndSwap = new Barrier(2);
        int firstAttempts = 0;
        fixture.Store.BeforeVerificationUpdate = () =>
        {
            if (Interlocked.Increment(ref firstAttempts) <= 2)
                Assert.True(bothAtCompareAndSwap.SignalAndWait(TimeSpan.FromSeconds(10)));
        };

        VerificationResult[] results = await Task.WhenAll(
            Task.Run(() => first.SetVerificationAsync(identity, fixture.OperatorContactId,
                "U11111111111111111111111111111111", CancellationToken.None)),
            Task.Run(() => second.SetVerificationAsync(callback, fixture.OperatorContactId,
                "U11111111111111111111111111111111", CancellationToken.None)));

        Assert.All(results, result => Assert.Equal(VerificationResultKind.Applied, result.Kind));
        Assert.True(fixture.Store.Current.VerificationChecklist.IdentityAndNameVerified);
        Assert.True(fixture.Store.Current.VerificationChecklist.PublicPhoneCallbackVerified);
        Assert.Equal(1, fixture.Store.Current.VerificationChecklist.IdentityAudit!.Revision);
        Assert.Equal(1, fixture.Store.Current.VerificationChecklist.CallbackAudit!.Revision);
        Assert.Equal(2, fixture.Store.SuccessfulVerificationUpdates);
    }

    /// <summary>每個 service 使用固定產品與平台租戶；fixture 隔離單案所有可變狀態。</summary>
    private sealed class Fixture
    {
        private static readonly Guid PlatformTenant = Guid.NewGuid();
        /// <summary>建立合成申請及當案擁有的替身。可注入原始核驗清單以核對決定前後的稽核資料。</summary>
        internal Fixture(bool operatorAllowed = true, ApplicationStatus initialStatus = ApplicationStatus.UnderReview,
            bool checklistComplete = false, bool includeReviewAudit = false, int? reviewVersion = 1,
            string? rowVersion = null, VerificationChecklist? verificationChecklist = null)
        {
            OperatorContactId = Guid.NewGuid();
            var checklist = verificationChecklist ?? new VerificationChecklist(checklistComplete, checklistComplete, checklistComplete);
            Guid? reviewerContactId = includeReviewAudit ? OperatorContactId : null;
            DateTimeOffset? reviewedAtUtc = includeReviewAudit ? Now : null;
            string? rejectionReason = includeReviewAudit && initialStatus == ApplicationStatus.Rejected ? "資料不符" : null;
            string version = rowVersion ?? (includeReviewAudit ? "v2" : "v1");
            Application = new TenantApplication(Guid.NewGuid(), Product, Guid.NewGuid(), "GS-2026-0001",
                "合成教會", null, null, "12345678", null, "合成聯絡人", "0900000000", null,
                "U11111111111111111111111111111111", initialStatus,
                checklist, new ApplicationConsent("v1", Now.UtcDateTime),
                OpenGuard.Create(initialStatus, "GS-2026-0001", "12345678", null), version,
                reviewerContactId, reviewedAtUtc, rejectionReason, reviewVersion);
            Store = new AtomicReviewStore(Application);
            Provisioning = new IdempotentTenantProvisioning();
            Roster = new FakeOperatorRoster(operatorAllowed);
            Service = CreateService();
            Verifier = CreateVerifier();
        }

        private const string Product = "GoodShepherd2";
        internal Guid OperatorContactId { get; }
        internal TenantApplication Application { get; }
        internal AtomicReviewStore Store { get; }
        internal IdempotentTenantProvisioning Provisioning { get; }
        internal FakeOperatorRoster Roster { get; }
        internal ReviewService Service { get; }
        internal VerificationService Verifier { get; }

        internal ReviewService CreateService() =>
            new(Store, Roster, Provisioning, new FixedClock(), Product);

        internal VerificationService CreateVerifier() =>
            new(Store, Roster, new FixedClock(), Product);
    }

    /// <summary>固定 UTC 時鐘，不建立 timer 或共享狀態。</summary>
    private sealed class FixedClock : IOnboardingClock
    {
        public DateTime UtcNow => Now.UtcDateTime;
    }

    /// <summary>只替代 F8 授權邊界，ReviewService 仍執行案件、版本與決定規則。</summary>
    private sealed class FakeOperatorRoster(bool allowed) : IReviewOperatorRoster
    {
        public Task<bool> IsOperatorAsync(Guid contactId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(allowed && contactId != Guid.Empty);
        }
    }

    /// <summary>以單一鎖模擬資料庫 RowVersion compare-and-swap；正式唯一性必須由 Dataverse 負責。</summary>
    private sealed class AtomicReviewStore(TenantApplication application) : IReviewStore
    {
        private readonly object gate = new();
        private TenantApplication current = application;
        private int reads;
        private int updates;
        private int successfulUpdates;
        private int verificationUpdates;
        private int successfulVerificationUpdates;
        internal Action? BeforeUpdate { get; set; }
        /// <summary>注入儲存回覆成功、卻回讀不同審核稽核的故障。</summary>
        internal Func<ReviewMutation, ReviewMutation>? ReadCommittedReview { get; set; }
        internal Action? BeforeVerificationUpdate { get; set; }

        public int ReadCount => Volatile.Read(ref reads);
        public int UpdateCount => Volatile.Read(ref updates);
        public int SuccessfulUpdates => Volatile.Read(ref successfulUpdates);
        public int VerificationUpdateCount => Volatile.Read(ref verificationUpdates);
        public int SuccessfulVerificationUpdates => Volatile.Read(ref successfulVerificationUpdates);
        public TenantApplication Current { get { lock (gate) return current; } }

        public Task<TenantApplication?> FindByIdAsync(string product, Guid applicationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref reads);
            lock (gate)
                return Task.FromResult<TenantApplication?>(current.Product == product && current.Id == applicationId ? current : null);
        }

        public Task<bool> TryUpdateReviewAsync(ReviewMutation mutation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref updates);
            BeforeUpdate?.Invoke();
            lock (gate)
            {
                if (current.Id != mutation.ApplicationId || current.Version != mutation.ExpectedVersion ||
                    current.Status != mutation.ExpectedStatus) return Task.FromResult(false);
                current = current.WithReview(ReadCommittedReview?.Invoke(mutation) ?? mutation, NextRowVersion());
                Interlocked.Increment(ref successfulUpdates);
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryUpdateVerificationAsync(VerificationMutation mutation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref verificationUpdates);
            BeforeVerificationUpdate?.Invoke();
            lock (gate)
            {
                if (current.Id != mutation.ApplicationId || current.Version != mutation.ExpectedVersion ||
                    current.ReviewVersion != mutation.ExpectedReviewVersion ||
                    current.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview))
                    return Task.FromResult(false);
                current = new TenantApplication(current.Id, current.Product, current.CorrelationId, current.CaseNumber,
                    current.OrganizationName, current.OrganizationAddress, current.EstimatedMemberCount, current.TaxId,
                    current.RegistrationNumber, current.ContactName, current.ContactPhone, current.ContactEmail,
                    current.ApplicantLineUserId, current.Status, mutation.Checklist, current.Consent, current.OpenGuard,
                    NextRowVersion(), current.ReviewerContactId, current.ReviewedAtUtc, current.RejectionReason,
                    current.ReviewVersion);
                Interlocked.Increment(ref successfulVerificationUpdates);
                return Task.FromResult(true);
            }
        }

        /// <summary>在持有資料列鎖期間產生下一個合成版本，兩種寫入共用同一累計值。</summary>
        private string NextRowVersion() =>
            "v" + (successfulUpdates + successfulVerificationUpdates + 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>以 application ID 作唯一鍵，並行 Ensure 對同一案件只配置一個 account identity。</summary>
    private sealed class IdempotentTenantProvisioning : ITenantProvisioning
    {
        private readonly ConcurrentDictionary<Guid, Lazy<Guid>> accounts = new();
        private int createCount;
        private int failNext;
        public int CreateCount => Volatile.Read(ref createCount);
        public int UniqueAccounts => accounts.Count;

        internal void FailNext() => Interlocked.Exchange(ref failNext, 1);

        public Task<Guid> EnsureTenantAsync(TenantApplication application, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref failNext, 0) == 1) throw new IOException("synthetic provisioning fault");
            Lazy<Guid> account = accounts.GetOrAdd(application.Id, _ =>
                new Lazy<Guid>(() =>
                {
                    Interlocked.Increment(ref createCount);
                    return Guid.NewGuid();
                }, LazyThreadSafetyMode.ExecutionAndPublication));
            return Task.FromResult(account.Value);
        }
    }
}
