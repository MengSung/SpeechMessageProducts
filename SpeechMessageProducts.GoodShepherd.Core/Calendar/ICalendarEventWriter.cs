/*
檔案整體說明
目的與定位：G3-1 事件寫入共用契約，供場地預約、服事與差勤在權威業務交易完成後投影正式行事曆。
主要功能與流程：以組織、教會及人員驗證作業範圍；確定的新事件鍵由正式來源與事件類型組成，個人事件再納入
正式擁有者。以已授權 IANA 將無時區牆上瞬間轉成 UTC，保留來源版本、選用列版本及封閉狀態。
使用邊界與維護：呼叫端先核對教會、來源實體、受眾、角色與人員資格；持久層在同一原子提交重驗，並依
資料庫唯一鍵及樂觀並行阻擋衝突。拒絕不返回其他人資料，結果不明須沿原鍵讀回。
此處只傳不可變純值，最長存活至當次交易或經核定的持久化意圖，無快取、背景工作、連線或資源所有權。
取消須交交易端排空，不掩蓋已知提交。真實受眾解析、行事曆讀取、強制通知與 D365 欄位發布另由後續工作驗證。
候選結構未宣告來源版本及個人 Contact 欄；介接須從同交易可驗的正式來源或已提交意圖重建，資料不足時拒絕。
*/
#nullable enable
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>當次伺服器已核對的組織、教會、正式擁有者與時區；這些識別本身不授予操作權限。</summary>
/// <param name="OrganizationId">部署核對的正式組織。</param>
/// <param name="ChurchId">已授權的正式教會。</param>
/// <param name="ContactId">已核對的受影響同工或事件擁有者；委派者另由呼叫端保留於原作業和授權紀錄。</param>
/// <param name="IanaTimeZoneId">同教會當下核定且受支援的 IANA ID。</param>
public readonly record struct CalendarScope(Guid OrganizationId, Guid ChurchId, Guid ContactId, string IanaTimeZoneId)
{
    /// <summary>核對純值範圍及共用 IANA 白名單；正式教會時區與身份由呼叫端授權。</summary>
    internal void Validate()
    {
        if (OrganizationId == Guid.Empty || ChurchId == Guid.Empty || ContactId == Guid.Empty)
            throw new ArgumentException("行事曆缺正式組織、教會或人員。");

        _ = new LocalDateTimeOfChurch(default, IanaTimeZoneId);
    }

    /// <summary>比對完整資料擁有權，不以時區變更把原事件視為另一個人或教會。</summary>
    internal bool SameOwner(CalendarScope other) =>
        OrganizationId == other.OrganizationId && ChurchId == other.ChurchId && ContactId == other.ContactId;

    /// <summary>日誌摘要省略正式範圍識別及設定值。</summary>
    public override string ToString() => nameof(CalendarScope);
}

/// <summary>固定事件的來源類型，持久化鍵使用不可重排的數值，不能以用戶提供的實體名稱選擇寫入路徑。</summary>
public enum CalendarSourceKind
{
    /// <summary>伺服器持久處理的人工登記事件。</summary>
    Manual = 1,
    /// <summary>已核對的課程會期或停課來源。</summary>
    CourseSession = 2,
    /// <summary>已確認的服事排班項目或名額。</summary>
    ServiceAssignment = 3,
    /// <summary>已確認的場地預約。</summary>
    VenueBooking = 4,
    /// <summary>同工請假已提交的正式明細。</summary>
    ApprovedLeave = 5
}

/// <summary>伺服器正式來源的種類與資料列主鍵；每次重送必須沿原值。</summary>
/// <param name="Kind">固定來源種類。</param>
/// <param name="Id">正式事件、明細或會期主鍵；多個明細用各自的正式 ID，不能以日期顯示文字代替。</param>
public readonly record struct CalendarSource(CalendarSourceKind Kind, Guid Id)
{
    /// <summary>拒絕未知種類及非正式空鍵，避免套用預設來源。</summary>
    internal void Validate()
    {
        if (Id == Guid.Empty || Kind is < CalendarSourceKind.Manual or > CalendarSourceKind.ApprovedLeave)
            throw new ArgumentException("行事曆來源需有正式識別及固定種類。");
    }
}

/// <summary>Phase 11 new_eventtype 的正式選項語意；讀寫前由 D365 adapter 驗證已發布形狀。</summary>
public enum CalendarEventType
{
    /// <summary>主日。</summary>
    Sunday = 100000000,
    /// <summary>課程。</summary>
    Course = 100000001,
    /// <summary>小組。</summary>
    SmallGroup = 100000002,
    /// <summary>服事。</summary>
    Service = 100000003,
    /// <summary>場地。</summary>
    Venue = 100000004,
    /// <summary>教會活動。</summary>
    ChurchActivity = 100000005,
    /// <summary>停課或改期的獨立強制通知來源。</summary>
    CancellationNotice = 100000006,
    /// <summary>個人事件。</summary>
    Personal = 100000007
}

/// <summary>Phase 11 new_audience 的封閉候選；任何對象實際可見仍須依當前正式權限與受眾重新驗證。</summary>
public enum CalendarAudience
{
    /// <summary>本教會受權會友。</summary>
    Everyone = 100000000,
    /// <summary>本教會受權同工。</summary>
    Staff = 100000001,
    /// <summary>本教會受權小組長。</summary>
    GroupLeaders = 100000002,
    /// <summary>正式已授權名單指定的小組。</summary>
    SmallGroup = 100000003,
    /// <summary>僅同一正式事件擁有者可見。</summary>
    Self = 100000004
}

/// <summary>Phase 11 new_eventstatus 的兩種持久狀態。</summary>
public enum CalendarEventStatus
{
    /// <summary>來源已成立且仍在日曆上。</summary>
    Scheduled = 100000000,
    /// <summary>來源已取消，保留原鍵與版本防止延遲重播復活。</summary>
    Cancelled = 100000001
}

/// <summary>一次權威交易確定的結果；網路或提交結果未知時須保留原故障，不猜測終態。</summary>
public enum CalendarWriteOutcome
{
    /// <summary>本次已套用。</summary>
    Applied = 1,
    /// <summary>同版本同內容的原意圖已存在，本次沒有寫入。</summary>
    AlreadyApplied = 2,
    /// <summary>已有較新的來源變更，舊意圖不可覆蓋。</summary>
    StaleSource = 3,
    /// <summary>同一來源版本與保存的實際意圖不一致。</summary>
    PayloadConflict = 4,
    /// <summary>提供的預期資料列版本與當前列不符。</summary>
    VersionConflict = 5,
    /// <summary>來源或範圍無權，不回任何列識別或版本。</summary>
    Forbidden = 6
}

/// <summary>原子作業結果與已授權的正式讀回資料，任何拒絕不得透露其他人的列資訊。</summary>
/// <param name="Outcome">操作完成後的確定分類。</param>
/// <param name="Id">已確認套用或相同重播的正式主鍵，其他情況為空。</param>
/// <param name="RowVersion">同正式列的當下樂觀並行版本，其他情形為空。</param>
public readonly record struct CalendarWriteReceipt(CalendarWriteOutcome Outcome, Guid? Id = null, long? RowVersion = null);

/// <summary>每次投影的已授權純值。取消帶原來源及必要欄位，讓較新取消可在舊建立之前安全保存。</summary>
/// <param name="Scope">經伺服器驗證的實際擁有者及教會時區。</param>
/// <param name="Source">從權威業務列得出的正式事件來源。</param>
/// <param name="Type">固定事件種類；停課是獨立種類。</param>
/// <param name="Audience">由業務來源及當前授權得出的受眾種類。來源正式身份必須明確區分本人與共用事件。</param>
/// <param name="Name">正式來源的顯示名稱，必須在已授權受眾內使用，最大一百字元。</param>
/// <param name="StartsAt">由該教會核定的本地時間。</param>
/// <param name="EndsAt">該教會相同時區的有效結束時間，必須大於開始瞬間。</param>
/// <param name="SourceVersion">同一來源主鍵的已提交版本，舊版不覆蓋新版。</param>
/// <param name="Status">來源正式排定或取消狀態。</param>
/// <param name="GroupId">當 Audience 為 SmallGroup 時才使用的正式名單 ID。</param>
/// <param name="ExpectedRowVersion">需要樂觀並行時傳權威列版本；未指定仍須在資料庫原子驗來源版本。</param>
public sealed record CalendarEventChange(CalendarScope Scope, CalendarSource Source, CalendarEventType Type,
    CalendarAudience Audience, string Name, LocalDateTimeOfChurch StartsAt, LocalDateTimeOfChurch EndsAt,
    long SourceVersion, CalendarEventStatus Status, Guid? GroupId = null, long? ExpectedRowVersion = null)
{
    /// <summary>以固定來源型別、正式主鍵與事件類型組成 new_eventkey；個人範圍也納入正式人員防碰撞。</summary>
    /// <returns>符合一百字元上限的 canonical ASCII 資料庫替代鍵部分。</returns>
    public string GetEventKey() => GetEventKey(Scope, Source, Type, Audience, GroupId);

    /// <summary>讓已持久化事件續用相同正式鍵守門，無需重建牆上時間或取得資源。</summary>
    internal static string GetEventKey(CalendarScope scope, CalendarSource source, CalendarEventType type,
        CalendarAudience audience, Guid? groupId)
    {
        scope.Validate();
        source.Validate();
        if (type is < CalendarEventType.Sunday or > CalendarEventType.Personal ||
            audience is < CalendarAudience.Everyone or > CalendarAudience.Self ||
            type == CalendarEventType.Personal && audience != CalendarAudience.Self ||
            audience == CalendarAudience.SmallGroup && groupId is null ||
            audience != CalendarAudience.SmallGroup && groupId.HasValue || groupId == Guid.Empty)
            throw new ArgumentException("行事曆事件種類或受眾範圍無效。");

        var key = "gs2-" + ((int)source.Kind).ToString(CultureInfo.InvariantCulture) + "-" + source.Id.ToString("N") +
            "-" + ((int)type).ToString(CultureInfo.InvariantCulture);
        return audience == CalendarAudience.Self ? key + "-" + scope.ContactId.ToString("N") : key;
    }

    /// <summary>建立依組織、教會及替代鍵算出的正式候選主鍵；持久交易仍須核對唯一鍵與正式讀回。</summary>
    public Guid GetEventId() => GetEventId(Scope, GetEventKey());

    /// <summary>用已驗替代鍵計算主鍵，供同次候選組裝避免重複驗算。</summary>
    internal static Guid GetEventId(CalendarScope scope, string eventKey) =>
        DeterministicGuid.Create("Gs2.Calendar.Event.v1", scope.OrganizationId, scope.ChurchId, eventKey);

    /// <summary>驗完整輸入後組裝正式候選。共用時鐘負責拒絕模糊或無效的教會牆上時間。</summary>
    internal CalendarEventSnapshot ToCandidate(IChurchClock clock)
    {
        var key = GetEventKey();
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || SourceVersion <= 0 || ExpectedRowVersion is <= 0 ||
            Status is not (CalendarEventStatus.Scheduled or CalendarEventStatus.Cancelled))
            throw new ArgumentException("行事曆事件內容或版本無效。");

        var (start, end) = GetUtcInterval(clock);
        return new CalendarEventSnapshot(GetEventId(Scope, key), Scope, key, Source, Type, Audience, Name,
            start, end, SourceVersion, Status, GroupId, 0);
    }

    /// <summary>介接持久欄位時使用同一組教會時區規則。拒絕不明時區、模糊時間及由時鐘錯誤回傳的本機時間。</summary>
    /// <param name="clock">由呼叫端持有的共用教會時鐘，呼叫期間借用。</param>
    /// <returns>對應 UserLocal 欄位且嚴格遞增的 UTC 兩瞬間。</returns>
    public (DateTimeOffset Start, DateTimeOffset End) GetUtcInterval(IChurchClock clock)
    {
#if NETFRAMEWORK
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(clock);
#endif
        if (StartsAt is null || EndsAt is null || StartsAt.IanaTimeZoneId != Scope.IanaTimeZoneId ||
            EndsAt.IanaTimeZoneId != Scope.IanaTimeZoneId)
            throw new ArgumentException("行事曆事件的開始與結束須使用本教會核定時區。");

        var start = clock.ToUtc(StartsAt);
        var end = clock.ToUtc(EndsAt);
        if (start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc || end <= start)
            throw new ArgumentException("行事曆事件需要有效且遞增的 UTC 時間。");

        return (new DateTimeOffset(start), new DateTimeOffset(end));
    }

    /// <summary>不在一般記錄展開事件名稱、時間或個人範圍。</summary>
    public override string ToString() => nameof(CalendarEventChange);
}

/// <summary>已提交事件的獨立純值快照，交付前仍需核對當次請求與受眾。</summary>
/// <param name="Id">正式資料庫主鍵。</param>
/// <param name="Scope">已核對的正式擁有權。</param>
/// <param name="EventKey">與資料庫替代鍵一致的固定識別。</param>
/// <param name="Source">產生事件的正式業務來源。</param>
/// <param name="Type">正式事件種類。</param>
/// <param name="Audience">目前保存的受眾種類，不能代替使用者驗權。</param>
/// <param name="Name">限定受眾內的顯示名稱。</param>
/// <param name="StartsAtUtc">正規 UTC 起點。</param>
/// <param name="EndsAtUtc">正規 UTC 終點。</param>
/// <param name="SourceVersion">最後套用的正式來源版本。</param>
/// <param name="Status">正式排定或已取消狀態。</param>
/// <param name="GroupId">可選指定正式小組。</param>
/// <param name="RowVersion">正式資料儲存的列版本。</param>
public sealed record CalendarEventSnapshot(Guid Id, CalendarScope Scope, string EventKey, CalendarSource Source,
    CalendarEventType Type, CalendarAudience Audience, string Name, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    long SourceVersion, CalendarEventStatus Status, Guid? GroupId, long RowVersion)
{
    /// <summary>停課或改期事件不能由使用者關閉；後續通知責任仍由權威派送服務負責。</summary>
    public bool IsMandatory => Type == CalendarEventType.CancellationNotice;

    /// <summary>一般診斷不可展開事件名稱、來源、時間或個人範圍。</summary>
    public override string ToString() => nameof(CalendarEventSnapshot);
}

/// <summary>事件持久交易的窄邊界，由場地、差勤、課程及服事的版本化來源意圖共同使用。</summary>
public interface ICalendarEventWriter
{
    /// <summary>
    /// 同一交易重驗來源、權限、教會、受眾與列版本，再依 new_eventkey 及正式主鍵原子套用。
    /// 同版同內容先識別重播，舊版或衝突不覆寫。交易結果未知只沿原正式鍵對帳；已確認提交不因晚到取消變更結果。
    /// </summary>
    Task<CalendarWriteReceipt> ApplyAsync(CalendarEventChange change, CancellationToken cancellationToken);
}
