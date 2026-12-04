/*
 * 檔案整體說明
 *
 * 目的與定位：驗證好牧人 2.0 G1-1 可獨立於申請欄位裁定的 Core 值契約，涵蓋申請狀態、
 * 必須具版本與 UTC 時間的個資同意紀錄，以及由 G1-2 負責勾選的空白核驗清單。
 *
 * 主要流程：以純值建構及無外部依賴的斷言，驗證允許狀態集合、未核驗起始狀態、三項
 * 核驗完成條件、啟用後核准稽核讀回，以及非法同意版本／時間的拒絕。沒有故障注入的外部依賴，失敗案例由
 * 無效輸入直接觸發，斷言例外或規則結果。
 *
 * 使用邊界與維護：本檔不連 D365、LINE 或資料庫，不建立背景工作、快取、session 或
 * IDisposable 資源；所有候選值僅存在於單一測試案例。這些離線純值測試不代表 D365
 * 實機欄位讀回或跨程序替代鍵驗證。
 */
using System;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Onboarding;

/// <summary>保護 onboarding 狀態、同意時間語意與核驗清單起始值。</summary>
public sealed class OnboardingValueTests
{
    /// <summary>申請狀態保留規劃書列出的七個生命週期值。</summary>
    [Fact]
    public void ApplicationStatus_ContainsAllPlannedLifecycleValues()
    {
#if NETFRAMEWORK
        var statuses = (ApplicationStatus[])Enum.GetValues(typeof(ApplicationStatus));
#else
        var statuses = Enum.GetValues<ApplicationStatus>();
#endif

        Assert.Equal(7, statuses.Length);
        Assert.Contains(ApplicationStatus.Draft, statuses);
        Assert.Contains(ApplicationStatus.Submitted, statuses);
        Assert.Contains(ApplicationStatus.UnderReview, statuses);
        Assert.Contains(ApplicationStatus.Approved, statuses);
        Assert.Contains(ApplicationStatus.Rejected, statuses);
        Assert.Contains(ApplicationStatus.Withdrawn, statuses);
        Assert.Contains(ApplicationStatus.Activated, statuses);
    }

    /// <summary>新申請的三項 GS-D14 核驗初始為空，且缺少任一項都不能視為完整。</summary>
    [Fact]
    public void VerificationChecklist_StartsEmpty_AndRequiresEveryItem()
    {
        var empty = new VerificationChecklist();
        var allComplete = new VerificationChecklist(true, true, true);

        Assert.False(empty.IsComplete);
        Assert.All(empty.Items, Assert.False);
        Assert.True(allComplete.IsComplete);
        Assert.False(new VerificationChecklist(true, false, true).IsComplete);
    }

    /// <summary>已啟用案件的資料讀回保留核准人與 UTC 時間，駁回原因仍只屬於已駁回案件。</summary>
    [Fact]
    public void ActivatedApplication_ReadbackPreservesApprovalAudit()
    {
        var consentTime = new DateTime(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);
        var reviewedAt = new DateTimeOffset(consentTime.AddHours(1));
        Guid reviewer = Guid.NewGuid();
        const string caseNumber = "GS2-TEST-ACTIVATED";
        const string taxId = "12345678";

        TenantApplication application = Readback(null);
        Assert.Equal(ApplicationStatus.Activated, application.Status);
        Assert.Equal(reviewer, application.ReviewerContactId);
        Assert.Equal(reviewedAt, application.ReviewedAtUtc);
        Assert.Throws<ArgumentException>(() => Readback("固定駁回原因"));

        TenantApplication Readback(string? reason) => new(Guid.NewGuid(), "GoodShepherd2", Guid.NewGuid(),
            caseNumber, "合成教會", null, null, taxId, null, "合成聯絡人", "0000000000", null, "U_synthetic",
            ApplicationStatus.Activated, new VerificationChecklist(true, true, true), new ApplicationConsent("v1", consentTime),
            OpenGuard.Create(ApplicationStatus.Activated, caseNumber, taxId, null), "2", reviewer, reviewedAt, reason, 1);
    }

    /// <summary>同意版本不可空白，時間必須為 UTC，避免以伺服器本地時區誤記同意時間。</summary>
    [Fact]
    public void ApplicationConsent_RequiresVersionAndUtcTimestamp()
    {
        var acceptedOnUtc = new DateTime(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);

        var consent = new ApplicationConsent("v1", acceptedOnUtc);

        Assert.Equal("v1", consent.Version);
        Assert.Equal(acceptedOnUtc, consent.AcceptedOnUtc);
        Assert.Throws<ArgumentException>(() => new ApplicationConsent(" ", acceptedOnUtc));
        Assert.Throws<ArgumentException>(() => new ApplicationConsent("v1", DateTime.SpecifyKind(acceptedOnUtc, DateTimeKind.Local)));
        Assert.Throws<ArgumentException>(() => new ApplicationConsent("v1", DateTime.SpecifyKind(acceptedOnUtc, DateTimeKind.Unspecified)));
    }
}
