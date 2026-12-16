# GS2 M3／M4 彩排報告｜第一輪模擬

記錄時間：2026-12-16 11:23 Asia/Taipei (UTC+08:00)。本報告按 05 §4、03 §6、§8 回填 Codex 可執行的離線模擬與測試環境步驟。90 中 M3、M4 均維持「待判定」，不將離線或 LiveGS2 個別案例寫成階段通過。

## 執行版本與證據界線

- 當時整合遠端 SHA：`4a52e215637a32cd623ee3bc090a16a80a7d1a22`。測試站未部署／讀回此 SHA，故使用本機完整 Host。
- 本線實際測試基底：`520f20402e8c23a81a2457548c52ab54d8bc940f`。此 SHA 與當時整合 SHA 不同，不能視為整合版同 SHA 驗收。程式提交後通知線 C 依 02 §5.2 整合並對同一整合 SHA 重跑 M6。
- 線 C 在 `facfc4dde29e0f351f09a905fd48398182c8e828` 的同 SHA M2–M5 離線複驗為 196／196，0 失敗、0 略過，其中 M3 59／59、M4 3／3。索引 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\summary.json`；完整報告 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-M2-M5同SHA離線彩排複驗-20261215.md`。這是 facfc4 SHA 的離線旁證，不取代本線 Host LiveGS2 回執。
- 本線 LiveGS2 只連 goodshepherd20，未呼叫手機、LINE/F4/F5 真實派送、銀行或正式組織。M3 使用 g280，M4 使用 g290，兩個教會均由 Deployment test-tenant 建立並以同一工具清理。

## M3 逐步結果

| 腳本步驟 | 第一輪狀態與實際結果 | 測試教會及清理讀回 | TRX／回執 | 第二輪前置 |
|---|---|---|---|---|
| 1 主日簽到 | LiveGS2 已做。完整 Host 正式出席 adapter 建立 10 筆，重送 2 次回原案；正式查詢、本輪 Contact 與固定週鍵各讀回 10 筆。10 列及 10 Contact 依原鍵／RowVersion 清理，零殘留，Webhook queue、Dataverse leases、scheduler jobs、push batches 首末皆 0。 | g280；逐列清理通過。Deployment test-tenant cleanup exit 0，manifest 移除。 | TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-live-520f2040\m3-step-1-eventid-fix\tests_net10.0_20261216102623.trx`（2／2）；讀回 `C:\ProgramData\SpeechMessage\evidence\gs2\M3\attendance-live-79251f06e8304ec8ba12cd4c947b9395\readback.json`；租戶清理 `C:\ProgramData\SpeechMessage\evidence\gs2\M3\tenant-cleanup-20261216\g280-test-tenant-cleanup.json`。 | 手機 R2-B-021；F6／F8 與授權 R2-B-020。 |
| 2 代填／補登 | 指定手機操作移第二輪，沒有宣稱已完成實際代填。離線 M3 回歸 43／43，另有 facfc4 同 SHA M3 59／59。 | g280 已清理，窗口已關。 | owner 離線 TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m3-offline-validation\tests_net10.0_20261216092257.trx`；facfc4 索引見上節。 | 手機 R2-B-021。 |
| 3 小組週報 | 離線已做。M3AttendanceWeeklyRehearsalTests 1／1，M3 owner 離線回歸 43／43。 | g280 已清理，無業務列保留。 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\15-M3AttendanceWeeklyRehearsalTests\tests_net10.0_20261215235954.trx`；owner TRX 同上。 | 正式歷史／原 List、F4／F8 交易及 F5 收件人依 R2-C-024、R2-B-023。 |
| 4–5 關懷開單與出席結案 | 離線已做。M3CareGreetingRehearsalTests 1／1，M3 owner 離線回歸 43／43。 | g280 已清理。 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\06-M3CareGreetingRehearsalTests\tests_net10.0_20261215235850.trx`。 | 真實 F4／F5 任務與收件人依 R2-B-025。 |
| 6 生日祝福 | 離線已做。M3CareGreetingRehearsalTests 1／1，M3 owner 離線回歸 43／43。 | g280 已清理。 | 同 M3CareGreeting 回執，完整路徑見步驟 4–5。 | 本人同意、額度與 F4／F5 派送依 R2-B-026。 |
| 7 課程 | 離線已做。M3CourseRehearsalTests 1／1，M3 owner 離線回歸 43／43。 | g280 已清理。 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\14-M3CourseRehearsalTests\tests_net10.0_20261215235947.trx`。 | 手機／測試沙箱依 R2-A-019。 |
| 8 奉獻 | 離線已做，採 facfc4 同 SHA 的 M3 59／59 整包結果作為離線回執；未呼叫銀行或推播真人。 | g280 已清理。 | 索引 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\summary.json`。 | 手機／沙箱依 R2-A-019，原 EventId 投遞依 R2-B-034。 |

M3 本地全 Host 的 M3 指定離線集合為 43／43，0 失敗、0 略過，TRX 完整路徑見上表。M3 第一輪模擬可執行步驟已記錄，手機、外部權威及使用者判定仍在第二輪。

## M4 逐步結果

| 腳本步驟 | 第一輪狀態與實際結果 | 測試教會及清理讀回 | TRX／回執 | 第二輪前置 |
|---|---|---|---|---|
| 1 月行事曆 | 離線已做。Calendar net10.0、net48 各 5／5。 | 未建立測試教會。g290 後續由 CLI 清理並讀回 manifest 不存在。 | `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-calendar\tests_net10.0_20261216110632.trx`；`D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-calendar\tests_net48_20261216110634.trx`。 | 手機入口依 R2-A-024。 |
| 2 場地競爭 | 離線已做。Venue net10.0、net48 各 18／18；未宣稱 D365 場地列 LiveGS2。 | g290 已清理，沒有場地資料留存。 | `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-venue\tests_net10.0_20261216110652.trx`；`D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-venue\tests_net48_20261216110655.trx`。 | 場地跨包／手機依 R2-A-024。 |
| 3 發布班表 | LiveGS2 已做（本包草稿資料列閉環）。g290 LiveGS2 建立並讀回本包排班草稿、名額及候選資料；沒有呼叫 F4 發布或發邀請，實際發布列第二輪。 | g290；本輪 12 列精確刪除並讀回 0，租戶 manifest 清理完成。 | Live TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-live-520f2040\m4-roster-live-retry\tests_net10.0_20261216110337.trx`；讀回 `C:\ProgramData\SpeechMessage\evidence\gs2\M4\service-roster-live-B34M468a5910b37ba\readback.json`。 | 手機發布與 F4/F5 原邀請依 R2-A-024、R2-B-031。 |
| 4 婉拒 | LiveGS2 已做。正式排班 adapter 依原名額狀態做婉拒轉移並讀回下一順位。 | g290；12 列清理後零殘留，四項 Host 資源指標首末 0。 | 同步驟 3 Live TRX；清理 `C:\ProgramData\SpeechMessage\evidence\gs2\M4\service-roster-live-B34M468a5910b37ba\cleanup-readback.json`；資源 `C:\ProgramData\SpeechMessage\evidence\gs2\M4\service-roster-live-B34M468a5910b37ba\resource-baseline.json`。 | 真實通知不在本步回執，依 R2-B-031。 |
| 5 催覆與缺口 | 離線已做。M4ServiceRosterRehearsalTests 1／1；LiveGS2 對原候選逾時轉移並讀回下一順位。LiveGS2 未執行 F4/F5 派送。 | g290 已清理，零殘留。 | 同 M4 roster offline TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-service-roster-rehearsal\tests_net10.0_20261216110721.trx`；Live 路徑見步驟 3。 | 實際催覆與派送依 R2-B-031。 |
| 6 互斥 | 離線已做：roster 案例覆蓋互斥與受眾；LiveGS2 以同一候選兩個並行接受者驗證僅一方成功，最終讀回第三順位。 | g290；12 列清理後零殘留。 | Live TRX、readback、cleanup 與資源基線完整路徑見步驟 3–4。 | 手機／權威邀請依 R2-A-024、R2-B-031。 |
| 7 跨週末特休 | 離線已做。Leave projection net10.0、net48 各 1／1；這是投影驗證，不是 F4/F9 同案時間軸。 | g290 已清理，未留下假別／差勤列。 | `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-leave-projection\tests_net10.0_20261216110443.trx`；`D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-offline-520f2040\m4-leave-projection\tests_net48_20261216110445.trx`。 | 同案權威及手機依 R2-C-030、R2-A-024。 |
| 8 颱風停班 | 移第二輪＋R2-A-024；本輪未操作手機或父 Action。 | g290 已清理，窗口已關。 | 本輪沒有此步的實機回執。 | 第二輪依 R2-A-024。 |
| 9 主日前提醒 | 離線已做。M4ServiceRosterRehearsalTests 1／1 驗原提醒與摘要範圍；LiveGS2 僅驗本包排班列，不發送通知。 | g290 已清理，零殘留。 | 離線 TRX 完整路徑見步驟 5；Live 路徑見步驟 3。 | F4/F5 派送依 R2-B-031。 |
| 10 簽核逾時 | 移第二輪＋R2-C-030；未呼叫 F4／F9，也未修改原案。 | g290 已清理，窗口已關。 | 既有 M4 逾時向量與缺口見 `C:\ProgramData\SpeechMessage\lanes\gs2\第二輪待補-線C.md` 的 R2-C-030。 | 同一原請假案的 F4/F9 24／48／72 小時權威時間軸依 R2-C-030。 |

M4 LiveGS2 最終回合於 2026-12-16 11:03:37 Asia/Taipei (UTC+08:00) 1／1 通過。第一次執行於 10:59:45 因測試 helper 錯驗固定 g201，在任何本包寫入前 fail closed；沒有建立 M4 業務列。修正 helper 改驗當輪 g290 測試租戶後重跑成功。首次失敗 TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-live-520f2040\m4-roster-live\tests_net10.0_20261216105945.trx`，成功 TRX 見步驟 3。

g290 於 2026-12-16 11:11 以 Deployment test-tenant cleanup 清理，exit 0，僅核定教會範圍移除，manifest 不存在。回執 `C:\ProgramData\SpeechMessage\evidence\gs2\M4\tenant-cleanup-20261216\g290-test-tenant-cleanup.json`。M4 寫入窗口已關閉。

## 結論與限制

M3、M4 的第一輪模擬步驟、現有離線測試、可執行的自有表 LiveGS2 與資源清理已依上表留證。這不構成 M3／M4 階段通過，也不構成最新整合 SHA 的驗收。90 保持「待判定」，註記「第一輪模擬完成；手機步驟與使用者判定在第二輪」。M4 F4/F9 同案時間軸 R2-C-030、手機流程 R2-B-021／R2-A-024、週報／關懷／祝福／奉獻跨包權威依表中 R2 項目續辦。外部雙模型審查因供應商額度不足未完成。

## 2026-12-16 11:42 Asia/Taipei (UTC+08:00)｜提交前定向離線複驗

依線 B 安全測試入口再次執行 Web.Tests Release 離線篩選，M3 3／3、M4 1／1，均 0 失敗、0 略過。M3 TRX 完整路徑 `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-final-520f2040\m3-offline\tests_net10.0_20261216114136.trx`；M4 TRX `D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-final-520f2040\m4-offline\tests_net10.0_20261216114202.trx`。這是提交前的本機合成依賴定向測試，不取代 M3／M4 前述 LiveGS2 回執或線 C facfc4 同 SHA 196／196。
