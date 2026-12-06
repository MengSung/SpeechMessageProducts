/*
檔案整體說明
目的與定位：G1-9 佈告欄第三張卡片的個人通知投影，集中檢查同教會及正式會友歸屬。
主要功能與流程：接收伺服器以當次會友範圍查出的有界候選，按正式來源種類及主鍵驗證唯一性，
只交付本人項目，再以時間與來源識別穩定排序。各來源的正式資料授權與狀態查詢由 Host 負責。
使用邊界與維護：呼叫端在查詢前重驗同組織、教會及會友身份。每輪使用獨立候選及快照，
沒有背景工作、I/O 或跨請求快取。取消、來源截斷及正式識別衝突時拒絕發布，合成測試核對隔離和一致性。
*/
using System;
using System.Collections.Generic;
using System.Threading;

namespace SpeechMessageProducts.GoodShepherd.Core.Bulletin;

/// <summary>規劃書 10.3 的個人事項來源分類，與正式列主鍵一起提供跨來源的穩定識別。</summary>
public enum MyNoticeKind
{
    /// <summary>本人的報名與繳費事項。</summary>
    RegistrationPayment,
    /// <summary>本人的審核結果。</summary>
    ApprovalResult,
    /// <summary>本人的服事回覆事項。</summary>
    ServiceResponse,
    /// <summary>本人的請假簽核事項。</summary>
    LeaveApproval
}

/// <summary>由同一產品的正式來源投影的個人事項，以種類及來源主鍵聯合區分。</summary>
/// <param name="Id">來源資料列或業務事件的正式識別。</param>
/// <param name="ChurchId">來源確認的正式教會主鍵。</param>
/// <param name="ContactId">此事項所屬會友的正式主鍵。</param>
/// <param name="Kind">固定來源類型，與正式主鍵構成唯一輸出識別。</param>
/// <param name="Title">來源所提供的顯示摘要。</param>
/// <param name="OccurredAt">來源提供的事件時間，供合併排序。</param>
public readonly record struct MyNoticeRow(Guid Id, Guid ChurchId, Guid ContactId, MyNoticeKind Kind,
    string Title, DateTimeOffset OccurredAt)
{
    /// <summary>診斷用固定名稱，不將個人事項或會友識別寫入日誌。</summary>
    public override string ToString() => nameof(MyNoticeRow);
}

/// <summary>以正式教會及會友做個人事項的發布驗證，角色不參與個人範圍判斷。</summary>
public static class MyNoticesQuery
{
    /// <summary>上游單次個人候選讀取的總量上限。超出或截斷時拒絕發布。</summary>
    public const int MaximumCandidates = 256;

    /// <summary>同組織與產品權威讀取後，交付僅屬當次會友的獨立唯讀快照。</summary>
    /// <param name="candidates">來源交付的有界批次，只在本次呼叫期間借用。</param>
    /// <param name="viewer">由 Host 重驗的當次教會與會友範圍。</param>
    /// <param name="hasMoreRecords">來源仍有後頁或未完成時設為 true，避免部分清單發布。</param>
    /// <param name="cancellationToken">當次取消訊號。</param>
    /// <returns>按事件時間遞減，來源類別及主鍵遞增的分離快照。</returns>
    public static IReadOnlyList<MyNoticeRow> ForViewer(IReadOnlyList<MyNoticeRow> candidates, BulletinViewer viewer,
        bool hasMoreRecords = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (viewer.ChurchId == Guid.Empty || viewer.ContactId == Guid.Empty)
            return Array.Empty<MyNoticeRow>();
#if NETFRAMEWORK
        if (candidates is null)
            throw new ArgumentNullException(nameof(candidates));
#else
        ArgumentNullException.ThrowIfNull(candidates);
#endif
        if (hasMoreRecords || candidates.Count > MaximumCandidates)
            throw new InvalidOperationException("個人通知來源未提供完整且有界的資料。");

        var identities = new HashSet<(MyNoticeKind Kind, Guid Id)>();
        var notices = new List<MyNoticeRow>();
        foreach (var row in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.ChurchId != viewer.ChurchId || row.ContactId != viewer.ContactId)
                continue;
            if (row.Id == Guid.Empty || row.Kind is not (MyNoticeKind.RegistrationPayment or MyNoticeKind.ApprovalResult or
                MyNoticeKind.ServiceResponse or MyNoticeKind.LeaveApproval) || !identities.Add((row.Kind, row.Id)))
                throw new InvalidOperationException("個人通知來源含無效或重複的正式識別。");
            notices.Add(row);
        }

        notices.Sort(static (left, right) =>
        {
            var time = right.OccurredAt.CompareTo(left.OccurredAt);
            if (time != 0)
                return time;

            var kind = left.Kind.CompareTo(right.Kind);
            return kind != 0 ? kind : left.Id.CompareTo(right.Id);
        });
        cancellationToken.ThrowIfCancellationRequested();
        return notices.AsReadOnly();
    }
}
