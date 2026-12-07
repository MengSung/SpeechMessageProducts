/*
 * 檔案整體說明
 *
 * 目的與定位：補上 G1-3 既有 F4 到期工作與 G4-2 後續處理的 Core 契約，保留 Web 原有排程鍵與診斷。
 *
 * 主要功能與流程：Web 擁有 F4 分派及產品、組織、教會和空 payload 驗證，已配置後續實作時才傳入
 * 受信任組織及教會正式識別。後續實作讀回原交易及期限，傳輸未知只能沿原商戶單查詢。
 *
 * 使用邊界與維護：型別只宣告介面，沒有資料保留、網路、Session 或背景資源。實作者與 Web 的
 * 取消、失敗回收及資源排空依各自契約；未啟用 G4-2 時可維持既有到期診斷與工作語意。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Activation;

/// <summary>既有 F4 驗證原工作範圍後，可選擇注入的試用到期處理器。</summary>
public interface ITrialExpiryProcessor
{
    /// <summary>只處理原已認證教會的權威到期意圖，不接收使用者聲稱的到期時間、付款命令或訂單號。</summary>
    Task ProcessAsync(Guid organizationId, Guid tenantId, CancellationToken cancellationToken);
}
