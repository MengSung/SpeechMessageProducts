/*
 * 檔案整體說明
 * 目的與定位：CX-003 的線 A 營運續配協調器。以本教會已保存的付款意圖建立原 F3 配發作業鍵。
 * 主要流程：先即時向 F8 重驗營運權限，再讀同教會原啟用付款。只有權威意圖為確認成功、與所選案件相符時，
 * 才向線 C 的 F3 續配入口提交原鍵。讀回需有明確結果及兩個正式作業主鍵，成功才交付 slot 及 Channel。
 * 信任與隔離：呼叫端負責完成營運身分核驗。教會和付款候選值只用於重驗與對帳。F3 在原交易鎖內重驗付款、
 * 原申請、名額及 Channel 的產品與教會歸屬。本協調器不持有資料庫寫入或銀行建立能力。
 * 資源與驗證：依序等待 F8、付款與 F3，完整傳遞呼叫者取消。不開連線、不留快取、不排背景工作；結果未知時不重送，
 * 容許下次營運操作使用同一原鍵讀回。合成測試覆蓋權限變更、付款不符、重送、池滿與不可信回覆。
 */
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>F3 原配發作業的固定身分，續配及重播均保留同一組值。</summary>
/// <param name="TenantId">權威付款意圖所屬教會的 account 主鍵。</param>
/// <param name="Operation">原名額申請的配發操作碼。</param>
/// <param name="PaymentIntentId">已確認付款意圖的正式主鍵，持久關聯值用 GUID D 格式。</param>
internal sealed record ActivationSlotContinuationKey(Guid TenantId, int Operation, Guid PaymentIntentId);

/// <summary>F3 當次權威交易或既有續配的讀回。只有完整配發才帶 slot 與 Channel。</summary>
/// <param name="Key">F3 已核對的原配發鍵，由原作業和原付款列讀回。</param>
/// <param name="ContinuationId">續配正式資料列主鍵。</param>
/// <param name="OriginalRequestId">原 F3 名額申請正式資料列主鍵。</param>
/// <param name="SlotId">現有配發正式主鍵。可再嘗試的池滿狀態為空。</param>
/// <param name="ChannelId">同產品、仍歸屬該教會之配發的正式 Channel 主鍵。池滿為空。</param>
internal sealed record ActivationSlotContinuationResult(ActivationSlotContinuationKey Key,
    Guid ContinuationId, Guid OriginalRequestId, Guid? SlotId, Guid? ChannelId);

/// <summary>線 C 權威續配接點。只有產品 Host 可呼叫，保留原申請與付款狀態。</summary>
internal interface IF3ActivationSlotContinuation
{
    /// <summary>
    /// 在 F3 原資料列鎖內，以同一教會及原付款事件讀回或續配。必須核對原作業、付款、名額與 Channel，拒絕衝突及歧義。
    /// 成功後重送回相同結果。池滿可回等待，只有資料庫保障的該原意圖可日後重試。遇取消傳遞原例外。
    /// </summary>
    Task<ActivationSlotContinuationResult> ResumeAsync(ActivationSlotContinuationKey original, CancellationToken ct);
}

/// <summary>封裝續配的營運授權及已付款條件，對續配交易每次只提出一個已核對的原作業。</summary>
internal sealed class ActivationPaidSlotResume(IReviewOperatorRoster roster, IActivationIntentStore payments,
    IF3ActivationSlotContinuation continuation)
{
    /// <summary>
    /// 只有具備即時權限的營運聯絡人可對同教會已成功的原啟用付款續配。
    /// 本次無法確認 F3 結果時傳遞原錯誤，下一次操作才沿原鍵讀回，不在這個請求內重送。
    /// </summary>
    internal async Task<ActivationSlotResult?> RequestAsync(Guid operatorContactId, Guid tenantId,
        Guid expectedIntentId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (operatorContactId == Guid.Empty || tenantId == Guid.Empty || expectedIntentId == Guid.Empty ||
            !await roster.IsOperatorAsync(operatorContactId, ct).ConfigureAwait(false))
            return null;

        var paid = await payments.FindByTenantAsync(tenantId, ct).ConfigureAwait(false);
        if (paid is null || paid.TenantId != tenantId || paid.Id != expectedIntentId ||
            paid.Status != ActivationPaymentStatus.Succeeded || paid.Currency != ActivationService.Currency ||
            !ActivationService.IsValidAmount(paid.Amount) || string.IsNullOrWhiteSpace(paid.Version) ||
            string.IsNullOrWhiteSpace(paid.OrderNumber) ||
            paid.Method is not (ActivationPaymentMethod.DirectPayment or ActivationPaymentMethod.TrialCardBinding) ||
            (paid.Method == ActivationPaymentMethod.TrialCardBinding && paid.TrialStage != TrialSubmissionStage.OrderReserved))
            return null;

        var original = new ActivationSlotContinuationKey(paid.TenantId, ActivationSlotRequest.Allocate, paid.Id);
        ct.ThrowIfCancellationRequested();
        var result = await continuation.ResumeAsync(original, ct).ConfigureAwait(false);
        if (result is null || result.Key != original || result.ContinuationId == Guid.Empty ||
            result.OriginalRequestId == Guid.Empty || result.SlotId.HasValue != result.ChannelId.HasValue ||
            result.SlotId == Guid.Empty || result.ChannelId == Guid.Empty)
            throw new InvalidOperationException("The activation continuation result is inconsistent.");

        return new ActivationSlotResult(result.OriginalRequestId, result.SlotId, result.ChannelId);
    }
}
