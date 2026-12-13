先用清冊回歸測試驗代登 32、代禱 20，重產離線預檢。核對 Lookup 正式身分與已發布狀態，再驗證讀回拒絕條件。

線 C 核心先驗原始快照、來源及逐項結果，合成測試驗正反例。離線命令使用固定清冊、組織、路徑與純值合批器，保存 JSON 與 Markdown，另核實停線既有證據。安全入口定向、整體部署回歸與文件檢查後提交。STOP-002 期間暫停 D365 寫入與共享整合。

續行離線接線。主線負責 SchemaDeploymentEngine、SchemaChangeOrderBatch、SchemaPlanner、讀回與 SDK 測試。CLI 與 CLI 測試分派 batch_cli，使用明確 --phase change-order-batch --plan-sha256 的新批次套用入口，重驗原件後才借單次鎖及 SDK 租約。故障對應與依賴分派 batch_fault，保留每項原單及失敗診斷，確定失敗才略過相依動作。驗收要求未授權組織／重簽漂移／離線計畫拒絕，合成 SDK 測一次發布及故障隔離，單項讀回衝突非零退出並保存其餘結果。STOP-002 期間只執行離線測試。

復工後 F12 首次註冊由主線補空頁與時鐘案例，續處理通用合批來源與儲存定義。共用工作樹只讀，全部程式位於 gs2-lane-c。外部雙模型審查因供應商額度不足未完成。主線統一測試、提交。

- reservation_wire 僅可修改 SpeechMessage.Dynamics.Deployment/Schema/F12ReservationSchema.cs、SpeechMessage.Dynamics.Platform.Plugins/F12 下的 F12ReservationProjection、F12XrmReservationTransaction 或直接的持久化 store、及對應的 F12Reservation 或 F12Xrm 離線測試檔。核對最新 goodshepherd20 快照後將未發布新欄真正的 GUID 改為 String(36) D 格式，版次改 String(19) 左補零，讀回須還原原值。雜湊、業務 token、服務 API 不變。
- publish_diff 查 wp-reports/GS2-C-STOP002解除後合批讀回-20261213.md 與既有本機快照，定位第二三批 PublishXml 前 UiMetadataPublicationGuard.Equal 節點差異。僅可修改 UiMetadataPublicationGuard.cs 及其直接測試。禁止放寬比較，證據不足只回覆。
- 兩位先讀工作樹 AGENTS.md、修改前讀檔全文，繁中註解及 UTF8 無 BOM CRLF。禁止外部模型、連線、重送、實機、提交、測試、再分派、修改任務紀錄或還原他人工作。

2026-12-13 第四批後分工。主線處理五動詞組合根、執行身分與部署路徑及實測，跟進變更單預檢。
- clock_source 僅新增 F12WindowsClock.cs 及 F12WindowsClockTests.cs，實作同開機識別和單調取樣。
- cleanup_source 僅新增 F12CleanupEvidence.cs 及 F12CleanupEvidenceTests.cs，查核當輪原帳戶及相依列清理基線。
- batch_gap 只讀盤點餘單及 Lookup 初建契約。
所有程式變更由主線依安全測試腳本驗證、文件及編碼檢查後提交，禁止分派者實機操作。外部雙模型審查因供應商額度不足未完成。
