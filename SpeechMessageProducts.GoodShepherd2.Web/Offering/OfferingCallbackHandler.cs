/*
 * 檔案整體說明
 * 目的與定位：G2-6 付款確認規則與已核驗 F10 證據的交接點。
 * 主要流程：重新核對原商店、業務單號、已驗明示幣別與金額，再以資料端的唯一交易入帳。
 * 使用邊界與維護：僅供伺服器已驗證的合成證據或日後核定的銀行映射呼叫。拒絕把 §8.4 或 §8.5 預設幣別當證明。
 * 使用資源與驗證：等待當次權威讀寫與取消，無快取、排程、重送、網路或回呼檢查配額的新入口。
 * 合成測試重送已驗向量及缺幣別，資料端只寫一次，未知零寫入。
 */
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>提供銀行證明交付後使用的產品回呼處理，不把公開表單當付款權威。</summary>
internal sealed class OfferingCallbackHandler(IOfferingAuthorityStore store)
{
    /// <summary>只接受伺服器已核驗的原單證據，缺幣別維持原案 Unknown。</summary>
    internal Task<OfferingConfirmation> ApplyVerifiedAsync(OfferingPaidEvidence evidence, CancellationToken ct) =>
        evidence.MerchantProfile == OfferingEndpoints.Profile
            ? new OfferingService(store).ConfirmCardAsync(evidence, ct)
            : Task.FromResult(OfferingConfirmation.Unknown);
}
