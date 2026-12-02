/*
 * 檔案整體說明
 * 目的與定位：將營業人應用 API 1.8 轉成核心的賣方範圍查詢契約，供買受人資料驗證使用。
 * 主要功能與流程：部署組合根只綁定一個已確認的測試賣方，四個查詢入口共用完整範圍與環境的
 * 核對。符合時才借用該賣方的查詢客戶端，輸出固定結果與已知代碼。組態錯誤仍為待確認。
 * 使用邊界與維護：呼叫端必須先依伺服器驗證的身分解析賣方；輸入資料不參與組態、端點或金鑰選擇。
 * 只保存該測試部署的不可變賣方識別，不保留各次的賣方快照、條碼、結果或取消註冊。
 * 客戶端與共用連線池歸根容器。範圍或環境不同時不取序號、不做傳輸，也不揭露配置給其他賣方。
 */
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using CorePlatformQueryResult = SpeechMessage.Invoicing.Models.PlatformQueryResult;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>只讓部署綁定的測試賣方使用該部署的查詢應用身分。</summary>
internal sealed class SellerBoundPlatformQueries(PlatformApiClient client, SellerScope authorizedSeller)
    : IPlatformQueryClient
{
    /// <summary>依已驗證的賣方設定核對手機條碼，不使用載具原值作為查詢身分。</summary>
    public Task<CorePlatformQueryResult> LookupMobileBarcodeAsync(
        SellerProfile profile, string barcode, CancellationToken cancellationToken) =>
        LookupAsync(profile, barcode, PlatformApiAction.MobileBarcode, cancellationToken);

    /// <summary>依已驗證的賣方設定核對捐贈碼，設定缺失或回覆不確定由核心留待確認。</summary>
    public Task<CorePlatformQueryResult> LookupDonationCodeAsync(
        SellerProfile profile, string donationCode, CancellationToken cancellationToken) =>
        LookupAsync(profile, donationCode, PlatformApiAction.Donation, cancellationToken);

    /// <summary>核對指定的買受人統編是否為營業人，不將其用於決定授權範圍。</summary>
    public Task<CorePlatformQueryResult> LookupTaxIdAsync(
        SellerProfile profile, string taxId, CancellationToken cancellationToken) =>
        LookupAsync(profile, taxId, PlatformApiAction.BusinessType, cancellationToken);

    /// <summary>核對測試統編的接收方式狀態；查詢以前不變更發票狀態或通道。</summary>
    public Task<CorePlatformQueryResult> LookupReceiveRouteAsync(
        SellerProfile profile, string taxId, CancellationToken cancellationToken) =>
        LookupAsync(profile, taxId, PlatformApiAction.ReceiveRoute, cancellationToken);

    /// <summary>完整賣方範圍與核定環境相符才使用本部署憑證。轉換時不採用任何平台自由文字。</summary>
    private async Task<CorePlatformQueryResult> LookupAsync(
        SellerProfile profile, string value, PlatformApiAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.Environment != InvoicingEnvironment.Test || profile.Scope != authorizedSeller)
        {
            return new(PlatformVerification.Unknown);
        }

        var result = await client.QueryAsync(action, value, cancellationToken).ConfigureAwait(false);
        var verification = result.Status switch
        {
            PlatformQueryStatus.Positive => PlatformVerification.Exists,
            PlatformQueryStatus.Negative => PlatformVerification.DoesNotExist,
            PlatformQueryStatus.InvalidInput => PlatformVerification.InvalidInput,
            _ => PlatformVerification.Unknown,
        };

        return new(verification, result.KnownCode);
    }
}
