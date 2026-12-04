/*
檔案整體說明

目的與定位：定義 G1-6 牧養樹讀取介面，供管理中心、會友查詢及報表依正式節點識別
查閱樹和擷取當下路徑。核心介面不綁定 Dataverse、報表或 Web 傳輸。

主要功能與流程：以伺服器已授權的組織及教會讀取一棵完整的不可變牧養樹。樹可為空；
未找到範圍時回傳空值。來源錯誤或取消由呼叫端觀察，不能回傳部分樹或其他教會的資料。

使用邊界與維護：呼叫端先驗證身分、用途與教會歸屬，再以權威識別查詢。實作若借用
連線或來源租約，須在讀取完成、取消或失敗時歸還，且不得用於其他已授權範圍。介面
不持有任何跨請求狀態、快取、連線、憑證或須釋放的資源。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Pastoral;

/// <summary>讀取單一已授權教會完整且不可變的牧養樹。</summary>
public interface IPastoralTreeReader
{
    /// <summary>取得可依正式節點識別定位路徑的樹快照；讀取失敗時不發布資料。</summary>
    /// <param name="organizationId">伺服器確認的組織正式識別。</param>
    /// <param name="churchId">由伺服器確認歸屬的教會 account 正式識別。</param>
    /// <param name="cancellationToken">用於停止本次讀取的呼叫端取消訊號。</param>
    /// <returns>該教會完整的牧養樹；範圍內查無資料時為 <see langword="null"/>。</returns>
    Task<PastoralTreeSnapshot?> ReadAsync(Guid organizationId, Guid churchId, CancellationToken cancellationToken);
}
