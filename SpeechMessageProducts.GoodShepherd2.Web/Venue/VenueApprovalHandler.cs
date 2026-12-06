/*
 * 檔案整體說明
 * 目的與定位：把教會已核身的 F9 正式場地審核事件接入 G3-2 的原申請版本及時段鎖。
 * 主要功能與流程：固定用途和權威實體，從 F9 記錄取得原案件和版本；先驗即時權限及有效保留，
 * 再將已提交決定交權威交易。舊 Flex 不以現在版本推進，也不自行送 LINE 或重排。資料端保護原事件冪等。
 * 使用邊界與維護：處理器只供已驗證 F9 adapter，公開 API 無法提交版本決定。實機教會 adapter 尚須驗核。
 * 資源與失敗：所有輸入屬本次操作，不保存憑證、回呼或教會狀態。等待存取及取消；失敗保持有限分類。
 */
using System.Globalization;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Venue;

namespace SpeechMessageProducts.GoodShepherd2.Web.Venue;

/// <summary>在不修改 F9 共用範圍的前提下，提供具型別的場地作用域與產品版本驗證。</summary>
internal sealed class VenueApprovalHandler(VenueBookingService booking) : IApprovalTypedEventProcessor
{
    /// <summary>只接受已公開核定 F8 的場地簽核能力。</summary>
    internal const string Feature = "venue_approve";
    internal const string Prefix = "gs2_venue_v";

    /// <summary>只辨識正式場地單及版本有效的專用事件。</summary>
    public bool CanHandle(ApprovalTypedEvent approvalEvent) => Version(approvalEvent) > 0;

    /// <summary>在提交一次性事件前驗權威現況，不改版本或釋出任何鎖。</summary>
    public Task<ApprovalTypedDispatchStatus> ValidateAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        ApplyAsync(approvalEvent, actor, decision, apply: false, cancellationToken);

    /// <summary>已提交 F9 之後安全續作同一事件，版本過時交還固定狀態。</summary>
    public Task<ApprovalTypedDispatchStatus> HandleAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        ApplyAsync(approvalEvent, actor, decision, apply: true, cancellationToken);

    /// <summary>雙階段共用權威輸入，無法從動態 payload 選教會、案件或角色。</summary>
    private async Task<ApprovalTypedDispatchStatus> ApplyAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, bool apply, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.TenantId != approvalEvent.TenantId || actor.ContactId == Guid.Empty ||
            actor.Product != GoodShepherd2Product.Name) return ApprovalTypedDispatchStatus.Forbidden;
        long version = Version(approvalEvent);
        if (version <= 0 || decision is not (ApprovalDecision.Approve or ApprovalDecision.Reject))
            return ApprovalTypedDispatchStatus.Invalid;
        var command = new VenueApprovalEvent(approvalEvent.TenantId, approvalEvent.SubjectId, approvalEvent.ApprovalId,
            actor.ContactId, version, decision == ApprovalDecision.Approve);
        var result = await (apply ? booking.ApplyApprovalAsync(command, ct) : booking.ValidateApprovalAsync(command, ct))
            .ConfigureAwait(false);
        return result switch
        {
            VenueMutationOutcome.Ready => ApprovalTypedDispatchStatus.Ready,
            VenueMutationOutcome.Applied => ApprovalTypedDispatchStatus.Applied,
            VenueMutationOutcome.AlreadyProcessed => ApprovalTypedDispatchStatus.AlreadyProcessed,
            VenueMutationOutcome.Expired => ApprovalTypedDispatchStatus.Expired,
            VenueMutationOutcome.Stale => ApprovalTypedDispatchStatus.StaleVersion,
            VenueMutationOutcome.NotFound or VenueMutationOutcome.Forbidden => ApprovalTypedDispatchStatus.Forbidden,
            _ => ApprovalTypedDispatchStatus.Invalid
        };
    }

    /// <summary>只有 F9 正式資料記錄所保存的正整數版本可作為產品轉移依據。</summary>
    private static long Version(ApprovalTypedEvent e)
    {
        if (e.ApprovalId == Guid.Empty || e.TenantId == Guid.Empty || e.SubjectId == Guid.Empty ||
            e.SubjectEntity != "new_venuebooking" || e.ApproverFeature != Feature ||
            !e.Type.StartsWith(Prefix, StringComparison.Ordinal)) return 0;
        var suffix = e.Type.AsSpan(Prefix.Length);
        return suffix.Length is > 0 and <= 19 && suffix[0] != '0' &&
            long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : 0;
    }
}
