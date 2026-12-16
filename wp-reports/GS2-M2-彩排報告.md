# GS2 M2 彩排報告｜第一輪模擬

2026-12-06 18:12 Asia/Taipei (UTC+08:00)｜原始預檢紀錄。當時僅核對本機合成回合，M2 模擬尚待 G1-7 結案，90 當時為未開始。

2026-12-15 20:45 Asia/Taipei (UTC+08:00)｜現況核對。M2 報告標題已標示「第一輪模擬」，90 的 M2 彩排列為「待判定」，報告列也記錄第一輪模擬完成及手機／使用者判定在第二輪。保留待判定，不改成通過。

| 腳本 | 已核實 | 待重跑或補證 |
|---|---|---|
| 4 雙教會啟用 | 產品啟用處理器並行兩筆已確認的合成付款，讀回各自 F3 名額和宮格作業。另驗遺失回覆沿原請求查回。 | 從原甲乙申請、F12 受限交易、Account 與原 F9 接續同一回合。當輪兩組正式 alias 與配發讀回。 |
| 8 無邀請碼同名送審 | 實際 Web Host 接合成 SDK。兩筆同名同電話候選各留正式主鍵，只保留一筆草稿與一筆 F9。同票證重送零新增，甲管理員可讀，乙與撤權後甲皆拒絕。 | 實際甲帳戶、同 T01、匯入清冊與原 F9 同交易讀回。 |
| 10 甲識別攜乙代碼 | 同一合成 Host 先確認乙對同網址回 200，已綁甲帶乙代碼回 403 且無正文、轉址或 Cookie。乙帳戶、會友主鍵與列版本、配發及寫入前後一致。 | 正式測試站以同一回合重跑，手機身分依第二輪排程。 |
| 11 精確清場 | 真 F12 清理及宮格清理服務共用合成 Channel。原兩名額、合成會友、節點、匯入批次及邀請各按所屬清冊移除，清甲時保留乙。清乙後 D365 替身主鍵集合、LINE alias／宮格／綁定及活動計數回基線，第三教會保留。 | 第一筆寫入前及最後回收後須取同部署 F11、Hangfire 與正式 D365／LINE 清冊；現有回執涵蓋合成資料。 |
| 1–3、5–7、9 | 腳本手機步驟列第二輪。 | 同一正式 Channel 完成操作及讀回。M2 只載入範本會友及必要小組。 |

## 本機回執

- 合併基底 c9aea4c88 的步驟 8 與啟用、配發、管理員讀回定向 77／77。原件 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-host-20261206/m2-host.trx，SHA-256 72BA8543E176FD9AD6CF9D8F07AC2ACD07465531776C686AB671EED26781DB74。
- 第 10 步原候選 d90ba37ce 的註冊與 F6 回歸 158／158。原件 C:/Users/Administrator/.codex/worktrees/gs2-r1-c-m2-step10/SpeechMessageProducts/TestResults/M2-Step10/rehearsal-registration-and-f6.trx，SHA-256 1F5E9C3E601AA2154D8378D9CC67899DAD84F3DD476AD292CCBEC91CEB1E04B5。
- 第 11 步原候選 8fad27114 的 F12 及 LINE 清理回歸 93／93。原件 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cleanup-20261206/f12-cleanup.trx，SHA-256 3A0DA49EAAD33B0F104040D943B47DB276A5618C5FA0077E5BA47E502EED6371。

## 實機待補

F12 父訊息在 goodshepherd20 的唯讀登錄核對各零筆；原案、確認、權威時間與精確回收仍缺可執行接點。維運備份、原站程序權限、同輪三鎖、Hangfire 原件與 QR 素材，及手機與使用者結果均已列第二輪清冊。本機回執分別代表合成服務的可重現結果，正式同輪基線仍待驗。

## 暫定

沿用 CX-022、CX-034、CX-035 及 C-041 的原案、保留、原教會和名額契約。先用正式產品入口搭配可驗證合成依賴。從施作入口讀回實際執行身分、時計與同一交易之後，才以原回合核對測試組織。外部雙模型審查因供應商額度不足未完成。

2026-12-06 18:34 Asia/Taipei (UTC+08:00)｜M2 第 8、10、11 步合成及 G3 最小取樣同版 f47e26e048f05b2a7b3f1bd42776a671c5bc692b 通過 32 組 Release 14,346／14,346，零失敗、零略過，文件 2,949 檔及編碼 8 檔通過。回執 SHA-256 50457CA8CF34127732961004EFFA6CDAC77619DCF2CF17A683B820A16E4433F0。測試站部署整合 c9aea4c88，Readiness 200，保存同指紋與私有 profile，部署回執 SHA-256 122167D0BAE195A5B5B9459BA9F5E08C5207AD5AC7C105BE439EB92945706BCA。G1-7 與同輪正式 F12 尚待，完整 M2 模擬維持待執行。

## 第一輪模擬執行結果

2026-12-06 19:15 Asia/Taipei (UTC+08:00)｜遠端整合 701390d25 的 90 已核對，G1-0a 至 G1-9 各包均為「自動測試通過（實機待補）」或更好，協助單及稽核指示無未處理的「要停」。本輪四個【模擬】步驟和資源比對均已重跑，合成範圍內無未修阻擋缺陷。90 記「待判定」。

| 步驟 | 本輪結果 |
|---|---|
| 4 雙教會啟用 | 以正式啟用服務的合成付款與配發接點，驗甲乙併發取得不同名額；配發回覆遺失後依原作業讀回。 |
| 8 同名無邀請碼 | 同一 Web Host 重跑兩筆同名候選，保留各自主鍵、單一原草稿及 F9，甲管理員讀取、撤權後拒絕。 |
| 10 跨教會代碼 | 同一 Web Host 先驗乙可存取，再驗甲帶乙代碼回 403，並比對乙的權威替身列和版本未改。 |
| 11 精確清理 | 同測試 Channel 的合成清冊逐鍵回收，清甲時保留乙，最後對照 D365 與 LINE 替身資源回基線。F11 與清理主鍵比較器另跑缺值及漏列拒絕。 |

測試來源是整合歷史中的 f47e26e048f05b2a7b3f1bd42776a671c5bc692b。Web 28／28、部署工具 17／17、基線比較器 18／18，零失敗、零略過。原件在 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-official-simulation-20261206。

| 原件 | SHA-256 |
|---|---|
| m2-web.trx | BAA67A3A8F354840BD331E65C2FDACAE7820D87551548C50CA6B7FBA097F37A4 |
| m2-cleanup.trx | 54156868107D2F24F2DE873831FC354EE6FB1694B342CEDC5A69DA23B9FD915A |
| baseline.log | 42D77D34F6E74F02D03D51E4969E70E7EFFF2DB8F80EE9029B290AF0D67B4B13 |

沿用 18:32 已部署的 c9aea4c88，Readiness 200。19:07 已取得可辨識的單一 worker，受限 F11 取樣未啟用，正式兩項資源值維持待補。這一輪沒有選用正式甲乙代碼或在測試環境建立彩排資料。F12 正式父交易、甲乙歷史清冊、同輪維運備份、F11 與 Hangfire 原件、同輪 LINE 回執等逐項列在第二輪清冊。手機及使用者判定亦在第二輪。

2026-12-08 22:01 Asia/Taipei (UTC+08:00)｜在整合遠端 `7c98004a9891e34c7cd8413740300e3db2a467db` 對應的目前整合工作樹重跑 `Test-Rehearsal-M2ToM5-AllSimulatedStepsPass.ps1`。六組具名 Release 離線案例共 62／62 通過、零失敗、零略過，其中 M2-Web-Onboarding 2／2。逐份 TRX、log 與 summary 位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-215905/`；M2 TRX SHA-256 `B1A0D586D4DE3AF30E4A9783503BE8DF4F642CEE9EF300B93547845BE26CD46A`，總結 SHA-256 `6C0ADA6B7AE3CE792678E779F6E5FE2EA354C9C2C91B201500A1ABDC94E9100E`。本次只驗離線合成流程，沒有建立／匯入 D365 彩排資料或執行 F12 清理；因此 90 的 M2「待判定」維持不變。03 §6 的當輪 F12 權威放行、平台備份、甲乙正式清冊、F11／Hangfire／D365 資源基線仍待補。本輪曾先以 Windows PowerShell 5.1 啟動腳本，因 `#requires -Version 7.0` 被拒；改用既有 PowerShell 7 runtime 後首跑因整合副本未建置而產生零 TRX，該次不計入通過。為本輪生成所需 Release 程序集後以同一腳本重跑成功，未更改程式碼。

## 第 4 步原案串接補驗

2026-12-06 19:51 Asia/Taipei (UTC+08:00)｜隔離程式 5a1294967 將兩個原申請、F9 決定、合成 F12 Account、原付款確認、F3 名額及宮格讀回串在同回合。58／58，兩案各七格與四個 alias，重送沿同原鍵。實機接點與資料基線沿原缺項。 [雙教會補驗](GS2-M2-第4步雙教會離線串接.md)

## G1 結案與 M2 實機備料複核

2026-12-07 07:56 Asia/Taipei (UTC+08:00)｜以遠端整合 `4c9af2b3d211d5a0a9dcb8bc28a449cbcf521033` 核對 G1 三包結案提交 `ad379824b584eb751b175a7bce55ac7dde95d7d4` 與 M2 模擬報告提交 `e3682419fa3f9e9aac0ec16740bf9601f47e8178` 均在整合歷史。三包報告、D365 變更紀錄、90 與線 C 進度資料均已登錄。本輪 goodshepherd20 已發布 `9-trial-stage`、`10` 唯讀 verify 均回 0，測試站公開 Readiness 回 HTTP 200。回執目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912`。會友範本 SHA-256 `76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF` 與核定值一致，進度頁守門 28／28。

原 03 §6 的實機備料仍缺同輪平台備份與驗證回執、甲乙測試教會歷史覆蓋、F12 父交易的已發布讀回，以及同部署首寫前可核的 F11／Hangfire／LINE／D365 資源基線。沿原清冊 R2-C-009、012–018、021 追蹤。M2 第一輪模擬已記「待判定」，當輪正式會友／小組尚未載入。外部雙模型審查因供應商額度不足未完成。

2026-12-07 08:09 Asia/Taipei (UTC+08:00)｜08:01 持環境鎖唯讀測試 1／1。goodshepherd20 的五個 F12 父 Action 與舊建戶別名登錄各 0 筆。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/f12-registration-capability.json`，SHA-256 `C69B86D342B8DB2683803479D2ED8A86F3F0041B0DDA540D87BE9E03D6BCA165`。08:08 的 UI 匯出首輪因原目的地已存在而回 1。改在同工作樹的隔離輸出目錄後成功，原版控 UI 檔案保留。三份 XML 逐檔雜湊及 ZIP 內文均已核對。封存 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/ui-solution-export.zip`，SHA-256 `97BD2A4E2C63E96E520857A5A85470632120C28AB4A4C3DFCB37A06C60DC0647`。匯出回執 SHA-256 `3BB83D4EBD595035F6FC59DDB120656BF4225743C33288EBF34623F3C489E34D`。本次僅為前置快照，正式彩排首寫前仍須取同輪 UI 匯出與其餘基線。

2026-12-07 10:26 Asia/Taipei (UTC+08:00)｜goodshepherd20 的 CX-034／F12 持鎖只讀 `9-f12-readonly`：plan 回 0，86 項均為建立或納入，包含兩張新表、35 欄、5 個鍵及 44 個納入操作。已發布 verify 回 1，父 Action 登錄各零筆。計畫 SHA-256 `0A2F48A8941553BD139F462CFE942A8B5173A61634C0E66E8E91A420544A772B`，回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912`。後續用同一 D365 身分證明父 Action、權威時鐘、職權及逐鍵回收；M2 保留實機待備料。外部雙模型審查因供應商額度不足未完成。

2026-12-07 10:34 Asia/Taipei (UTC+08:00)｜唯讀核對 GoodShepherd2Test 的原部署紀錄。前一版部署包仍在，SHA-256 `86004F3F3C60920265EC0190CD3257704B8AA2AA29FC0576C24FA43E9465963B`。本次主機查詢沒有觀察到 IIS worker，F11 開關未存在，PATH 未找到計數工具；資源數值仍待同輪取證。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/test-station-preflight.json`，SHA-256 `232992143BFCA2C0071987DE5B9BED48528473B191F1D57151DE3C2AD1C13B03`。

2026-12-07 12:07 Asia/Taipei (UTC+08:00)｜ad3804398 以核定篩選重跑 M2 雙教會原案與無邀請碼註冊等 Web 3／3，TRX SHA-256 A1D0F2597E3715F562411AC0BBD6E701D32EC61D8117189FF9A7F7A7832E77BF。資源基線比較器離線 18／18，UTF-8 紀錄 SHA-256 1C295B31311F2D5D4654E65F6BB920F232E681563CCBF3321E9627899887C35C。兩份原件 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332。F12 七類占名唯讀完成，正式可執行的組合根、甲乙權威歷史及同輪維運備份與資源基線仍缺，依 CX-037 繼續停寫和停合併。


## 03 §6 實機備料逐項讀回

2026-12-07 12:17 Asia/Taipei (UTC+08:00)｜整合遠端 `ca07c9819038d90f45d2a778654d1605ec8afdff` 已包含 G1-0b、G1-8、G2-0 結案及 M2 第一輪模擬報告。CX-037 原單仍為「要停／待處理」，本輪以原件核對備料。外部雙模型審查因供應商額度不足未完成。

| §6 | 已核實的備料 | 正式回合的可驗證下一步 |
|---|---|---|
| 1 測試站 | 既有 GoodShepherd2Test 部署 625db8770 回 Readiness 200，10:32 主機前置回執保有前版包指紋。 | CX-037 放行後比對整合 HEAD、站台實際版本、部署回執、Readiness 及同一 worker 的 PID 和起始時間。 |
| 2 三項備份 | 08:08 的 UI ZIP 已複驗 SHA-256 `97BD2A4E2C63E96E520857A5A85470632120C28AB4A4C3DFCB37A06C60DC0647`。前版部署包在 10:32 回執中的 SHA-256 為 `86004F3F3C60920265EC0190CD3257704B8AA2AA29FC0576C24FA43E9465963B`。 | 同輪重取 UI ZIP 與前版部署包指紋，收維運同輪 `GoodShepherd2Platform` 備份原件、來源、時間、雜湊及還原驗證回執（R2-C-012、014）。 |
| 3 F12 與載入資料 | 版控 CSV 有 20 筆，SHA-256 `76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF`。已有 G1-8 正式引擎匯入、同檔重送與精確回收的既有證據。F12 登錄清冊的 42 個查核全為零，SHA-256 `EB25E5D3DFC8B63A26172C767B494C8D99B446021D3FA192725D5AA0A4317005`。 | 先收齊 `g001–g049` 權威歷史、核對兩碼當輪狀態，並驗 F12 正式父交易、獨立權威時計、有效執行身分及逐鍵清理，再填甲乙原案和正式 ID。以 G1-8 載入當輪會友，僅用 G1-6 服務建必要小組。C-006 是 03 §6 用語修正，課程在含課程的彩排由對應服務建立（R2-C-009、018、021）。 |
| 4 資源基線 | 離線比較器 18／18，涵蓋缺值及漏列拒絕。10:32 的前置回執未觀察到 F11 開關或取樣工具，原資料仍待補。 | 以同一組織、部署、worker、Hangfire 儲存及測試 Channel 取首寫前和清理後的佇列、Hangfire 三態、宮格與 alias、名額、連線及 D365 逐表筆數，精確核對清冊及基線（R2-C-015、026）。 |
| 5 彩排腳本 | 11 個步驟都有【手機】或【模擬】標記、甲乙歸屬、預期結果與應收證據。已有當輪資料回收順序和首末資源檢查。 | 在受限清冊填寫核定代碼、原案與測試身分，手機依第二輪排程（R2-C-016、017）。 |

整合版的 M2 第一輪模擬為「待判定」。實機備料維持待補，兩份平台對帳仍由 CX-037 原單追蹤。[彩排腳本](GS2-M2-彩排腳本.md) · [UI 匯出回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/ui-export-receipt.json>) · [站台前置回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/test-station-preflight.json>) · [F12 登錄清冊](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/f12-component-inventory-20261207-105257/component-inventory.json>)

## CX-007 現站預檢與 M2 首寫前置

2026-12-07 14:14 Asia/Taipei (UTC+08:00)｜依線 B 的 GS2-B-CX007-DEPLOYED-PREFLIGHT-001 複驗兩份回執。2026-12-07 13:14 台北時間，GoodShepherd2Test 的公開存活與就緒各回 HTTP 200。部署登錄 `dac8643a46b1e2977545e6d0617a839535a639c1` 為整合遠端 `a74d034feed471eca5c1bb27d09adeb880989724` 的祖先，兩份探測來源及修正後的 F4 額度與啟用呼叫已有版控核對。現站證據可供 M2 §6 第 1 項的部署比對。當輪站內版號、公開組態指紋、worker 身分與有效權限仍待原站回執。線 B 的 g201／T01 清冊用於 CX-007 宮格窗口，M2 甲乙仍依 R2-C-018 核對 g001–g049 全期歷史後選碼。[健康預檢](<C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-existing-site-preflight-20261207-131401/preflight.json>) · [版控來源核對](<C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-existing-site-preflight-20261207-131401/source-correction.json>)

本段記錄時，線 C 後續實機依 GS2-C-R1-INTEGRATION-UNTRACKED-002 暫停。12 月 7 日使用者解除停線，現況見下方部署與備料複驗。M2 正式回合待同輪 UI 匯出與前版部署包指紋、維運備份與驗證回執、F12 正式父交易，以及 F11、Hangfire、LINE 和 D365 逐項基線。G1 三包結案與 M2 模擬提交已在本次整合歷史。

此輪重新執行 M2 資源比較器，18／18 通過。相同計數仍須驗同一 worker、部署及 Channel，且每項當輪清冊主鍵均須查無殘留。本機測試回執 SHA-256 `0CD4F2E27D9E41B1B23034755E1A953EB3574A210AE2397A87FF0EC70FC5EF4C`。[基線測試回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx007-readback-20261207-141641/m2-baseline.log>)

2026-12-07 17:10 Asia/Taipei (UTC+08:00)｜M2 同版複驗：GoodShepherd2Test 已部署 f19f12f5adcfe290c415f80bdbd06059d54928fb。當次 UI ZIP 已封存，含 8 張表單及 15 份檢視，前版部署包指紋也已核對。兩教會試用、同名同電話候選及精確清理之定向案例，以及 18 項基線比對均通過。實機備料仍待同輪平台備份、正式 F12、甲乙教會全期歷史及各項資源首末讀回。90 維持待判定。 [同版離線回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/m2-m3/verification.json>) · [部署讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/final-gate/deploy-readback.json>)

2026-12-07 23:00 Asia/Taipei (UTC+08:00)｜M2 依 02 §6 已部署整合 d3e429379d255e326d9cb3fa3f8a6bdf12744a19。正式部署記錄讀回 live、ready 各 200，保留原設定指紋與私有 profile，三項試用值為 30、true、1。前一版部署包已讀回 SHA-256 D131F5177A10591F167A64DEB9A804B13D65470BE7A078F1C22EDA9532B3C6CC。本輪 20 筆範本的核定雜湊相符。Core net48／net10.0 各 28／28，Web 34／34、F12 精確回收 17／17，基線比較 18／18。Web 已核原案、跨教會拒絕、牧養節點與會員匯入。當輪 UI 匯出仍待 SDK 路徑，平台備份由維運交付。F12 歷史、正式父交易與全套資源取樣待補，尚未建立或載入甲乙資料。 [03 §6 本輪回執](<C:\ProgramData\SpeechMessage\evidence\gs2\M2\lane-c-section6-exact-20261207-224412\section6-verification.json>)，SHA-256 3F7752C55049EFBDCC6A6B9B37C77400FFC20A961BE2A484F1FA13A0F4D369CF。

2026-12-08 01:10 Asia/Taipei (UTC+08:00)｜03 §6／CX-021 回復組合核對已補離線守門。M2 首寫操作命令核對同一回合的 UI ZIP、平台備份與前版部署包，逐檔串流驗 SHA-256。定向 20／20。正式維運原件、甲乙原清冊與同輪 F11、Hangfire 基線仍待交付。 [同版定向回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/green.log>) SHA-256 52E6B65145AF5B5C0C4B2280C7DD8107627A7BB805EEA342FDF330D9AF20AE0D。

2026-12-08 01:41 Asia/Taipei (UTC+08:00)｜GoodShepherd2Test 部署整合 `1bfa2746b02397675b3d26433387f451c5d9787f`。Release 全方案 32 組 15,829／15,829 通過，零失敗、零略過，CX-037 原十案零執行。部署沿 PreserveConfiguration，live、ready 各回 200，保留原設定指紋，三個核定試用值為 30、true、1。前一版部署包讀回 SHA-256 `58C9190C93027652DC99916AAA857C529FC8207AF675783A84D31E06920CE1C3`。工作站於 01:44 至核定 SDK 主機的匿名 WSDL 仍逾時。M2 首寫待當輪 UI 匯出、維運備份與驗證、正式 F12、甲乙原清冊與完整資源基線。[測試站部署讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/site-deployment-readback.json>)（SHA-256 8FAC5F4C5DD3ECDC53A58224C51FC4496DAEFB10EFF045CE8B0880A72E4F05D3）、[SDK 入口探測](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/sdk-endpoint-post-site-deployment.json>)（SHA-256 F3F0DD33DF6B88DB62FD9E0BCB70385B1D4ABE0157129ACAA0490C47386A7010）。

2026-12-08 02:12 Asia/Taipei (UTC+08:00)｜在 GoodShepherd2Test 程式版 1bfa2746b 所在部署期間，以整合同程式來源的部署工具在 goodshepherd20 取得 SpeechMessagePlatformUi，核對三份原 XML SHA-256 與 ZIP 內文。按命令隔離的測試路徑以原 TLS 和既有認證回 0。CX-034 的正式組件具名測試 1／1，已有同名組件，正式 V2 父型別查無。M2 正式首寫仍需 F12、甲乙原清冊與完整資源基線，平台備份及驗證沿 CX-021 維運交付。[UI 匯出和組件讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/sdk-preparation-20261208-021156/sdk-preparation.json>)（SHA-256 241CC0C915F8E2FD88080D28B404BD2DE464D12C54E27237369CC7F66CD2EC8A）。

2026-12-08 03:45 Asia/Taipei (UTC+08:00)｜整合程式 3ff22693e、報告提交 9c133d048。Web 17／17 及基線比較器 20／20。覆蓋原申請啟用、同名註冊、匯入及原宮格清理。03 §6 當輪平台備份、正式 F12、甲乙歷史及同源資源基線仍須依原來源交付。 [同版具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/m6-m2-m5-same-version-20261208-034442/readback.json>)（SHA-256 2B20E165311D472BE6C895EF253E295606963EA5DD178483CBA6B06F906F821D）。

2026-12-08 04:48 Asia/Taipei (UTC+08:00)｜兩個 F11 gauge 已由載入產品 Hosting 組件的合成程序實際取樣，原始 CSV 經彩排比較器讀回佇列與租約 3／2、排空 0／0。D365APP01 唯讀預檢核對測試站部署 1bfa2746b、net10.0 設定及取樣能力。受限取樣開關與 PATH 工具仍待配置，正式首末基線維持待補。 [比較器讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/f11-product-meter-collector-20261208-044144/baseline-parser-readback.json>) SHA-256 70C1D710048C7B3BE21897FE58FAE52C60D21EAB0A5EE0B47723A763EAA5D329。 [測試站預檢](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/f11-test-runtime-preflight-20261208-043959.json>) SHA-256 12DD45478345B32EB967F0EF9030C23C6EC940D578E7FD65661BF26B28AA3082。

2026-12-08 10:35 Asia/Taipei (UTC+08:00)｜線 C 在目前整合候選重跑 M2 離線彩排入口，Web 2／2、零失敗及略過。TRX SHA-256 09CF434D0316FD8B907DB2E2AEFC3038E66139ECEB34C0A22773A17822D18EDF，回執目錄 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/20261208-103345。手機、原資料歷史覆蓋、維運備份及同輪權威清場仍依 R2-C 清冊，不列為模擬通過。

2026-12-09 01:54 Asia/Taipei (UTC+08:00)｜依 02 §4 篩選守門 3／3 通過後，在線 C `gs2/lane-c` HEAD `4728692febda5e6a8d87879cc921db9eb9057bf4` 重跑 M2-Web-Onboarding，2／2、零失敗、零略過。與 M3–M5 一起執行的總回執摘要 SHA-256 `6B80F49665F1423CC15CD302BF3067AA01C83CCAA8FF2666CD955C4433D2F567`，位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261209/20261209-015426/summary.md`。此為離線模擬；手機、維運備份、F12 實機首寫與全輪權威清場仍列第二輪。

## 2026-12-12 共同啟動器離線案例複跑

2026-12-12 13:14 Asia/Taipei (UTC+08:00)｜線 C 使用共同啟動器逐一重跑 M2–M5 對應離線案例，不呼叫彩排腳本內的直接 dotnet test。19 份 TRX 共 183／183 通過、0 失敗、0 略過；M2 16、M3 54、M4 3、M5 110。總索引 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/m2-m5-simulated-rehearsal/lane-c-20261212-final/summary-final.json，SHA-256 EA00AF7A3F675F001C9EF9F065BD917BAB8DF7A37586864EBF796CB409EE840B。六個預定專案／工作包測試組均由啟動器派送，另加 M2 MenuCleanup、M3 出席週報及奉獻正向向量。此輪只驗本機合成依賴。F12 首寫、D365／T01／帳期權威讀回、同輪資源首末與逐鍵清理仍缺，90 彩排狀態不改為通過；STOP-002 仍待處理，M2–M6 彩排結案未成立。外部雙模型審查因供應商額度不足未完成。


2026-12-16 09:22 Asia/Taipei (UTC+08:00)｜整合 SHA `4ccacc67a93df3c55a1bc7179c835c5a6c976f95` M2 定向複驗
透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 串行執行 M2 對應離線組，步驟 4 啟用 1／1、步驟 8 無邀請碼同名送審 1／1、步驟 11 精確清場 14／14，合計 16／16 通過，0 失敗、0 略過。TRX 絕對路徑與 SHA-256 如下。

| M2 步驟 | 結果 | 完整 TRX 路徑 | SHA-256 |
|---|---:|---|---|
| 4 啟用 | 1／1 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-4ccacc67-20261216\M2Step4ActivationTests\tests_net10.0_20261216092107.trx` | `80F419D51B565C06CD3D906610C0F21A31E0B13A23BF537BDFB02926E56FDEE2` |
| 8 無邀請碼同名送審 | 1／1 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-4ccacc67-20261216\RegistrationRehearsalTests\tests_net10.0_20261216092121.trx` | `543C754872D7634207689EC94D697147EE2F34E9357A2D06DD6F46949268B69C` |
| 11 精確清場 | 14／14 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\m2-4ccacc67-20261216\MenuCleanupSessionTests\tests_net10.0_20261216092114.trx` | `EA2114A8A1A2182B3F63E322A5FF88C6B40E6799B424F90BC631EFAC2375833E` |

本次為整合 SHA 上的離線合成測試，未連 D365、LINE 或銀行。原報告中手機與正式同輪權威／基線缺件仍照第二輪清冊，不因本次定向通過而改判。

## 2026-12-16 12:35 Asia/Taipei (UTC+08:00)｜M6 同版回跑

整合 SHA `554d8ecd27f1414e2bc03a3a6f3f538201fe9ae5`，步驟 4 啟用 1／1、8 無邀請碼送審 1／1、11 排空與精確清理契約 14／14。均為離線案例，未在此回合建立真實測試教會。完整分組 TRX 和 SHA-256 由 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\c-guard-1216-1153\m6\summary.json` 索引。F12 首次註冊移 R2-C-033，備份與基準教會依 R2-C-012、018，手機依 R2-C-019。第一輪模擬完成，維持待判定。
