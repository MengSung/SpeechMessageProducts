# G4-4 實作與驗收步驟

1. 以最新線 C Published 匯出對照 `D365DashboardDataAuthority.RequirePublishedShape` 所要求的 `new_gs2operationssnapshot` 所有權、Audit、Concurrency、七個欄位形狀、平台 Lookup 及單欄 Active key。
2. 新增完整繁體中文檔案說明與 XML 文件的 G4-4 LiveGS2 測試，使用正式 adapter，不增加測試替身。
3. 先以線 A 核定安全入口做 G4-4 定向離線篩選，確認測例列舉及組合依賴。
4. 在需要你協助.md 宣告 G4-4 寫入窗口開始；讀取 D365APP01 上已核定的 Host Account／DataBindingId，執行 `Invoke-Gs2ProjectTest.ps1 -Live -Organization goodshepherd20 -WorkPackage G4-4-D365`。
5. 核對 LiveGS2 建立、讀回、RowVersion 精確刪除及零殘留。無論成功或失敗都宣告窗口結束並釋放資源。
6. 更新 G4-4 工作包報告與 lane-A.md。只有 LiveGS2 建立、讀回、精確清理全數通過後，才更新實作進度資料-線A.js 為「已接 D365」並依規定單檔提交快轉整合；失敗或逾時時不得改狀態。
7. 執行適用文件說明與進度頁守門，記錄外審未完成。G4-2 留待原商戶試用付款前置具備後續做，不因 G4-4 通過而宣告第一輪完成。

## 2026-12-15 12:27 Asia/Taipei (UTC+08:00)｜執行結果

G4-4 LiveGS2 於 12:07 在正式 `D365DashboardDataAuthority.ReadLatestAsync` 的 `RetrieveMultiple` 遭 SDK `TimeoutException`，唯讀 readiness 案例亦逾時；沒有發出 Create／Update。原始受限 receipt 把未嘗試清理誤記為成功與零殘留，已在測試程式改為 nullable，且以離線回歸驗證。

Release 離線回歸 1／1 通過，TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g44-receipt-fix-final-20261215\tests_net10.0_20261215122627.trx`。最新 D365APP01 受限設定的 WinRM 讀取逾時，中止後未進行第二次 LiveGS2，因此 G4-4 仍為「實機待補（資料端未接）」，不得更新進度狀態。另有 G1-5／G3-2 複驗原因與舊回執效力已記於各包報告及 lane-A.md。

下一步僅重跑 G4-4 失敗案例（取得可安全注入測試程序的設定後）及 G4-2 `TrialMenuJobLiveTests`（取得 `GS2_G1_3_PAYMENT_PROFILE_ID` 後）。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 16:14 Asia/Taipei (UTC+08:00)｜完成結果

已依線 C 交接設定來源完成安全程序注入。G4-4-D365 Release LiveGS2 2／2，正式 adapter 建立、完整讀回、RowVersion 精確清理及零殘留全數通過。TRX 與受限 receipt 完整路徑及 SHA 已記於 `review.md` 與工作包報告。進度資料改為「實機待補（已接 D365）」；跨包 F8 保留 R2-A-036。G4-2 PaymentProfileId 另屬後續阻擋，不影響本子任務驗收。
