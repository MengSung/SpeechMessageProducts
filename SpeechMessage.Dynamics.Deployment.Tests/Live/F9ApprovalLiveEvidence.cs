/*
檔案整體說明
目的與定位：F9 實機入口的決定及投遞純值驗收，與 SDK、LINE、測試租戶的擁有者分工。
主要功能與流程：讀兩份審核結果、權威勝者名稱、已持久化的F5摘要與單輪HTTP觀察；只在完整條件均成立時發布正式發送主鍵及可用的 request-id。
使用邊界與維護：委派的實機呼叫端仍負責固定測試組織、收件人、網路、deadline、清冊與清理，離線helper不能授權任何連線或寫入。此處不保留名稱、token、原始body或SDK物件，不建立任何資源；失敗只提供固定錯誤。
*/
using System;
using System.Collections.Generic;
using System.IO;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Approvals;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只評估已取得的單輪事實，不呼叫外部服務、重送或寫入清冊。</summary>
internal static class F9ApprovalLiveEvidence
{
    /// <summary>要求一Applied及一AlreadyDecided，且勝者姓名和決定時間存在。</summary>
    internal static void RequireRace(ApprovalOutcome first, ApprovalOutcome second, string winnerName)
    {
        if (first.Kind == ApprovalOutcomeKind.AlreadyDecided) (first, second) = (second, first);
        if (first.Kind != ApprovalOutcomeKind.Applied || second.Kind != ApprovalOutcomeKind.AlreadyDecided ||
            string.IsNullOrWhiteSpace(winnerName) || !string.Equals(second.ByName, winnerName, StringComparison.Ordinal) ||
            second.At is not DateTimeOffset decidedAt || decidedAt == default || decidedAt.Offset != TimeSpan.Zero)
            throw new InvalidDataException("F9 decision race evidence is incomplete.");
    }

    /// <summary>產生不含收件人、本文或憑證的安全投遞證據。</summary>
    internal static (Guid RecordId, string RequestId) RequireDelivery(int accepted, bool requiresReconciliation,
        PushRejectedReason rejection, IReadOnlyList<SendBatchSummary> batches, int observedHttpCount, int httpStatus,
        IReadOnlyList<string> requestIds)
    {
        if (accepted != 1 || requiresReconciliation || rejection != PushRejectedReason.None || batches.Count != 1 ||
            batches[0] is not { RecipientCount: 1, Outcome: SendRecordOutcome.Accepted } batch || batch.RecordId == Guid.Empty ||
            observedHttpCount != 1 || httpStatus != 200 || requestIds.Count != 1 || !SafeRequestId(requestIds[0]))
            throw new InvalidDataException("F9 delivery evidence is incomplete.");
        return (batch.RecordId, requestIds[0]);
    }

    /// <summary>外部回應只發布單一有界ASCII識別碼，拒絕原始全文、換行及任何多值分隔符。</summary>
    internal static bool SafeRequestId(string? value)
    {
        if (value is not { Length: >= 1 and <= 64 }) return false;
        foreach (char c in value)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) return false;
        return true;
    }
}
