/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 提供 F4 場地待審逾時工作，計算 24 小時提醒與 48 小時上移，維持人工簽核。
 *
 * 主要功能與流程：以完整教會與原案鍵回讀權威快照，從建立時間計算期限；交原子版本更新及明確的提醒／上移
 * 意圖。如果第一次工作晚至兩個期限均已達，依序記錄兩個未完成意圖；升級使原卡片綁定失效。
 *
 * 使用邊界與維護：工作不直接選收件人、送訊、建立行事曆或跨出 F4 呼叫生命週期。並行或重送由原案
 * CAS 和意圖唯一鍵界定，同租戶收件人由後續執行端回讀。保留期已到或案件已結案，立即返回且無寫入。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>同一教會同一預約的有界 F4 處理器。用借入的時鐘與資料層進行一個順序化判斷。</summary>
/// <param name="store">主機提供的權威 Store，擁有各次 I/O 的資源及逾時。</param>
/// <param name="utcNow">主機使用的 UTC 時計，測試可精確推進且不需要計時器。</param>
public sealed class BookingEscalationJob(IVenueBookingStore store, Func<DateTimeOffset> utcNow)
{
    /// <summary>只在當前版本且尚未逾期的待審案件產生固定意圖，永遠不改為已核准。</summary>
    public async Task<VenueMutationOutcome> RunAsync(Guid tenantId, Guid bookingId, CancellationToken cancellationToken)
    {
        var booking = await VenueBookingService.ReadScopedAsync(store, tenantId, bookingId, cancellationToken)
            .ConfigureAwait(false);
        if (booking is null)
            return VenueMutationOutcome.NotFound;
        var now = utcNow().ToUniversalTime();
        if (booking.State != VenueBookingState.Pending || now >= booking.HoldExpiresAtUtc || booking.EscalationStage >= 2 ||
            now < booking.CreatedAtUtc.AddHours(24))
            return VenueMutationOutcome.NotDue;

        var escalate = now >= booking.CreatedAtUtc.AddHours(48);
        if (!escalate && booking.EscalationStage == 1)
            return VenueMutationOutcome.NotDue;

        var next = booking with { Version = checked(booking.Version + 1), EscalationStage = escalate ? 2 : 1 };
        var intents = new List<VenueIntent>(2);
        if (booking.EscalationStage == 0)
            intents.Add(VenueBookingService.Intent(next, VenueIntentKind.RemindApprovers));
        if (escalate)
        {
            next = next with { ApprovalId = null, ApprovalVersion = null, SupersededApprovalId = booking.ApprovalId };
            intents.Add(VenueBookingService.Intent(next, VenueIntentKind.EscalateApproval));
        }

        return await store.TryMutateAsync(new VenueMutation(booking, next,
            escalate ? VenueMutationKind.Escalate : VenueMutationKind.Remind, now, null, null, intents.AsReadOnly()),
            cancellationToken).ConfigureAwait(false);
    }
}
