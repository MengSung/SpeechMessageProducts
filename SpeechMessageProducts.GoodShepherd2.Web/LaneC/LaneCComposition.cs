/*
檔案整體說明
目的與定位：線 C 擁有的 Web 組合入口，由 Program 接入匯入、週報、受控 F5 額度及營運快照。
主要功能與流程：AddLaneC 在同一 builder 接入 CSV、額度、週報與營運快照。週報、額度對帳與營運快照沿用同一 F4 所有者。
MapLaneC 映射匯入、週報及營運快照。各模組重驗各自的受權身分、資料來源及啟用條件。
使用邊界與維護：此檔只組合依賴，不讀操作人、租戶、User Secrets 或 SDK，也不跨請求保存狀態或資源。
D365 結構仍由部署工具管理。CompositionTests 枚舉路由並驗證匿名呼叫拒絕。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Import;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneC;

/// <summary>線 C 擁有的固定組合點，只註冊與映射自身業務模組。</summary>
internal static class LaneCComposition
{
    /// <summary>用同一服務容器管理四項功能，各模組仍負責自身授權與資源範圍。</summary>
    public static void AddLaneC(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ImportEndpoints.Add(builder);
        QuotaPushHosting.Add(builder);
        QuotaReconcileSchedule.Add(builder);
        WeeklyHosting.Add(builder);
        DashboardHosting.Add(builder);
    }

    /// <summary>把匯入、週報及已啟用的營運快照映射到 Host 的固定路由。</summary>
    public static void MapLaneC(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ImportEndpoints.Map(endpoints);
        WeeklyEndpoints.Map(endpoints);
        DashboardEndpoints.Map(endpoints);
    }
}
