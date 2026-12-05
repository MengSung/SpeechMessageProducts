/*
 * 檔案整體說明
 * 目的與定位：串接 G1-3 已確認付款、F3 名額申請及配發後的教會生命週期轉換。
 * 主要功能與流程：先核對原訂單並取得成功意圖，以其正式教會及主鍵呼叫 F3。池滿由 F3 保存待配發狀態，已解決的續配沿用 F3 正式讀回，不重新走原配發提交。依意圖保存的付款方式選擇試用或進行中，先重查 F3 名額與 Channel 的目前歸屬，再將名額附於條件轉換。轉換後重查才接續排程與宮格；試用排程完成後在送出宮格前再次核對。
 * 使用邊界與維護：只接受 F10 驗證後的付款證據，或 Core 原單查詢確認的已保存意圖。教會、事件及付款方式只取自該意圖。回傳值限啟用程序內部使用，不直接送回供應商或瀏覽器。
 * 資源與驗證：資料限單次操作，依序等候付款、名額及狀態轉換。連線由各資料層借用並歸還。無快取或背景工作。中斷後使用相同原單及事件查回，狀態或名額衝突時拒絕發出啟用結果。部署提供首次邀請服務時，宮格作業受理後等候交付。交付錯誤向上傳遞，原已確認付款不變。合成測試核對池滿、兩種付款方式及同配發重送。
 */
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>交付已確認付款及同一事件的名額與啟用狀態，供試用排程及宮格流程接續。</summary>
/// <param name="Payment">同一教會已保存的成功意圖。以正式主鍵識別付款事件。</param>
/// <param name="Slot">F3 讀回的當次申請及配發或等待結果。</param>
/// <param name="LifecycleStatus">F3 池滿或生命週期儲存已確認的狀態。</param>
/// <param name="MenuOperationId">線 B 接受的宮格作業正式識別，池滿仍待名額時為 null。</param>
internal sealed record ActivationCallbackResult(ActivationIntent Payment, ActivationSlotResult Slot,
    TenantLifecycleStatus LifecycleStatus, Guid? MenuOperationId);

/// <summary>從成功意圖接續 F3 與可重送的啟用轉換。各階段皆沿用同一付款意圖主鍵。</summary>
internal sealed class ActivationCallbackHandler(ActivationService payments, ActivationSlotRequest slots,
    ITenantLifecycleService lifecycle, TrialExpiryJob trialExpiry, IDataverseConnectionManager manager,
    IMenuSetService menus, IActivationInviteNotifier? invites = null)
{
    /// <summary>
    /// 確認原單後申請名額。已配發才提交啟用轉換，並在條件寫入時重驗當前名額歸屬。
    /// 沒有成功意圖時回傳 null，權威狀態與事件衝突時保留錯誤供接收端處理。
    /// </summary>
    internal async Task<ActivationCallbackResult?> HandleConfirmedAsync(
        ActivationPaymentEvidence evidence, CancellationToken cancellationToken, ActivationIntent? lookedUpIntent = null)
    {
        var confirmed = await payments.RecordConfirmedPaymentAsync(evidence, cancellationToken, lookedUpIntent)
            .ConfigureAwait(false);
        if (confirmed is null) return null;
        return await ResumeConfirmedAsync(confirmed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>以 Core 已確認的持久意圖接續啟用。原單查詢及回呼重送使用同一 F3 事件與宮格作業鍵。各階段前拒絕已異動的配發。</summary>
    internal async Task<ActivationCallbackResult> ResumeConfirmedAsync(
        ActivationIntent confirmed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (confirmed.Status != ActivationPaymentStatus.Succeeded)
            throw new InvalidOperationException("The saved payment is not confirmed.");

        var slot = slots.Request(confirmed.TenantId, confirmed.Id, cancellationToken);
        return await CompleteAllocationAsync(confirmed, slot, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只接已驗營運續配。先核對原付款意圖及 F3 正式結果，再重用既有配發的生命週期及宮格流程。</summary>
    internal Task<ActivationCallbackResult> CompleteContinuationAsync(ActivationIntent confirmed,
        ActivationSlotContinuationResult result, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (confirmed.Status != ActivationPaymentStatus.Succeeded) throw new InvalidOperationException("The saved payment is not confirmed.");
        return CompleteAllocationAsync(confirmed, result.RequireOriginalAllocation(confirmed), cancellationToken);
    }

    /// <summary>以 F3 已確認的配發完成生命週期。每個寫入皆重驗當前名額，池滿返回原等待結果。</summary>
    private async Task<ActivationCallbackResult> CompleteAllocationAsync(ActivationIntent confirmed, ActivationSlotResult slot,
        CancellationToken cancellationToken)
    {
        if (slot.SlotId is not { } slotId)
            return new ActivationCallbackResult(confirmed, slot, TenantLifecycleStatus.PendingSlot, null);

        var target = confirmed.Method switch
        {
            ActivationPaymentMethod.TrialCardBinding => TenantLifecycleStatus.Trial,
            ActivationPaymentMethod.DirectPayment => TenantLifecycleStatus.Active,
            _ => throw new InvalidOperationException("The saved activation method is invalid.")
        };
        // F3 的名額申請可長期重播，但申請上的配發紀錄只代表當時結果。條件寫入仍須原子驗證目前名額。
        slots.RequireCurrentChannel(confirmed.TenantId, slot, cancellationToken);
        var change = new TenantLifecycleChange(confirmed.TenantId, confirmed.Id, TenantLifecycleStatus.PendingActivation,
            target, slotId);
        var result = await lifecycle.TransitionAsync(change, cancellationToken).ConfigureAwait(false);
        if (result == TenantLifecycleResult.Conflict)
        {
            // 名額也可由等待狀態配發。仍由同一條件更新核對事件、組織、教會及名額。
            result = await lifecycle.TransitionAsync(change with { Expected = TenantLifecycleStatus.PendingSlot },
                cancellationToken).ConfigureAwait(false);
        }
        if (result is not (TenantLifecycleResult.Applied or TenantLifecycleResult.AlreadyApplied))
            throw new InvalidOperationException("Activation lifecycle could not be confirmed.");

        Guid channelId = slots.RequireCurrentChannel(confirmed.TenantId, slot, cancellationToken);
        if (target == TenantLifecycleStatus.Trial)
        {
            await trialExpiry.ScheduleForActivationAsync(manager, confirmed.TenantId, slotId, cancellationToken)
                .ConfigureAwait(false);
            channelId = slots.RequireCurrentChannel(confirmed.TenantId, slot, cancellationToken);
        }

        Guid menuOperationId = await menus.BuildForChurchAsync(
            new MenuSetOperationRequest(channelId, confirmed.TenantId, confirmed.Id), cancellationToken)
            .ConfigureAwait(false);
        if (menuOperationId == Guid.Empty)
            throw new InvalidOperationException("The activation menu operation was not confirmed.");

        var activation = new ActivationCallbackResult(confirmed, slot, target, menuOperationId);
        if (invites is not null)
            await invites.SendAsync(activation, cancellationToken).ConfigureAwait(false);
        return activation;
    }
}
