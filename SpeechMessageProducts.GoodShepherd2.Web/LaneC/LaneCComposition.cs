/*
檔案整體說明
目的與定位：線 C 擁有的空組合入口，由線 A 的 G1-0a 建立，後續線 C 只在此註冊自身 DI 與 endpoint。
主要功能與流程：AddLaneC 接收 Program 建立的唯一 WebApplicationBuilder；MapLaneC 接收同一 Host 的
IEndpointRouteBuilder。G1-0a 尚無線 C 業務 endpoint，所以兩方法不註冊服務、不映射路由。
使用邊界：此檔不執行或呼叫 D365 結構部署，不讀 request、User Secrets、SQL、Channel 或租戶資料，沒有共享狀態、工作或資源。
維護與驗證：D365 結構仍由線 C 經部署工具與 01C／02 §7 管理；業務程式遵守 01C 落點及 `lane-C.md` 狀態。
接線由 CompositionTests 的 Program 呼叫次數、route map 與 build 驗證；空骨架不代表線 C 結構或功能已完成。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneC;

/// <summary>線 C 的固定組合入口；具體服務只由線 C 工作包註冊。</summary>
internal static class LaneCComposition
{
    /// <summary>線 C 註冊服務的位置；G1-0a 保持空骨架。</summary>
    /// <param name="builder">Program 唯一建立的 Host builder。</param>
    public static void AddLaneC(WebApplicationBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

    /// <summary>線 C 映射 endpoints 的位置；G1-0a 不暴露業務路由。</summary>
    /// <param name="endpoints">Program.BuildApplication 建立的 endpoint builder。</param>
    public static void MapLaneC(IEndpointRouteBuilder endpoints) => ArgumentNullException.ThrowIfNull(endpoints);
}
