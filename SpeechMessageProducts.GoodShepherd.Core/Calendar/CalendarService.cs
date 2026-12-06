/*
檔案整體說明
目的與定位：G3-1 本人行事曆的唯讀服務，將權威受眾與事件快照轉成簽到、課程、服事、場地與個人時段的最小投影。
主要功能與流程：驗證當次已核身的組織、教會、本人及期間，查詢一次有界完整來源，逐列核對實際受眾、正式主鍵、
個人事件擁有者、日曆類型及 UTC 重疊。全數通過才發布排序後的分離資料。事件名稱相同仍以正式主鍵各自顯示。
使用邊界與維護：查詢端在相同教會及目前授權下重新解析受眾，資料不從 URL 教會或 Contact 值取得。取消傳給來源，
操作 await 至完成才釋放單次範圍，資料端須先歸還租約。服務沒有快取、計時器、跨請求集合或背景工作。
不完整、查詢失敗、跨人或跨教會皆拒絕當次投影，不能顯示少數可用列或用空週代替錯誤。合成測試驗證各拒絕及並行隔離。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>本次核身的行事曆查詢。期間採 UTC 開始含、結束不含，可查每月、每週或當日。</summary>
/// <param name="Viewer">固定部署組織、教會、本次正式 Contact 與伺服器核定時區。</param>
/// <param name="FromUtc">本地期間經共用時鐘轉換的 UTC 起點。</param>
/// <param name="UntilUtc">尚未包含的下一個本地期間起點。</param>
public readonly record struct CalendarReadRequest(CalendarScope Viewer, DateTimeOffset FromUtc, DateTimeOffset UntilUtc);

/// <summary>由當次權威查詢重驗確實可見事件，正式受眾關係只用於發布前核對。</summary>
/// <param name="Recipient">這筆事件實際獲授權的正式閱覽者。</param>
/// <param name="Event">資料庫正式 ID 與來源上的完整事件快照。</param>
public readonly record struct CalendarAudienceEntry(CalendarScope Recipient, CalendarEventSnapshot Event);

/// <summary>同一次權威查詢所發布的完整、有界候選，取得任何部分失敗都不得填 Complete。</summary>
/// <param name="Request">當次正式範圍、日期窗與時區。</param>
/// <param name="Rows">本次已物化且在整段檢核期間保持不變的受眾投影。</param>
/// <param name="Complete">零筆也須由來源確認查詢完成。超限或缺來源時為 false。</param>
public sealed record CalendarAudienceSnapshot(CalendarReadRequest Request, IReadOnlyList<CalendarAudienceEntry> Rows, bool Complete);

/// <summary>借用的正式讀取責任。同教會的正式個人擁有者、角色、名單或課程受眾由此查詢驗證。</summary>
public interface ICalendarReadAuthority
{
    /// <summary>最多取得上限加一筆以判斷截斷，取消交資料 owner 並完成排空。權益失效回空，真正故障保留原例外。</summary>
    Task<CalendarAudienceSnapshot?> ReadAsync(CalendarReadRequest request, int maximumItems, CancellationToken ct);
}

/// <summary>經完整驗證後回給同一閱覽者的最小事件列。僅保留 UI 需要的穩定 ID 與名稱、類型、時間。</summary>
/// <param name="Id">正式事件主鍵，保留同名異鍵。</param>
/// <param name="Name">可見受眾下的事件名稱。</param>
/// <param name="Type">固定事件類型，包含停課或改期提示。</param>
/// <param name="FromUtc">事件的 UTC 起始時間。</param>
/// <param name="UntilUtc">事件的 UTC 結束時間。</param>
public readonly record struct CalendarViewItem(Guid Id, string Name, CalendarEventType Type, DateTimeOffset FromUtc,
    DateTimeOffset UntilUtc)
{
    /// <summary>一般診斷不帶足以辨識受限事件的資料。</summary>
    public override string ToString() => nameof(CalendarViewItem);
}

/// <summary>本次交付的完整日曆。空集合代表已確認零可見事件。</summary>
/// <param name="IanaTimeZoneId">教會核定時區，供用戶端呈現，不能當成授權資料。</param>
/// <param name="Items">排序後的已驗證事件。</param>
public sealed record CalendarView(string IanaTimeZoneId, IReadOnlyList<CalendarViewItem> Items);

/// <summary>純查詢流程，資料只留於這次工作中且不保存閱覽者授權。</summary>
/// <param name="authority">由 Host 擁有的正式資料及受眾查詢服務。</param>
public sealed class CalendarService(ICalendarReadAuthority authority)
{
    private const int MaximumItems = 500;

    /// <summary>僅在整份範圍、受眾與識別皆可驗證之後發布。正式無權回空，來源不完整與衝突拋出。</summary>
    public async Task<CalendarView?> ReadAsync(CalendarReadRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        request.Viewer.Validate();
        if (request.FromUtc.Offset != TimeSpan.Zero || request.UntilUtc.Offset != TimeSpan.Zero ||
            request.UntilUtc <= request.FromUtc || request.UntilUtc - request.FromUtc > TimeSpan.FromDays(32))
            throw new ArgumentException("行事曆查詢必須是有界的 UTC 時間窗。", nameof(request));

        var snapshot = await authority.ReadAsync(request, MaximumItems, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (snapshot is null) return null;
        if (snapshot.Request != request || !snapshot.Complete || snapshot.Rows is null ||
            snapshot.Rows.Count is < 0 or > MaximumItems)
            throw new InvalidOperationException("行事曆權威清單不完整或不符合當次範圍。");

        var rows = snapshot.Rows;
        var count = rows.Count;
        var ids = new HashSet<Guid>();
        var items = new CalendarViewItem[count];
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (recipient, entry) = rows[i];
            if (!recipient.SameOwner(request.Viewer) || recipient.IanaTimeZoneId != request.Viewer.IanaTimeZoneId ||
                entry is null || entry.Scope.OrganizationId != request.Viewer.OrganizationId ||
                entry.Scope.ChurchId != request.Viewer.ChurchId || entry.Id == Guid.Empty ||
                entry.Scope.ContactId == Guid.Empty || entry.Scope.IanaTimeZoneId != request.Viewer.IanaTimeZoneId || !ids.Add(entry.Id) ||
                entry.SourceVersion <= 0 || entry.RowVersion <= 0 || entry.Source.Id == Guid.Empty ||
                entry.Type is < CalendarEventType.Sunday or > CalendarEventType.Personal ||
                entry.Audience is < CalendarAudience.Everyone or > CalendarAudience.Self ||
                entry.Type == CalendarEventType.Personal && entry.Audience != CalendarAudience.Self ||
                entry.Audience == CalendarAudience.Self && entry.Scope.ContactId != request.Viewer.ContactId ||
                entry.Audience == CalendarAudience.SmallGroup && (entry.GroupId is null || entry.GroupId == Guid.Empty) ||
                entry.Audience != CalendarAudience.SmallGroup && entry.GroupId.HasValue ||
                entry.Status != CalendarEventStatus.Scheduled ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 100 || string.IsNullOrWhiteSpace(entry.EventKey) ||
                entry.StartsAtUtc.Offset != TimeSpan.Zero || entry.EndsAtUtc.Offset != TimeSpan.Zero ||
                entry.StartsAtUtc >= entry.EndsAtUtc || entry.StartsAtUtc >= request.UntilUtc || entry.EndsAtUtc <= request.FromUtc)
                throw new InvalidOperationException("行事曆清單包含越界、重複或失效的正式事件。");

            items[i] = new CalendarViewItem(entry.Id, entry.Name, entry.Type, entry.StartsAtUtc, entry.EndsAtUtc);
        }

        if (rows.Count != count)
            throw new InvalidOperationException("行事曆權威清單在驗證期間變動。");

        Array.Sort(items, static (left, right) =>
        {
            var order = left.FromUtc.CompareTo(right.FromUtc);
            return order == 0 ? left.Id.CompareTo(right.Id) : order;
        });
        ct.ThrowIfCancellationRequested();
        return new CalendarView(request.Viewer.IanaTimeZoneId, Array.AsReadOnly(items));
    }
}
