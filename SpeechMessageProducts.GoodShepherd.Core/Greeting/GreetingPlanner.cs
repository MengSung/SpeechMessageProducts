/*
檔案整體說明
目的與定位：G2-4 生日及結婚紀念日的 Core 純規劃器，將已驗單一教會的 Contact 資料頁轉為 F4 一次性工作候選。
主要功能與流程：以權威排程的台北 03:00 作七個曆日的起點，使用教會當次有效發送時間產生 UTC 候選。
處理跨年、平年 2/29 改在 2/28，空日期與舊 sentinel 不排。原日期版次與本地應發日分別供執行重驗及固定業務鍵。
使用邊界與維護：呼叫端借用已驗組織、教會與有界分頁，頁內重複、跨教會或無效日期拒絕整頁。
規劃器只借用共用時鐘，不保留 Contact、日期原值或候選快取，不持有連線、計時器、背景工作或排程權限。
輸出沒有原生日、原結婚日期、姓名、LINE 識別或票證；離開單次呼叫後由呼叫端擁有純值。
執行者必須重驗原日時、當天、現行政策、適用同意、個人明確開啟與有效綁定。候選不代表同意或已排程，
實際 F4、資料庫去重、教會每日上限及送達由後續各自擁有者負責。合成測試鎖定雙目標純規則。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Care;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Greeting;

/// <summary>已由呼叫端驗證的規劃範圍。正式 ID 只用於查詢及穩定鍵分區。</summary>
/// <param name="OrganizationId">部署確認的權威組織 ID。</param>
/// <param name="ChurchId">本次資料頁唯一可包含的正式教會 ID。</param>
public readonly record struct GreetingScope(Guid OrganizationId, Guid ChurchId);

/// <summary>G2-4 規劃允許的兩種固定事件，對應 G2-0 已發布祝福紀錄之選項值。</summary>
public enum GreetingEventKind
{
    /// <summary>會友的生日。</summary>
    Birthday = 100000000,
    /// <summary>會友的結婚紀念日。</summary>
    WeddingAnniversary = 100000001
}

/// <summary>一列正式會友的最小規劃輸入，原日期由呼叫端的同範圍查詢和時區轉換提供。</summary>
/// <param name="Scope">依 Contact 所屬帳戶與目前資料租約核對的組織及教會。</param>
/// <param name="ContactId">正式 Contact 主鍵，不能以顯示名稱或查詢排序代替。</param>
/// <param name="Birthday">已從來源正規化的 Unspecified 午夜曆日。缺值表示不可規劃此事件。</param>
/// <param name="WeddingAnniversary">已正規化的結婚曆日。整個頁面不持有聯絡、綁定或權益資料。</param>
public readonly record struct GreetingContact(GreetingScope Scope, Guid ContactId, DateTime? Birthday,
    DateTime? WeddingAnniversary)
{
    /// <summary>一般診斷輸出只含名稱，不重現出生與結婚原日期、組織或會友識別。</summary>
    public override string ToString() => nameof(GreetingContact);
}

/// <summary>供 F4 轉接建立一次性工作的純值。日期版次由執行端重算，不能授予任何讀取或發送權限。</summary>
/// <param name="Scope">固定的組織與教會分區。</param>
/// <param name="ContactId">工作執行時須重新讀取的正式會友。</param>
/// <param name="Kind">執行時使用的固定事件分類。</param>
/// <param name="OccurrenceDate">目的年度的台北發送曆日，Kind 為 Unspecified 午夜。</param>
/// <param name="DateVersion">基於原日期、原正式範圍及類型的內容版次，僅供同一原意圖重驗。</param>
/// <param name="RunAtUtc">由目的曆日與當次教會供應的時間換算而成，offset 恆為零。</param>
/// <param name="BusinessKey">F4 需要的固定 ASCII 業務鍵。本地應發日或版次不同即為不同候選。</param>
public readonly record struct GreetingScheduleCandidate(GreetingScope Scope, Guid ContactId, GreetingEventKind Kind,
    DateTime OccurrenceDate, Guid DateVersion, DateTimeOffset RunAtUtc, string BusinessKey)
{
    /// <summary>一般診斷輸出不帶會友、版次、日期或工作鍵，只有上游明確序列化可傳送契約欄位。</summary>
    public override string ToString() => nameof(GreetingScheduleCandidate);
}

/// <summary>只消費純值的單頁規劃器，可由多教會並行呼叫而不共用當次候選或授權資料。</summary>
/// <param name="clock">借用由外部擁有的共用教會時鐘，只使用其時區轉換方法。</param>
public sealed class GreetingPlanner(IChurchClock clock)
{
    private const string Taipei = "Asia/Taipei";
    private const int Days = 7;
    private const int PageSize = 500;
    private static readonly TimeSpan PlanAt = TimeSpan.FromHours(3);

    /// <summary>驗證完整資料頁後才回傳分離的工作候選。七天包含原排程本地日及其後六日。</summary>
    /// <param name="scope">上游已驗本次資料頁的固定正式範圍。</param>
    /// <param name="scheduledAtUtc">實際工作應觸發的 UTC 瞬間，台北時間須為 03:00。補跑仍使用原排程瞬間。</param>
    /// <param name="sendTime">從已驗教會設定讀出的整分鐘時間，傳入本地 00:00 至 23:59。</param>
    /// <param name="contacts">已驗並完整物化的單一教會頁面，至多 500 筆。上游負責跨頁穩定順序與完整性。</param>
    /// <param name="ct">原排程取消訊號。規劃可中止且不發佈部分結果。</param>
    public IReadOnlyList<GreetingScheduleCandidate> PlanPage(GreetingScope scope, DateTimeOffset scheduledAtUtc,
        TimeSpan sendTime, IReadOnlyList<GreetingContact> contacts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (contacts is null) throw new ArgumentNullException(nameof(contacts));
#else
        ArgumentNullException.ThrowIfNull(contacts);
#endif
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty)
            throw new ArgumentException("祝福規劃需要已驗證的正式教會與組織。", nameof(scope));
        if (sendTime < TimeSpan.Zero || sendTime >= TimeSpan.FromDays(1) || sendTime.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException("祝福發送時間必須為教會當地整分鐘。", nameof(sendTime));
        if (scheduledAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("祝福規劃時間必須是 UTC。", nameof(scheduledAtUtc));
        var local = clock.ToChurchTime(scheduledAtUtc.UtcDateTime, Taipei);
        if (local.TimeOfDay != PlanAt)
            throw new ArgumentException("祝福規劃須指定台北 03:00 的觸發瞬間。", nameof(scheduledAtUtc));
        var count = contacts.Count;
        if (count is < 0 or > PageSize)
            throw new ArgumentException("祝福規劃頁面超出可處理範圍。", nameof(contacts));

        var from = local.Date;
        var end = from.AddDays(Days);
        var ids = new HashSet<Guid>();
        var results = new List<GreetingScheduleCandidate>();
        for (var index = 0; index < count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var contact = contacts[index];
            if (contact.Scope != scope || contact.ContactId == Guid.Empty || !ids.Add(contact.ContactId))
                throw new ArgumentException("祝福規劃頁面含異教會、缺漏或重複的正式會友。", nameof(contacts));

            AddCandidate(results, contact, GreetingEventKind.Birthday, contact.Birthday, from, end, sendTime);
            AddCandidate(results, contact, GreetingEventKind.WeddingAnniversary, contact.WeddingAnniversary, from, end, sendTime);
        }

        ct.ThrowIfCancellationRequested();
        return results.AsReadOnly();
    }

    /// <summary>計算目前來源日期的正式版次。執行端應使用同組織最新讀回的原曆日重算後比對候選。</summary>
    /// <param name="scope">現行資料權威驗證的正式組織和教會。</param>
    /// <param name="contactId">本次已重驗的正式 Contact。</param>
    /// <param name="kind">目前重查的生日或結婚紀念日。</param>
    /// <param name="origin">原資料權威欄位正規化後的曆日。空或未知時沒有可用版次。</param>
    /// <returns>原欄位變更或移除後，現行版次必須與舊工作不同。輸出不包含原曆日明文。</returns>
    public static Guid? DateVersion(GreetingScope scope, Guid contactId, GreetingEventKind kind, DateTime? origin)
    {
        if (scope.OrganizationId == Guid.Empty || scope.ChurchId == Guid.Empty || contactId == Guid.Empty)
            throw new ArgumentException("祝福日期版次需要完整正式範圍。", nameof(scope));
        if (kind is not (GreetingEventKind.Birthday or GreetingEventKind.WeddingAnniversary))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (origin is not { } date || date == default || date.Year == ContactAnniversaryRule.UnknownYear)
            return null;
        if (date.Kind != DateTimeKind.Unspecified || date.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("祝福欄位須先正規化為已驗教會的曆日。", nameof(origin));

        return DeterministicGuid.Create("Gs2.Greeting.OriginDate.v1", scope.OrganizationId, scope.ChurchId,
            contactId, (int)kind, date);
    }

    /// <summary>以原日期在目標年度計算一次發送日期。待發區間若橫跨新年，允許推進到下一年候選。</summary>
    private void AddCandidate(List<GreetingScheduleCandidate> results, GreetingContact contact, GreetingEventKind kind,
        DateTime? origin, DateTime from, DateTime end, TimeSpan sendTime)
    {
        if (DateVersion(contact.Scope, contact.ContactId, kind, origin) is not { } version)
            return;
        var original = origin.GetValueOrDefault();
        var occurrence = InYear(original, from.Year);
        if (occurrence < from && from.Year != end.Year)
            occurrence = InYear(original, end.Year);
        if (occurrence < from || occurrence >= end || occurrence < original)
            return;

        var run = clock.ToUtc(new LocalDateTimeOfChurch(occurrence.Add(sendTime), Taipei));
        var businessKey = BusinessKey(version, occurrence);
        results.Add(new GreetingScheduleCandidate(contact.Scope, contact.ContactId, kind, occurrence, version,
            new DateTimeOffset(run), businessKey));
    }

    /// <summary>日期版次與應發日均屬原候選，供後續工作核對完整 F4 鍵。</summary>
    internal static string BusinessKey(Guid version, DateTime occurrence) =>
        DeterministicGuid.Create("Gs2.Greeting.Schedule.v1", version, occurrence).ToString("N");

    /// <summary>只有原 2/29 在平年轉為 2/28，正常的 2/28 不修改成 2/29。</summary>
    internal static DateTime InYear(DateTime origin, int year) => new(year, origin.Month,
        origin.Month == 2 && origin.Day == 29 && !DateTime.IsLeapYear(year) ? 28 : origin.Day);
}
