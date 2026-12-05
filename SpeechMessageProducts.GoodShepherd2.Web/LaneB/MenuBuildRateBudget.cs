/*
檔案整體說明

目的與定位：讓線 B 的 RichMenu 工作使用共用 F4 SQL 原子預算，讓多 Host
及重啟後仍共用同一產品、Channel、操作種類與 UTC 小時的配額。此類別是 scoped 無狀態轉接器，
不自行計數、不直接呼叫 LINE，也不替代持久工作排程。

主要功能與流程：呼叫端提供伺服器授權後的 Channel GUID，轉接器固定以 GoodShepherd2 產品鍵、
N 格式 Channel 識別及 `richmenu-create`／`richmenu-delete` 操作鍵呼叫 F4。F4 只用 Host 啟動已驗證的速率快照。取得額度回 true；已耗盡時回 false，工作端必須停止外部操作並由 F4 排到下一 UTC 小時。

信任邊界與生命週期：Channel GUID 必須來自權威伺服器資料，此轉接器不執行授權。F4 SQL 連線、分散鎖及 Host 關閉生命週期仍由共用排程器
唯一擁有。單次方法只 await 該 SQL 操作，不建立 timer、task、cache、使用者狀態或額外連線。
取消由呼叫端傳入並向 F4 傳遞；SQL lock、連線與交易由 F4 確定釋放。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>限定線 B 的產品與操作鍵，向共用 F4 SQL 預算取得單一 Channel 的 RichMenu 操作額度。</summary>
internal sealed class MenuBuildRateBudget
{
    private readonly IChannelRateBudget _budget;

    /// <summary>建立單次作用範圍的轉接器；借用 F4 預算服務，不取得其 SQL 或 Host 資源所有權。</summary>
    /// <param name="budget">由共用 F4 DI 提供的 SQL 原子預算服務。</param>
    /// <exception cref="ArgumentNullException">任一依賴為 null。</exception>
    public MenuBuildRateBudget(IChannelRateBudget budget)
    {
        _budget = budget ?? throw new ArgumentNullException(nameof(budget));
    }

    /// <summary>為單一 Channel 的建立操作向 F4 取得本 UTC 小時的一次額度。</summary>
    /// <param name="channelId">伺服器授權並讀回的正式 Channel GUID。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，直接傳遞至 F4 SQL 預算操作。</param>
    /// <returns>允許建立時為 true；配額耗盡時為 false，呼叫端應停止並等待 F4 延期。</returns>
    /// <exception cref="ArgumentException">Channel GUID 為空。</exception>
    public Task<bool> TryAcquireCreateAsync(Guid channelId, CancellationToken cancellationToken)
    {
        ValidateChannel(channelId);
        return _budget.TryAcquireAsync(GoodShepherd2Product.Name, channelId.ToString("N"),
            "richmenu-create", cancellationToken);
    }

    /// <summary>為單一 Channel 的刪除操作向 F4 取得本 UTC 小時的一次額度。</summary>
    /// <param name="channelId">伺服器授權並讀回的正式 Channel GUID。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，直接傳遞至 F4 SQL 預算操作。</param>
    /// <returns>允許刪除時為 true；配額耗盡時為 false，呼叫端應停止並等待 F4 延期。</returns>
    /// <exception cref="ArgumentException">Channel GUID 為空。</exception>
    public Task<bool> TryAcquireDeleteAsync(Guid channelId, CancellationToken cancellationToken)
    {
        ValidateChannel(channelId);
        return _budget.TryAcquireAsync(GoodShepherd2Product.Name, channelId.ToString("N"),
            "richmenu-delete", cancellationToken);
    }

    private static void ValidateChannel(Guid channelId)
    {
        if (channelId == Guid.Empty)
            throw new ArgumentException("A server-validated Channel identity is required.", nameof(channelId));
    }
}
