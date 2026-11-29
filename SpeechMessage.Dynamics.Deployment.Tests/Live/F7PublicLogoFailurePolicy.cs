/*
檔案整體說明
目的與定位：決定 F7 實機流程失敗後是否仍能安全補償已知完成的步驟。
主要功能與流程：只接受操作前記錄的程序旗標，發布、Logo 條件更新或 F5 發送一旦有未知結果就拒絕自動清理；所有已知完成且沒有未決傳輸時才允許清理。
使用邊界與維護：本檔是無副作用的純判斷，不讀取設定、不連線、不保存租戶或憑證資料。呼叫端仍須以新的逾時、SDK 租約與 VM 程序執行清理，失敗要保留原始清冊。
*/
using System;
using System.Collections.Generic;
using LineMessagingProcessor.Core.Gateway;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定已知／未知操作結果的補償界線，避免失敗路徑盲刪遠端資料。</summary>
internal static class F7PublicLogoFailurePolicy
{
    /// <summary>只有租戶已建立、沒有未決發送或未決寫入，才可補償已知狀態。</summary>
    internal static bool CanCompensate(bool tenantCreated, bool publicationAttempted, bool published,
        bool logoUpdateAttempted, bool logoUpdated, bool sendAttempted)
    {
        if (!tenantCreated || (published && !publicationAttempted) || (logoUpdated && (!published || !logoUpdateAttempted)))
            return false;
        if (sendAttempted || (publicationAttempted && !published) || (logoUpdateAttempted && !logoUpdated))
            return false;
        return true;
    }

    /// <summary>只有 F5 明確拒絕、獨立觀察器零傳輸且持久列可核對時，才允許已開始的發送進入補償。</summary>
    internal static bool TryGetRejectedRecord(int accepted, bool requiresReconciliation, PushRejectedReason reason,
        IReadOnlyList<SendBatchSummary> batches, int wireAttempts, out Guid record)
    {
        record = Guid.Empty;
        if (accepted != 0 || requiresReconciliation || wireAttempts != 0)
            return false;
        if (reason == PushRejectedReason.ForeignScope)
            return batches.Count == 0;
        if (reason is not (PushRejectedReason.ForeignRecipient or PushRejectedReason.NonTestTenant) ||
            batches.Count != 1 ||
            batches[0] is not { Outcome: SendRecordOutcome.Rejected, RecipientCount: 1 } batch ||
            batch.RecordId == Guid.Empty)
            return false;
        record = batch.RecordId;
        return true;
    }
}
