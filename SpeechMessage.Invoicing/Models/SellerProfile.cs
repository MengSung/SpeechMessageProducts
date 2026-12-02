/*
檔案整體說明
目的與定位：定義電子發票共通層的賣方隔離鍵與設定快照，供主機解析、SQL 過濾及送件版次核對。
主要功能與流程：已驗證呼叫端提供產品及租戶，由賣方解析器讀出設定，將 Scope、傳輸模式、環境、版次與秘密參照交給該次服務或工作。
使用邊界與維護：這是不可變資料快照，不會自行驗證或取得授權，HTTP 或 UI 不能將其當成輸入身分。每次讀寫須使用由伺服器解析的範圍；使用後不在本檔快取、保存 Session 或連線。金鑰僅以參照表示，診斷不得輸出完整設定；資料庫及來源契約測試驗證賣方邊界。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>已由伺服器解析的賣方範圍識別。只由可信主機及服務產生，不能從呼叫請求繫結。</summary>
/// <param name="SellerId">資料庫賣方穩定 ID，所有發票查詢都要用此鍵限制。</param>
/// <param name="Product">已驗證的應用程式代碼。</param>
/// <param name="Kind">賣方型態，用於判定租戶隔離及傳輸資格。</param>
/// <param name="TenantId">伺服器解析的租戶；平台賣方為空。</param>
public sealed record SellerScope(Guid SellerId, string Product, SellerKind Kind, Guid? TenantId)
{
    /// <summary>診斷只顯示模型型別，避免把租戶或個案的完整隔離身分送出。</summary>
    public override string ToString() => nameof(SellerScope);
}

/// <summary>供當次操作使用的賣方設定；這份資料不攜帶秘密值或連線。</summary>
/// <param name="Scope">由賣方設定資料決定的隔離範圍。</param>
/// <param name="TaxId">開票時輸出的賣方統編。</param>
/// <param name="DisplayName">財政部訊息所需的賣方名稱。</param>
/// <param name="ChannelName">由部署註冊表辨識的通道識別，不能從 HTTP 傳入指定。</param>
/// <param name="Mode">此賣方採用的開立模式。</param>
/// <param name="Environment">此賣方核定的資料來源與執行環境。</param>
/// <param name="CredentialEpoch">密鑰次數版次，所有佇列工作都須比對目前值。</param>
/// <param name="TransmissionEnabled">由受控設定及模式共同決定的傳輸開關。</param>
/// <param name="CredentialReference">只供秘密解析器使用的鍵名稱，允許未設定。</param>
/// <param name="CredentialExpiresAtUtc">可揭露到期狀態所需的 UTC 時間，可為空。</param>
public sealed record SellerProfile(
    SellerScope Scope,
    string TaxId,
    string DisplayName,
    string ChannelName,
    IssueMode Mode,
    InvoicingEnvironment Environment,
    long CredentialEpoch,
    bool TransmissionEnabled,
    string? CredentialReference = null,
    DateTimeOffset? CredentialExpiresAtUtc = null)
{
    /// <summary>
    /// 由同一份賣方設定提供的營業地址。MIG 4.1 表 15-3 要求 F0401 帶此欄；
    /// 未設定的舊賣方仍可載入設定，但不得組成 F0401。地址不供一般診斷或對外清單顯示。
    /// </summary>
    public string? Address { get; init; }

    /// <summary>不在記錄表示式顯示賣方統編、地址、秘密參照或環境設定。</summary>
    public override string ToString() => nameof(SellerProfile);
}
