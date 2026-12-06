# 技術設計

## 邊界

- 線 A 程式檔案依 01 §3 歸屬與 01A 各包落點控制。共用檔案先依 02 §5.4、§5.2 取得鎖並立即整合。
- Webhook 與 LIFF 行為沿用共通層既有驗簽、Host、F6 身分解析、F8 授權、F5 推播及共用例外診斷契約。G1-0a 只提供三線組合入口與分派擴充點。
- Core 介面只用於純業務契約，維持 `net462;net10.0` 相容。Web 組合根負責 ASP.NET Core Endpoint、測試主機與 LIFF 靜態頁路由。
- D365 結構只由線 C 經部署工具管理。線 A 對缺少的結構提出變更單，程式與測試先使用合成依賴。

## 安全與生命週期

- 每個事件由既有 bounded queue 開立的 DI scope 處理。分派器與事件 handler 不得把 WebhookEnvelope、ReplyToken、身分、教會狀態或請求服務保存在 singleton／static 狀態。
- Dispatcher 依明確的前綴和優先序選擇唯一 handler。無匹配 handler 不產生 Reply 或 Push；handler 故障保留真實例外並交由既有 queue 診斷路徑。
- LIFF state 僅是路由提示。路由目標必須來自固定本機 allowlist，目標頁與 API 仍由 ID Token、F6 與 F8 驗證。路由探索、請求與監聽器屬頁面 scope，離頁或逾時時確定取消及清理。
- 三個 lane 設定為無秘密空物件，啟動時必須載入。憑證只留在 User Secrets 或部署設定。
- `GoodShepherd2TestHost` 依使用者核定使用真實 Kestrel 與 `Program.BuildApplication`。它只能綁 `127.0.0.1:0`，各實例自行擁有 Host、組態與 DI 容器，清除機器環境／User Secrets 組態來源，並從測試覆寫注入假 LIFF 身分、假時鐘、假推播及教會 A／B 種子。xUnit fixture 以 `IAsyncLifetime` 排空並 Dispose Host，斷言 listener 與背景工作已釋放。此為 01 §4 的測試 Host 用語修正，不引入 NuGet 依賴或修改測試 csproj；不連接真實 D365、SQL、LINE 或金流。

## 相容與整合

- `Program.cs` 在 G1-0a 後凍結，只保留計畫指定的三線入口與設定載入點。後續線別功能只能在自己的 `AddLaneX`／`MapLaneX` 中註冊。
- 路由表與資料夾命名依 01 §3.1 凍結。未實作頁面依核定規格呈現固定「尚未開放」狀態，不回顯輸入或遠端錯誤本文。
- 所有計畫內部矛盾依 02 §8、§10 記錄與處理。只有使用者確認或正式核准補充文件可改動既定範圍及驗收定義。
