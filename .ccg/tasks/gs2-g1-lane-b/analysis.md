# G1-4 首日分析

## 外部分析狀態

2026-12-04 01:42 Asia/Taipei (UTC+08:00) 透過 `Start-CcgDualModelRun.ps1 -Role analyzer` 連續執行兩輪。`summary.json` 明確記載 `requestedBackends=gemini,claude`、`dualModelComplete=false`，兩個 backend 都未輸出可用內容。Gemini 回應 HTTP 503；Claude CLI 回報月度用量限制。這不是成功的雙模型分析，也沒有單模型分析可引用。依自動入口的恢復流程先採本地程式與規格分析，後續外部審查再以同一入口重試。

## 依據檢視

- `SpeechMessageProducts.GoodShepherd.Core` 編譯 `net462;net10.0`，目前沒有對 `SpeechMessage.Scheduling` 的參考。`IJobScheduler` 位於獨立排程專案，故跨線 Core 契約只能表達產品意圖與純值作業識別，不得直接依賴 F4 型別。
- `Line.Messaging.RichMenuBatchRequest`、`RichMenuBatchOperation` 是可變供應商協定模型，分別使用 LINE 的 alias、richMenu ID 與 userId 欄位，不能當成租戶業務模型或跨線 Core 契約。
- F4 `JobKey` 由產品、handler 與穩定 BusinessKey 構成；排程 payload 要有界且不得含秘密或 request 狀態。正式跨程序冪等由排程 SQL／產品資料庫約束，不可由記憶體假服務宣稱。
- Core 現有 `OutboundTaskWriter` 先凍結輸入純值再呼叫借用 store；`MemberRichMenuService` 先完成驗證再交回傳輸 Task，避免在非同步狀態機保留跨請求來源。首日服務應維持相同的單次操作邊界。
- 規劃書 11.2 的角色／狀態代碼為 ①、②、③、④、⑤、⑥、⑦、⑤T、⑦T、M0、S-A、S-M。新教會建立 7 張宮格並加 4 個 alias；換版、暫停與清理須遵守 11.6 的先後順序。每教會上限 12、系統保留 20、每 Channel 20 間教會基線與一間換版暫存合計 272，總容量不得超過 1,000；建立與刪除分別每 Channel 每小時最多 100。
- 規劃書 11.4 的 MenuSync 只使用伺服器 Contact、角色與訂閱狀態判定，快取鍵含 Channel、userId、教會且有界；首日 Core 操作請求不能從快取或用戶端身分取代這項權威判定。

## 首日契約決策

採用與供應商無關的四種明確操作：建立教會宮格、換版、切換指定會友的宮格、清理教會宮格。每種請求都帶伺服器已驗證的 Channel GUID、教會 GUID 與伺服器產生的穩定請求鍵；會友切換另帶正式 Contact GUID 與固定角色代碼。方法回傳由實作層產生的作業 GUID。請求鍵只負責同 Channel／教會操作冪等，不授權租戶，也不能取代資料列 ID。

模型採不可變、呼叫端修改不影響服務輸入的純值。服務不接受 `HttpContext`、LINE userId、token、圖片、SDK、F4 scheduler、Dataverse Entity、可變 SDK DTO 或 caller 提供的 Channel／教會路由。授權由 Web 呼叫端先從 F6 身分及權威設定推導並核對 Channel 和教會；Core 介面中的識別不是授權證明。

記憶體假服務以單一 instance 擁有隔離字典，複合鍵為 Channel、教會與請求鍵，所有讀寫在短臨界區內完成，輸出只含作業 GUID。同一範圍與請求鍵重送回同一 GUID；跨 Channel 或教會各自隔離；同一範圍相同鍵搭配不同操作本文 fail closed。記錄上限 4096，滿載拒絕新操作；預取消零寫入；不建立 timer、queue、Task.Run、連線或 cancellation registration。服務由建立它的測試／DI owner Dispose，Dispose 清空所有記憶體記錄並拒絕後續呼叫。

這個 fake 只驗證 Core 呼叫契約、程序內隔離及重送行為，不驗證跨程序唯一性、F4 排程、LINE 建置刪除、D365 讀回或實機效果。

## 驗證缺口與下一步

首日測試以 `Task.WhenAll` 並行操作同 Channel 的教會 A/B，以及同教會的兩個 Channel，驗證作業識別各自獨立；另外覆蓋相同 Channel／教會／請求鍵重送、同鍵不同內容拒絕、預取消零記錄、容量上限 fail closed，以及 Dispose 後拒絕操作。測試先行，確認失敗原因是缺少 G1-4 契約，再實作最小假服務。
