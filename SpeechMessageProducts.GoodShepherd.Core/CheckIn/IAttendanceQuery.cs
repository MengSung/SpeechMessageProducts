/*
檔案整體說明
目的與定位：G2-1 出席查詢合約，供 G2-2 週報及 G2-3 關懷判斷讀取同一正式範圍。
主要功能與流程：以伺服器核對的組織及教會、台北週鍵，選擇性限制正式 Contact 或小組後交付完整快照。
業務識別分教會、正式 Contact、聚會與週首，與資料庫列身分分開說明，合法同名不合併。
使用邊界與維護：呼叫端先驗權限、組織與資料範圍。實作者拒絕缺欄、重複、超限或部分來源並交還租約。
純值只在呼叫與回傳快照存活，介面不擁有連線、個資快取或背景工作。雙目標離線驗證值形狀與隔離。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>伺服器已授權並分區的範圍。識別本身不授予查閱權限。</summary>
/// <param name="OrganizationId">固定部署的正式組織。</param>
/// <param name="ChurchId">同組織內已核對的教會。</param>
public readonly record struct AttendanceScope(Guid OrganizationId, Guid ChurchId)
{
    /// <summary>拒絕缺任一正式範圍，避免資料查詢自動退回預設教會。</summary>
    internal void Validate()
    {
        if (OrganizationId == Guid.Empty || ChurchId == Guid.Empty)
            throw new ArgumentException("出席查詢必須包含正式組織與教會。");
    }
}

/// <summary>01B 第一輪可簽到的聚會固定分類。</summary>
public enum AttendanceMeeting
{
    /// <summary>主日，無小組歸屬。</summary>
    Sunday = 1,
    /// <summary>已核對的小組聚會。</summary>
    SmallGroup = 2,
    /// <summary>從既有出席宮格選擇的教會禱告會，無小組歸屬。</summary>
    PrayerMeeting = 3
}

/// <summary>對應唯一正式資料列的不可變出席投影，不保留 SDK、姓名、連線或憑證。</summary>
/// <param name="Id">資料庫正式身份。</param>
/// <param name="Scope">該筆的已驗組織與教會。</param>
/// <param name="ContactId">正式會友，可有不同聚會的獨立紀錄。</param>
/// <param name="GroupId">小組聚會的正式歸屬，主日為空。</param>
/// <param name="Meeting">固定的聚會分類。</param>
/// <param name="LocalSunday">台北週六換週後所屬的星期日午夜。</param>
/// <param name="RecordedAtUtc">伺服器認可的簽到 UTC 瞬間。</param>
public sealed record AttendanceRecord(Guid Id, AttendanceScope Scope, Guid ContactId, Guid? GroupId,
    AttendanceMeeting Meeting, DateTime LocalSunday, DateTimeOffset RecordedAtUtc);

/// <summary>從正式範圍讀一週完整快照。呼叫者負責會友與小組的用途授權。</summary>
public interface IAttendanceQuery
{
    /// <summary>依本教會週鍵、正式人員或小組查詢。成功零筆回空快照，取消及來源失敗保持原語意。</summary>
    Task<IReadOnlyList<AttendanceRecord>> ReadWeekAsync(AttendanceScope scope, DateTime localSunday,
        Guid? contactId, Guid? groupId, CancellationToken cancellationToken);
}

/// <summary>簽到正式唯一鍵的持久交易接點。實作者須以資料庫原子條件建立保證跨程序唯一。</summary>
public interface IAttendanceWriter
{
    /// <summary>首次寫入返回真，已存在相同業務意圖返回假，逾時先以原正式鍵查回。</summary>
    Task<bool> TryRecordAsync(AttendanceRecord record, CancellationToken cancellationToken);
}
