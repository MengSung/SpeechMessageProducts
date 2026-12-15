# 本機審查紀錄

2026-12-14 02:00 Asia/Taipei (UTC+08:00)

外部雙模型審查因供應商額度不足未完成。本紀錄不是雙模型審查通過標記。

本機核對摘要

- CR-A-012 合批來源需逐項等值 CR-A-012 專用 planner。定向 24／24、Deployment.Tests Release 4,412 通過、50 略過、0 失敗。
- 文件說明守門 3,402 檔零失敗，C# UTF-8 無 BOM／CRLF／末尾 CRLF，git diff --check 通過。
- 審查時 fresh plan 含 24 個 CR-A-012 操作、8 個零操作來源，尚未套用。後續 apply 與 Published verify 結果另見 2026-12-14 02:38 紀錄。
- CR-A-012 Apply 與後續資料端接線仍屬高風險工作。外部安全審查未完成前不得宣告最終審查或第一輪驗收完成。

2026-12-14 02:38 Asia/Taipei (UTC+08:00)

本機 CR-A-012 定向 9／9 及文件說明守門 3,402／0 通過。線上合批 Published verify 24／24，LiveGS2 唯讀匯出比對 1／1。外部雙模型審查因供應商額度不足未完成，仍不是通過狀態。

2026-12-14 05:49 Asia/Taipei (UTC+08:00)

本機 G3 種子部署定向測試經共用安全入口 Release 16／16 通過，TRX 為 `artifacts/test-results/lane-c-g3-seed-deployment-20261214/tests_net10.0_20261214054843.trx`。有效篩選為 `FullyQualifiedName~Gs2SeedDeployment`，並明確排除七類實機測試。

G3-0 LiveGS2 尚未啟動。必要鎖 `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock` 的建立命令遭執行政策拒絕，沒有取得鎖、建立測試程序、連線或寫入 D365。已通知使用者需開放此目錄寫入，等待期間續做離線工作。

外部雙模型審查因供應商額度不足未完成。本地測試結果不構成雙模型審查通過，也不解除最終審查與第一輪驗收限制。

2026-12-14 07:07 Asia/Taipei (UTC+08:00)

透過共用安全入口執行 G5-1 `TwentyChurchesConcurrentTests` Release 定向測試，4／4 通過、0 失敗、0 略過。有效篩選為 `FullyQualifiedName~TwentyChurchesConcurrentTests` 並排除 02 §4 七類實機分類。TRX SHA-256 `75FA49AB7AC6CA96E8FC379DA692D17A6DFC0AB7B2877A2D52B6420F948EF341`。此為離線合成壓力案例，不代表 L2／L3、測試站權威讀回或同輪清理完成。

同一時段嘗試啟動 G3-0 LiveGS2 前，Codex 執行政策拒絕建立 `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock`，因此沒有啟動測試程序、連線或寫入 D365。已在協作《需要你協助.md》新增「要你做」列，請開放該目錄的鎖檔建立、持有及移除權限。外部雙模型審查因供應商額度不足未完成，狀態仍為未完成。

2026-12-14 07:13 Asia/Taipei (UTC+08:00)

部署專案的 `PhaseReadbackFixtureTests` Release 19／19 通過，TRX SHA-256 `7FFA573591851B1C9935B6BAE0D6E4BA974B4A979C0019B0758C70F28560D4A6`。`SchemaChangeOrderBatchTests` Release 23／23 通過，TRX SHA-256 `0B823DC7FF6D0B93A3EF4D742482537260F314A20F53ED39B7378633C26135ED`。`SchemaCliTests` Release 16／16 通過，TRX SHA-256 `0403A41DA88F7F1034729614ECDB8C0BDED535EB7A0447147058D9BE4FB2A513`。三者經共用安全入口並排除 02 §4 七類實機分類執行，僅證明離線清冊、合批及 CLI 範圍規則，沒有 D365 I/O。線 A、B 已收到線 C 無持鎖且未啟動 D365 測試的通知。

2026-12-14 07:22 Asia/Taipei (UTC+08:00)

透過共用安全入口逐一重跑 M2–M5 十組離線彩排案例，13 份 TRX 共 117／117 通過、0 失敗、0 略過。M4 Core Leave net10.0／net48、M4 Web Roster 均通過。M5 BillingTimeline 與 TrialLifecycle 的 net10.0／net48 均通過。完整逐案清單與證據雜湊已補入 `wp-reports/GS2-C-M4-M5-G5-1-離線續作-20261212.md`。此輪沒有 D365、T01、LINE、付款或測試站 I/O，不能代替 M4 同原案 F4／F9 權威時間軸、M5 測試站同帳期權威讀回或 M6 同輪資源清場。外部雙模型審查仍未完成。

2026-12-14 11:37 Asia/Taipei (UTC+08:00)

本機 Published 預檢與核對

- 依固定 goodshepherd20 部署 CLI 對 CR-A-010／017 執行新鮮線上 plan 與 Published verify。2 個來源、0 操作、0 missing、0 pending。Before／after metadata SHA-256 均為 B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB。
- 目前具名 CR-A-010 的 9 個 Lookup、CR-A-017 的 3 個 Lookup 均存在且 Audit=true；五把相關鍵 Active。這與線 A 07:51 提示的 9 個缺欄不一致，A-010 所稱 38 項也沒有逐欄來源。未寫入 D365，也未把不相符欄位加入任何原單。
- G1-0b goodshepherd20 自有結構寫入、讀回與精確清理證據已核對，狀態維持「實機待補（已接 D365）」。construction／association 維持 R2-C-001～003。
- 外部雙模型審查因供應商額度不足未完成。本輪僅本機／CLI 驗證，不構成外部審查通過。
## 2026-12-14 12:28 Asia/Taipei (UTC+08:00)｜G2-0／G4-0 verify 診斷

- G2 phase 10 `InvalidDataException` stack 為 `SchemaPlanner.Conflict → CreateCore:288 → Verify:247`。比對最新 Published after export，唯一欄位差異為 `new_carelog.new_operationid` Audit=false，其餘欄型、長度、RequiredLevel 相符。沒有核准修改既有 String 欄，未放寬 planner，狀態保持進行中。
- G4 phase 12-platform `InvalidDataException` stack 為 `UiViewDeployment.ReadScope:512 → Plan:100 → CreatePlan:263 → Verify:247`。最新完整 Published 匯出顯示方案有 11 個 entity roots，皆 behavior=1；目前安全閘門要求保留根在明列範圍且 behavior=2。沒有擴白名單或寫 D365，保持進行中待核對歷史權威來源。
- 原始 verify JSON、Exception.log、snapshot/after export 路徑與雜湊已記 `wp-reports/GS2-C-G2-0-G4-0-InvalidDataException診斷-20261214.md`。38 Lookup 合批報告與 A/B 通知已完成。外部雙模型審查因供應商額度不足未完成。

2026-12-14 14:01 Asia/Taipei (UTC+08:00)｜G2/G4 重驗成功，逐欄證據見 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-G2-0-G4-0-InvalidDataException診斷-20261214.md。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 00:24 Asia/Taipei (UTC+08:00)｜F12 權限標記與前置測試

- goodshepherd20 metadata-only export 未讀到 `new_f12execute`，runtime 所需 `prvReadnew_f12execute` 尚無 Published 來源。沒有套用結構或指派角色。
- F12RuntimeEvidence 定向 Release 測試 20／20 通過。TRX `artifacts/test-results/lane-c-f12-runtime-20261215/tests_net48_20261215002004.trx` SHA-256 `E3B09B3487AE7FF8A8347108D6A92F9B3ED2C46C2BAB9E340454EE1BBBB4E1CA`。
- F12 部署前置定向測試 1 通過、12 略過、0 失敗。略過未計通過。TRX `artifacts/test-results/lane-c-f12-deployment-preflight-20261215/tests_net10.0_20261215002421.trx` SHA-256 `C35E5AFE9CCB604ABABFE7D30D22FCAB20C42B825C4AC7E84B7FBEAD49C7F017`。
- 已通知線 A 提供 F12 權限標記表的既有或新增變更單來源。父 Action 保持 fail closed。外部雙模型審查因供應商額度不足未完成，未標記通過。

2026-12-15 00:32 Asia/Taipei (UTC+08:00)｜F12ParentV2Plugin 定向測試 5／5 通過，TRX `artifacts/test-results/lane-c-f12-parent-plugin-20261215/tests_net48_20261215003229.trx` SHA-256 `4A615C9AEFFCA1F080AEEB0C198451CAA647C2C5FA81A9689F754B223805FB64`。此結果只保護本機缺 authority 時的拒絕路徑，不代表外掛已 Published 或可啟用。外部雙模型審查因供應商額度不足未完成。
## 2026-12-15 00:37 Asia/Taipei (UTC+08:00)

外部雙模型審查因供應商額度不足未完成，以下僅為本機驗證，不得標記成雙模型通過。`F12WindowsClockTests` 經共用安全入口 Release 10／10 通過，TRX 完整路徑 `artifacts/test-results/lane-c-f12-clock-20261215/tests_net48_20261215003750.trx`，SHA-256 `EF9A8FBE3ED38759E64F868E8E434AA0C3D8B5774CACCD2F95DA772BB40FDD42`。只證明合成時鐘契約。正式 runtime authority、Published 權限標記與首次註冊六項證據仍未完成。


## 2026-12-15 本機審查

CR-A-023 schema 精確性由獨立測試斷言組織 ID、來源編號、唯一新實體、OrganizationOwned、Audit、Concurrency、主名稱與唯一欄位型別／長度，並確認無鍵。SchemaDefinitionTests 21／21、SchemaAddOnlyScopeTests 20 通過／1 略過、SchemaChangeOrderBatchCliTests 19／19。文件說明守門 3,431／3,431，git diff --check 通過。

部署路由單張變更單環境鎖改用已統一的 lanes/gs2 目錄，仍由 BorrowChangeOrderEnvironmentLock 驗證工作包／目的／時間，並保留 OrganizationWriteLock。尚未進入寫入窗口，未 apply。外部雙模型審查因供應商額度不足未完成，不能標記為通過。


## 2026-12-15 CR-A-023 Published readback

- apply 成功，獨立 verify=0。Before metadata SHA-256 `99A96B0C9D2A1782F9E76DB556F9A7BFC45D22D0B8BDE9B47B47D15AE8A3E1F9`；after metadata／fresh Published export SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。
- 已發布唯一新實體、Owner、Audit、Concurrency、主名稱及 String(100)/ApplicationRequired 欄位與 schema 一致。沒有宣告替代鍵，沒有建立業務列或角色。
- F12 專用 privilege 的系統識別及角色指派尚未核實。F12 runtime authority／註冊證據未完成，仍 fail closed。
- 執行政策拒絕移除本線自行建立的協作鎖，已登錄協作待辦；不將鎖尚存寫成已釋放。外部雙模型審查仍未完成。


## 2026-12-15 F12 最小角色唯讀盤點

- 擴充 inspect-f12-principals 唯讀盤點，逐角色讀取安全角色的完整 privilege ID 與 depth，並以有界頁數、筆數及去重檢查確保完整；只有權限候選交集與總數輸出到受限清冊。
- 合成測試涵蓋角色權限清冊缺失拒絕，F12PrincipalInventoryTests Release 9／9 通過。TRX artifacts/test-results/f12-principal-role-readback-20261215/tests_net10.0_20261215020718.trx。
- D365 唯讀結果顯示 prvReadnew_f12execute ID de083f59-bd89-4d8f-ac7e-c29ebf3a694a；三指定帳號無直接角色或有效 F12 權限。含該 privilege 的角色只見 System Customizer（2,535 權限）與系統管理員（2,747 權限），未發現可直接安全指派的單一權限角色。故目前未授權任何角色，需先確認可用的測試教會最小權限自訂角色建立方式。受限證據 C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-020743.json，SHA-256 A6D374579C9E068F1414389135D079539ABAB3FBA15F3F4085EB4725FE33AEF5。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 本機審查補記

- 關鍵防護：補償清理不沿用已取消的呼叫 token，且清理後讀回角色與三個主體關聯均無本次殘留；操作者關聯回覆遺失與取消時均以合成 SDK 注入測試。
- 關鍵防護：若根業務單位已有同名角色，首寫前拒絕，不把既有角色當作可重用資源。
- 修正：D365 `role` 查詢不再要求 `statecode`，並以精確欄位集合保護查詢形狀。
- 最終 Release 部署專案全套 4,458 通過、52 略過、0 失敗。52 略過不是通過。TRX `artifacts/test-results/f12-deployment-suite-20261215-final/tests_net10.0_20261215025651.trx`。
- 仍未完成：最小角色 helper 尚未接入受控部署 CLI，未做角色指派、CallerId 實機驗證或首次註冊。F12 runtime authority 與六項實機證據缺失時必須維持 fail closed。外部雙模型審查因供應商額度不足未完成。

2026-12-15 02:24 Asia/Taipei (UTC+08:00)｜F12 最小角色窗口唯讀核對完成；沒有最小既有角色，未作 D365 寫入。窗口結束並通知 A/B。完整結果見 CR-A-023 回執。

## 2026-12-15 03:30 Asia/Taipei (UTC+08:00) 本機審查補記

- 已新增 goodshepherd20 專用 `grant-f12-minimal-role` 受控入口。命令要求窗口確認與 ACL 受限回執，並且明確列入 ProductionGuard 寫入命令表，正式目標在讀確認輸入前拒絕。
- CallerId 權限探測只把 `0x80040220` 判為預期拒絕，其餘 fault 保持失敗；成功、預期拒絕及例外路徑都清空 CallerId。角色建立、指派或證據保存失敗時只按本次明確 RoleId 補償，讀回本次角色與關聯不存在。
- 定向 Release 測試 `F12MinimalRoleGrantTests` 13／13、`OrganizationsTests` 57／57；部署測試專案完整 Release 4,465 通過、52 略過、0 失敗。略過不是通過。完整 TRX 路徑記在 `wp-reports/GS2-C-F12最小角色受控入口與CallerId離線驗證-20261215.md`。
- 文件說明守門 3,434 檔、0 失敗；UTF-8 無 BOM／CRLF／末尾 CRLF 及 `git diff --check` 通過。
- 本次沒有角色指派、D365 連線、Action 註冊或資料寫入。部署命令尚未執行，CallerId 目前只有合成驗證。F12 runtime authority 與六項首次註冊證據仍缺，業務操作保持 fail closed。
- 外部雙模型審查因供應商額度不足未完成，不得標記為已通過。

## 2026-12-15 03:46 Asia/Taipei (UTC+08:00)｜F12 新角色預設權限修正

首次 goodshepherd20 最小角色窗口在角色權限精確讀回時失敗。原始 Exception.log 指向 `F12MinimalRoleGrant.Apply` 權限形狀檢查；helper 執行回滾。03:38 唯讀清冊確認三個測試主體零角色、零有效 F12 權限，且沒有本次新角色。離線修正為本次新建 RoleId 使用 ReplacePrivilegesRoleRequest，精確取代平台初始權限；新增預設權限情境測試。定向 14／14、正式組織護欄 57／57、完整 Deployment.Tests 4,466 通過、52 略過、0 失敗。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 04:15 Asia/Taipei (UTC+08:00)｜F12 失敗指派仍有殘留

第二次最小角色操作雖以 ReplacePrivilegesRoleRequest 取代權限，仍於 AggregateException 結束。03:59 fresh 唯讀清冊顯示本次建立三筆 BU 角色複本，各五項 privilege，僅執行者有 root role association，操作者／拒絕者無角色。已新增固定 RoleId／BU、先限縮所有使用者關聯再精確回收的 cleanup CLI 與替身測試，尚未對 D365 執行。回收 helper 15／15、OrganizationsTests 57／57。維持 Action 未註冊、F12 未啟用。外部雙模型審查未完成。

## 2026-12-15 04:25 Asia/Taipei (UTC+08:00)｜精確回收仍有角色殘留

04:17 cleanup 已移除執行者唯一關聯，但刪除角色時遇 FaultException。04:22 唯讀核實三個固定角色仍在，三主體均無這些直接關聯且有效 F12 權限為零。未宣告回收完成。新增清理 fault receipt 的受限平台訊息與 trace 記錄，供下一個精確回收窗口診斷。F12 helper 15／15、OrganizationsTests 57／57 通過。外部雙模型審查未完成。

## 2026-12-15 04:31 Asia/Taipei (UTC+08:00)｜角色回收順序修正

受限 Fault detail 證明子 BU 角色因繼承根 BU 而不可直接刪除。回收順序已調整為先刪固定根角色，再讀回各子複本並只處理仍存在項。唯讀對帳確認指派為零、三複本仍在。F12 回收定向 15／15。尚未再次寫入 D365，外部雙模型審查未完成。


## 2026-12-15 04:34 Asia/Taipei (UTC+08:00)｜根角色優先回收複驗

共用安全啟動入口 Release 定向 16／16 通過，TRX 已記入 F12 工作包報告。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 17:20 Asia/Taipei (UTC+08:00)｜本輪唯讀回執範圍

本輪僅核對重啟後 WinRM／WSDL 與 Published metadata 唯讀匯出，未改程式或部署。外部雙模型審查因供應商額度不足未完成，本記錄不構成通過的外部審查或最終交付驗收。
