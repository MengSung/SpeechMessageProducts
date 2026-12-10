# 執行計畫

1. 核對遠端與本機 SHA、未提交差異、線 B lane 歷程、協助單與第 3 版要求；完成第 1 項的正式重基與整合。
2. 先完成 G1-7 同交易 F9／邀請用途實作可離線的部分，再完成 G1-6 D365 pastoral reader；追蹤線 C 權限與 CR-B 讀回，不等待手機時段。
3. 依序補 G2-1 writer／VersePicker／F4 readiness，G2-3 Care owner 與 F4 job，G2-4 Greeting owner，G3-1 日曆 writer／F4 job，G3-3 排班 owner／Host job，G4-5 帳務 consumer/ledger 及 G5-4 retention 守門。
4. 每包先寫具名測試，再實作。更新對應報告、協助單與第二輪外部前置清冊；沒有新提交或新讀回時不改 lane 及進度 JS。
5. 每次程式提交前執行目標 Release 測試、`python tools/RepoQuality/check_file_documentation.py`、適用的 Changed encoding 檢查與 `git diff --check`。C# 位元組需 UTF-8 無 BOM、CRLF、尾端 CRLF。
6. 線 C 完成相應 CR-B 發布讀回後，持核定鎖執行具名 LiveGS2，逐項核對建立、讀回、重送/並行與本輪資料精確清理，再分類進度。
7. 最後依 02 §5.2 持鎖重基、完整 Release／文件／編碼／方案守門、整合推送及遠端 SHA 讀回；外部雙模型審查維持未完成。

## 2026-12-10 15:58 Asia/Taipei (UTC+08:00) 續作結果

- 線 B 提交 `2340b31b40cd8b542fd5f7522a1c5f1f38785c13` 已重基至整合基線 `689683b7d00d4e09acaf471bc4f1d52c5b2891c3`，`origin/gs2/lane-b` 以明確舊 SHA lease 推送並讀回相同 SHA。
- 重基後 Release 建置 0 錯誤／0 警告；32 個 TRX 共 16,387 通過、42 略過、0 失敗。文件說明 3,326 檔零失敗、Changed 編碼 30 檔零問題、方案清單指令成功。第一次測試漏設 `EINVOICE_TEST_DB` 的 60 項 setup failures 已用 `EInvoice_LaneB_Test` 修正環境後完整重跑。
- G2-4 Host 限定固定產品及 goodshepherd20，負向組合測試 10／10；G5-4 retention 十列離線矩陣 1／1。C-047 仍未提供 `new_pastoralnode` F8 權限，G1-6 R2-B-006 未解除。
- 正式整合工作樹仍含其他候選未提交檔案。線 B 未修改；需樹乾淨後再做 02 §5.2 快轉整合。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 16:03 Asia/Taipei (UTC+08:00) 執行狀態

第 3 版 §5 第 1 項的線 B 重基、Release 守門、分支推送及遠端讀回已完成。整合樹尚有未提交候選，整合快轉及共享狀態檔更新待工作樹可依 02 §5.2 合併時完成。下一個獨立工作依 §5 順序處理 G2-1 Prayer／Proxy 資料端與 F4 的離線契約及測試；G1-6 牧養 LiveGS2 仍受 R2-B-006 權限讀回缺件限制。外部雙模型審查因供應商額度不足未完成。
