# GS2-G1-1　音訊科技 OA 與開通申請（線 A）

- 狀態：進行中
- 開始：補記 2026-12-04 06:43 Asia/Taipei (UTC+08:00)（原開包時間未記錄）；離線完成：2026-12-04 09:47 Asia/Taipei (UTC+08:00)。
- 本包起點：`89eb8c9870c5315c03e36ce6ac8feb8425f2df2a`。合併候選基於 `db72f4027`，報告前程式 SHA 為 `f8198abf9bb218f7d7df24d4d2774a2ff5ce9b42`。
- 時間盒：3 個工作天。

## 驗收條件

| 測試 | 預期 | 證據等級 |
|---|---|---|
| `ApplyForm_DuplicateTaxId_ShowsExistingCase` | 同統編只保留一筆，衝突僅回案件末四碼 | L0，Core 假資料層 |
| `ApplyForm_ConcurrentSameTaxId_OneOpenCase` | A／B 同時送件只成立一筆；另一位只取得末四碼 | L2，Kestrel 與原子假資料層；D365 讀回待補 |
| `ApplyForm_WithoutConsent_Rejected` | 回 400，資料層零寫入 | L2，Kestrel |
| `ApplyForm_UserIdFromIdTokenNotBody` | 儲存的申請人只取自驗證後 ID Token | L2，Kestrel |
| `ApplyForm_Resubmit_SameCorrelation_Idempotent` | 同一簽發識別重送回原案件，只建立一筆 | L2，Kestrel |
| `ApplyForm_TwoApplicants_CannotSeeEachOther` | 另一帳號查無案件資訊與原識別 | L2，Kestrel |
| `SpeechMessageOaWebhook_BadSignature_Rejected`、`SpeechMessageOaWebhook_Replay_ProcessedOnce` | 錯誤簽章回 401；有效事件重送只處理一次 | L2，Kestrel、共用驗簽與有界背景佇列，使用合成 LINE 資料 |

## 閘門與審查

- 先前外部審查未取得：02 §4 指定 Claude 單模型，復原入口曾兩次回報月額度用盡；可識別執行紀錄為 `20261204-055815-gs2-g1-1-lane-a-reviewer`。後續命名審查已重新取得 Claude 輸出，依下列記錄處理。
- 命名更正：依使用者 2026-12-04 08:58 指示及 Claude 代決 C-018，程式識別為 `SpeechMessageOa`，Webhook 固定路徑為 `/webhook/speechmessage`，LIFF 根為 `/liff/speechmessage/`，Login Channel 組態鍵為 `ThreeProducts:Line:SpeechMessageLogin`。中文顯示名稱維持「音訊科技」；不提供舊路由或舊鍵別名。此為對計畫 01A 舊路徑拼寫的修正，並保留 C-014 核准的 A0 五路由行為。
- 本地審查發現跨登入沿用表單識別及資料層錯誤被誤判為輸入錯誤。已分別以 24 小時帳號／Channel 綁定的表單識別，以及獨立輸入驗證例外修正；受影響測試含不同帳號直接送件、無效表單識別、重送、一般 500 與零資料列洩漏。
- 2026-12-04 09:46 Asia/Taipei (UTC+08:00) 離線結果：Web.Tests 472/472；Core.Tests `net48`、`net10.0` 各 435/435；Approval.Tests 65/65；LIFF Node 134/134；檔案說明檢查 2,537 份且 0 失敗。2026-12-04 09:46 Asia/Taipei (UTC+08:00) 全方案 Release 建置 0 警告、0 錯誤。測試均使用合成 LINE／D365 依賴，不代表測試站或手機驗收。
- C-018 命名驗證：產品程式與測試對舊英文識別執行大小寫不敏感搜尋，結果為零筆；固定路由為 `/webhook/speechmessage`、`/liff/speechmessage/`，Login 設定鍵為 `ThreeProducts:Line:SpeechMessageLogin`，不提供舊路由或舊鍵別名。計畫 1.0 舊文字保留作歷史依據，依使用者指示留待 1.1 修訂。
- ClaudeOnly 命名審查第 1 輪：CCG 執行 ID `20261204-093331-gs2-g1-1-lane-a-speechmessage-reviewer`，requested backend Claude 成功、無配額降級，發現 1 項 High H1。教會及 SpeechMessage Login Channel ID 若相同，兩端可能接受同一 audience token；已在 `ApplyEndpoints.Add` 的 Host 建置階段加入精確 ID 衝突拒絕，並新增 `ApplyEndpoint_SharedLoginChannelAudience_RejectsHostStartup`。
- ClaudeOnly 命名審查第 2 輪：CCG 執行 ID `20261204-094717-gs2-g1-1-lane-a-speechmessage-r2-reviewer`，requested backend Claude 成功、無配額降級，確認 High H1 已修正，0 Critical／High。外部審查仍是依計畫指定的 Claude 單模型。
- 2026-12-04 09:31 Asia/Taipei (UTC+08:00) 的全方案 Release 建置成功，0 警告、0 錯誤。一般測試未全綠：`SpeechMessage.Invoicing.Tests` 有 54 項因缺少 `EINVOICE_TEST_DB` 失敗；`SpeechMessage.Invoicing.MofGateway.Tests` 有 6 項失敗；`SpeechMessage.Scheduling.Tests` 的一個 `Live3P` 案例因未持有 D365／SQL 鎖拒絕執行；部署測試在並行全方案執行時 1 項失敗，但單獨重跑 3,397/3,397 通過。排除 `Live3P` 後排程一般測試 53/53 通過；`SpeechMessage.Hosting.Tests` 457/457 通過。這些非 G1 結果均未標示為通過。
- 測試執行偏差與清理：一次全域 `--filter` 覆蓋專案 RunSettings，意外選入三項 P4-06 永豐 Sandbox 測試。輸出確認 gateway 呼叫數為 0，合成 Contact、Fee 與 outbound task 在每案結束時清理至零；該輪隨即中斷，沒有付款請求。確認無殘留 testhost，並將本輪啟動的 `MSSQLLocalDB` 停回原本停止狀態。後續全方案執行未帶全域篩選，沿用各專案 RunSettings。
- 完整證據放在 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-1\`。`web-tests-identity-and-menu-scope.log` SHA-256 `2FBFA21D1014CF00034FB85F918DC4A269382B2F591BBC51C455E726B8189C45`；`core-tests-identity-and-menu-scope.log` SHA-256 `2926005E80D00BB20846E9F2AFB5E780C38BA16EBD137655D6D2CBF35C7305B3`；`liff-tests-identity-and-menu-scope.log` SHA-256 `1A6F7C0415668EC770E83166CBD0A4DB52FBA30D167A09E185FA20C708CA303B`。
- 與整合分支 `5f4b5c522` 同步後，以 `4461b6e0c` 重驗全方案 Release：建置 68 警告、0 錯誤；一般測試 32 組件、11,928/11,928。`4461b6e0c-build.log` SHA-256 `3CE8FD139460B14A5ED645B69A9044EE81AFA0221DC28FFD30AF1CE49C140B4D`；`4461b6e0c-test.log` SHA-256 `668700489E7F35D1D01E32E69E094EF6D9679436010F63B5A5AF9C6D05CBD466`。
- 依 C-007，線 C 於 2026-12-04 06:56 Asia/Taipei (UTC+08:00) 在協作表通知已保全舊草稿並清理四項。線 A 核對工作樹乾淨，仍待 G1-0b 結構讀回。整合基底若再有程式變更，合併前依 02 §5.2 重驗。

- 2026-12-04 13:13 Asia/Taipei (UTC+08:00)｜本地新增未登入與啟動失敗的清理驗證。修正後立即關閉頁面範圍，移除監聽器、取消在途請求、清空表單及頁面身分變數，並保持送出按鈕停用。已開始的送出仍可在未知結果時沿用原表單識別重送。LIFF JavaScript 全套 136/136 通過。依使用者指示，這批變更的外部雙模型審查因供應商額度不足未完成。

## 實機待補

- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜線 C 已完成 goodshepherd20 唯讀交接，兩個申請替代鍵均為 Active，該實體已啟用樂觀並行。既有匯出仍缺 `new_consenton`，已列 CR-A-006。待 `GS2-C-PHASE9-ENV-001` 停寫解除並確認欄位發布讀回後，優先持鎖執行 `Application_D365_CreateReadbackCleanup`。T00 線上驗證與 A0 佈建待 U1 及測試站部署，申請頁手機驗收留待 M2。

- 2026-12-04 19:57 Asia/Taipei (UTC+08:00)｜線 C 交接 `goodshepherd20` 的 `new_tenantapplication`，地址、預估會友數、初始審核版本與申請雙鍵均已讀回，雙鍵為 Active。申請必用的 `new_consenton` 尚缺，已請線 C 以 CR-A-006 補入只新增批次。
- 2026-12-04 23:31 Asia/Taipei (UTC+08:00)｜線 C 發出 GS2-C-G1-0B-READBACK-003。已發布結構、檢視及主表單唯讀複驗 3/3，回執提交 `ad486077d`。GS2-C-PHASE9-ENV-001 仍限制 D365 寫入。解除停寫且 `new_consenton` 發布讀回後，優先持測試環境鎖執行 `Application_D365_CreateReadbackCleanup`，驗證建立、讀回、兩鍵拒重與零殘留。
- 候選程式 `bec8100bf` 以 02 §4 排除實機類別，Release 全方案 32 個回合共 11,947 項通過，候選 Web 485 項。證據 `bec8100bf-solution-offline-20261204-230622.log`，SHA-256 `4663BEA99BA451921E2192E86B8ECA03091DCA4B820444DA63921413B26029D3`。驗證入口先讀回組織、申請欄位、雙鍵及資料列版本能力，再寫入合成案件。清理以正式主鍵及資料列版本保護。外部雙模型審查因供應商額度不足未完成，新候選的外部安全審查待補。
- U1 還缺測試 T00 Messaging API Channel 與 SpeechMessage Login Channel。依轉使用者 C-008 等待使用者設定，對應提問保留「待處理」。準備後取得 `test-env-line.lock`，核對測試 T00 頻道身分與 LIFF App，執行 Webhook verify，再由手機按 M2 驗收申請頁。
- A0 佈建使用共用工作流程。於核對測試 Channel 且持鎖的維護程序，借用該測試 Host 的 scoped 服務並執行 `await scope.ServiceProvider.GetRequiredService<ILineRichMenuProvisioningWorkflow>().SyncAsync(cancellationToken)`。核對回報的 A0 項目、預設選單讀回與固定五個入口後保存時間、計數及證據雜湊。A0 catalog 與圖稿已在離線測試驗證，T00 遠端尚未佈建。

## 決策與資源基線

- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜候選 `f8198abf9` 的全方案 Release 建置成功，68 則警告、0 錯誤。首次離線執行有 6 項 LocalDB 啟動或連線失敗，LocalDB 就緒後按 02 §4 完整重跑，32 組共 12,196 項通過、0 失敗。併發斷言依實際勝出案件核對，落敗者僅取末四碼。合成 SDK 另核對兩個案件關聯與申請人範圍，以資料列版本條件清理及歸還租約。外部雙模型審查因供應商額度不足未完成。
- 建置紀錄 `f8198abf9-build-20261205-015357.log` SHA-256 `A446C43B3CAE674E6FAD761BA126A3AD28D5C4E23B482FE4C67D70AF1BBE0233`，完整重跑 `f8198abf9-offline-warm-20261205-020223.log` SHA-256 `E6CF47A822CABDD6A4B36DA4ECDAB1DBF2966AF66071645D7ED22648149A5194`。

- 2026-12-05 01:02 Asia/Taipei (UTC+08:00)｜G1-1 候選 `42be4754f` 同步 G2-0 合併版 `db72f4027`。Web Release 離線 491 項、文件 2,593 檔、編碼 40 檔通過。全方案 12,142 項屬上一基線，實機待解除停寫與 `new_consenton` 發布讀回。

- 2026-12-05 01:00 Asia/Taipei (UTC+08:00)｜G1-1 候選 `2494212c3`（基線 `f4003feab`）Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,142 項通過。建置紀錄 `2494212c3-build-20261205-005144.log` SHA-256 `410E43CF4C57C548B70E0F64BA484513AFB47BE571DCC54C9C7B5D2F4F9EFDCC`，測試紀錄 `2494212c3-offline-20261205-005144.log` SHA-256 `9836ECAC533BA4441D5D04453B3B86B16521DF2DEF3B03C0CEDFDDDD3927FC76`。

- 2026-12-05 00:49 Asia/Taipei (UTC+08:00)｜G1-1 候選 `1e631aeb5` 同步線 C 的 G1-8 合併版 `f4003feab`，Web Release 離線 491 項、文件 2,583 檔、編碼 40 檔均通過。合併前依 02 §4 重跑最終基線的全方案守門。實機待解除停寫與 `new_consenton` 發布讀回。

- 2026-12-05 00:41 Asia/Taipei (UTC+08:00)｜候選 `64e29f593` 的 Release 全方案建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,083 項通過。包含本次新增的合成並行送件與回覆遺失清理測試。 建置紀錄 `64e29f593-build-20261205-003208.log` SHA-256 `4984DE7DF5EC4E33B2A69A36954094CBBE403857935E757A3D32AA28F55E2545`，測試紀錄 `64e29f593-offline-20261205-003208.log` SHA-256 `594D159B63C6A5D9C91091F59569C1572DEC888662482AF0ECE4FE2BCC71C233`。

- 2026-12-05 00:28 Asia/Taipei (UTC+08:00)｜G1-1 以合成 SDK 讓兩筆送件都先讀到空清單，確認資料庫替身只允許一筆寫入；另模擬提交後回覆遺失，保留原逾時並以版本條件清理。兩種結果均零殘留、全部租約歸還。並行啟動兩工作樹 Web 全套時，既有 LIFF fixture 競用本機 5000 埠。逐一重跑後，候選 487 項、線 A 600 項均通過。實機待解除停寫與同意時間欄位發布讀回。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 00:20 Asia/Taipei (UTC+08:00)｜G1-1 候選 `a76e0310d` 已同步 G1-0b 合併版 `85ebdedad`。實機案例新增兩筆並行送件、只成立一筆、另一筆只回末四碼、勝出列讀回及原關聯重送。兩筆操作均結束才以原資料列版本條件清理。全方案 Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,081 項通過，文件 2,566 檔、編碼 40 檔通過。實機並行及零殘留須等停寫解除與 `new_consenton` 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 證據 `a76e0310d-build-20261205-001137.log` SHA-256 `EC77C169135F06634E4B944494141E3739C8BEA71ECC6A7C1B50DA07AC4E2234`，`a76e0310d-offline-20261205-001137.log` SHA-256 `8EB86DB16243BD46F94B9EFB93CC3F066A5798126786B0AB516442BBB5312399`。

- 地址與預估會友數依規劃書納入新送件。兩個 D365 欄位維持選填的變更提案，歷史記錄可留空。A0 包含原規劃五個入口。詳細決策見線 A 決策紀錄。
- Kestrel 停止後測試埠可重綁；T00 測試在銷毀 Host 前確認佇列保留槽、在途 handoff 與 scope 回到零，停止後 worker 為零。A0 使用者狀態限單一背景事件範圍。
