/*
檔案整體說明
目的與定位：G2-3 關懷任務的建立、結果及權威交易契約，對應正式 new_caretask 與 new_carelog。
主要功能與流程：以伺服器來源的組織、教會、Contact、原因與原定排程週生成正式鍵，建立時預計七日處理期限；
只接受小組長候選與既定結果碼。任務通知僅以封閉的接收者及事件識別隨交易保留，沒有其他公開收件通道。
使用邊界與維護：Web/F4 先完成角色與來源授權；交易擁有者於同一次提交重驗組織、教會、人員、小組及最新指派，
以資料庫唯一約束與版本比對寫入並保留既有 F4/F5 投遞。受權變更、無權或資料衝突不可送舊對象；投遞前重驗。
本檔只保留由 Host 擁有的無請求狀態交易接點及時鐘，純值指令最多存活至各次呼叫完成。取消交交易端，
不因提交後才到達的取消抹去已知結果；未確定結果依原鍵對帳。沒有 SDK、連線、快取、訂閱或獨立 queue。
離線測試模擬權威交易；資料庫原子性、來源對帳、F4 排空及 F5 發送權限由正式介接層驗證。
*/
#nullable enable
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.CareTasks;

/// <summary>new_reason 的固定選項碼；自動來源只允許前三種，其他保留給既有任務讀取。</summary>
public enum CareTaskReason
{
    /// <summary>連續缺席。</summary>
    ConsecutiveAbsences = 100000000,
    /// <summary>出席頻率顯著下降。</summary>
    FrequencyDecline = 100000001,
    /// <summary>新朋友未回訪。</summary>
    NewVisitorDidNotReturn = 100000002,
    /// <summary>其他正式原因，不能由偵測流程建立。</summary>
    Other = 100000003
}

/// <summary>new_taskstatus 的固定選項碼，已結案與自動結案都是不可升級的終態。</summary>
public enum CareTaskStatus
{
    /// <summary>新建待處理。</summary>
    Pending = 100000000,
    /// <summary>已由受權同工處理。</summary>
    InProgress = 100000001,
    /// <summary>受權同工以封閉結果碼結案。</summary>
    Closed = 100000002,
    /// <summary>已指派給上一層級帶領者。</summary>
    Escalated = 100000003,
    /// <summary>權威後續出席自動結案。</summary>
    AutoClosed = 100000004
}

/// <summary>new_resultcode 的完整白名單，關懷日誌及任務只儲存選項而不接受描述。</summary>
public enum CareResultCode
{
    /// <summary>已聯絡。</summary>
    Contacted = 100000000,
    /// <summary>需持續關心。</summary>
    NeedsFollowUp = 100000001,
    /// <summary>已轉介牧者。</summary>
    ReferredToPastor = 100000002,
    /// <summary>無法聯絡。</summary>
    Unreachable = 100000003,
    /// <summary>其他核定分類，無要求說明的文字欄。</summary>
    Other = 100000004
}

/// <summary>可接收任務的三種權威角色；管理員的統計權限不得用來接收明細。</summary>
public enum CareWorkerRole
{
    /// <summary>所屬小組長。</summary>
    GroupLeader = 1,
    /// <summary>該小組所在區的現任區長。</summary>
    AreaLeader = 2,
    /// <summary>受權照顧該小組的現任牧者。</summary>
    Pastor = 3
}

/// <summary>new_escalationlevel 的有界轉移順序。</summary>
public enum CareEscalationLevel
{
    /// <summary>初次指派到小組。</summary>
    Group = 0,
    /// <summary>第一階轉區長。</summary>
    Area = 1,
    /// <summary>終階轉牧者，不自動再升級。</summary>
    Pastor = 2
}

/// <summary>單次權威交易的已知結果；暫時故障須保留例外而不偽裝成無變更。</summary>
public enum CareMutationResult
{
    /// <summary>目前不適用、已結案或權威重驗拒絕，沒有持久變更。</summary>
    NoChange = 0,
    /// <summary>本次已提交，所需的初次投遞意圖已在交易內保留。</summary>
    Applied = 1,
    /// <summary>同一正式操作的相符結果已存在，本次不修改狀態、期限、結果或投遞。</summary>
    AlreadyApplied = 2,
    /// <summary>任務仍有效但版本已變，呼叫端須依原業務意圖重讀再判定。</summary>
    RetryRequired = 3
}

/// <summary>同一次呼叫從權威名單核對的人員與小組；不同小組變更不改同人同週的任務唯一鍵。</summary>
/// <param name="Scope">驗證過的組織與教會。</param>
/// <param name="ContactId">任務對象正式 Contact ID。</param>
/// <param name="GroupId">從正式牧養歸屬取得的目標小組。</param>
public readonly record struct CareTaskSubject(AttendanceScope Scope, Guid ContactId, Guid GroupId);

/// <summary>正式接收或填寫結果的帶領者候選。角色值只表達用途，交易及派送端須重讀當下權威授權。</summary>
/// <param name="Scope">該接收用途關聯的組織與教會。</param>
/// <param name="GroupId">該角色可照顧的本次目標小組，由伺服器解析。</param>
/// <param name="ContactId">該角色的正式人員，不能是任務對象。</param>
/// <param name="Role">本次必要角色；不得代替當下角色與牧養路徑驗證。</param>
public readonly record struct CareWorker(AttendanceScope Scope, Guid GroupId, Guid ContactId, CareWorkerRole Role)
{
    /// <summary>在交易前拒絕跨範圍、本人及錯階段候選。正式角色、區域及指派在提交時仍須重驗。</summary>
    internal void Require(CareTaskSubject subject, CareWorkerRole requiredRole)
    {
        if (Scope != subject.Scope || GroupId != subject.GroupId || ContactId == Guid.Empty ||
            ContactId == subject.ContactId || Role != requiredRole)
            throw new ArgumentException("關懷任務的帶領者與正式範圍或層級不相符。");
    }
}

/// <summary>完整業務鍵；組織由目前 D365 組織隔離，資料庫替代鍵再固定教會、對象、原因及週。</summary>
/// <param name="Scope">伺服器已核對的正式組織與教會。</param>
/// <param name="ContactId">正式 Contact ID。</param>
/// <param name="Reason">單一正式原因碼，非旗標組合。</param>
/// <param name="TriggerWeek">與原定週一排程相連的 G2-1 台北星期日鍵。</param>
public readonly record struct CareTaskKey(AttendanceScope Scope, Guid ContactId, CareTaskReason Reason, DateTime TriggerWeek)
{
    /// <summary>以正式五欄生成固定任務 ID，正式介接以此 ID 及已發布替代鍵完成資料庫原子建立。</summary>
    public Guid GetTaskId()
    {
        Scope.Validate();
        CheckInService.ValidateWeek(TriggerWeek);
        if (ContactId == Guid.Empty || Reason is < CareTaskReason.ConsecutiveAbsences or > CareTaskReason.Other)
            throw new ArgumentException("關懷任務業務鍵無效。");

        return DeterministicGuid.Create("Gs2.Care.Task.v1", Scope.OrganizationId, Scope.ChurchId,
            ContactId, (int)Reason, TriggerWeek);
    }

    /// <summary>產生 new_triggerweek 的八字元 ISO 週鍵；按實際觸發的週一所屬週判定跨年。</summary>
    public string GetStorageWeek()
    {
        CheckInService.ValidateWeek(TriggerWeek);
        var thursday = TriggerWeek.AddDays(4);
        var week = (thursday.DayOfYear - 1) / 7 + 1;
        return thursday.Year.ToString("0000", CultureInfo.InvariantCulture) + "-W" +
            week.ToString("00", CultureInfo.InvariantCulture);
    }
}

/// <summary>由交易讀回的單筆正式任務快照；不含憑證、通知本文及自由診斷描述。</summary>
/// <param name="Id">伺服器固定的正式任務主鍵。</param>
/// <param name="Key">與正式來源相符的複合去重鍵。</param>
/// <param name="GroupId">權威讀回供角色核對的任務小組。</param>
/// <param name="AssigneeContactId">當下正式受指派者。</param>
/// <param name="Status">目前正式任務狀態。</param>
/// <param name="Level">目前升級層級。</param>
/// <param name="OpenedAtUtc">首次開立時間，作為後續實際出席的起點。</param>
/// <param name="DueAtUtc">目前層級期限；終階無下一次升級期限。</param>
/// <param name="Version">權威讀回的資料列版本，在同次提交前驗證。</param>
public readonly record struct CareTaskSnapshot(Guid Id, CareTaskKey Key, Guid GroupId, Guid AssigneeContactId,
    CareTaskStatus Status, CareEscalationLevel Level, DateTimeOffset OpenedAtUtc, DateTimeOffset? DueAtUtc, long Version)
{
    /// <summary>可變更的非終態集合，條件仍需權威端再核對。</summary>
    internal bool IsOpen => Status is CareTaskStatus.Pending or CareTaskStatus.InProgress or CareTaskStatus.Escalated;

    /// <summary>由本快照的已驗識別組出本次目標，不查詢或改變任何歸屬。</summary>
    internal CareTaskSubject Subject => new(Key.Scope, Key.ContactId, GroupId);

    /// <summary>目前層級的受權角色。先驗證快照，避免無效層級變成未知角色。</summary>
    internal CareWorkerRole AssigneeRole => Level switch
    {
        CareEscalationLevel.Group => CareWorkerRole.GroupLeader,
        CareEscalationLevel.Area => CareWorkerRole.AreaLeader,
        _ => CareWorkerRole.Pastor
    };

    /// <summary>拒絕不符合正式主鍵、版本、狀態、時序及必要範圍的回應，避免操作來源不明的任務。</summary>
    internal void Validate()
    {
        if (Id != Key.GetTaskId() || GroupId == Guid.Empty || AssigneeContactId == Guid.Empty ||
            AssigneeContactId == Key.ContactId || Version <= 0 || OpenedAtUtc == default ||
            Status is < CareTaskStatus.Pending or > CareTaskStatus.AutoClosed ||
            Level is < CareEscalationLevel.Group or > CareEscalationLevel.Pastor ||
            IsOpen && Level != CareEscalationLevel.Pastor && (!DueAtUtc.HasValue || DueAtUtc <= OpenedAtUtc) ||
            Level == CareEscalationLevel.Pastor && DueAtUtc.HasValue ||
            Level == CareEscalationLevel.Group && Status == CareTaskStatus.Escalated)
            throw new ArgumentException("關懷任務來源快照無效。");
    }
}

/// <summary>交易中唯一保留的同工投遞意圖；須依任務與階段重新查目前受權關係，不能直接當成收件權限。</summary>
/// <param name="Id">依正式任務及層級生成的不可重複投遞事件 ID。</param>
/// <param name="TaskId">供 F4/F5 重讀同範圍任務的正式主鍵。</param>
/// <param name="Level">目前造成投遞的任務層級。</param>
/// <param name="Recipient">交易前候選帶領者，發送前重驗仍為目前指派者及層級角色。</param>
public readonly record struct CareDeliveryIntent(Guid Id, Guid TaskId, CareEscalationLevel Level, CareWorker Recipient)
{
    /// <summary>依任務與固定層級產生唯一事件，已保留的舊指派須重新驗證才可派送。</summary>
    internal static CareDeliveryIntent Create(Guid taskId, CareEscalationLevel level, CareWorker recipient) =>
        new(DeterministicGuid.Create("Gs2.Care.Delivery.v1", taskId, (int)level), taskId, level, recipient);
}

/// <summary>首次任務建立指令，來源時點由權威排程及交易重驗，不存任務本文。</summary>
/// <param name="Key">跨程序正式業務鍵。</param>
/// <param name="OpenedAtUtc">首次成功建立時所用的作業時間。</param>
/// <param name="DueAtUtc">首次成功建立時計算的七日處理期限。</param>
/// <param name="Delivery">同交易保留的初次小組長投遞，只供經權威重驗的同組接收者。</param>
public readonly record struct CareTaskCreate(CareTaskKey Key, DateTimeOffset OpenedAtUtc, DateTimeOffset DueAtUtc,
    CareDeliveryIntent Delivery);

/// <summary>一次純選項結果及稽核指令，介接端不得由请求接收、存放或補寫病況或備註文字。</summary>
/// <param name="Expected">交易前的已驗任務快照及資料列版本。</param>
/// <param name="Actor">已登入並對應到正式、仍受指派的同工。</param>
/// <param name="LogId">伺服器原操作鍵與任務 ID 產生的正式 new_carelog 主鍵。</param>
/// <param name="Code">既定結果碼。</param>
/// <param name="Close">是否要求結案；仍由交易端核對最新狀態與授權。</param>
/// <param name="NowUtc">這次提交讀取的伺服器時間；重播時保留原稽核時間。</param>
public readonly record struct CareResultWrite(CareTaskSnapshot Expected, CareWorker Actor, Guid LogId,
    CareResultCode Code, bool Close, DateTimeOffset NowUtc)
{
    /// <summary>保留伺服器原操作鍵供交易端查詢原收據，不能由日誌主鍵反推或在重送時重新產生。</summary>
    public Guid OperationId { get; init; }
}

/// <summary>
/// 借入的權威原子交易邊界。實作者重查正式資料與當下授權，以資料庫條件與唯一鍵提交或以原鍵對帳，
/// 並由目前 Host 擁有 I/O／逾時／租約責任。權威數據變動時回原故障、拒絕或要求重讀，不可部分提交。
/// </summary>
public interface ICareTaskTransactions
{
    /// <summary>先重驗同教會、小組及現任角色，再依替代鍵建立任務並原子保留投遞；已驗相符的重播不覆寫、不重送。衝突停新建、交人工檢查。</summary>
    Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken);

    /// <summary>重驗當下指派及版本，在同一交易以 LogId 原子追加結果並更新任務；原操作鍵重播必須核對內容相同。</summary>
    Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken);

    /// <summary>重驗來源列的未結案、期限、目前層級、RowVersion 與新的同範圍角色；轉移及唯一投遞同時成功或同時失敗。</summary>
    Task<CareMutationResult> EscalateAsync(CareEscalationWrite command, CancellationToken cancellationToken);

    /// <summary>重讀正式出席與實際會期；同人同範圍且開立後確認出席才條件結案。若仍開啟且版本改變回 RetryRequired，已結案不覆寫；無新增投遞。</summary>
    Task<CareMutationResult> AutoCloseAsync(CareAutoCloseWrite command, CancellationToken cancellationToken);
}

/// <summary>以固定原定排程與單筆正式範圍組合建立及結果指令，真正提交只由權威交易執行。</summary>
/// <param name="clock">由 Host 持有的共用教會時鐘。</param>
/// <param name="transactions">由 Host 持有並等待排空的交易擁有者。</param>
public sealed class CareTaskService(IChurchClock clock, ICareTaskTransactions transactions)
{
    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ICareTaskTransactions transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));

    /// <summary>為單一已確認原因建立一次，同週重試及角色移轉都維持原正式鍵及原期限。</summary>
    public Task<CareMutationResult> CreateDetectedAsync(CareTaskSubject subject, CareDetectionReason detectedReason,
        DateTimeOffset scheduledForUtc, CareWorker leader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        subject.Scope.Validate();
        if (subject.ContactId == Guid.Empty || subject.GroupId == Guid.Empty)
            throw new ArgumentException("關懷任務缺正式對象或小組。", nameof(subject));

        leader.Require(subject, CareWorkerRole.GroupLeader);
        var triggerWeek = CareDetectionJob.GetTriggerWeek(clock, scheduledForUtc) ??
            throw new ArgumentException("關懷任務的原定排程瞬間無效。", nameof(scheduledForUtc));
        var now = clock.UtcNow.ToUniversalTime();
        if (now < scheduledForUtc)
            throw new ArgumentException("關懷任務的原定排程尚未到達。", nameof(scheduledForUtc));
        var reason = detectedReason switch
        {
            CareDetectionReason.ConsecutiveAbsences => CareTaskReason.ConsecutiveAbsences,
            CareDetectionReason.FrequencyDecline => CareTaskReason.FrequencyDecline,
            CareDetectionReason.NewVisitorDidNotReturn => CareTaskReason.NewVisitorDidNotReturn,
            _ => throw new ArgumentException("須明確提供單一正式關懷原因。", nameof(detectedReason))
        };

        var key = new CareTaskKey(subject.Scope, subject.ContactId, reason, triggerWeek);
        var delivery = CareDeliveryIntent.Create(key.GetTaskId(), CareEscalationLevel.Group, leader);
        return transactions.CreateAsync(new CareTaskCreate(key, now, now.AddDays(7), delivery), cancellationToken);
    }

    /// <summary>只有已核身且仍受指派的同工可填寫封閉結果碼；原操作鍵形成固定稽核主鍵供對帳。</summary>
    public Task<CareMutationResult> RecordResultAsync(CareTaskSnapshot expected, CareWorker actor, Guid operationId,
        CareResultCode code, bool close, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        expected.Validate();
        actor.Require(expected.Subject, expected.AssigneeRole);
        if (actor.ContactId != expected.AssigneeContactId || operationId == Guid.Empty ||
            code is < CareResultCode.Contacted or > CareResultCode.Other)
            throw new ArgumentException("關懷結果的處理人、操作鍵或結果碼無效。");

        // 即使快照已更新，交易仍須先按原稽核鍵確認是否為相同重播，再拒絕其他對已結案任務的寫入。
        var logId = DeterministicGuid.Create("Gs2.Care.Log.v1", expected.Id, operationId);
        var command = new CareResultWrite(expected, actor, logId, code, close, clock.UtcNow.ToUniversalTime())
        {
            OperationId = operationId
        };
        return transactions.RecordResultAsync(command, cancellationToken);
    }
}
