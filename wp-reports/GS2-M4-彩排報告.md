# GS2 M4 彩排報告｜第一輪模擬先行取證

2026-12-06 19:09 Asia/Taipei (UTC+08:00)｜本頁保存場地及差勤已取證的離線回歸。階段包與正式模擬依 05 §4 辦理。

| 腳本 | 先行回執 | 待執行 |
|---|---|---|
| 1 月行事曆 | G3 phase 11 已產生行事曆、提醒、停事及場地結構的只新增計畫。 | 以已整合版本由正式產品服務建合成主題、班表和課程，同一月核對角色、跨教會與提醒合併。 |
| 2 場地競爭 | 線 A 的 G3-2 定向 Core 17／17、Web 29／29。CR-A-011 已交接原租戶、兩把鍵、原 F9 與系列時格。 | 真 D365 競爭只留一筆，核對有界時段建議、原單及乙教會零異動。 |
| 3–4 班表發佈／婉拒、8 颱風停班 | 手機列第二輪。 | 回合待正式班表 F4／F5 與停班明細讀回。 |
| 5–6 催覆、缺口及同時段互斥 | 依 M4 腳本固定假時鐘及同人兩組別的驗收條件。 | 執行第 3、6 天同輪去重，確認穩定後補、組內阻擋、跨組提示和排空。 |
| 7 跨週末特休、9 主日前提醒、10 簽核逾時 | 線 A G3-4 定向 Core 29／29、Web 22／22。G3 種子保留待 021 正式假別，候選不代造來源。 | 真 021、週末與停班不扣、代理與主管、實際提醒收件、簽核逾時無自動核准，及全輪清理。 |

場地 Core 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G3-2/gate-46428e1d9/core-net10.0.log，SHA-256 D9E1E40CC29FBEFDB3738CCF90DC7F7A3437B52DD87E639724658B4C33D82832。差勤 Core 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/gate-bc44133a1/final-core-net10.0.log，SHA-256 5424A421FAD807AA8A7FAA540F189A7AEECD78B258FBD2B11F46370A1B710344。

## 實機待補

G3 phase 11 尚未發布。M4 正式回合與資源首末次比較尚待。

## 暫定

CR-A-011 先以同教會原申請、原 F9 版次及場次取得合成交易回執。外部雙模型審查因供應商額度不足未完成。

## M4 單回合增補模擬

2026-12-06 21:43 Asia/Taipei (UTC+08:00)｜在 G3-3 52e3fce67 的產品程式下再執行 M4_OneRoster_OriginalCandidateRemindersGapConflictAndScopedSummaries。單案涵蓋固定原順位、同組紅燈零異動、跨組黃燈允許、第二順位原邀請、D-3/D-6 原事件提醒重播、第三順位逾期後 Gap、儀表板跨教會拒絕及 D-3/D-1 受眾摘要，五筆合成通知重播仍沿同鍵。Web 1／1，TRX SHA-256 8D38AA7C7F2390D4B77DB7236B3669849BC04284789D31A0268188A208A2A830；log SHA-256 3942F4B312FCFB41AC76A7AE0CC5475BF9F0D6C2113972BE6FFA0518ECF206A0。此為單項本機產品回合，不足以把完整 M4 階段標為完成；G3-0／G3-2／G3-3／G3-4 正式合併及班表、假別讀回仍待。

## 步驟 10 同一原簽核案的逾時向量

2026-12-07 11:07 Asia/Taipei (UTC+08:00)｜已核對線 A 交接 GS2-A-R1-M4-APPROVAL-TIMEOUT-006 的原件 SHA-256 D88A105F76C0C45D5A5C5761C160E7C690ACAEF0EE7C3C3DB40DFC4A56F21407。線 C 接入 M4 步驟 10 作為具名驗收輸入，依原 F9 建立／發布 UTC 推進 24、48、72 小時，逐次核對提前、雙 worker 重送、回覆遺失、結案／換版、撤權、甲乙隔離和排空。三個門檻均須保持待決且額度帳無扣除。場地提醒與請假核心的離線結果已留在原回執。當前 LeaveRequestService 保存原案意圖，但本次尚無同案經 F4 權威排程及 F9 執行的時間軸，列步驟 10 待驗。

原件 C:/ProgramData/SpeechMessage/evidence/gs2/M4/lane-a-step10-20261207/approval-timeout-vectors.md。

2026-12-07 11:57 Asia/Taipei (UTC+08:00)｜線 C 在 ad3804398 重跑場地、排班候選及請假核心，net48 與 net10.0 各 35／35，含線 B 合併的同一原已核准請假封鎖與跨教會擋除。線 A 交付的 24／48／72 小時向量已加入步驟 10，尚缺 F4／F9 橫跨三門檻的同案時間軸。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/focused-scenarios.json，SHA-256 54082007C2DDCD2070F1CBD729EAA14746205DE45C992AAD32E77AF0386D87D1。


## 步驟 1 同月原事件與提醒

2026-12-07 12:28 Asia/Taipei (UTC+08:00)｜線 C 在本機重基候選 `98cebfc2bbbcf1021c4c6517550fd4e4ea9851d4` 重跑線 B 已合併的 `Calendar_MonthSourcesKeepAudienceAndSameSlotReminders`。net48、net10.0 各 1／1，零失敗、零略過。同一台北月份核對人工活動、服事與課程三類原事件。符合權限的同工可見三類，會友只見教會活動，乙教會為零；服事與課程的提醒保留同一原事件主鍵與時點。正式 phase 11 已發布欄鍵、同輪資源回讀及步驟 10 的原 F4／F9 時間軸仍待補。[net48 TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-ca07-exact-20261207-121920/m4-month-net48.trx>) · [net10.0 TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-ca07-exact-20261207-121920/m4-month-net10.0.trx>)

2026-12-07 17:10 Asia/Taipei (UTC+08:00)｜以 f19f12f5adcfe290c415f80bdbd06059d54928fb 的正式產品程式移植線 A 隔離候選 7592c22f1 的三個合成測試檔。Core 的 net48、net10.0 各 3／3，涵蓋月曆提醒、場地並行、原請假同教會封鎖及按原列撤除。Web 1／1，以同一原排班驗第 3、6 日催覆、紅黃互斥、遞補缺口及 D-3、D-1 受眾。G3-1 至 G3-4 的程式均在整合歷史。第 10 步仍須驗同一原請假 F4／F9 的 24、48、72 小時流程，phase 11 發布及各包結案待正式欄鍵讀回。 [Core 原始回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/m4-core>) · [Web 原始回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/m4-web>)

## Phase 12 排程相容性

2026-12-08 00:59 Asia/Taipei (UTC+08:00)｜整合 F4 仍只接受七個已發布生命週期值，phase 12 已有九個。影響租戶級工作，組織級每日對帳走 null 租戶分支。已通知 A、B，循 GS2-C-R1-F4-PHASE12-LIFECYCLE-001 修正共用編排，尚未執行租戶實機。 [比對原件](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/f4-published-lifecycle-compatibility.json>)。

2026-12-08 03:45 Asia/Taipei (UTC+08:00)｜整合程式 3ff22693e、報告提交 9c133d048。Web 12／12，Core net48、net10.0 各 50／50。據同版產品程式驗行事曆、原表單授權、場地並行、提醒、排班與同教會請假。步驟 10 缺同一原請假 F4／F9 的 24／48／72 時間軸。場地 24／48 的具名回歸只供其原步驟。 [同版具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/m6-m2-m5-same-version-20261208-034442/readback.json>)（SHA-256 2B20E165311D472BE6C895EF253E295606963EA5DD178483CBA6B06F906F821D）。

2026-12-08 08:52 Asia/Taipei (UTC+08:00)｜線 C 在 `gs2/lane-c` HEAD `3ec9cc39b396bc9f77c83ad352ea48c30c684e78` 重跑可用的 M4 離線向量。`M4_ApprovedLeaveProjectionBlocksOnlyItsChurchUntilOriginalDayIsRemoved` Core net10.0 1／1、Core net48 1／1；`M4_OneRoster_OriginalCandidateRemindersGapConflictAndScopedSummaries` Web net10.0 1／1。結果涵蓋 F9 核准後同一請假來源的日期投影、同教會阻擋、跨教會隔離、舊版本拒絕，以及同班表催覆與摘要。

這些離線測試未建立同一請假案橫跨 F4 權威排程與 F9 24／48／72 小時逾時簽核的完整端到端時間軸，故不宣稱完整 M4 通過。TRX 分別保存於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208-0851/`，Core net10.0 SHA-256 `65A02F003E79AA1D529E310704D3F1229FDC39AB0A20C52C4A3853AAB7F9DE10`，Core net48 `D8457291D0A7501BB2946BAF2F6DD9E5B4BA69D939309252978AF2CC139E7A6D`，Web net10.0 `4B27E1D6A118DF4BD6F62B3160F2DEFFA91E7DF150356723FE2D8913EBA72941`。同案 F4／F9 時間軸列入 `R2-C-030`。

2026-12-08 10:35 Asia/Taipei (UTC+08:00)｜線 C 在目前整合候選重跑 M4 離線彩排入口，Core 1／1、Web 1／1，零失敗及略過。TRX SHA-256 分別為 439A8326776E8CC37541D99B4E50FF6508F2B4AB47C3C39C4003190ECBA35976、86981FC4F89AFAC6F24ECB6023786DC96ED3B0267E5A1FC74CCE7644BE58834B，回執目錄 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-103345。同一原請假案經 F4／F9 的權威 24／48／72 小時時間軸仍列 R2-C-030。

2026-12-08 18:18 Asia/Taipei (UTC+08:00)｜離線 M4 分段向量重跑，Core 請假投影 net48／net10.0 各 1／1，Web 同班表與受眾回放 net10.0 1／1。TRX 分別為 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-m4-20261208-1816/core-net48/M4-LeaveProjection-net48.trx`（SHA-256 `264D3D37645C1C1FCAA3AEAF86A27FF689A2387AAE5686D48190D8FF1C4229E6`）、`core-net10.0/M4-LeaveProjection-net10.0.trx`（`E57FF9440C1BFF92575EED6750286344EB8320B897192941E5DE356EBFA2209A`）與 `web-net10.0/M4-ServiceRoster-net10.0.trx`（`AC3A901932C8751A0E6536AAC43D3A118BA1C15625BB23412238BDAD8D1F0A02`）。

本次檢查 `LeaveApprovalHandler` 尚未接入共用 F9 typed dispatcher，程式明示教會差勤缺正式 F9 adapter；目前可重跑的權威假實作只完成請假投影，F9 逾時向量也未經同一 F4 排程來源，因此仍無法證明同一原案的 24／48／72 小時完整時間軸。未新增假整合，R2-C-030 保持待補，第一輪模擬可用部分仍已回執。

2026-12-09 01:54 Asia/Taipei (UTC+08:00)｜依 02 §4 篩選守門 3／3 通過後，重跑 M4-Core-Leave 1／1 與 M4-Web-ServiceRoster 1／1，零失敗、零略過。M2–M5 同輪 62 項摘要 SHA-256 `6B80F49665F1423CC15CD302BF3067AA01C83CCAA8FF2666CD955C4433D2F567`，位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261209/20261209-015426/summary.md`。這些案例仍是分段離線向量；同一原請假案連接 F4 權威排程與 F9 24／48／72 小時處理的時間軸無可支援入口，保持 R2-C-030，未以替身冒充端到端完成。

2026-12-09 09:44 Asia/Taipei (UTC+08:00)｜在同一 `gs2/lane-c` 程式版本，篩選守門 3／3 通過後重跑 M4 離線案例：Core `M4LeaveServiceProjectionTests` net10.0 1／1、net48 1／1，Web `M4ServiceRosterRehearsalTests` 1／1，零失敗、零略過。TRX SHA-256 分別為 Core net10.0 `C74E1A78C0DB2725B190C4F4EB7AA54418D8D00CF241409421B5537EDFF8E33A`、Core net48 `9D05FAA3AD567573BF288F8C8CDB511768DC81D7CBE0D4567E5FD743E08B991E`、Web `3A3D9C3340D4ED22C6A35A337B73B5FB7344B49ABC3360821F72088469C675BA`，檔案位於各測試專案的 `TestResults/lane-c-m4-*-20261209.trx`。回歸保護請假日期投影、教會隔離、版本拒絕及同班表排班；`LeaveApprovalHandler` 仍未接入共用 F9 typed dispatcher，沒有 F4→F9 同原案 Host 路徑，故 24／48／72 小時提醒、知會、上移時間軸仍未證明，R2-C-030 保持待補，M4 不標完整通過。

## 2026-12-12 共同啟動器離線案例複跑

2026-12-12 13:14 Asia/Taipei (UTC+08:00)｜線 C 使用共同啟動器逐一重跑 M2–M5 對應離線案例，不呼叫彩排腳本內的直接 dotnet test。19 份 TRX 共 183／183 通過、0 失敗、0 略過；M2 16、M3 54、M4 3、M5 110。總索引 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261212-final/summary-final.json，SHA-256 EA00AF7A3F675F001C9EF9F065BD917BAB8DF7A37586864EBF796CB409EE840B。六個預定專案／工作包測試組均由啟動器派送，另加 M2 MenuCleanup、M3 出席週報及奉獻正向向量。此輪只驗本機合成依賴。F12 首寫、D365／T01／帳期權威讀回、同輪資源首末與逐鍵清理仍缺，90 彩排狀態不改為通過；STOP-002 仍待處理，M2–M6 彩排結案未成立。外部雙模型審查因供應商額度不足未完成。
## 2026-12-16 11:23 Asia/Taipei (UTC+08:00)｜第一輪正式模擬補記

M4 十個腳本步驟逐步結果、第二輪編號、完整 TRX、D365 回執、資源首末與清理證據，集中記於 `wp-reports/GS2-M3／M4-彩排報告.md`。本線離線已對照線 C 最新 Published metadata，七張排班表欄位型別、Lookup 與 Active 鍵 7／7 符合。M4 的日曆 net10.0／net48 各 5／5、場地各 18／18、請假投影各 1／1、排班離線案例 1／1 通過。

M4 g290 完整 Host LiveGS2 最終 1／1 通過，正式排班資料 12 列讀回，婉拒及逾時候選遞補、同一候選並行接受一勝；12 列按原鍵／RowVersion 精確清理並讀回零，Webhook queue、Dataverse leases、scheduler jobs、push batches 首末皆 0。首次執行因 helper 錯驗 g201 在寫入前 fail closed，修正為驗證 g290 後重跑成功。g290 由 Deployment test-tenant CLI 清理、manifest 已移除，M4 D365 寫入窗口已關閉。以上不是 F4／F5 派送或 M4 步驟 10 的 F4／F9 同案時間軸證據。

線 C facfc4 同 SHA M4 3／3 離線、M2–M5 共 196／196 的完整路徑見 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\summary.json`。此版本的離線結果不等於本線 `520f20402e8c23a81a2457548c52ab54d8bc940f` LiveGS2，也不等於整合遠端 `4a52e215637a32cd623ee3bc090a16a80a7d1a22`。

M4 F4／F9 同案時間軸依 R2-C-030，手機／場地及原邀請依 R2-A-024、R2-B-031。90 保持「待判定」，註記「第一輪模擬完成；手機步驟與使用者判定在第二輪」。
