# GS2 M2 彩排腳本

2026-12-06 17:46 Asia/Taipei (UTC+08:00)｜第一輪依 05 §4。G1 各包均已合併並達「自動測試通過（實機待補）」或更好，且沒有未處理「要停」時，執行當輪模擬。定點稽核意見、手機與最後判定列第二輪。維運原件缺漏寫清冊；可做的合成驗收照跑。需要資料首寫及實際清理的步驟各自核對 F12 核定入口與正式清冊、精確回收和能自取的資源基線。第 8 步已在候選 fa1371980 同一 Host 以甲乙測試身分離線通過，當輪辦理方式見模擬準備與原始測試。

狀態：離線準備中。2026-12-06 01:57 Asia/Taipei (UTC+08:00) 核對 CX-022 F12 設計複審及合成 12／12，M2 資源基線與 F11 來源回執比較器離線 17／17。實機啟動依 03 §6，待全線 G1 合併與稽核 2 無未處理要停或必修。首筆資料寫入前須核對本輪備份、F12 接點放行及發布讀回、甲乙代碼清冊、同一 IIS worker 的 F11 基線，以及同輪排程儲存的 Hangfire 基線。

2026-12-06 04:31 Asia/Taipei (UTC+08:00) 更新。CX-022 合成重跑 12／12。三線離線預檢 6014c4d49 的基線比較器 18／18、宮格清理模型 6／6；宮格清理入口仍待核定，當輪甲乙尚未選碼或載入。正式整合與稽核 2 後，依下列步驟收齊維運與資源基線回執。

2026-12-06 09:19 Asia/Taipei (UTC+08:00)｜本版交接三包證據與 M2 操作規格。F11 取樣與資源基線比較器的擴充已有精確版本的本地守門回執。開始本輪操作前先確認同一部署版已包含所需取樣及比對入口，再依 03 §6 核對維運、F12、首寫前基線及清理。

2026-12-06 10:15 Asia/Taipei (UTC+08:00)｜F11 取樣與 M2 資源基線比對已通過含 G1-4 的整合候選守門，32 組 13425 項通過、定向 Hosting 14／14、Web 6／6、基線 18／18。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx032-lane-c-g14-20261206-0945/verification.json，SHA-256 1B5B07293FA84F5E55209B0DF0DA040C482AD19A52E5A244C174EF38C49E26E3。當輪測試站版本、原工作程序、維運備份及 F11／Hangfire 樣本仍依 03 §6 取回。

2026-12-06 11:42 Asia/Taipei (UTC+08:00)｜會友範本明確固定 Git checkout 的 CRLF。三種 core.autocrlf 設定均取回同一封存 SHA-256 並通過 20 筆合成預覽。相同資料改為 LF 時，載入器在 HTTP 前拒絕。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-crlf-20261206-114206/verification.json，SHA-256 A15C7C11F7A3BD6D4D01712A93C9B0117EEC220F4BF84840B0B26B397098375E。

## 開始前

1. 線 C 依 02 §6 部署整合分支 HEAD 至好牧人 2.0 測試站。記錄部署 SHA、健康檢查結果及回復版本；保留前一版部署包。
2. 持協作鎖，用部署工具對 goodshepherd20 執行 `ui-export --org goodshepherd20 --solution SpeechMessagePlatformUi`。匯出位置在本輪獨立工作目錄，從原始 XML 樹封存 ZIP，逐一核對當次 UI 元件正式主鍵及套件雜湊。依 CX-021 接收當輪 `GoodShepherd2Platform` 維運備份，與切換前的部署包一併核對。
3. 唯讀核對 F12 歷史清冊與當輪權威讀回，在 `g001`–`g049` 選定兩個從未使用的代碼，記入本輪甲、乙清冊。步驟 1–4 以新申請建立正式測試 account。CX-020／CX-022 已有原案銜接設計。實作、發布與 D365 9.1 的父子事務、時基、執行身分和鍵仍待放行與讀回。開始前備妥 CSV、必要小組資料和權威識別的讀回方式，備料前確認同一原案及正式 account。
4. 封存當輪備份及首筆寫入前的資源基線，依本頁首寫比對命令確認回 0，才開始申請、F12 權威保留或其他測試資料寫入。依核定的原案流程，在取得原案件正式 ID 後才保留該案的測試代碼。開始前核對兩支手機及測試 Channel 前置，所有手機步驟由使用者執行，模擬步驟由線 C 執行。證據只留必要的筆數、狀態、雜湊及去識別截圖。
5. 依 C-006（03 §6 用語修正），核對甲在步驟 1–3 開通的正式 account 和步驟 5 已驗的同教會管理員，並在步驟 7 前完成備料。使用 tools/GoodShepherd2Test/RehearsalData/members-template.csv。載入工具先核對版控範本的 CRLF 位元組 SHA-256，再以 G1-8 引擎先驗 20 筆，最後確認匯入。須使用候選提交的乾淨工作樹從 Git checkout 取得範本。範本目錄的 Git 屬性固定 CRLF。開啟預覽前先以 Get-FileHash 核對載入器封存值；不一致時停止，從已驗的提交重新 checkout，再驗雜湊。由權威讀回核對 20 個正式會友 ID，並確認首兩筆同名、不同電話的會友各有自己的 ID。同檔重送後核對會友筆數與 ID 集合相同。線 C 透過線 B G1-6 牧養節點服務為同一教會建立腳本所需小組。以教會代碼與正式 ID 保存本次建立的會友、匯入批次與小組清冊。M2 資料限範本會友及必要小組。日後有課程情境的彩排由對應功能服務建立課程。

| 欄位 | 實際值 |
|---|---|
| 整合分支部署 SHA／前版部署包 | 2026-12-07 23:00 Asia/Taipei (UTC+08:00)｜d3e429379d255e326d9cb3fa3f8a6bdf12744a19，套件 20261207T090635Z-e9ed273ee51f4a1fbce36dece315d768 SHA-256 D131F5177A10591F167A64DEB9A804B13D65470BE7A078F1C22EDA9532B3C6CC。本輪前置部署已驗 live／ready 各 200。 |
| 當輪 UI 匯出與平台資料庫備份的 SHA-256／驗證回執 | 待填 |
| 甲／乙測試教會代碼與本次清冊 | 待填 |
| 佇列長度／Hangfire 工作數 | 待填 |
| 各測試 Channel 宮格、alias 與名額數 | 待填 |
| 連線數／D365 各類精確筆數 | 待填 |
| 會友與小組清理清冊、證據路徑 | 待填 |

### 甲乙教會代碼的歷史證據

甲乙代碼須落於 `goodshepherd20` 的 `g001`–`g049`。線 C 先收集各線及維運保存的本產品建戶、保留、清理及退休回執，核對組織、產品、涵蓋期間、來源保管人和匯總時間。有實際操作但結果未知的代碼仍留待查證。歷史範圍要能覆蓋此測試組織啟用後的 F12 彩排建戶，並核對同範圍的其他已核定建戶路徑。當輪再以已核定的部署工具核對兩碼的帳戶與保留狀態，並封存回執時間與雜湊。任一來源缺漏時，該碼維持待補。原案件及正式帳戶只在執行對應步驟後，以權威主鍵填入同一回合的受限清冊。

| 用途 | 本輪代碼 | F12 歷史證據範圍與回執 | 當輪權威讀回 | 原案、保留與正式帳戶的回執 |
|---|---|---|---|---|
| 甲／步驟 1–3、5–11 | 待選 | 待交接 | 待放行 | 待本輪產生 |
| 乙／步驟 4、10–11 | 待選 | 待交接 | 待放行 | 待本輪產生 |

2026-12-06 00:28 Asia/Taipei (UTC+08:00)｜核對線 A、B、C、整合工作樹與協作證據庫的可讀清冊。既有 F12 清理會移除 `artifacts/test-tenants/<教會代碼>.json`。g102 的原清冊 SHA-256 `E7FC2F9816B3ABCD6234394A0F52CF985AEE65BA1E0B315D22F3BF9FE74115E1` 與清理回執相符，該回執記錄 `cleanupExit=0`、`manifestRemaining=false`，SHA-256 `1919A3A1EBCDFB3E3B9AFDB98D006BE29819CC92E31F129C128FCFA8CD9D7C8C`。g102 屬線 A，僅用來驗證歷史證據必須涵蓋已清理回合。現有可讀證據尚無涵蓋 `g001`–`g049` 全期的歷史清冊，未選定甲乙代碼。交接見 `GS2-C-M2-F12-HISTORY-001`。

### 當輪備份交付與核對

- 03 §6 放行後，由既有維運作業交付 `GoodShepherd2Platform` 備份及來源驗證回執。回執應有 M2 回合、來源主機或執行個體、資料庫名稱、備份完成時間與時區、產物檔名、SHA-256、驗證方法及結果、維運負責人和回復步驟。資料庫驗證由維運交付，線 C 在受限位置核對檔案與回執，禁止登入 D365 SQL 或執行還原。
- 線 C 核對資料庫名精確相符、備份完成及驗證均屬該輪，從受限位置重算產物 SHA-256。用同一個回合識別連結備份回執、該次 UI ZIP 及正式元件清單、切換前部署版本及套件雜湊。回執缺項、雜湊不符或維運未交付時，首筆彩排寫入維持待補，通知維運交付。

正式首寫命令使用回復索引與三份維運原件。回復索引是本輪證據的 UTF-8 JSON，包含 organization、organizationId、runId、deploymentSha（與基線同值）、startedAt（當輪開始時間），以及三個子項：

| 子項 | 權威欄位 |
|---|---|
| ui | solution 固定 SpeechMessagePlatformUi、exportedAt、匯出 ZIP 的 sha256。正式元件清單仍與 UI 原件一併封存。 |
| platform | database 固定 GoodShepherd2Platform、completedAt、verifiedAt、verified 為 true、備份原件 sha256。維運提供備份與驗證原始回執。 |
| previous | site 固定 GoodShepherd2Test、前版 deploymentSha、本輪 retainedAt、前版部署包原件 sha256。 |

各時間須含時區。操作回執的時序在當輪開始後、資源基線封存前，平台驗證不得早於備份完成。sha256 使用 64 位大寫十六進位。比較器以唯讀方式重算三份檔案，驗證本輪組織、部署、回合、備份驗證條件及雜湊後，保存 recoveryReceiptSha256、uiExportSha256、platformBackupSha256、previousPackageSha256。維運來源、有效驗證及回復程序仍由原交付證據證明。
- 既有 UI 匯出、前版套件清點與歷史回執供預檢。當輪重新核對三份產物後再填上表。

## 驗收步驟

依《好牧人 2.0 實作規劃書 Claude 版 v1.2》§14.1 執行。甲的手機步驟及乙的併發模擬由同一回合清冊對照。保留兩組申請、試用及名額的時間與識別，便於讀回併發結果。

| 步驟 | 類型／操作者 | 教會 | 操作與預期 | 證據 |
|---|---|---|---|---|
| 1 | 【手機】A | 甲 | 加入音訊科技測試 OA，確認顯示 A0 宮格。點「申請好牧人」，填表、勾選個資同意並送出。 | 待審核檢視截圖、手機 B 審核 Flex、關聯事件 |
| 2 | 【手機】B | 甲 | 完成核驗清單後按「核准」，再按一次。第二次顯示原處理結果及處理者，手機 A 的宮格換成 3a。 | 兩次結果、單筆審核讀回、3a 畫面 |
| 3 | 【手機】A | 甲 | 點免費試用，完成永豐沙箱綁卡。 | 試用中、正式 Channel 與名額編號、唯一試用期滿工作與沙箱結果 |
| 4 | 【模擬】線 C | 乙 | 與甲的步驟 1–3 同時，以測試事件讓乙走申請至啟用。 | 記錄甲乙執行時窗、各自正式 Channel 與名額編號。確認名額不同，若在同一 Channel 則兩組 alias 皆可讀且無衝突。 |
| 5 | 【手機】A | 甲 | 收到開通訊息，加入教會 Channel 並使用管理員邀請碼；重送一次。 | 試用管理宮格、可切換會友服務、重送拒絕 |
| 6 | 【手機】A | 甲 | 在管理中心更換 Logo 與名稱。 | 下一則訊息署名、宮格換版前後與服務連續性 |
| 7 | 【手機】A／B | 甲 | 線 C 先交付同一甲教會已讀回的會友名冊及必要小組。A 產生已匯入會友的邀請碼，B 掃教會 QR 並輸入邀請碼。 | 原案與正式 account 相符、匯入批次與會友清冊，以成功兌換與手機切換畫面記錄一分鐘內換成 ②，讀回正式會友綁定 |
| 8 | 【模擬】線 C | 甲 | 另一位姓名與電話同名冊且無邀請碼的人註冊。 | 僅候選送審、無自動綁定、A 可看審核 |
| 9 | 【手機】B | 甲 | 點「教會消息」。 | Reply 顯示佈告欄，核對同一教會與 Channel 的原事件只回覆一次，額度前後值相同。第二張固定顯示「本週行事曆資料尚未提供」 |
| 10 | 【模擬】線 C | 甲→乙 | 以甲的手機 B 測試身分攜帶乙的代碼存取。 | 保留拒絕回應與乙寫入前後計數，確認回應無乙資料、計數無變化 |
| 11 | 【模擬】線 C | 甲與乙 | 排空作業，以清冊精確清理本次小組、會友、匯入批次、邀請與測試教會。 | 宮格、alias、名額、邀請、佇列、工作、連線及 D365 筆數回到基線 |

2026-12-06 00:33 Asia/Taipei (UTC+08:00)｜步驟 9 依規劃書 14.1 取 Reply 佈告欄與額度前後相同的證據。規劃書 10.3 的第二張為本週行事曆。goodshepherd20 的已發布匯出於 2026-12-05 22:07 Asia/Taipei (UTC+08:00) 未列 `new_calendarevent`，規劃結構及功能分別在 G3-0、G3-1。`appointment` 有個人請假及簽核欄，缺好牧人 2.0 的教會與受眾欄，禁止用於此卡。行事曆真實資料驗收仍待核定來源或 GS2-C-G1-9-CALENDAR-SCOPE-001 裁定。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/calendar-source-20261206-003303.json`，SHA-256 `EE9E24C889D71C735D8FCF93B2C256D9EB8E16B60F660DC8015D7E59EC89A6CD`。

2026-12-06 08:20 Asia/Taipei (UTC+08:00)｜步驟 9 已接線 B G1-9 本機回執。實際 Kestrel 經 F3 驗簽、Webhook 佇列及教會 dispatcher，錯誤簽章回 401，正確簽章與重送回 200，原事件只 Reply 一次，工作佇列與目錄租約排空。Channel 目錄資料、去重儲存、公告快照及 LINE 傳輸均為合成依賴。彩排仍須記錄同輪測試 Channel、教會、原事件、公告正式主鍵、LINE 回覆與額度讀回，再按本頁清冊清理。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/signed-bulletin-webhook-20261206/verification.json，SHA-256 BD5ADCA53665A46ECA80B6A7FB8DC03400A4C7BCD4763D2BB8108F7AD7B7461A。

2026-12-06 08:25 Asia/Taipei (UTC+08:00)｜CX-028 A 確認 G1 第二張週曆使用核定提示。真實週曆由 G3-0／G3-1 接權威教會與受眾資料。M2 驗公告的原事件單次 Reply、同教會及同 Channel 的推播額度前後不變，以及第二張的核定文字。若須調整計畫既有完成定義，依 00 §2 第 13 條另走補充與核定。

2026-12-06 08:52 Asia/Taipei (UTC+08:00)｜步驟 9 接線檢查。候選 2d3aa4c69 的 CX-028 文案已接上，線 B 合成簽章回執 Web 1,247／1,247。正常 Host 組成目前只有 F9 本人通知來源，週曆存在才註冊補充讀取器，且讀取器要求四類本人通知齊備才能交付公告 Reply。實機前以核定候選的正常 Host 組成核對 Reply handler 可選路、同教會與同一 Contact 的來源可讀，並依 GS2-B-G1-9-REPLY-SOURCES-002 最終核定判斷第三張內容。合成來源提供的成功回覆僅驗文案與傳送路徑。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/m2-step9-source-audit-20261206-085140/verification.json，SHA-256 4C61DFBA725530B6B12C227268148E594F34B94ADA0B33FF1941F14FA3A754CE。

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
| G1-6 必要小組 | 甲教會建一個根牧養節點「M2 彩排小組」。以同教會有效管理員 GET /api/gs2/admin/settings/pastoral-tree，先封存正式節點 ID 集合、設定版本、該次回應的牧養樹 ETag 及教會識別。用同一有效管理員與同一教會發出 POST，將 GET 回應原樣設為唯一的 If-Match，JSON 帶對應的 expectedVersion、parentId: null 與 name。收到成功結果後，保存回應的新 ETag、版本及 nodeId，再重新 GET 比對這三項，確認同一教會、無父節點、層級 1，版本前進一版。另保存設定與稽核正式 ID。缺失、重複或不符的 If-Match 回 412；若收到 409 或結果未知，先按下方規則查清本次結果，再決定是否重送。 |
| 精確清理 | 依清冊核對教會及正式 ID。先處理本輪會友的群組參照，再由葉至根清理節點，最後處理本輪設定、匯入批次與事件。F12 的現有清理涵蓋角色、權限、會友、邀請、名額及教會。牧養節點、匯入批次與相關記錄的正式清理路徑待驗。 |
| 基線回執 | 首筆寫入前及本輪作業排空、精確清理後，用同一部署版本及範圍取樣。各類資源逐項比較。D365 同時用本輪清冊讀回精確主鍵，確認已清除。 |

若新增小組的回覆遺失，先查同教會牧養版本、寫前後節點集合及稽核事件。只有能唯一對到本次寫入才續填正式主鍵。版本衝突或歸屬不明時保留回執並停止重送。腳本沿用獨立的會友邀請步驟，範本的牧養節點代碼留空。

首筆寫入前以單份回執驗證當輪甲、乙教會各項計數均為零，並保存 `beforeSha256`。Host 與 Channel 照實保留原有資源的計數。正式首寫須同時提供 F11 原始 CSV 及其維運來源回執，並完成下列 CX-027 的排程回執核對。命令回傳 0 且當輪前置均齊備後，才依核定流程寫入。出現非零教會計數或無法證明歸屬時，停止首寫並補權威讀回。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" --first-write-baseline --f11-before-csv "<f11-before.csv>" --f11-before-source "<f11-before-source.json>" --hangfire-before-source "<hangfire-before.json>" --recovery-set "<recovery.json>" "<ui-export.zip>" "<platform.bak>" "<previous-deployment.zip>"
~~~

排空過程可用兩份計數回執追蹤變化。彩排結束以後述清理命令提交建立清冊、主鍵讀回、前後原始 CSV 及來源回執。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" "<after.json>"
~~~

回執使用 UTF-8 JSON。前後使用相同 organization、organizationId、runId、deploymentSha、workerProcess 與各 Channel 的 lineChannelId。organization 為 goodshepherd20，organizationId 由 SDK 核身讀回，runId 為本輪 GUID，deploymentSha 為該測試站部署的 40 位整合 SHA，capturedAt 使用附時區的 ISO 時間。lineChannelId 使用權威讀回的正式 LINE 數字識別，按字串保存。任兩個測試 Channel 不得用同一正式識別。計數使用非負整數。

| 區塊 | 欄位及取樣方式 |
|---|---|
| host | webhookRetained 取 CX-019 的 `webhook.queue.depth.current`，包含處理中的佇列項目。activeConnections 取同一 Host 的 `dataverse.leases.active.current`，計量單位為使用中的 SDK 租約。三個 Hangfire 計數取經核定的平台排程來源 `GoodShepherd2Platform.scheduler_goodshepherd2` 的 Enqueued、Processing、Scheduled 各自總數。 維運須交本輪同一取樣時段的來源及三項回執。 |
| channels | 開始前鎖定本輪會使用的 Channel 代碼及已核身的正式 Channel ID。逐一從測試 LINE Channel 完整讀回宮格與 alias 各自總數。availableSlots 以 D365 SDK 在相同 Channel ID 下計數 `new_channelslot.new_slotstatus=100000000` 的可用名額。前後核對相同 Channel ID 與相同範圍。 |
| tenants | 在每個當輪教會代碼下記錄 accounts、contacts、groups、nodes、settings、importJobs、invites、auditEvents、sendRecords、allocations、applications、approvals、paymentIntents、memberDrafts、roles、rolePermissions、roleAssignments、bulletins、menuSets。依甲、乙的權威識別讀回筆數。roles 取 `new_role.new_tenantid`；rolePermissions 從 `new_rolepermission.new_roleid` 對到同一教會角色；roleAssignments 檢查 `new_roleassignment` 的角色與會友兩端歸屬，任一端屬該教會即須核對，跨教會關聯使證據無效。三類分別計數，包含停用列。bulletins 依 `new_bulletin.new_tenantid` 計數，涵蓋草稿、已發布、已下架及停用。menuSets 依 `new_menuset.new_tenantid` 逐教會計數，涵蓋六種宮格狀態與停用列。LINE 宮格和 alias 各自核對。 |

比較器以逐項一致為通過條件，輸出原始回執雜湊及有差異的計數位置。清理驗收還須保存正式主鍵讀回、部署版本、資料庫與 UI 備份、前版部署包證據。

前後在相同的運作狀態取樣，記錄實際測試站版本、程序識別、組織與 Channel 正式身分。workerProcess 含 pid（正整數）與 startedAt（附時區的 ISO 啟動時間）。以 D365APP01 的 GoodShepherd2Test 集區查出當時唯一服務的 worker，在 F11 讀值前後比對相同 PID 與啟動時刻。遇交疊啟動先等單一程序可核身。換程序、PID 被重用或 F11 樣本來源無法確認時，本輪保留清理讀回與原因，資源回到原 Host 基線維持待驗。CX-019 的兩個 `.current` 指標為同一 Host 的即時絕對值，取樣器可在 Host 啟動後連接。只收到舊計數器的增減量時，應保留待補。首筆測試寫入前先確定兩間教會代碼在權威範圍均未使用，才能記下其初始筆數。HostStopped 收據只佐證停機排空。健康端點只佐證就緒。基線需有執行中各項計數的原始證據。若權威計數來源不可達、資料不完整或讀取仍受停寫事件的維護限制，該欄標實機待補，取得有效證據後才能判定回到基線。

### CX-027 維運排程回執核對

在首寫前與精確清理後各收一份維運原始回執。從既有核定監控確認這是同一回合、同一部署 SHA、同一排程來源的兩次獨立取樣，來源固定為 GoodShepherd2Platform.scheduler_goodshepherd2。比對三項原值與當時摘要的 hangfireEnqueued、hangfireProcessing、hangfireScheduled，逐項一致才採計。保留含時區的取樣時間、來源與原件 SHA-256，將首寫回執與 beforeSha256 一起封存。清理後再與首寫原件逐項比較。任一原件缺漏、取樣時點不符或數值不一致，維持該階段待補。

正式命令的 `--hangfire-before-source`、`--hangfire-after-source` 分別讀取維運依既有核定監控交付的 UTF-8 JSON。欄位固定為 `source`、`runId`、`deploymentSha`、具時區的 `capturedAt`，以及 `counts` 中的 `Enqueued`、`Processing`、`Scheduled` 三項非負整數。來源須為 `GoodShepherd2Platform.scheduler_goodshepherd2`。取樣在當輪 worker 啟動後、基線封存前，後測須晚於逐鍵清理讀回。如果既有監控只能輸出其他格式，由維運從同一原件轉出這五個欄位，並保留可追溯的原始證據與雜湊。比對器核對交付證據的範圍、時序及計數，來源與取樣身分仍以維運回執為準。

2026-12-06 12:31 Asia/Taipei (UTC+08:00)｜在整合版 e36e7a400 做兩個離線合成向量。兩案有有效 F11 原始 CSV 與來源回執，但均未提供維運排程原件。摘要中的 Scheduled 分別為 8 與 0，首寫比對器均回 0。比對器能核對摘要與 F11，維運排程原件由線 C 依上列條件核對。本次沒有進行實機取樣。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx027-source-boundary-20261206-123136/verification.json，SHA-256 898AB30D4A30A2B7F94B9AE34E79AD1B814248A0CA9713532F52FE7187658215。

### F11 執行中取樣

2026-12-06 08:25 Asia/Taipei (UTC+08:00)｜CX-027 A 指定既有維運監控或核定站內監控。請維運交相同部署 SHA、彩排回合、來源識別、取樣時區及時間，並分別提供首筆寫入前、精確清理後 GoodShepherd2Platform.scheduler_goodshepherd2 的 Enqueued、Processing、Scheduled。任一計數、時段或來源缺失時維持待補。若既有監控缺項，備案只進入 01 §3 的唯讀監控提案。F11 的兩個指標依下段獨立取樣，來源回執須能對到相應部署、回合及取樣時段。

僅在 03 §6 放行並部署含 CX-019 的核定版本後執行。部署者先確認固定測試站的 F11 受限觀測開關、部署 SHA、唯一工作程序的 PID 與啟動時刻，以及觀測身分的診斷權限。維持站台的既有權限，不以開公開端點、修改全域診斷設定或重啟來補取樣。使用本機已核對的 `dotnet-counters` 10.0.750501，在同一台核定測試主機執行。原始 CSV 各自存於本輪受限資料夾。

~~~powershell
dotnet-counters collect --process-id <核對的工作程序 PID> --counters 'SpeechMessage.Hosting[webhook.queue.depth.current,dataverse.leases.active.current]' --maxTimeSeries 2 --duration '00:00:00:07' --format csv --output "<本次證據 CSV>"
~~~

首筆寫入前與精確清理後各取一次。每次在取樣前後核對相同的實際部署 SHA、PID 和啟動時刻。保留工具版本、起訖時間含時區、退出碼、原始 CSV 和 SHA-256。只接受固定的 `SpeechMessage.Hosting` 來源與兩項具名指標，兩項都須在同一時間窗收齊有效的非負整數樣本。資源尚在變動時保留原始值，等相同狀態再取一個完整窗。錯誤、僅表頭、缺任一指標、交疊 worker 或程序身分改變時，該次回執待補，不能用 0 代填。

每次取樣另封存 UTF-8 的來源回執。從測試站讀回結果記錄 `machine=D365APP01`、`site=GoodShepherd2Test`、`runId`、`deploymentSha`、`workerBefore` 和 `workerAfter`（各含實際 `pid`、`startedAt`）。`startedAt`／`endedAt` 以取樣主機的同一偏移記錄兩次 worker 檢查的時間界線，須涵蓋 CSV 全部取樣秒。另保存 `collectorVersion=10.0.750501`、整數 `exitCode` 與從原始檔重算的 `csvSha256`（大寫）。基線回執於此後封存。正式清理須先完成逐筆 D365 主鍵讀回並記錄 `cleanup-after.json` 的 `capturedAt`，再開始 F11 後測。後測來源的 `startedAt` 須嚴格晚於該讀回時刻。正式首寫和清理依照兩個命令附來源檔；日誌與權威 IIS 讀回一併封存，來源檔本身只供比對與追溯。

2026-12-04 20:50 Asia/Taipei (UTC+08:00)｜版控 M2 範本已由 G1-8 匯入引擎在合成 SDK 驗證。共建立 20 個獨立會友 ID，兩筆同名的手機號碼不同。重送回原批次與原會友集合，交易呼叫維持一次。基線比較器三項測試通過。測試站備份、開通銜接、小組及精確清理仍待實機。

## 清理逐筆讀回

每輪保存兩份資源基線回執、一份建立主鍵清冊和兩份清理主鍵回執。建立時從各服務收集正式主鍵與教會歸屬，保存在本輪證據資料夾，清理前封存清冊。第一次主鍵讀回在資料已建立、清理開始前執行。第二次在清理後對同一批精確主鍵執行。服務故障、權限拒絕或不完整分頁均須留下待查狀態，只有權威查詢確認找不到該主鍵時才記為不存在。

- 建立清冊與兩份清理回執共用 organization、organizationId、runId 及教會對照，capturedAt 各自記錄封存或讀回的時間。tenants 以本輪各教會代碼對應 account 主鍵。建立清冊的 records 逐筆記錄 entity、id 和 tenantCode。兩次讀回另加布林 present，所有主鍵與歸屬須和清冊相符。甲、乙各有一筆對應的 account 記錄。
- 牧養節點與 pastoral-structure 設定透過 new_tenantid 核對教會。若使用 list，應經 new_pastoralnodeid 驗證節點與教會，並記錄清理前的參照。匯入批次以 new_tenantid、原批次 ID 及檔案雜湊核對。牧養稽核以 new_tenantid、new_eventid 及 new_recordid 對到本輪節點。發送紀錄以 new_tenant、new_product 與本輪通知關聯核對。
- 本輪如建立宮格版本，將 `new_menuset` 正式主鍵列入本輪清冊，保存寫前與寫後的教會、Channel、宮格角色及範本版本。先與線 B 核對核定的精確清理及讀回入口，再安排該輪宮格寫入。回收後以正式主鍵與教會範圍確認這些 D365 列已清除，並核對同 Channel 的 LINE 宮格、alias 及名額回到基線。
- 步驟 9 如有建立本輪測試公告，將 `new_bulletin` 正式主鍵與建立、發布或下架所產生的 `new_auditentry` 主鍵列入同一清冊。以同一 `new_tenantid`、原作業 `new_eventid` 和指向公告主鍵的 `new_recordid` 核對。先取得來源功能的核定精確清理路徑，再安排公告建立。清理後逐筆查無才可放行，公告下架仍計為殘留。
- 以線 B G1-6 候選 `5a6c65592` 查核，牧養操作同一交易寫入 `new_tenantsetting` 的 `pastoral-structure`、`new_pastoralnode` 和 `new_auditentry`。每次新增後比對該教會節點主鍵、設定主鍵及版號，以及稽核的 `new_eventid`、`new_entity` 和 `new_recordid`。若屬甲、乙的設定在首筆寫入前已存在，停止首寫，核對選定教會與資料歸屬。小組若有獨立 `list` 主鍵，另核對它的 `new_pastoralnodeid` 與教會。
- G1-8 送達紀錄由 F5 保存在 `new_sendrecord`。用本次匯入正式主鍵推得 `member-import:<不含連字號的主鍵>`，核對 `new_correlationid`、產品、教會、測試 Channel、`new_batchkey` 及正式發送紀錄主鍵。先確認同一事件已終結或對帳完畢，再使用適用的精確清理入口。F5 既有 c121／c124 測試探針限原測試範圍。F12 已納入 `new_importjob`，牧養節點、群組、設定、稽核與 F5 發送紀錄的 M2 專屬清理仍待接線與驗證。
- F12 能執行的清理仍由原工具處理。本輪 G1-6 牧養資料與匯入通知走下述 F12 路徑。其他功能產生的稽核及通知須由來源功能提供清理和讀回證據。計數回復與主鍵不存在兩項都要有證據。

~~~powershell
python -B tools/GoodShepherd2Test/compare_m2_baseline.py "<before.json>" "<after.json>" --cleanup-before "<cleanup-before.json>" --cleanup-after "<cleanup-after.json>" --created-records "<created-records.json>" --f11-before-csv "<f11-before.csv>" --f11-before-source "<f11-before-source.json>" --f11-after-csv "<f11-after.csv>" --f11-after-source "<f11-after-source.json>" --hangfire-before-source "<hangfire-before.json>" --hangfire-after-source "<hangfire-after.json>"
~~~

回傳 0 要求首寫教會各項為零、前後逐項計數相同，且清冊全數查無。回傳 1 表示有計數差異或主鍵殘留。回傳 2 表示首寫教會已有資料，或證據缺漏、跨範圍、時序不符。正式首寫或清理缺少 F11 原始 CSV、F11 來源或 Hangfire 維運回執時，回傳 2 且不產生成功回執。驗收時核對 `beforeSha256`、`f11BeforeCsvSha256` 和 `f11BeforeSourceSha256` 與首寫前封存值一致，並保存清理後的 CSV 與來源回執雜湊。兩個指標至少須有兩個共同取樣秒，各列須落在來源時窗且等於基線值。使用 `hangfireBeforeSourceSha256` 與 `hangfireAfterSourceSha256` 回查兩份 CX-027 交付原件，並將首寫回執雜湊與本輪預檢結果核對。兩份來源回執均可追溯、前後三項都相同，才判定排程回到基線。報告保存清冊、比較器回執及前後維運原件雜湊，正式主鍵只保存在本輪證據資料夾。

2026-12-04 20:55 Asia/Taipei (UTC+08:00)｜資源基線比較工具已可一併核對清理前後正式主鍵。合成驗證覆蓋殘留、跨教會及漏查。實機清理與測試站準備仍受停寫限制。

2026-12-04 21:02 Asia/Taipei (UTC+08:00)｜F12 好牧人彩排教會清理已涵蓋本教會的 G1-8 完成批次。依教會及操作者雙向盤點，核對兩者歸屬、批次類型及檔案 SHA-256。先以同一交易刪批次，再刪本輪會友，並逐筆讀回批次主鍵確認已清除。跨教會兩種故障情境都在 LINE 清理與資料刪除前拒絕。焦點服務測試 32 項與部署離線 3,556 項通過。D365 實機與 F5 通知紀錄清理待驗。 牧養節點、群組、設定與稽核仍須由已核定的清理路徑處理。

2026-12-04 21:20 Asia/Taipei (UTC+08:00)｜離線核對線 B 牧養操作及 F5 通知的正式實體、範圍和讀回識別。M2 尚待清理入口與測試站放行。

2026-12-04 21:24 Asia/Taipei (UTC+08:00)｜離線補驗建立清冊與兩次清理讀回的主鍵集合。兩份讀回同時漏查一筆牧養節點時，命令回傳 2。5 項合成測試通過。

2026-12-04 21:37 Asia/Taipei (UTC+08:00)｜F12 已在離線驗證 G1-8 匯入通知的清理與讀回。同一交易先用 RowVersion 清除發送紀錄，再清除匯入批次與會友。彩排實機清理前須先排空匯入確認與 F5 發送，待確認或待對帳的事件先依 F5 流程處理。F12 刪除後讀回主鍵與同事件空集合。牧養節點、群組、設定、稽核及其他發送來源仍依其證據及清理入口驗收。

### 本輪宮格版本與教會回收

2026-12-06 08:25 Asia/Taipei (UTC+08:00)｜CX-030 A 已採用。F12 入口限 goodshepherd20／GoodShepherd2 本輪實際分配的 g001–g049 測試教會及原清冊所列的正式宮格主鍵。先以 F4 已排空與 LINE／alias、容量基線對帳，再逐筆重讀 SDK 列版本。同交易刪除相符列後逐鍵查無，才接續帳戶回收。額外參照、清冊差異或歸屬不明時停止。保留原產品歷史與 Restrict。實作依共用審查，實際刪除待 03 §6 放行。

2026-12-06 03:19 Asia/Taipei (UTC+08:00)｜線 B `a1188cf03` 的 G1-4 宮格生命周期在 LINE 刪除及對帳後保留本輪 D365 宮格版本列，狀態為 `Cleaned`。goodshepherd20 先前 SDK 快照的 `new_new_menuset_new_tenantid` 為 `account ← new_menuset.new_tenantid`，刪除規則為 `Restrict`。該版 F12 從工單清冊與測試教會讀回按序清除，沒有 `new_menuset` 清理分支。因此首寫前要拿到來源功能的本輪宮格版本精確清理入口，以及同一組 SDK 正式主鍵的唯讀核對。來源與比對回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/menuset-cleanup-boundary-20261206-031951/verification.json`，SHA-256 `DB672A53B6C38088D75A6D2C19DE3F23F7482FB0C32DD95EAC4AAA8579614125`。

先由線 B 跑原 G1-4 清理並讀回 LINE 宮格、alias、成員引用及容量，證實當輪版本已進入 `Cleaned`。受限的測試資料清理入口只接受本輪建立清冊列明的宮格版本，以正式主鍵、教會、Channel、角色、範本版本及當前列版本重新核對。盤點有前輪、範圍不明或尚未清理的列時，保全清冊並停止 F12 教會回收。來源功能完成本輪精確清理後，以逐筆 SDK 主鍵讀回證明無殘留，再走 F12 帳戶及其他資源回收。實作、獨立審查和同輪讀回仍待交接，外部雙模型審查因供應商額度不足未完成。

2026-12-06 03:29 Asia/Taipei (UTC+08:00)｜接線 B `GS2-B-M2-MENUSET-RECEIPTS-001`。`414fb7091` 的 G1-4 測試在建立、換版、清理後各保存本輪正式主鍵、四欄鍵的教會／Channel／角色／範本版本、原作業與狀態。線 B 的 g201／T01 格式作為 M2 取樣參考，M2 的甲、乙須各自產生同輪 g001–g049 證據。`operation-final.json` 只有組織、Channel 與容量對帳，維運應以同一回合暨教會的受限清冊綁定原意圖、三份階段文件與最終容量回執 SHA-256。清理前再以 SDK 按正式主鍵重讀列版本及四欄歸屬。來源核對回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/menuset-receipts-handoff-20261206-032917/verification.json`，SHA-256 `DD7CEBCBBD0F36FBE691FCF43F3D6628C1C21CC951E928875300B68B15FA8EEF`。

#### 逐版本清理提案

以線 C 的 F12 測試資料清理為候選入口。只有 goodshepherd20／GoodShepherd2、M2 的 g001–g049 代碼、F12 核定測試旗標、同一回合及正式 account 全部相符，才受理清冊。線 B 的 `MenuSetService.CleanupChurchAsync` 與 `D365MenuSetStore.ReadOperationVersion` 分別交付同輪 F4 對帳與版本讀回；逐版本確認已歸還容量、LINE 宮格與別名已排除，並保存核對的成員引用範圍。F12 在撤銷邀請或其他清理副作用前，核對所有當輪版本的終態、正式主鍵、四欄鍵與清冊完整性。任何外案、前輪、未清理或仍有引用的列保留原值。

刪除前封存原清冊 SHA-256、同組織、教會及清理操作 ID。原清理清冊是可重入的讀回來源。候選透過同交易和 SDK 列版本條件精確刪除本輪的版本列；已發布匯出顯示 `new_menuset` 啟用樂觀並行，D365 9.1 的實際條件刪除、授權及關聯守門須另以當輪回執證明。全部列讀回不存在且同教會版本範圍為空後，才繼續 F12 原本的名額及帳戶回收。收到未知回覆時，沿原清理操作與清冊先唯讀查每個正式主鍵，連線錯誤或跨教會讀回不能視為不存在。整批仍存在且讀回一致時依核定路徑續原操作，部分存在或出現清冊外版本時保留證據並停止。保留本輪原清冊與各階段回執到 M2 資源基線核對結束。

2026-12-06 03:25 Asia/Taipei (UTC+08:00)｜SQLite 外鍵模型 6／6，驗 Restrict、異教會與漏列拒絕、F4 未排空、列版本異動、首筆刪除後回滾與回覆遺失。原 CX-022 合成 12／12、基線比對器 18／18。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/f12-menu-cleanup-model-20261206-032434/verification.json`，SHA-256 `754DB67454897414E4E5DA0AAA84F15481CA9BBF77007B1F726561089B85F828`。本輪限提案與離線驗證，F12 實作與部署待核定、共用審查及實機放行。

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

2026-12-05 21:49 Asia/Taipei (UTC+08:00)｜載入工具先用同一檔案控制代碼有界讀取，再核對核定的範本 SHA-256。替換一個姓名但維持 20 列的檔案在舊版會送進合成閘道；修正後與超過 2 MiB 的檔案皆在零 HTTP 呼叫下拒絕。合成 5／5，涵蓋原路由、確認前憑證、緩衝清除及超限時控制代碼釋放；測試回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-integrity-20261205-214721/green.log，SHA-256 B728C73D03561F1E9FDDF51CB41D0A4649DB0ACB24AAC04D2E59C276862034E9。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:54 Asia/Taipei (UTC+08:00)｜依線 B 牧養服務候選 6f57c3b3684286ed2116163974c4fa9cdf232801 核對根節點流程。甲教會備料採一個 M2 彩排小組，使用同一教會版本、正式節點與稽核讀回，並記錄回覆遺失的查證條件。候選原始碼核對回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-integrity-20261205-214721/pastoral-fixture-candidate.json，SHA-256 EB85288A42FD663E535D4EC0C2389C27A5544EB54D66EF0A289EFFDD203EE3CF。整合版契約與實機結果仍待線 B 合併及 03 §6 放行。

2026-12-05 22:07 Asia/Taipei (UTC+08:00)｜載入工具候選 Release 0 錯誤、68 警告，32 組 13166 項通過，零失敗、零略過。文件與編碼、進度頁 28 項通過。原始回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-integrity-20261205-214721/release-tests.log，SHA-256 27F5ED0C737CE7635632CC173E52A34C12D2DB6B8822CD455AF1E6CE7189ED16。這次驗證涵蓋載入工具與腳本，外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:24 Asia/Taipei (UTC+08:00)｜CX-019 本機 MeterListener 已驗當下量測。工作站 dotnet-counters 9.0.652701 對合成程序的兩次取樣未交付有效數值：JSON 沒有事件且格式不完整，CSV 只有表頭。原始雜湊 913C100C30080F856E9CBD1116AA97796E3194F1B784676AA3DECEEE248F3C62、C671F98A478FDE570CEF7057C0BEC282F78B235D9B426076CD3857F75FAD63A4，回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx017-additions-20261205-220541。實機計數讀回仍待受限取樣工具驗證，空檔或工具 exit 0 不可填成零。

2026-12-05 22:32 Asia/Taipei (UTC+08:00)｜CX-019 候選及同線 M2 文件在整合基底 88e109a23 上 Release 建置零錯誤、67 警告，串行 32 組 13199 項通過、零失敗及略過。SHA-256 B6C332FE005D07009E18293B5ED032E9F95063EFF7645D65B0B7C7DEE1D1E9D9，證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx017-additions-20261205-220541/f11-release-tests.log。另使用工作站隔離安裝的 dotnet-counters 10.0.750501 複驗，CSV 仍只有表頭；同一 IIS worker 的權威讀回留待有效的受限取樣方式。

2026-12-05 23:01 Asia/Taipei (UTC+08:00)｜CX-019 本機取樣已驗。原合成程式的單檔預設 runtimeconfig 將 EventSource 關閉，故先前空檔由夾具設定造成，原設定 SHA-256 45633389B471E1CB7461D48211A7B3EAA41DE20D82076B2A626EBFDE9E688A15。以一般 JIT 組建同一夾具，確認 EventSource 未關閉，對同一 PID 及啟動時刻先後取得 14 筆在途與 14 筆排空樣本。兩項計量分別從 1 回到 0；回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-counter-validation-20261205-225435/jit-receipt.json，SHA-256 C64A0BB20F8B63BC22BAFFD33A0F58FC859D52EF1386E7B13119615423A651D1。合成證據只覆蓋取樣工具與固定篩選，IIS 維運身分、實機計數與當輪證據仍待 03 §6。

2026-12-05 23:06 Asia/Taipei (UTC+08:00)｜M2 基線比對器可核對兩個 F11 絕對值與原始 CSV，封存原始雜湊。14 項離線測試通過，SHA-256 FEC908FFF4CA3CE296508A57E88260617275A911D96414CA27CC202E34400697。以實際合成程序 CSV 配合離線計數回執驗首寫回 0、前後在途 1→0 指出兩個計數差異並回 1。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-baseline-wire-20261205-230603。程序來源身分仍以同輪正式 IIS 讀回證明。

2026-12-05 23:22 Asia/Taipei (UTC+08:00)｜CX-021 已補當輪維運備份收件、驗證與前版回復檢點。重算既有 UI 預檢 ZIP SHA-256 E1024DB70F043436A8DBDDA7393342D63AB8E1C82DBF1C69F8C59BDABA455F72 及會友範本 SHA-256 76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF，均與原回執相符。當輪維運交付及實機備料仍待 03 §6。

2026-12-05 23:43 Asia/Taipei (UTC+08:00)｜F11 基線比對接上維運取樣來源回執，核對測試主機與站台、同回合、部署 SHA、前後 PID／啟動時刻、取樣區間及原 CSV SHA-256。對同值的換程序及過期取樣均拒絕。16 項本機通過，SHA-256 EB2E3DEAB1EF141F5630E9ED296B3FE087065BE879182768DC9D7D352F05BBCF。封存的本機 .NET CSV 用合成來源回放，首寫回 0，兩項計數 1→0 回 1，錯 PID 或開始早於程序啟動回 2，回執 SHA-256 46840A813F65D2EB0F5B0CD8783BF84C9C70AEC9BECA2CA66A0AFD9F3A9EF80D。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-source-validation-20261205-234206。本輪只驗比對器，IIS 來源及當輪正式基線待 03 §6。外部雙模型審查因供應商額度不足未完成。

2026-12-05 23:49 Asia/Taipei (UTC+08:00)｜原教會清冊前置比對。檢視線 C 現存 `artifacts/test-tenants`、協作單與現有證據的清冊路徑。線 C 工作樹僅見 g201 作用清冊，該碼屬 G1-7／T01，排除於 M2。同一輪甲、乙的 g001–g049 清冊仍須回對 F12 歷史清冊與正式 SDK 讀回；本次路徑清點無法確認歷史完整性，先保留甲、乙代碼與原案欄待填。03 §6 放行後核對未使用代碼、保留或已退休記錄及各類資料初始筆數，再依已核定的原案接點把回合、教會代碼、正式原案 GUID、保留 GUID 及正式 account GUID 填至受限清冊。不得以查無目前帳戶推定從未使用。

2026-12-05 23:56 Asia/Taipei (UTC+08:00)｜核對 Hangfire 計數來源。現有 `HangfireSchedulingRuntime` 擁有各產品的儲存與資源生命週期。測試可經該 runtime 的 Monitoring API 讀取儲存，但已合併的測試站組成沒有授權的三項計數讀出入口，F11 的兩個現值 gauge 也無這三項。維運須交固定測試排程儲存的 Enqueued、Processing、Scheduled 三項分值與同一回合的取樣時間。只在已核定的站內監控或維運方式取證，沿原執行身分與資料清冊。來源缺一項即讓 Host 基線維持待補。

2026-12-06 00:10 Asia/Taipei (UTC+08:00)｜線 C 候選 77abdb266 的全方案 Release 建置零錯誤、68 警告，串行離線 32 組、13,206 項通過、零失敗與略過。Hosting 架構檢查於同一次程序完成。測試 SHA-256 408E6EC9962BD2E55E2C805676FFB0156CA1E8D5C68D9A06CE65AC404E8E02C4，建置 SHA-256 B1AAB47C8941700DDAD752A89A7809BCCDA5ADFB2AAF7368904A90076C57B92E，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-guard-20261205-235208。cea81f473 的後續差異限 M2 腳本、90 與線 C 進度資料，文件檢查 2,767 份、進度頁 28／28、兩頁 Chrome DOM 及基線比對器 16／16 通過。整合工作樹仍有他線未推送提交與修改，等擁有者依 02 §5.2 保全並清理。M2 首寫及正式備料待 03 §6。外部雙模型審查因供應商額度不足未完成。

2026-12-06 00:49 Asia/Taipei (UTC+08:00)｜M2 F11 時序：原 CLI 在資源值相等、清冊逐筆已清理時，接受早於清理讀回的後測 CSV，仍回 0。修訂後，含正式清理與來源回執的完整命令以已驗證清理讀回為時序下界。早於或等於讀回時刻均回 2，晚於讀回且其餘證據相符回 0。基線 16／16，原始測試 SHA-256 241EFF0613BE7EC2ACCF4B1F92EC95C4EC1F9EF732CD1D8CE8000881A3080CED。三檔 UTF-8 無 BOM／CRLF，檔案說明 2,767 份。外部雙模型審查因供應商額度不足未完成。當輪實機仍依 03 §6。

2026-12-06 01:35 Asia/Taipei (UTC+08:00)｜離線組合樹 `4e7814d8f29cde3824280858c81ceffc4ca43b3f`（線 A `eda0a53da`、線 B G1-4 `c62d8c59e`、線 C `5909ffbc3`、整合本機已提交 `9f137a474`）建置零錯誤、68 警告。最初暫存缺 Git 中繼資料，兩項來源掃描失敗並終止該回合。以同一棵樹重建獨立 Git 快照，兩項掃描複驗通過。32 組完整測試當次 13,329 項通過、60 項失敗，兩組都在電子發票夾具因未設定 `EINVOICE_TEST_DB` 拒絕啟動。以相同 Git 樹、同一測試篩選及核定本機稽核庫精確重跑兩組 118／118、99／99。用兩組複驗替換原兩組後，32 組共 13,389 項通過、零略過。M2 基線 17／17、檔案說明 2,788 份、66 檔編碼、方案清單通過；隔離快照均已移除。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/combined-tree-eisql-retest-20261206-013248/reconciled-verification.json`，SHA-256 `30D67E55C8D09EA0180A4E2FB5053C1EAAD04CEF3D566443BDFFE7DE059ADA45`。整合工作樹仍有擁有者待整理的修改，當時整合 HEAD 仍須重驗。外部雙模型審查因供應商額度不足未完成。M2 實機仍依 03 §6。

2026-12-06 01:57 Asia/Taipei (UTC+08:00)｜已核對線 B GS2-B-CX007-HANDOFF-DRYRUN-001。指定候選 7cdfbe108 的保留組態部署乾跑及三組離線驗證為 42／42、46／46、8／8，回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-integration-9f137a474-20261206/cx007-handoff-summary.json`，SHA-256 `5997C8D9EED3FD10DFF2A9FD4F46F203098E400794234394D1021A2AFF9C68EF`。實際部署時以當時整合 HEAD 重做乾跑，將部署 SHA、前版部署包及就緒結果記入當輪首寫前清冊。T01 的實機操作仍待核定人選、時段與同輪鎖。

2026-12-06 02:06 Asia/Taipei (UTC+08:00)｜三線候選 A 16bc2952f、B 7cdfbe108、C 5f52237bc 的組合樹 c00b4d58d3ae6d7016e8e28a21bc534efd07089b，Release 建置 0 錯誤、68 警告，02 §4 同次 32 組 13,411 項通過、零失敗與略過。M2 基線 17／17、進度 28／28、檔案說明 2,790 份、71 檔編碼及方案清單通過。兩頁 Chrome 無紅色警告，90 三筆與線 C 進度資料各六欄一致。兩個本機合成測試庫零殘留，隔離快照已移除。離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx013-combined-gate-20261206-014750/verification.json，SHA-256 BCF431EAB40687D4BC90BA373BF67CAA1E00778424E5CF81B9E5892B9E98EE36。共享整合工作樹待擁有者保全，02 §5.2 以當時 HEAD 重驗。外部雙模型審查因供應商額度不足未完成。M2 依 03 §6 等全線 G1 合併、稽核 2 及當輪前置證據。

2026-12-06 02:20 Asia/Taipei (UTC+08:00)｜M2 正式首寫及精確清理的 F11 證據檢查。舊命令在四個缺原始 CSV 或缺來源回執的場景仍回傳 0。修正後正式首寫要求首寫 CSV 及其來源，清理要求兩個時段完整回執。缺證據回傳 2，沒有成功收據。合成回歸 17／17；雙檔診斷、原始檔雜湊與既有精確主鍵檢查已複驗。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-required-source-20261206-021858/verification.json，SHA-256 E9D7B4D5E20C542E62B04EDF7E94E7DCE8B29C3D1867FFF03688BE30A85E9CF9。外部雙模型審查因供應商額度不足未完成。

2026-12-06 02:44 Asia/Taipei (UTC+08:00)｜對照規劃書 v1.2 §14.1 原文補齊 A0、核驗結果、名額編號、甲乙併發時窗及 Reply 額度等值讀回。原規劃書 SHA-256 B24FB57F84B6441BBD30FEF3F98F82CAE0B4AFA485CB6E5CB32C5B0DD3C382C9。M2 實機取證待 03 §6 放行。

2026-12-06 10:27 Asia/Taipei (UTC+08:00)｜依線 B G1-6 候選 `59f2e486c` 核對 M2 小組建立的正式入口。GET 發同一操作者、教會與版本的牧養樹 ETag；POST 在開始異動前核對唯一 If-Match，成功回傳新版本及 ETag。入口與測試來源位元組回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/pastoral-form-contract-20261206-1027/verification.json`，SHA-256 `C64218E95AE77A336963EFB3403A9E189D3934E52218AF5FFB2D5B04B0FFAF7F`。實機以正式合併及 03 §6 放行後的部署版本讀回。

2026-12-06 10:56 Asia/Taipei (UTC+08:00)｜會友載入器在 HTTP 前比對核定範本 SHA-256，正常預覽、確認、錯回執、同筆數替換及過大檔均已離線驗證。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-scope-20261206-1020/verification.json，SHA-256 3FFF862913FF266935BF75C42B0B9047234B1AA0D86CF0757BEA741DE875086B。牧養入口與線 B 正式合併來源同位元組，28 個離線案例全數通過，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/pastoral-form-contract-20261206-1027/formal-source-readback.json，SHA-256 F392B2334DE5982FADD2959E39A2C5FF82BD462A14E6C1B391402F44F2DFA2BF。當輪備份、帳戶、會友、小組及資源基線待 03 §6 放行。

2026-12-07 23:00 Asia/Taipei (UTC+08:00)｜M2 依 02 §6 已部署整合 d3e429379d255e326d9cb3fa3f8a6bdf12744a19。正式部署記錄讀回 live、ready 各 200，保留原設定指紋與私有 profile，三項試用值為 30、true、1。前一版部署包已讀回 SHA-256 D131F5177A10591F167A64DEB9A804B13D65470BE7A078F1C22EDA9532B3C6CC。本輪 20 筆範本的核定雜湊相符。Core net48／net10.0 各 28／28，Web 34／34、F12 精確回收 17／17，基線比較 18／18。Web 已核原案、跨教會拒絕、牧養節點與會員匯入。當輪 UI 匯出仍待 SDK 路徑，平台備份由維運交付。F12 歷史、正式父交易與全套資源取樣待補，尚未建立或載入甲乙資料。 [03 §6 本輪回執](<C:\ProgramData\SpeechMessage\evidence\gs2\M2\lane-c-section6-exact-20261207-224412\section6-verification.json>)，SHA-256 3F7752C55049EFBDCC6A6B9B37C77400FFC20A961BE2A484F1FA13A0F4D369CF。

2026-12-07 23:10 Asia/Taipei (UTC+08:00)｜CX-027 維運來源邊界自動化。以原比對器重現無 Hangfire 維運回執仍回 0，補正後正式首寫及清理須有各階段回執並逐項核對範圍、時序與三計數。合成 19／19，涵蓋缺件、錯來源／部署／回合、重用、早於逐鍵清理與範圍完整但有殘留。D365APP01 的唯讀盤點未找到可交付的具名排程監控，F11 開關及固定取樣器仍待；監控來源沿 CX-027 A。本輪無測試教會資料寫入。 [來源盤點](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/monitor-source-inventory.json>) SHA-256 DF045D738CAA2639A0A849CF6C66857E0B83CC1A18F9A96578BDF4C3CF92536E。 [先紅](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/hangfire-red.log>) SHA-256 A2D3EE043A1E42F93DC28F398FDC4F1D17362025715DB567616EE9C7F23B4383。 [後綠](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/hangfire-green.log>) SHA-256 3FB28AC8330AD07E1D5657FEDE030A750C5AC3517E79F1709DB4FF9E3007E068。

2026-12-08 04:48 Asia/Taipei (UTC+08:00)｜以載入實際 SpeechMessage.Hosting 組件的單一合成程序核對取樣步驟。於 .NET 10 啟用 EventSourceSupport 後，dotnet-counters 10.0.750501 在保留與排空兩階段均輸出兩項指標各五個共同取樣秒。比較器接受保留時佇列 3／SDK 租約 2 及排空後 0／0，並回傳兩份原始 CSV 雜湊。正式回合仍需在同一部署、同一 IIS worker 備齊首末取樣與來源回執。 [比較器讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/f11-product-meter-collector-20261208-044144/baseline-parser-readback.json>) SHA-256 70C1D710048C7B3BE21897FE58FAE52C60D21EAB0A5EE0B47723A763EAA5D329。
