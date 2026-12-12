# GS2 M5 彩排報告｜第一輪模擬先行取證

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
