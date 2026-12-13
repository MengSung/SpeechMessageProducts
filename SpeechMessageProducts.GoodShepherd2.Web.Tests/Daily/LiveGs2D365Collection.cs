/*
檔案整體說明
目的與定位：定義 GS2 測試專案內會實際寫入 goodshepherd20 的 LiveGS2 D365 測試集合。
主要功能與流程：使用 xUnit DisableParallelization 集合，讓同一工作包由安全入口一次選取的多個 LiveGS2 測試依序執行；每個測試仍自行取得並釋放 test-env-d365.lock，鎖仍是跨程序的唯一互斥來源。
使用邊界與維護：本集合只序列化標記此集合的測試，不改動離線測試的並行方式。集合不持有 SDK、憑證、測試資料或背景資源；測試案例仍各自擁有連線租約、鎖與資料清理。
驗證方式：G2-1 安全入口會同時選取簽到與經文匯入 LiveGS2；實際成功回執須確認兩案例依序完成，且鎖於每例結束後釋放。
*/
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>為同一工作包的實機 D365 測試提供跨案例串行化。</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LiveGs2D365TestSuite
{
    /// <summary>集合識別名稱供所有同時取得 test-env-d365.lock 的測試共用。</summary>
    public const string Name = "GS2 LiveGS2 D365";
}
