# GS2 M2 彩排腳本

狀態：準備中。2026-12-05 19:35 Asia/Taipei (UTC+08:00) 已查證 M2 worker 基線及 UI 備份前置。待全線 G1 合併、稽核 2 無未處理要停或必修、F12 甲教會接點及 F11 取樣就緒，再依 03 §6 進行實機準備。

## 開始前

1. 線 C 依 02 §6 部署整合分支 HEAD 至好牧人 2.0 測試站。記錄部署 SHA、健康檢查結果及回復版本；保留前一版部署包。
2. 持協作鎖，用部署工具對 goodshepherd20 執行 `ui-export --org goodshepherd20 --solution SpeechMessagePlatformUi`。匯出位置在本輪獨立工作目錄，從原始 XML 樹封存 ZIP，逐一核對當次 UI 元件正式主鍵及套件雜湊。備份 `GoodShepherd2Platform`，保留切換前的部署包。記錄備份時間、SHA-256、回復步驟與證據路徑。
3. 在 `g001`–`g049` 核對兩個未使用代碼，依核定的 F12 銜接登錄為本輪甲、乙。步驟 1–4 以新申請建立正式測試 account。M2 的 F12 原案接點待 GS2-C-M2-F12-HANDOFF-001 核定。開始前備妥 CSV、必要小組資料和權威識別的讀回方式，資料寫入須先確認同一原案及正式 account。
4. 首筆寫入前記錄下列基線。開始前核對兩支手機及測試 Channel 前置，所有手機步驟由使用者執行，模擬步驟由線 C 執行。證據只留必要的筆數、狀態、雜湊及去識別截圖。
5. 依 C-006（03 §6 用語修正），核對甲在步驟 1–3 開通的正式 account 和步驟 5 已驗的同教會管理員，並在步驟 7 前完成備料。使用 tools/GoodShepherd2Test/RehearsalData/members-template.csv。以 G1-8 引擎先驗 20 筆，再確認匯入。由權威讀回核對 20 個正式會友 ID，並確認首兩筆同名、不同電話的會友各有自己的 ID。同檔重送後核對會友筆數與 ID 集合相同。線 C 透過線 B G1-6 牧養節點服務為同一教會建立腳本所需小組。以教會代碼與正式 ID 保存本次建立的會友、匯入批次與小組清冊。M2 資料限範本會友及必要小組。日後有課程情境的彩排由對應功能服務建立課程。

| 欄位 | 實際值 |
|---|---|
| 整合分支部署 SHA／前版部署包 | 待填 |
| UI 與平台資料庫備份 SHA-256 | 待填 |
| 甲／乙測試教會代碼與本次清冊 | 待填 |
| 佇列長度／Hangfire 工作數 | 待填 |
| 各測試 Channel 宮格、alias 與名額數 | 待填 |
| 連線數／D365 各類精確筆數 | 待填 |
| 會友與小組清理清冊、證據路徑 | 待填 |

## 驗收步驟

| 步驟 | 類型／操作者 | 教會 | 操作與預期 | 證據 |
|---|---|---|---|---|
| 1 | 【手機】A | 甲 | 加入音訊科技測試 OA，由 A0 送出申請並勾選個資同意。 | 待審核檢視截圖、手機 B 審核 Flex、關聯事件 |
| 2 | 【手機】B | 甲 | 核驗後按核准，再按一次。第二次顯示已處理，手機 A 換成 3a。 | 兩次結果、單筆審核讀回、3a 畫面 |
| 3 | 【手機】A | 甲 | 點免費試用，完成永豐沙箱綁卡。 | 試用中、配發名額、期滿工作與沙箱結果 |
| 4 | 【模擬】線 C | 乙 | 測試事件走第二間教會申請至啟用。 | 甲乙的名額不同、同 Channel alias 無衝突、兩組讀回 |
| 5 | 【手機】A | 甲 | 收到開通訊息，加入教會 Channel 並使用管理員邀請碼；重送一次。 | 試用管理宮格、可切換會友服務、重送拒絕 |
| 6 | 【手機】A | 甲 | 在管理中心更換 Logo 與名稱。 | 下一則訊息署名、宮格換版前後與服務連續性 |
| 7 | 【手機】A／B | 甲 | 線 C 先交付同一甲教會已讀回的會友名冊及必要小組。A 產生已匯入會友的邀請碼，B 掃教會 QR 並輸入邀請碼。 | 原案與正式 account 相符、匯入批次與會友清冊，一分鐘內看到 ②，正式會友綁定讀回 |
| 8 | 【模擬】線 C | 甲 | 另一位姓名與電話同名冊且無邀請碼的人註冊。 | 僅候選送審、無自動綁定、A 可看審核 |
| 9 | 【手機】B | 甲 | 點「教會消息」。 | Reply 佈告欄與額度前後計數 |
| 10 | 【模擬】線 C | 甲→乙 | 以甲的手機 B 測試身分攜帶乙的代碼存取。 | 拒絕、回應無乙資料、乙寫入計數無變化 |
| 11 | 【模擬】線 C | 甲與乙 | 排空作業，以清冊精確清理本次小組、會友、匯入批次、邀請與測試教會。 | 宮格、alias、名額、邀請、佇列、工作、連線及 D365 筆數回到基線 |

實際執行後，逐步填寫時間、通過／不通過與對應證據。遇到部分清理失敗，保留正式 ID 與清冊，再確認所有已開始作業排空並按同範圍清理。只在每項計數回到基線後記錄清理通過。

2026-12-04 17:08 Asia/Taipei (UTC+08:00)｜離線範本已備妥，SHA-256 為 76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF。G1-8 交易匯入、G1-6 建立小組、測試站資料準備與資源基線仍待執行。

2026-12-04 17:43 Asia/Taipei (UTC+08:00)｜G1-8 彩排載入工具位於 tools/GoodShepherd2Test/Import-Gs2RehearsalData.ps1。從工作站使用固定公開測試閘道 https://gs2-test.speechmessage.com.tw，傳入本次 F12 測試教會代碼及以 SecureString 暫存的當次 LIFF ID Token，先執行預覽。核對 20 筆及前列 SHA-256 後加 -ConfirmImport。以回傳的正式批次 ID 記入清冊，另以權威讀回記錄會友 ID 與基線。

2026-12-04 18:01 Asia/Taipei (UTC+08:00)｜F12 已可在 goodshepherd20 使用 g001–g049。建立彩排教會時，在同一交易加入管理角色的 member-import 租戶範圍讀取、新增、更新權限，於 F12 清理時移除。LINE 通知使用同一匯入批次的 F5 事件鍵，將實際發送紀錄的正式 ID 加入本次清冊並在清理後核對基線。

## 牧養節點與資源清理

- 持 D365 協作鎖安排彩排寫入。先核對已核定的 F12 清冊與開通後同一甲教會的正式 account，以當次有效管理員讀回該管理角色對 member-import 與 new_pastoralnode 的租戶級讀取、新增、更新。以同教會一般會友及非租戶級角色驗證拒絕，並保留角色與權限正式 ID。
- 以線 B G1-6 的牧養樹服務先 GET 目前版本，再用 POST 新增本次腳本所需節點。建立後讀回教會、節點與父節點的正式 ID、pastoral-structure 設定列及稽核事件 ID。彩排資料準備與線 B 的併發驗證分時執行。
- G1-8 的 20 列範本牧養節點代碼均空白，匯入僅讀取需確認的既有小組關聯。若本次腳本新增小組參照，先建立並讀回對應群組，再預覽會友。M2 所需節點與可能的群組連結分別列入清冊。
- 結束時先排空工作並讀回同教會的匯入關聯與牧養版本。依清冊精確清理流程先解除本次的群組／會友關聯，再由葉至根清理本次牧養節點，核對本次建立的 pastoral-structure 設定及測試稽核事件、匯入批次和 F5 發送紀錄。最後使用 F12 清除權限、角色與測試教會並逐項複驗基線。測試稽核資料須能以本次事件及正式 ID 對齊，否則保持清理待補。
- 現有 F12 涵蓋教會、角色、權限、會友、邀請與名額清理。本線已離線核對同回合牧養清冊及匯入通知清理路徑。測試站的實際資料及清理讀回待驗。清理開始前須先確定該工具路徑支援每一類本次資源。

2026-12-04 18:33 Asia/Taipei (UTC+08:00)｜F12 彩排管理員的兩項功能權限通過離線建置與測試。依線 B GS2-B-G1-6-PASTORAL-WRITER-001 記錄唯一寫入路徑與待驗清理。

2026-12-04 19:14 Asia/Taipei (UTC+08:00)｜依線 B GS2-B-G1-6-ROLE-READ-001，F12 建立彩排管理角色時加入 new_role 的 Tenant 級 Read。實機準備時以當次教會管理員身分讀角色清單，核對 admin 的 new_isadmin 為 100000001、member 為 100000000。記錄兩筆角色正式 ID 與權限 ID，執行一般會友及非本教會角色清單拒絕檢核，清理後重驗原基線。F12 離線套件 266 項通過。

## M2 資料建立與清理回執

使用同一回合 GUID 記錄甲、乙測試教會與 Channel。甲的會友與小組必須寫入步驟 1–3 開通的正式 account。寫入前將原案件、F12 核定清冊、正式 account ID、測試旗標、Channel 與有效管理員逐項對齊，並保存同一甲教會的建立與清理清冊。

| 操作 | 正式讀回及清理證據 |
|---|---|
| G1-8 版控範本 | 保存 CSV SHA-256、教會 ID、批次 ID、20 個會友 ID 及建立／更新／略過計數。權威讀回核對同名兩筆的手機欄與主鍵。用同一 CSV 重送後，批次 ID 與 20 個會友 ID 均應相同。 |
| G1-6 必要小組 | 以本輪受驗管理員 GET /api/gs2/admin/settings/pastoral-tree 取得 version，再 POST 同一路徑，傳 expectedVersion、parentId、name。父節點用同一教會讀回的正式 ID，建立根節點時傳 null。保存回應 nodeId、version 與讀回的教會 ID。腳本有群組關聯時，另記群組正式 ID。 |
| 精確清理 | 依清冊核對教會及正式 ID。先處理本輪會友的群組參照，再由葉至根清理節點，最後處理本輪設定、匯入批次與事件。F12 的現有清理涵蓋角色、權限、會友、邀請、名額及教會。牧養節點、匯入批次與相關記錄的正式清理路徑待驗。 |
| 基線回執 | 首筆寫入前及本輪作業排空、精確清理後，用同一部署版本及範圍取樣。各類資源逐項比較。D365 同時用本輪清冊讀回精確主鍵，確認已清除。 |

首筆寫入前以單份回執驗證當輪甲、乙教會各項計數均為零，並保存 `beforeSha256`。Host 與 Channel 照實保留原有資源的計數。首寫核對回傳 0 時才可依當輪核定流程寫入。出現非零教會計數或無法證明歸屬時，停止首寫並補權威讀回。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" --first-write-baseline
~~~

排空過程可用兩份計數回執追蹤變化。彩排結束以後述五份回執命令驗收。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" "<after.json>"
~~~

回執使用 UTF-8 JSON。前後使用相同 organization、organizationId、runId、deploymentSha、workerProcess 與各 Channel 的 lineChannelId。organization 為 goodshepherd20，organizationId 由 SDK 核身讀回，runId 為本輪 GUID，deploymentSha 為該測試站部署的 40 位整合 SHA，capturedAt 使用附時區的 ISO 時間。lineChannelId 使用權威讀回的正式 LINE 數字識別，按字串保存。任兩個測試 Channel 不得用同一正式識別。計數使用非負整數。

| 區塊 | 欄位及取樣方式 |
|---|---|
| host | webhookRetained 取同一好牧人 2.0 測試 Host 的 F11 `webhook.queue.depth` 當時值，包含處理中的佇列項目。activeConnections 取同一 Host 的 `dataverse.leases.active`，計量單位為使用中的 SDK 租約。三個 Hangfire 計數取平台排程來源 `GoodShepherd2Platform.scheduler_goodshepherd2` 的 Enqueued、Processing、Scheduled 各自總數。 |
| channels | 開始前鎖定本輪會使用的 Channel 代碼及已核身的正式 Channel ID。逐一從測試 LINE Channel 完整讀回宮格與 alias 各自總數。availableSlots 以 D365 SDK 在相同 Channel ID 下計數 `new_channelslot.new_slotstatus=100000000` 的可用名額。前後核對相同 Channel ID 與相同範圍。 |
| tenants | 在每個當輪教會代碼下記錄 accounts、contacts、groups、nodes、settings、importJobs、invites、auditEvents、sendRecords、allocations、applications、approvals、paymentIntents、memberDrafts、roles、rolePermissions、roleAssignments。依甲、乙的權威識別讀回筆數。roles 取 `new_role.new_tenantid`；rolePermissions 從 `new_rolepermission.new_roleid` 對到同一教會角色；roleAssignments 檢查 `new_roleassignment` 的角色與會友兩端歸屬，任一端屬該教會即須核對，跨教會關聯使證據無效。三類分別計數，包含停用列。 |

比較器以逐項一致為通過條件，輸出原始回執雜湊及有差異的計數位置。清理驗收還須保存正式主鍵讀回、部署版本、資料庫與 UI 備份、前版部署包證據。

前後在相同的運作狀態取樣，記錄實際測試站版本、程序識別、組織與 Channel 正式身分。workerProcess 含 pid（正整數）與 startedAt（附時區的 ISO 啟動時間）。以 D365APP01 的 GoodShepherd2Test 集區查出當時唯一服務的 worker，在 F11 讀值前後比對相同 PID 與啟動時刻。遇交疊啟動先等單一程序可核身。換程序、PID 被重用或 F11 樣本來源無法確認時，本輪保留清理讀回與原因，資源回到原 Host 基線維持待驗。F11 取 `HostingMeters.GetSnapshot()` 的即時總數，或本次 Host 啟動起即收集的等價計數。中途開始觀測時只收到增減量，應保留待補。首筆測試寫入前先確定兩間教會代碼在權威範圍均未使用，才能記下其初始筆數。HostStopped 收據只佐證停機排空。健康端點只佐證就緒。基線需有執行中各項計數的原始證據。若權威計數來源不可達、資料不完整或讀取仍受停寫事件的維護限制，該欄標實機待補，取得有效證據後才能判定回到基線。

2026-12-04 20:50 Asia/Taipei (UTC+08:00)｜版控 M2 範本已由 G1-8 匯入引擎在合成 SDK 驗證。共建立 20 個獨立會友 ID，兩筆同名的手機號碼不同。重送回原批次與原會友集合，交易呼叫維持一次。基線比較器三項測試通過。測試站備份、開通銜接、小組及精確清理仍待實機。

## 清理逐筆讀回

每輪保存兩份資源基線回執、一份建立主鍵清冊和兩份清理主鍵回執。建立時從各服務收集正式主鍵與教會歸屬，保存在本輪證據資料夾，清理前封存清冊。第一次主鍵讀回在資料已建立、清理開始前執行。第二次在清理後對同一批精確主鍵執行。服務故障、權限拒絕或不完整分頁均須留下待查狀態，只有權威查詢確認找不到該主鍵時才記為不存在。

- 建立清冊與兩份清理回執共用 organization、organizationId、runId 及教會對照，capturedAt 各自記錄封存或讀回的時間。tenants 以本輪各教會代碼對應 account 主鍵。建立清冊的 records 逐筆記錄 entity、id 和 tenantCode。兩次讀回另加布林 present，所有主鍵與歸屬須和清冊相符。甲、乙各有一筆對應的 account 記錄。
- 牧養節點與 pastoral-structure 設定透過 new_tenantid 核對教會。若使用 list，應經 new_pastoralnodeid 驗證節點與教會，並記錄清理前的參照。匯入批次以 new_tenantid、原批次 ID 及檔案雜湊核對。牧養稽核以 new_tenantid、new_eventid 及 new_recordid 對到本輪節點。發送紀錄以 new_tenant、new_product 與本輪通知關聯核對。
- 以線 B G1-6 候選 `5a6c65592` 查核，牧養操作同一交易寫入 `new_tenantsetting` 的 `pastoral-structure`、`new_pastoralnode` 和 `new_auditentry`。每次新增後比對該教會節點主鍵、設定主鍵及版號，以及稽核的 `new_eventid`、`new_entity` 和 `new_recordid`。若屬甲、乙的設定在首筆寫入前已存在，停止首寫，核對選定教會與資料歸屬。小組若有獨立 `list` 主鍵，另核對它的 `new_pastoralnodeid` 與教會。
- G1-8 送達紀錄由 F5 保存在 `new_sendrecord`。用本次匯入正式主鍵推得 `member-import:<不含連字號的主鍵>`，核對 `new_correlationid`、產品、教會、測試 Channel、`new_batchkey` 及正式發送紀錄主鍵。先確認同一事件已終結或對帳完畢，再使用適用的精確清理入口。F5 既有 c121／c124 測試探針限原測試範圍。F12 已納入 `new_importjob`，牧養節點、群組、設定、稽核與 F5 發送紀錄的 M2 專屬清理仍待接線與驗證。
- F12 能執行的清理仍由原工具處理。本輪 G1-6 牧養資料與匯入通知走下述 F12 路徑。其他功能產生的稽核及通知須由來源功能提供清理和讀回證據。計數回復與主鍵不存在兩項都要有證據。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" "<after.json>" --cleanup-before "<cleanup-before.json>" --cleanup-after "<cleanup-after.json>" --created-records "<created-records.json>"
~~~

回傳 0 要求首寫教會各項為零、前後逐項計數相同，且清冊全數查無。回傳 1 表示有計數差異或主鍵殘留。回傳 2 表示首寫教會已有資料，或證據缺漏、跨範圍、時序不符。驗收時核對 `beforeSha256` 與首寫前封存值一致。報告保存建立清冊與四份回執的 SHA-256，正式主鍵只保存在本輪證據資料夾。

2026-12-04 20:55 Asia/Taipei (UTC+08:00)｜資源基線比較工具已可一併核對清理前後正式主鍵。合成驗證覆蓋殘留、跨教會及漏查。實機清理與測試站準備仍受停寫限制。

2026-12-04 21:02 Asia/Taipei (UTC+08:00)｜F12 好牧人彩排教會清理已涵蓋本教會的 G1-8 完成批次。依教會及操作者雙向盤點，核對兩者歸屬、批次類型及檔案 SHA-256。先以同一交易刪批次，再刪本輪會友，並逐筆讀回批次主鍵確認已清除。跨教會兩種故障情境都在 LINE 清理與資料刪除前拒絕。焦點服務測試 32 項與部署離線 3,556 項通過。D365 實機與 F5 通知紀錄清理待驗。 牧養節點、群組、設定與稽核仍須由已核定的清理路徑處理。

2026-12-04 21:20 Asia/Taipei (UTC+08:00)｜離線核對線 B 牧養操作及 F5 通知的正式實體、範圍和讀回識別。M2 尚待清理入口與測試站放行。

2026-12-04 21:24 Asia/Taipei (UTC+08:00)｜離線補驗建立清冊與兩次清理讀回的主鍵集合。兩份讀回同時漏查一筆牧養節點時，命令回傳 2。5 項合成測試通過。

2026-12-04 21:37 Asia/Taipei (UTC+08:00)｜F12 已在離線驗證 G1-8 匯入通知的清理與讀回。同一交易先用 RowVersion 清除發送紀錄，再清除匯入批次與會友。彩排實機清理前須先排空匯入確認與 F5 發送，待確認或待對帳的事件先依 F5 流程處理。F12 刪除後讀回主鍵與同事件空集合。牧養節點、群組、設定、稽核及其他發送來源仍依其證據及清理入口驗收。

### F12 讀取本輪牧養清冊

對每間本輪由 F12 管理的彩排教會，把封存的建立清冊原樣放到部署工具工作樹的 `artifacts/test-tenants/<教會代碼>.m2-created.json`。它與本頁 `--created-records` 使用相同格式與雜湊。核對清冊包含該教會的正式 account ID，逐筆列出本輪建立的 `new_pastoralnode`、`new_tenantsetting` 的 `pastoral-structure`、G1-6 的 `new_auditentry`，以及有建立才列的 `list`。首筆牧養寫入前若已有 `pastoral-structure`，沿用本頁的基線回復流程，該列不列為本輪新建。

在 02 §5 與 §7 允許操作且當輪工作已排空後，走既有 `test-tenant cleanup --org goodshepherd20 --code <教會代碼>`。工具先核對建立清冊與遠端集合。靜態小組只接受本教會的聯絡人，並檢查佈告、出席、門訓、信件等業務關聯。解除本輪會友的小組關聯及靜態成員後，依序清除牧養稽核、小組、由葉至根的節點及本次新建設定。同一交易處理這些 D365 資料，交易後逐筆讀回主鍵及小組成員。保留建立清冊供回執比對及續跑。F12 核對通過後按本頁比較五份檔案。


2026-12-04 21:49 Asia/Taipei (UTC+08:00)｜6 項牧養清理合成案例及完整部署離線 3,568 項通過。測試涵蓋完整清冊、缺清冊、漏列稽核、跨教會子節點／小組成員及仍被門訓引用。D365 9.1 的實際交易及清理後資源基線待停寫解除。

## 開通及邀請產物的讀回

| 資源 | 歸屬與清理證據 |
|---|---|
| 申請 `new_tenantapplication` | 保存本輪的伺服器 correlation ID 及正式案件 ID，用固定產品重查。申請時可能還未建立教會，因此以前述兩個鍵對到本輪教會情境。線 A 的 G1-1 實機案例已有產品、correlation、申請人及本輪立案資料的清理檢查。M2 完整開通則另核對已建立的教會及其下游參照，清理後同時檢查主鍵與 correlation。 |
| 核准單 `new_approval` | 以本輪正式核准單主鍵與權威的型別、subject entity、subject ID 及版本核對。開通案依 C-027 的案件 GUID 與版本配對。平台審核與成員核驗各依自己的權威來源。保存正式主鍵供清理後查證。 |
| 付款意圖 `new_paymentintent` | 只將測試教會與原沙箱訂單所屬的正式主鍵列入。使用原訂單完成查詢對帳後，依來源功能的核准清理入口留下讀回證據。 |
| 邀請與核驗草稿 `new_memberinvite`、`new_memberdraft` | 由正式教會 lookup 查驗本輪資料。草稿另驗相關邀請、會友及核准單。排空或依來源撤銷後處理相依列，再清除本輪測試教會。實機回執記錄正式主鍵與教會範圍。 |


2026-12-04 21:55 Asia/Taipei (UTC+08:00)｜本地比較器已查驗申請、審核、付款意圖及草稿的獨立筆數與正式主鍵。6 項合成測試通過。這些實機資料的清理與讀回仍依線 A、線 B 的來源功能及 D365 停寫狀態。

## 開通後載入的核對點

M2 步驟 1–4 覆蓋新教會的申請至啟用。步驟 7 使用步驟 1–3 啟用的甲教會名冊。以甲的開通回執與 F12 核對原案件、正式 account ID、測試旗標、Channel 及有效管理員，再以同一教會與管理員身分呼叫 G1-8 及 G1-6。若識別無法對齊，保存既有證據，停止該次載入及步驟 7。匯入和小組正式主鍵列入甲的同一建立與清理清冊，清理後驗回甲、乙各自的首寫前基線。

2026-12-04 23:16 Asia/Taipei (UTC+08:00)｜載入腳本以固定英文診斷標示 preview／confirm 及 HTTP 狀態。已用合成回應核對 20 筆預覽、確認、錯誤雜湊不提交，以及三種情境的 CSV 緩衝區清除。實際載入依測試站與 D365 放行安排。

2026-12-05 01:05 Asia/Taipei (UTC+08:00)｜M2 候選 dcde9f559 的 F12 精確清理套件重跑 44 項通過，逐項資源與正式主鍵比對器重跑 6 項通過。全數為離線測試。G1-0b、G1-8、G2-0 的線 C 提交已合併。依 03 §6，仍須等全線 G1 合併且稽核的要停及必修均已處理，再部署、備份、記錄寫入前資源基線及載入測試資料。測試教會、會友、小組及基線欄位待實機填寫，停寫事件見 GS2-C-PHASE9-ENV-001。外部雙模型審查因供應商額度不足未完成。

2026-12-05 01:26 Asia/Taipei (UTC+08:00)｜M2 候選 0ac9725c7 已以 G2-0 整合版 db72f4027 為基準完成 Release 全方案離線驗證。建置 0 錯誤、68 警告，SHA-256 74C7E6BC0060EF403D8597966AE7BC6672979624C595DA58E1E85FD57E8C4D71。測試 32 組共 12,114 項通過，exit 0，SHA-256 4DC62097FC04ABA938A8DFEAF02F5B9AA2BE18F533256F4FA122DE82498062AC。基線比較另跑 6 項通過，文件 2,567 檔與變更編碼 4 檔通過。證據保存在 C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-20261205。實機資料及資源基線待 03 §6 前置與停寫解除。外部雙模型審查因供應商額度不足未完成。

2026-12-05 01:33 Asia/Taipei (UTC+08:00)｜M2 候選 a45d23cee 已對固定 goodshepherd20 組織識別、測試 Channel 與排程選項執行離線部署乾跑。計畫核對 D365APP01、GoodShepherd2Test 站台及集區、9443、備份要求，遠端驗證標記 Pending。部署腳本離線 38 項通過。回執 m2-a45d23cee-deployment-preview.log，SHA-256 131EF26860850AB3EA4D93C29760EC00D3AFEF86B721A4D6BDC1D6F70B995474。

2026-12-05 16:07 Asia/Taipei (UTC+08:00)｜以已合併的 b4236d316 接回牧養清理及資源比較候選，保留線 A／B／C 合成教會代碼、g201 小組長及 CX-008 的單一管理角色授權。F12 定向 296／296，部署套件離線 3,606／3,606，基線比較器 6／6。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/offline-20261205-160315；部署套件 SHA-256 C2F674DD830D6CEFF409AC71E5AA34C55606280820729F8B969868DE31B55F99，資源比較器 SHA-256 FFD6DCBF9A1BC8D16C4976179003CDFA93794BD43043EDCBDB36E2300474DCF5。 本回合未部署測試站、備份或建立彩排資料。待 03 §6 前置，先封存實機基線與備份，再加載會友與必要小組。C-006 為 03 §6 用語修正，M2 不載入課程。

2026-12-05 17:45 Asia/Taipei (UTC+08:00)｜核對精確 M2 候選 c964c7056430d58bd291944840142d3969274ed2，基底 b4236d316209474392538b82d999e3a855dd4fa7。Release 0 錯誤、68 警告，32 組 12,859 項通過，0 失敗、0 略過。檔案說明 2,722 檔、編碼 8 檔、方案清單通過。測試 SHA-256 50277D2FF36466B29E04AFF7C9992DDCDAFA3F5CFE044DF2FA54706286A75EA9，完整回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-20261205-161921。外部雙模型審查因供應商額度不足未完成。

2026-12-05 17:45 Asia/Taipei (UTC+08:00)｜M2 只依 C-006 載入會友與必要小組。步驟 7 必須使用步驟 1–3 啟用的甲。現行 F12 create 會先建一筆試用 account，CX-001 的共用候選只涵蓋 g101–g199。GS2-C-M2-F12-HANDOFF-001 待確認彩排代碼使用同一案件綁定接點。核定前維持同一教會身分檢查及現有方案範圍。

2026-12-05 18:30 Asia/Taipei (UTC+08:00)｜M2 基線按測試站部署 SHA 與正式 LINE Channel ID 核對前後來源，即使資源計數相同，換頻道、換部署或缺來源欄仍拒絕。定向 7／7，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-exact-source，SHA-256 44CCCAB1B427460E9C0888269E2629CD1871DDCD1674A66C8B06E53599EE715C。實機取樣、備份、甲教會接點及載入仍待 03 §6 前置。

2026-12-05 18:56 Asia/Taipei (UTC+08:00)｜M2 取樣複核。合成程序在 listener 加入前已保留 1，listener 累計 0，排空後 listener 累計 -1、程序即時快照為 0。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/observability/meter-listener-20261205-184957/result.log，SHA-256 063F1FDC663577CF5DFFA68ED8F4705A2DF498ED47E050D3CF79985AB9C0D26D。現行 F11 收據的 HostStopped 只證明停機排空。GS2-C-M2-F11-SAMPLE-001 記錄運作中絕對值取樣缺項，實機仍待 03 §6 前置。

2026-12-05 19:06 Asia/Taipei (UTC+08:00)｜M2 基線加入 IIS worker 的 PID 與具時區啟動時刻。確認同一版本發生回收或 PID 重用時，相等計數不會被當成原 Host 的排空證據。定向 10／10，測試 SHA-256 AD33D6A885314FCF7D128BB4EA39DC414531E1940663E1C8EB6B949BF9C17846。D365APP01 19:05 的 GoodShepherd2Test 集區先讀到 Started、0 worker。測試站嚴格 TLS 的 loopback /health/live GET 回 200 後，兩次均讀回相同 PID、啟動時刻與發佈路徑。合成測試與實機身分回執均在 C:/ProgramData/SpeechMessage/evidence/gs2/M2/worker-baseline-20261205-190230，實機身分 SHA-256 23BA1F9337304A057F1DDD9DCC8F5308606C1B8B059F5AFF9FC42173B70B243A。這次取得佇列與租約的取樣來源身分，絕對計數仍待 F11 接點。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:35 Asia/Taipei (UTC+08:00)｜在整合基底 dcc34b26881fe306e0e71c0dc405e71390e68e99 重驗 M2 worker 比對候選 c98c9631e53a3604e0a299d789053e868bad0463。Release 建置 0 錯誤、68 警告。串行全方案 32 組 13,148 項通過、零失敗及略過，SHA-256 1C5FCE26F7A673067119FB28C75FB22A6D10141898BCB62AEC6972901B5650A3。M2 定向 10／10、文件、編碼、方案清單及進度頁 28／28 通過，兩個進度頁均無紅色警告。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-worker-g13-20261205-192128。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:35 Asia/Taipei (UTC+08:00)｜M2 備份前置。以部署工具在隔離目錄從 goodshepherd20 匯出 SpeechMessagePlatformUi，ZIP SHA-256 E1024DB70F043436A8DBDDA7393342D63AB8E1C82DBF1C69F8C59BDABA455F72。8 張主表單和 15 張檢視的正式主鍵集合與既有 G1／G2 回執逐筆相同，覆蓋 Channel 檢視、G1 和 G2 共 23 件，對照 SHA-256 ABEC05877A9242267A69C51A3DA894B9B2A9A355C804D1375F98BD4868C75907。另一白名單 GoodShepherd2Ui 匯出回 1、Dataverse 0x80040217，既有 G1／G2 方案範圍已由正式主鍵確認。已清理隔離暫存並保留原始 ZIP。測試站現行 d26d21cfd 的套件可讀，檔案 SHA-256 89CB71CEC76359E8C990F144998E95F565AD9EA678AB67958D0384687A02EFBC，唯讀回執 SHA-256 D8CA5716BFCBABF058E7A7369C165601A1BFDFFD3513AF860403E30AE4641DAE。完整前置證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/worker-baseline-20261205-190230。03 §6 放行後仍須當次匯出及備份 GoodShepherd2Platform，重驗切換前的版本包。

2026-12-05 19:42 Asia/Taipei (UTC+08:00)｜M2 載入腳本改用工作站可達的固定公開測試閘道。工作站原 9443 預覽路徑逾時，公開 HTTPS 的 preview 與 confirm 兩路 GET 均回 405、Allow POST。路由回執 SHA-256 512D3AA29FC368EB775DDD0EB6DB8BDB759E1EB42677C176B220FC474A16A044。合成 3／3，驗預覽與確認使用相同公開閘道、停用轉址、雜湊不符零確認、CSV 緩衝歸零，SHA-256 2770DEDF43542AECFE503C253FCAFB1C7FD41FF8F57A7DC7A6FBA5417EDE38EE。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/import-gateway-20261205-194016。正式 LIFF 驗證及載入依 03 §6；本輪未送正式憑證或寫入。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:58 Asia/Taipei (UTC+08:00)｜公開測試閘道載入工具 bbb44498163e3987af59d6befc89b745e0db9945 已快轉合併推送，遠端 SHA 與候選相符。該版 Release 建置 0 錯誤、68 警告，32 組 13,148 項通過，零失敗及略過。文件、編碼、方案清單、進度頁 28／28 與兩頁 Chrome 渲染通過。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-import-gateway-20261205-194458，測試 SHA-256 C3CD7C907C2525206499BD1D4A7D628D78F46EA3FDBB1FD71AB5FF946E086748，整合回執 SHA-256 88694F6CFF3F927A3688EE9F585233E36D5A3A10DCE400AB2514F8362959FF5E。依 03 §6，測試站部署、當次備份、F12 接點、同一 IIS worker 的資源基線與正式備料仍待前置齊備。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:06 Asia/Taipei (UTC+08:00)｜以當時遠端整合 HEAD 079be1afc 執行測試站保留原組態的部署乾跑。確認 D365APP01、GoodShepherd2Test 網站與集區、9443、備份要求及遠端驗證仍為 Pending。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/deploy-preview-20261205-200610/dry-run.json，SHA-256 1A05C88D00E91424823BA04F24AC7E988A52C319CFB6AA6226F4675C64CF9164。併核 M2 作業指引，甲開通、備料及清理使用同一正式 account；待 GS2-C-M2-F12-HANDOFF-001 核定後才實作接點與執行。據 02 §4.2，該版程式沿用 bbb444981 的全方案守門。

2026-12-05 21:28 Asia/Taipei (UTC+08:00)｜M2 基線納入角色、角色權限與角色指派三類計數；甲、乙首寫檢查及五份清理回執均拒絕非零教會基線。Python 離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-role-20261205-212852/python-tests.log，SHA-256 C3FC89FADD964AC544A004BB9F138DB4B45D46F899BCF409E8F980E248BD4297。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:42 Asia/Taipei (UTC+08:00)｜M2 基線候選 Release 建置零錯誤與警告，串行 32 組 13166 項通過，零失敗及略過。進度頁自動測試 28 項通過。原始測試回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-role-20261205-212852/release-tests.log，SHA-256 EBF3F7604864185E1423C62C5A021B9E1B012B2670A93BC158881F4626115B69。D365 實機備料待 03 §6 前置。外部雙模型審查因供應商額度不足未完成。
