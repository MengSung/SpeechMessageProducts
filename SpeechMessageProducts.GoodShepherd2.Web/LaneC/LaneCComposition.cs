/*
檔案整體說明
目的與定位：線 C 擁有的 Web 組合入口，由 Program 接入匯入等線 C 服務。
主要功能與流程：AddLaneC 以唯一 builder 注入 CSV 核心，MapLaneC 在固定 API 前綴接入受 F6 與 F8 保護的匯入。
使用邊界與維護：此檔只組合依賴，不讀操作人、租戶、User Secrets 或 SDK，也不跨請求保存狀態或資源。
D365 結構仍由部署工具管理。CompositionTests 枚舉路由並驗證匿名呼叫拒絕。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using SpeechMessageProducts.GoodShepherd2.Web.Import;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneC;

/// <summary>線 C 擁有的固定組合點，只註冊與映射自身業務模組。</summary>
internal static class LaneCComposition
{
    /// <summary>讓匯入核心與 Host 使用同一組服務容器，不建立獨立容器或租約。</summary>
    public static void AddLaneC(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ImportEndpoints.Add(builder);
    }

    /// <summary>由 Host 主路由映射會友匯入的範本、預覽與確認端點。</summary>
    public static void MapLaneC(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ImportEndpoints.Map(endpoints);
    }
}
