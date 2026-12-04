/*
 * 檔案整體說明
 * 目的與定位：定義 G1-2 純 Core 對當次營運審核角色驗證的窄介面，供線 A Web adapter 轉接 F8。
 * 主要功能與流程：ReviewService 每個決定只呼叫 IsOperatorAsync 一次；介面只收已解析的 Contact ID 與取消權杖，不接受角色名稱、租戶或產品路由。實際平台 account、產品、feature 與 F8 決策由 Host adapter 固定及即時驗證。
 * 使用邊界與維護：Contact ID 必須來自已驗簽 Webhook 和 F9 Resolve，純 Core 不把它視為授權證明，不保存身分或角色快照。介面不擁有 SDK、Session、token、cache 或背景工作。
 * 資源與失敗：Web adapter 借用既有 F8 policy，由其唯一擁有 SDK lease；取消與真正服務故障沿原路傳遞。Core 測試以單案 fake roster 注入 allow／deny，這不等同平台角色或 U1 實機驗收。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>ReviewService 可查詢 F8 營運審核角色的窄介面。</summary>
public interface IReviewOperatorRoster
{
    /// <summary>即時重驗指定 Contact 是否具有固定平台 account 的營運審核權限。</summary>
    Task<bool> IsOperatorAsync(Guid contactId, CancellationToken cancellationToken);
}
