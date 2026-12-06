/*
檔案整體說明
目的與定位：G3-3 對本教會管理員已選的最多三位正式同工產生排班邀請順位，交後續名額作業維護原名單。
主要功能與流程：逐位用同一名額與已驗來源核對紅燈及生效的無法服事日，硬拒只輸出固定分類。
未硬拒時保留黃燈與輪值提示，十四個教會曆日及每個教會曆月三次只調整優先次序。
依軟限制違反數、月承諾較少、距上次或下次已有承諾較遠排序，同分保留管理員輸入次序。
使用邊界與維護：正式 Contact 只能來自上游本教會權威，空或硬限制耗盡回原名額缺口，從不擴選。
沒有保存連線、聯絡資料、請假原因、快取或背景工作。公開結果是分離的唯讀純值，取消不能發佈部分名單。
正式發布仍須以原名額版次重驗，後續邀請一次只取最高待邀順位並隱藏內部順位；遞補用原快照，不能重新擴大名單。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>只供管理員認識排序結果的固定軟性提示，不代表資格被撤銷。</summary>
[Flags]
public enum ServiceRotationWarning
{
    /// <summary>符合兩種預設輪值偏好。</summary>
    None = 0,
    /// <summary>與已有承諾的教會曆日差小於十四天。</summary>
    ShortInterval = 1,
    /// <summary>該教會曆月已經有三次服事，新的承諾可能超過軟性上限。</summary>
    MonthlyLimit = 2
}

/// <summary>內部邀請順位，只可由正式班表與邀請服務使用，不應在給會友的畫面或診斷輸出。</summary>
/// <param name="Rank">完整規劃後的一至三順位，第一順位優先。</param>
/// <param name="ContactId">當次已核對的正式同工主鍵。</param>
/// <param name="RotationWarnings">短間隔及每月三次的獨立提示。</param>
/// <param name="HasCrossGroupOverlap">非阻擋的跨群組重疊提示。</param>
public readonly record struct RankedServiceCandidate(int Rank, Guid ContactId, ServiceRotationWarning RotationWarnings,
    bool HasCrossGroupOverlap)
{
    /// <summary>不在一般診斷顯示私有順位或正式人員。</summary>
    public override string ToString() => nameof(RankedServiceCandidate);
}

/// <summary>管理員頁可用的候選拒絕摘要。不包含原封鎖來源、其他班或理由內容。</summary>
/// <param name="ContactId">當次已選但無法排入的正式同工主鍵。</param>
/// <param name="Reasons">已確認的硬拒分類。</param>
public readonly record struct RejectedServiceCandidate(Guid ContactId, ServiceHardConflict Reasons)
{
    /// <summary>一般診斷不展開拒絕原因或私有識別。</summary>
    public override string ToString() => nameof(RejectedServiceCandidate);
}

/// <summary>同一正式名額的不可變規劃結果。候選及拒絕清單均只由規劃器建立。</summary>
public sealed class ServiceCandidatePlan
{
    /// <summary>只在完整的同教會證據已驗證並通過取消檢查後建立。</summary>
    internal ServiceCandidatePlan(ServicePlanningSlot slot, IReadOnlyList<RankedServiceCandidate> ranked,
        IReadOnlyList<RejectedServiceCandidate> rejected)
    {
        OrganizationId = slot.OrganizationId;
        ChurchId = slot.ChurchId;
        SlotId = slot.Id;
        RowVersion = slot.RowVersion;
        Ranked = ranked;
        Rejected = rejected;
    }

    /// <summary>部署確認的正式組織，邀請與發布仍須重驗。</summary>
    public Guid OrganizationId { get; }
    /// <summary>當次名額的正式教會。</summary>
    public Guid ChurchId { get; }
    /// <summary>本計畫唯一正式名額，後續須核對原名額或由權威以同主鍵建立。</summary>
    public Guid SlotId { get; }
    /// <summary>當次既有名額原列版本，純預覽可以沒有。正式寫入須使用持久端原子條件。</summary>
    public long? RowVersion { get; }
    /// <summary>由排名一開始的完整獨立名單，遞補不得用任何外部 Contact 加入此名單。</summary>
    public IReadOnlyList<RankedServiceCandidate> Ranked { get; }
    /// <summary>因硬條件被拒絕的已選人員，只有管理員的受限回饋可見。</summary>
    public IReadOnlyList<RejectedServiceCandidate> Rejected { get; }
    /// <summary>當時明選資料全數耗盡，只有原名額需標記為缺口。</summary>
    public bool IsGap => Ranked.Count == 0;
}

/// <summary>由明選名單產生正式邀請順位，不查人員目錄或外擴候選。</summary>
/// <param name="checker">共用同教會衝突檢查，借用外部明確時鐘。</param>
public sealed class CandidatePlanner(ConflictChecker checker)
{
    private const int MaximumCandidates = 3;
    private const int MinimumIntervalDays = 14;
    private const int MaximumMonthlyCommitments = 3;

    /// <summary>只規劃管理員明選最多三人，硬拒保留固定理由，輪值超限仍可入列。</summary>
    /// <param name="slot">已驗本教會的正式名額。</param>
    /// <param name="selected">當次同教會有權安排的人員，由呼叫端穩定物化，順序作完全相同時的最後判準。</param>
    /// <param name="ct">原操作取消，不交付部分順位。</param>
    public ServiceCandidatePlan Plan(ServicePlanningSlot slot, IReadOnlyList<ServiceCandidate> selected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (selected is null || selected.Count is < 0 or > MaximumCandidates)
            throw new ArgumentException("單一服事名額最多可明選三位候選。", nameof(selected));

        var window = checker.Prepare(slot);
        var seen = new HashSet<Guid>();
        var eligible = new List<Rankable>(MaximumCandidates);
        var rejected = new List<RejectedServiceCandidate>(MaximumCandidates);
        var order = 0;
        foreach (var candidate in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (candidate is null || !seen.Add(candidate.Person.ContactId) || order >= MaximumCandidates)
                throw new ArgumentException("服事名額的明選清單含重複或無效的正式人員。", nameof(selected));

            var result = checker.Check(window, candidate, ct);
            if (result.HardConflicts == ServiceHardConflict.None)
                eligible.Add(new Rankable(candidate.Person.ContactId, order, result));
            else
                rejected.Add(new RejectedServiceCandidate(candidate.Person.ContactId, result.HardConflicts));
            order++;
        }

        eligible.Sort(Rankable.Compare);
        var ranked = new List<RankedServiceCandidate>(eligible.Count);
        for (var index = 0; index < eligible.Count; index++)
        {
            var candidate = eligible[index];
            ranked.Add(new RankedServiceCandidate(index + 1, candidate.ContactId, candidate.Warnings,
                candidate.Assessment.HasCrossGroupOverlap));
        }
        ct.ThrowIfCancellationRequested();
        return new ServiceCandidatePlan(slot, ranked.AsReadOnly(), rejected.AsReadOnly());
    }

    /// <summary>單次小集合排序資料，不保存原承諾、封鎖、時間或其他來源。</summary>
    private readonly record struct Rankable(Guid ContactId, int SelectionOrder, ServiceConflictAssessment Assessment)
    {
        /// <summary>短間隔與月次獨立計算，剛好十四天不降順位，已滿三次時下一次才提示。</summary>
        internal ServiceRotationWarning Warnings =>
            (Assessment.NearestCommitmentDays is < MinimumIntervalDays ? ServiceRotationWarning.ShortInterval : ServiceRotationWarning.None) |
            (Assessment.MonthCommitments >= MaximumMonthlyCommitments ? ServiceRotationWarning.MonthlyLimit : ServiceRotationWarning.None);

        /// <summary>是否同時違反兩項、僅違反一項、或兩項皆符合；條件皆不改變排班資格。</summary>
        private int Penalties => Warnings switch
        {
            ServiceRotationWarning.None => 0,
            ServiceRotationWarning.ShortInterval | ServiceRotationWarning.MonthlyLimit => 2,
            _ => 1
        };

        /// <summary>依違反限制數、當月承諾、最近時間及管理員原順序比較。黃燈只供提醒。</summary>
        internal static int Compare(Rankable left, Rankable right)
        {
            var comparison = left.Penalties.CompareTo(right.Penalties);
            if (comparison != 0) return comparison;
            comparison = left.Assessment.MonthCommitments.CompareTo(right.Assessment.MonthCommitments);
            if (comparison != 0) return comparison;
            comparison = (right.Assessment.NearestCommitmentDays ?? int.MaxValue)
                .CompareTo(left.Assessment.NearestCommitmentDays ?? int.MaxValue);
            return comparison != 0 ? comparison : left.SelectionOrder.CompareTo(right.SelectionOrder);
        }
    }
}
