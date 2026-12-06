/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 小組回報使用的資料契約及保存流程。每一教會的小組在
同一伺服器週鍵只可有一張已提交回報，回報同時保存送出時的牧養路徑與出席關聯。
主要功能與流程：呼叫端完成目前角色和小組歸屬驗證後，依伺服器時鐘產生週鍵。
先查同一正式鍵，首次提交才讀 G1-6 路徑和 G2-1 出席投影並交給原子資料端。
使用邊界與維護：相依由外層 Web 或工作範圍擁有，本檔不開連線或快取。代禱、
備註只交回報資料端，保存期限由資料端控制，離開操作不留私人敘述副本。權威範圍
或來源完整性發生錯誤就拋出，不以其他教會或舊版資料替代。呼叫取消在交易前阻止
送交，交易送出後由資料端判定或依原鍵查回，不能另建一張。離線測試驗證路徑、週界
與交易契約，跨程序寫入由正式資料端驗收。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

/// <summary>已核對的部署組織及教會正式識別；本純值不能替代呼叫端的當次授權。</summary>
/// <param name="OrganizationId">固定部署的組織 GUID。</param>
/// <param name="ChurchId">同組織內的正式教會 Account GUID。</param>
public readonly record struct WeeklyScope(Guid OrganizationId, Guid ChurchId)
{
    /// <summary>拒絕預設或不完整的值，避免查到非預期的預設教會。</summary>
    internal void Validate()
    {
        if (OrganizationId == Guid.Empty || ChurchId == Guid.Empty)
            throw new ArgumentException("週報需要正式組織與教會識別。");
    }
}

/// <summary>教會及台北星期日午夜組成的週查詢範圍；時間界線與 G2-1 保持一致。</summary>
/// <param name="Scope">當次已核對的組織及教會。</param>
/// <param name="LocalSunday">無 Kind 的台北週日午夜，每週星期六 00:00 轉入下一週。</param>
public readonly record struct WeeklyPeriod(WeeklyScope Scope, DateTime LocalSunday)
{
    /// <summary>G2-0 已存在的八字元欄位使用不依文化而變的台北週日日期。</summary>
    public string WeekKey => LocalSunday.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>依權威伺服器 UTC 瞬間與共用教會時鐘計算週鍵，不讀取伺服器本機時區。</summary>
    /// <param name="scope">已核對的部署組織及目標教會。</param>
    /// <param name="clock">外層所擁有的共用教會時鐘。</param>
    /// <param name="now">取自伺服器的當次時間，讓交易與週鍵共用一個瞬間。</param>
    public static WeeklyPeriod At(WeeklyScope scope, IChurchClock clock, DateTimeOffset now)
    {
        scope.Validate();
        var date = clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date;
        var period = new WeeklyPeriod(scope, date.AddDays(1 - ((int)date.DayOfWeek + 1) % 7));
        period.Validate();
        return period;
    }

    /// <summary>在 I/O 邊界拒絕預設日期及冒充台北週鍵的有時區日期。</summary>
    internal void Validate()
    {
        Scope.Validate();
        if (LocalSunday.Kind != DateTimeKind.Unspecified || LocalSunday.TimeOfDay != TimeSpan.Zero ||
            LocalSunday.DayOfWeek != DayOfWeek.Sunday)
            throw new ArgumentException("週報需要台北星期日午夜週鍵。");
    }
}

/// <summary>目前回報或週名冊的權威正式小組與區；名稱和歷史路徑由已核對的牧養樹提供。</summary>
/// <param name="Scope">已核對的該小組教會。</param>
/// <param name="GroupId">目前小組的正式牧養節點 GUID。</param>
/// <param name="AreaId">該小組的正式上層區域 GUID，須確實出現在路徑中。</param>
public sealed record WeeklyGroup(WeeklyScope Scope, Guid GroupId, Guid AreaId)
{
    /// <summary>先核對同教會與根至小組的區域歸屬，錯誤時禁止寫入或發布。</summary>
    internal bool OwnsPath(PastoralPathSnapshot path) =>
        path is not null && path.OrganizationId == Scope.OrganizationId && path.ChurchId == Scope.ChurchId &&
        path.Nodes.Count >= 2 && path.Nodes[path.Nodes.Count - 1].Id == GroupId &&
        GroupId != AreaId && path.Nodes.Any(node => node.Id == AreaId);
}

/// <summary>回報輸入，只承載計數與可選敘述，沒有信任或路由欄位。</summary>
/// <param name="Present">小組長回報的實際出席人數，零為有效數值。</param>
/// <param name="Newcomers">同次回報的新朋友人數，不能大於出席人數。</param>
/// <param name="Prayer">可選代禱，最長 500 字元，不應輸入病名或可識別個資。</param>
/// <param name="Notes">可選備註，最長 500 字元，不應輸入可識別個資。</param>
public sealed record WeeklySubmission(int Present, int Newcomers, string? Prayer, string? Notes)
{
    /// <summary>在讀取資料或取租約前核對欄位上限，允許敘述內的常見換行與定位字元。</summary>
    public bool IsValid() => Present is >= 0 and <= 10000 && Newcomers >= 0 && Newcomers <= Present &&
        IsValidText(Prayer) && IsValidText(Notes);

    /// <summary>阻擋異常控制字元與超長敘述，不重寫使用者提供的有效文字。</summary>
    private static bool IsValidText(string? value) => value is null || value.Length <= 500 &&
        !value.Any(character => char.IsControl(character) && character != '\r' && character != '\n' && character != '\t');
}

/// <summary>正式回報資料，由原子 writer 確認身份。提交路徑與當時出席關聯不受目前牧養樹更新影響。</summary>
public sealed class WeeklyReport
{
    /// <summary>保留正式主鍵，重送讀回原列時沿用原值。</summary>
    public Guid Id { get; }
    /// <summary>回報儲存所用的正式組織、教會與台北週鍵。</summary>
    public WeeklyPeriod Period { get; }
    /// <summary>該週回報的小組正式節點識別。</summary>
    public Guid GroupId { get; }
    /// <summary>提交當時的小組上層區域正式識別。</summary>
    public Guid AreaId { get; }
    /// <summary>原始路徑純值，展示時沿用原區域與名稱。</summary>
    public PastoralPathSnapshot Path { get; }
    /// <summary>伺服器確認的 UTC 提交時間。</summary>
    public DateTimeOffset SubmittedAtUtc { get; }
    /// <summary>原回報內容，只能由已授權的資料端存取，不得放入週報公開投影。</summary>
    public WeeklySubmission Content { get; }
    /// <summary>提交時已驗的小組出席列正式識別，可由資料端建立一對多關聯。</summary>
    public IReadOnlyList<Guid> AttendanceIds { get; }
    /// <summary>同一部署組織內可以直接交給 G2-0 的 100 字元替代鍵欄，組織由實際連線隔離。</summary>
    public string DedupeKey => $"{Period.Scope.ChurchId:N}_{GroupId:N}_{Period.WeekKey}";

    /// <summary>建構可交付原子 writer 或由權威資料讀回的純值，核對路徑並斷開出席清單參照。</summary>
    /// <param name="id">伺服器產生或已持久化的回報主鍵。</param>
    /// <param name="period">本週正式範圍。</param>
    /// <param name="group">回報提交當時的正式小組與區域。</param>
    /// <param name="path">提交當時同一教會的完整牧養路徑。</param>
    /// <param name="submittedAtUtc">當次提交的 UTC 瞬間。</param>
    /// <param name="content">經限制大小與計數的回報內容。</param>
    /// <param name="attendanceIds">提交當時由權威查詢確認的出席正式 ID 清單。</param>
    public WeeklyReport(Guid id, WeeklyPeriod period, WeeklyGroup group, PastoralPathSnapshot path,
        DateTimeOffset submittedAtUtc, WeeklySubmission content, IReadOnlyList<Guid> attendanceIds)
    {
        period.Validate();
        if (id == Guid.Empty || group.Scope != period.Scope || !group.OwnsPath(path) ||
            submittedAtUtc.Offset != TimeSpan.Zero || !content.IsValid() ||
            attendanceIds.Count > WeeklyAttendanceRules.MaximumRows)
            throw new ArgumentException("週報候選的正式識別、路徑或欄位無效。");
        var ids = attendanceIds.ToArray();
        if (ids.Any(id => id == Guid.Empty) || new HashSet<Guid>(ids).Count != ids.Length)
            throw new ArgumentException("週報候選含無效或重複的出席識別。");
        Id = id;
        Period = period;
        GroupId = group.GroupId;
        AreaId = group.AreaId;
        Path = path;
        SubmittedAtUtc = submittedAtUtc;
        Content = content;
        AttendanceIds = Array.AsReadOnly(ids);
    }
}

/// <summary>本週回報持久化邊界，實作須限定當次固定組織和教會並歸還資料租約。</summary>
public interface IWeeklyReportStore
{
    /// <summary>依同教會、小組及週查唯一正式回報，零筆回空值，重複時拒絕並保留衝突供診斷。</summary>
    Task<WeeklyReport?> FindAsync(WeeklyPeriod period, Guid groupId, CancellationToken cancellationToken);

    /// <summary>
    /// 以資料庫 Active 替代鍵執行原子建立，再確認回報與出席關聯完整；已存在者回讀原列。
    /// 若 1.5 舊鍵存在同週原列，須先權威識別、重讀或回報衝突，不可新增重複列。
    /// 回應不明時只按原鍵查回，不盲送第二次建立，不得覆寫已提交路徑與內容。
    /// </summary>
    Task<WeeklyReport> CreateOnceAsync(WeeklyReport candidate, CancellationToken cancellationToken);

    /// <summary>取得同範圍完整回報與適用的權威週名冊；分類由資料端核對，不足或超限時拒絕。</summary>
    Task<WeeklyRollupSource> ReadSourceAsync(WeeklyPeriod period, CancellationToken cancellationToken);
}

/// <summary>由 G2-1 的權威查詢轉接小組聚會資料，不把匯入、缺席或主日用作小組出席。</summary>
public interface IWeeklyAttendanceQuery
{
    /// <summary>傳回同週的一致純值投影，只含有效小組聚會；按非空 groupId 限縮，禁止默默截斷或退回其他範圍。</summary>
    Task<IReadOnlyList<WeeklyAttendance>> ReadWeekAsync(WeeklyPeriod period, Guid? groupId, CancellationToken cancellationToken);
}

/// <summary>權威出席讀端轉接的正式小組簽到純值，只有 Core 在操作內使用聯絡人識別驗重。</summary>
/// <param name="Id">出席資料庫正式列識別。</param>
/// <param name="Period">出席列對應的正式組織、教會及週鍵。</param>
/// <param name="GroupId">出席當時資料列所屬的正式小組。</param>
/// <param name="ContactId">出席正式聯絡人，同一教會週鍵的同類聚會只能一筆。</param>
public sealed record WeeklyAttendance(Guid Id, WeeklyPeriod Period, Guid GroupId, Guid ContactId);

/// <summary>統一驗證出席投影；任何筆有正式鍵、教會、週或一人一組識別衝突即拒絕全部。</summary>
internal static class WeeklyAttendanceRules
{
    /// <summary>候選最多保留一萬筆已核對的純值，超過必須由產品規格另定分批方案。</summary>
    internal const int MaximumRows = 10000;

    /// <summary>核對單週出席完整集合；指定小組時，查到其他小組屬來源故障。</summary>
    internal static void Validate(IReadOnlyList<WeeklyAttendance> rows, WeeklyPeriod period, Guid? groupId)
    {
        if (rows.Count > MaximumRows) throw new InvalidOperationException("週報出席候選超過上限。");
        var ids = new HashSet<Guid>();
        var contacts = new HashSet<Guid>();
        foreach (var row in rows)
            if (row is null || row.Period != period || row.Id == Guid.Empty || row.GroupId == Guid.Empty ||
                row.ContactId == Guid.Empty || (groupId is Guid expected && row.GroupId != expected) ||
                !ids.Add(row.Id) || !contacts.Add(row.ContactId))
                throw new InvalidOperationException("週報出席來源含範圍錯誤或重複正式識別。");
    }
}

/// <summary>表單從前一週延遲送出時的預期業務衝突，在權威查詢或異動前拒絕。</summary>
public sealed class WeeklyPeriodChangedException() : InvalidOperationException("週報表單已跨週。");

/// <summary>以已驗小組提交一週一報，保存原始牧養路徑，並讓資料端決定競爭下的唯一正式列。</summary>
/// <param name="trees">G1-6 已驗教會牧養樹讀取器，短期借用。</param>
/// <param name="reports">執行同鍵原子提交及權威重讀的資料端。</param>
/// <param name="clock">共用伺服器及教會時鐘，無本服務自己的 timer。</param>
/// <param name="attendance">G2-1 小組聚會完整查詢的轉接界面。</param>
public sealed class WeeklyReportService(IPastoralTreeReader trees, IWeeklyReportStore reports,
    IChurchClock clock, IWeeklyAttendanceQuery attendance)
{
    /// <summary>驗證輸入後查同一正式週鍵；首次提交擷取並核對同教會路徑，競爭或重送回讀原列。</summary>
    /// <param name="group">經外層即時核對小組長權限及教會的正式小組。</param>
    /// <param name="content">本次可保存的計數、代禱和備註。</param>
    /// <param name="cancellationToken">當次請求取消訊號，傳遞給各借入來源及交易。</param>
    /// <param name="expectedWeek">可選的上一個表單週鍵，僅作過期比對；正式鍵仍由伺服器產生。</param>
    /// <returns>由資料端確認的原正式列，不因後到取消假稱寫入未發生。</returns>
    public async Task<WeeklyReport> SubmitAsync(WeeklyGroup group, WeeklySubmission content,
        CancellationToken cancellationToken, string? expectedWeek = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (group.GroupId == Guid.Empty || group.AreaId == Guid.Empty || !content.IsValid())
            throw new ArgumentException("週報輸入無效。");
        var now = clock.UtcNow.ToUniversalTime();
        var period = WeeklyPeriod.At(group.Scope, clock, now);
        if (expectedWeek is not null && !string.Equals(expectedWeek, period.WeekKey, StringComparison.Ordinal))
            throw new WeeklyPeriodChangedException();
        var previous = await reports.FindAsync(period, group.GroupId, cancellationToken).ConfigureAwait(false);
        if (previous is not null) return Confirm(previous, period, group.GroupId);
        var tree = await trees.ReadAsync(group.Scope.OrganizationId, group.Scope.ChurchId, cancellationToken).ConfigureAwait(false);
        var path = tree?.FindPath(group.GroupId);
        if (path is null || !group.OwnsPath(path))
            throw new InvalidOperationException("週報提交的教會牧養路徑無效。");
        var records = await attendance.ReadWeekAsync(period, group.GroupId, cancellationToken).ConfigureAwait(false);
        WeeklyAttendanceRules.Validate(records, period, group.GroupId);
        cancellationToken.ThrowIfCancellationRequested();
        var id = DeterministicGuid.Create("Gs2.Weekly.Report.v1", group.Scope.OrganizationId, group.Scope.ChurchId,
            group.GroupId, period.LocalSunday);
        var candidate = new WeeklyReport(id, period, group, path, now, content,
            records.Select(record => record.Id).ToArray());
        var persisted = await reports.CreateOnceAsync(candidate, cancellationToken).ConfigureAwait(false);
        return Confirm(persisted, period, group.GroupId);
    }

    /// <summary>哪怕資料端已確認提交，也只交付當次範圍的正式主鍵，防止錯分區回讀。</summary>
    private static WeeklyReport Confirm(WeeklyReport? report, WeeklyPeriod period, Guid groupId)
    {
        if (report is null || report.Period != period || report.GroupId != groupId)
            throw new InvalidOperationException("週報持久化回執與正式範圍不符。");
        return report;
    }
}
