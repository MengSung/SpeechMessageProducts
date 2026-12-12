先用清冊回歸測試驗代登 32、代禱 20，重產離線預檢。核對 Lookup 正式身分與已發布狀態，再驗證讀回拒絕條件。

線 C 核心先驗原始快照、來源及逐項結果，合成測試驗正反例。離線命令使用固定清冊、組織、路徑與純值合批器，保存 JSON 與 Markdown，另核實停線既有證據。安全入口定向、整體部署回歸與文件檢查後提交。STOP-002 期間暫停 D365 寫入與共享整合。

續行離線接線。主線負責 SchemaDeploymentEngine、SchemaChangeOrderBatch、SchemaPlanner、讀回與 SDK 測試。CLI 與 CLI 測試分派 batch_cli，使用明確 --phase change-order-batch --plan-sha256 的新批次套用入口，重驗原件後才借單次鎖及 SDK 租約。故障對應與依賴分派 batch_fault，保留每項原單及失敗診斷，確定失敗才略過相依動作。驗收要求未授權組織／重簽漂移／離線計畫拒絕，合成 SDK 測一次發布及故障隔離，單項讀回衝突非零退出並保存其餘結果。STOP-002 期間只執行離線測試。
