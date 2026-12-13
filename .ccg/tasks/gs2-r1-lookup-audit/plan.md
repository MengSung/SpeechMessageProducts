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

2026-12-13 10:17 Asia/Taipei (UTC+08:00) 執行結果：
- STOP-002 已解除，兩筆 new_linechannel 保持原樣，剩餘來源 R2-C-032。第五批 5 張來源單的 188 個新表／非查閱欄／就緒鍵操作已 Published。首次 apply 回讀 6 項 PendingIndex、missing=0，沒有 SDK fault，不重送；後續唯讀 verify 188/188 Published、pending=0，LiveGS2 1/1。
- 38 個 Lookup 欄位不在 12/12 核准固定補開白名單，未納入，不做 UpdateAttribute。相關鍵不建。每張變更單僅更新部分已讀回內容，保留原單未完成狀態。
- 線上計畫 188 操作，CR-A-010 32、CR-A-015 99、CR-A-017 30、CR-B-011 16、CR-B-015 11；無 Update/Delete。三把新 Active key 屬 A-010 兩把及 B-011 一把。欄位逐項核對型別、長度、RequiredLevel、Audit、secured；12 新表 Owner/Audit/Concurrency 符合各原單，包括 A-017 OrganizationOwned operationssnapshot。
- 結構讀回報告 wp-reports/GS2-C-20261213-合批第五批Published讀回.md。完整逐項證據 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/batch-resume-20261213/CR-A-010-015-017-B-011-015.json。兩個非受控方案及 Published metadata 封存於 C:/ProgramData/SpeechMessage/evidence/gs2/solutions/2026-12-13/20261213-015455-6729299-4887315d7a5749568fe5306a85fd13f9。
- Code commits 7b53cb9d5、f381bbd9e 已推送。選填 Lookup RequiredLevel 正確比對定向 22/22。F12WindowsClock 合成測試 F12 類別 net48 269/269。文件 3,388/0。全方案守門僅待整合前執行。外部雙模型審查因供應商額度不足未完成。
- 下一步優先續 F12 父 Action V2 權限／清理同交易證據，並依變更單佇列處理 CR-B-012。不得將部分 Published 變更單標成已完成。
