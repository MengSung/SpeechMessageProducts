/*
檔案整體說明
目的與定位：G2-3 單筆關懷任務升級規則，供已有分頁與排程責任的 F4 呼叫者使用。
主要功能與流程：讀一次伺服器 UTC，以已讀出的未結案任務期限及層級決定應交區長或牧者；
首次升級提出明確設定的下一期限，牧者為終階。候選帶領者必須符合該任務的組織、教會和小組用途。
使用邊界與維護：正式提交須以原快照版本比對並重讀受權角色與名單，角色改變時拒發原候選。
本類借用 Host 擁有的時鐘與交易，不保留每次呼叫的候選，沒有 SDK、掃描、計時器、獨立佇列或 F5 傳輸。
取消交原交易且不隱藏已提交結果，來源故障與逾時由 Host 同一接點對帳。離線測試用假時鐘驗期限、
重試、同組角色與單次升級投遞；正式交易、佇列 drain 與發送仍由宿主驗證。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.CareTasks;

/// <summary>已讀回單筆逾期任務的條件寫入，資料擁有者以原版本一次更新下一階段及保留投遞。</summary>
/// <param name="Expected">原任務完整範圍、未結案狀態、期限、層級及列版本。</param>
/// <param name="NowUtc">核心本次使用的伺服器時間，供交易再比對該層級期限。</param>
/// <param name="NextDueAtUtc">下一層級的新期限；牧者為終階，空值表示無再升級期限。</param>
/// <param name="Delivery">下一層級的唯一投遞事件，收件者須於交易及派送點重驗。</param>
public readonly record struct CareEscalationWrite(CareTaskSnapshot Expected, DateTimeOffset NowUtc,
    DateTimeOffset? NextDueAtUtc, CareDeliveryIntent Delivery);

/// <summary>單筆逾期評估規則，由 F4 掃描、排程及重試，核心不自行持有候選或工作迴圈。</summary>
/// <param name="clock">由 Host 持有的伺服器 UTC 時間來源。</param>
/// <param name="transactions">由 Host 持有的權威條件交易。</param>
public sealed class CareEscalationJob(IClock clock, ICareTaskTransactions transactions)
{
    private readonly IClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ICareTaskTransactions transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));

    /// <summary>只轉到緊鄰下一層級；區長期限以伺服器明確設定帶入，原狀態若改變由交易回存活狀態與重試分類。</summary>
    public Task<CareMutationResult> TryEscalateAsync(CareTaskSnapshot task, CareWorker recipient,
        TimeSpan areaFollowUpWindow, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        task.Validate();
        if (areaFollowUpWindow <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(areaFollowUpWindow), "升級至區長後須有明確的正值等待期間。");

        var now = clock.UtcNow.ToUniversalTime();
        if (!task.IsOpen || task.Level == CareEscalationLevel.Pastor || task.DueAtUtc > now)
            return Task.FromResult(CareMutationResult.NoChange);

        var toArea = task.Level == CareEscalationLevel.Group;
        recipient.Require(task.Subject, toArea ? CareWorkerRole.AreaLeader : CareWorkerRole.Pastor);
        var next = toArea ? CareEscalationLevel.Area : CareEscalationLevel.Pastor;
        DateTimeOffset? nextDue = toArea ? now.Add(areaFollowUpWindow) : null;
        var delivery = CareDeliveryIntent.Create(task.Id, next, recipient);
        return transactions.EscalateAsync(new CareEscalationWrite(task, now, nextDue, delivery), cancellationToken);
    }
}
