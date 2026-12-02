/*
檔案整體說明
目的與定位：在電子發票核心使用已驗證的產品及租戶身分選擇唯一賣方，避免以外部輸入取得其他賣方權限。
主要功能與流程：拒絕格式錯誤或欠缺有效範圍的呼叫端；向隔離儲存查詢一筆設定並回讀核對產品、賣方類型與租戶。
使用邊界與維護：主機驗證權限，解析器驗證範圍的一致性。解析器不從 HTTP、Session、表單或統編取得權限，也不快取設定與金鑰。
資料庫作業及連線由儲存擁有，沿用此次權杖；未命中及錯範圍均回空值。合成測試應驗證未經核准的範圍不觸及後續業務操作。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>從主機已驗證的產品與租戶範圍取得唯一且一致的賣方設定。</summary>
/// <param name="profiles">依完整範圍查詢且各自釋放資料庫資源的儲存。</param>
public sealed class SellerResolver(ISellerProfileStore profiles) : ISellerResolver
{
    /// <summary>核對呼叫端範圍及儲存結果，任何未知或不一致的身分均拒絕解析。</summary>
    /// <param name="caller">只可由可信主機提供的已驗證呼叫端範圍。</param>
    /// <param name="cancellationToken">連同這次資料庫查詢一併取消。</param>
    /// <returns>同一產品與租戶的設定，或無法證實時的空值。</returns>
    public async Task<SellerProfile?> ResolveAsync(InvoicingCaller caller, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValid(caller))
        {
            return null;
        }

        var profile = await profiles.FindAsync(caller, cancellationToken).ConfigureAwait(false);
        return profile is not null
            && profile.Scope.SellerId != Guid.Empty
            && profile.Scope.Kind == caller.Kind
            && profile.Scope.TenantId == caller.TenantId
            && string.Equals(profile.Scope.Product, caller.Product, StringComparison.Ordinal)
            && (profile.Scope.Kind != SellerKind.Tenant || !profile.TransmissionEnabled)
            ? profile
            : null;
    }

    /// <summary>依賣方資料表的精確 ASCII 產品鍵及租戶邊界驗證已解析身分。</summary>
    /// <param name="caller">準備送入儲存的候選，不容許非類型範圍或預設 GUID。</param>
    /// <returns>可安全查詢時為 true。</returns>
    internal static bool IsValid(InvoicingCaller caller) =>
        caller.Product is { Length: > 0 and <= 32 } && caller.Product.All(char.IsAsciiLetterOrDigit)
        && (caller.Kind switch
        {
            SellerKind.Platform => caller.TenantId is null,
            SellerKind.Tenant => caller.TenantId is not null && caller.TenantId != Guid.Empty,
            _ => false
        });
}
