/*
 * 檔案整體說明
 *
 * 目的與定位：以強型別值定義差勤人員範圍、申請、已驗審核決定及可回傳的單張請假快照。
 * 主要功能與流程：建構快照時驗日期、逐日正式 ID、順序、時數及狀態；複製集合後供交易與授權回應使用。
 * 使用邊界與維護：主機提供 F6/F8 已驗證租戶與 Contact，權威交易再驗目前旗標與審核。值不持有憑證或資源。
 * 失敗與驗證：不完整、重複明細 ID、超過每日八小時或結案狀態錯位時拒絕整張快照，測試以合成案例驗證。
 */
using System;
using System.Collections.Generic;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>由伺服器已驗 F6/F8 身分建立的當次教會範圍；權威仍須查驗業務授權。</summary>
/// <param name="TenantId">已驗證的所屬教會唯一識別。</param>
/// <param name="ContactId">該教會內已驗證的使用者正式 Contact。</param>
public readonly record struct LeaveActorScope(Guid TenantId, Guid ContactId)
{
    /// <summary>空識別無法形成授權範圍，拒絕進入資料層。</summary>
    internal void Validate()
    {
        if (TenantId == Guid.Empty || ContactId == Guid.Empty)
            throw new LeaveRuleException(LeaveRuleFailure.Forbidden);
    }
}

/// <summary>傳輸層申請候選。核心用已驗教會與人員衍生持久化索引；呼叫端提供的字串不授權。</summary>
/// <param name="RequestKey">同案重送關聯值，接受有界 ASCII 識別碼。</param>
/// <param name="LeaveTypeCode">教會確認生效的假別代碼。</param>
/// <param name="DeputyContactId">需重新驗證為同教會有效員工的代理人資料庫 ID。</param>
/// <param name="StartsAtLocal">起始教會牆上時間，採含起點的整分鐘。</param>
/// <param name="EndsAtLocal">結束教會牆上時間，採不含終點的整分鐘。</param>
public readonly record struct LeaveApplication(string RequestKey, string LeaveTypeCode, Guid DeputyContactId,
    DateTime StartsAtLocal, DateTime EndsAtLocal);

/// <summary>由已驗 F9 的主機路徑送入當次決定；儲存邊界仍驗完整關聯、授權及原子版本。</summary>
/// <param name="RequestId">待處理請假單正式主鍵。</param>
/// <param name="ApprovalId">共同審核服務的審核記錄主鍵。</param>
/// <param name="ExpectedVersion">預覽決定時的請假單版本。</param>
/// <param name="Approved">經共同審核驗證的同意或退回結果。</param>
public readonly record struct LeaveApprovalDecision(Guid RequestId, Guid ApprovalId, long ExpectedVersion, bool Approved);

/// <summary>先查審核決定的可執行狀態；所有寫入都重新查驗資料，預覽結果無授權效期。</summary>
public enum LeaveDecisionReadiness
{
    /// <summary>觀察到當前範圍、階段與版本一致。</summary>
    Ready = 1,

    /// <summary>同一件 F9 決定已完成產品交易，重送不再入帳。</summary>
    AlreadyApplied
}

/// <summary>請假單供業務與查詢共同使用的交易狀態。</summary>
public enum LeaveRequestStatus
{
    /// <summary>當前階段等待 F9 決定，尚未入帳。</summary>
    Pending = 1,

    /// <summary>已通過終關，可由颱風停班更正已入帳分鐘。</summary>
    Approved,

    /// <summary>本申請被退回；不占用額度或代理安排。</summary>
    Rejected
}

/// <summary>請假依序經代理、主管與條件式第二層，結案後不接受新決定。</summary>
public enum LeaveApprovalStage
{
    /// <summary>由申請人所選同教會同工確認代理。</summary>
    Deputy = 1,

    /// <summary>由權威設定的直屬主管決定。</summary>
    Supervisor,

    /// <summary>達教會假別的版本化門檻才啟用。</summary>
    SecondApprover,

    /// <summary>已核准或退回，沒有待加工決定。</summary>
    Closed
}

/// <summary>GS-D8 教會已確認的假別設定版本，申請保留該純值作為後續履約依據。</summary>
/// <param name="Code">同教會的穩定假別代碼。</param>
/// <param name="Version">須為正值，版本由權威資料提供。</param>
/// <param name="MinimumMinutes">請假最小分鐘單位，須介於 1 與 480。</param>
/// <param name="TracksBalance">是否需在送達及終關查驗有限額度。</param>
/// <param name="SecondApprovalThresholdMinutes">啟用第二層的包含式分鐘門檻，空值代表不啟用。</param>
public readonly record struct LeaveTypePolicy(string Code, int Version, int MinimumMinutes, bool TracksBalance,
    int? SecondApprovalThresholdMinutes = null)
{
    /// <summary>防止缺欄、非法代碼及未確認來源轉成可用計量政策。</summary>
    internal void Validate()
    {
        if (!LeaveRequestService.IsIdentifier(Code, 64) || Version <= 0 || MinimumMinutes is < 1 or > 480 ||
            SecondApprovalThresholdMinutes is <= 0 or > (480 * LeaveCalculator.MaximumRequestDays))
            throw new ArgumentException("Invalid leave policy.");
    }
}

/// <summary>與請假單資料庫主鍵關聯的一天明細，時數更正時保留原主鍵。</summary>
/// <param name="Id">正式明細主鍵，建單時由伺服器產生且不得重複。</param>
/// <param name="LocalDate">教會本地分鐘明細所屬日期。</param>
/// <param name="Minutes">實際扣除分鐘，停班或休息日可為零。</param>
public readonly record struct LeaveRequestDay(Guid Id, DateTime LocalDate, int Minutes)
{
    /// <summary>供畫面顯示的時數；精確入帳永遠使用整數分鐘。</summary>
    public decimal Hours => Minutes / 60m;
}

/// <summary>單張請假單完成驗證的不可變快照，讀者可安全發布限定欄位。</summary>
public sealed class LeaveRequestSnapshot
{
    /// <summary>依權威案單資料重建完整快照，檢查逐日陣列與狀態，無有效完整結果就不發布。</summary>
    public LeaveRequestSnapshot(Guid id, Guid tenantId, Guid applicantContactId, Guid deputyContactId, LeaveTypePolicy policy,
        DateTime startsAtLocal, DateTime endsAtLocal, LeaveRequestStatus status, LeaveApprovalStage stage,
        long version, IReadOnlyList<LeaveRequestDay> days, CalendarScope calendarScope)
    {
        LeaveCalculator.ValidateInterval(startsAtLocal, endsAtLocal);
        policy.Validate();
        calendarScope.Validate();
        if (calendarScope.ChurchId != tenantId || calendarScope.ContactId != applicantContactId)
            throw new ArgumentException("The leave calendar scope does not match its request.", nameof(calendarScope));
        if (id == Guid.Empty || tenantId == Guid.Empty || applicantContactId == Guid.Empty || deputyContactId == Guid.Empty ||
            applicantContactId == deputyContactId || version <= 0 ||
            status is < LeaveRequestStatus.Pending or > LeaveRequestStatus.Rejected ||
            stage is < LeaveApprovalStage.Deputy or > LeaveApprovalStage.Closed ||
            (status == LeaveRequestStatus.Pending) == (stage == LeaveApprovalStage.Closed))
            throw new ArgumentException("Invalid leave request scope or state.");

        int count = (endsAtLocal.AddTicks(-1).Date - startsAtLocal.Date).Days + 1;
        if (days is null || days.Count != count)
            throw new ArgumentException("Invalid leave detail count.", nameof(days));

        var ids = new HashSet<Guid>();
        var copy = new LeaveRequestDay[count];
        int total = 0;
        for (int index = 0; index < copy.Length; index++)
        {
            var day = days[index];
            if (day.Id == Guid.Empty || !ids.Add(day.Id) || !LeaveCalculator.IsLocalDate(day.LocalDate) ||
                day.LocalDate != startsAtLocal.Date.AddDays(index) || day.Minutes is < 0 or > 480)
                throw new ArgumentException("Invalid leave detail identity or minutes.", nameof(days));
            copy[index] = day;
            total += day.Minutes;
        }

        Id = id;
        TenantId = tenantId;
        ApplicantContactId = applicantContactId;
        DeputyContactId = deputyContactId;
        Policy = policy;
        StartsAtLocal = startsAtLocal;
        EndsAtLocal = endsAtLocal;
        Status = status;
        Stage = stage;
        Version = version;
        CalendarScope = calendarScope;
        Days = Array.AsReadOnly(copy);
        TotalMinutes = total;
    }

    /// <summary>伺服器衍生的正式案單 ID，同組織同人的同一申請應以資料庫唯一鍵保存。</summary>
    public Guid Id { get; }

    /// <summary>案單的教會資料庫 ID，不能作為 caller 的授權來源。</summary>
    public Guid TenantId { get; }

    /// <summary>申請同工的教會成員 ID，顯示前仍須通過應用領域授權。</summary>
    public Guid ApplicantContactId { get; }

    /// <summary>此案選定的代理成員 ID，重送不可換代理人。</summary>
    public Guid DeputyContactId { get; }

    /// <summary>申請當下生效的假別代碼，額度依此代碼及教會成員隔離。</summary>
    public string LeaveTypeCode => Policy.Code;

    /// <summary>已套用的假別版本，後續配置變動不重算已成立申請。</summary>
    public int LeaveTypeVersion => Policy.Version;

    /// <summary>持久化核准政策，避免跨次交易重新解讀已提交申請。</summary>
    public LeaveTypePolicy Policy { get; }

    /// <summary>教會本地起點，包含於請假區間。</summary>
    public DateTime StartsAtLocal { get; }

    /// <summary>教會本地終點，排除於請假區間。</summary>
    public DateTime EndsAtLocal { get; }

    /// <summary>交易已保存的狀態，不能取代最新審核授權。</summary>
    public LeaveRequestStatus Status { get; }

    /// <summary>交易已保存的審核階段，用於 F9 待決事件關聯。</summary>
    public LeaveApprovalStage Stage { get; }

    /// <summary>每次條件更新增加的版本，權威層以原版本 CAS。</summary>
    public long Version { get; }

    /// <summary>送件時的已驗組織、同工及教會時區快照。案單更新保留原值，撤除會沿同一日曆鍵。</summary>
    public CalendarScope CalendarScope { get; }

    /// <summary>已複製、按日期排序且主鍵唯一的完整每日明細。</summary>
    public IReadOnlyList<LeaveRequestDay> Days { get; }

    /// <summary>一次建構時依明細加總，可為零，額度側使用逐日入帳。</summary>
    public int TotalMinutes { get; }

    /// <summary>供畫面顯示的總時數，入帳仍使用整數分鐘。</summary>
    public decimal TotalHours => TotalMinutes / 60m;

    /// <summary>建立預備條件更新的快照，保留同案的身分和原始假別政策。</summary>
    internal LeaveRequestSnapshot Next(LeaveRequestStatus status, LeaveApprovalStage stage, IReadOnlyList<LeaveRequestDay> days) =>
        new(Id, TenantId, ApplicantContactId, DeputyContactId, Policy, StartsAtLocal, EndsAtLocal, status, stage,
            checked(Version + 1), days, CalendarScope);
}
