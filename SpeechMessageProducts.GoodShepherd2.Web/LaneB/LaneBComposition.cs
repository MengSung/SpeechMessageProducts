/*
檔案整體說明
目的與定位：線 B 擁有的空組合入口，由線 A 的 G1-0a 建立，後續線 B 只在此註冊自身 DI 與 endpoint。
主要功能與流程：AddLaneB 接收 Program 建立的唯一 WebApplicationBuilder；MapLaneB 接收同一 Host 的
IEndpointRouteBuilder。G1-0a 尚無線 B 業務 endpoint，所以兩方法不註冊服務、不映射路由。
使用邊界：此檔不讀設定、request、User Secrets、D365、SQL、LINE 或租戶資料，沒有共享狀態、工作或可釋放資源。
維護與驗證：新增功能須遵守 01B 落點及 `lane-B.md` 狀態，不修改線 A/C Program 或本線以外目錄；接線由
CompositionTests 的 Program 呼叫次數、route map 及 build 驗證。空骨架不代表線 B 功能已完成。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>線 B 的固定組合入口；具體服務只由線 B 工作包註冊。</summary>
internal static class LaneBComposition
{
    /// <summary>線 B 註冊服務的位置；G1-0a 保持空骨架。</summary>
    /// <param name="builder">Program 唯一建立的 Host builder。</param>
    public static void AddLaneB(WebApplicationBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

    /// <summary>線 B 映射 endpoints 的位置；G1-0a 不暴露業務路由。</summary>
    /// <param name="endpoints">Program.BuildApplication 建立的 endpoint builder。</param>
    public static void MapLaneB(IEndpointRouteBuilder endpoints) => ArgumentNullException.ThrowIfNull(endpoints);
}
