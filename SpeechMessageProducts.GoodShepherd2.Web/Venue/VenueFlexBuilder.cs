/*
 * 檔案整體說明
 * 目的與定位：為同教會當前待審的場地借用準備 F9 Flex 權威候選。
 * 主要功能與流程：以原借用主鍵及即將綁定版本生成正式用途，限制有效期在保留截止前，沿 F9 官方按鈕及回呼。
 * 使用邊界與維護：輸入僅來自已核對的場地與申請。候選不保存收件人、token、連線，無發送或建單副作用。
 * 失敗與驗證：狀態、版本、截止或範圍過時拒絕生成；另由 F9/F5 及原交易驗證權限和發送安全，合成測試不能當實機。
 */
using System.Globalization;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Venue;

namespace SpeechMessageProducts.GoodShepherd2.Web.Venue;

/// <summary>以同一已驗權威場地原案生成 F9 快照，不自行實作 postback 認證。</summary>
internal static class VenueFlexBuilder
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    /// <summary>只有將要綁定的同教會、同資源待決案可用，任何晚於占用期限的卡片都拒絕產生。</summary>
    internal static ApprovalRequest Build(VenueBookingSnapshot row, VenueResourceRow resource, DateTimeOffset now)
    {
        var duration = row.HoldExpiresAtUtc - now;
        if (row.TenantId == Guid.Empty || row.TenantId != resource.TenantId || row.ResourceId != resource.Id ||
            row.BookingId == Guid.Empty || row.Version < 1 || row.State != VenueBookingState.Pending ||
            row.ApprovalId is not null || now.Offset != TimeSpan.Zero || duration < TimeSpan.FromSeconds(1))
            throw new ArgumentException("Invalid venue approval request.");

        // 權威綁定原事件同時將版本加一；候選若遇其他更新就不可重新套用到新版本。
        string type = VenueApprovalHandler.Prefix + checked(row.Version + 1).ToString(CultureInfo.InvariantCulture);
        var occurrences = row.ReadOccurrences();
        return new ApprovalRequest(type, row.TenantId, "new_venuebooking", row.BookingId, "場地借用簽核",
            [new("場地", resource.Name), new("第一次開始", Display(row.StartsAt)), new("第一次結束", Display(row.EndsAt)),
                new("場次", occurrences.Count.ToString(CultureInfo.InvariantCulture)),
                new("最後結束", Display(occurrences[^1].EndsAt))],
            ["無法安排"], duration, VenueApprovalHandler.Feature);
    }

    /// <summary>卡片只以臺北時間顯示當前權威時段，不把文字當作可回傳的身份或日期。</summary>
    private static string Display(DateTimeOffset at) => at.ToOffset(Taipei).ToString("yyyy-MM-dd HH:mm zzz",
        CultureInfo.InvariantCulture);
}
