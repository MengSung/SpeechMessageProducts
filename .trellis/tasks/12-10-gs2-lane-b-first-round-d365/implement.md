# 執行計畫

1. 核對遠端與本機 SHA、未提交差異、線 B lane 歷程、協助單與第 3 版要求；完成第 1 項的正式重基與整合。
2. 先完成 G1-7 同交易 F9／邀請用途實作可離線的部分，再完成 G1-6 D365 pastoral reader；追蹤線 C 權限與 CR-B 讀回，不等待手機時段。
3. 依序補 G2-1 writer／VersePicker／F4 readiness，G2-3 Care owner 與 F4 job，G2-4 Greeting owner，G3-1 日曆 writer／F4 job，G3-3 排班 owner／Host job，G4-5 帳務 consumer/ledger 及 G5-4 retention 守門。
4. 每包先寫具名測試，再實作。更新對應報告、協助單與第二輪外部前置清冊；沒有新提交或新讀回時不改 lane 及進度 JS。
5. 每次程式提交前執行目標 Release 測試、`python tools/RepoQuality/check_file_documentation.py`、適用的 Changed encoding 檢查與 `git diff --check`。C# 位元組需 UTF-8 無 BOM、CRLF、尾端 CRLF。
6. 線 C 完成相應 CR-B 發布讀回後，持核定鎖執行具名 LiveGS2，逐項核對建立、讀回、重送/並行與本輪資料精確清理，再分類進度。
7. 最後依 02 §5.2 持鎖重基、完整 Release／文件／編碼／方案守門、整合推送及遠端 SHA 讀回；外部雙模型審查維持未完成。
