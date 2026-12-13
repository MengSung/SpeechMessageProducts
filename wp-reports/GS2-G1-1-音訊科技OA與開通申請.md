# GS2-G1-1　音訊科技 OA 與開通申請（線 A）

## 第一輪結案（05 §2）

2026-12-06 13:35 Asia/Taipei (UTC+08:00)｜當時狀態：自動測試通過（實機待補）。本輪具名定向 11／11，其中兩個目的框架各驗同統編去重；本機真實主機驗同一平台 Channel 的 A／B 申請人並行只建一案、另一人僅得四碼遮罩，互查不見完整案號，並核對 consent、ID Token 身分與重送。兩個申請人此時尚屬平台待審案件。沿用線 C 已發布的兩個 Active 鍵與 CR-A-006，及既有 goodshepherd20 送件、拒重、清理回零和公開入口 HTTP 200 回執。

Release 建置零錯誤。已設定核定的兩個工作站 LocalDB 名稱，以 02 §4 完整離線篩選重跑 32 組 13,685 項，零失敗、零略過、零殘留。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-1/lane-a-resume-20261206-125348/full-verification.json`，SHA-256 `E91BC023FE06C3938AB04FEE1EF2ABC5011BE4E163FA19905FD2A2EF5018D104`。首次全方案執行因漏設電子發票 LocalDB 名稱有 60 項初始化失敗，原輸出仍封存，重跑使用同一受測程式樹。

依 00 §2 第 4 條及 AGENTS.md 自審本包 scope、重送鍵、匿名路由、日誌投影、有界排空與精確清理。未取得外部審查（第二輪補）。外部雙模型審查因供應商額度不足未完成。實機待補依本報告同名段落及 R2-A-001、002、011、012。

### 暫定

本包第一輪沿已核定的 CX-006、C-008、C-014、C-018。沒有新增暫定項目。

## 目前驗收狀態

| 項目 | 實機已驗證 | 待補 |
|---|---|---|
| `Application_D365_CreateReadbackCleanup` | 2026-12-05 09:28 Asia/Taipei (UTC+08:00) 在 goodshepherd20 通過 1／1，含同意時間、兩個替代鍵拒重、兩位申請人並行與精確清理。沿用該次回執。 | 此具名案例已驗收。 |
| SpeechMessage 測試站路由 | 線 C 在 2026-12-05 19:34 Asia/Taipei (UTC+08:00) 於 d26d21cfd 的測試站核對。Webhook GET 回 405、允許 POST，兩個 LIFF 頁回 200。 | T00 簽章正向與 LINE 官方 Webhook 驗證仍待。 |
| `SpeechMessageOaWebhook_EndpointVerify` 與 A0 | 已備具名測試，至今只有離線簽章、重送、宮格上傳與預設設定的合成證據。 | CX-006 等使用者通知 T00 和 SpeechMessage Login Channel 已備妥。線 A 依原測試鎖與當輪部署，先做官方 Webhook 驗證及 A0 預設讀回。申請頁手機操作由 M2 驗收。 |

本包狀態維持進行中。下方原始紀錄保留各時點的前置與驗收證據。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:40 Asia/Taipei (UTC+08:00)｜線 C 於 2026-12-05 19:34 Asia/Taipei (UTC+08:00) 在測試站 d26d21cfd 以公開閘道及 D365APP01 本機嚴格 TLS 核對路由。GET /webhook/speechmessage 回 405，Allow POST。/liff/ 及 /liff/speechmessage/ 均回 200 text/html。GS2-C-G11-SPEECHMESSAGE-ROUTE-ACK-001 的唯讀回執 SHA-256 B8C91D92082ED52CF1A62DE824C5945B9560BF05D5D1F60C86B5013FE2BEEE26 已核對。T00 的 LINE 簽章正向與 EndpointVerify 仍待 CX-006／U1。共同規格與線 A 驗收名稱已在 775319675 同步為 SpeechMessage。

- 2026-12-05 18:46 Asia/Taipei (UTC+08:00)｜線 C 交接 GS2-C-PHASE9-CR-RECONCILE-001。據既有匯出複核 CR-A-001 的地址字串上限 500 與預估人數整數欄，以及 CR-A-003 審核版本整數均已在 goodshepherd20 發布。三欄皆選填以相容舊資料。回執 receipt.json SHA-256 FE42A543D13A952A1289A964DB87B889BB15E9FB16FF60386835EC0ED60D0CEB。 G1-1 既有送件回執沿用。CX-006 的 T00、LIFF 手機及測試站部署待補。

- 2026-12-05 12:27 Asia/Taipei (UTC+08:00)｜使用者採用 Codex CX-006。沿用下列 goodshepherd20 送件與清理回執。實機待補：獨立 SpeechMessage T00 Messaging API／LINE Login、Webhook 驗證及 A0 手機操作。U1 由使用者準備，到期依 C-008。

- 2026-12-05 09:28 Asia/Taipei (UTC+08:00)｜G1-1 的 goodshepherd20 實機送件通過。兩人並行只建立一筆，另一人只取得末四碼且無法讀回案件。已核對同意時間、已發布欄位、兩個 Active 鍵及兩次直接拒重，測試申請清理至零，測試鎖已釋放。T00 與 A0 仍待 U1 及測試站部署。 L3：`Application_D365_CreateReadbackCleanup` 1/1，exit 0。證據 `g11-d365-20261205-092801.log` SHA-256 `E35469D7ECC50662DEC65EECF862B271EBC910CB88D7323929C46D758BECF8A4`。線 C 09:22 交接 `GS2-C-SECOND-READBACK-001` 文件 SHA-256 `8E87259EEFCC11B9AC30430041E8275EFDFB2A61AC9E8111EE64AF2A2D718F79`，套用後已發布 metadata SHA-256 `F34D4C7E516F5345780CAC427B342BEF2DD1C72C969FBA2A91A65DC2D9EBB4E2`。外部雙模型審查因供應商額度不足未完成。

- 狀態：進行中
- 開始：補記 2026-12-04 06:43 Asia/Taipei (UTC+08:00)（原開包時間未記錄）；離線完成：2026-12-04 09:47 Asia/Taipei (UTC+08:00)。
- 本包起點：`89eb8c9870c5315c03e36ce6ac8feb8425f2df2a`。原報告前的程式提交為 `f8198abf9bb218f7d7df24d4d2774a2ff5ce9b42`，工作包首次推送於 `6eaa4edb13383588e9e68341540e5db0e09038b4`。
- 時間盒：3 個工作天。

## 驗收條件

- 2026-12-05 08:00 Asia/Taipei (UTC+08:00)｜C-046 的線 A 與候選同時啟動，各 75 項定向測試通過。線 A SHA-256 `191927464D309C7E48C96400D27CD2D8B8C354356683B2A2978E7B6EACE32971`，候選 SHA-256 `9131281E096C99D8B9CF4C7238568A897101D5D6F267821678F669A980E6EC6A`。

- 2026-12-05 07:56 Asia/Taipei (UTC+08:00)｜使用者已解除 goodshepherd20 停寫（C-037）。待線 C 第二批 CR-A-006 的 `new_consenton` 發布讀回通知後，優先持測試鎖執行 `Application_D365_CreateReadbackCleanup`。兩項 LiveGS2 案例均已確認可選取。U1 所需五項設定尚缺，T00 實機仍待交接及測試站部署。
- 線 A `c36ba03eb` 讓 G1-1 驗收在專案測試身分兩欄都未提供時，借用測試站部署已核定的 goodshepherd20 同組身分。比對完整網址，拒絕部分設定、不同主機及不同埠，既有的 SDK 組織 ID、已發布欄位與鎖前置照常檢查。未複製設定值或建立測試連線。合成定向 20 項、線 A Web Release 690 項通過。定向 SHA-256 `B507654774E96A74CBDDD22BC8A6A20E33537761EAA2C893514290C8DB7D549C`，Web SHA-256 `DE387B4150B943D4DC39D31AC2219754C42F84B315ADC8740EA2FA2E30B556E8`。
- 依 C-046，`b7e4f695c` 將兩個 LIFF 測試的動態埠設定移到清空組態並加入記憶體來源之後。直接放在清空下一行會因缺來源而啟動失敗，調整至既有來源加入後，線 A 定向 75 項通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 01:54 Asia/Taipei (UTC+08:00)｜Core 的同統編併發測試在 net48 實際讓案件末四碼 `0002` 勝出，舊斷言固定預期 `0001` 因而失敗。修正後在放行前擷取兩筆各自的空快照，斷言兩筆均進入原子建單，落敗者只看到實際勝出案的末四碼。等候有單案期限。修正已納入候選 `f8198abf9`。
- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜候選 `f8198abf9` Release 建置 0 錯誤、68 則警告，文件 2,593 檔與編碼 40 檔通過。依 02 §4 首跑有 12,190 項通過、6 項在本機 LocalDB 啟動或連線時失敗。確認 LocalDB 已可接受連線後，以同一候選和篩選完整重跑，32 組共 12,196 項通過，結束碼 0。建置紀錄 `f8198abf9-build-20261205-015357.log` SHA-256 `A446C43B3CAE674E6FAD761BA126A3AD28D5C4E23B482FE4C67D70AF1BBE0233`，首跑 `f8198abf9-offline-20261205-015357.log` SHA-256 `50C7C334E0DDFBF0808B2AE8153DF3D3CA4127E131BD989458E48D24042EF738`，複驗 `f8198abf9-offline-warm-20261205-020223.log` SHA-256 `E6CF47A822CABDD6A4B36DA4ECDAB1DBF2966AF66071645D7ED22648149A5194`。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 01:25 Asia/Taipei (UTC+08:00)｜獨立候選 `9ef9b9161` 以整合版 `db72f4027` 為基線。首輪 Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,195 項通過。建置紀錄 `9ef9b9161-build-20261205-011119.log` SHA-256 `2E866A42E4E691335A0576FE2876AD43F238CED6F6F006128878013D4798502D`，測試紀錄 `9ef9b9161-offline-20261205-011119.log` SHA-256 `C1105975FCC1AD4E65A485CADF469214F25B45643EFA00B4A6B4D6DD2FD74456`。第二輪全跑有一項部署匯出發佈測試失敗，同候選單獨複驗匯出測試 3 項通過，已用 GS2-A-G1-1-EXPORT-PUBLICATION-001 通知線 C。合併前依最終基線重跑完整閘門。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:29 Asia/Taipei (UTC+08:00)｜第二輪全方案離線 32 回合，12,194 項通過、1 項失敗，結束碼 1。`9ef9b9161-offline-20261205-012053.log` SHA-256 `558C5380ACB7A6CCE27F98A6EA63731389FE8519D6CFB58E524BF2DB5DA2853F`。單獨複驗 `9ef9b9161-export-publication-focused-20261205-012300.log` SHA-256 `25E9F36E5EECC33E3551C1754A775248AB4FA0A63E951070531AF03D4B3DB1EC`，結束碼 0。
- 2026-12-05 01:39 Asia/Taipei (UTC+08:00)｜以合成 SDK 先重現實機案例的兩筆競爭寫入共用一個申請人。修正後兩個身分並行，只成立一件，落敗者只取得末四碼。用勝出的關聯查詢仍得到空結果，清理只接受本輪關聯與申請人的原配對，交叉配對整批零刪除。正常回覆與提交後回覆遺失均完成版本條件清理及租約歸還。線 A 提交 `546cb9b4e`，Web Release 離線 603 項，文件 2,584 檔與兩個 C# 編碼檢查通過。紀錄 `two-applicants-lane-web-20261205-013537.log` SHA-256 `A104B9C53E10861A6482D5E83E2673AC166339A2153D6F7636C3BAD02CCE71FE`。
- 2026-12-05 01:39 Asia/Taipei (UTC+08:00)｜以線 C 歸檔的 `goodshepherd20` 已發布匯出複核，SHA-256 `0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C` 相符。`new_tenantapplication` 啟用樂觀並行，兩鍵皆 Active，`new_consenton`、`new_verifiedon` 仍缺。線 C 另回覆 01:23 匯出測試失敗可能符合五秒屏障自動放行，該次紀錄不足以確認原因。
- 2026-12-05 01:44 Asia/Taipei (UTC+08:00)｜獨立候選 `94f6b7f5f` 以整合版 `db72f4027` 為基線。Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後全方案 32 組、12,196 項離線通過，含前一輪失敗的部署匯出案例。文件 2,593 檔、編碼 40 檔、方案清冊均通過。實機測試清冊列出兩項 G1-1 案例，均待實際執行。建置紀錄 `94f6b7f5f-build-20261205-013646.log` SHA-256 `0EAB396056EF872270EA7B397FD865048726D72669F943E836F798487B83C1F4`，測試紀錄 `94f6b7f5f-offline-20261205-013646.log` SHA-256 `B98E9BF8CE372CA0283D4EAC99B35E3B9D243542D569EE5C6727CE099FB94891`。外部雙模型審查因供應商額度不足未完成。

| 測試 | 預期 | 證據等級 |
|---|---|---|
| `ApplyForm_DuplicateTaxId_ShowsExistingCase` | 同統編只保留一筆，衝突僅回案件末四碼 | L0，Core 假資料層 |
| `ApplyForm_ConcurrentSameTaxId_OneOpenCase` | A／B 同時送件只成立一筆；另一位只取得末四碼 | L2，Kestrel 與原子假資料層；L3，goodshepherd20 讀回通過 |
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

### CX-006 官方 Webhook 與 A0 實機清單（待 T00）

以下是就緒後逐項勾核的實機清單。沿用 `Application_D365_CreateReadbackCleanup` 的既有 `goodshepherd20` 送件、雙鍵拒重及零殘留回執。這一輪先完成 Webhook，再做 A0。

1. **核對交接與站台。** 等 T00 Messaging API、SpeechMessage Login Channel／LIFF App 就緒通知，以及維運給同一 `GoodShepherd2Test` 的部署 SHA、受權 Host 組態來源、站台執行身分與回復回執。只用交接結論及公開讀回核對 HTTPS 主機、`/health/ready`、`/liff/speechmessage/`、固定 `/webhook/speechmessage`，並確認授權的 T00 與 T01／T02 不同。就緒後才用核定的執行程序載入工作站交接，證據不得含 token、Channel Secret、私有組態值或完整申請資料。缺同輪權威資料即停。
2. **取得鎖與建立清冊。** Webhook 具名測試自行依 `test-env-d365.lock` → `test-env-line.lock` 取得，呼叫端不重複持同一鎖。A0 的受控程序依同一順序取得；若所核定的程序另須寫平台 SQL，則在 D365 與 LINE 之間取得 `test-env-sql.lock`，並反向釋放。D365／SQL 一般實機窗口各 15 分鐘，LINE 30 分鐘。先記本輪時間、站台 SHA、T00 Channel、操作識別、鎖與原狀態。A0 階段開始前重新讀回原預設、正式宮格 ID、別名及有無既有 A0，以防前後兩個持鎖窗口的基線已改變。
3. **執行官方 Webhook 驗證。** 僅選 `SpeechMessageOaWebhook_EndpointVerify`，篩選 `Category=LiveGS2&WP=G1-1&FullyQualifiedName~SpeechMessageOaWebhook_EndpointVerify`。預期嚴格 TLS 健康 200、官方權杖驗證回同一 T00、原設定若已有值即為核定網址且 `active=true`。若端點原本未設定且核定窗口允許初建，先保存單次設定意圖；回覆不明只讀回原操作。官方測試須回 `success=true`、下游狀態 200，結束再讀同一 T00、同一網址且 `active=true`。封存基線、操作／驗證回執、最終讀回及雜湊；若結果未知或現況不符，停止 A0 並交維運從基線核銷。
4. **佈建並讀回唯一 A0。** 確認核定的受控程序只收到 A0 預設定義，先核對既有同一 A0 是否可沿用。若必須建立，先立操作意圖，再讀取本輪正式宮格 ID，讀回核定 PNG 上傳成功後才設為預設。預期同一 T00 的預設 ID 等於本輪 A0 ID，官方宮格明細逐一對到核定 LIFF App 的 `/apply/`、`/pricing/`、`/trial-help/`、`/faq/`、`/contact/` 五個固定 URI 動作；對應公開站內入口以嚴格 TLS、無轉址的匿名 GET 讀回 200。遇歸屬歧義、缺回執或結果未知，保留原意圖，按原 ID 查回。完整 catalog 同時含 3a，須用可驗證的單張受控入口。
5. **按清冊收尾。** 記原 Webhook 狀態與前後回執、本輪是否初建、原預設 ID、本輪 A0 ID、上傳及預設回執、前後別名／宮格清冊、五個入口 HTTP 結果，以及本輪臨時資源與清理結果。成功時保留驗收要求的正式 T00 Webhook 與 A0 預設，逐項確認原 3a 與既有宮格未變。回復僅在核定範圍內按原基線處理，先恢復並讀回原預設，再移除清冊證明為本輪新建的暫用宮格／別名。Webhook 設定不明時保留單次意圖並交維運核銷。收尾讀回原主鍵與零額外殘留，釋放 HTTP／串流與鎖，記最後狀態。實際手機申請頁由 M2 依 03 §5 辦理。

本次只完成清單。官方驗證、A0 讀回與手機操作仍待各自的實機回執。

- 2026-12-04 17:03 Asia/Taipei (UTC+08:00)｜已準備 `SpeechMessageOaWebhook_EndpointVerify`。沿用官方驗證、先保存設定證據、至多一次初建及讀回流程。請求限於音訊科技測試 OA 的固定 `/webhook/speechmessage` 路徑。T00 線上驗證需要已部署的測試站、U1 User Secrets，以及依 D365 → LINE 順序取得的線 A／G1-1 鎖。一般執行排除兩項實機案例，明確 `Category=LiveGS2&WP=G1-1` 可選到兩項。T00／T01 探測專項 17 項、Web Release 一般測試 518 項通過。

- 2026-12-04 16:55 Asia/Taipei (UTC+08:00)｜已準備 `Application_D365_CreateReadbackCleanup`。以固定測試組織名稱與 ID 核身，核對已發布的同意時間欄位與兩個 Active 鍵後，才會經 Core 送出一筆合成申請、讀回及重送，並直接驗兩個替代鍵的拒絕結果。收尾只查發出的兩個關聯及本輪申請人和合成立案字號，重複鍵失效時可逐筆清理，SDK 刪除故障時停止並淘汰該連線。三項合成清理測試、一般 Web Release 516 項通過。實機案例已由測試探索確認，因仍待線 C 正式交接與 CR-A-006 欄位讀回，本輪未連線執行。
- G1-1 實機 D365 執行條件為線 C 已發出 goodshepherd20 交接、同意時間欄位已讀回、已取得線 A 的 `test-env-d365.lock`，且好牧人測試 Host 的 User Secrets 有核定 SDK 身分。鎖用途為 `purpose=LiveGS2`。持鎖時在測試專案以 `--filter "Category=LiveGS2&WP=G1-1&FullyQualifiedName~Application_D365_CreateReadbackCleanup"` 執行，確認最後的零殘留輸出後才記為通過。
- 2026-12-04 18:40 Asia/Taipei (UTC+08:00)｜合成 SDK 驗證實機前置條件。錯誤組織 ID 在查中繼資料前即被拒絕，缺 `new_consenton` 或索引未 Active 亦停止。前置與清理專項 7 項、Web Release 一般測試 545 項通過。實機送件仍待線 C 正式交接與欄位讀回。

- 2026-12-04 16:25 Asia/Taipei (UTC+08:00)｜等線 C 在協作檔發出 goodshepherd20 讀回交接通知。收到後先接 G1-1 申請流程，核對欄位及兩個 Active 鍵，再依測試環境程序執行申請實機驗證。
- 2026-12-04 16:34 Asia/Taipei (UTC+08:00)｜比對線 C 候選清單與 adapter，確認新送件必用的同意時間 `new_consenton` 未列於候選。已提出 CR-A-006，請線 C 於交接確認欄位及讀回狀態。申請查詢已改用專用 SDK 欄位投影，保留同意時間、RowVersion 及兩個替代鍵，將 G1-2 專用決定欄位留於審核查詢。加嚴回歸斷言在修正前失敗，修正後 Onboarding Release 58 項通過。

- 線 C 先核定並讀回 `new_tenantapplication`、兩個既有替代索引鍵及 CR-A-001。讀回後核對映射，再用獨立合成申請做 D365 建立、並行去重、讀回與精確清理。線 A 已提交變更單，驗證階段使用假資料層。
- U1 還缺測試 T00 Messaging API Channel 與 SpeechMessage Login Channel。依轉使用者 C-008 等待使用者設定，對應提問保留「待處理」。準備後取得 `test-env-line.lock`，核對測試 T00 頻道身分與 LIFF App，執行 Webhook verify，再由手機按 M2 驗收申請頁。
- A0 實機佈建只在 T00 就緒、站內交接核對、官方 Webhook 驗證及適用測試鎖具備後執行。共用工作流程須在受控維護執行範圍只接收唯一 A0 預設定義。預先讀回同一 T00 現有宮格、別名與預設，辨識既有正式宮格主鍵，有歧義即停；先保存原預設與本輪操作回執，再讀回 A0 預設及固定五個入口。3a 另循 G1-2／G1-3。現行完整 catalog 含 A0 和 3a，現行站台來源缺 3a 最終付款頁及付款端點接線。本輪只核對來源及既有定向測試，T00 遠端尚未佈建。

## 決策與資源基線

- 2026-12-05 01:02 Asia/Taipei (UTC+08:00)｜G1-1 候選 `42be4754f` 同步 G2-0 合併版 `db72f4027`。Web Release 離線 491 項、文件 2,593 檔、編碼 40 檔通過。全方案 12,142 項屬上一基線，實機待解除停寫與 `new_consenton` 發布讀回。

- 2026-12-05 01:00 Asia/Taipei (UTC+08:00)｜G1-1 候選 `2494212c3`（基線 `f4003feab`）Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,142 項通過。建置紀錄 `2494212c3-build-20261205-005144.log` SHA-256 `410E43CF4C57C548B70E0F64BA484513AFB47BE571DCC54C9C7B5D2F4F9EFDCC`，測試紀錄 `2494212c3-offline-20261205-005144.log` SHA-256 `9836ECAC533BA4441D5D04453B3B86B16521DF2DEF3B03C0CEDFDDDD3927FC76`。

- 2026-12-05 00:49 Asia/Taipei (UTC+08:00)｜G1-1 候選 `1e631aeb5` 同步線 C 的 G1-8 合併版 `f4003feab`，Web Release 離線 491 項、文件 2,583 檔、編碼 40 檔均通過。合併前依 02 §4 重跑最終基線的全方案守門。實機待解除停寫與 `new_consenton` 發布讀回。

- 2026-12-05 00:41 Asia/Taipei (UTC+08:00)｜候選 `64e29f593` 的 Release 全方案建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,083 項通過。包含本次新增的合成並行送件與回覆遺失清理測試。 建置紀錄 `64e29f593-build-20261205-003208.log` SHA-256 `4984DE7DF5EC4E33B2A69A36954094CBBE403857935E757A3D32AA28F55E2545`，測試紀錄 `64e29f593-offline-20261205-003208.log` SHA-256 `594D159B63C6A5D9C91091F59569C1572DEC888662482AF0ECE4FE2BCC71C233`。

- 2026-12-05 00:28 Asia/Taipei (UTC+08:00)｜G1-1 以合成 SDK 讓兩筆送件都先讀到空清單，確認資料庫替身只允許一筆寫入；另模擬提交後回覆遺失，保留原逾時並以版本條件清理。兩種結果均零殘留、全部租約歸還。並行啟動兩工作樹 Web 全套時，既有 LIFF fixture 競用本機 5000 埠。逐一重跑後，候選 487 項、線 A 600 項均通過。實機待解除停寫與同意時間欄位發布讀回。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 00:20 Asia/Taipei (UTC+08:00)｜G1-1 候選 `a76e0310d` 已同步 G1-0b 合併版 `85ebdedad`。實機案例新增兩筆並行送件、只成立一筆、另一筆只回末四碼、勝出列讀回及原關聯重送。兩筆操作均結束才以原資料列版本條件清理。全方案 Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,081 項通過，文件 2,566 檔、編碼 40 檔通過。實機並行及零殘留須等停寫解除與 `new_consenton` 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 證據 `a76e0310d-build-20261205-001137.log` SHA-256 `EC77C169135F06634E4B944494141E3739C8BEA71ECC6A7C1B50DA07AC4E2234`，`a76e0310d-offline-20261205-001137.log` SHA-256 `8EB86DB16243BD46F94B9EFB93CC3F066A5798126786B0AB516442BBB5312399`。

- 地址與預估會友數依規劃書納入新送件。兩個 D365 欄位維持選填的變更提案，歷史記錄可留空。A0 包含原規劃五個入口。詳細決策見線 A 決策紀錄。
- Kestrel 停止後測試埠可重綁；T00 測試在銷毀 Host 前確認佇列保留槽、在途 handoff 與 scope 回到零，停止後 worker 為零。A0 使用者狀態限單一背景事件範圍。

- 2026-12-04 19:40 Asia/Taipei (UTC+08:00)｜已保全獨立候選 `259d068a20a1a5be91e568da8581c85a6ecf4da6`，以整合分支 `5f4b5c522` 為底，包含 G1-1 與 C-022 的送件初始版本。Web Release 離線 481 項、Core 離線兩目標各 435 項、LIFF JavaScript 136 項通過。Core 的 net462 與 net10.0 分別建置成功，檔案說明 2,540 份、編碼 40 份無異常。測試清冊可選到兩項 G1-1 實機案例。線 C 回報 SQL 嚴重性 25／2905 繼續停寫，仍待正式讀回交接才開始 goodshepherd20 送件驗證。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:01 Asia/Taipei (UTC+08:00)｜接收線 C 的唯讀交接 GS2-C-G1-0B-READBACK-001。驗證交接文件與 metadata 匯出 SHA-256 均相符。依候選的 18 個申請投影欄位逐項核對，確認地址、預估會友數、初始審核版本與兩個完整 Active 替代鍵均已讀回，送件必用的 `new_consenton` 缺席。G1-2 用的 `new_verifiedon` 也缺席，已列 CR-A-006。待同意時間欄位發布讀回與停寫解除後，先做 G1-1 實機送件及零殘留驗證。
- 2026-12-04 20:01 Asia/Taipei (UTC+08:00)｜候選 `259d068a` 全方案 Release 建置完成，68 警告、0 錯誤。第一輪全方案測試缺少核定電子發票 LocalDB 名稱；以本程序的 `EInvoice_LaneA_Test` 及 `GS2_LaneA_Test` 沿用原篩選重跑，32 個回合共 11,943 項通過、0 失敗。線 A 證據目錄的 `259d068a-solution-offline-localdb.log` SHA-256 為 `BBD9742CC8DADB9D856F24172952EB48FB626170F957AA3B7BF148ACED1B0145`。
- 2026-12-04 22:33 Asia/Taipei (UTC+08:00)｜更新候選為 `9ab9a8cf3`。實機清理每列先核對本輪資料與資料列版本，再以正式主鍵及 RowVersion 條件刪除。模擬第二列缺版本時零刪除，首筆刪除逾時或版本衝突時保留原故障並停止後續刪除。候選清理與前置測試 9 項、線 A Web Release 離線 596 項通過。D365 仍停寫，CR-A-006 的同意時間欄位發布讀回及實機送件待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 22:43 Asia/Taipei (UTC+08:00)｜候選 `9ab9a8cf3` 以 02 §4 篩選執行全方案 Release 測試，30 個測試回合通過，含好牧人 Web 483 項。漏設電子發票 LocalDB 名稱使另外兩個回合共有 60 項失敗。補上 `EINVOICE_TEST_DB=EInvoice_LaneA_Test` 以原篩選補跑兩個專案，分別 118 項與 99 項通過。同一候選合計 11,945 項已通過，合併前仍須依 02 §4 重跑單次全方案守門。
- 2026-12-04 22:54 Asia/Taipei (UTC+08:00)｜候選 `9ab9a8cf3` 使用兩個核定 LocalDB 名稱重跑全方案，32 個回合共 11,945 項通過，證據 `9ab9a8cf3-solution-offline-20261204-224344.log` SHA-256 `4F970AFC67E62EA67DE323E77517C47968EA64129E0FCDDEE19B8F78FF6D1E8C`。新候選 `bec8100bf` 加上資料列版本條件的實機前置。缺少或未啟用條件時拒絕送件，候選 Web 離線 485 項與線 A 598 項通過。合併前須依最終內容重跑全方案。
- 2026-12-04 23:15 Asia/Taipei (UTC+08:00)｜候選 `bec8100bf` 依 02 §4 篩選及兩個核定 LocalDB 名稱跑完單次全方案 Release 測試，32 個回合共 11,947 項通過。證據 `bec8100bf-solution-offline-20261204-230622.log` SHA-256 `4663BEA99BA451921E2192E86B8ECA03091DCA4B820444DA63921413B26029D3`。線 C 的測試組織仍停寫，`new_consenton` 尚待發布讀回。
- 2026-12-04 23:23 Asia/Taipei (UTC+08:00)｜候選 `bec8100bf` Release 增量建置 0 警告、0 錯誤。探查清冊找到兩個 G1-1 實機案例。U1 交接僅檢查欄位有無，T00 與 SpeechMessage Login 所需的 5 項本機設定皆未提供。兩個實機案例維持待補。外部雙模型審查因供應商額度不足未完成。

## CX-032 合併前複驗

2026-12-06 09:15 Asia/Taipei (UTC+08:00)｜CX-032 線 A 單線守門。線 C 依 GS2-C-CX032-CLEAN-BASE-001 複驗 0b1f3f09f。線 A 在該基底的候選 92e27d52f，Git 樹 c8c98903d31805fee2b598d20d833e9ee13bbe48，Release 建置 0 錯誤、68 警告。完整離線測試 32 組 13,361 項通過，零失敗及略過。檔案說明、異動編碼、方案清冊及進度測試通過。

沿用 goodshepherd20 送件、替代鍵拒重與精確清理的既有實機回執。CX-006 仍待 T00 與官方 Webhook、A0 讀回。 外部雙模型審查因供應商額度不足未完成。

回執 `G1-5/cx032-lane-a-gate-20261206-085847/verification.json`，SHA-256 `E7730C2694C812FD0B1EBDA3EB6ABB33AA3014DB0B31EAAA9A895B0A9928772C`。

- 2026-12-06 09:24 Asia/Taipei (UTC+08:00)｜CX-033／GS2-A-CX007-LANEA-DEPLOY-001。已對照 d26d21cfd 與 8498e62de 的 Program、SpeechMessage Webhook 模組及 SpeechMessage LIFF 靜態入口。這些入口來源相同。仍須等 CX-006 的 T00 就緒通知，核對當輪的實際組態與官方 Webhook，再讀回 A0。現有 goodshepherd20 送件、雙鍵拒重及清理回執繼續適用。 回執 `G1-3/cx007-public-config-identity-20261206-092119/public-config-identity.json`，SHA-256 `DF5E3779B69AADED4DDDEB6FCE727DEC7CC34C9FCADD5D3CBECAB9E9C5832DE7`。

- 2026-12-06 09:30 Asia/Taipei (UTC+08:00)｜CX-006。GS2-A-CX006-HOST-PROFILE-001。工作站 Handoff 與測試站 Host 使用不同 User Secrets 來源。已部署與現行整合腳本各接受一組合成 CRM 基線，並拒絕 T00／SpeechMessage Login 的五鍵單鍵及整組，合計 12 項。請線 C 核對既有受權的 Host 交接路徑；待 CX-006 的 T00 就緒通知。CX-033 只處理公開試用設定。此次只執行本地驗證器，現場私有設定未讀。 回執 G1-1/t00-host-profile-guard-20261206-092806/verification.json，SHA-256 A7D6CFF859B30C4C86D57DB9A2CFD061D062BF4BD7F2B9A37E7A707906D14673。

- 2026-12-06 09:34 Asia/Taipei (UTC+08:00)｜GS2-A-G11-A0-ONLY-001。核對已部署 d26d21cfd 與整合 cbfd12a62，兩版完整 catalog 與同步程式相同，完整同步會處理 A0 及 3a。d26d21cfd 尚無 3a 最終付款頁。沿用離線 SpeechMessageOaA0_Provisioning_AssignsDefaultAfterUpload 的唯一 A0 catalog 驗證，受控操作仍待 CX-006 及線 C 的測試主機交接。回執 G1-1/a0-3a-scope-20261206-093331/verification.json，SHA-256 B42F78749BCE85701E42E8D819E494C83604E65346D126233251D4BBA7FF10EE。

- 2026-12-06 09:38 Asia/Taipei (UTC+08:00)｜接線 C 的 GS2-C-CX006-HOST-PROFILE-REPLY-001。已重算線 C 回執雜湊並核對同一部署工具版本。核定計畫、現有工具及測試交接仍未找到 T00／SpeechMessage Login 的站內安裝路徑。等維運交既有受權路徑與回復證據。若無，依線 C 回覆在 T00 就緒後另提最小方案。CX-033 仍限公開試用設定。線 C 回執 G1-1/cx006-lane-c-profile-source-20261206-0934/verification.json，SHA-256 77499DF1CFBAA80476A8036F135EDD5CC74CED2B2A26FE7BB4856FE99C82A6FC。

- 2026-12-06 09:55 Asia/Taipei (UTC+08:00)｜GS2-A-CX006-PUBLIC-A0-001。既有測試站以嚴格 TLS 匿名 GET 讀回健康、SpeechMessage LIFF 根及五個 A0 入口皆 200。3a 中繼頁 200，最終啟用頁 404。公共入口可達只作 CX-006／CX-033 的前置證據。T00 就緒通知、Host 交接、官方 Webhook、LINE 預設宮格及手機均尚待，各自核對。部署記錄無變動。回執 G1-1/cx006-public-a0-preflight-20261206-095403/verification.json，SHA-256 B95B24F9D53245958B521233FC68D1B117B3C81D4B74627C983433050E198241。

## 2026-12-13 16:17 Asia/Taipei (UTC+08:00)｜依第一輪「已接 D365」新定義核對

依使用者 15:57 決定，G1-1 保留「實機待補（已接 D365）」：本包正式申請 adapter 已在 goodshepherd20 對申請表完成寫入、讀回、併發拒重與精確清理，`Application_D365_CreateReadbackCleanup` 於 2026-12-05 通過 1／1，測試申請清理至零。官方 Webhook、T00、A0 與手機驗收列第二輪，不阻擋本包資料端狀態；執行時仍要求有效簽章與權威，不以假權威放行。外部雙模型審查因供應商額度不足未完成。
