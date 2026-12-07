/*
 * 檔案整體說明
 * 目的與定位：G4-1 已驗銀行結算資料與帳務核心的交接點，沒有匿名 HTTP 入口。
 * 主要功能與流程：傳遞核定的租戶、商店、原單、驗簽結果和原交易明示幣別；由核心對應正式應收
 * 並保存同一入帳事件或需留存的原單異常，拒絕任何缺憑據、未表明幣別或不符合原權威的結果。
 * 使用邊界與維護：只供具權威 F10 驗證能力的伺服器呼叫，瀏覽器回跳不能直接呼叫本類別。
 * 資源與驗證：操作等候完成並傳遞取消。只有核對過的付款內容留在權威回執，不保存交易憑證、原本文或背景狀態。
 * 定向測試驗成功缺單、錯金額／幣別及重送；實際永豐明示幣別未交接前不裝配。
 */
using SpeechMessageProducts.GoodShepherd.Core.Billing;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>代表已完成 F10 查證及商店定位的單次帳單結果，供測試或受控產品接線使用。</summary>
internal sealed class BillingCallbackHandler(ChargeService service)
{
    /// <summary>等候正式入帳或權威異常紀錄。缺幣別證明維持未知及零權威寫入。</summary>
    internal Task<BillingPaymentStatus> ApplyAsync(BillingTenantScope scope, BillingProviderEvidence evidence,
        CancellationToken ct) => service.ApplyCallbackAsync(scope, evidence, ct);
}
