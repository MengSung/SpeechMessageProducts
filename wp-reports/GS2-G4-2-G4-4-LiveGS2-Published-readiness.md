# G4-2／G4-4 Published readiness 與 LiveGS2 邊界

2026-12-14 09:41–09:44 Asia/Taipei (UTC+08:00) 使用安全入口分別核驗正式 adapter：
- G4-2 的 D365TrialLifecycleStore.ClaimAsync 於最新 Published metadata 守門拒絕，沒有進入業務資料列 I/O。LiveGS2 1／1 通過的是缺契約即拒絕，不能計為自有表寫入／讀回／清理。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-a-lock-20261214/refresh/G4-2-D365/tests_net10.0_20261214094107.trx，SHA-256 A5E875806B8E846C51728721397B0E668B7666D2466C9F07AF65EA560CDD6D28。trial claim/job 尚未見必要 Active keys，保留 fail closed。
- G4-4 D365DashboardDataAuthority.ReadLatestAsync 實際讀取並核對當前快照資料端，回傳無快照，未寫入。這不是自有資料列完整閉環。安全入口 LiveGS2 1／1 唯讀通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-a-lock-20261214/refresh/G4-4-D365/tests_net10.0_20261214094414.trx，SHA-256 DA630D03853AF1524E0D62FF1E44AC0307AA00A350C059F61E9CA9CF2976B0AB。該讀回使用測試教會主鍵作探測 scope，沒有使用者核定的平台 Account／DataBinding 組態，故不宣稱正式平台快照範圍驗收。

最新 Published metadata D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/d365/snapshots/goodshepherd20/20261214-013956-3312372-478b584bfb5140608e9dcad79ad3d9df/metadata.json，SHA-256 B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB，顯示 G4-4 快照欄與平台鍵已 Active。要完成正式 adapter 寫入／讀回／精確清理，仍需 Host 核定的平台 Account 與 DataBindingId 測試範圍；不能把 g201 教會主鍵冒充平台帳戶。G4-2 尚缺結構則由線 C 後續 Published 讀回。

## 2026-12-14 16:45 Asia/Taipei (UTC+08:00)｜G4-2 測試專用跨包權威替身
已新增測試專案限定的 `TestOnlyContactFence`，只在離線測試中模擬已列 R2 的 F4／F5／F8／F9 權威範圍，正式 DI 未註冊。四個 Core 業務服務（請款、保留恢復、到期清理、宮格換版）均經同一 fence 完成寫入、讀回及原鍵精確清理，零殘留。建置 Release 0 警告／錯誤；定向測試 1／1 通過，完整 TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\test-only-contact-fence.trx`。D365 寫入鎖仍未建立，未執行 LiveGS2。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 00:39 Asia/Taipei (UTC+08:00)｜G4-4 組合管線離線回歸
使用共用安全入口執行 CompositionTests，84／84 通過，確認測試站組態下 G4-4 服務可解析，正式 DI 不註冊測試權威替身，缺平台 Account／DataBindingId 時仍維持拒絕。完整 TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g44-offline-current\tests_net10.0_20261215003927.trx`。此為離線組合證據，不取代 goodshepherd20 正式平台範圍的自有表 LiveGS2。

## 2026-12-15 02:24 Asia/Taipei (UTC+08:00)｜儀表板端點離線契約複驗
使用共用安全測試入口以 Release、無 D365 連線模式重跑 `DashboardEndpointTests`，15／15 通過，0 失敗、0 略過。TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g44-dashboard-followup-20261215\tests_net10.0_20261215022412.trx`。這不取代核定平台 Account／DataBindingId 與 Published 自有表 LiveGS2 讀回，G4-4 維持「實機待補（資料端未接）」。

外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 16:14 Asia/Taipei (UTC+08:00)｜G4-4 正式平台快照 LiveGS2 閉環

重開機後經 WinRM 唯讀確認 D365APP01 身分及 SQL／CRM 服務狀態。安全入口下 G4-4-D365 兩案 Release 2／2 通過，其中 Published readiness 唯讀案 1／1，正式寫入案使用線 C 核定的平台 Account／DataBindingId，執行正式 D365DashboardDataAuthority 建立一筆
new_gs2operationssnapshot，按原平台 scope 完整讀回，最後以本案例 RowVersion 精確刪除並核對殘留 0。沒有呼叫 F4、F5、LINE 或銀行。

平台設定只由 WinRM 從 D365APP01 已交接的 GoodShepherd2Test release 設定檔讀取至本程序記憶體，先核對主機與既有設定檔雜湊，再暫時注入 LiveGS2 子程序；沒有輸出、記錄或寫入 GUID 值。測試結束已清除兩個程序環境變數並釋放共用鎖。受限回執僅記錄狀態：C:\ProgramData\SpeechMessage\evidence\gs2\G4-4\20261215T081351Z-a88f870498594436adcbb4491af28749\receipt.json，SHA-256 BB7730F0FCBB794BCDE0FFD120FDBD0E60164942EE84071FDB1888C4B01FBB43。完整 TRX：D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g44-live-20261215-post-reboot-configured\tests_net10.0_20261215161356.trx，SHA-256 F5B0C0014B0FCD9920942643569945823152D31105E4256AFE667F177D0B24E7。

依 2026-12-13 15:57「已接 D365」定義，G4-4 改為「實機待補（已接 D365）」。跨包 F8 授權及共同世代／截止時間仍列 R2-A-036，正式 DI 缺權威時維持 fail closed。外部雙模型審查因供應商額度不足未完成。
