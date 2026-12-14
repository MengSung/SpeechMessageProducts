# 線 A 第一輪補做本地審查

## 2026-12-08 22:53 本地續行

- Web.Tests Release 全套 2,345／2,345 通過，G3-2 `FullyQualifiedName~Venue` 10／10，G4-2 Program組合根解析 1／1，G4-2 暫行 adapter 3／3。
- GS-D8 parser Release net10.0、net48 各 8／8；Core Leave 全套兩個目標各 32／32 的既有回執與本輪 parser 改動相符。
- `check_file_documentation.py` 檢查 3,256 檔，零失敗；11 個變更 C# 檔 UTF-8 無 BOM、CRLF、末尾 CRLF；`git diff --check` 通過。
- G2-6 回跳仍缺 CR-A-010 原教會／意圖唯一讀取與 F8 同交易能力。G1-5 邀請兌換與綁定仍缺同一交易入口。G3-2 adapter 已有離線候選但 CR-A-011 欄位及 F8／F9 原子守門未讀回，未接可寫 DI。G4-1 的本人帳單、虛擬帳號及聯絡人管理 adapter fail closed。G4-2 新增四介面 12 方法的契約拒絕 adapter並完成 goodshepherd20 DI 解析，並非生產資料端。G3-4 只有 GS-D8 parser，七個差勤實體的本輪發布讀回欠缺。
- 外部雙模型審查因供應商額度不足未完成，依使用者指示未呼叫 Gemini、Claude、`codeagent-wrapper` 或外部審查執行器。本輪未連 D365、LINE 或銀行，未部署、未執行 LiveGS2、未查詢或重建未知付款原單。
- 第一輪仍為進行中。整合工作樹有線 B 未提交內容，未合併或推送整合分支。

2026-12-08 19:00 Asia/Taipei (UTC+08:00)

## 本次範圍

- 共用 F4 新增 `IScheduledJobExecutionScopeValidator`，既有 `IScheduledJobScopeValidator` 呼叫契約保留。
- dispatcher 只在驗證器明確實作新介面時傳遞單次工作鍵與本文。
- G4-2 僅在核定測試組織、測試租戶、固定 `trial-retention-cleanup`、本文原試用 GUID 與 JobKey 業務鍵一致時，允許「保留中」。
- 原試用世代、期限及資源清理仍由後續權威處理器驗證。

## 本地驗證

- G4-2 `ScheduledJobScopeValidatorTests` Release 47／47 通過。
- `SpeechMessage.Scheduling.Tests` 排除需 D365 鎖的 Live 案例後 Release 69／69 通過。
- Web.Tests Release 2,305／2,305 通過。
- `check_file_documentation.py` 檢查 3,244 檔案，零失敗。
- 四個修改的 C# 檔案均為 UTF-8 無 BOM、CRLF 且以 CRLF 結尾。
- `git diff --check` 通過。

## 審查限制

外部雙模型審查因供應商額度不足未完成。依使用者指示未呼叫 Gemini、Claude、`codeagent-wrapper` 或雙模型執行器，不能將本地檢查標示為外部審查通過。

共用 F4 Live 測試因 `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock` 不存在而未執行。未建立鎖，未連 D365，未執行 F12 清理、銀行或 LINE 操作。整合候選尚未合併。

## 2026-12-08 補做候選更新

2026-12-08 20:52 Asia/Taipei (UTC+08:00)

完整 Web.Tests Release 2,334／2,334 通過；`python tools/RepoQuality/check_file_documentation.py` 檢查 3,252 檔、零失敗；目前變更的 C# 檔均通過 UTF-8 無 BOM、CRLF、末尾 CRLF 位元組檢查，`git diff --check` 通過。

G1-5、G2-6、G3-2、G4-1 已完成各自可離線驗證的子範圍，完整工作包仍未完成。G2-6 尚缺 F10 callback 到奉獻原單的可信唯一派送及持久資料端。G1-5 F3 RowVersion 首項 CAS 的更新管線影響及跨程序互斥待線 C 確認。G3-2 欄鍵發布讀回、F9／F8 同交易 authority 與組合註冊未完成。G4-1 目前只有帳務聯絡人唯讀投影，完整帳期、授權、outbox、F4/F5 fences 未完成。外部雙模型審查因供應商額度不足未完成，依使用者指示未呼叫任何外部模型或其執行器。

整合工作樹目前有線 B 未提交來源及稽核任務修改，未合併或推送整合分支。線 A 分支已推送且本機／遠端同為 `e5f7a4fc7e2d81a00a12507199a220e9d8b8713a`，整合遠端為 `b9b14090e`。第一輪狀態維持進行中。

2026-12-12 16:48 Asia/Taipei (UTC+08:00)｜G3-2 核對 CR-A-011 查閱欄稽核與待處理狀態，五案重現後定向 18／18。完整發布及 LiveGS2 待補。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 17:23 Asia/Taipei (UTC+08:00)｜G4-2 結構核對

依線 C goodshepherd.phase12-lifecycle-persistence.schema.json（Git blob 36578c2e67082d316fba5bf1fa313f0ac78c82ab）核對目的頻道與宮格、換版操作鍵、排程雙鍵及五態、異常教會複合鍵與文字狀態。安全入口先重現完整候選被拒，再驗 D365TrialLifecycleStoreTests 47／47。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/contract-20261212-1715/green/tests_net10.0_20261212172209.trx，SHA-256 A80F69913AE53BEDBAE832BF9D754F66C296445DCC074496162C04EFC86962D5。待補正式資料列讀寫、CR-A-015 發布與 LiveGS2。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 17:35 Asia/Taipei (UTC+08:00)｜G1-3 與 G4-2 試用世代

【暫定】首次試用世代取正整數 1，依 CR-A-015 固定 19 位，與期限、帳戶版本條件更新和唯一事件同交易。既有世代或期限拒絕重新初始化，重播只認原世代，直接付款獨立。安全入口 D365ActivationLifecycleStoreTests 修正前 6 失敗，修正後 11／11，含租約釋放。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/generation-20261212-1732/green/tests_net10.0_20261212173524.trx，SHA-256 D282D7D4B148381E9B529D4C31D7BC4C05216B934E3BF84F06756C9A05624D03。實機待補（資料端未接）。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 18:18 Asia/Taipei (UTC+08:00)｜CR-A-015 候選欄型對齊

依 2026-12-11 已核定規則，phase 12 CR-A-015 的 account 世代、四類旁表 generation 與 claim／cleanup／menu-swap fence 共 9 欄改為 String(19) 左補零十進位表示。schema loader 不再允許自訂 BigInt；metadata planner 以型別及長度比對，平台 versionnumber 的唯讀 BigInt 投影保留。此候選仍須 goodshepherd20 新鮮 Published readback，沒有 apply 或資料列寫入授權。

線 C 安全測試入口 Release 定向：G4LifecyclePersistenceTests 10／10，TRX SHA-256 4C1BAE15D219F9691C346E80A192C76C2A66885B3893746B94777EDDF01CA0E9；SchemaMetadataTests 22／22，含 versionnumber BigInt 相容斷言，TRX SHA-256 E76BA339149460AFE5480B5A455CD135842934F0A16D87A8B48D07C623B0F1D2。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 18:43 Asia/Taipei (UTC+08:00)｜CR-A-015 String(19) 全方案守門

Release 方案建置 0 警告／0 錯誤；線 C 安全入口逐一執行 27 個測試專案，32 份 TRX，16,658 通過、42 略過、0 失敗。42 略過全數為 Deployment.Tests 明確列為未執行的測試。逐 TRX SHA-256 與完整計數見 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/string19-20261212/full-gate/summary.json，摘要 SHA-256 671A65454CD7F3BC4E1EE144690758CADFCC41DA9EA6907C3D0756F09B06BD49。文件說明檢查 3,384 檔、零失敗。

此結果只驗證本機候選與合成測試，不是 goodshepherd20 Published readback。CR-A-015 未由線 C 完成發布讀回前，四個 G4-2 D365 authority 維持 fail closed，尚無 D365 LiveGS2。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 19:12 Asia/Taipei (UTC+08:00)｜合成月額度 CAS 競爭修正

線 B 的安全入口重驗指出 ReserveAsync_TwoEventsCompetingForMonthFence_OnlyOneTransactionCommits 曾觀察到兩個合成交易都提交，原回執 TRX SHA-256 6CDB0CA14C3BBC584708696A3FB68C166FC73A58452B38DBAC527D9BE98D204D。根因是 Scenario.Apply 的 RowVersion 比對與集合更新未以同步原語形成單一原子操作，測試替身不符合要模擬的 Dataverse CAS 契約。已用案例私有 transaction gate 包住 compare-and-apply，沒有改動產品 adapter。線 C 安全入口定向該案例連續 20／20 通過；回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-3/cas-fixture-20261212/repeated/summary.json，SHA-256 B58DB7D68C88007B001CBBFDBE2F7D8206B7F409F4A17B5777B1937185AAB773。

修正後 Release 全方案 27 專案、32 TRX，16,658 通過／42 略過／0 失敗；建置 67 個既有警告、0 錯誤。逐 TRX 證據見 C:/ProgramData/SpeechMessage/evidence/gs2/G4-3/cas-fixture-20261212/full-gate/summary.json，SHA-256 9F660760FEE86A22C3F91E713ABDF5038B15E7BA21A6E8EA68AD07B8D50BABC4。外部雙模型審查因供應商額度不足未完成。
## 2026-12-12 20:14 Asia/Taipei (UTC+08:00) G3-4 GS-D8 v2 本地審查

- parser 僅接受固定 GS-D8 v1／v2 provenance，遞迴拒絕重複 JSON 欄名；v2 row 必須為版本 2、new_isemployee=true 範本條件、provisional 且要求教會確認。額度數值只作原文持久化，未進入計算或選項。
- D365 adapter 仍要求 F8、測試組織、同教會 scope、Published metadata 及 Active alternate key，既有同鍵內容只讀比較，不覆寫；交易回覆遺失按原鍵讀回。測試替身驗證九筆同交易、原鍵恢復及 F8 拒絕零租約。
- 線 C 安全入口定向結果為 Core net10.0 9／9、net48 9／9、Web adapter 5／5。文件守門 3,383／0，`git diff --check` 通過，C# UTF-8 無 BOM／CRLF／末尾 CRLF 通過。
- 外部雙模型審查因供應商額度不足未完成。依使用者指示未呼叫 Gemini、Claude、codeagent-wrapper 或 dual-model runner，未標記為通過。
- 未執行 D365／銀行／LINE、種子寫入或 LiveGS2。CR-A-012／016 欄鍵與同交易證據仍未讀回，不能標示已接 D365。
## 2026-12-12 20:31 Asia/Taipei (UTC+08:00) 線 C parser 對齊複驗

- Core parser 與 Core 測試已對齊線 C `82f8d82ac` 的已提交版本，避免兩線以不同 v2 規則白名單維護同一來源。暫定 GS-D8 列不會呼叫持久權威。
- Core net10.0／net48 各 9／9，Web D365 adapter 合成交易 5／5。文件檢查 3,383／0，差異格式檢查通過，C# 編碼與 CRLF 通過。
- 這只驗證 parser 及合成 adapter，不代表 D365 Published 讀回、資料列寫入或 LiveGS2。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型或 runner。

2026-12-13 08:03 Asia/Taipei (UTC+08:00)｜G4-1 c4416e7ad 在 goodshepherd20 的 F12 g201 通過 LiveGS2 唯讀 1／1，八項產品結構檢查及未知扣款檢視均相符。帳務權威 52／52、排程 7／7。開帳寫入、並行重送、清理、F10、已知拒絕與 F4／F5 端到端仍待驗。外部雙模型審查因供應商額度不足未完成。

07:58 初測在帳期到期欄位失敗。已對齊選填 UserLocal 到期欄，新開帳與業務讀回仍要求有效日期。排程依 Failed、次數與租約核對耗盡。異常收據依 50／50／400 欄長與三態驗證，缺已知拒絕選項。08:03 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213080331.trx，SHA-256 C9AE2D757D9864B6F6926829B0CE11D225C8B1ABC6911D8684D1B259BD423512。只讀取教會旗標、結構與系統檢視定義。

2026-12-13 08:28 Asia/Taipei (UTC+08:00)｜G4-1 20ff7f872 在 goodshepherd20 的 g201 通過 LiveGS2 2／2，帳期建立 1、重送 1、清理 1、殘留 0、銀行請求 0，八表與檢視通過。F10 原單、拒絕與組合離線通過，銀行與 F4／F5 端到端待驗。
原帳期 82e9e994-2941-375b-90ce-1cea0d50a0ff。改變人數重送保留首次快照，依原教會、主鍵、隨機方案、初始版次與狀態核對後以 RowVersion 條件清理。TRX C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213082818.trx，SHA-256 62A05D6DE7D1E201626C0B6836A1CCA5F26D1F2239C5B3A930AD37141312F291。
離線 BillingCallbackGateTests 雙目標各 10／10、BillingTimelineTests 各 18／18、原付款列拒絕 2／2、原單查詢 4／4、組合 1／1。明確拒絕仍須驗簽、原單、已知拒絕碼與金額相符。成功缺幣別維持未知。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:45 Asia/Taipei (UTC+08:00)｜G4-1 620cb410c、21230fb11、695ce74f6 補上原虛擬帳號與補繳傳輸起訖核對。帳務權威 58／58、組合 1／1、拒絕 2／2、缺開始時間 1／1 分次通過。08:41 goodshepherd20 LiveGS2 唯讀 1／1，D5 意圖與銀行端到端待驗。 08:34 唯讀 TRX SHA-256 7496B2DBBFCC0AF988DE8BBDF2F8617139EA75BCBC13CC28233721DA4B76C2A2。新增 new_attemptedon 核對後，08:41 唯讀 TRX SHA-256 2CC3FB8BFFA051CE51FFD4FCA4DF5F44A6BE90D6E84718F41EA2306B04271295。開帳重送及精確清理沿用 08:28 回執。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:54 Asia/Taipei (UTC+08:00)｜G4-1 082a7da9c 新增 D5 帳期 CAS 與首次意圖同交易。未開帳拒絕、提交失聯重播與原鍵讀回合成案例通過。帳務權威 61／61，時間軸 net10.0、net48 各 18／18。D5 實機、D8／D11 重試與 D12 欠費仍待驗。 舊資料只有第二次序號時不猜 D8 或 D11，保留查單並禁止再次扣款。回執 G4-1/a-20261213/offline 下 tests_net10.0_20261213085230.trx、tests_net10.0_20261213085249.trx、tests_net48_20261213085252.trx。文件 3,385 檔通過。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:16 Asia/Taipei (UTC+08:00)｜G4-1 bf01d0a37、b7df494c0、14d69e411。g201 欠費唯讀 1／1，D5 已開帳測試快照首次意圖 1、重播 1、清理 2、殘留 0、銀行請求 0。D12 三列版本核對與部分清償離線驗證，帳務權威 73／73、時間軸雙目標各 18／18。D8／D11、D12 寫入與銀行驗收仍待驗。

goodshepherd20 的 F12 g201 使用 2098-10 測試快照，帳期 c2a6d397-38ea-8458-a45a-5466d32a97cb，首次意圖 bd7ba7c8-f069-2653-a60b-d22f6b65ad7e。09:15 LiveGS2 1／1，兩列均按 RowVersion 同交易回收。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213091517.trx，SHA-256 3222C13C20B958E426E3316FCB0FC929078876CEE39D05B9DAF4CDA81F70C835。08:59 同目錄 tests_net10.0_20261213085936.trx，SHA-256 FBC24A7246E14FEB9329AED603AA905AFA60FEA6F7DFC307D90824F8FAA42EF2。

D12 的合成故障涵蓋傳輸未結束、試用升格、帳戶及帳期讀回漂移。部分清償仍用帳戶版本控制，欠費與暫停僅可查證及清償原單。offline 回執尾碼 091018、090845、090847。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:31 Asia/Taipei (UTC+08:00)｜G4-1 22006aa01、5c139e740。D8／D11 同原單再試時槽與拒絕歷史、差異收據及雙列版本核對離線 87／87。CR-A-019 併下次預檢，D8／D11、D12 寫入與銀行驗收待驗。

安全入口回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/offline/tests_net10.0_20261213093056.trx，SHA-256 711AC53CEF58F985E0B68A15A92ED6CB7712A0D8E38F4877468B2BC295B0781E。先前 09:26 合成重播把舊拒絕帶到新意圖，已按 Core 更正為未知。測試涵蓋跨案歷史、傳輸未關、缺欄、回覆遺失、異教會收據及查詢錯誤。兩列以同次 SDK 交易的 RowVersion 核對，歷史上限兩筆，SDK 物件限於原租約。未呼叫銀行。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:37 Asia/Taipei (UTC+08:00)｜G4-1 7b75ab8d1，goodshepherd20 g201 同帳期競爭 LiveGS2 1／1。兩個寫入者、建立 1、重複鍵 1、重播 1、清理 1、殘留 0、銀行請求 0。

2098-09 測試帳期 fc05c89b-6344-1557-80ed-8454185e104b。兩個租約讀空後同時提交，僅接受明確重複鍵，租約結束後查回原快照並核對隨機標記及版本。C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213093720.trx，SHA-256 658BBF9EA695627142FB83DF8306DA5AD306C90B20B5BC2496C8FCF110BBCD3B。D1 收件人授權、D8／D11、D12、銀行及 F4／F5 端到端仍待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:44 Asia/Taipei (UTC+08:00)｜G4-4 1b31c2dc2，單次來源動作核對共同世代、名額與逐教會額度，離線 14／14。待 CR-A-017 快照表、來源動作、F8 與 LiveGS2，進行中。

【暫定】CR-A-017 共同來源，併下次預檢。goodshepherd20 唯讀 new_GS2ReadDashboardSources 接受 PlatformId、DataBindingId 標準小寫 D 字串，執行端須驗平台權限、組織與現行綁定，在同一一致性邊界核對已預扣額度及可用名額。回傳 OrganizationId、PlatformId、DataBindingId 同格式，Generation 正數 D19，CapturedAtUtc UTC DateTime，Complete Boolean，SlotCount、QuotaCount Int32，Slots、Quotas 為完整未分頁 EntityCollection，分別限 1000 個可用 new_channelslot 原主鍵、20000 個 account 原主鍵含 Remaining 非負 D19。缺任一組或有重複主鍵即拒絕。

安全入口 D365DashboardDataAuthorityTests，取消與錯誤均歸還租約，未連線。C:/ProgramData/SpeechMessage/evidence/gs2/G4-4/a-20261213/offline/tests_net10.0_20261213094354.trx，SHA-256 BC1A09CF08B2FC796B2D8BA84C913B1D6D4C9FA4DE2F17EB31814A7BA88C0816。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:51 Asia/Taipei (UTC+08:00)｜G1-3 86a528240，沙箱三情境的 D365 讀回案例各列出一項，離線 9／9。缺當輪 F12 清冊與 JesusTest 設定，新單拒絕與取消待驗，成功待幣別證明。

ActivationSandboxReadbackTests.cs 的 Activation_SandboxSuccess、Activation_SandboxFailure、Activation_SandboxCancel 依序用安全入口 -Live -ReadbackOnly -Organization goodshepherd20 及單一 -WorkPackage G1-3-Success、G1-3-Failure 或 G1-3-Cancel。本輪只用 -ListTests。這三案負責新單完成後的持久列核對，另須同輪銀行驗簽、頁面訊息與清理回執。未操作銀行或 D365。原未知單保持未知。

持 G1-3 測試鎖，依當輪清冊設定 GS2_G1_3_SANDBOX_{SUCCESS、FAILURE 或 CANCEL}_ 加 CODE、ACCOUNT、INTENT、AMOUNT、STARTED_UTC（UTC 秒精度，末尾 Z），拒絕另帶 STATUS、DECLINE。僅限本輪直接付款。讀回兩個替代鍵與主鍵的版本、查單時間及診斷。現有 §8.4 原單查詢僅映射已確認取消及有明示幣別的成功。拒絕須另有已驗簽的明確拒絕碼與關聯依據，不能自行推定。

安全入口 ActivationSandboxReceiptTests，C:/ProgramData/SpeechMessage/evidence/gs2/G1-3/a-20261213/offline/tests_net10.0_20261213095041.trx，SHA-256 67413EC6ACA8385B35225D8DEBF0BFAE78DBD705041B3DC806558E7DF8D2755F。外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 09:50 Asia/Taipei (UTC+08:00)｜本輪本地檢查
- G4-3 LiveGS2 自建本月額度、正式預扣重播讀回及兩表精確清理通過 1／1；D365 9.1 拒絕 TopCount 20001 後 adapter 已改主鍵分頁並增加 5,001 筆離線回歸測試。
- G3-4 同表 ExecuteTransaction 1,000 成功且清理零殘留，1,001 與 1,116 遭拒且零殘留。跨表終關仍待核定方案，未把容量測試宣稱為完整流程通過。
- G1-2 正式申請核驗欄位 LiveGS2 1／1，舊 RowVersion 重送拒絕及清理回零。
- G4-2 Published gate LiveGS2 1／1 fail closed。G4-4 唯讀 LiveGS2 1／1 回傳探測 scope 無快照；未核定平台範圍，故不計自有資料閉環。
- 文件整體說明檢查及 git diff --check 無報告錯誤。外部雙模型審查因供應商額度不足未完成，依使用者指示未呼叫外部模型，未標記審查通過。


## 2026-12-14 14:08 Asia/Taipei (UTC+08:00)｜領件列驗證與更正

先前只斷言契約例外，無法區分結構拒絕與交易權威缺件。撤回 12:43 結構通過的推論。獨立 SDK 讀回五張旁表八把 Active 鍵，改按實際欄序精確核對。離線 74／74、結構 1／1、g201 自有領件列 1／1。D365TrialLifecycleStore.PersistClaimRow 使用本輪合成世代與雙鍵，建立 1、重播 1、原鍵讀回 1、CAS 刪除 1、殘留 0。未改帳戶，銀行請求 0。此方法目前僅由驗收呼叫，四個業務介面仍拒絕，其他旁表未驗，不升級狀態。外部雙模型審查因供應商額度不足未完成。
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g42-keys-claim-1214\tests_net10.0_20261214140706.trx SHA-256 3D78143306FD9F5A69A2DCE4CA15255C988FE7467FCD915581EBA1B0E2D35466
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g42-keys-offline-1214\tests_net10.0_20261214140556.trx SHA-256 D46267641D09BCFE60CF72B3FB234E2090141BC2F207C4BD562587B9A8CF724D
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g42-keys-schema-1214\tests_net10.0_20261214140640.trx SHA-256 26135245B317ADB786C3C874C58EA7258CDE5912109FA10B8199B84A1FB337B7

2026-12-14 19:35 Asia/Taipei (UTC+08:00)｜G3-4 CR-A-016 同一筆 F4 新增列保留主鍵、操作鍵、Lookup 與本文，兩個子事件分開追蹤。366 帳本＋366 F4＋14 範圍＋案件 CAS、收據、稽核、F5 各一＝750。另有 0 至 32 筆附件關閉 CAS，最多 782。合成案例 5／5，固定操作採模擬，未驗 751 末端回滾。D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\merged-leave-1214\tests_net10.0_20261214193418.trx。Published 十二欄已讀回，仍缺 new_leavescopefence 及 new_eventkind 100000003～100000005，維持進行中。D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261214-103936-3052677-f8ac7630ba6249a9bf864c9883a7c0c1\metadata.json。外部雙模型審查因供應商額度不足未完成。
2026-12-14 20:54 Asia/Taipei (UTC+08:00)｜G4-2 a197c6a0642b6029f4f8dea17201356e4b208445 已推線 A 並讀回，尚未整合。清理與換版異常原鍵保存、回覆遺失重播及失權拒絕，離線 76／76。回執 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\incident-1214-green\tests_net10.0_20261214205255.trx。文件 3453／0、編碼 4／0。其餘十方法及實機未完成，實機待補（資料端未接）。外部雙模型審查因供應商額度不足未完成。
2026-12-14 21:04 Asia/Taipei (UTC+08:00)｜G1-5 正式 D365AdminBindingStore 在 goodshepherd20／g201 自有表 LiveGS2 Debug 1／1。原事件重播版本不變、異事件拒絕，四列精確清理零殘留。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-20261214210449/tests_net10.0_20261214210459.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G1-5/binding-157e1112a6c14273850b9b374bc49c4a/readback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G1-5/binding-157e1112a6c14273850b9b374bc49c4a/cleanup.json。手機簽收、F12 父交易與跨包權威另驗。外部雙模型審查因供應商額度不足未完成。
2026-12-14 21:07 Asia/Taipei (UTC+08:00)｜G1-5 實機待補（已接 D365）。首次 Release 在發碼前檢查 Contact 鍵失敗，未建立業務列。回執 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-20261214210320/tests_net10.0_20261214210325.trx。1b5e0bb4c 調整 SDK 要求為 Entity 與 Attributes，保留原 Active 鍵及稽核斷言。離線 10／10，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-key-1214/tests_net10.0_20261214210420.trx。只重跑失敗案例，兩次均依安全入口取得並釋放共用鎖、公告窗口。進度單檔 4c28abaad 已快轉整合 0657f85da4c2a2be2c45db7c34c8dd3f174cb205 並讀回遠端。程式待整合。
2026-12-14 21:18 Asia/Taipei (UTC+08:00)｜G4-2 實機待補（資料端未接）。首次 Release 發現 g201 試用世代缺值，建立前拒絕，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g42-incident-20261214211619/tests_net10.0_20261214211626.trx。bc70cd6ee 只對原空值以 RowVersion 和本輪合成清理工作同交易暫填。Debug LiveGS2 1／1，正式 RecordCleanupFailureAsync 新增異常、原鍵重播兩列版本不變，同交易刪除兩列並還原原空值，零殘留。回執 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g42-incident-20261214211817/tests_net10.0_20261214211827.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/incident-539f80657ef346afa24637df9d74c38b/readback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/incident-539f80657ef346afa24637df9d74c38b/cleanup.json。無銀行及 LINE 呼叫。尚缺維護、保留、換版與清理完整業務路徑，未改已接。外部雙模型審查因供應商額度不足未完成。
2026-12-14 21:21 Asia/Taipei (UTC+08:00)｜G3-4 實機待補（資料端未接）。雙投遞局部更新與逾期對帳 Debug 2／2，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/projection-delivery-1214-v2/tests_net10.0_20261214210157.trx。離線核對 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/d365/goodshepherd20/20261214-131854-5946221-695d2b43a2994f219663732ef8bae653/after-metadata.json，new_leavescopefence 已見 Active 鍵。96 項欄鍵投影比對中 new_eventkind 缺 100000003～005，未以停班調整取代通知。比對只核鍵欄集合，SDK 原序及關聯需另驗。回執 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/f7d605f4b/g34-published-compare.json。尚缺 750／751 同交易、精確清理與消費端實機。外部雙模型審查因供應商額度不足未完成。

2026-12-14 21:29 Asia/Taipei (UTC+08:00)｜G3-4 實機待補（資料端未接）。1e7836885 使用正式受限交易入口與隔離範圍鍵。Debug LiveGS2 1／1，建立並條件更新 14 列，最後一筆舊版使整批回滾，逐鍵版本與內容未變，精確清理 14、殘留 0。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-fence-20261214212334/tests_net10.0_20261214212338.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-e2940dfdafa6479bbc24170e8d92e1f4/intent.json，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-e2940dfdafa6479bbc24170e8d92e1f4/rollback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-e2940dfdafa6479bbc24170e8d92e1f4/cleanup.json。90bc225bb 依 SDK 八鍵唯讀 1／1 修正 F9、寄件匣、範圍鍵欄序，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-keyorder-1214/tests_net10.0_20261214212636.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/key-order-ab6c964f1da44a80b72f8edf9890f20f.json，離線原序通過與逆序拒絕 3／3，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-exact-order-1214/tests_net10.0_20261214212730.trx。完整 750／751 未執行，尚缺事件選項與正式終關實機。外部雙模型審查因供應商額度不足未完成。

2026-12-14 21:47 Asia/Taipei (UTC+08:00)｜G4-2 4fd8211ae、bd09038a4 線 A 遠端已核對，未合併。讀取原占用核對世代、雙向名額、試用原單及商戶並再驗四列版本。新試用才於建立時保存原商戶及初始世代，禁止回填歷史單。缺 CR-A-020 或 Host 商戶設定會拒絕新建，未開放測試站。Release 離線原意圖 24／24 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/intent-profile-1214/tests_net10.0_20261214214303.trx，維護閘道 14／14 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/profile-1214/SinopacTrialMaintenanceGatewayTests/tests_net10.0_20261214214322.trx，原占用 12／12 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/profile-1214/PendingTrial_OnlyReturnsOriginalBoundIntent/tests_net10.0_20261214214325.trx。文件 3459／0、編碼 7／0。CR-A-021 補排程種類與租約，依 C:/ProgramData/SpeechMessage/lanes/gs2/D365變更單.md 下批預檢。未連銀行、無 D365 寫入。外部雙模型審查因供應商額度不足未完成。

2026-12-14 22:09 Asia/Taipei (UTC+08:00)｜G3-4 實機待補（已接 D365）。bd7357fdb 正式帳本、雙投遞組裝與受限交易入口，goodshepherd20 g201 合成 366 日 LiveGS2 1／1。751 項末筆衝突、386 筆前置版本不變、新增 0。750 項單次提交更新 15、新增 735（帳本 366、派送 367、F9 收據及稽核各 1），清理 1121、殘留 0。跨包 F8／F9、F4／F5 派送及手機依 R2-A-022／024 續驗。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-shape-20261214220623/annual-compare.json，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-annual-20261214220756/tests_net10.0_20261214220936.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-3128e8e882de401eb4dd750bb513f07e/intent.json，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-3128e8e882de401eb4dd750bb513f07e/rollback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-3128e8e882de401eb4dd750bb513f07e/readback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G3-4/GS2A-3128e8e882de401eb4dd750bb513f07e/cleanup.json。重基後程式 abf315fc1。實機僅使用合成前置與本包交易，未驗真實 F9 簽章、跨包 F4／F5 派送或 32 附件上限。外部雙模型審查因供應商額度不足未完成。

2026-12-14 22:12 Asia/Taipei (UTC+08:00)｜G4-2 實機待補（資料端未接）。e0d15bb30、7d343d77a、d9b94699d 已推線 A。既有占用重播需雙鍵核對原工作，未知結果以五列版本條件及同筆異常保存，拒絕覆寫處理中租約。銀行回應缺幣別不採報價填入，含請款或取消訊號與拒絕相矛盾時維持未知。Release 定向試用資料端 101／101，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/reconcile-20261214220024/tests_net10.0_20261214220036.trx，閘道 19／19，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/currency-20261214215551/SinopacTrialMaintenanceGatewayTests/tests_net10.0_20261214215611.trx，Core 各 25／25，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/currency-20261214215611/TrialLifecycleTests/tests_net10.0_20261214215621.trx、D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/currency-20261214215611/TrialLifecycleTests/tests_net48_20261214215623.trx。CR-A-020／021 新結構已發布，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g34-shape-20261214220623/annual-compare.json。新試用缺已核定 Host 原商戶設定時拒絕，未部署、未連銀行。首次取權、終態、恢復、清理與宮格換版仍須續驗。外部雙模型審查因供應商額度不足未完成。

2026-12-14 22:47 Asia/Taipei (UTC+08:00)｜本地驗證：G4-2 保留期唯讀 adapter 與同工拒絕測試通過。外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 23:21 Asia/Taipei (UTC+08:00) 試用資料端與唯讀驗收

2026-12-14 23:01 Asia/Taipei (UTC+08:00)｜G4-2 a61a6af67 保存已驗終態及後續工作，1430784a3 到期占用與原單對帳同交易，3f31c455c 接手既有清理清冊並保存宮格換版階段。Release 定向 138／138，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/reconcile-20261214230107/tests_net10.0_20261214230125.trx。

2026-12-14 23:21 Asia/Taipei (UTC+08:00)｜G4-2 進行中。d620146f5 補同工取消、原名額恢復及入帳核對，87a168238 移除唯讀測試的領件呼叫。Release Web 3408 項通過，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/d620146f5/SpeechMessageProducts.GoodShepherd2.Web.Tests/tests_net10.0_20261214232057.trx。g201 唯讀 LiveGS2 1／1，有名額、無試用世代與到期日、零原意圖。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g42-readiness-20261214231725/tests_net10.0_20261214231732.trx。離線核對 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/d620146f5-readiness/g42-compare.json。原名額 Lookup 稽核關閉，CR-A-022 仍待合批。首次清冊、宮格外部授權與四介面實機寫入清理尚未完成。

3f31c455c 全方案 Release 經共用安全入口串行 27 專案，32 TRX 共 17,184 項，通過 17,142，略過 42，失敗 0。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/3f31c455c/summary-lane-a.json。其後差異限 Web 及 Web.Tests，d620146f5 全方案 Release 建置 68 警告、0 錯誤，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/d620146f5/build.log。僅對受影響的 Web.Tests 重驗，未把兩份資料相加或冒稱同一版全方案。

CR-A-022 為下批預檢暫定案。D365TrialRestore 只接受原取消明確連結的 G4-1 已付款事件，另驗帳期及付款嘗試，關聯與唯一鍵缺失時拒絕。D365TrialStaff 以五列版本重驗目前同工更新權。D365TrialCleanup 限既有清冊接手與取消指定試用工作，尚無首次清冊凍結或名額放回證明。D365TrialMenu 僅保存換版階段，尚缺 ITrialMenuDestinationAuthority，未連 LINE。沒有呼叫銀行。外部雙模型審查因供應商額度不足未完成。
