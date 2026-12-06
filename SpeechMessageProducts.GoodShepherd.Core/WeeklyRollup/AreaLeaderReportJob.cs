/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 區長 LINE C 類週報的工作層。它從已發布的教會快照
及當次的權威區長名冊建立各區計數，傳送者只拿自己的區。
主要功能與流程：先核對全部區長的正式教會、區和 Contact 複合身份，再依歷史分區
建立各區純計數。以組織、教會、週、區和收件人的固定事件識別交付既有送訊擁有者。
使用邊界與維護：名冊、快照及傳送端由 F4 執行範圍借用，沒有自行建立 LINE client、
重試計時器、延續工作或收件人快取。取消不擴散至其他作業，未確認送訊由 F5 權威
記錄處理，重試沿用同一事件鍵。錯範圍或重複名冊在第一筆送出前拒絕。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

/// <summary>當前權威名冊中的區長指派，需按組織、教會、區域及正式聯絡人完整比對。</summary>
/// <param name="Scope">名冊認定的正式組織及教會。</param>
/// <param name="AreaId">已授權區長查閱的正式區域。</param>
/// <param name="ContactId">可以接收工作訊息的正式區長聯絡人。</param>
public sealed record WeeklyAreaLeader(WeeklyScope Scope, Guid AreaId, Guid ContactId);

/// <summary>交給送訊端的當次週報命令，保留區域計數與穩定事件，沒有祈禱、備註或成員名冊。</summary>
/// <param name="EventId">教會、週、區及收件人衍生的同一 C 類消息識別。</param>
/// <param name="Period">本訊息內容來源的正式期別。</param>
/// <param name="Recipient">本次同教會、同區的正式責任人。</param>
/// <param name="Totals">僅該區的週報總計，含未知小組數。</param>
public sealed record WeeklyAreaNotice(Guid EventId, WeeklyPeriod Period, WeeklyAreaLeader Recipient, WeeklyTotals Totals);

/// <summary>讀取正式區長指派，實作每次重驗 active 範圍、當前身分與收件資格。</summary>
public interface IWeeklyAreaDirectory
{
    /// <summary>讀取同一教會的有界完整區長名冊，退出前歸還使用的所有資料租約。</summary>
    Task<IReadOnlyList<WeeklyAreaLeader>> ReadLeadersAsync(WeeklyScope scope, CancellationToken cancellationToken);
}

/// <summary>F5 及分類帳的唯一 C 類發送接點，實作每次送前重驗收件人、教會、Channel 和區。</summary>
public interface IWeeklyAreaReportSender
{
    /// <summary>沿固定 EventId 投遞或查回原事件；未知結果不能以第二鍵重送，拒絕或錯誤須可由工作觀察。</summary>
    Task SendOnceAsync(WeeklyAreaNotice notice, CancellationToken cancellationToken);
}

/// <summary>從已發佈週報依歷史區域聚合，然後逐一交付目前有資格的區長。</summary>
/// <param name="query">讀取已發布版的 Core 查詢。</param>
/// <param name="directory">借用的權威收件人名冊。</param>
/// <param name="sender">既有資源擁有者的 C 類發送轉接。</param>
public sealed class AreaLeaderReportJob(PastorDashboardQuery query, IWeeklyAreaDirectory directory,
    IWeeklyAreaReportSender sender)
{
    /// <summary>確定快照與收件人集合完整後逐筆執行同一穩定事件，等待送訊結果再歸還工作範圍。</summary>
    /// <param name="period">當次工作已確認的正式教會及截止週。</param>
    /// <param name="cancellationToken">F4 對當次作業的取消訊號。</param>
    public async Task RunAsync(WeeklyPeriod period, CancellationToken cancellationToken)
    {
        var snapshot = await query.ReadChurchAsync(period, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("未找到準備發送的完整週報快照。");
        var leaders = await directory.ReadLeadersAsync(period.Scope, cancellationToken).ConfigureAwait(false);
        if (leaders.Count > WeeklySnapshot.MaximumGroups)
            throw new InvalidOperationException("週報區長名冊超過上限。");
        var recipients = leaders.ToArray();
        var keys = new HashSet<(Guid Area, Guid Contact)>();
        foreach (var leader in recipients)
            if (leader is null || leader.Scope != period.Scope || leader.AreaId == Guid.Empty ||
                leader.ContactId == Guid.Empty || !keys.Add((leader.AreaId, leader.ContactId)))
                throw new InvalidOperationException("週報區長名冊含範圍錯誤或重複識別。");

        var totalsByArea = snapshot.Rows.GroupBy(row => row.AreaId).ToDictionary(group => group.Key,
            group => new WeeklySnapshot(period, snapshot.Version, group.ToArray()).Totals);
        foreach (var leader in recipients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!totalsByArea.TryGetValue(leader.AreaId, out var totals)) continue;
            var id = DeterministicGuid.Create("Gs2.Weekly.AreaNotice.v1", period.Scope.OrganizationId,
                period.Scope.ChurchId, period.LocalSunday, leader.AreaId, leader.ContactId);
            await sender.SendOnceAsync(new WeeklyAreaNotice(id, period, leader, totals), cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
