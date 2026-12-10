# G1-4 首日介面審查紀錄

## 外部審查狀態

2026-12-04 02:24 Asia/Taipei (UTC+08:00) 透過 `Start-CcgDualModelRun.ps1 -Role reviewer -ClaudeOnly` 執行計畫要求的 Claude-only 審查。`summary.json` 記載 `reviewMode=claude-only`、Claude 兩次嘗試皆無可用輸出，探測診斷為月度用量限制。這不是成功的外部審查，不能宣稱已取得 Claude 結論。依 02 §4 的恢復規則先完成本地檢查，後續可用時以同一入口重試。

## 本地 Critical／High 自審

- Critical：本地檢視未識別。
- High：本地檢視未識別。
- `IMenuSetService` 只暴露純值請求與作業 GUID，不依賴 Web、F4、LINE SDK、Dataverse Entity 或憑證；呼叫端須先從伺服器權威資料驗證 Channel、教會與 Contact。
- 請求冪等鍵在記憶體假服務以 Channel、教會、鍵三段分區；同鍵不同意圖 fail closed；固定容量 4096 且滿載拒絕新作業。
- 記憶體假服務所有狀態屬單一 instance，以短鎖保護，Dispose 清空並拒絕後續工作。沒有 timer、queue、未觀察 Task、外部連線或跨程序唯一性保證。
- 測試涵蓋同 Channel A/B、同教會跨 Channel、同鍵重送、同鍵不同意圖、四種操作回傳、預取消、容量上限及 Dispose。
- `net10.0`、`net48` 兩個 Core 測試宿主均通過 421 項；文件守門及新增檔案位元組檢查通過。

## 範圍邊界

這是首日介面與記憶體假服務切片，未驗證 F4 SQL 排程、LINE 佈建、alias、圖片、D365 讀回或測試環境實機；不能代表 G1-4 完成。需於 G1-4 全包完成前取得外部審查或依 02 §4 進一步記錄未取得外部審查。

2026-12-06 14:55 Asia/Taipei (UTC+08:00)｜CX-024 首次定位的 Release 定向 89／89，含同 Channel 雙教會、故障標記後歸還及取消不借租約。檔案文件 2,854 檔及兩個變更 C# 位元組通過。正式持久交易及跨程序唯一性未驗。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/r1-invite-origin-20261206/origin-green.trx。

## 2026-12-08 21:46 Asia/Taipei (UTC+08:00) 第一輪補完續驗

外部雙模型審查因供應商額度不足未完成，不得標記為已通過；依使用者指示僅執行本地檢查。

本地複核確認 G1-7 邀請入口仍依完整用途處理器與權威服務條件註冊。補充 AddLaneB 組合測試，在核准依賴完整的合成服務範圍內實際解析 `InviteRedeemTextHandler`，缺任一必要依賴時仍不註冊；Release 定向 4／4 通過。此結果只驗 Host DI 解析，不證明正式用途交易、F9 同案決定／綁定／稽核／草稿終態原子性或 LiveGS2。驗證回合於 2026-12-08 21:46 Asia/Taipei (UTC+08:00) 執行，TRX 匯出仍待本輪完整驗證。

## 2026-12-09 00:07 Asia/Taipei (UTC+08:00) 第一輪資料層續驗

外部雙模型審查因供應商額度不足未完成。本輪只做本地驗證。

Web.Tests Release 全套 2,382／2,382 通過。Core.Tests 定向雙目標各 99／99 通過。檔案說明 3,273 檔零失敗，變更編碼 15 檔零問題，進度頁 28／28 通過，`git diff --check` 通過。G1-7 原 F9 決定、Contact 綁定、稽核、草稿終態同交易 owner 與兩用途 owner 尚未交付，兌換 handler 維持未註冊。新增的 G2-1、G2-3、G2-4、G3-1 資料 adapter 仍依已發布 schema／原子交易能力 fail closed，測試只代表合成 SDK 與 Host 組合行為。未執行 D365、LINE、部署、LiveGS2 或結構發布。完整方案 Release 守門與外部雙模型審查尚未完成。

## 2026-12-09 02:12 Asia/Taipei (UTC+08:00) G2-1 LiveGS2 結果

新增固定 goodshepherd20 經文種子 LiveGS2 案例，Release 建置 0 警告、0 錯誤。案例執行時取得 D365 鎖並建立正式 Host，固定端點 `goodshepherd20.speechmessage.com.tw:443` 於 WSDL 取得階段逾時；沒有送 WhoAmI、資料查詢或寫入。唯讀 TCP 443 檢查亦回 false，TRX `SpeechMessage.GoodShepherd2.Web.Tests/TestResults/g2-1-verse-seed-live.trx` 保存失敗結果，鎖已釋放。此項保持實機待補，待端點恢復後重跑。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 02:47 Asia/Taipei (UTC+08:00) G3-3 首讀初始化與同版驗證

Dashboard 首讀現在要求 `IServiceDefaultsStore`。先完成 F6／F8 與固定教會驗證，再呼叫 `ServiceRoleDefaults.EnsureAsync`，最後讀正式班表。Store 缺席回 503，授權拒絕不呼叫初始化。定向 ServiceAdmin 22／22 通過，M4 離線彩排 fixture 已實作相同介面並驗固定 61 職分及 5 群組。最新 Web.Tests Release 2,406／2,406，文件說明 3,275 檔及變更 C# 格式檢查通過。正式 defaults owner、D365 讀回及 G3-3 名額交易／F4/F5 owner 仍缺，離線測試不構成實機驗收。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 03:02 Asia/Taipei (UTC+08:00) G1-7 AddLaneB D365 service 解析

G1-7 固定 goodshepherd20 組合測試現已解析 `IInviteWebhookScopeResolver` 及 `IInviteCodeService`，並驗證各自的 scoped D365 concrete 與介面為同一實例。定向 Release 3／3，TRX SHA-256 `57B7D83DEAF8C956414E33CB8FAB31F2271E952CF9237DD893A9750E2E0E6B07`；Web.Tests Release 全套 2,406／2,406；檔案說明 3,275 檔零失敗，`git diff --check` 通過。

這只證明依賴注冊與解析，不證明 SDK 讀寫或實機完成。F9／Contact／唯一稽核／草稿終態同交易 owner 與 MemberBinding／ProxyRegistration 用途 owner 未交付，因此 `InviteRedeemTextHandler` 保持未註冊。外部雙模型審查因供應商額度不足未完成，未標示為通過。

2026-12-06 15:16 Asia/Taipei (UTC+08:00)｜44a7bcb5b 疊合 c9f99157e 與 G1-9 原 Channel 唯讀候選，在整合 625db8770 上串行 Release 全方案 32 組 14,073／14,073，零失敗。13:16 的 Windows 匯出讀鎖案例與持續讀鎖回歸均通過。G2-1 疊合候選 fa34f64d6 另待複驗。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/r1-cx026-combined-20261206/summary.json，SHA-256 2F049BFCC2C270BE88FC1FD958C0DFC12EC8C7BD36CE9F5ED5D9B10581079887。

2026-12-06 16:51 Asia/Taipei (UTC+08:00)｜e95209b7a 串行 Release 全方案 32 組 14,129／14,129。另以同版執行 Gs2Sql 22／22，零失敗、零略過。13:16 的 Windows 匯出讀鎖及持續讀鎖案例均通過。檔案說明 2,907、編碼 71、進度頁 28、方案清單均通過。測試回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-G2/r1-final-integrated-20261206/summary.json，SHA-256 8AE5AAD1CA456017C4EEF32C9B5265B8C22A8271AC5B325AE880D22E6436F2C5。

2026-12-06 16:51 Asia/Taipei (UTC+08:00)｜已合併 9b2be595f。原卡導向、固定用途明選及人工續辦、原邀請定位與同版 CAS 已驗。正式決定交易仍需同次提交重驗 F8、綁定及配發，具名實機與 T01 宮格供應商確認待補。 已合併 3d3af6bdf。01B 五項具名及 04 過渡卡片離線簽章回歸通過；站內稽核查閱、固定原寫入者及 04 §4 六項同輪 T01 證據待補。 外部雙模型審查因供應商額度不足未完成。

2026-12-07 10:00 Asia/Taipei (UTC+08:00)｜01B 的 Register_Approved_MenuSwitchedWithin1Min 具名合成量測 5／5。定向 Release 56／56，含 C-050 到期標記 12／12。合成依原 F9 決定 UTC 與同 Channel 確認時間判定，T01 實機與正式交易讀回待補。外部雙模型審查因供應商額度不足未完成。回執 C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\r1-named-timing-20261207-081630\g1-7-named-timing.trx，SHA-256 848E2144C74C4BE6F94C5754C7F6B62A6913F8DCDF23096429C042AE6980CC3D。

2026-12-07 10:38 Asia/Taipei (UTC+08:00)｜ac21932ad 建置通過，串行 Release 32 組共 15,267 項通過、1 失敗、零略過。五個宮格具名時間案例及兩個 Windows 匯出讀鎖回歸通過。M1 合成重開在第 59 行沿用已取消的 CTS，定向 7／7，已通知線 C GS2-B-R1-M1-HANDOFF-REPLAY-001。此候選等待最新基底全方案守門。回執 C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\r1-named-integration-20261207-101947\summary.json，SHA-256 BBC536DD883BD8D4E8C2230B53387F5E2CA7D73117D21A9F2B271CFBCFFE5CD7。 外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:03 Asia/Taipei (UTC+08:00)｜G1-7 具名一分鐘換宮格五案通過。同版 ab87fed38 Release 建置及 32 組 15,268 項通過，零失敗、零略過。原 M1 被取消的重開案例與 Windows 匯出兩案本輪皆通過。T01、原 F9 同交易與兩個具名 LiveGS2 仍待。 回執 C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\r1-named-integration-retry-20261207-104640\summary.json，SHA-256 763B6C98F2B0F8D53E0E6611C182A14240728E40FCD335E28FCCDDA07F761D74。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 10:59 Asia/Taipei (UTC+08:00) 本地實作複核

外部雙模型審查因供應商額度不足未完成，不得標記為通過。本地新增的 G1-7 選擇 store 僅以原草稿 RowVersion CAS 保存明選並回讀，同時拒絕 Channels／Scheduling 組織不一致；它不執行 F9 決定、Contact 綁定或稽核。AddLaneB 3／3、F9 選人矩陣 44／44、Web.Tests Release 2,412／2,412。檔案說明、進度頁及 C# 位元組檢查通過。G1-7 的 DecisionStore、MemberBinding／ProxyRegistration 用途 owner 及原決定同交易仍缺，該包未完成。

## 2026-12-09 11:40 Asia/Taipei (UTC+08:00) 本地續驗與 CR-B-014 診斷更正

目前工作樹 Web.Tests Release 全套 2,412／2,412 通過，G1-7 定向 21／21，文件說明檢查 3,276 檔、0 失敗，進度頁 28／28。CR-B-014 最新更正證據記錄 IncidentId `92ca58186ef34aa69bad2124da2415f8`，事件時間 `2026-12-09T02:34:23.6064584Z`，失敗發生於 `CrmConnectionService.CreateOnPremiseClient`，沒有進入 metadata 讀取；摘要 JSON SHA-256 `E1BD4BCD9EDD9342BD32D35C6C19F6B0312AE34707DE3B05C52035BC07A80FD6`。不得據封存 metadata 宣稱本日結構讀回。G1-7 DecisionStore、Contact 綁定／稽核同交易及兩個用途 owner 仍缺；該包未完成。外部雙模型審查因供應商額度不足未完成。
## 2026-12-09 12:47 Asia/Taipei (UTC+08:00) 全方案 Release 複驗

完整方案 Release 以 EINVOICE_TEST_DB=EInvoice_LaneB_Test 及核定 filter 重跑，32 份 TRX，16,044／16,044 已執行案例通過、零失敗；42 項由 filter 排除。13 份唯讀輸入清冊 13／13 可讀，具 SHA-256 項相符，EInvoice LocalDB 夾具已清理，MSSQLLocalDB 已停止。TRX／摘要見 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-release-rerun-20261209-1230/summary.json，SHA-256 5524A14239DB8EEC31437EE18F5FC56733C75AC1E79D34B04D84AAC48FECC203。外部雙模型審查因供應商額度不足未完成，仍未完成審查，不得標為通過。工作包仍有權威資料 owner／F4 接線缺項，第一輪不結案。

## 2026-12-09 13:09 Asia/Taipei (UTC+08:00) 當前差異 Release 複驗

外部雙模型審查因供應商額度不足未完成，本次僅執行本地驗證。當前工作樹 Web.Tests Release 2,412／2,412、Core.Tests net10.0 與 net48 各 1,069／1,069、文件說明 3,276 檔零失敗、進度頁 28／28 通過。G1-7 的原 F9 決定、Contact 綁定、唯一稽核、草稿終態及宮格意圖原子交易 owner 未交付，MemberBinding／ProxyRegistration 用途 handler 亦未完成，因此兌換入口維持未註冊。G2-1 等其餘包仍依原序續做，測試通過不代表資料層權威或實機完成。未連線 D365／LINE、未部署或發布結構。

## 2026-12-09 13:34 Asia/Taipei (UTC+08:00) 當前差異全方案 Release 守門

以 `GS2_TEST_DB=GS2_LaneB_Test`、`EINVOICE_TEST_DB=EInvoice_LaneB_Test` 及 02 §4 核定 filter 執行全方案 Release。建置成功，零警告、零錯誤；全方案測試 exit 0。Web.Tests 2,412／2,412，Core.Tests net10.0／net48 各 1,069／1,069，Hosting 458／458，Deployment 4,084 通過、42 項依 filter 排除。檔案說明檢查第一次因本次寫入產生的 CRCRLF 回報一項格式問題，已修正換行；TextEncoding 21 檔零問題、ProgressPage 28／28 通過。LocalDB 已停止。G1-7 仍缺原 F9 決定／Contact 綁定／稽核／草稿終態同交易 owner 與用途處理器，兌換入口維持未註冊。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 13:38 Asia/Taipei (UTC+08:00) 最終文件與位元組複核

修正 CRCRLF 後重跑檔案說明檢查，3,276 檔、0 失敗。`Test-TextEncoding.ps1 -Scope Changed -Base 8a03f2e9d` 檢查 21 檔、0 問題；`Test-ProgressPage.cjs` 28／28；`git diff --check` 通過。線 B 進度 JS 為 UTF-8 無 BOM、608 個 CRLF、0 個裸 LF，並以進度頁測試確認可解析。G1-7 與其他包狀態未因此改標完成。

## 2026-12-09 14:32 Asia/Taipei (UTC+08:00) G2-1 代登離線候選

本地審查確認代登 owner 僅由 AddLaneB 固定 goodshepherd20 組態註冊，讀寫介面共用 scoped instance，週列建立帶 Proxy source，更新既有週列不覆寫來源。composition 與週列合成 SDK 定向 33／33，Web.Tests Release 全套 2,416／2,416，文件說明 3,278 檔零失敗，進度頁 28／28。

剩餘風險：`gs2.daily.proxy-attendance` 與 `small-group-leader` 尚未以測試站權限讀回確認，`new_source` 欄位尚無本輪 D365 fresh metadata 證據。本提交只證明組合及合成行為，不能作為 Host 部署、F8 授權、D365 寫入或 LiveGS2 通過依據。Prayer writer、F6 提交 fencing 及同週原子交易仍未實作。G2-1 未完成。

外部雙模型審查因供應商額度不足未完成。本地審查不是外部審查，也不標記為已通過雙模型審查。


2026-12-09 22:05 Asia/Taipei (UTC+08:00)｜本地驗證與安全界線。Web.Tests Release 2,438／2,438 通過。G2-1 LiveGS2 專項 1／1 通過，回執 SHA-256 653D4559DF59CD46960155430B43B4F23DF75F3E7EC44A635C3D5F0186EA28A8；8 列與 8 Contact 清理歸零。writer 十次均回 false、Reply 均 AlreadyRecorded，需再查未知提交回讀的分類語意；未標記八次首次回覆通過。兩次失敗試跑留下的本輪資料均依各自前綴及 RowVersion 清理並讀回零。外部雙模型審查因供應商額度不足未完成。

2026-12-09 22:32 Asia/Taipei (UTC+08:00)｜全方案本地守門已依 02 §4 完成：Release build 0 錯誤／67 警告；32 個 TRX、16,072 通過、42 依核定 filter 排除、0 失敗。檔案說明 3,279 檔、TextEncoding Changed 6 檔、ProgressPage 28／28、JS 語法、65 項方案清單及 diff check 通過。外部雙模型審查因供應商額度不足未完成。


2026-12-09 23:12 Asia/Taipei (UTC+08:00)｜02 §4 Release 守門重跑。完整方案 Release 建置 0 警告／0 錯誤；32 個測試回合共 16,072 通過、42 項依核定 filter 排除、0 失敗。 GS2_TEST_DB=GS2_LaneB_Test、EINVOICE_TEST_DB=EInvoice_LaneB_Test。建置 log SHA-256 012B5EC01ABC85AD1083BFDE1B5FF4E1F94888E032D01AF2E588764975B1CDB2，測試 log SHA-256 A91498E0D103CD94DD92A8864A19BE19DEF5AB09931F12C5F4899AAEA41A7BAE，證據目錄 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-final-gate-20261209-2241。 檔案說明 3,279 檔零失敗、Changed 編碼檢查 6 檔零問題、ProgressPage 28／28、進度 JavaScript 語法、方案 65 項與 git diff --check 通過。 外部雙模型審查因供應商額度不足未完成，未標記為通過。
2026-12-09 23:12 Asia/Taipei (UTC+08:00)｜測試篩選處置紀錄。初次只使用 Category!=LiveGS2，因未依 02 §4 完整列出排除類別而意外納入 Live3P／T01 GET 測試；T01 寫入案例在缺少 D365 鎖時於讀取秘密及 HTTP 呼叫前拒絕，其他站台探測皆為 GET，逾時或 readiness 失敗，沒有 D365 或 LINE 寫入。該次被中止且沒有完整 TRX，不作驗收證據。其後已按 02 §4 原樣 filter 重跑並通過。
2026-12-09 23:21 Asia/Taipei (UTC+08:00)｜線 C CR-B-011 候選唯讀複核交接。其 23:16 核對本地 HEAD 615690d0b 與 dbb6a31b6 的 capability、adapter、兩個合成測試檔無差異；欄鍵／欄型 gate、RowVersion CAS 與同一 ExecuteTransactionRequest 候選相符。此為離線候選，不是 fresh goodshepherd20 已發布 metadata；GS-D15 保存期限／重送上限未決，清理停用。沿用既有 Release 46／46 回執，未重跑、未產生 plan 或連線／寫入 D365。
2026-12-09 23:47 Asia/Taipei (UTC+08:00)｜保全提交與進度頁檢查。提交 ee6617cb8（test: 保全 G2-1 LiveGS2 與第一輪 Release 回執），包含 LiveGS2 測試檔、報告、90、進度資料及任務紀錄。ProgressPage 28／28、進度 JS 語法通過；本聊天無法開啟本機瀏覽器，因此未做視覺頁面核對。當時 Git 工作樹乾淨；尚未合併／推送。外部雙模型審查因供應商額度不足未完成。

2026-12-10 00:17 Asia/Taipei (UTC+08:00) G1-7 F9 決定 owner TDD 檢查：新增 RegistrationDecisionCompositionTests 後，Release 定向 2 案例 1 通過、1 失敗。失敗是 goodshepherd20 預期 IRegistrationReviewDecisionStore 有 1 個 descriptor、實際為 0；錯誤組織維持 0。檢視共用 F9 實作可確認通用 DecideAsync 專用拒絕 memberregistration，而當前 API 未提供同一 F9 交易追加產品變更的接點。已通知線 C。此測試維持未提交 RED，外部雙模型審查因供應商額度不足未完成。

2026-12-10 00:24 Asia/Taipei (UTC+08:00) G2-1 unknown Create recovery fault-injection test。合成 Create 將列放入個案儲存後拋 TimeoutException；writer 使用新 lease 依原 Contact／週鍵讀回，回 false，僅呼叫 Create 一次，faulted lease 標記並釋放，讀回 lease 釋放。定向 Release 2／2，TRX SHA-256 BB02E6A993427618514D5F14B03816B15184EE3BE31B699C2E1F0FC90B94C680。此結果釐清合成未知提交的保守分類，不證明前次 LiveGS2 provider 根因。外部雙模型審查因供應商額度不足未完成。

2026-12-10 00:27 Asia/Taipei (UTC+08:00) G2-1 D365AttendanceWeeklyStoreTests 完整定向 Release 40／40 通過，TRX SHA-256 162126DF74BB68DCD5E348C46C5245E9F66DB9DA1BBB3BF308291556B7891A13。新增故障注入覆蓋 Create 已提交、回覆逾時後只用新 lease 查回原週列，沒有重送；不是 LiveGS2 或 D365 寫入驗收。外部雙模型審查因供應商額度不足未完成。
RegistrationDecisionCompositionTests 已改為刻意驗證未提供原 F9 同交易權威時的 fail-closed 邊界，goodshepherd20 明選 owner 解析，決定 owner 不註冊，Release 2／2。G1-6 SecondAdminEndpointsTests 5／5。G2-1 VerseReply DI 暫時 3／3 結果已因線 C 明確未核准 schema／DI／LiveGS2 而作廢為驗收，候選接線已撤回，最終組合驗收 Release 10／10 並確認 Reply adapter 全組織維持未註冊。外部雙模型審查因供應商額度不足未完成。
G2-1 VerseReply protocol、D365 source 與 CheckInHandler Release 回歸 26／26 通過，TRX SHA-256 `BA2C78138FB5AC28419C142FD48628425E13D6FD41F55EF47C6911D7A0405680`。
更正 G2-1 VerseReply DI：線 C 最新 CR-B-011 回覆明確未核准 schema、DI 或 LiveGS2。曾短暫建立的 scoped Host 候選接線已於提交前撤回。後續 `VerseSeedCompositionTests` 必須確認 Reply adapter 維持未註冊；保留 D365 source 的離線候選測試，不把暫時 3／3 composition 結果作為驗收。
最終 composition suite Release 10／10，TRX SHA-256 `17F2AD6DA2C75F543AF5409959EA52337D30DF86DD69CD05E958606090996527`。線 C CR-B-011 最新回覆未核准 schema、DI 或 LiveGS2；正式 Reply source 維持未註冊。外部雙模型審查因供應商額度不足未完成。
G4-5 CR-B-013【暫定】status adapter／metadata gate 與 fixed-organization AddLaneB 組合測試完成。新欄缺少時 schema gate 在資料列 Retrieve 前拒絕；合成 SDK 測試覆蓋 IfRowVersionMatches、賣方／InvoiceId 綁定、版次、狀態回退、未知提交後原帳期讀回與 lease fault／Dispose。定向 9／9、InvoiceHosting／IssueHandler 20／20、Web.Tests 全套 2,450／2,450。線 A durable Outbox／publisher、共通發票 ledger、E0／測試字軌及新鮮欄位讀回仍缺，沒有 D365 寫入或部署。外部雙模型審查因供應商額度不足未完成。
G4-5 ledger publisher/adapter 仍無法接線：`BillingInvoiceIntent` 缺 `IssueRequest` 所需買受人與明細，公開共通服務缺原來源讀回 API；已通知線 A。E0、測試字軌與 Outbox owner 亦未齊，consumer 維持未註冊。外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 02:04 Asia/Taipei (UTC+08:00) 線 B 組合續驗

本地 Release AddLaneB／F4 條件組合 26／26 通過。此回合包含 G1-7 決定 owner 的 fail-closed 2 案、G2-3 Care 8 案、G2-4 Greeting 8 案、G3-1 Calendar 2 案、G3-3 Service 2 案及 G5-4 retention 2 案。它只證明各 Host 組合與明列條件下可解析或拒絕註冊，沒有證明正式 D365 writers、durable F4 outbox 或實機工作已接通。TRX 位於 C:\ProgramData\SpeechMessage\evidence\gs2\first-round\lane-b-recomposition-20261210-0159\lane-b-composition-verified.trx，SHA-256 4B8C7A015209118BE91B78529A36889BD952D1CBBD0DD9D0116D499EA893C0E2。外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 02:17 Asia/Taipei (UTC+08:00) G3-3 CandidatePlanner Host 接線

本地 TDD 先在 AddLaneB 組合測試加入 CandidatePlanner 解析斷言，缺實作時兩個既有案例 2／2 按預期失敗；完成時鐘條件註冊後三案例 3／3 通過。此服務只提供純候選排序，缺少教會時鐘時不註冊，且不依此開啟持久化、F4 或 F5。TRX C:\ProgramData\SpeechMessage\evidence\gs2\first-round\lane-b-g33-candidate-planner-20261210-0211\service-host-composition-candidate-planner.trx SHA-256 CB72B348AC683DC90F61583CE8D218260C225B8F0B552CC77BB1DF8C7CEA17DE。C# 檔案位元組檢查通過，文件說明 3,283 檔零失敗。外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 02:22 Asia/Taipei (UTC+08:00) G2-1 Proxy／Verse／Reply 離線複驗

G2-1 代登／經文／簽到 Reply 定向 Release 15／15。TDD 組合涵蓋無同交易 proxy writer 時不註冊 owner、固定測試組織限制、VerseSeedImport 組織限定、Prayer 缺 writer 時不讀寫、原事件去重與 Reply 經文重播。TRX C:\ProgramData\SpeechMessage\evidence\gs2\first-round\lane-b-g21-offline-20261210-0220\g21-proxy-verse-reply-offline.trx SHA-256 8BED67D7809BB0CD674B66824FAD7B4F4D1C1D9901F3C1638FBE53D7EBD11356。沒有 D365／LINE 操作；正式 Prayer writer、Proxy writer 與 VerseReply adapter 仍依權威缺件保持未註冊。外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 02:29 Asia/Taipei (UTC+08:00) 最終線 B 定向組合複驗

Release 定向過濾 62／62 通過，涵蓋 G1-7／G1-6、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5 與 G5-4 相關的組合及資料 gate。TRX `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\lane-b-final-local-recheck-20261210-0229\lane-b-focused-reverify.trx` SHA-256 `FCF3D257F70BB19010139B55504FBC3BF98697E93ACA972008C2B13B8F19369C`。這些是離線合成／容器測試，不代表正式 writer、F4 工作或 LiveGS2 已接通。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 02:35 Asia/Taipei (UTC+08:00) G1-7 Core 防護複驗

ProxyRegistrationService／BoundMemberGuard 與一般註冊服務定向 Release，net10.0 9／9、net48 9／9。前者 TRX SHA-256 C7E994F2277AC7B4D0E65C3E72DA0A2BF485863B037DC586FF2AEFA97BB14369，後者 CA9D20F10B3B1C48BC580D14F8C616849AE9C6E8DAE356D9568D3D941349A778。測試只涵蓋 Core 層的已兌換代理邀請候選處理與改綁判定；Host purpose handler／F9 同交易 owner 未接，仍 fail closed。外部雙模型審查因供應商額度不足未完成。

2026-12-10 12:07 Asia/Taipei (UTC+08:00)｜G1-6 新增 D365PastoralTreeReader，提交 8fbeeac2cc873505503a2ab9fccbb75e307aa7ef。AddLaneB 僅在固定 goodshepherd20 組態提供 scoped IPastoralTreeReader，供已授權教會的 G2-2 等呼叫者使用。讀取比較同一租約內的前後設定世代，保留同名不同 ID，拒絕跨教會及部分樹。合成 Release 41／41，TRX C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/pastoral-reader-release-20261210/pastoral-reader.trx，SHA-256 7A5BE0309DAE1B2FA0A96E9D9E7F46DA1026C3D1B6F76B123284F43E3F369CC0。R2-B-006 的 g201 F8 new_pastoralnode 權限讀回未交付，G1-6 實機驗收仍待。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 12:22 Asia/Taipei (UTC+08:00) 本地 G1-7 決定交易複核

新增的 `D365RegistrationReviewDecisionStore` 以單一 `ExecuteTransactionRequest` 建立核准決定，交易成員包括 Contact 寫入、原 F9 CAS、原草稿 CAS 及唯一稽核。草稿核准／退回 Choice 值已依版控 schema 更正，新增測試逐項檢查 Contact、兩個 CAS、audit 與原作業意圖同在一個 request。定向 Release 70／70，TRX SHA-256 `C5BCF1256B2276C664EC4027877D8154A5ACEDE1521F61F32FEC5E7C693B4F59`；Web.Tests Release 2,507／2,507。檔案說明 3,300 檔、0 失敗，Changed 編碼 7 檔、0 問題。這是離線合成驗證，沒有 D365／LINE 操作，尚未取得新鮮 metadata 或 LiveGS2。外部雙模型審查因供應商額度不足未完成。
## 2026-12-10 12:49 Asia/Taipei (UTC+08:00) G1-7 本地重驗

變更後 Web.Tests Release 2,515／2,515 通過，TRX SHA-256 `ACA34B1D9CAF8D6AEEB2374CA7A079071BE1F4E2EB19206B5D627C559F36159B`。檔案說明檢查 3,300 檔零失敗，`git diff --check` 通過。決定 owner 僅在固定 goodshepherd20 scoped 註冊；原 F9 CAS、草稿 CAS、Contact 操作、稽核與原 OperationId 意圖由單一 `ExecuteTransactionRequest` 組成，未知結果只讀對帳。此為本機合成證據，尚無新鮮 metadata／LiveGS2 回執，G1-7 分類維持「實機待補（資料端未接）」。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。


## 2026-12-10 17:05 Asia/Taipei (UTC+08:00) G2-1 Prayer 原來源範圍

本地 Release 定向測試 44／44 通過。變更將已驗 webhook 的原 Channel、LINE 主體、Webhook event ID 及 F6 票證原 OperationId 隨提交契約傳至 writer，讓資料擁有者可在交易內重新核對綁定與原範圍；重送若跨教會或 Contact 漂移則拒絕。這只完成來源範圍契約與合成測試，正式 writer、F6 同交易 fencing、AddLaneB 註冊與 LiveGS2 尚未完成。外部雙模型審查因供應商額度不足未完成，未標為通過。回執 $ev/summary.json SHA-256 $sum。
