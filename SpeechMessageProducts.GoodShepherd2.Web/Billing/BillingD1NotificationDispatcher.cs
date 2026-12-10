/*
 * 檔案整體說明
 *
 * 目的與定位：將 G4-1 D1 耐久通知交給既有 F5。只接受 F4 驗證的固定測試產品、組織與教會，缺依賴就拒絕操作。
 *
 * 主要功能與流程：驗證原 D1 工作、單一聯絡人及期限，交權威介面以同一組織、帳期、商店及原聯絡人
 * 重新確認目前仍生效、綁定和 Channel 名額。從該證據建立極小 Flex 與單人 F5 指令，沿用原通知事件鍵。
 *
 * 使用邊界與維護：權威介面只在一次操作範圍使用當下的生效授權，不能把連線、憑證、角色快照、LINE ID
 * 或使用者資料保留到背景程序或快取。傳輸由 F5 管理，失敗、取消及未確定接受保留原行為與事件鍵，
 * 不重送或挑選替代收件人。F4 與權威 F5 的正式接線須另外驗證，合成測試只有本地替身。
 */
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>同一帳期權威投影，只傳遞關聯識別及月份，沒有原訂單編號、金額、計價或人數。</summary>
internal readonly record struct BillingD1BillReference(Guid Id, BillingTenantScope Scope, BillingMonth Period)
{
    /// <summary>避免診斷輸出商戶關聯及正式帳單識別。</summary>
    public override string ToString() => nameof(BillingD1BillReference);
}

/// <summary>經權威確認的當次短命授權，只可在原教會、原帳期及原聯絡人依然有效時委派。</summary>
internal sealed record BillingD1RecipientProof(Guid OrganizationId, BillingJobIntent Intent, BillingD1BillReference Bill,
    BillingContact Contact, string ChannelKey, string LineUserId, bool IsTestTenant,
    string ReservedChannelKey, string BindingVersion, string ReservedBindingVersion, DateTimeOffset AuthorizedUntilUtc)
{
    /// <summary>固定遮罩摘要不展開 LINE ID、聯絡人識別、商店或送出權版本。</summary>
    public override string ToString() => nameof(BillingD1RecipientProof);
}

/// <summary>由當次工作讀取最新同一帳期及原聯絡人。特定權威未就緒時不得產生授權，不能以舊通知名單當證明。</summary>
internal interface IBillingD1RecipientAuthority
{
    /// <summary>
    /// 在固定組織驗證已到期且仍由同一 F4 owner 持有的 D1，重讀同帳期、帳務聯絡人、現行測試 Channel 與 Contact 綁定世代；
    /// 無授權回 NotAuthorized。排程建立時已保存原 Channel／RowVersion 快照，消費時必須完全相符，不得因換 Channel 或重綁改送新收件人。
    /// 送出權效期最多一分鐘且不超過原 F4 lease；只在 SDK lease 歸還後呼叫 deliver 一次並等待結果。
    /// </summary>
    Task<BillingD1DeliveryOutcome> WithCurrentRecipientAsync(JobScope scope, BillingJobIntent intent,
        Guid leaseOwner,
        Func<BillingD1RecipientProof, CancellationToken, Task<BillingD1DeliveryOutcome>> deliver, CancellationToken cancellationToken);
}

/// <summary>一筆 D1 的拒絕、未知與已接受結果，沒有使用者、商戶、Channel 或任何銀行診斷資訊。</summary>
internal enum BillingD1DeliveryOutcome
{
    /// <summary>工作未通過固定產品、組織、教會、類別或正式鍵驗證。</summary>
    Invalid,
    /// <summary>權威排定時間尚未到達。</summary>
    NotDue,
    /// <summary>權威來源或 F5 出口尚未配置。</summary>
    Unavailable,
    /// <summary>原聯絡人目前已失效、權限不足、未綁定，或非核定測試教會。</summary>
    NotAuthorized,
    /// <summary>F5 封閉或供應商已返還可確認的未接受結果。</summary>
    Rejected,
    /// <summary>F5 送出結果未確認，只能對帳。</summary>
    Uncertain,
    /// <summary>F5 確認 LINE 平台接受，包含同事件已接受回執，手機實際送達另有驗收。</summary>
    Accepted
}

/// <summary>只接入 F4 已完成外部工作驗證的 D1 單次協調器，不提供 HTTP 或預設背景發送服務。</summary>
internal sealed class BillingD1NotificationDispatcher(SchedulingOptions deployment, TimeProvider clock, BillingFlexBuilder flex,
    IBillingD1RecipientAuthority? authority, ILinePushGateway? gateway)
{
    /// <summary>
    /// 僅將同一持久通知的新鮮權威快照交付 F5，並要求呼叫端提供本次 F4 claim owner。
    /// D365 權威會在送出前重驗該 owner，避免過期 worker 在新 worker 接手後繼續通知。
    /// </summary>
    internal Task<BillingD1DeliveryOutcome> DispatchAsync(JobScope job, BillingJobIntent intent, Guid leaseOwner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            job.Product != deployment.Product || job.OrganizationId != deployment.OrganizationId ||
            job.TenantId != intent.Scope.TenantId || intent.Scope.TenantId == Guid.Empty ||
            leaseOwner == Guid.Empty ||
            intent.Stage != BillingTimelineStage.Day1 || intent.Id == Guid.Empty || intent.CycleId == Guid.Empty ||
            intent.BillingContactId is not { } contactId || contactId == Guid.Empty ||
            intent.BillingChannelId is not { } channelId || channelId == Guid.Empty ||
            intent.BillingBindingVersion is not { Length: > 0 and <= 64 } ||
            intent.DueAtUtc == default || intent.DueAtUtc.Offset != TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(intent.Scope.ProviderCode) || string.IsNullOrWhiteSpace(intent.Scope.MerchantId))
            return Task.FromResult(BillingD1DeliveryOutcome.Invalid);
        if (clock.GetUtcNow() < intent.DueAtUtc)
            return Task.FromResult(BillingD1DeliveryOutcome.NotDue);
        if (authority is null || gateway is null)
            return Task.FromResult(BillingD1DeliveryOutcome.Unavailable);

        return authority.WithCurrentRecipientAsync(job, intent, leaseOwner,
            (proof, token) => DeliverAsync(gateway, job, intent, contactId, proof, token), cancellationToken);
    }

    /// <summary>在權威交付邊界比對精確快照與聯絡人，平台結果無法確認時維持同一原事件。</summary>
    private async Task<BillingD1DeliveryOutcome> DeliverAsync(ILinePushGateway currentGateway, JobScope job, BillingJobIntent intent,
        Guid contactId, BillingD1RecipientProof proof, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (proof.OrganizationId != job.OrganizationId || proof.Intent != intent ||
            proof.Bill.Id != intent.CycleId || proof.Bill.Scope != intent.Scope || proof.Contact.TenantId != job.TenantId ||
            proof.Contact.ContactId != contactId)
            throw new InvalidOperationException("The authoritative billing delivery scope did not match.");

        var now = clock.GetUtcNow();
        if (!proof.IsTestTenant || !proof.Contact.IsActive || !proof.Contact.IsBillingContact ||
            proof.AuthorizedUntilUtc.Offset != TimeSpan.Zero || proof.AuthorizedUntilUtc <= now ||
            proof.AuthorizedUntilUtc - now > TimeSpan.FromMinutes(1) ||
            !string.Equals(proof.ChannelKey, proof.ReservedChannelKey, StringComparison.Ordinal) ||
            !string.Equals(proof.BindingVersion, proof.ReservedBindingVersion, StringComparison.Ordinal))
            return BillingD1DeliveryOutcome.NotAuthorized;
        if (!WebhookOptions.IsValidChannelId(proof.ChannelKey) || !PlatformReviewRecipients.ValidUserId(proof.LineUserId) ||
            proof.BindingVersion is not { Length: > 0 and <= 128 } || string.IsNullOrWhiteSpace(proof.BindingVersion))
            throw new InvalidOperationException("The authoritative billing delivery binding is invalid.");

        var card = flex.Build(proof.Bill.Period);
        var scope = new PushScope(GoodShepherd2Product.Name, proof.ChannelKey, intent.Scope.TenantId, "", null);
        var result = await currentGateway.SendAsync(scope, [proof.LineUserId], [card], MessageCategory.Transactional,
            intent.Id.ToString("N"), cancellationToken).ConfigureAwait(false);
        if (result.RequiresReconciliation)
            return BillingD1DeliveryOutcome.Uncertain;
        return result.RejectedReason == PushRejectedReason.None && result.AcceptedRecipientCount == 1
            ? BillingD1DeliveryOutcome.Accepted : BillingD1DeliveryOutcome.Rejected;
    }
}
