# 本地回執核對

2026-12-08 19:03 Asia/Taipei (UTC+08:00)

外部雙模型審查因供應商額度不足未完成，且依使用者指示維持暫停。不得標記為已通過的雙模型審查或最終交付審查。

本地核對確認 CX-034／CX-036 六個正式 F12 證據閘門因環境變數未設定而跳過。先前另存的 F12 離線 TRX 僅保留為非驗收附件，不得沖抵閘門或作為通過證據。F12 父 Action V2 沒有受支援的 apply 入口，所需權限、執行者、權威時鐘及交易／回滾證據未備，部署／apply 維持關閉。

已同步更正《需要你協助.md》原 17:05 線 A 通知列，狀態標為「已更正（19:03）」。

驗證結果：`node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28／28；進度 JS 語法檢查通過；`git diff --check` 通過；文件說明檢查 3,236 檔、0 失敗。

## 2026-12-08 19:28 Asia/Taipei (UTC+08:00) 本地續驗

篩選守門 3／3、G1-7 可離線純值案例 13／13、GS-D8 parser／內嵌資源 net10.0 與 net48 各 4／4、G5-1 二十教會隔離案例 1／1 通過。`ObservedPublishedExportProducesExactOfflinePlan` 未能通過執行前置，因沒有 `GS2_CX017_EXPORTED_METADATA` 當次核准匯出；不得用舊匯出補作本輪讀回。這是缺少測試輸入，不是已通過的 schema 驗收。

本地差異檢視確認 CR-B-009／010 目前只形成離線 schema 候選。18:00 goodshepherd20 新鮮匯出連線初始化失敗，故沒有本輪 snapshot、plan、apply、publish 或 SDK 讀回。F12 父 Action V2 缺受支援 apply 入口，且有效 privilege、核准執行者、權威時鐘及同步交易／回滾證據未備，部署／apply 維持關閉。外部雙模型審查仍依使用者要求暫停，狀態為未完成。本地檢查不構成外部審查或實機驗收。

2026-12-08 20:26 Asia/Taipei (UTC+08:00)｜合併候選完整測試首跑因缺少 `EINVOICE_TEST_DB` 有 6 項環境設定失敗，不標記為通過或產品缺陷。依 `LocalDbFixture` 固定白名單補設 `EInvoice_Audit_Test` 後串行重跑 exit=0，32 TRX、15,930 總項、15,888 通過、0 失敗、42 略過。略過原因為 F12 證據閘門 6 項、G3 歷史來源 30 項、G4 歷史來源 5 項及缺 G4 wire reference archive 的 G5Answers 回放 1 項。沒有把未執行案例計入通過。篩選守門、文件說明、變更編碼、進度頁測試及方案清單皆通過，摘要與逐 TRX 雜湊位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-wip-01a0b7494-retry1-20261208-2005/summary.json`。外部雙模型審查仍依使用者要求暫停且未完成。整合工作樹有線 B 未提交檔案，未在髒工作樹執行合併。

## 2026-12-08 21:08 Asia/Taipei (UTC+08:00)｜CX-034／CX-036 回執更新

依《Codex答覆.md》CX-034／CX-036 補記更新既有 F12 接線回執。六個正式證據閘門因環境變數未設定而跳過，未計為通過。父 Action V2 沒有受支援的 apply 入口，專用權限、核准執行者、權威時鐘及同交易／回滾證據未備，部署／apply 維持關閉；本次未新增 CLI、未連線 D365。

重基後 Release 全方案 32 TRX 共 15,972 項，15,930 通過、42 略過、0 失敗。建置、篩選守門及全方案測試 exit 均為 0。證據目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-rebased-3bd928a0-20261208-2052/`。外部雙模型審查仍暫停且未完成，未標為通過。

42 個未執行案例逐份 TRX 分類為 F12 證據閘門 6、G3 歷史證據 30、G4 歷史證據 5、G5Answers 歷史回放 1，沒有其他或未知分類。首次並行全方案 13 個 LocalDB 失敗依使用者提供紀錄登錄，未找到原始並行 TRX；本次串行結果不替代那次逐項證據。

整合推送後於 02 §5.2 快轉內容重跑適用守門：文件說明檢查 3,236 檔、0 失敗；篩選守門 3／3；進度頁測試 28／28；`dotnet sln list` 讀回 65 個專案、0 重複，保存於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-rebased-3bd928a0-20261208-2052/dotnet-sln-list.txt`，SHA-256 `ED3D23D2B0FEF53990064B8978FD175F2F7F02CEFBDA575B15FBD1721A47F485`；進度 JS `node --check` 通過。外部雙模型審查仍未完成。

## 2026-12-08 22:01 Asia/Taipei (UTC+08:00)｜M2–M5 離線彩排重跑

目前整合版執行 `Test-Rehearsal-M2ToM5-AllSimulatedStepsPass.ps1`，六組具名 Release 離線測試共 62／62 通過、0 失敗、0 略過，M2-Web-Onboarding 2／2。TRX 與摘要在 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-215905/`。報告已追加到 `wp-reports/GS2-M2-彩排報告.md`。這不代表 03 §6 實機資料準備或 D365 首寫完成；90 的 M2 結果仍待判定，F12 放行、同輪備份、正式甲乙清冊及資源基線仍待補。

## 2026-12-08 21:44 Asia/Taipei (UTC+08:00)｜CR-B-011 原事件經文收據候選審查

線 B 的兩表欄型與複合鍵順序可供離線矩陣驗證，前提是啟用 history optimistic concurrency 並採系統 RowVersion／`IfRowVersionMatches`，Contact 教會關係每次伺服器驗證，`new_selectedon` 明定 `UserLocal`／`DateAndTime` 的 UTC 語意，且 OperationId 對同一原始 Webhook 重送穩定不變。發現「無可用經文不建收據」無法保證同事件在歷史改變後重送仍維持無選擇結果，要求補 terminal no-verse receipt 或等效冪等狀態。90 的 GS-D15 仍待決定，無權威收據保留期間，因此不核定清理或刪除。詳細審查回執在 `wp-reports/GS2-C-CR-B-011-原事件經文收據候選審查.md`。本次未修改線 B 檔案，未建立 D365 plan、未連線或寫入 D365；未執行產品測試，因只新增審查文件。外部雙模型審查維持暫停且未完成。

## 2026-12-08 21:41 Asia/Taipei (UTC+08:00)｜CR-B-011 候選結構審查

已核對線 B 21:31 CR-B-011 提案、01B G2-1 與 01C 結構範圍。兩實體欄位和複合鍵方向可進入離線 SDK 矩陣，前提是明列 history optimistic concurrency、RowVersion `IfRowVersionMatches`、Contact 所屬教會驗證、原 Webhook OperationId 重送穩定性，以及 `new_selectedon` 的 `UserLocal`／`DateAndTime` UTC 語意。兩 Active keys 的順序為 history `(new_tenantid,new_contactid)`、receipt `(new_tenantid,new_operationid)`，所有鍵欄需必填並拒絕不一致的撞鍵結果。

發現一項重播契約缺口：目前「無可用經文不建收據」會令同事件在歷史後續改變時可能得到不同結果。需為無選擇保存同鍵終態，或提供等效冪等結果。GS-D15 在 90 仍為「待決定」，沒有核定 Webhook 收據保存期；不得推定邀請或草稿期限、建立清理排程或刪除收據。詳細逐欄、交易及測試建議見 `wp-reports/GS2-C-CR-B-011-原事件經文收據候選審查.md`。本次沒有修改線 B 檔案，沒有建立 D365 plan，沒有連線或寫入 D365。外部雙模型審查仍依使用者指示暫停。

## 2026-12-08 22:05 Asia/Taipei (UTC+08:00)｜M2–M5 模擬回執補記

整合工作樹缺少 Release 測試輸出時首跑 M2–M5 腳本產生零 TRX，未計為通過。還原並建置 Web.Tests 與 Core.Tests 所需目標後，使用同一腳本重跑，六組具名離線案例 62／62 通過、0 失敗、0 略過。M2-Web-Onboarding 2／2。TRX、log 與 summary 位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-215905/`。ProgressPage 28／28、進度 JS 語法、文件說明守門 3,244 檔及 `git diff --check` 均通過。沒有建立或匯入 D365 彩排資料；90 的 M2 狀態仍待判定。外部雙模型審查仍依指示暫停。

## 2026-12-08 23:15 Asia/Taipei (UTC+08:00) CR-B-013 本地審查

線 C 核對封存 metadata SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`、Core Store 介面及部署器來源。資料列為 OrganizationOwned、Audit=true、optimistic concurrency=true，Active key 欄序按封存 metadata 保留 `(new_periodkey,new_tenantid)`。候選三欄可空且舊資料不回填，Revision 寫入需限於 `1..Int64.MaxValue`；未知提交按同一 Primary ID 完整讀回。現行部署工具不支援 phase 12 既有表新增欄位或自訂 BigInt，未產生 plan、未連線／寫入 D365，正式 writer 維持關閉。文件檢查與編碼檢查通過，本次沒有執行產品測試。

外部雙模型審查因供應商額度不足未完成，且依使用者指示維持暫停。此本地檢查不是已通過外部審查或 D365 發布讀回。
2026-12-08 23:30 Asia/Taipei (UTC+08:00) 補核：本地 phase 12 schema 的 `new_ak_billingperiod` 順序 `(new_tenantid,new_periodkey)` 與封存 metadata 的 `(new_periodkey,new_tenantid)` 不同。尚無新鮮匯出判定差異來源；本地審查維持只讀，沒有按任一順序重建 key 或假定 D365 已變更。

## 2026-12-09 00:02 CR-B-011 離線核對

唯讀檢視線 B `gs2-lane-b` 的 CR-B-011 metadata gate、Dataverse adapter、純協議與合成測試。兩候選表的 UserOwned／Audit=true、Primary ID、versionnumber／optimistic concurrency、Active key 名稱與欄序、history RowVersion CAS 與 receipt Create 同一 ExecuteTransaction 方向符合候選。metadata gate 仍漏必要欄位 RequiredLevel 與 PrimaryNameAttribute，已記錄為需補的本地審查項目並通知線 B。GS-D15 未核定原事件 receipt 保存期或來源重送上限，不核定清理。

沒有執行 D365／LINE 或產品測試，沒有建立 schema plan、修改線 B 工作樹或寫入 D365。外部雙模型審查因供應商額度不足未完成，依使用者指示維持暫停，未標為通過。

## 2026-12-09 00:16 CR-B-011 範圍重播補核

Adapter 以 tenant＋OperationId 查 receipt，而 OperationId 不含 tenant／Contact。若原事件重送時教會歸屬可能改變，現有 Active key 只保證同教會唯一，無法單獨定位原教會 receipt；需由線 B 證明原事件 scope 不可變並提供跨範圍 fail-closed 測試，或調整原事件唯一定位模型。未修改線 B 檔案、未跑 D365／產品測試。外部雙模型審查仍因供應商額度不足未完成。

## 2026-12-09 01:36 CR-B-011 全域鍵與離線矩陣續核

線 B 現行未提交候選已將 receipt Active key 改為全組織唯一單欄 `new_operationid`，history 維持 `(new_tenantid,new_contactid)`。候選符合 UserOwned／Audit=true、Primary ID／Name、RowVersion／optimistic concurrency、必要欄位 RequiredLevel、Selected／NoVerseAvailable 終態及四個父列 Delete=Restrict gate。history RowVersion `IfRowVersionMatches` Update 或首筆 Create，與 receipt Create 位於同一 `ExecuteTransactionRequest`。線 C 定向 Release 測試在測試檔更新後 42／42 通過，輸出 log SHA-256 `A4C3F699B886D6955915A63AEDDCD3002A7A6105364F220A9085ECA8A039940F`。第一次嘗試曾遇測試檔編譯錯誤，未計入成功；未修改線 B 檔案。

GS-D15 尚無權威原事件 receipt 保存期或重送上限，故不核准 TTL、清理排程或刪除。此為離線候選條件式核對，不是新鮮 D365 metadata 讀回、schema 核准或正式來源註冊。未建立 plan、未連線／寫入 D365；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 02:14 CR-B-011 最新候選複核

重新唯讀核對線 B 未提交候選並重跑 VerseReply 定向 Release 測試，42／42 通過、0 失敗、0 略過。欄型、兩表 UserOwned／Audit=true、Primary ID／Primary Name、optimistic concurrency、history Active key `(new_tenantid,new_contactid)` 與全組織 receipt Active key `(new_operationid)`，以及 history RowVersion `IfRowVersionMatches` 和 receipt Create 的單一 ExecuteTransactionRequest 形狀均符合本次離線候選核對。Receipt 全域按 OperationId 查回並核對 tenant／Contact／Channel／終態，四個 Account／Contact Delete=Restrict 關聯均有 fail-closed metadata 測試。此為未提交候選的離線結果，不是 D365 已發布讀回或 schema 核准。90 的 GS-D15 仍待決，沒有權威保存期限或來源重送上限，收據清理維持停用。外部雙模型審查因供應商額度不足未完成。
