/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 以半小時格建構借用鍵與同一系列的空檔建議。資料層擁有跨程序唯一索引與交易。
 *
 * 主要功能與流程：每次場次前後加入權威緩衝，用一次提交包含全系列的擬鎖集合。衝突後逐次讀有限視窗，
 * 驗證每格正式占用鍵範圍及唯一性，再取所有場次皆可用的整組等長位移，最多回三個。
 *
 * 使用邊界與維護：候選和占用資料限本案，只借用權威 Writer，不擁有連線、Session 或背景工作。一次系列最多
 * 12 次、768 格；衝突查詢依序且可取消。任一場次未獲權威資料即不發布系列建議，正式交易仍重查全部占用。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>建立全有或全無的系列鎖候選，並對同一已驗資源計算有界衝突建議。</summary>
public sealed class SlotLockWriter(IVenueBookingStore store)
{
    private const int SlotMinutes = 30;
    private const int AlternativeWindowSlots = 48;
    private const int MaximumAlternatives = 3;

    /// <summary>用相同前後緩衝建立每次場次，全部時段連同原案與意圖一次交權威原子提交。</summary>
    internal Task<VenueStoreCreateResult> TryWriteAsync(VenueBookingSnapshot booking, VenueResourcePolicy policy,
        IReadOnlyList<VenueIntent> intents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var from = booking.StartsAt.AddMinutes(-SlotMinutes * policy.BeforeSlots);
        var to = booking.EndsAt.AddMinutes(SlotMinutes * policy.AfterSlots);
        var count = SlotCount(from, to);
        var slots = new SlotKey[count * booking.WeeklyOccurrences];
        for (int occurrence = 0; occurrence < booking.WeeklyOccurrences; occurrence++)
        {
            var weekStart = from.AddDays(7 * occurrence);
            for (int slot = 0; slot < count; slot++)
                slots[occurrence * count + slot] = SlotKey.FromInstant(weekStart.AddMinutes(SlotMinutes * slot));
        }
        return store.TryCreateAsync(new VenueCreateCandidate(booking, policy, Array.AsReadOnly(slots), intents), cancellationToken);
    }

    /// <summary>只發布全系列的共同空檔。若任一週撤權或無法確認就不發布半套建議。</summary>
    internal async Task<IReadOnlyList<VenueAlternative>> FindAlternativesAsync(VenueBookingSnapshot booking,
        VenueResourcePolicy policy, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        ulong candidates = (1UL << AlternativeWindowSlots) - 1;
        var actor = new VenueActor(booking.TenantId, booking.ApplicantContactId);
        var start = booking.StartsAt.AddMinutes(-SlotMinutes * policy.BeforeSlots);
        var end = booking.EndsAt.AddMinutes(SlotMinutes * policy.AfterSlots);
        for (int occurrence = 0; occurrence < booking.WeeklyOccurrences && candidates != 0; occurrence++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var available = await FindAvailableOffsetsAsync(actor, booking.ResourceId, start.AddDays(7 * occurrence),
                end.AddDays(7 * occurrence), cancellationToken).ConfigureAwait(false);
            candidates &= available;
        }

        var duration = booking.EndsAt - booking.StartsAt;
        var alternatives = new List<VenueAlternative>(MaximumAlternatives);
        for (int offset = 0; offset < AlternativeWindowSlots && candidates != 0 && alternatives.Count < MaximumAlternatives; offset++)
        {
            if ((candidates & (1UL << offset)) == 0) continue;
            var alternative = booking.StartsAt.AddMinutes(SlotMinutes * (offset + 1));
            if (alternative > nowUtc)
                alternatives.Add(new VenueAlternative(alternative, alternative.Add(duration)));
        }
        return alternatives.AsReadOnly();
    }

    /// <summary>每週各驗同教會同資源占用快照，用一個 48 位元集合回傳維持全長及緩衝的可用位移。</summary>
    private async Task<ulong> FindAvailableOffsetsAsync(VenueActor actor, Guid resourceId, DateTimeOffset start,
        DateTimeOffset originalEnd, CancellationToken cancellationToken)
    {
        var end = originalEnd.AddMinutes(SlotMinutes * AlternativeWindowSlots);
        var occupied = await store.ReadOccupiedSlotsAsync(actor, resourceId, start, end, cancellationToken).ConfigureAwait(false);
        if (occupied is null) return 0;

        var count = SlotCount(start, end);
        if (occupied.Count > count)
            throw new InvalidOperationException("A venue occupancy response exceeds its requested slot window.");

        var keys = new SlotKey[count];
        var allowed = new HashSet<SlotKey>();
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = SlotKey.FromInstant(start.AddMinutes(SlotMinutes * index));
            allowed.Add(keys[index]);
        }
        var filled = new HashSet<SlotKey>();
        foreach (var slot in occupied)
        {
            if (!allowed.Contains(slot) || !filled.Add(slot))
                throw new InvalidOperationException("A venue occupancy response has an invalid or repeated slot.");
        }

        int required = SlotCount(start, originalEnd);
        int free = 0;
        ulong available = 0;
        for (int index = 0; index < keys.Length; index++)
        {
            free = filled.Contains(keys[index]) ? 0 : free + 1;
            if (index >= required && free >= required)
                available |= 1UL << (index - required);
        }
        return available;
    }

    /// <summary>起訖均為已驗半小時邊界，半開區間不含終點。</summary>
    private static int SlotCount(DateTimeOffset from, DateTimeOffset to) =>
        (int)((to - from).Ticks / (TimeSpan.TicksPerMinute * SlotMinutes));
}
