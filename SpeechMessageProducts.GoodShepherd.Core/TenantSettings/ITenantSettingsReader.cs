/*
檔案整體說明

目的與定位：定義 G1-6 共用的教會設定讀取介面，提供訊息署名、宮格與各功能消費端同一版
設定快照。產品核心以權威組織與教會識別描述範圍，介面不依賴 Host 或 Dataverse 傳輸。

主要功能與流程：呼叫端用已授權的組織及教會識別讀取，取得該教會完整不可變版本或查無
資料。取消與來源失敗分開回傳，消費端不可把失敗當作可套用其他教會預設值的理由。

使用邊界與維護：伺服器先核身、確認組織與教會歸屬及用途權限，再呼叫介面。識別值不是
授權證明。若實作使用快取，須依權威組織、教會與版本分區，且快取讀取不取代重新授權。
介面不保留請求、憑證或資源。實際讀取器須在操作結束前排空借用的 I/O 並歸還資源。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

/// <summary>依已授權的教會範圍讀取同一版本的共用設定；呼叫端負責身分和用途授權。</summary>
public interface ITenantSettingsReader
{
    /// <summary>查詢完整設定快照，讓品牌、署名與功能預設值使用同一份已發布資料。</summary>
    /// <param name="organizationId">由伺服器確認的組織正式識別。</param>
    /// <param name="churchId">由伺服器確認歸屬的教會 account 正式識別。</param>
    /// <param name="cancellationToken">由呼叫端傳遞的取消訊號；來源失敗及取消須如實傳遞。</param>
    /// <returns>經來源驗證的該教會快照；範圍內查無資料時為 <see langword="null"/>。</returns>
    Task<TenantSettingsSnapshot?> ReadAsync(Guid organizationId, Guid churchId, CancellationToken cancellationToken);
}
