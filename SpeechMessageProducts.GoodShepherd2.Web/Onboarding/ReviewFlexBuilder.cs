/*
 * 檔案整體說明
 * 目的與定位：把線 A 權威 TenantApplication、三個簽章核驗動作及 F9 最終決定組成單張初次審核 Flex。
 * 主要功能與流程：只接受待審案件、固定平台 account 和由伺服器提供的有界駁回原因；主體以 application 正式 ID 綁定，租戶指向 Host 固定 platform account，feature 使用 GoodShepherd2OnboardingFeatures.Review。卡片只顯示案件編號、組織名稱，不攜帶申請人姓名、電話、Email、LINE ID、地址或統編。
 * 信任與隔離：TenantApplication 必須由固定產品的服務端 store 讀取，platform account 不由 request 決定。ApprovalRequest 會複製並限制欄位與原因；F9 仍需持久化唯一事件、token hash、RowVersion 與已驗來源，這個 builder 不授權、不推播。
 * 資源與失敗：先完成本地核驗簽章，才讓 F9 建立持久審核單。F9 租約於回傳卡片前歸還，token 只在回傳的當次 Flex 中借給發送流程。呼叫者須等發送完成後丟棄，不能記錄、快取或以重新建單恢復未發送的卡片。
 * 驗證方式：ReviewFlexBuilderTests 以合成申請確認 subject identity、案件版本、固定平台用途、必要顯示欄位及個資未進入卡片；離線結果不代表 F5 發送或手機收件。
 */
using System;
using System.Collections.Generic;
using Line.Messaging;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>建立只含有限申請資訊的 F9 開通審核候選及 LINE Flex，由呼叫端決定發送時機。</summary>
internal static class ReviewFlexBuilder
{
    private const string SubjectEntity = "new_tenantapplication";

    /// <summary>
    /// 以同一權威快照建立初次審核卡。保留共用 F9 提供的最終決定動作，並在前方插入三個獨立核驗動作。
    /// 呼叫端須已查得營運名單，且須依 F9 原事件恢復規則處理建立後的發送中斷。
    /// </summary>
    internal static async Task<FlexMessage> CreateInitialAsync(TenantApplication application, Guid platformTenantId,
        IReadOnlyList<string> rejectionReasons, TimeSpan validFor, VerificationPostbackSigner signer,
        Func<ApprovalRequest, CancellationToken, Task<ApprovalCard>> issueCard, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(issueCard);
        var request = Build(application, platformTenantId, rejectionReasons, validFor);
        var verification = BuildVerificationButtons(application, signer);
        var approval = await issueCard(request, ct).ConfigureAwait(false);
        if (approval.Messages is not [FlexMessage { Contents: BubbleContainer { Footer: { } footer } } result])
            throw new InvalidOperationException("The initial approval did not provide its canonical Flex.");

        // F9 的 Messages 每次交付獨立圖形，這裡只改本次卡片，不會污染共用卡片或下次請求。
        for (int index = 0; index < verification.Contents.Count; index++)
            footer.Contents.Insert(index, verification.Contents[index]);
        return result;
    }

    /// <summary>以目前權威清單建三個簽章按鈕，各自帶明確的核驗目標及項目版次。</summary>
    internal static FlexMessage BuildChecklist(TenantApplication application, VerificationPostbackSigner signer)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(signer);
        if (application.Product != GoodShepherd2Product.Name || application.Version is null ||
            application.ReviewVersion is not > 0 ||
            application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview))
            throw new InvalidOperationException("Application is not ready for verification.");

        const string title = "開通資格核驗";
        var body = new BoxComponent(BoxLayout.Vertical);
        body.Contents.Add(new TextComponent(title) { Wrap = true });
        body.Contents.Add(new TextComponent(application.CaseNumber) { Wrap = true });
        return new FlexMessage(title)
        {
            Contents = new BubbleContainer { Body = body, Footer = BuildVerificationButtons(application, signer) }
        };
    }

    /// <summary>初次審核卡與後續核驗回覆使用同一組簽章動作。</summary>
    private static BoxComponent BuildVerificationButtons(TenantApplication application, VerificationPostbackSigner signer)
    {
        var footer = new BoxComponent(BoxLayout.Vertical);
        AddVerificationButton(footer, application, signer, VerificationItem.IdentityAndName, "統編或立案資料");
        AddVerificationButton(footer, application, signer, VerificationItem.PublicPhoneCallback, "公開電話回撥");
        AddVerificationButton(footer, application, signer, VerificationItem.AuthorizedRepresentative, "代表人聲明");
        return footer;
    }

    /// <summary>同一份權威清單供目標及版次使用，避免把舊目標簽到新版項目。</summary>
    private static void AddVerificationButton(BoxComponent footer, TenantApplication application,
        VerificationPostbackSigner signer, VerificationItem item, string label)
    {
        var checklist = application.VerificationChecklist;
        bool verified = checklist.IsVerified(item);
        string data = signer.Sign(new SignedVerificationAction(application.Id, application.ReviewVersion!.Value, item, !verified,
            checklist.GetRevision(item)));
        footer.Contents.Add(new ButtonComponent(new PostbackTemplateAction(
            verified ? $"取消{label}" : $"核驗{label}", data)));
    }

    /// <summary>以正式案件 ID 作 F9 業務事件識別，避免依顯示名稱合併不同申請。</summary>
    internal static ApprovalRequest Build(TenantApplication application, Guid platformTenantId,
        IReadOnlyList<string> rejectionReasons, TimeSpan validFor)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(rejectionReasons);
        if (application.Product != "GoodShepherd2" || platformTenantId == Guid.Empty || application.Id == Guid.Empty || application.Version is null ||
            application.ReviewVersion is not > 0 ||
            application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview))
            throw new InvalidOperationException("Application is not ready for review.");

        var fields = new List<KeyValuePair<string, string>>(2)
        {
            new("案件編號", application.CaseNumber),
            new("申請組織", application.OrganizationName)
        };
        return new ApprovalRequest(VerificationEventType.CreateReview(application.ReviewVersion.Value), platformTenantId, SubjectEntity, application.Id,
            "好牧人開通審核", fields, rejectionReasons, validFor, GoodShepherd2OnboardingFeatures.Review);
    }

}
