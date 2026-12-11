# 實作步驟

1. 讀取部署、結構與例外處理規格及現有 schema CLI／engine 流程。
2. 先寫共用既有實體只新增 scope 與安全 fault receipt 的失敗測試，確認測試以預期原因失敗。
3. 實作共用 scope、request 類型記錄、fault detail 安全投影與儲存型別限制，移除 CR-A-014 專用 CLI 分支。
4. 執行部署工具相關定向測試、建置、文件與 CRLF/UTF-8 守門。
5. 重用最新 goodshepherd20 只讀 Published export 與 SDK verify 結果，更新 CR-A-014 協作紀錄；若再做 apply，須以新的當次 snapshot 產生 plan，且逐項確認只新增範圍。
6. 寫入需要你協助.md 的 A/B 通知；全方案守門保留至整合前執行一次。

外部模型分析與審查依使用者既有指示暫停，review.md 記為供應商額度不足未完成。
