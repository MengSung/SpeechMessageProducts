/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 F4 喚醒時解除逾期的場地暫保留。時間以權威資料列和主機時計比較，不採用工作訊息聲稱的時間。
 *
 * 主要功能與流程：核對完整教會與案件，只有當前待審且已達保留期限才嘗試更新為逾期。權威以原版本 CAS
 * 並在同一交易釋放該原案的全部鎖；舊排程及並行核准不得使其他案件的占用受到影響。
 *
 * 使用邊界與維護：工作只借用單次資料層操作及時計，不使用 Session、權杖、長效計時器或 request 身分。
 * 接獲取消或真實資料層故障時交回主機，以同原案鍵查回及按排程政策恢復；預期未到期回傳明確結果。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>以權威版本和原期限釋放單一預約的 F4 工作。</summary>
/// <param name="store">權威資料層，擁有單次查閱與原子更新的連線及資源。</param>
/// <param name="utcNow">受控主機時計，決定是否到達資料列期限。</param>
public sealed class HoldExpiryJob(IVenueBookingStore store, Func<DateTimeOffset> utcNow)
{
    /// <summary>跨租戶或沒有該案時回傳查無，未到期或已結案時回傳未到期，其他只提交單次 CAS。</summary>
    public async Task<VenueMutationOutcome> RunAsync(Guid tenantId, Guid bookingId, CancellationToken cancellationToken)
    {
        var booking = await VenueBookingService.ReadScopedAsync(store, tenantId, bookingId, cancellationToken)
            .ConfigureAwait(false);
        if (booking is null)
            return VenueMutationOutcome.NotFound;

        var now = utcNow().ToUniversalTime();
        if (booking.State != VenueBookingState.Pending || now < booking.HoldExpiresAtUtc)
            return VenueMutationOutcome.NotDue;

        var next = booking with { State = VenueBookingState.Expired, Version = checked(booking.Version + 1) };
        return await store.TryMutateAsync(new VenueMutation(booking, next, VenueMutationKind.Expire, now,
            null, null, []), cancellationToken).ConfigureAwait(false);
    }
}
