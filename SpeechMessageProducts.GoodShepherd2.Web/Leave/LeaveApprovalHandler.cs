/*
 * 檔案整體說明
 * 目的與定位：把 F9 已驗證的同教會差勤決定投影為 G3-4 權威命令。支援唯讀預檢與已提交決定的同案續作。
 * 主要功能與流程：從已核驗的 F9 記錄解出請假單、用途與案件版本；同操作者及原 F9 識別由權威
 * 再驗目前階段及 CAS。不得取最新版本取代過時卡片。重播只能讀回原完成結果。
 * 使用邊界與維護：呼叫者須用具 F9 權威的事件提供本型別，不接受 HTTP 直接上傳 ApprovalTypedEvent。
 * 由原生 ApprovalPostbackHandler 將教會事件接至共用 typed dispatcher；平台 T00 仍由其專屬入口處理。實機須另具 Published 欄鍵與讀回。
 * 輸入資源及驗證：未保存 token、拒絕原因、Actor 或任何跨次狀態。所有存取限該次資料端 scope，傳遞取消；
 * 測試以合成來源驗簽事件重播與版本拒絕。離線成功不等於對真人送簽。
 */
using System.Globalization;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>產品的已驗 F9 派發入口，沒有公開路由或獨立認證。</summary>
internal sealed class LeaveApprovalHandler(LeaveRequestService leave) : IApprovalTypedEventProcessor
{
    /// <summary>建立及讀回 F9 原案版次使用同一固定用途前綴。</summary>
    internal const string Prefix = "gs2_leave_v";
    /// <summary>F9 與差勤資料端使用同一 F8 功能名稱，確保前後驗權查閱相同權限。</summary>
    internal const string Feature = "leave_approve";

    /// <summary>只匹配固定權威實體、功能及可驗的來源版本。</summary>
    public bool CanHandle(ApprovalTypedEvent approvalEvent) =>
        ReadVersion(approvalEvent) > 0;

    /// <summary>預檢不消耗案件或改寫請假。F9 提交前須取得 Ready，原事件已完成時沿回原結果。</summary>
    public Task<ApprovalTypedDispatchStatus> ValidateAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        ProcessAsync(approvalEvent, actor, decision, resolvedRejectionReason, apply: false, cancellationToken);

    /// <summary>已消耗的 F9 原事件才進產品 CAS，並以相同事件識別續作，不替換最新版本。</summary>
    public Task<ApprovalTypedDispatchStatus> HandleAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        ProcessAsync(approvalEvent, actor, decision, resolvedRejectionReason, apply: true, cancellationToken);

    /// <summary>統一核對當次已驗範圍與原版本；業務拒絕回固定狀態，真正持久故障由外層安全告警接手。</summary>
    private async Task<ApprovalTypedDispatchStatus> ProcessAsync(ApprovalTypedEvent approvalEvent, Actor actor,
        ApprovalDecision decision, string? reason, bool apply, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long version = ReadVersion(approvalEvent);
        if (version <= 0) return ApprovalTypedDispatchStatus.Invalid;
        if (actor.TenantId != approvalEvent.TenantId || actor.ContactId == Guid.Empty ||
            actor.Product != GoodShepherd2Product.Name) return ApprovalTypedDispatchStatus.Forbidden;
        if (decision is not (ApprovalDecision.Approve or ApprovalDecision.Reject) ||
            (decision == ApprovalDecision.Approve && reason is not null) ||
            (decision == ApprovalDecision.Reject && string.IsNullOrWhiteSpace(reason)))
            return ApprovalTypedDispatchStatus.Invalid;

        var scope = new LeaveActorScope(actor.TenantId, actor.ContactId);
        var command = new LeaveApprovalDecision(approvalEvent.SubjectId, approvalEvent.ApprovalId,
            version, decision == ApprovalDecision.Approve);
        try
        {
            var readiness = await leave.ValidateDecisionAsync(scope, command, ct).ConfigureAwait(false);
            if (readiness == LeaveDecisionReadiness.AlreadyApplied) return ApprovalTypedDispatchStatus.AlreadyProcessed;
            if (!apply) return ApprovalTypedDispatchStatus.Ready;
            await leave.DecideAsync(scope, command, ct).ConfigureAwait(false);
            return ApprovalTypedDispatchStatus.Applied;
        }
        catch (LeaveRuleException fault)
        {
            return fault.Failure switch
            {
                LeaveRuleFailure.Forbidden or LeaveRuleFailure.Unavailable => ApprovalTypedDispatchStatus.Forbidden,
                LeaveRuleFailure.StaleDecision => ApprovalTypedDispatchStatus.StaleVersion,
                _ => ApprovalTypedDispatchStatus.Invalid
            };
        }
    }

    /// <summary>確認 F9 權威用途以正十進位列版本標示，非標準值不允許進查詢。</summary>
    private static long ReadVersion(ApprovalTypedEvent e)
    {
        if (e.ApprovalId == Guid.Empty || e.TenantId == Guid.Empty || e.SubjectId == Guid.Empty ||
            e.SubjectEntity != "new_leaverequest" || e.ApproverFeature != Feature ||
            !e.Type.StartsWith(Prefix, StringComparison.Ordinal)) return 0;
        var suffix = e.Type.AsSpan(Prefix.Length);
        return suffix.Length is > 0 and <= 19 && suffix[0] != '0' &&
            long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : 0;
    }
}
