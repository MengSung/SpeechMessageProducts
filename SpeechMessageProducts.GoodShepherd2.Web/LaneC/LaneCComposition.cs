/*
檔案整體說明
目的與定位：線 C 擁有的 Web 組合入口，由 Program 接入匯入、週報及受控 F5 額度。
主要功能與流程：AddLaneC 在同一 builder 依序接入 CSV、額度及週報服務。週報沿用同一 F4 所有者。
MapLaneC 在固定前綴接入受 F6 與 F8 保護的匯入與週報。實際權限和資料端由各模組驗證。
使用邊界與維護：此檔只組合依賴，不讀操作人、租戶、User Secrets 或 SDK，也不跨請求保存狀態或資源。
D365 結構仍由部署工具管理。CompositionTests 枚舉路由並驗證匿名呼叫拒絕。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using SpeechMessageProducts.GoodShepherd2.Web.Import;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneC;

/// <summary>線 C 擁有的固定組合點，只註冊與映射自身業務模組。</summary>
internal static class LaneCComposition
{
    /// <summary>匯入、額度與週報由同一服務容器管理，讓各模組的授權與資源所有權保持原範圍。</summary>
    public static void AddLaneC(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ImportEndpoints.Add(builder);
        QuotaPushHosting.Add(builder);
        WeeklyHosting.Add(builder);
    }

    /// <summary>由 Host 主路由映射會友匯入的範本、預覽、確認及週報端點。</summary>
    public static void MapLaneC(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ImportEndpoints.Map(endpoints);
        WeeklyEndpoints.Map(endpoints);
    }
}
