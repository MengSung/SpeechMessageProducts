/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 以半小時格建構借用鍵與空檔建議。Core 組合確定範圍，資料層擁有跨程序唯一索引與交易。
 *
 * 主要功能與流程：原半開區間前後加入權威緩衝，完整產生同資源的擬鎖集合，交單次權威操作寫入。
 * 衝突時只讀同教會同資源的有限視窗，驗證每個占用鍵在區間內且不重複，以一次線性掃描找最多三筆等長空檔。
 *
 * 使用邊界與維護：候選集合只在操作內建立並以唯讀值交給權威 Writer；不取得或保存連線、
 * 請求、Session 或背景工作。查詢及交易故障原樣交回呼叫端，建議時段仍應在新請求完成資料庫原子檢查。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>用已驗資源政策建立全有或全無的借用候選，並以相同規則計算有界衝突建議。</summary>
public sealed class SlotLockWriter(IVenueBookingStore store)
{
    private const int SlotMinutes = 30;
    private const int AlternativeWindowSlots = 48;
    private const int MaximumAlternatives = 3;

    /// <summary>擴充權威緩衝後一次提交全部時段，不能讓任何 API 以逐格呼叫從旁建立部分預約。</summary>
    internal Task<VenueStoreCreateResult> TryWriteAsync(VenueBookingSnapshot booking, VenueResourcePolicy policy,
        IReadOnlyList<VenueIntent> intents, CancellationToken cancellationToken)
    {
        var from = booking.StartsAt.AddMinutes(-SlotMinutes * policy.BeforeSlots);
        var to = booking.EndsAt.AddMinutes(SlotMinutes * policy.AfterSlots);
        var slots = CreateSlots(from, to);
        return store.TryCreateAsync(new VenueCreateCandidate(booking, policy, slots, intents), cancellationToken);
    }

    /// <summary>
    /// 只在原申請開始後二十四小時內，回傳相同長度與權威前後緩衝的最多三個空檔。
    /// 讀取只消費狀態與時段鍵，無法探知其他占用的內容。
    /// </summary>
    internal async Task<IReadOnlyList<VenueAlternative>> FindAlternativesAsync(VenueBookingSnapshot booking,
        VenueResourcePolicy policy, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var from = booking.StartsAt.AddMinutes(-SlotMinutes * policy.BeforeSlots);
        var originalTo = booking.EndsAt.AddMinutes(SlotMinutes * policy.AfterSlots);
        var end = originalTo.AddMinutes(SlotMinutes * AlternativeWindowSlots);
        var windowKeys = CreateSlots(from, end);
        var allowed = new HashSet<SlotKey>(windowKeys);
        var actor = new VenueActor(booking.TenantId, booking.ApplicantContactId);
        var occupied = await store.ReadOccupiedSlotsAsync(actor, booking.ResourceId, from, end, cancellationToken)
            .ConfigureAwait(false);
        if (occupied is null)
            return Array.Empty<VenueAlternative>();
        if (occupied.Count > allowed.Count)
            throw new InvalidOperationException("A venue occupancy response exceeds its requested slot window.");

        var filled = new HashSet<SlotKey>();
        foreach (var slot in occupied)
        {
            if (!allowed.Contains(slot) || !filled.Add(slot))
                throw new InvalidOperationException("A venue occupancy response has an invalid or repeated slot.");
        }

        var required = SlotCount(from, originalTo);
        var free = 0;
        var duration = booking.EndsAt - booking.StartsAt;
        var alternatives = new List<VenueAlternative>(MaximumAlternatives);
        for (var index = 0; index < windowKeys.Count && alternatives.Count < MaximumAlternatives; index++)
        {
            free = filled.Contains(windowKeys[index]) ? 0 : free + 1;
            if (index < required || free < required)
                continue;

            var start = booking.StartsAt.AddMinutes(SlotMinutes * (index + 1 - required));
            if (start > nowUtc)
                alternatives.Add(new VenueAlternative(start, start.Add(duration)));
        }

        return alternatives.AsReadOnly();
    }

    /// <summary>半開正向區間提供完整的連續鍵；陣列與唯讀包裝只由本操作建立。</summary>
    private static ReadOnlyCollection<SlotKey> CreateSlots(DateTimeOffset from, DateTimeOffset to)
    {
        var slots = new SlotKey[SlotCount(from, to)];
        for (var index = 0; index < slots.Length; index++)
            slots[index] = SlotKey.FromInstant(from.AddMinutes(SlotMinutes * index));
        return Array.AsReadOnly(slots);
    }

    /// <summary>起訖由服務先驗證為半小時邊界，因此能精確計算格數。</summary>
    private static int SlotCount(DateTimeOffset from, DateTimeOffset to) =>
        (int)((to - from).Ticks / (TimeSpan.TicksPerMinute * SlotMinutes));
}
