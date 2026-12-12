# G2-1 Prayer writer 執行計畫

1. 盤點 CR-B-014 暫定欄位、現有交易候選、部署工具新 Lookup Audit 唯讀補正邊界與 D365 lease 生命週期。
2. 對齊既有 CR-B-014 欄位與候選 builder，不另開單張變更單。
3. 先寫合成 SDK 測試，涵蓋已發布 metadata 缺漏零列寫入、OperationId 冪等、同一 Contact 滑動十分鐘查重、Window 初建／CAS 遞增、同交易 fence 與未知結果新 lease 唯讀對帳。
4. 實作 strict metadata capability 與 `IPrayerSubmissionWriter` adapter。writer 依賴明確的 authority fence reader，沒有實作／註冊即維持 Host fail closed。
5. 使用 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行受影響測試，完成文件說明與 C# UTF-8 無 BOM／CRLF 位元檢查。
6. 提交並推送線 B 分支。外部雙模型審查記錄為供應商額度不足未完成。
