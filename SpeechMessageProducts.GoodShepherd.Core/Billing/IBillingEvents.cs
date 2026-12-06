/*
 * 檔案整體說明
 * 目的與定位：G4-1 帳務與 G4-5 發票交接的正式已付款事件。事件只在同一權威入帳交易保存。
 * 主要功能與流程：資料端以同一原付款和正式帳單提交一次唯一事件，持久投遞端以原事件 ID
 * 重放未完成的傳遞；發票消費端必須對該鍵實作冪等確認及單次開立。
 * 使用邊界與維護：事件不含銀行憑證、完整帳務聯絡人、金鑰或付款卡資料，不以 HTTP 參數取得授權。
 * 生命週期：每次投遞由同一權威 outbox owner 等候完成並傳遞取消。缺真實消費者時保留原事件未送出，
 * 合成測試可接同簽章介面，但不得以空處理器吞掉真實帳務事件。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>同一正式帳單在具明示 TWD 證據且原關聯吻合後，才在權威交易保存的發票輸入。</summary>
/// <param name="EventId">可在 outbox 與消費者唯一確認的伺服器持久識別。</param>
/// <param name="TenantId">當次已核對的教會正式主鍵。</param>
/// <param name="BillId">已結清的正式帳單主鍵。</param>
/// <param name="OrderNumber">被成功驗證的原商戶交易編號。</param>
/// <param name="Amount">與正式應收相符的權威付款金額。</param>
/// <param name="Currency">來自已驗銀行證據的原交易幣別。</param>
/// <param name="PaidAtUtc">已核對入帳所使用的 UTC 時間。</param>
public sealed record BillingPaidEvent(Guid EventId, Guid TenantId, Guid BillId, string OrderNumber, decimal Amount,
    string Currency, DateTimeOffset PaidAtUtc)
{
    /// <summary>事件資料只用於授權消費流程。一般紀錄使用共用事件識別投影。</summary>
    public override string ToString() => nameof(BillingPaidEvent);
}

/// <summary>已保存事件的可注入投遞邊界，消費者必須按原事件 ID 實作冪等。</summary>
public interface IBillingEvents
{
    /// <summary>投遞同一已確認的帳單事件。傳輸未知時不移除 outbox、不重新生成事件。</summary>
    /// <param name="message">來自權威 outbox 的已付款值；呼叫端不得由匿名回跳直接建立。</param>
    /// <param name="ct">當次投遞及 Host 的取消權杖。</param>
    Task PublishPaidAsync(BillingPaidEvent message, CancellationToken ct);
}
