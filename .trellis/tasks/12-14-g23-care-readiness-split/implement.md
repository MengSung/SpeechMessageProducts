# G2-3 實作與驗證計畫

1. 逐檔檢閱現有未提交差異，確認 schema readiness 與交易路徑的邊界。
2. 以合成 SDK 測試驗證核心 readiness 不依賴 outbox Active key，且不觸碰業務列；驗證建立與 F4 派送仍拒絕缺件。
3. 經 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行 Care 定向 Release 測試。
4. 執行檔案說明、UTF-8/CRLF、`git diff --check` 檢查。
5. 更新 G2-3 報告、90、進度資料及 lane-B 歷程，將本包資料列 LiveGS2 與正式 F4 owner 明列待辦。
6. 記錄外部雙模型審查額度阻擋，提交 `G2-3 fix:`，推送並讀回 SHA。
7. 線 C CR-B-015 Published 讀回完成後，以安全入口唯讀重驗 3／3；尚待 F4 原事件／claim／ack owner，未做自有業務列寫入。

8. G2-3 readiness 分層與 Published 唯讀型別驗收 3／3 完成；實機自有資料列閉環及 F4 權威仍是第一輪未完成項。外部雙模型審查因供應商額度不足未完成。
9. G3-1 CR-B-007 契約對齊後安全入口 Release 48／48、goodshepherd20 Published 唯讀 2／2 通過；接續核對已提交的 Host／F4 接線缺口，再按序推進第一輪。
