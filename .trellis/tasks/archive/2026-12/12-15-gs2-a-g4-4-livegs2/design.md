# G4-4 LiveGS2 設計

## 資料流

測試先讀取安全入口提供的固定組織連線組態，再由短生命週期 PowerShell Remoting 工作階段從 D365APP01 的受限 Host 設定取得平台 Account 與 DataBindingId。兩個 GUID 僅作本程序環境輸入，不寫入 TRX、一般日誌或協作進度。測試仍以正式 `D365DashboardDataAuthority` 執行 Published shape gate、唯一鍵讀取、Create 與提交後讀回。

## 隔離與清理

測例固定組織識別、固定平台 Account／DataBindingId、使用唯一世代與操作時間窗。開始時若存在任何平台 Account 快照，即 fail closed，避免更新或刪除既有列。建立後在 finally 區段重新按唯一鍵讀取，只有唯一列的 DataBindingId、generation、時間、數值全部與本案例候選相同且 RowVersion 可用時才送出條件式 Delete；結束再查零列。SDK service 僅於同步租約內使用，manager/provider/configuration 依擁有者順序 Dispose。

## 失敗行為

metadata gate、組織核對、前置空值核對或設定值驗證失敗時不寫入。Create 結果未知時不換識別重送；finally 只依完全相符的本案例內容判定是否可清理。若發現不同內容、重複列或 RowVersion 衝突，保留資料並回報，不作猜測性刪除。

## 外部審查

外部雙模型審查依使用者指示暫停，記錄為未完成；本任務採本地程式碼、Published 匯出、定向測試及資料生命週期檢查。