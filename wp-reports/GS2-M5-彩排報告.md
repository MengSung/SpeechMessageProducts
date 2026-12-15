# GS2 M5 彩排報告｜第一輪模擬

2026-12-15 20:45 Asia/Taipei (UTC+08:00)｜本次依 05 §4、03 §6–8 與 GS2-M5-彩排腳本.md 登錄第一輪模擬結果，基準為整合 SHA `facfc4dde29e0f351f09a905fd48398182c8e828`。報告和 90 的判定均維持「待判定」，本紀錄不代表使用者判定 M5 通過。

## 執行基準與範圍

| 項目 | 結果 |
|---|---|
| 整合程式基準 | `facfc4dde29e0f351f09a905fd48398182c8e828`，已核對為本機 `HEAD` 與 `origin/1.0.2.0.ImpletementGoodShepherd2.0.worktree` 相同。 |
| 本機測試差異 | 相對整合基準只新增 `TrialMenu_AcceptsPublishedTrialAndActiveLifecycleStates` 的兩個離線狀態向量，並為測試程式直接使用的 `SpeechMessage.Invoicing` 型別補專案參考。D365 產品程式沒有本次未提交差異。 |
| 測試站部署 | 測試站沒有本次同 SHA 部署回執，因此沒有宣稱已部署該 SHA。 |
| 本機全 Host 與 goodshepherd20 | 本次沒有啟動全 Host 或 LiveGS2。線 C 20:36 公告 M5 指派 g190–g199；須在使用前逐碼核對未占用。本輪尚無 F12 建戶／權威交接證據可供核對，不能把預備碼當成已建立測試教會。未開 D365 寫入窗口，沒有建立測試資料或進行其他 D365 寫入。 |
| 外部互動 | 未呼叫銀行、LINE、真實會友或手機步驟。手機步驟依 05 §4 列第二輪。外部雙模型審查依使用者指示未執行。 |
| 離線首次執行 | 198 通過、0 失敗、0 略過。完整 TRX 清單與雜湊見 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\first-round-simulation-652c92a61\evidence-index.md`。 |
| D12 精準複驗 | 另 10 通過、0 失敗、0 略過，獨立列計，不重複併入首次執行。四份 TRX 及完整路徑列於同一 evidence-index.md。另補驗生命週期兩狀態 2／2，TRX `C:\ProgramData\SpeechMessage\evidence\gs2\M5\first-round-simulation-652c92a61\c8-status-vectors_net10.0_20261215204344.trx`，SHA-256 `CF03D9488D514B2CDFF585FD80CDA7F919733E1F252DB6929E07E428645F59F7`. |
| CR-A-012 離線基線 | `G3LeaveChangeOrderSchemaTests` 10／10 通過。版控基準 `SpeechMessage.Dynamics.Deployment.Tests\TestData\cr-a-012-published-baseline.json` 存在，SHA-256 `CE1CD74979CB4498D6DDD3F1E0E715A1C6E21317EBDDEAF5FF7E1E42787D4D02`。本次定向測試沒有三案因基準檔缺失而失敗；沒有改用其他快照。TRX `C:\ProgramData\SpeechMessage\evidence\gs2\M5\first-round-simulation-652c92a61\cr-a-012-baseline-focused_net10.0_20261215204413.trx`，SHA-256 `5DC8743CF027C0EC057F89F59710017BE4915649DDB9B64D99FED16DDEF129F6`. |
| 資源首末基線 | 未取得。沒有本輪測試教會與同一 Host 的首末取樣，D365 筆數、Hangfire、佇列、Channel 宮格／alias、名額及連線數均不得以零值代替。 |

## c8c5745d1 生命週期狀態規格核對

2026-12-15 20:54 Asia/Taipei (UTC+08:00)｜核對 `c8c5745d1` 將 `new_lifecyclestatus` 宮格準備前置由只接受「進行中」擴為接受「試用中」或「進行中」。規格支持此相容範圍：計畫 `01A_線A工作包.md` 的 G1-3 步驟 3 明定成功啟用後生命週期設為「試用中」，G4-2 則以 G1-3 排定的試用到期工作為前置流程；產品規劃書 v1.1 §10.1 的試用流程素材亦依序呈現試用版宮格、試用中管理與轉正後管理。產品規劃書本身未將選項數值化，因此實際值以 goodshepherd phase 12 schema 為準：「試用中」100000002、「進行中」100000003。修改只允許這兩個 Published 值，未放寬至其他生命週期狀態。

依上述兩個核定狀態補離線向量，現行整合基準下安全入口重跑 2／2 通過，0 失敗、0 略過；TRX 完整路徑 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\first-round-simulation-652c92a61\c8-status-vectors_net10.0_20261215205429.trx`，SHA-256 `D6E900D2D26C2AD60A2F671C9E652847BF79FFDBF54D4FD3C5AC3ECE879C20E0`。

## 八個腳本步驟結果

| 步驟 | 第一輪模擬結果 | 範圍與證據 |
|---|---|---|
| 1 D1 帳單 | 離線測試通過 | 假時鐘帳期建立、帳務通知收件人、重播防重與格式驗證。測試名稱包括 `Billing_FullTimelineWithFakeClock`、`Billing_D1...`。完整 TRX 位置見 evidence-index.md。未對測試 Channel 發訊。 |
| 2 D5 結果 | 離線測試通過 | 成功、已驗簽明確拒絕、缺幣別或逾時的未知分類，未知結果先查原單且不新增扣款。測試名稱包括 `Callback_RejectionRequiresVerifiedOrder`、`Callback_MissingCurrency_IsUnknownWithoutPosting`、`Billing_Unknown_QueryBeforeRetry`、`Billing_Success_TriggersInvoice`。發票使用合成端。 |
| 3 D8／D11／D12 | 離線測試通過 | 欠費只接受已確認失敗，未知結果保留存取；D12 和舊工作拒絕新增請款。首次測試與 D12 精準複驗分開計數。沒有執行原帳期 D365 寫入。 |
| 4 次期暫停 | 離線測試通過 | 假時鐘生命週期及租戶範圍測例涵蓋停權及其他教會隔離。實際 S-A／S-M 權威資料未在本輪測試教會讀回。 |
| 5 恢復 | 第二輪 | 手機操作依指示移第二輪。本輪沒有呼叫銀行或恢復真實教會宮格。 |
| 6 異常回呼 | 離線測試通過 | 銀行成功但原單不存在、金額／幣別不符與無效驗簽均驗證拒絕入帳及告警資料邊界。只使用合成事件，沒有送銀行請求。 |
| 7 停試用 | 離線測試通過 | 30 天假時鐘、保留／停止、只清本教會及清理失敗隔離案例通過。未在 g190–g199 建立試用教會或 D365 前置列。 |
| 8 對帳 | 離線測試通過 | 額度來源隔離、取消與來源錯誤不發布、3.00% 與大於 3.00% 邊界、70%／90% 通知案例通過。未讀 goodshepherd20 同輪帳本或平台快照。 |

## 缺陷與待補

GS2-M5-001 的 D12 狀態缺陷已由 `be683beec` 修正。本次整合基準上的 D12 相關測例與另行精準複驗均通過，詳見 `C:\ProgramData\SpeechMessage\lanes\gs2\彩排缺陷-M5.md`。

未完成的實機證據已列在缺陷紀錄，不以離線通過取代。需待 g190–g199 的 F12 建戶／權威交接後，再依窗口程序執行本機全 Host 或同 SHA 測試站回合，並取得首末資源基線與精確清理讀回。這些資料取得前，90 維持「待判定」。

外部雙模型審查因供應商額度不足未完成，依使用者指示不重試。銀行書面幣別證明、手機及跨包權威仍依第二輪清冊辦理。未知銀行原單未查詢、未重建、未入帳、未配發。

---
## 2026-12-16 00:08 Asia/Taipei (UTC+08:00)｜facfc4dde 整合基準離線複驗

線 A 工作樹快轉至整合 SHA `facfc4dde29e0f351f09a905fd48398182c8e828`，其已包含唯一 `WP=M5`／`Category=LiveGS2` 正式資料端案例。依共用安全入口只重跑 M5 受影響的離線案例，Core `Billing_FullTimelineWithFakeClock` net10.0／net48 各 1／1，Web `TrialMenu_AcceptsPublishedTrialAndActiveLifecycleStates` 2／2，合計 4／4 通過、0 失敗、0 略過。未執行 LiveGS2、未連 D365、銀行或 LINE。

| 測項 | 結果 | TRX 完整路徑 | SHA-256 |
|---|---|---|---|
| Core 帳期時間軸 net10.0 | 1／1 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\facfc4dde-offline-20261216\tests_net10.0_20261216000722.trx` | `6D73F7AAB2A785E667927711800DA033E8FDAD55951C6ABD076C6ECB0F274BB3` |
| Core 帳期時間軸 net48 | 1／1 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\facfc4dde-offline-20261216\tests_net48_20261216000724.trx` | `5779A49CA57B423C29AC1320D027129E30505EBEDD79B31BEA1F464753C1049E` |
| Web 生命週期兩狀態 net10.0 | 2／2 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\facfc4dde-offline-20261216\tests_net10.0_20261216000739.trx` | `C451399EBC4A12D8FB529573990081A5C108897A00CAB202FBBF9714B8B818B9` |

安全入口篩選同時排除 `LiveGS2`。第一次錯用 Web 專案篩選 Core 專屬測名，TRX 為 0 測項，未計通過；更正至 Core 測試專案後完成上述案例。M5 正式 LiveGS2 案例雖已列入整合 SHA，仍缺 F12 manifest／父 Action 權威清理交接、g190–g199 測試教會及同輪資源首末基線，故未開寫入窗口。測試站無同 SHA 部署讀回，亦未執行本機全 Host 實機回合。90 維持「待判定」，尚未達第一輪標準。

## 2026-12-16 00:23 Asia/Taipei (UTC+08:00)｜M5 實機案例精確清理安全修正

程式檢視發現第一版 LiveGS2 清理按教會／月份範圍讀列並刪除，可能在外部競爭時碰到非本輪資料。線 A 已將帳期與付款嘗試讀回收窄至各自正式主鍵，逐欄核對教會、月份、方案、原單與嘗試狀態，並將兩列帶最新 `versionnumber` 的條件刪除置於單一 `ExecuteTransactionRequest`。若主鍵列欄位不符或版本改變，案例拒絕清理，不擴大刪除範圍。此修改只在推送後的線 A 候選分支，尚未整合；不得據此宣稱 M5 實機閉環完成。

修改後透過共同安全入口重跑 M5 受影響離線案例，Core `Billing_FullTimelineWithFakeClock` net10.0／net48 各 1／1，Web 生命週期兩狀態 2／2，總計 4／4、0 失敗、0 略過。TRX：`C:\ProgramData\SpeechMessage\evidence\gs2\M5\exact-cleanup-offline-20261216\tests_net10.0_20261216002226.trx` SHA-256 `8560B33792B85BFC1B6ECD13E3B5184A790159DBA7723B43FE472219F0728237`；`C:\ProgramData\SpeechMessage\evidence\gs2\M5\exact-cleanup-offline-20261216\tests_net48_20261216002228.trx` SHA-256 `6819B06982020DECC560B2ACF5FBF50826112679DD3D5EBBB332C55FEF416A5C`；`C:\ProgramData\SpeechMessage\evidence\gs2\M5\exact-cleanup-offline-20261216\tests_net10.0_20261216002235.trx` SHA-256 `BDEE9DC439E34F7CABAA3FCA55C3233F8723021B6EE1010BFAC19D292A5CEEED`。LiveGS2 安全入口列舉仍唯一顯示 M5 測項；未執行寫入。Release 建置另有既有 `ToolUtility/Channels/ChannelCredentialExecutor.cs` CS8632 警告，不計為零警告建置。

## 2026-12-16 00:10 Asia/Taipei (UTC+08:00)｜線 C facfc4dde 同 SHA 全部 M5 離線案例旁證

線 C 同一整合 SHA `facfc4dde29e0f351f09a905fd48398182c8e828` 的 M2–M5 離線串行結果為 196／196，其中 M5 118／118，0 失敗、0 略過。摘要 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-m5-facfc4-20261215\summary.json`，SHA-256 `9C80596A3F9E675685F999F0EEAFA19DD4D7AF0B162AFBAAC0BBB0DC4539B869`；逐項 TRX 路徑與雜湊見線 C 報告 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-第一輪最新整合SHA模擬複驗-20261215.md`。這是線 C 的離線合成旁證，未連 D365、銀行、LINE 或測試站；不與線 A 定向 4／4 相加計數。

線 A 的安全入口複驗期間，Release 建置輸出另出現既有 `ToolUtility/Channels/ChannelCredentialExecutor.cs` 的 CS8632 nullable 註記警告。該警告非 M5 測項失敗，仍如實保留，不稱建置零警告。首輪錯選專案所得 0 測項 TRX 亦不計通過。

## 2026-12-15 22:25 Asia/Taipei (UTC+08:00)｜整合最新 SHA 定向複驗

線 A 工作樹已快轉至整合遠端 `0bddf85b8ab49532d492b232ddf44fd89af67752`，測試時本機 HEAD 與 `origin/1.0.2.0.ImpletementGoodShepherd2.0.worktree` 相同。依安全測試入口，只重跑整合後受影響的 M5 帳期時間軸與生命週期向量，未執行全方案測試。

| 測項 | 結果 | TRX 完整路徑 | SHA-256 |
|---|---|---|---|
| `Billing_FullTimelineWithFakeClock` net10.0 | 1／1 通過 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\artifacts\test-results\m5-first-round-0bddf85b8\tests_net10.0_20261215222441.trx` | `37D780BE35B84310A949A9E4DE148EE0AE9285B317FE6D4B33F0C2A9C5D2C756` |
| `Billing_FullTimelineWithFakeClock` net48 | 1／1 通過 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\artifacts\test-results\m5-first-round-0bddf85b8\tests_net48_20261215222443.trx` | `47154693808FCA53175594A0477A490C52E5FB9EA609C8E5D20F4CCFE9ABD4EC` |
| `TrialMenu_AcceptsPublishedTrialAndActiveLifecycleStates` net10.0 | 2／2 通過 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\artifacts\test-results\m5-first-round-0bddf85b8\tests_net10.0_20261215222505.trx` | `B78AC4FCEA5D59094FDF3704437FA48C235DDCFD33651EEB426ABCE8537B9DDC` |

本次定向結果合計 4／4，0 失敗、0 略過。這些是離線案例，不連 D365、銀行或 LINE。此前整合 SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2` 的 M5 離線套件結果仍見本報告及 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\rebase-summary.json`，不得把不同 SHA 的數量相加宣稱為本 SHA 全套通過。

截至本記錄，F12 父 Action 尚未註冊，g190–g199 尚無可核對的 F12 建戶與權威交接；測試站沒有整合 SHA 的部署讀回，亦未執行本機全 Host 連 goodshepherd20 的 M5 LiveGS2 回合。因既有篩選中沒有 M5 LiveGS2 案例，且測試教會前置未建立，本輪不以其他包的 Live 測試代替。資源首末基線與精確清理讀回尚缺，未建立教會、未寫 D365。手機步驟列第二輪。這些是未完成的測試環境前置，不是已通過的實機驗收；90 維持「待判定」，線 A 第一輪仍進行中。
## 歷史先行取證（2026-12-06 起）

2026-12-06 19:09 Asia/Taipei (UTC+08:00)｜帳務、試用、額度與儀表板已有隔離程式回執。G4 正式彩排尚待。

| 腳本 | 先行回執 | 待執行 |
|---|---|---|
| 1 D1 集合、2 D5 三種結果、3 D8／D11／D12 | 線 A G4-1 合成 Core 701／701。G4-0 同來源正式欄及七個原標籤讀回，plan 只新增欠費、暫停。 | 以同一批帳期及假時鐘從 D1 到 D12，權威帳務收件、發票一次、銀行拒絕代碼、未知續查原單及儀表範圍。 |
| 4 次期暫停、5 恢復、6 異常回呼 | G4-0 離線引擎比對兩來源全差分，僅發布 account。腳本指定金額不符和銀行成功但無原單皆拒絕。 | 第二輪手機補繳。先行合成串接同一原帳期、簽章、告警與 F8 受限宮格。 |
| 7 停試用 | 線 A G4-2 合成 Core 26／26，沿原訂單／原名額。 | 假時鐘過 30 天後逐鍵讀回資源，只清核定當輪清冊。 |
| 8 對帳 | 502c18a43 的 G4-3／G4-4 Core 雙目標各 39／39、Web 29／29、Node 6／6。兩教會同帳本版本及 UTC 截止，缺列回 503，未授權回 403；平台總用量不作教會餘額。 | 以真 T01 核對用量，對帳原件與快照，3.00% 與大於 3.00% 分別核對業務告警和檢視表。 |

G4-1 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/lane-a-r1-offline/core-net10.0.log，SHA-256 842FF59625A8A5DAAB5D2F399FBA0D4670B7D2AB5EE29435676F82B28943A1DF。G4-2 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/gate-c99e4afd9/core-net10.0.log，SHA-256 BCBD40543506E78676156224CA1109EDB98A68DA7D1D111D38CF8A4C5EF758BE。

## 實機待補

G4 結構發布、T01、帳本持久原子性、測試站操作及同回合真正資源，照腳本取證。沒有正式扣款、對帳快照或實機發票結果。

## 暫定

銀行結果未知沿同一訂單查詢，待權威證據才入帳與發票。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:57 Asia/Taipei (UTC+08:00)｜線 C 在 ad3804398 重跑教會額度及營運儀表板，Core net48／net10.0 各 39／39，與 M3、M6 共用的 Web 定向 37／37，前端取消、恢復及資料拒絕 Node 6／6。適用於步驟 8 同源餘額、隔離、狀態與回復的本機證據。D1–D12 同帳期、正式發票、沙箱及實機資源仍待。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/focused-scenarios.json，SHA-256 54082007C2DDCD2070F1CBD729EAA14746205DE45C992AAD32E77AF0386D87D1。

## 步驟 8 整合版離線對帳

2026-12-07 17:54 Asia/Taipei (UTC+08:00)｜從整合版 `f19f12f5adcfe290c415f80bdbd06059d54928fb` 依 02 §4 執行的全方案 Release 原件擷取步驟 8 結果，19／19 通過，零失敗、零略過。G4-3 的業務告警只在差異 **大於 3.00%** 時觸發，恰好 3.00% 不告警。G4-0 營運檢視的 FetchXML 條件為 `new_diffbasispoints ge 300`，包含 **3.00% 及以上**。兩教會分別從同一帳本依教會與台北月份取數。Web 排程以相同帳本來源組合快照，缺任一教會資料回 503，未授權先回 403。[整合版全方案回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/verification.json>)

| 步驟 8 測項與結果 | 原始 TRX SHA-256 |
| --- | --- |
| Core net48，`Quota_ReconcileDiffOver3Percent_Alert` 七種向量與 `ChurchBalances_UseExactChurchAndTaipeiMonthFromTheSameLedger`，8／8 | `9A5D7BD325DBF892EB085C4816CAF11FA3BF0C79ADE9880ED7ED9F2BB61AB352` · [TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/trx/Administrator_LENOVO-LEGION_2026-12-07_17_01_26_net48.trx>) |
| Core net10.0，同上八例，8／8 | `0C82CCEA10B70EFCF508741598F7DC403D07B456FA438E7B26590F2CEA4DBB7D` · [TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/trx/Administrator_LENOVO-LEGION_2026-12-07_17_01_29_net10.0.trx>) |
| Web net10.0，`ScheduledDashboardUsesOnlySameLedgerChurchBalances`，2／2 | `E3FE88E44187A9C934CCD4840DEF737FBC7B01B7B4B0F103EF56070F299B8AC4` · [TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/trx/Administrator_LENOVO-LEGION_2026-12-07_17_01_48_net10.0.trx>) |
| 部署工具 net10.0，`G4_Views_Generate_Exact_Operations_Filters_And_Refuse_Existing_Changes`，1／1 | `A7FB0CD8D62AE18F7A325D1021E61856195FC5D85012CBBBBBBCFC0F9755CDB7` · [TRX](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/trx/Administrator_LENOVO-LEGION_2026-12-07_16_46_32_net10.0.trx>) |

正式階段仍待 G4-1／G4-2 合併、phase 12 已發布欄鍵及同輪 F12 清冊。T01 原用量、D365 對帳與帳本讀回、資源首末及逐鍵清理仍待實機取證。

2026-12-08 03:45 Asia/Taipei (UTC+08:00)｜整合程式 3ff22693e、報告提交 9c133d048。Web 56／56，Core net48、net10.0 各 80／80，儀表板前端 6／6。涵蓋同源額度、重播、營運權限、試用與發票的合成權威。待整合版 G4-1／G4-2、D1–D12 同一帳期及正式額度／儀表板資料端。 [同版具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/m6-m2-m5-same-version-20261208-034442/readback.json>)（SHA-256 2B20E165311D472BE6C895EF253E295606963EA5DD178483CBA6B06F906F821D）。

2026-12-08 08:52 Asia/Taipei (UTC+08:00)｜線 C 在 `gs2/lane-c` HEAD `3ec9cc39b396bc9f77c83ad352ea48c30c684e78` 重跑 `Billing_FullTimelineWithFakeClock` 及 D12 原單查詢／結果分類向量。D1 建立與假時鐘推進至 D5、D8、D11、D12 的同一帳期回放，Core net10.0 5／5、net48 5／5，零失敗、零略過；不會送出真實付款。這只證明離線帳務狀態機，未證明測試站 D365 帳務資料、發票回執、權威帳本及同輪資源基線。

TRX 保存於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208-0851/`，net10.0 SHA-256 `C3664508AC918E63680247B3B74D2D35D704F6F5DD0801A0B7325A2D62D117EC`，net48 `E7F6061EEE30D8D0BBACD8CCC2F57A7F6BEADAE1B621AB8810C6D061BD2BBC96`。測試站權威帳務資料與同輪資源狀態列入 `R2-C-031`。

2026-12-08 10:35 Asia/Taipei (UTC+08:00)｜線 C 在目前整合候選重跑 M5 D1–D12 離線彩排入口，Core 26／26、Web 30／30，零失敗及略過。TRX SHA-256 分別為 083BDC504313005865948FD92EC3E00C615A3F5FCFA268D2F9D96EE2D3A85831、D94787679F2B6F4E5DE497F00DA5FFDDCED2462B6B6937AE66E70BEF670B62B3，回執目錄 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-103345。同一測試站帳期與權威資源讀回仍依 R2-C-031。

2026-12-08 15:17 Asia/Taipei (UTC+08:00)｜依使用者要求在 G5-1 篩選守門 3／3 通過後，重跑 M5 `BillingTimelineTests`。同一個合成權威與帳期測試涵蓋 D1、D5、D8、D11、D12；net10.0 16／16、net48 16／16，零失敗及略過，不連 D365 或付款平台。TRX SHA-256 分別為 `DD4CA08DB670DD76FB71A2C45961163930CFBC85E18A96B1326B5C98F24E47BE`、`834DA45B552982235BEF376247B17312CFCF2F684108FCF0DC234CB6653E71B7`，位於 `TestResults/M5-BillingTimeline-20261208-151722-net10.0/` 與 `TestResults/M5-BillingTimeline-20261208-151722-net48/`。這只驗證同一合成帳期狀態機；測試站權威帳務資料與同輪資源基線仍列 R2-C-031。

2026-12-08 18:15 Asia/Taipei (UTC+08:00)｜重跑 M5 `BillingTimelineTests` 同一合成帳期 D1、D5、D8、D11、D12；net48 與 net10.0 各 16／16，零失敗及略過。獨立 TRX 分別為 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-m5-20261208-1815/net48/M5-BillingTimeline-net48.trx`（SHA-256 `EF1026A51391E3BCE69569144D89AE7E27C5D951B105E5C8CAB4CDAA27D98D29`）及 `net10.0/M5-BillingTimeline-net10.0.trx`（`0CC82A69ABBC28D44B592B7F52E4C10682419E71775066D38C225000C4768219`）。結果只驗證離線帳期狀態機；測試站權威帳務與同輪資源仍列 R2-C-031。

2026-12-09 01:54 Asia/Taipei (UTC+08:00)｜依 02 §4 篩選守門 3／3 通過後，重跑 M5-Core-BillingAndTrial 26／26、M5-Web-BillingAndQuota 30／30，零失敗、零略過。包含 D1、D5、D8、D11、D12 同一合成帳期回放；M2–M5 全部 62 項摘要 SHA-256 `6B80F49665F1423CC15CD302BF3067AA01C83CCAA8FF2666CD955C4433D2F567`，位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261209/20261209-015426/summary.md`。這是同一合成帳期，不是測試站權威帳務與同輪資源讀回，後兩者仍列 R2-C-031。

2026-12-09 09:44 Asia/Taipei (UTC+08:00)｜在同一 `gs2/lane-c` 程式版本，篩選守門 3／3 通過後獨立重跑 `BillingTimelineTests`，Core net10.0 16／16、net48 16／16，零失敗、零略過。D1／D5／D8／D11／D12 使用同一合成帳期與原帳務意圖，不連測試站 D365 或付款平台。TRX SHA-256 分別為 net10.0 `F1106D10094EE0F6A36A499339AE683E1D55E5ED9FF46664C5229C2DF203EDE2`、net48 `059FAB7F2E01B74410F7483E1D0D90CA7A9DE924685C096F9CC986C5F350B868`，位於 Core.Tests `TestResults/lane-c-m5-billing-net10-20261209.trx` 與 `lane-c-m5-billing-net48-20261209.trx`。測試站權威帳務、T01 對帳及同輪資源前後讀回仍列 R2-C-031。

2026-12-09 10:47 Asia/Taipei (UTC+08:00)｜依 02 §4 篩選守門 3／3 通過後，定向重跑 `Billing_FullTimelineWithFakeClock`，Core net10.0 與 net48 各 1／1、零失敗、零略過。案例在同一假權威下建立 D1 應收與排程，核對台北午夜的 UTC 工作時間，依序執行第一帳期 D5／D8／D11／D12，再回放第二帳期 D5／D12 的未知、明確拒絕、部分補繳與完全清償轉態。非排程日不建立額外工作，D1 只驗建立與排程投影，不宣稱通知已送達。TRX SHA-256 為 net10.0 `FCA4592D5101ADDCA9D09B88146338F129A5549423DD4267E580D90351C4720D`、net48 `94E1574D68077A571F3A6A4CFF38986BE71B171FEE4EB4EB97B0841C98EA713C`，位於 Core.Tests `TestResults/lane-c-m5-full-timeline-net100-20261209.trx` 與 `lane-c-m5-full-timeline-net48-20261209.trx`。此為合成離線回放；90 的 M5 仍待判定，測試站權威帳務及同輪資源讀回仍列 R2-C-031。

## 2026-12-12 共同啟動器離線案例複跑

2026-12-12 13:14 Asia/Taipei (UTC+08:00)｜線 C 使用共同啟動器逐一重跑 M2–M5 對應離線案例，不呼叫彩排腳本內的直接 dotnet test。19 份 TRX 共 183／183 通過、0 失敗、0 略過；M2 16、M3 54、M4 3、M5 110。總索引 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261212-final/summary-final.json，SHA-256 EA00AF7A3F675F001C9EF9F065BD917BAB8DF7A37586864EBF796CB409EE840B。六個預定專案／工作包測試組均由啟動器派送，另加 M2 MenuCleanup、M3 出席週報及奉獻正向向量。此輪只驗本機合成依賴。F12 首寫、D365／T01／帳期權威讀回、同輪資源首末與逐鍵清理仍缺，90 彩排狀態不改為通過；STOP-002 仍待處理，M2–M6 彩排結案未成立。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 21:25 Asia/Taipei (UTC+08:00)｜重基至整合 SHA 8dbba57a 的第一輪模擬複驗

已依整合分支最新 SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2`，使用 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 逐項重跑 GS2-M5 腳本涵蓋的離線案例。這次只使用合成資料與本機測試，不連 D365、銀行、LINE，不建立測試教會，也未執行手機步驟。

| 範圍 | 結果 | 證據 |
|---|---:|---|
| M2 Web（2 案） | 2／2 通過 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\tests_net10.0_20261215212508.trx`、`C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\tests_net10.0_20261215212511.trx` |
| M3 Web（2 案） | 2／2 通過 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\tests_net10.0_20261215212514.trx`、`C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\tests_net10.0_20261215212516.trx` |
| M4 Core／Web | 3 個目標框架與 Web 均通過 | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\tests_net10.0_20261215212524.trx`、`C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215212527.trx`、`C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215212529.trx` |
| M5 Core／Web | 18＋25（net10.0／net48）及 24＋8 通過 | 同目錄 `tests_net10.0_20261215212531.trx`、`tests_net48_20261215212534.trx`、`tests_net10.0_20261215212536.trx`、`tests_net48_20261215212539.trx`、`tests_net10.0_20261215212541.trx`、`tests_net10.0_20261215212545.trx` |
| 合計 | **125 通過、0 失敗、0 略過** | `C:\ProgramData\SpeechMessage\evidence\gs2\M5\rebase-8dbba57a-20261215\rebase-summary.json`，SHA-256 `8E6F42D4E917DDBEE86063A3634F2BBE3CF0FFF511041B774337C5AC68FD0E7A` |

CR-A-012 基準檔仍使用版控中的 `SpeechMessage.Dynamics.Deployment.Tests\TestData\cr-a-012-published-baseline.json`。本次重跑未出現因基準缺失的三案失敗，沒有略過，也沒有改用其他快照。若結案守門日後再次出現該三案基準缺失，仍須記為「待線 C 提供基準後重跑」。

M5 仍未取得 F12 測試教會、同輪 D365 資源首末基線、測試站同 SHA 部署回執及手機步驟，因此 90 的 M5 仍維持「待判定」。

## 線 C 同 SHA 旁證（2026-12-15 21:39 Asia/Taipei (UTC+08:00)）
線 C 以同一整合 SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2` 使用共用安全入口完成更完整的 M2–M5 離線篩選，總計 196／196 通過、0 失敗、0 略過；其中 M5 118／118。完整報告與原始 TRX 位於 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-M2-M5同SHA離線彩排複驗-20261215.md`，摘要 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m2-m5-same-sha-20261215-2127\summary.json`，SHA-256 `4D58475B2D2A5BB2F894C5E128DB5044A7496CC60186396BDC1E12BC3FE1A5EC`。此旁證仍屬離線合成測試，不證明 F12 測試教會、D365／測試站部署、同輪資源基線、手機或跨包權威實機，90 維持「待判定」。

## 2026-12-15 22:48 Asia/Taipei (UTC+08:00)｜最新整合 SHA 的 M5 LiveGS2 篩選盤點

線 A 工作樹與整合基準均為 `f264bf01dcd029e076701429cdb55a35420ef3a9`。測試站沒有同 SHA 部署讀回。依使用者指示，以共用安全入口在 Web、Core、Deployment 三個相關測試專案只執行 `ListTests`，篩選 `Category=LiveGS2 AND WP=M5`；Web net10.0、Core net10.0/net48、Deployment net10.0 都回報沒有符合案例。總計 3 個專案列舉命令完成、4 個目標框架回報無符合案例、實際測試案例 0；列舉命令 exit 0 只表示清單檢視完成，不是測試通過。原始輸出 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\live-discovery-capture-20261215\console.out.txt`，SHA-256 `7E08BB38B08021CA389D007ECF715B18F4D2A8F731E14FC0AD2028AB32EF89C1`；標準錯誤 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\live-discovery-capture-20261215\console.err.txt`，SHA-256 `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`；結構化回執 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\live-discovery-capture-20261215\receipt.json`，SHA-256 `C707D13BFBC5C2DDD9317E627775CBB7D596520785514B3D7865FE8CB38C4C7D`。

這次沒有啟動全 Host、未連線或寫入 D365，未呼叫銀行或 LINE。由於 M5 沒有可執行的 LiveGS2 案例，且線 C 尚未交付 F12 父 Action／g190–g199 測試教會及權威清理交接，無法以本機全 Host 代替缺失的測項或 F12 前置。也沒有同輪 D365 資源首末讀回。M5 保持「待判定」，未將列舉結果視為通過；手機步驟仍列第二輪。需待線 C 交接並建立具名 M5 LiveGS2 案例後，再開寫入通知窗口，僅執行缺少步驟與精確清理。

另核對 wp-reports/GS2-M2-彩排報告.md：標題含「第一輪模擬」，逐步結果有列，且報告與 90 均維持「待判定」，手機步驟標為第二輪，符合 05 §4；沒有缺口，不補跑已通過案例。
## 2026-12-16 00:05 Asia/Taipei (UTC+08:00)｜補上 M5 自有資料端 LiveGS2 入口

已新增 `SpeechMessageProducts.GoodShepherd2.Web.Tests/Billing/M5BillingLiveTests.cs`，提交前在 Release 建置 0 警告／0 錯誤。案例標記 `Category=LiveGS2`、`WP=M5`，只使用正式 `D365BillingAuthority`，以受控 `GS2_M5_F12_MANIFEST` 指向 ProgramData M5 證據目錄，並在 D365 I/O 前核對 goodshepherd20、GoodShepherd2、g190–g199、測試旗標及 Account 主鍵。案例預定驗證本包帳期與付款嘗試的建立、同鍵重播、讀回、RowVersion 精確清理與 Remaining=0；不呼叫銀行、LINE 或手機。

目前只完成列舉，尚未執行案例。最新安全入口清單已列出唯一測項，但線 C 尚未交付可核對的 F12 manifest／父 Action 權威清理入口，因此不得開寫入窗口。M5 仍維持「待判定」；F12 交接後只執行此案例及未完成的資源首末讀回。

2026-12-16 00:31 Asia/Taipei (UTC+08:00)｜M5 第一輪模擬續核與 M2 報告檢查
依最新整合 SHA `facfc4dde29e0f351f09a905fd48398182c8e828` 核對線 A M5 報告、離線回執與線 C 當前交接。M5 最新程式修正候選 `486c55ec9ff646b5cf00bb4391286c9320be698f` 收窄清理至兩筆自有主鍵並採 RowVersion 條件刪除；離線定向 4／4 已通過，線 C 同 SHA M5 離線 118／118 已記錄。候選提交 `b763138d7092dcd0d81010426ed07716660db99b` 尚待整合，`gs2-merge.lock` 由線 C 持有，未觸碰共享整合工作樹或鎖。線 C 最新 lane 記錄仍顯示 F12 父 Action 未註冊／啟用，可信權威與受控 register／verify／rollback 入口未齊；M5 manifest、g190–g199 測試教會核准／清理交接及同輪 D365 資源首末基線亦未提供。故未開寫入窗口，未執行 D365 LiveGS2；不以離線結果替代實機。測試站沒有 `facfc4dde` 同 SHA 部署讀回，前置齊備後依核定改用本機全 Host。M2 報告標題、逐步結果、手機第二輪及「待判定」符合 05 §4，不需補跑。90 的 M5 維持「待判定」。
狀態：本次執行告一段落（受阻：M5 F12 父 Action／測試教會清理交接、同輪資源基線與整合鎖）
尚未達標：M5。外部雙模型審查因供應商額度不足未完成。

2026-12-16 00:38 Asia/Taipei (UTC+08:00)｜M5 LiveGS2 F12 前置拒絕驗證
在 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a` 以 `Invoke-Gs2ProjectTest.ps1` 的 LiveGS2／goodshepherd20／WP=M5 安全入口執行唯一 M5 案例。唯一測項回 1 失敗、0 通過、0 略過，因 `GS2_M5_F12_MANIFEST` 未設而由 `ReadManifest()` 拋出 `InvalidOperationException`。堆疊在讀取 manifest 階段結束，未進入 `ApplicationD365LiveTests.OpenConnectionConfiguration`，因此未連線、未寫入 D365，也未呼叫銀行或 LINE。安全入口所建 D365 鎖已確認釋放。

TRX 完整路徑 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\missing-f12-manifest-20261216\tests_net10.0_20261216003815.trx`，SHA-256 `E993A2BDB35CDDA7B653E5B8A72D6DAB5C685BB93984DD2E775CBF708BB10FBF`。這是缺少 F12 前置時的 fail-closed 預檢結果，不計為 M5 通過，也不代表 M5 資料端案例已完成。M5 仍待 F12 父 Action／manifest、g190–g199 測試教會精確清理交接及同輪資源首末基線；90 維持「待判定」。安全入口建置另出現既有 `ChannelCredentialExecutor.cs` CS8632 警告，未宣稱零警告建置。

## 2026-12-16 01:01 Asia/Taipei (UTC+08:00)｜CR-A-012 基準檔結案定向守門

依使用者補充，透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 在目前整合基準候選上只執行 `G3LeaveChangeOrderSchemaTests`，Release net10.0 共 10／10 通過、0 失敗、0 略過。版控基準檔 `SpeechMessage.Dynamics.Deployment.Tests/TestData/cr-a-012-published-baseline.json` 存在，SHA-256 `CE1CD74979CB4498D6DDD3F1E0E715A1C6E21317EBDDEAF5FF7E1E42787D4D02`；測試讀取該固定檔，未使用其他快照。TRX 完整路徑 `C:\ProgramData\SpeechMessage\evidence\gs2\closeout\cr-a-012-baseline-20261216\tests_net10.0_20261216010150.trx`，SHA-256 `424309F1C2C55F88328B326828663FF22908339A240DD79BC3A7ABB5CA0C78E2`。本次沒有出現三案因基準檔缺失而失敗，故「待線 C 提供基準後重跑」條件未觸發。此定向結果不是完整結案守門，也不改變 M5／90 的「待判定」。

---

## 2026-12-16 01:27 Asia/Taipei (UTC+08:00)｜候選 SHA 最新離線向量與 CR-A-012 基準守門

本次在候選提交 1bd7562f4c73ca514ce5eebe00b3eb9ad8f48c00 使用 tools/RepoQuality/Invoke-Gs2ProjectTest.ps1 定向重跑 M5 受影響案例及 CR-A-012 基準守門。結果如下：Core Billing_FullTimelineWithFakeClock net10.0／net48 各 1／1，Web TrialMenu_AcceptsPublishedTrialAndActiveLifecycleStates 2／2，Deployment G3LeaveChangeOrderSchemaTests 10／10；合計 14／14 通過、0 失敗、0 略過。這是離線測試，不代表 D365 實機或 M5 彩排通過。

| 測項 | 結果 | TRX 完整路徑 | SHA-256 |
|---|---|---|---|
| Core 帳期時間軸 net10.0 | 1／1 | C:\Users\Administrator\.codex\worktrees\gs2-g1-1-candidate\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m5-resume-20261216\tests_net10.0_20261216012644.trx | 8026C902AA5BCACB92F51B99B513AB75B296956D6F3FD429086B1D7DF55097A3 |
| Core 帳期時間軸 net48 | 1／1 | C:\Users\Administrator\.codex\worktrees\gs2-g1-1-candidate\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m5-resume-20261216\tests_net48_20261216012646.trx | D016498CD242F1B136A996EBE9BDEF04697F5AE906469AD6A050AC271C2C6AD4 |
| Web 試用／生命週期兩狀態 net10.0 | 2／2 | C:\Users\Administrator\.codex\worktrees\gs2-g1-1-candidate\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m5-resume-20261216\tests_net10.0_20261216012702.trx | BAF3D7270E7BE52732111F9173423B29DE744EA198B22C1398FB6C404FDFF6AA |
| CR-A-012 基準 schema 守門 | 10／10 | C:\Users\Administrator\.codex\worktrees\gs2-g1-1-candidate\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m5-resume-20261216\tests_net10.0_20261216012714.trx | 81D952547A958809926EC0FDD04A144720D8951556E71B2CB0D9036BC0B4A34A |

CR-A-012 版控基準檔 SpeechMessage.Dynamics.Deployment.Tests\TestData\cr-a-012-published-baseline.json 存在。本次 10／10 中沒有三案因基準缺失失敗，因此不記為「待線 C 提供基準後重跑」，也沒有使用其他快照。若後續結案守門實際出現該三案缺件失敗，依使用者指示原樣記為待線 C 提供基準後重跑，不略過或替換快照。

安全入口建置輸出包含既存 ToolUtility\Channels\ChannelCredentialExecutor.cs CS8632 nullable 註記警告；本次不宣稱零警告建置。M5 F12 manifest 目前未配置，唯一 LiveGS2 案例因此尚不能進入 D365 組態或連線階段；未建測試教會、未寫 D365、未呼叫銀行／LINE。M5 同 SHA 測試站部署、Codex 本機全 Host 實機步驟、F12 建戶與權威清理交接、D365／佇列／Hangfire／Channel 宮格與 alias／名額／連線數首末資源基線，以及精確清理讀回仍未完成。手機列第二輪。90 維持「待判定」，M5 尚未達第一輪標準。外部雙模型審查因供應商額度不足未完成，沒有重試或標記通過。
