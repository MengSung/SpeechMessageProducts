/*
檔案整體說明
目的與定位：線 C 的 Web 組合入口，由 Program 接入匯入及週報。
主要功能與流程：AddLaneC 在同一 builder 接入 CSV 匯入與週報。F4 週期工作仍使用既有共用排程 owner；G4-3 額度及 G4-4 儀表板已移交線 A，改由 AddLaneA 組合及映射。
MapLaneC 映射匯入與週報。營運快照已移交線 A，由 AddLaneA／MapLaneA 組合。各模組重驗各自的受權身分、資料來源及啟用條件。
使用邊界與維護：此檔只組合依賴，不讀操作人、租戶、User Secrets 或 SDK，也不跨請求保存狀態或資源。
D365 結構仍由部署工具管理。CompositionTests 枚舉路由並驗證匿名呼叫拒絕。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using SpeechMessageProducts.GoodShepherd2.Web.Import;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneC;

/// <summary>線 C 的固定組合點，只註冊與映射尚由線 C 負責的業務模組。</summary>
internal static class LaneCComposition
{
    /// <summary>用同一服務容器管理線 C 匯入與週報，各模組仍負責自身授權及資料範圍。</summary>
    public static void AddLaneC(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ImportEndpoints.Add(builder);
        WeeklyHosting.Add(builder);
    }

    /// <summary>把線 C 匯入與週報映射到 Host 的固定路由。</summary>
    public static void MapLaneC(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ImportEndpoints.Map(endpoints);
        WeeklyEndpoints.Map(endpoints);
    }
}
