/*
檔案整體說明
目的與定位：將主機身分、賣方資料及秘密參照分離，讓核心不從 UI 取得賣方權限。
主要功能與流程：呼叫端範圍只由伺服器供應，解析器透過賣方設定儲存找出唯一設定；送件前專用秘密提供者核對賣方及版次，將當次借用的材料交給通道。
使用邊界與維護：介面不實作快取、配置或秘密發行。實作者必須用已驗證的範圍隔離讀取，不保存 HttpContext、Session，密鑰緩衝由租約唯一擁有並在送件結束清除。取消及過期不得把上一次材料帶入另一次操作；隔離與輪替由跨賣方測試驗證。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>主機提供的本次已驗證應用程式及租戶身分；未驗證時不回傳範圍。</summary>
public interface IInvoicingCallerScope
{
    /// <summary>取得當次主機驗證的身分，不讀取 request body 或自稱租戶的表頭。</summary>
    /// <param name="cancellationToken">取消主機身分取得，不保存取消註冊。</param>
    /// <returns>已驗證的呼叫端 scope 或空值。</returns>
    ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken);
}

/// <summary>由伺服器內部信任的 caller 解析對應的唯一賣方，缺失及無法證明時拒絕。</summary>
public interface ISellerResolver
{
    /// <summary>以已驗證產品及租戶查詢有效設定，不使用由外部輸入取得的賣方 ID。</summary>
    /// <param name="caller">伺服器驗證後的呼叫端。</param>
    /// <param name="cancellationToken">取消當次解析。</param>
    /// <returns>及時取得的賣方設定或空值。</returns>
    Task<SellerProfile?> ResolveAsync(InvoicingCaller caller, CancellationToken cancellationToken);
}

/// <summary>賣方設定的隔離儲存邊界；只接受可信主機身分或已解析賣方。</summary>
public interface ISellerProfileStore
{
    /// <summary>從可信 caller 的產品與租戶識別定位唯一的賣方設定。</summary>
    /// <param name="caller">伺服器驗證後的範圍。</param>
    /// <param name="cancellationToken">取消此次查詢。</param>
    /// <returns>既有設定的不可變快照或空值。</returns>
    Task<SellerProfile?> FindAsync(InvoicingCaller caller, CancellationToken cancellationToken);

    /// <summary>依已驗證的賣方隔離鍵重讀設定，供傳輸前核對輪替。</summary>
    /// <param name="scope">伺服器維護的賣方範圍。</param>
    /// <param name="cancellationToken">取消此次查詢。</param>
    /// <returns>完整核對過隔離鍵的當前設定或空值。</returns>
    Task<SellerProfile?> FindByScopeAsync(SellerScope scope, CancellationToken cancellationToken);
}

/// <summary>為一次通道操作解析正確賣方及版次的秘密，不以任意搜尋字串讀秘密。</summary>
public interface ISellerCredentialProvider
{
    /// <summary>依受信任賣方設定與期待版次開啟借用；資料異常不得回傳其他賣方或舊版次憑證。</summary>
    /// <param name="profile">已驗證供當次操作使用的賣方完整設定。</param>
    /// <param name="expectedEpoch">持久化操作記錄的密鑰版次。</param>
    /// <param name="cancellationToken">開啟失敗或取消時，由提供者清理尚未交付的材料。</param>
    /// <returns>呼叫端在當次操作結束時負責 Dispose 的唯一租約。</returns>
    ValueTask<ISellerCredentialLease?> OpenAsync(SellerProfile profile, long expectedEpoch,
        CancellationToken cancellationToken);
}

/// <summary>僅於單次通道呼叫存活的機密資料擁有者；不能保存到記錄、背景工作、他賣方範圍或快取。</summary>
public interface ISellerCredentialLease : IDisposable
{
    /// <summary>該賣方此操作使用的 API 應用程式識別，僅在租約範圍借用。</summary>
    string? AppId { get; }

    /// <summary>可簽署當次資料的 API 密鑰緩衝；不得複製到持久輸出，Dispose 時由擁有者清除。</summary>
    ReadOnlyMemory<byte> ApiKey { get; }
}
