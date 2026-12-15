# F12 父 Action 註冊 CLI 證據來源盤點

## 查核時間

2026-12-15 15:12 Asia/Taipei (UTC+08:00)

## 已存在的程式能力

- `SpeechMessage.Dynamics.Platform.Plugins/F12/F12DataverseRuntimeAuthority.cs` 提供每次同步執行的正式執行權威，從當次 `IOrganizationService` 及 `IPluginExecutionContext` 查 WhoAmI、根交易、caller、Custom API 綁定、執行者 Global Read 權限、已發布結構與時鐘錨點。外掛組合根建立此物件，不保留跨要求狀態。
- `SpeechMessage.Dynamics.Deployment/Schema/F12ParentWireV2Deployment.cs` 可重播固定 V2 傳輸證據；`F12ParentDeploymentPreflight.cs` 以 typed records 核對目標身分、7 類占用範圍、已發布欄位／選項、外掛、執行權限、時計與交易證據，再產生五個父 API 及精確子參數圖。
- `F12ParentRegistration.Apply` 與 `RegisterForQualification` 已具 SDK 建立、逐列讀回、不確定結果不重送、失敗補償及獨立清理讀回核心。首次資格流程使用 `FirstRegistration`、獨立清理 connector 與驗收 callback，callback 無法完成時會回收本輪建立的正式識別。
- `F12ParentRollbackCapture`、`F12ParentRollbackReadback` 保有回滾前後快照與五個動詞同交易證據的比對核心。
- 外掛組件已有既有金鑰簽署及 Strong Name 驗證。報告及 SHA 見 `wp-reports/GS2-C-G42-profile與整合F12進度-20261215.md`。

## 尚未接入的部署端能力

- `DeploymentCli` 目前只有 F12 主體盤點、最小角色授權與失敗角色回收路由。`F12ParentRegistration` 未被 Deployment 專案呼叫，沒有正式父 Action 的 register／apply／verify／rollback 命令。
- `F12ParentRegistration` 的公開內部入口需要可信的 `ApprovedRuntime`、`FirstRegistration` 或 `Observation`、線上取得的 `IOrganizationService`、固定核准目錄及獨立 cleanup connector。現有 pure validator 只驗證資料一致性，不能認證自行提供的 JSON 是由 D365 權威讀回產生。
- 首註冊仍需要同輪 goodshepherd20 的已發布 metadata 與零占用讀回、實際執行者／操作者／拒絕者的有效權限證據、獨立時鐘、五個動詞的父子同交易／故障回滾證據、每次建立的正式識別及獨立零殘留讀回。離線 TRX 或本機 JSON 不能代替其中的伺服器證據。
- 2026-12-15 重開機後，WinRM 已可讀取 D365APP01，但 CRM Async、Monitoring、Sandbox 仍停止且 Organization.svc WSDL 逾時。G4-2 profile 設定寫入命令及整合快轉命令均遭執行政策拒絕，未執行任何遠端寫入或推送。

## 安全實作界線

在可信證據讀取器及受控 CLI 完成前，不註冊、啟用或重送父 Action 建立操作。CLI 不接受呼叫者填入的 caller、Role／Privilege、clock success、transaction witness、approval 或 cleanup baseline 作為權威。所有真實讀回只能由固定 goodshepherd20 connector 在本次命令中取得，寫入只在協作目錄的明確窗口進行；拒絕、逾時或回覆不確定時保留原件並以獨立讀回對帳，禁止盲目重試。

## 下一步

1. 先將 `ApprovedRuntime`、`FirstRegistration`、五動詞驗收、`Registration` 與回滾讀回所需的欄位逐項連到明確 D365／Windows 權威來源。來源尚未存在的欄位保留拒絕，不由測試或檔案自填。
2. 以合成 connector 先測證據讀取器的缺件、重複、分頁、錯組織、錯執行者及逾時；再接只讀 preflight，確認零寫入。
3. 只有服務恢復且完整當輪證據可由權威讀取器取得，才新增受控首次註冊命令，先測故障注入與完整回滾；六項實機證據未全通過前保持父 Action 未註冊、未啟用。

外部雙模型分析與審查因供應商額度不足未完成，本盤點僅作本機程式與測試查核。
