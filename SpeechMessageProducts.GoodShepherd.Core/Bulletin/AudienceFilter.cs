/*
檔案整體說明
目的與定位：G1-9 教會佈告欄的伺服器讀取規則，供 Reply 首張及 LIFF 使用同一教會、受眾與時間邊界。
主要功能與流程：讀取端先用權威來源核對會友、角色、小組及教會。規則核對同教會正式識別，
再依已發布狀態、發布與到期時間及受眾挑選最新五筆。同時間依正式主鍵排序，保留同名不同主鍵。
使用邊界與維護：輸入清單由呼叫端限制範圍及筆數，截斷或資料識別衝突時拒絕發布。
讀取範圍只在當次操作使用，輸出為分離的唯讀快照。沒有持久授權、I/O、快取、計時器或背景工作，
取消經單次呼叫傳遞。雙目標測試以合成資料確認教會隔離及時間邊界，Host 權威仍由外層負責。
*/
using System;
using System.Collections.Generic;
using System.Threading;

namespace SpeechMessageProducts.GoodShepherd.Core.Bulletin;

/// <summary>與核定 D365 佈告對象選項一致的資料契約。</summary>
public enum BulletinAudience
{
    /// <summary>同一教會的已驗會友。</summary>
    Everyone = 100000000,
    /// <summary>具該教會同工資格的已驗會友。</summary>
    Coworkers = 100000001,
    /// <summary>具該教會小組長資格的已驗會友。</summary>
    GroupLeaders = 100000002,
    /// <summary>同教會指定正式小組的已驗成員。</summary>
    Group = 100000003
}

/// <summary>與核定 D365 佈告狀態選項一致，只有已發布狀態可供會友讀取。</summary>
public enum BulletinStatus
{
    /// <summary>編輯中的草稿。</summary>
    Draft = 100000000,
    /// <summary>已發布，仍須套用發布及到期時間。</summary>
    Published = 100000001,
    /// <summary>已下架，退出會友讀取集合。</summary>
    Withdrawn = 100000002
}

/// <summary>伺服器查詢用的單筆已持久化佈告投影。</summary>
/// <param name="Id">佈告資料列正式主鍵，作為回應識別及相同時間的穩定排序。</param>
/// <param name="ChurchId">來源正式教會主鍵，用於讀取範圍重驗。</param>
/// <param name="Title">佈告標題，只供顯示，與身份及排序無關。</param>
/// <param name="Status">當次來源讀回的發布狀態。</param>
/// <param name="Audience">伺服器保存的佈告受眾。</param>
/// <param name="GroupId">指定小組受眾所需的正式小組主鍵。</param>
/// <param name="PublishedAt">發布起點，已發布但缺有效時刻時不能顯示。</param>
/// <param name="ExpiresAt">可選到期時刻，等於查詢時刻即排除。</param>
public readonly record struct BulletinRow(Guid Id, Guid ChurchId, string Title, BulletinStatus Status,
    BulletinAudience Audience, Guid? GroupId, DateTimeOffset? PublishedAt, DateTimeOffset? ExpiresAt)
{
    /// <summary>輸出固定類型名稱，避免診斷插值帶入公告文字或主鍵。</summary>
    public override string ToString() => nameof(BulletinRow);
}

/// <summary>同一請求的權威會友範圍，由 Host 驗證身份後重新查詢。</summary>
/// <param name="ChurchId">與該會友同一組織及產品的正式教會主鍵。</param>
/// <param name="ContactId">作用中的正式會友主鍵，可排除尚未綁定或已失效使用者。</param>
/// <param name="IsCoworker">由 Host 在同教會取得的同工資格。</param>
/// <param name="IsGroupLeader">由 Host 在同教會取得的小組長資格。</param>
/// <param name="GroupId">Host 核對同教會歸屬後取得的正式小組主鍵。</param>
public readonly record struct BulletinViewer(Guid ChurchId, Guid ContactId, bool IsCoworker,
    bool IsGroupLeader, Guid? GroupId)
{
    /// <summary>輸出固定類型名稱，避免將會友範圍保留在診斷中。</summary>
    public override string ToString() => nameof(BulletinViewer);
}

/// <summary>依查詢瞬間的權威範圍產生完整且有界的佈告快照。</summary>
public static class AudienceFilter
{
    /// <summary>Reply 與 LIFF 首頁最多回傳的公告摘要筆數。</summary>
    public const int LatestCount = 5;

    /// <summary>上游單次已限教會的候選讀取上限，達截斷時拒絕發布部分結果。</summary>
    public const int MaximumCandidates = 256;

    /// <summary>套用正式主鍵驗證、教會隔離、發布時間與受眾，交付最新五則唯讀快照。</summary>
    /// <param name="candidates">同一查詢的有界候選，教會與時間範圍由資料來源先縮限。</param>
    /// <param name="viewer">Host 已驗證的會友及其當下同教會資格，不能用請求內的角色或小組代替。</param>
    /// <param name="now">同一次伺服器操作使用的時鐘值。</param>
    /// <param name="hasMoreRecords">資料來源截斷或仍有後頁時設為 true。</param>
    /// <param name="cancellationToken">呼叫端取消訊號，遍歷與交付前均檢查。</param>
    /// <returns>以時間遞減及正式主鍵遞增排序的最新可見佈告。</returns>
    public static IReadOnlyList<BulletinRow> Latest(IReadOnlyList<BulletinRow> candidates, BulletinViewer viewer,
        DateTimeOffset now, bool hasMoreRecords = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (viewer.ChurchId == Guid.Empty || viewer.ContactId == Guid.Empty)
            return Array.Empty<BulletinRow>();
#if NETFRAMEWORK
        if (candidates is null)
            throw new ArgumentNullException(nameof(candidates));
#else
        ArgumentNullException.ThrowIfNull(candidates);
#endif
        if (hasMoreRecords || candidates.Count > MaximumCandidates)
            throw new InvalidOperationException("佈告來源未提供完整且有界的候選資料。");

        var identities = new HashSet<Guid>();
        var visible = new List<BulletinRow>();
        foreach (var row in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.ChurchId != viewer.ChurchId)
                continue;
            if (row.Id == Guid.Empty || !identities.Add(row.Id))
                throw new InvalidOperationException("佈告來源含缺失或重複的正式識別。");
            if (row.Status == BulletinStatus.Published && row.PublishedAt is { } published && published <= now &&
                (row.ExpiresAt is null || row.ExpiresAt > now) && Includes(row, viewer))
                visible.Add(row);
        }

        visible.Sort(static (left, right) =>
        {
            var time = Nullable.Compare(right.PublishedAt, left.PublishedAt);
            return time != 0 ? time : left.Id.CompareTo(right.Id);
        });
        if (visible.Count > LatestCount)
            visible.RemoveRange(LatestCount, visible.Count - LatestCount);

        cancellationToken.ThrowIfCancellationRequested();
        return visible.AsReadOnly();
    }

    /// <summary>只接受已知受眾及一致的小組欄位，缺少正式指定小組時不會擴大讀取。</summary>
    private static bool Includes(BulletinRow row, BulletinViewer viewer) => row.Audience switch
    {
        BulletinAudience.Everyone => row.GroupId is null,
        BulletinAudience.Coworkers => row.GroupId is null && viewer.IsCoworker,
        BulletinAudience.GroupLeaders => row.GroupId is null && viewer.IsGroupLeader,
        BulletinAudience.Group => row.GroupId is { } groupId && groupId != Guid.Empty && groupId == viewer.GroupId,
        _ => false
    };
}
