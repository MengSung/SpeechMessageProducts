# GS2 M6 彩排報告｜第一輪模擬

## 2026-12-16 12:35 Asia/Taipei (UTC+08:00)｜第一輪同版模擬結案

整合版本 `554d8ecd27f1414e2bc03a3a6f3f538201fe9ae5` 包含 A 彩排頁、B 的 M3／M4 回執與 C 的 G3-0 種子驗證。以下覆蓋先前「待重跑」說明，舊回執保留。第一輪結果維持**待判定**，手機及使用者判定在第二輪。

本次使用共同測試入口執行 Release 離線案例。分組、起訖、逐檔 TRX、雜湊和執行結果見 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\c-guard-1216-1153\m6\summary.json`，SHA-256 `A5D9A7B7E13E7ED1FB3C87B52F3BB4C319C1FFC2D843960F1625727C624E2903`。M3 的課程案例在步驟 2 重跑，兩次各自列示。

| 步驟 | 狀態 | 實測及後續 |
|---|---|---|
| 1 | 離線已做 | M2 16、M3 59、M4 3、M5 118，合計 196／196。M3–M5 原有 LiveGS2 使用原線版本，這次沒有建立或清理測試教會。 |
| 2 | 離線已做 | 課程名額競爭與二十教會併發、資源排空 5／5。同一測試 Channel 的 L2、T01 的 L3 及現場資源首末讀回列 R2-C-028。 |
| 3 | Published 匯出及離線重播已做 | goodshepherd20 的十階段規劃均零操作、零待啟用鍵。原失敗與修正見下。表單與檢視 XML 獨立實機差分仍依 R2-C-023，construction、association 依 R2-C-001～003。 |
| 4 | 離線已做 | test-tenant 與 LINE 清理契約 101／101。本輪沒有真實 L2 教會可回收，現場一小時清理與鄰戶基線列 R2-C-028，手冊操作列 R2-B-036。 |
| 5 | 離線已做 | 就緒來源、Busy／Retry-After 及保留規則 15／15。測試站真實監控、排程與帳本仍待第二輪，見 R2-C-031 與 G5-4 原清冊。 |
| 6 | 移第二輪 | R2-A-031、R2-C-029。未執行轉正式，仍需 D12 書面核准。 |

### 步驟 3 的修正與複驗

原始證據 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\c-guard-1216-1153\replay-fault.txt`。依 12/14 核定，只將 CR-B-010 新建的 `new_memberinvite.new_codeprotected` 稽核由 false 補成 true。原始建立計畫、前後快照及讀回路徑與 SHA-256 見 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\c-guard-1216-1153\audit-proof.json`。全量比對沒有其他差異，Memo(4000)、ApplicationRequired、欄位 ID 不變。初次離線投影無法證明 26 個關聯項，隨後部署器直接驗證原批次 93／93，缺項與待啟用鍵均為零。

同輪匯出 `C:\ProgramData\SpeechMessage\evidence\gs2\solutions\2026-12-16\20261216-042348-5842761-c67749823b7144e6bdc38c04954a2c5b\receipt.json`，兩個方案及 metadata 均核對 SHA-256，後者為 `7AF95A2DF11976077AA4224B1BEDF6D9FEE18B8E8DDA22B2138E4F1E322A68CD`。以原部署器 G5ReplayChecklist 重播的計畫指紋見 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\c-guard-1216-1153\replay.json`。缺陷 `C:\ProgramData\SpeechMessage\lanes\gs2\彩排缺陷-M6.md` 的 M6-C-001 已重測。外部雙模型審查因供應商額度不足未完成。

## 歷史回合

2026-12-06 19:09 Asia/Taipei (UTC+08:00)｜只保存已執行的隔離重播與壓力案例，正式 M6 回合尚待。

| 腳本 | 先行回執 | 待執行 |
|---|---|---|
| 1 M2–M5 重跑 | M2 合成先行取證已合併。M3–M5 各有同功能具名案例。 | 依同版正式腳本逐步重跑，保留完整部署、資源首末及缺陷讀回。 |
| 2 負載與隔離 | 疊合 953367cc2 的 G5 重播 19／19、壓力 4／4。aacf7d3cb 的課程補證在含線 A G2-5 的隔離基底以真報名端點及合成資料端，二十教會建立 20 筆，重送原 ID，跨教會回 404、空本文，排空後歸零。 | A G2-5 及本包同版整合。L2 接真測試 D365、L3 接真 T01；限核定測試教會及測試身分。 |
| 3 D365 結構重播 | 離線合成十階段等值計畫零新增、零待啟用鍵。 | 以最後已發布 goodshepherd20 匯出重播。保留另外兩個複本的延期證據。 |
| 4 精確停用／回收、5 就緒／保留 | M2 兩教會合成回收有原正式主鍵模型；G5 壓力有排空後同 listener 可重綁的回執。 | 用同一次測試環境部署逐鍵清理，核對一小時窗口、旁證不變、busy 重試及保留排程。 |
| 6 轉正式 | 05 保留 G5-2 至第二輪。 | 依第二輪另行核准與驗收。 |

G5 壓力回執 C:/ProgramData/SpeechMessage/evidence/gs2/G5-0/combined-953367cc2/g5-stress.trx，SHA-256 778BEE81D5362BC506F91603A22D67C25349D7B95AF434FED31E8668F6E96017。課程壓力 Web 13／13，回執 C:/Users/Administrator/.codex/worktrees/gs2-r1-c-stress-courses/SpeechMessageProducts/TestResults/G5-1-Courses/g5-course-web-regression.trx，SHA-256 F612836C3227DEDEFD3AEFBCB081D0BCBBCBA5FD1BD29DC57C88F2B8026436BC。

## 實機待補

L2、L3、同版 M2–M5 與完整資源清場尚待。90 仍留原彩排狀態。

## 暫定

以同一回合代碼、原事件及正式清冊做本機壓力。外部雙模型審查因供應商額度不足未完成。

## 二十教會壓力回合複驗

2026-12-06 19:51 Asia/Taipei (UTC+08:00)｜隔離 4d89dfc8d 的 TwentyChurchesConcurrentTests Release 四項重跑全過。核對二十教會的跨教會隔離、資源回基線、每小時宮格上限及無效輸入封鎖。合成回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m6-stress-repeat-20261206/verification.json，SHA-256 B14A042ECA02DD70734D61858A34C29590F1EC52F6487EB26AFA89CD034AB5C3。正式 G5 合併、D365、LINE 及 M6 完整腳本仍待。

2026-12-07 11:57 Asia/Taipei (UTC+08:00)｜線 C 在 ad3804398 重跑二十合成教會的壓力四案，含隔離、資源排空、宮格預算與輸入拒絕，載於與 M3、M5 共用的 Web 定向 37／37。L2／L3、原回合逐鍵回收及 M2–M5 同輪重播仍依腳本等待同版正式前置。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/focused-scenarios.json，SHA-256 54082007C2DDCD2070F1CBD729EAA14746205DE45C992AAD32E77AF0386D87D1。

2026-12-07 12:04 Asia/Taipei (UTC+08:00)｜同一候選 ad3804398 再以 Gs2StressOffline 串行五輪，每輪五項，25／25，零失敗或略過。每輪含二十教會隔離、資源排空、宮格上限、輸入拒絕與三席課程原意圖及回補。五份獨立 TRX 摘要 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/m6-stress-five-laps.json，SHA-256 12EE45ADFEC91DD7093D179F664E0449BB519FA9DEA3DAD56D9741830AC8C846。

2026-12-07 17:10 Asia/Taipei (UTC+08:00)｜f19f12f5adcfe290c415f80bdbd06059d54928fb 複驗 M6 第 3–5 步。Web 54／54、例外診斷 8／8、結構順序與拒漂移重播 6／6；全部為離線證據。同版另跑 G5-1 壓力 4／4。測試站的核定／非核定直接來源及 CX-033 三值均已讀回。正式同輪一小時停用與清除、監控排程、已發布結構及 M6 整輪仍待。 [第 3–5 步回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/m6/verification.json>) · [G5-1 壓力回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g5-1/stress.trx>) · [測試站保留組態讀回](GS2-G5-4-測試站保留組態讀回.md)

2026-12-08 01:48 Asia/Taipei (UTC+08:00)｜第 2 步在整合 `1bfa2746b02397675b3d26433387f451c5d9787f` 重跑二十教會壓力與課程補驗，十輪共 50／50，逐輪排空、隔離與原報名名額均通過。本回合使用本機 loopback 與合成 SDK，M2–M5 同版完整重播、phase 13 已發布唯讀重播、L2／L3 與同輪清場仍待補。[十輪具名 TRX 索引](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/g5-1-stress-rehearsal-exact-1bfa-20261208-014801/verification.json>)（SHA-256 D7D8382DC67C21BFB01F62649C17F62B6E532A7D434FA1F2DCD157EB82A87290）。

2026-12-08 03:39 Asia/Taipei (UTC+08:00)｜M6 步驟 3 的必要來源已取得。以 goodshepherd20 正式已發布匯出核對十階段，零結構新增、零待建鍵。真 SDK 驗三表及匿名隔離，具名 4／4。M2–M5 同版重播、L2／L3 與整輪逐鍵清場尚待。[套用與獨立讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-resume-20261208-033521/phase13-resume-receipt.json>)（SHA-256 E45C1A00E45EACAE30364DFAA631C85B1BE047E676F158078831169F545BD624）。

2026-12-08 03:45 Asia/Taipei (UTC+08:00)｜整合程式 3ff22693e、報告提交 9c133d048。Web 壓力與課程 5／5。M2–M5 各組連同本組共 357／357，均通過且無略過。Phase 13 真已發布的十階段重播已補。M2–M5 的整輪業務清場與同回合 L2／L3 尚待。 [同版具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/m6-m2-m5-same-version-20261208-034442/readback.json>)（SHA-256 2B20E165311D472BE6C895EF253E295606963EA5DD178483CBA6B06F906F821D）。

## 第一輪模擬回合

2026-12-08 09:58 Asia/Taipei (UTC+08:00)｜M6 第一輪模擬完成，已執行步驟均無未修阻擋缺陷。步驟 1 同版 M2–M5 具名重播 357／357 已於 03:45 回執記錄，本日 M4／M5 可用離線向量另行重跑；步驟 2 G5-1 Gs2StressOffline 5／5，TRX SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/G5-1-M6-stress-20261208.trx，SHA-256 0C04E5D60BBB5EA7A61DBC121A51CBDA34D5AF202391FC217AFCC357DFF4AE0B；步驟 3 goodshepherd20 已發布結構十階段零新增、零待建鍵，具名 LiveGS2 4／4，回執見 03:39 記錄。步驟 4／5 的離線精確回收、監控保留與 busy 重試向量沿本報告 12/7 17:10 及同版回執已驗。

L2／L3 的 D365／T01 端到端實機、M2 原始資料歷史覆蓋、有效管理員指派、同輪逐鍵清場與資源基線尚無足夠權威來源，依 R2-C-014、017、018、028 保留第二輪；不把本地壓力向量當成實機證據。此為第一輪模擬結果，90 彩排表依 05 §4 記「待判定」，外部雙模型審查因供應商額度不足未完成。
2026-12-08 10:21 Asia/Taipei (UTC+08:00)｜新增並執行具名離線整合入口 Rehearsal_M2ToM5_AllSimulatedStepsPass。入口逐一串行調用既有案例：M2 Web 2／2，M3 Web 2／2，M4 Core 1／1、Web 1／1，M5 Core 26／26、Web 30／30；總計 62 通過、0 失敗、0 略過。總結 SHA-256 785F40B00CDDD90B039F7E680BB2FA325CB3B13CFE2441C28C03FC9B0E1CF2A6，六份逐案 TRX 與逐檔 SHA-256 保存在 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-102101`。此為完整離線合成案例回執，D365／T01／測試站實機與資源基線仍依 R2-C-028、030、031 待補。


## 第一輪模擬複驗

2026-12-08 10:35 Asia/Taipei (UTC+08:00)｜M6 第一輪模擬步驟已完成，沒有未修的阻擋缺陷。步驟 1 的 M2–M5 同版回放為 357／357，並於本日以具名整合入口重跑 62／62，零失敗及略過。步驟 2 以 Category=Gs2StressOffline 重跑 G5-1 壓力 5／5，TRX SHA-256 F3715BB4D0987179369B6A7FC0302729863CC849AE93F32B4A12800D25FFD23E。步驟 3 的 goodshepherd20 十階段已發布結構重播零新增、零待建鍵，LiveGS2 4／4，見 03:39 回執。步驟 4／5 僅以已記錄的離線精確清理、監控保留及 busy 重試向量驗證，沒有同輪實機資源清場。

M2–M5 本次重跑總結回執 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-103345/summary.md`，SHA-256 `45D00B545B8334B11282D2D34F784CCA52EDC8EF84FE3217236E0F707B946D9A`。完整 M6 TRX 與逐案 SHA-256 M2–M5 TRX 位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-103345/`。

L2／L3 的實機端到端、M2 原始資料歷史覆蓋、有效管理員指派、同輪逐鍵清場與權威資源基線依 R2-C-014、017、018、028 保留第二輪。此為第一輪模擬結果，90 彩排結果維持「待判定」，外部雙模型審查因供應商額度不足未完成。

2026-12-09 02:00 Asia/Taipei (UTC+08:00)｜依 02 §4 篩選守門 3／3 通過後，線 C 同版 M2–M5 離線彩排 62／62 通過、零失敗、零略過；具名入口摘要 SHA-256 `6B80F49665F1423CC15CD302BF3067AA01C83CCAA8FF2666CD955C4433D2F567`。再跑 `Category=Gs2StressOffline`，G5-1 全分類 5／5 通過，TRX SHA-256 `9BC37B5E871A77B577B0E1F6B481E6D57FAE5AA7B489E9AC2B3381833CCBF631`。本機模擬步驟無未修阻擋缺陷。M4 同一原請假案 F4／F9 時間軸、M5 測試站權威帳期與同輪資源、G5-1 L2／L3 和逐鍵清理分別維持 R2-C-030／031／028；手機及使用者最終判定在第二輪。90 彩排結果仍按 05 §4 記「待判定」，不記成通過。外部雙模型審查因供應商額度不足未完成。

2026-12-09 12:36 Asia/Taipei (UTC+08:00)｜M6 步驟 2 依 02 §4 篩選守門 3／3 後重跑 G5-1 `Gs2StressOffline`，5／5 通過、零失敗、零略過。TRX SHA-256 `0A43134C9A64DF4052FA159ECF474528CC8951A274DBA0817C8E194F203FC846`；守門輸出 SHA-256 `1E41265E2F31548F5FC83B858EA1493FD7CD54E7C234E7325A582EFE00ECB8AA`。本次僅更新離線證據，不改 M6 第一輪模擬結果的「待判定」狀態；L2／L3、M4／M5 權威實機與完整同輪資源讀回仍列第二輪待補。外部雙模型審查未完成。

2026-12-09 13:07 Asia/Taipei (UTC+08:00)｜M6 同版重基候選依 02 §4 全方案守門，32 份 TRX 共 15,982 項、15,940 通過、0 失敗、42 未執行；未執行項為 F12 6、G3 30、G4 5、G5 1，未列為通過。篩選守門 3／3、Release 建置 0 錯誤、檔案說明 3,246／0、編碼 25／0、進度頁 28／28、進度 JS 語法及 65 專案方案清單均通過。全方案 TRX 與雜湊索引在 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-rebase-d25b349-20261209/`；彙總 SHA-256 `F7EE4BF1007A2C4D14164F63C8718DE49A93430D6D692FE38D1C266AF842CD1F`。M6 仍是第一輪模擬「待判定」；實機、手機與外審不受本回執改變，外部雙模型審查未完成。

## 2026-12-12 共同啟動器離線案例複跑

2026-12-12 13:14 Asia/Taipei (UTC+08:00)｜線 C 使用共同啟動器逐一重跑 M2–M5 對應離線案例，不呼叫彩排腳本內的直接 dotnet test。19 份 TRX 共 183／183 通過、0 失敗、0 略過；M2 16、M3 54、M4 3、M5 110。總索引 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261212-final/summary-final.json，SHA-256 EA00AF7A3F675F001C9EF9F065BD917BAB8DF7A37586864EBF796CB409EE840B。六個預定專案／工作包測試組均由啟動器派送，另加 M2 MenuCleanup、M3 出席週報及奉獻正向向量。此輪只驗本機合成依賴。F12 首寫、D365／T01／帳期權威讀回、同輪資源首末與逐鍵清理仍缺，90 彩排狀態不改為通過；STOP-002 仍待處理，M2–M6 彩排結案未成立。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 21:35 Asia/Taipei (UTC+08:00)｜同一整合 SHA 的 M6 第一輪離線模擬補驗

Git SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2` 上，M2–M5 15 個篩選組 196／196 通過後，再追加 G5-1 二十教會併發與課程壓力案例 5／5。各項失敗 0、略過 0。G5-1 分項如下。

- g5-1-course-stress：1/1，失敗 0、略過 0。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-same-sha-20261215-2135\g5-1-course-stress\tests_net10.0_20261215213335.trx`，SHA-256 `0B0A5CA9560198AA224D8514C513EE1829946D97394CB46B2F90927A3EC429FD`。
- g5-1-twenty-churches：4/4，失敗 0、略過 0。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-same-sha-20261215-2135\g5-1-twenty-churches\tests_net10.0_20261215213342.trx`，SHA-256 `26F5FF04A2C017B7FC603B789D374559FE64F2E02ECCBC0194201232F469FBAE`。

M2–M5 彙總 JSON `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m2-m5-same-sha-20261215-2127\summary.json`，SHA-256 `4D58475B2D2A5BB2F894C5E128DB5044A7496CC60186396BDC1E12BC3FE1A5EC`。M6 壓力彙總 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-same-sha-20261215-2135\summary.json`，SHA-256 `0F2EF12883CC7CDEB78A22B2E8323D99E7DA6B677C68A5139C8B4E4B8F3A5CB2`。三席課程案例已包含在 M3 的 196 個測項內，因此兩份回執共 201 次執行，扣除重複案例後為 200 個不同測項，全部通過。

M6 的 goodshepherd20 結構依賴使用 2026-12-15 18:51 的既有唯讀 Published export，路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261215-104959-0080109-6b06a24e341a4d1ba772455bef751ea1\metadata.json`，SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。這是既有結構回讀，不是本 SHA 的測試站部署或本次 LiveGS2 回執。

本次完成 M6 可離線模擬部分。測試站部署後的同輪實際清理、T01/L2/L3、D365 活動讀回與 F12 首次註冊六項實機證據尚未完成，不能因此標第一輪結案。外部雙模型審查因供應商額度不足未完成。


2026-12-15 21:48 Asia/Taipei (UTC+08:00)｜在 M2–M5 同 SHA 離線回執及線 A 的 M5 同 SHA 回執到位後，於整合 SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2` 再跑 G5-1 模擬。共同安全入口 `Invoke-Gs2ProjectTest.ps1` 排除所有實機分類，課程競爭 1／1、二十教會併發與隔離 4／4，失敗 0、略過 0。此輪是離線重複確認，未連 D365、LINE、銀行或測試站。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-after-same-sha-reports-20261215\g5-1-course\tests_net10.0_20261215214821.trx` SHA-256 `7CE0D0559FD01F63C9B1EFE7EA0003EB0CCFEB9BAF19A33D3557E7A35D15167C`；TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-after-same-sha-reports-20261215\g5-1-twenty-churches\tests_net10.0_20261215214829.trx` SHA-256 `9934DAF0D991EE76986A0CE32AA7CFB8112642FF326A0E2348070E2BE7862120`。摘要 JSON `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\lane-c-m6-after-same-sha-reports-20261215\summary.json` SHA-256 `234BEBCC74D1C9425B056432393E94D2D239DE859BC5A5C8483EB0009D58CD5A`。本結果只補強同版模擬，測試站同輪清理、T01／L2／L3、F12 首次註冊六項證據仍未完成。


## 2026-12-15 23:23 Asia/Taipei (UTC+08:00)｜M6 最新 SHA 初步模擬

整合 SHA 260bf04b7e9d9b8181d7828bb95110bd71591365 上以共同安全入口執行 G5-1 TwentyChurchesConcurrentTests，4／4 通過、0 失敗、0 略過。TRX 絕對路徑 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m6-260bf04-20261215\tests_net10.0_20261215232337.trx，SHA-256 98AD3C50F488186AC263EEF41D73CC6E1569C25301F8B67D919FAA4FB0F583F1。測試僅用本機合成依賴，沒有連 D365、LINE 或銀行。

依使用者分工，M3／M4／M5 owner 報告須先更新同 SHA 回執後再做 M6。本次測試先於 owner 報告更新，因此僅列初步證據；待 A、B 完成各自報告後，線 C 會按序重跑 M6。第一輪仍進行中。


2026-12-15 23:28 Asia/Taipei (UTC+08:00)｜依完成的 M2–M5 同 SHA 報告重跑 M6

以同 SHA 260bf04b7e9d9b8181d7828bb95110bd71591365 透過共同安全入口重跑 G5-1 TwentyChurchesConcurrentTests，4／4 通過、0 失敗、0 略過。TRX 絕對路徑 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m6-260bf04-after-m2-m5-report-20261215\tests_net10.0_20261215232830.trx，SHA-256 9D0F753E5B090E718552D5D0D17F6C05E3BE3884DE45E46417A4858C370CA35D。此為本機離線合成壓力測試，不連 D365、LINE 或銀行。

這次在完整 M2–M5 同 SHA 報告後執行，次序符合線 C 可負責的離線模擬前置。M3／M4／M5 owner 報告仍待 A、B 原線補回。測試站部署後清理、L2／L3、T01 與同輪資源基線未完成，M6 仍屬模擬部分回執，不能標為最終驗收完成。

## 2026-12-16 00:02 Asia/Taipei (UTC+08:00)｜整合 SHA facfc4 同版 M6 補驗

同一整合 SHA facfc4dde29e0f351f09a905fd48398182c8e828 的 M2–M5 196／196 離線案例完成後，以共同安全入口執行 G5-1。課程三席競爭 1／1、二十教會隔離與資源回復 4／4，合計 5／5 通過、0 失敗、0 略過。summary D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/m6-facfc4-20261216/summary.json，SHA-256 B4E50F83A344B91BFEA285DAC9A75BA6FBF68D65D82258E3E0660E35B0CD4589；兩份 TRX 絕對路徑與雜湊見該索引。

這是離線模擬，非 D365／測試站實機驗收。L2／L3、T01、同輪資源首末與精確回收仍待補，手機及核定依 05 列第二輪。M6 保持第一輪模擬待判定，外部雙模型審查因供應商額度不足未完成。

## 2026-12-16 00:19 Asia/Taipei (UTC+08:00)｜更正 260bf04 的 M6 TRX 位置

校正上一節曾殘留的未展開變數，原始 TRX 完整路徑為 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\1.0.2.0.ImpletementGoodShepherd2.0.worktree\artifacts\test-results\m6-260bf04-after-m2-m5-report-20261215\tests_net10.0_20261215232830.trx`，SHA-256 `9D0F753E5B090E718552D5D0D17F6C05E3BE3884DE45E46417A4858C370CA35D`。檔案存在且實際雜湊相符；該結果仍是 260bf04 的離線模擬，不取代最新 facfc4 SHA 的 M6 5／5 回執。


## 2026-12-16 09:35 Asia/Taipei (UTC+08:00)｜M6 同版前置狀態對帳

目前整合遠端及共享工作樹均為 `fcea9ddffb3ddfa3399504faf186c3b454fd8375`，共享樹乾淨，結案整合鎖 `C:\ProgramData\SpeechMessage\locks\gs2-merge.lock` 依 12/16 裁示保留。M2 步驟 4、8、11 在 `4ccacc67a93df3c55a1bc7179c835c5a6c976f95` 的離線結果為 16／16；從該 SHA 到目前 HEAD 的差異僅為任務與狀態文件，未改測試或產品程式，因此原 M2 測試結果仍適用。

線 B 的 M3 最新 owner 報告仍以 `520f20402e8c23a81a2457548c52ab54d8bc940f` 為基底；09:28 的 Host 初始化失敗尚未取得 D365 lease，未讀寫業務資料，g280 與清理回讀仍待重跑。M4 尚無符合目前整合 SHA 的 owner 報告。故本輪尚不重跑或宣稱 M6 完成；先前 `facfc4` 的 5／5 是舊 SHA 歷史模擬。線 B 的 M3／M4 owner 報告整合並補齊後，才以該共同整合 SHA 依序重跑 M2–M5 及 M6。

M3 報告：`D:\Codex工作副本\gs2-lane-b\wp-reports\GS2-M3-彩排報告.md`。M4 報告：`D:\Codex工作副本\gs2-lane-b\wp-reports\GS2-M4-彩排報告.md`。

F12 仍缺獨立時鐘 writer／受控身分與高水位、可信 runtime evidence collector、專用 register／verify／rollback CLI，以及六項首次註冊實機證據與零殘留讀回；apply 維持關閉。外部雙模型審查因供應商額度不足未完成。


## 2026-12-16 09:40 Asia/Taipei (UTC+08:00)｜線 B M3 最新執行後的 M6 閘門更新

線 B 09:38 回報 M3 步驟 1 再跑仍在 webhook envelope 階段拒絕無效 Channel 識別，未呼叫簽到 handler，10 筆本輪合成 Contact 已刪除並讀回零殘留，資源計數前後皆為 0。g280 尚保留待成功後 cleanup；線 B 只重跑此失敗案例並改用合法數字 Channel。失敗 TRX：`D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-live-520f2040\m3-step-1-rerun3\tests_net10.0_20261216093809.trx`，SHA-256 `8B791BF1128A3AD0C88F890ACDE44FBE6BD4CE7E95E86C8CCBB31E480B2BB18`；精確清理讀回：`C:\ProgramData\SpeechMessage\evidence\gs2\M3\attendance-live-e2ed3a4c798f40f9bb968d10425470ec\readback.json`。完整 owner 報告：`D:\Codex工作副本\gs2-lane-b\wp-reports\GS2-M3-彩排報告.md`。

該失敗不構成 M3 完成，M4 同一整合 SHA owner 報告仍未到齊；整合 SHA `fcea9ddffb3ddfa3399504faf186c3b454fd8375` 的 M6 依舊待辦，未把舊 SHA 5／5 誤列為本輪結果。


## 2026-12-16 09:50 Asia/Taipei (UTC+08:00)｜線 A 彩排進度整合後 M6／M3 前置更新

本次整合 SHA `92f2a1a42250af3cb07a1346cd323fb3d239d96c` 含線 A 彩排資料頁與測試；M2 工作包程式未變，M2 步驟 4／8／11 的 16／16 離線回執仍是先前具名 SHA `4ccacc67a93df3c55a1bc7179c835c5a6c976f95`。本 SHA 的 M2–M5 整輪及 M6 尚未重跑。

線 B 09:50 更新 M3 步驟 1：09:41:11 完整 Host LiveGS2 建立並讀回 10 個 g280 合成 Contact，正式簽到寫 10 筆、重送 2 次；正式 `IAttendanceQuery.ReadWeekAsync` 沒讀回本輪 10 筆，測項失敗。失敗後以 deterministic 週列鍵精確清理，週列刪除 0、Contact 刪除 10，cleanup readback 通過，4 項資源指標首末皆 0。g280 租戶仍保留，線 B 的 D365 寫入窗口截至 09:50 仍開啟。

該回合執行基底是 `520f20402e8c23a81a2457548c52ab54d8bc940f`，並非本整合 SHA。TRX：`D:\Codex工作副本\gs2-lane-b\artifacts\gs2\m3m4-live-520f2040\m3-step-1-rerun4\tests_net10.0_20261216094112.trx`，SHA-256 `F310C47102A0C180F133EE84B7665B0E8CB6F72C986E6665AFFFC9F6CA70C5F4`。讀回：`C:\ProgramData\SpeechMessage\evidence\gs2\M3\attendance-live-1cf233a06b114f10a7b7f9ba9e2fcce7\readback.json`，SHA-256 `E41EF9D925AFFC2B9F8A14CC58B91BF9CB623EF874AA7DEF94027AE2099378C2`。owner 報告：`D:\Codex工作副本\gs2-lane-b\wp-reports\GS2-M3-彩排報告.md`。M3 尚未完成，M4 尚未開始／未提供本 SHA owner 報告，因此仍不啟動 M6 結案回合。
