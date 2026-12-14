# 線 C 審查紀錄

2026-12-05 12:55 Asia/Taipei (UTC+08:00)｜G2-0 已發布且 LiveGS2 17／17，整合候選的並行全方案測試首輪在 Windows 匯出檔鎖與線 B LocalDB 逾時各失敗一項，串行複驗續行。CX-008 定向 44 項通過，實機僅新增 g201 的唯一管理角色一筆核定權限；CX-002 定向 5 項通過，CR-A-008 套用及 SDK 獨立驗證通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 13:01 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。依使用者指示暫停外部分析、審查及重試。高風險的 D365 發布與租戶守門仍待外部安全審查，現階段記錄本地驗證結果。額度恢復或使用者另行通知後按原提示補審。

2026-12-04 15:09 Asia/Taipei (UTC+08:00)｜本地 Release 全方案建置通過，Deployment 3,467 案與守門外掛 21 案通過。新增 C-025 限定發布入口後再跑部署相關 136 案通過。合成案例覆蓋只發布單一實體、零匯入、拒絕實質 XML／結構差異、SDK 租約由外層擁有。實機限定發布成功，完整 metadata SHA-256 前後相同。C-019 獨立守門組件與外部安全審查待完成。

2026-12-04 15:46 Asia/Taipei (UTC+08:00)｜G1 主表單完整標籤讀取修正後 158 項離線測試及 2,521 檔文件檢查通過。goodshepherd20 verify 回 0，唯讀重產零差異。construction 部分套用，D365 回 0x80040216。Windows 伺服器事件同時段有 SQL 2905、嚴重性 25 及 assertion，尚未完成伺服器故障排除及三組織放行。外部雙模型審查因供應商額度不足未完成。

2026-12-04 16:35 Asia/Taipei (UTC+08:00)｜C-019 本地部署契約 216 項、平台外掛 130 項、打包檢查 66 項、Hosting 架構 325 項均通過。方案列出獨立組件一次，Debug／Release 的 ActiveCfg 與 Build.0 齊備。文件檢查 2,522 檔零失敗，變更的 C# 檔通過 UTF-8 無 BOM、CRLF 與尾端換行檢查。三組織合成守門 CLI 已驗證新增操作、F3 組件隔離、回復與 SDK 租約歸還。正式簽章、C-013 的測試組織及適用 Host 寫入拒絕、高風險安全審查仍待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 17:04 Asia/Taipei (UTC+08:00)｜全方案 Release 依 02 §4 的原篩選，使用核准的本機測試資料庫，以單一 MSBuild 節點重跑，32 回合共 11,964 項通過、0 失敗，exit 0。前輪兩個排程案例在分開執行時亦均通過。此全方案結果取自會友 CSV 已納入、六態標籤最新變更前的程式快照。六態標籤另有更新後的 5 項合成測試通過。全方案 log SHA-256 為 CEE9FA5426FA3F446489AF090303A05BCEA4AC4AFB202A5E3F646D50EC1CE940。外部雙模型審查因供應商額度不足未完成。

2026-12-04 17:12 Asia/Taipei (UTC+08:00)｜含六態標籤檢核的最新 Deployment 完整離線套件為 3,484 項通過、0 失敗，exit 0。日誌 SHA-256 為 A32EE9908F9F1A70A1EFAFE70A4DAA42109B7824CF83E530839D60A9D81DF0CC。六態標籤的 D365 實機讀回仍待 C-031。

2026-12-04 17:34 Asia/Taipei (UTC+08:00)｜G1-8 Core 淨增驗證含單交易、同檔重送、同檔並行勝者讀回、跨教會小組參照及交易故障整批回復的合成案例。Web 本機 HTTP 驗證 F8 群組權限拒絕及預覽票據跨租戶拒絕，租約回到基線。Core 各 427、Web 429，全數通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 18:01 Asia/Taipei (UTC+08:00)｜完成通知以合成 SDK 驗證完整管理員名單及不同正式 Contact 的 LINE 身分衝突拒絕。真本機 HTTP 以合成 F5 注入逾時，確認匯入仍回成功、重送不再次寫入且通知事件鍵相同。F12 端點驗 g001／g049、拒絕邊界外代碼，三筆租戶級權限只落於該次管理角色並隨測試教會清理。外部雙模型審查因供應商額度不足未完成。

2026-12-04 18:07 Asia/Taipei (UTC+08:00)｜最新部署工具完整離線套件 3,489 項通過，0 失敗，日誌 SHA-256 為 F86CF573DCF4CA6A59B7279D101DF3CEB21014250069F0C161ED5C8FAE5152A4。檔案說明檢查 2,536 檔零失敗。外部雙模型審查因供應商額度不足未完成。

2026-12-04 18:25 Asia/Taipei (UTC+08:00)｜G2-0 六組舊鍵欄盤點及補值的正式部署入口已接線。13 項合成測試涵蓋正確範圍、發布欄位缺漏、並行拒絕、衝突零寫入、唯讀、套用、組織鎖與 SDK 租約歸還。部署專案離線 3,502 項與進度頁 28 項通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 18:36 Asia/Taipei (UTC+08:00)｜M2 F12 以 13f043bf 保全測試教會管理角色的牧養節點租戶級權限及精確清理腳本。一次較廣測試篩選選入兩個實機入口，分別於環境鎖與回合識別前置拒絕，未開啟實機操作。改以排除 Live、Live3P、LiveGS2 篩選後 F12 相關 266 項與部署專案 3,502 項離線全通過。C-013 匯入寫入層 Core 各目標 428 項通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 18:50 Asia/Taipei (UTC+08:00)｜G2-0 六欄先行計畫以明確的 phase 範圍納入結構雜湊。第一輪完整測試發現舊 phase 10 格式相容性回歸，已改由獨立範圍識別分流。最終部署專案離線 3,511 項通過。用既有 goodshepherd20 metadata 快照離線重算得到 6 個新增欄位，另納入 6 個欄位及 4 個實體的方案元件。外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:01 Asia/Taipei (UTC+08:00)｜G2-0 產品 JSON 候選與三個獨立案例已驗，覆蓋新舊表欄位、9 組鍵、租戶欄及 phase 9 隔離。部署專案離線 3,514 項全通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:08 Asia/Taipei (UTC+08:00)｜G2 五份檢視表候選通過實際 XML 產生器、狀態與日期拒絕測試。部署專案離線 3,520 項通過。逾期零分鐘與年度作業的 D365 實機結果待依正式批次讀回。外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:14 Asia/Taipei (UTC+08:00)｜M2 的角色查詢只授權給 F12 建立的彩排管理角色，權限範圍是教會租戶，動作是 Read。合成交易讀回兩種角色旗標，並保留精確清理基線。F12 266 項離線通過，實機權限讀回待環境解鎖。外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:25 Asia/Taipei (UTC+08:00)｜使用者取消 C-031 的 DBCC CHECKDB 與 SQL 登入，改為唯讀 Windows 事件及 SQL errorlog，接著透過 SDK verify。G1-0b 與第二批只限 goodshepherd20。construction 的部分套用及剩 130 項計畫保留，association 維持原狀，兩組織的同步延至各自產品開工前。 2026-12-04 15:46–19:19:26 台北時間。本機唯讀證據顯示 Application 記錄 9,022 筆嚴重性 25，System 為 0 筆。SQL errorlog 記錄 18,044 筆相符行，錯誤碼皆為 2905，最新為 19:19:25.680。goodshepherd20 的 SDK verify 19:22:08–19:24:10 回 0。環境檢查有嚴重性 25，故維持要停。 外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:32 Asia/Taipei (UTC+08:00)｜C-033 課程三態同值及 C-034 雙外連投影與未知付款條件通過 59 項聚焦案例、3,521 項部署專案離線套件。C-032／C-035 的第二批實機及外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 19:45 Asia/Taipei (UTC+08:00)｜C-032 認證真組織後只查 account 單欄，分頁與暫存有界，標準輸出只顯示計數與索引狀態。合成 CLI 驗錯組織、錯參數及租約歸還，部署離線 3,531 項全通過。環境要停未解除，尚無第二批實機結果。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:06 Asia/Taipei (UTC+08:00)｜19:50 核定 goodshepherd20 唯讀交接已發、D365 寫入續停。C-035 測試涵蓋付款意圖建立的模式必填、允許值、更新同值、更新更改或清空、缺映像與外掛註冊限制。平台外掛 139 項、部署離線 3,532 項通過。文件說明 2,547 檔零失敗，四個 C# 工作檔通過 UTF-8 無 BOM、CRLF 與尾端換行驗證。付款意圖重啟／回呼實機、外掛正式簽章及註冊待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:12 Asia/Taipei (UTC+08:00)｜goodshepherd20 的已發布結構及宮格六態唯讀案例 1 項通過。C-032 當次唯讀盤點 4 筆均空、索引 Missing。進度頁測試 28 項通過，內建瀏覽器攔截本機檔案網址，畫面待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:20 Asia/Taipei (UTC+08:00)｜CR-A-004 三個快照離線案例通過。核對原 phase 9 零操作及只含兩項新增、兩項納入。已保存組織身分、匯出及計畫雜湊。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:31 Asia/Taipei (UTC+08:00)｜G2-0 完整 phase 10 路由、舊鍵欄盤點、只新增 UI 及共用方案外殼隔離已驗。焦點 33 項、部署離線 3,545 項、文件說明 2,549 檔零失敗。C# 位元組驗證通過。高風險部署外部安全審查及 D365 實機驗收待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:40 Asia/Taipei (UTC+08:00)｜G2-0 驗收程式的八個離線案例及部署離線 3,553 項通過。文件說明 2,551 檔及 UTF-8／CRLF 檢查通過。以正常測試篩選成功發現 15 個 G2-0 實機項目，尚未執行驗收。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:50 Asia/Taipei (UTC+08:00)｜M2 實際範本在雙目標的合成 SDK 路徑建立 20 筆、重送原批次且零新增交易。匯入聚焦各 16 項與基線比較器 3 項通過。實機備份、開通銜接、必要小組與資源清理待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-04 20:55 Asia/Taipei (UTC+08:00)｜M2 資源計數及精確主鍵讀回的離線驗證 4 項通過，文件檢查 2,553 檔零失敗。仍待具備額外彩排記錄的實機清理入口及當輪基線。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:02 Asia/Taipei (UTC+08:00)｜G1-8 已接上 F12 彩排匯入批次清理。32 項服務測試、完整離線部署 3,556 項以及 2,553 檔文件檢查通過。高風險資料清理待實機與外部安全審查。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:07 Asia/Taipei (UTC+08:00)｜補上 01C G1-0b 測試站路由唯讀證據，並確認主機仍有 2905／25。D365 寫入及適用高風險審查仍待放行。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:15 Asia/Taipei (UTC+08:00)｜G1-8 的匯入焦點合成測試在 net10.0、net48 各 18 項通過。新增預設 1,000 列的交易封套與拒絕後零發布、零重送案例。D365 9.1 實機交易容量及外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:24 Asia/Taipei (UTC+08:00)｜M2 本地資源比較器 5 項通過，包含兩份清理讀回同時缺漏一筆建立清冊主鍵、跨教會、殘留及完整證據雜湊。D365 清理執行與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:37 Asia/Taipei (UTC+08:00)｜G1-8／M2 的 F5 發送清理已通過 6 項合成案例，涵蓋跨教會、錯 Channel、錯批次鍵、待對帳及並行版本改變。完整部署離線 3,562 項、文件說明 2,555 檔通過。D365 實機與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:49 Asia/Taipei (UTC+08:00)｜M2 牧養清理 6 項合成、完整部署離線 3,568 項及文件說明 2,556 檔通過。清冊以正式主鍵核對遠端教會及相依關係，條件刪除失敗時保留交易範圍與證據。實機 SDK 交易與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 21:55 Asia/Taipei (UTC+08:00)｜CR-A-006 獨立候選通過既有快照的精確只新增驗證。CR-A-004／006 共 4 項通過。M2 清冊及計數比較的 6 項合成測試通過。實機結構、來源功能的清理路徑及高風險安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:02 Asia/Taipei (UTC+08:00)｜G1-0b 的實機發現及入口範圍已限 goodshepherd20。核對 23 個已發現結構與資料案例、4 項回歸、完整部署離線 3,572 項及 2,557 檔文件說明。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:08 Asia/Taipei (UTC+08:00)｜C-013 目前 7 個實體均能發現三種 SDK 拒絕案例；與實際部署清單對照通過。離線部署 3,573 項通過。實機拒絕與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:18 Asia/Taipei (UTC+08:00)｜G1-8 SDK 驗收入口已建置，正常 LiveGS2 篩選發現一案。完整部署離線 3,573 項、文件說明 2,560 檔通過。專用教會回收及傳輸不明留證仍須實機確認。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:27 Asia/Taipei (UTC+08:00)｜G1-8 實機驗收入口的成功、明確回滾、提交後回應遺失已通過三項合成測試，核對精確清理、資料保留及寫前清冊。完整部署離線 3,576 項、文件說明 2,561 檔通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:40 Asia/Taipei (UTC+08:00)｜G1-0b 只讀診斷的原始 SQL 快照、goodshepherd20 SDK verify 回執和交接文件 SHA-256 重驗相符。最新 Windows 事件仍有嚴重性 25，實機停寫繼續。結構讀回已交接 A、B，C-013 實機守門、第二批寫入與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。

2026-12-04 22:59 Asia/Taipei (UTC+08:00)｜Release 全方案建置通過（68 警告，0 錯誤）。第一輪完整測試發現 F8 反射呼叫仍用 phase 參數加入前的簽章，三組織測試在進入解析器前失敗。已對齊簽章並驗證預設 phase 未指定及單檔覆寫拒絕，F8 專案 253 項通過。首輪另有 Hosting 回合中止、電子發票缺本機測試資料庫設定。全方案已使用核准的本機測試資料庫重跑。外部雙模型審查因供應商額度不足未完成。

2026-12-04 23:04 Asia/Taipei (UTC+08:00)｜另外隔離執行 Hosting Release 共 457 項通過。首輪在五分鐘無總結時停止該子程序，隔離回合實際耗時 7.39 分鐘。Hosting 回執 SHA-256 20E7842E8EE2400054112DA5B3E224B5F98BC2A5992DC247CF56DAD0799495E7。外部雙模型審查因供應商額度不足未完成。

2026-12-04 23:10 Asia/Taipei (UTC+08:00)｜Release 全方案重跑使用核准的本機測試資料庫，排除實機分類，32 組共 12,096 項通過，exit 0。SHA-256 480FAFC45385DE9E165A43C2EF0AF472AC0D00C60A92480F5509BDFCA8B2F33A。文件檢查 2,562 檔、進度頁 28 項及 M2 基線比較 6 項通過。外部雙模型審查因供應商額度不足未完成。

2026-12-04 23:16 Asia/Taipei (UTC+08:00)｜核對線 B f31dd9376 的 C-013 宮格、牧養節點及教會設定 Host 空範圍案例及 Release 82/82 回執。G1 包起點的差異編碼檢查 128 檔零失敗。三份版控 UI XML 只修正 BOM 或檔尾換行，解析結構前後相同。正規化前的三份檔案與 SHA-256 已保存在 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/platform-ui-original-xml，Git 原始來源為 5267b958d。UI 封裝驗證 29 項通過。M2 載入腳本的固定診斷改用 ASCII 英文，合成傳輸驗證預覽、確認、錯誤結果拒絕及每個分支釋放 CSV 緩衝區。外部雙模型審查因供應商額度不足未完成。

2026-12-04 23:23 Asia/Taipei (UTC+08:00)｜C-005 先以 F3 實際投影重現 goodshepherd20 的 list 歸屬缺口，再修正 G1 的逐項清單。部署離線 3,576 項、變更檔編碼 128 檔、文件檢查 2,562 檔通過。既有 metadata 匯出已核對 list 身分與方案元件。外部雙模型審查因供應商額度不足未完成。

2026-12-05 08:05 Asia/Taipei (UTC+08:00)｜C-037 已解除 goodshepherd20 D365 停寫，construction、association 維持延期。第二批兩次 SDK verify 於 OnPremiseClient 建立連線時回 1。測試公開 Organization.svc 與 WSDL 逾時，D365APP01 的核定 WinRM 位址不可達。未讀得當次匯出、未執行 apply、未寫種子；第二次回執 SHA-256 99B1BBA117165A5011C57E72E113D9C1823D0C65CBEC03BC886EE6FF228933A6，位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/second-batch-20261205-075319。未進入 apply，現有回執無法判定本次主機的 823／824／605 或磁碟狀態。連線恢復後依 C-037 重驗。

2026-12-05 08:05 Asia/Taipei (UTC+08:00)｜CR-A-004／005／006 候選以 --phase 9-second 明確限制 goodshepherd20 平台層第二批。舊匯出離線核對新增 account 產品欄與原 Lookup 鍵、申請兩個選填時間欄、付款意圖及兩個替代鍵。C-035 啟用方式必填，C-039 保留原四態並加 100000004 已取消，new_amount 為整數 TWD 元 1 至 2,000,000。C-038 採既有 list 及有效 F8 指派，兩個帶領人不一致即拒絕，CR-B-002 結構退回。C-038 種子待既有角色唯讀盤點；C-049 種子待 GS2-C-C049-SEED-ROLES-001 確認授權角色與範圍。外部雙模型審查因供應商額度不足未完成。

2026-12-05 08:09 Asia/Taipei (UTC+08:00)｜第二批部署入口使用第一批定義重驗既有結構，拒絕異組織 GUID、第一批補寫及未核定操作。C-039 的 SDK 整數範圍與已發布 metadata 都由工具精確比對。定向測試 32 項通過，回執 second-batch-focused.log，SHA-256 59BB5FD3A3BD3A5DBBBC25C4EF563FC74BDC3F916FFC31ED9D2B315CE7ABF32D。C-013 實際守門註冊與兩組種子仍待實機，尚無第二批讀回。

2026-12-05 09:00 Asia/Taipei (UTC+08:00)｜C-037 重啟後驗證。使用者 08:45 通知已重啟，Windows 讀回最後開機時間 08:28:08.846。實際 SQL ERRORLOG 取樣迄 08:57:39，開機後涵蓋 522 行，2905／嚴重性 25、823、824、605 均為 0，Windows Application 的 823／824／605 亦為 0，日誌磁碟 C: 剩餘 96.68%。回執 SHA-256 90B063830CD948E7DF3D76220D4712744B99BADD594CFE9FACC0BC9906FB3B31。持 test-env-d365.lock 於 08:48–08:53 依序執行 SDK verify、export-metadata、C-032 inspect-application-key，三者都在 OnPremiseClient 建立連線時回 1，回執 SHA-256 39E3D64794AF87ADA14AA46B8F4AB6980CDE6B3EA94F63E22E23B7CED51DADAD。公開及 D365APP01 本機的 Organization.svc WSDL 請求皆逾時。Microsoft Dynamics CRM 站台及 CRMAppPool 讀回 Started。MSCRMAsyncService 08:52 一次讀到 Stopped，08:56 與 08:58 讀到 Running。本輪以查詢與日誌讀取取證，無 SQL 登入、部署套用、種子、服務操作或其他組織操作。當次匯出與讀回待 WSDL／SDK 恢復。證據位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/second-batch-restart-20261205。

2026-12-05 09:22 Asia/Taipei (UTC+08:00)｜C-037 套用前 verify=0，當次匯出 SHA-256 0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C；37 項只新增計畫 SHA-256 F9D98A15867E4A026647D4444941F637DDEA5BCA23D067DBCDF5C81E07044318。apply 在發布前一致性檢查回 1；未重試。套用後匯出 SHA-256 F34D4C7E516F5345780CAC427B342BEF2DD1C72C969FBA2A91A65DC2D9EBB4E2，1 新表、15 欄、3 鍵。已發布 SDK verify 於 09:20 回 0，三鍵 Active。前後差分及正式已發布結構已交接線 A、B，詳細情形見 GS2-C-SECOND-READBACK-001。C-013 守門、種子與首次發布守門異常待補。

歷程補記：2026-12-05 09:33 Asia/Taipei (UTC+08:00)｜C-013 回歸測試以真實第二批定義重現付款意圖漏註冊；好牧人改取完整 G1 結構後，定向離線 80 項通過。新增付款意圖缺教會、清空、改教會及改啟用方式的 SDK 驗收案例，尚待實機。獨立守門組件已用程序設定完成簽章打包，先產唯讀計畫核對。 外部雙模型審查因供應商額度不足未完成。

2026-12-05 09:49 Asia/Taipei (UTC+08:00)｜C-013／C-019／C-030／C-035。goodshepherd20 09:39 守門外掛套用及註冊 verify 均回 0。前後 phase 9-second SDK verify 都回 0。前匯出 SHA-256 F34D4C7E516F5345780CAC427B342BEF2DD1C72C969FBA2A91A65DC2D9EBB4E2，後匯出 SHA-256 2E07398500CA58BAE03F0E24B4CAD1A6F54776BA162885DEE41D1A376C7D630D。逐項差分 SHA-256 7405D669A5CC9F7B458375D9DC2F16D547725AE399CC12C7BAC717FE639E3713，既有 7,559 個步驟及其他匯出集合完全相同，新增 16 個守門步驟、8 個映像。09:40 只讀 SQL 日誌 2905／25 與 823／824／605 全為 0，剩餘 96.68%。SDK 逐表含付款意圖驗收 43／43，回執 SHA-256 266D4C48E167BF5C0384E3281ABC624F3EE549F52996637A8FF0BEEF499DC988。首次案件雙鍵測試的合成主名稱 42 字元超過 32 字元限制，離線回歸已重現並修正，複驗保留原精確拒重條件。外部雙模型審查因供應商額度不足未完成。

2026-12-05 09:49 Asia/Taipei (UTC+08:00)｜goodshepherd20 LiveGS2 1／1 通過。使用 G1-8 正式引擎匯入 20 筆範本會友，核對同名不同主鍵、原檔重送沿用原批次，按本回合正式主鍵確認零殘留。回執 SHA-256 E26432E9EA90F4D40393FEB694D461FA45E3A42C9A9896F6BAD3847D74B94B6F，位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/guard-preflight-20261205-093212/g1-import-live.log。F5 真實通知及手機測試仍待測試站與 Channel。外部雙模型審查因供應商額度不足未完成。

2026-12-05 09:56 Asia/Taipei (UTC+08:00)｜C-038 以核定 goodshepherd20 的 SDK Read-only F8 角色盤點回 0，new_role 回傳 0 筆、0 個角色代碼。證據 SHA-256 319F6FEBF6B00247DB54F17F463C2CF13F05435135D5A7E5D42FCD7A11233B25。依 C-038 使用 gs2.groupleader，待指定的 F12 測試教會存在後新增該教會的角色，並由線 B 按 T01 合成會友、清冊及帶領人驗證確認有效指派。C-049 仍待 GS2-C-C049-SEED-ROLES-001 指定範圍。外部雙模型審查因供應商額度不足未完成。

2026-12-05 09:56 Asia/Taipei (UTC+08:00)｜G2-0 持 test-env-d365.lock 取得 goodshepherd20 當次匯出，SHA-256 2E07398500CA58BAE03F0E24B4CAD1A6F54776BA162885DEE41D1A376C7D630D。六個先行鍵欄 plan 回 0，16 項為 CreateAttribute 6、IncludeAttribute 6、IncludeEntity 4，SHA-256 EBF6AC82BEA282FB6BEC7912B47E6AB416E4D9A5DB4008427EDB41DE8DB9343E。原始目錄 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/readonly-preflight-20261205-095012。此為唯讀計畫。六欄也會經過既有表完整發布前比對，需先以合成資料驗證實際新欄的服務端預設形狀，再安排套用與六表鍵盤點。

2026-12-05 09:59 Asia/Taipei (UTC+08:00)｜C-038 盤點及 C-032 相鄰唯讀入口定向 16 項、部署專案離線 3,583 項、文件 2,566 檔與變更編碼均通過。離線測試 SHA-256 B432DE06E7EB00B34B3285AE5D733802D6C8C364E95A49C492DF474630FC7BC5。進度頁 28 項與本方案原始頁渲染腳本的模擬文件檢查通過。內建瀏覽器拒絕使用本機 file URL，目視確認待補。外部雙模型審查因供應商額度不足未完成。

2026-12-05 10:17 Asia/Taipei (UTC+08:00)｜第二批第一次 apply 的完整寫前 baseline 計 49,036 個 wire 節點，既有比較範圍為 account、new_tenantapplication。與同一次計畫、發布後匯出及固定補值清單交叉比對，確認 account.new_product、account.new_ak_tenantapplication、new_tenantapplication.new_consenton、new_verifiedon 俱不在舊 FS 服務端補值範圍。唯讀診斷 SHA-256 1D72667595C02BC12E01DC6320DFDED928DFDF6C9BB99337E7DE96377573CD93。原命令未保存當時完整寫後 wire 投影，無法從較窄的結構匯出確認精確首個差異值。C-032 另重驗 4 筆皆空、零重複、LookupKeyActive，回執 SHA-256 E0DF0DF4BCD54BCC8F70CC23253F2DD6205F0DB045E9DD167813DDD8D70C82EC。

2026-12-05 10:27 Asia/Taipei (UTC+08:00)｜候選 cba327308 以整合基底 4a4ed6192 Release 建置 0 錯誤、68 警告。已保全並移出五個巢狀候選，使用 EInvoice_Audit_Test 串行重跑，全方案 32 組、12462 項，零錯誤與略過，SHA-256 EDB9E482EC202BF075BD765200C13B739B5F8A33512BCF7E2D4882C8A44A3A22。文件 2,646 檔、編碼 25 檔、進度頁 28 項均通過。外部雙模型審查因供應商額度不足未完成。

2026-12-05 10:48 Asia/Taipei (UTC+08:00)｜G2-0 六先行鍵欄計畫只新增 16 項。首次 apply 回 1，SQL ERRORLOG 前後 2905／25、823／824／605 均 0，磁碟剩餘 96.68%。獨立已發布 verify=0；前後匯出確認只新增六欄及十個方案元件，逐項差分 SHA-256 7F34A30BCAB7F1D1F01205FEEB2EAE8159A9D672AFDEC52416263E928478CACF，發布前異常回執 SHA-256 A2C8450AE14CB079DC44757FC8CD77FB024042D1F55EDF97D66F29726C49651F。原計畫未重試。下一步只讀盤點六表空欄、衝突及強式寫入限制。

2026-12-05 11:00 Asia/Taipei (UTC+08:00)｜F12 g101 精確清理回 0，運作清冊已刪除，原清冊與斷言保留。已按順序釋放三鎖並通知線 A。回執 SHA-256 75BB8D048431A8E6FF2FD52CE6F2CF8E78023AE4C7F8DFEFFD61714C607C04AB。 外部雙模型審查因供應商額度不足未完成。

2026-12-05 11:11 Asia/Taipei (UTC+08:00)｜依使用者回報，12 月 5 日台北 10:30、10:43 完成的 master、msdb、MSCRM_CONFIG、goodshepherd20_MSCRM、GoodShepherd2Platform DBCC CHECKDB 均零錯誤，VM 的 chkdsk C: /scan 無問題且壞磁區 0 KB。線 C 持 test-env-d365.lock，以 WinRM 核對 D365APP01，11:04 讀取自 08:28:08 開機後的 SQL ERRORLOG 共 544 筆時間列，2905、嚴重性 25、823、824、605 均為 0，日誌磁碟剩餘 96.68%，SHA-256 FEDB924FE4F0FCA1C884D10F58CD1C0F26BAD3D78EB1303664123A8D38EB1B2E。goodshepherd20 phase 9-second SDK 前後 verify 均回 0，C-032 五筆均空值、零重複，單欄鍵 Active。當次計畫與 faf44016f 核准定義雜湊相同，待新增與待啟用鍵皆為 0，故本輪以唯讀複驗收尾。前後已發布匯出 SHA-256 均為 AF6690D0A74FC0EB32FEB76E4F21F02BD00479BACA3168AF00FA60D4162C3EC1，當次計畫 SHA-256 AD392BD06856FAEC3B2944C5874C665008B79FF4AED452C0A297B07C81DA375F。範圍為 goodshepherd20，另外兩組織延期。 證據位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/second-batch-recheck-20261205-110434。

2026-12-05 11:13 Asia/Taipei (UTC+08:00)｜核定工具在 goodshepherd20 六表補 156 筆空鍵欄，分布 41、8、0、102、0、5。套用回 0，補值後逐表零空值、零衝突。前盤點 SHA-256 496953722C74A8A75DD16D4AAC36FFDFCBAD438BE5D36C30E03C61D7DFEAE23D，補值回執 7F457BC4327A6D0613DF9EEE1A7006BB0BC42775D96E0B45AB9B1B5992CA37DD，補後盤點 7F24F367881F0F9D579300F92D73F403B413518DAB204EA9EEEC974618013C09。完整 phase 10 唯讀計畫回 0，含 131 項只新增操作及六份檢視，計畫 SHA-256 048C7E2E859339FBFE263799A9D95866C9127EBBBAB4BCB04F91160C7B9C4627。發布前完整 wire 比對曾在先行欄的序號檢查拒絕，待與 SDK 當時的新增欄位形狀交叉核對。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/legacy-backfill-20261205-105904。

2026-12-05 11:26 Asia/Taipei (UTC+08:00)｜持 G2-0 協作鎖唯讀比對六個先行字串鍵欄，已發布與未發布純值一致，實機 1／1 通過。依補值順序，實測 ColumnNumber 為 159、87、56、101、49、70，各自等於寫前同表最大值加一。SDK 欄位純值 SHA-256 3A9191150EF6AD9B6B4A83697ABF5AC9FE31D66B791DB575287993523EE0BD75，回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/key-column-wire-20261205-111839。按實測序號重現首次拒絕後，只對六個精確既有表／欄組合使用寫前序號推導，維持 FS 序號門檻、完整純值比較及原有拒絕條件。定向 87 項通過。完整 phase 10 尚待其餘元件的發布前比較及套用。

外部雙模型審查因供應商額度不足未完成。

2026-12-05 11:30 Asia/Taipei (UTC+08:00)｜本機 Release 建置成功。部署專案離線首輪 3,589 通過、1 項 Windows 匯出檔案鎖測試失敗（SHA-256 315EF9AEFA62C3A8B242001E4D4055EE45432FE56D318B6E69893C03D566280D），原案例單獨重跑 1／1 通過（7609E9222DB112BCFB1E42D85571BA090F46E78E2690591C1C7C4ABF96A2E135），整套複驗 3,590／3,590 通過（A18B513CF0D902B3368F6F3B7F0C237A4312E2579C035E38ADC035CF15BB3C61）。檔案說明 2,646 檔、九個本機已變更 C# 檔的 UTF-8 無 BOM 與 CRLF、Git 差分空白全部通過。外部雙模型審查因供應商額度不足未完成。

2026-12-05 11:49 Asia/Taipei (UTC+08:00)｜G2-0 以部署工具實機測試持鎖取得 19 個 G1 SDK 元件，已／未發布純值一致，實機診斷 1／1 通過。樣本包括日期、整數、局部選項與名稱欄、鍵、雙端 Contact 查閱與兩個衍生欄；Contact 名稱及讀音欄長度分別為 160、450。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/reference-defaults-20261205-114223，純值 SHA-256 6DE5B92D7FC86F8B87BD6205F37401CCE7C313E299B039ED730D15CB28204FF4。phase 10 既有表的寫前完整候選現核對欄型、選項、雙端關聯、鍵及衍生欄，依寫前原序號與建立次序檢查欄序。離線部署套件 3,596／3,596 通過，SHA-256 650A0263F17DAB5269FB4308514C638184F0418AFCD078CE94E22646DA707177。接續持鎖重驗環境與當次只新增計畫。外部雙模型審查因供應商額度不足未完成。

2026-12-05 15:59 Asia/Taipei (UTC+08:00)｜整合候選 3be479f5409c4afc711bf75f4209018af37bf886，以 a5c71673a9302cd0426cf4f30deaad6f87f67eb0 為整合基底。Release 0 錯誤、68 警告；全方案串行 32 組、12,853 項通過、0 失敗、0 略過。檔案說明 2,719 檔、編碼 27 檔及方案清單通過。測試回執 SHA-256 7E9B42B7B3C0DF6D489A48A016369D199B20D069607698E8BB05EA55EAA7980F，證據 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/integration-cx-20261205-153349。線 C 清冊、進度及報告僅文字更新，另執行進度頁 28 項及兩頁瀏覽器渲染。外部雙模型審查因供應商額度不足未完成。外部安全審查與最終驗收待補。

2026-12-05 16:07 Asia/Taipei (UTC+08:00)｜以已合併的 b4236d316 接回牧養清理及資源比較候選，保留線 A／B／C 合成教會代碼、g201 小組長及 CX-008 的單一管理角色授權。F12 定向 296／296，部署套件離線 3,606／3,606，基線比較器 6／6。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/offline-20261205-160315；部署套件 SHA-256 C2F674DD830D6CEFF409AC71E5AA34C55606280820729F8B969868DE31B55F99，資源比較器 SHA-256 FFD6DCBF9A1BC8D16C4976179003CDFA93794BD43043EDCBDB36E2300474DCF5。 本地審查核對租戶、正式主鍵、清冊與完整遠端集合，缺清冊、跨教會下層或成員、存在實際業務依賴時在 LINE 清理前拒絕。條件資料操作走同交易。清冊串流、JSON 文件及同步 SDK 由單次命令有界處理，閱讀完成即釋放。測試使用合成來源，實際 D365 RowVersion、交易清理及資源基線待補。外部雙模型審查因供應商額度不足未完成。

2026-12-05 17:45 Asia/Taipei (UTC+08:00)｜核對精確 M2 候選 c964c7056430d58bd291944840142d3969274ed2，基底 b4236d316209474392538b82d999e3a855dd4fa7。Release 0 錯誤、68 警告，32 組 12,859 項通過，0 失敗、0 略過。檔案說明 2,722 檔、編碼 8 檔、方案清單通過。測試 SHA-256 50277D2FF36466B29E04AFF7C9992DDCDAFA3F5CFE044DF2FA54706286A75EA9，完整回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-20261205-161921。外部雙模型審查因供應商額度不足未完成。

2026-12-05 17:54 Asia/Taipei (UTC+08:00)｜CR-A-007 新唯讀路由經錯組織、取消、重複正式主鍵、同教會重複及跨教會共用識別驗證。定向 20／20、部署套件 3,610／3,610。測試 SHA-256 2FF202C89CC7D3CF5BEC7FB03AFFA517C979176218949566AFF78B8BB4BAA426。SDK 在讀取完成、取消、錯誤及回報前確定歸還，命令只發布聚合。完整來源 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cr-a-007-inventory。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:12 Asia/Taipei (UTC+08:00)｜CX-007 保留原設定部署候選，核對固定整合分支／遠端 HEAD、乾淨工作樹，避免替換原集區身分、既有 APPDATA 及私有 profile。固定上限比較發布設定；跨版保留的指標需要已完成的受限收據。新候選只有正常存活且就緒才發布，故障走前版回復。部署離線 42／42，F7 邊界 2／2。D365APP01 唯讀核對現行集區、AutoStart、原指標與公開設定指紋；本機 Release 發佈的預設設定指紋一致 445826CD906F5AB93B9C110F981065CED1CBC3B363628F706BE01881F18184ED。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-preserve-deployment，套件測試 SHA-256 6C70B10FE431E76FAD15C0E98FACFE9D62163591A870289879D0C44B3371848D。未切換站台。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:30 Asia/Taipei (UTC+08:00)｜CX-007 精確候選 1fce88e565256a28aae80bb6e501b4b4cf7be3ca 的 Release 建置零錯誤、68 警告，32 組 12863 項全數通過。文件與編碼通過。全方案回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-preserve-deployment/integration-20261205-181304，SHA-256 D1C4B88DB9CF5B8F32A3B0623FC30ADEA927E575D2472E8F2070F79F990974EF。2026-12-05 18:30 Asia/Taipei (UTC+08:00)｜M2 基線按測試站部署 SHA 與正式 LINE Channel ID 核對前後來源，即使資源計數相同，換頻道、換部署或缺來源欄仍拒絕。定向 7／7，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-exact-source，SHA-256 44CCCAB1B427460E9C0888269E2629CD1871DDCD1674A66C8B06E53599EE715C。實機取樣、備份、甲教會接點及載入仍待 03 §6 前置。 外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:56 Asia/Taipei (UTC+08:00)｜整合候選 4cc875f71dfe2d84141809a6684ee54d6934e456 的 Release 建置零錯誤、68 警告。首輪平行測試有四個排程案例在本機 LocalDB pre-login 握手逾時，回執 SHA-256 39CE7483F0E411126668E0CF43CC2ADE5F7C96EFFC12289A7FA4B6272C848D36。排程套件單獨複驗 61／61，SHA-256 BCB77BBCA4691B6E69FAF5475AE645D9BE14C99491B29D6C293409B360604C86。相同候選以原離線篩選串行重跑，32 組 12863 項全數通過，零失敗及略過，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-cx007-serial-20261205-184245，測試 SHA-256 A3CB32A4A036F6292AAA1DF1A2FB53010B6F3891F85B2E55B4F16482C0AF14CD。部署定向 42／42、F7 檔案生命週期 6／6，原設定模式乾跑回驗 D365APP01 及 9443，遠端狀態為 Pending。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-preserve-deployment/dry-run-20261205-185254。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:56 Asia/Taipei (UTC+08:00)｜M2 取樣複核。合成程序在 listener 加入前已保留 1，listener 累計 0，排空後 listener 累計 -1、程序即時快照為 0。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/observability/meter-listener-20261205-184957/result.log，SHA-256 063F1FDC663577CF5DFFA68ED8F4705A2DF498ED47E050D3CF79985AB9C0D26D。現行 F11 收據的 HostStopped 只證明停機排空。GS2-C-M2-F11-SAMPLE-001 記錄運作中絕對值取樣缺項，實機仍待 03 §6 前置。

2026-12-05 19:06 Asia/Taipei (UTC+08:00)｜M2 基線加入 IIS worker 的 PID 與具時區啟動時刻。確認同一版本發生回收或 PID 重用時，相等計數不會被當成原 Host 的排空證據。定向 10／10，測試 SHA-256 AD33D6A885314FCF7D128BB4EA39DC414531E1940663E1C8EB6B949BF9C17846。D365APP01 19:05 的 GoodShepherd2Test 集區先讀到 Started、0 worker。測試站嚴格 TLS 的 loopback /health/live GET 回 200 後，兩次均讀回相同 PID、啟動時刻與發佈路徑。合成測試與實機身分回執均在 C:/ProgramData/SpeechMessage/evidence/gs2/M2/worker-baseline-20261205-190230，實機身分 SHA-256 23BA1F9337304A057F1DDD9DCC8F5308606C1B8B059F5AFF9FC42173B70B243A。這次取得佇列與租約的取樣來源身分，絕對計數仍待 F11 接點。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:35 Asia/Taipei (UTC+08:00)｜在整合基底 dcc34b26881fe306e0e71c0dc405e71390e68e99 重驗 M2 worker 比對候選 c98c9631e53a3604e0a299d789053e868bad0463。Release 建置 0 錯誤、68 警告。串行全方案 32 組 13,148 項通過、零失敗及略過，SHA-256 1C5FCE26F7A673067119FB28C75FB22A6D10141898BCB62AEC6972901B5650A3。M2 定向 10／10、文件、編碼、方案清單及進度頁 28／28 通過，兩個進度頁均無紅色警告。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-worker-g13-20261205-192128。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:35 Asia/Taipei (UTC+08:00)｜M2 備份前置。以部署工具在隔離目錄從 goodshepherd20 匯出 SpeechMessagePlatformUi，ZIP SHA-256 E1024DB70F043436A8DBDDA7393342D63AB8E1C82DBF1C69F8C59BDABA455F72。8 張主表單和 15 張檢視的正式主鍵集合與既有 G1／G2 回執逐筆相同，覆蓋 Channel 檢視、G1 和 G2 共 23 件，對照 SHA-256 ABEC05877A9242267A69C51A3DA894B9B2A9A355C804D1375F98BD4868C75907。另一白名單 GoodShepherd2Ui 匯出回 1、Dataverse 0x80040217，既有 G1／G2 方案範圍已由正式主鍵確認。已清理隔離暫存並保留原始 ZIP。測試站現行 d26d21cfd 的套件可讀，檔案 SHA-256 89CB71CEC76359E8C990F144998E95F565AD9EA678AB67958D0384687A02EFBC，唯讀回執 SHA-256 D8CA5716BFCBABF058E7A7369C165601A1BFDFFD3513AF860403E30AE4641DAE。完整前置證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/worker-baseline-20261205-190230。03 §6 放行後仍須當次匯出及備份 GoodShepherd2Platform，重驗切換前的版本包。

2026-12-05 19:42 Asia/Taipei (UTC+08:00)｜M2 載入腳本改用工作站可達的固定公開測試閘道。工作站原 9443 預覽路徑逾時，公開 HTTPS 的 preview 與 confirm 兩路 GET 均回 405、Allow POST。路由回執 SHA-256 512D3AA29FC368EB775DDD0EB6DB8BDB759E1EB42677C176B220FC474A16A044。合成 3／3，驗預覽與確認使用相同公開閘道、停用轉址、雜湊不符零確認、CSV 緩衝歸零，SHA-256 2770DEDF43542AECFE503C253FCAFB1C7FD41FF8F57A7DC7A6FBA5417EDE38EE。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/import-gateway-20261205-194016。正式 LIFF 驗證及載入依 03 §6；本輪未送正式憑證或寫入。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:27 Asia/Taipei (UTC+08:00)｜C-016／C-017 首批只讀計畫只接 goodshepherd20 的 new_channelslot。SDK 持鎖讀回三個屬性皆空且三個固定名稱資源均缺，計畫只列三筆新增 PNG／SVG 及 IconVectorName、IconSmallName、IconMediumName。實機唯讀 plan SHA-256 BED8D35D9CFCEF0CDA1F14CDFCB44B96DCE4646878B52CDA02DE427AF7333E74。定向 10／10，含錯複本、同名異圖、未發布差異、錯旗標及再執行零差異，測試 SHA-256 55B78998A4BFE00FD2786802C96184CDC6346C6D08540D6748A6D6EA62E7444A。套用入口另行檢查完整已／未發布 metadata、UI 及已建立資源序列；本候選無寫入能力。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:38 Asia/Taipei (UTC+08:00)｜C-016 首批套用入口離線 15／15，部署離線 3,625 項通過。實作持組織鎖重驗原計畫雜湊、寫前保存完整基準、僅新增三個 Web 資源與三個屬性，使用兩次定向發布，且讀回資源正式主鍵、雜湊及完整結構允許的三項差異。合成測試確認舊計畫、意外 metadata、建立回覆遺失時停止及保留已取得的證據。存於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/channel-slot-icon-plan-20261205。外部雙模型審查因供應商額度不足未完成。安全審查及最終驗收保留待補。

2026-12-05 20:51 Asia/Taipei (UTC+08:00)｜C-016 首次實機 apply=1，寫後 SDK verify=0、獨立圖示 verify=0。精確對照完整 metadata 只差三個圖示屬性與伺服器本輪自動 ModifiedOn，其餘 5,787 節點相同。18 項定向測試涵蓋同時可見、標準未發布、其他欄位漂移及越窗時間的拒絕。本輪套用只執行一次，未重送。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:28 Asia/Taipei (UTC+08:00)｜M2 基線納入角色、角色權限與角色指派三類計數；甲、乙首寫檢查及五份清理回執均拒絕非零教會基線。Python 離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-role-20261205-212852/python-tests.log，SHA-256 C3FC89FADD964AC544A004BB9F138DB4B45D46F899BCF409E8F980E248BD4297。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:42 Asia/Taipei (UTC+08:00)｜M2 基線候選 Release 建置零錯誤與警告，串行 32 組 13166 項通過，零失敗及略過。進度頁自動測試 28 項通過。原始測試回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/baseline-role-20261205-212852/release-tests.log，SHA-256 EBF3F7604864185E1423C62C5A021B9E1B012B2670A93BC158881F4626115B69。D365 實機備料待 03 §6 前置。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:49 Asia/Taipei (UTC+08:00)｜載入工具先用同一檔案控制代碼有界讀取，再核對核定的範本 SHA-256。替換一個姓名但維持 20 列的檔案在舊版會送進合成閘道；修正後與超過 2 MiB 的檔案皆在零 HTTP 呼叫下拒絕。合成 5／5，涵蓋原路由、確認前憑證、緩衝清除及超限時控制代碼釋放；測試回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-integrity-20261205-214721/green.log，SHA-256 B728C73D03561F1E9FDDF51CB41D0A4649DB0ACB24AAC04D2E59C276862034E9。外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:07 Asia/Taipei (UTC+08:00)｜載入工具候選 Release 0 錯誤、68 警告，32 組 13166 項通過，零失敗、零略過。文件與編碼、進度頁 28 項通過。原始回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/template-integrity-20261205-214721/release-tests.log，SHA-256 27F5ED0C737CE7635632CC173E52A34C12D2DB6B8822CD455AF1E6CE7189ED16。這次驗證涵蓋載入工具與腳本，外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:11 Asia/Taipei (UTC+08:00)｜使用者指定 Claude 單模型審查 CX-015／016／019／020 提案，1 次完成。CX-015／020 與 CX-016 須修正，CX-019 提案可採用、實作待複審。回執 SHA-256 BA07C7A006B44E4FEFC7B1A8FAFA1B599AC382D33748FC6A933700DF1F27970B。外部雙模型審查因供應商額度不足未完成。共用實作保持未合併、未部署。

2026-12-05 22:21 Asia/Taipei (UTC+08:00)｜CX-019 實作經使用者指定的 Claude 單模型審查，未發現 Critical／High。固定 webhook.queue.depth.current 與 dataverse.leases.active.current 只在核定 GoodShepherd2Test 觀測開關啟用，由同一 Host owner 取樣；延遲掛入、雙 owner、排空及關閉後舊回呼已離線驗證。Hosting 14／14、Web 6／6。審查回執 SHA-256 7B8FFD6D74F000DBCB221561EB71646DB56A6353DC1A74A7E1916E6A531E6BA2。外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:25 Asia/Taipei (UTC+08:00)｜CX-016 修訂提案的複審 runner 回 2，仍保全 stdout 所列三項 High，SHA-256 FCA2A49DA0949549D96F1332F97DE28219F4A29CA33B07C99340E46B58C875E1。先問線 A 取得退款與失效的權威來源；共用實作、合併與部署仍待通過。外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:32 Asia/Taipei (UTC+08:00)｜CX-019 候選及同線 M2 文件在整合基底 88e109a23 上 Release 建置零錯誤、67 警告，串行 32 組 13199 項通過、零失敗及略過。SHA-256 B6C332FE005D07009E18293B5ED032E9F95063EFF7645D65B0B7C7DEE1D1E9D9，證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx017-additions-20261205-220541/f11-release-tests.log。另使用工作站隔離安裝的 dotnet-counters 10.0.750501 複驗，CSV 仍只有表頭；同一 IIS worker 的權威讀回留待有效的受限取樣方式。

2026-12-05 22:51 Asia/Taipei (UTC+08:00)｜CX-022 A 限 goodshepherd20 設計與離線合成。合成 12／12，另外六輪 72／72；兩個本機程序驗同案／同碼競爭，資料庫時鐘驗到期與倒退，另一程序重播已提交確認的回執。Claude 指定單模型第三輪設計複審可採用，Critical／High 均 0。兩輪前的缺口以受限父 Action、保留世代、時鐘高水位及原清理操作重入修訂。Dataverse 9.1 的執行身分、父子事務、時基、鍵與回收均仍待後續放行。實作審查另追蹤 Retired 事故凍結、最小留存識別及 Cleaning 稽核期限。測試 SHA-256 EB58EA21D707AF1F36A6BA1E2404C1E7BBEA937CB5BF96CD7181CB5F03BE7623，Claude 回執 SHA-256 45CC5C88984EA4570A8128872EAFA930A0D002184034182A66EACBF778548CD1。外部雙模型審查因供應商額度不足未完成。

複審提交後僅去除設計與測試末尾空白行。整理後再驗 12／12，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx022-f12-20261205-224007/committed-format-tests.log。

2026-12-05 23:01 Asia/Taipei (UTC+08:00)｜CX-019 本機取樣已驗。原合成程式的單檔預設 runtimeconfig 將 EventSource 關閉，故先前空檔由夾具設定造成，原設定 SHA-256 45633389B471E1CB7461D48211A7B3EAA41DE20D82076B2A626EBFDE9E688A15。以一般 JIT 組建同一夾具，確認 EventSource 未關閉，對同一 PID 及啟動時刻先後取得 14 筆在途與 14 筆排空樣本。兩項計量分別從 1 回到 0；回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-counter-validation-20261205-225435/jit-receipt.json，SHA-256 C64A0BB20F8B63BC22BAFFD33A0F58FC859D52EF1386E7B13119615423A651D1。合成證據只覆蓋取樣工具與固定篩選，IIS 維運身分、實機計數與當輪證據仍待 03 §6。

2026-12-05 23:07 Asia/Taipei (UTC+08:00)｜M2 收據原始 CSV 核對器離線 14／14，實際合成程序的兩份取樣均逐列解析，SHA-256 FEC908FFF4CA3CE296508A57E88260617275A911D96414CA27CC202E34400697。資料檔有界唯讀，未變更 D365 或 Host。外部雙模型審查因供應商額度不足未完成。

2026-12-05 23:35 Asia/Taipei (UTC+08:00)｜CX-017 修訂離線候選從已發布匯出 DBE85FA7BB01A9197FF4B02869F1163C8A46FD0A01190529036132BDA3C298A5 重算，四個欄位與一鍵各自的新增及方案納入共 10 項，無 UI、既有欄修正或待啟用舊鍵。Contact 綁定欄的 SDK 候選為稽核 true，已存在但為 false／null 的同名欄拒絕。定向含既有發佈案例 102／102，整套部署離線 3,635／3,635。歷史 phase 9-trial-stage 定義雜湊仍為 40CCE9A27CFF31D2400F66684EEB1F4CDEFC0981F2FF3D71D3E5CA27060FBC15。計畫檔案 SHA-256 AC81DB11B4E0477EEA0EA3C4708840C6AE08B4FB9032CE30A9D2FAA014615870，回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx017-audited-offline-20261205-233218。離線識別無 CLI 寫入口，引擎套用與稽核補正於 SDK 前拒絕。D365 無連線及寫入，正式發佈、稽核及鍵 Active 待補。外部雙模型審查因供應商額度不足未完成。

首輪兩個稽核故障案例證明原規劃器接受 false／null。修訂曾因欄位工廠改名破壞既有純值回放六項，保留原方法名後定向和完整回歸均通過。完整部署回執 SHA-256 0CFFF96730ACA892AFDC54ED394C15834E5EE6D4D74CCB11B415FE7F5795C47A。6 個 C# 原始檔 UTF-8 無 BOM、CRLF，檔案說明 2,767 份通過。外部安全審查與正式驗收待補。

2026-12-05 23:43 Asia/Taipei (UTC+08:00)｜F11 基線比對接上維運取樣來源回執，核對測試主機與站台、同回合、部署 SHA、前後 PID／啟動時刻、取樣區間及原 CSV SHA-256。對同值的換程序及過期取樣均拒絕。16 項本機通過，SHA-256 EB2E3DEAB1EF141F5630E9ED296B3FE087065BE879182768DC9D7D352F05BBCF。封存的本機 .NET CSV 用合成來源回放，首寫回 0，兩項計數 1→0 回 1，錯 PID 或開始早於程序啟動回 2，回執 SHA-256 46840A813F65D2EB0F5B0CD8783BF84C9C70AEC9BECA2CA66A0AFD9F3A9EF80D。證據 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-source-validation-20261205-234206。本輪只驗比對器，IIS 來源及當輪正式基線待 03 §6。外部雙模型審查因供應商額度不足未完成。

2026-12-05 23:49 Asia/Taipei (UTC+08:00)｜CX-017 以線 A 提案 `6c85ae0cd`、線 B 文字入口 `c28b27d49` 與已發布匯出驗證既有鍵、角色及稽核欄位。複核結果交回共用變更單，仍待首次無 Contact 的索引解析、同 Channel 配發兩教會、跨寫入端的交易序列及真權限證據。回執 SHA-256 AEB379E5EE74D574FB75287914FAFF0B46D56670081412FC9A3E9B1657589BCF，零 D365 I/O。M2 代碼盤點僅有 g201 作用清冊，歷史完整及同輪甲乙權威讀回待補。外部雙模型審查因供應商額度不足未完成。

2026-12-06 00:10 Asia/Taipei (UTC+08:00)｜線 C 候選 77abdb266 的全方案 Release 建置零錯誤、68 警告，串行離線 32 組、13,206 項通過、零失敗與略過。Hosting 架構檢查於同一次程序完成。測試 SHA-256 408E6EC9962BD2E55E2C805676FFB0156CA1E8D5C68D9A06CE65AC404E8E02C4，建置 SHA-256 B1AAB47C8941700DDAD752A89A7809BCCDA5ADFB2AAF7368904A90076C57B92E，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-guard-20261205-235208。cea81f473 的後續差異限 M2 腳本、90 與線 C 進度資料，文件檢查 2,767 份、進度頁 28／28、兩頁 Chrome DOM 及基線比對器 16／16 通過。整合工作樹仍有他線未推送提交與修改，等擁有者依 02 §5.2 保全並清理。M2 首寫及正式備料待 03 §6。外部雙模型審查因供應商額度不足未完成。

2026-12-06 00:49 Asia/Taipei (UTC+08:00)｜M2 F11 時序：原 CLI 在資源值相等、清冊逐筆已清理時，接受早於清理讀回的後測 CSV，仍回 0。修訂後，含正式清理與來源回執的完整命令以已驗證清理讀回為時序下界。早於或等於讀回時刻均回 2，晚於讀回且其餘證據相符回 0。基線 16／16，原始測試 SHA-256 241EFF0613BE7EC2ACCF4B1F92EC95C4EC1F9EF732CD1D8CE8000881A3080CED。三檔 UTF-8 無 BOM／CRLF，檔案說明 2,767 份。外部雙模型審查因供應商額度不足未完成。當輪實機仍依 03 §6。

2026-12-06 00:53 Asia/Taipei (UTC+08:00)｜M2 的公告悄悄漏列能讓兩份舊格式計數相等，清理清冊也會拒絕 new_bulletin。修訂加入逐教會 bulletin 計數及公告正式主鍵，離線驗漏欄拒絕、殘留顯示，17／17。SHA-256 243CC34E3366F736325318AF0F1549C7611DF7DF7C96C86D2E530FA1E0E6061E。正式公告與稽核清理入口仍待來源功能交接。外部雙模型審查因供應商額度不足未完成。

2026-12-06 02:06 Asia/Taipei (UTC+08:00)｜三線候選 A 16bc2952f、B 7cdfbe108、C 5f52237bc 的組合樹 c00b4d58d3ae6d7016e8e28a21bc534efd07089b，Release 建置 0 錯誤、68 警告，02 §4 同次 32 組 13,411 項通過、零失敗與略過。M2 基線 17／17、進度 28／28、檔案說明 2,790 份、71 檔編碼及方案清單通過。兩頁 Chrome 無紅色警告，90 三筆與線 C 進度資料各六欄一致。兩個本機合成測試庫零殘留，隔離快照已移除。離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx013-combined-gate-20261206-014750/verification.json，SHA-256 BCF431EAB40687D4BC90BA373BF67CAA1E00778424E5CF81B9E5892B9E98EE36。共享整合工作樹待擁有者保全，02 §5.2 以當時 HEAD 重驗。外部雙模型審查因供應商額度不足未完成。M2 依 03 §6 等全線 G1 合併、稽核 2 及當輪前置證據。

2026-12-06 02:14 Asia/Taipei (UTC+08:00)｜CX-014 回線 B GS2-B-CX014-TRANSACTION-BOUNDARY-001。goodshepherd20 既有匯出及線 B 8027cd618 核對顯示原 Channel 候選為草稿版本 1 payload.ChannelId，待正式來源及不可改寫證據。原 F9 CAS、F8 授權／稽核與 F3 名額鎖尚缺同次提交證明。草稿 Release 80／80；回執 SHA-256 DC2D32AF43CC8A441632C0EED72425F8DD31A87474FE500370CF14E635AB7CDD。外部雙模型審查因供應商額度不足未完成。

2026-12-06 02:20 Asia/Taipei (UTC+08:00)｜M2 正式首寫及精確清理的 F11 證據檢查。舊命令在四個缺原始 CSV 或缺來源回執的場景仍回傳 0。修正後正式首寫要求首寫 CSV 及其來源，清理要求兩個時段完整回執。缺證據回傳 2，沒有成功收據。合成回歸 17／17；雙檔診斷、原始檔雜湊與既有精確主鍵檢查已複驗。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-required-source-20261206-021858/verification.json，SHA-256 E9D7B4D5E20C542E62B04EDF7E94E7DCE8B29C3D1867FFF03688BE30A85E9CF9。外部雙模型審查因供應商額度不足未完成。

2026-12-06 02:41 Asia/Taipei (UTC+08:00)｜含線 C 4305eb613 的指定三線候選 573b2494450e 已通過同次 Release 32 組 13,411 項，零失敗與略過，建置 0 錯誤、68 警告。M2 17／17、C-005／稽核與結構候選 10／10、進度 28／28、2,790 檔說明、71 檔編碼及 90 對照通過。原組態部署僅乾跑，遠端 Pending。隔離快照移除，本機測試庫零殘留。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f11-integrated-gate-20261206-022328/verification.json，SHA-256 9AE90A0C36B9303A4160CC63205057CF910B327BC7308D65FF2C84E455459050。 外部雙模型審查因供應商額度不足未完成。三包的提交已證實在遠端，更新版 G1-0b、D365 變更紀錄、90、線 C 進度與 M2 腳本仍待整合。當輪 M2 依 03 §6 以全線 G1 合併與稽核 2 為前置。

2026-12-06 03:14 Asia/Taipei (UTC+08:00)｜M2 資源基線先用合成回執重現：兩份回執均漏 D365 宮格版本，舊比較仍回相等。修正後逐教會必須提供 menuSets，初始計數非零或缺欄時拒絕首寫。清理核對 new_menuset 正式主鍵及歸屬，LINE 宮格及 alias 照常獨立核對。18 項本地回歸通過，無 D365 I/O。與線 B 核對來源功能的正式精確清理及讀回仍列 M2 前置。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/menu-set-baseline-20261206-0312/green.log，SHA-256 CAA53ED803D96B254638BC3D5E37A3E25E62BACCF69ABBFD8A394C0AE49BC1A9。

2026-12-06 03:25 Asia/Taipei (UTC+08:00)｜M2 宮格版本精確清理提案於 SQLite Restrict 模型驗 6／6，原 CX-022 12／12，基線比對 18／18。首寫前清冊及原 F4 清理先核對，定稿待 F12 實作核定與審查。模型未執行 D365 的刪除、同事務或有效權限。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f12-menu-cleanup-model-20261206-032434/verification.json，SHA-256 754DB67454897414E4E5DA0AAA84F15481CA9BBF77007B1F726561089B85F828。外部雙模型審查因供應商額度不足未完成。

2026-12-06 04:31 Asia/Taipei (UTC+08:00)｜已重跑 CX-022 離線模型 12／12，核對既有 Claude 單模型設計回執和原協助單。三線候選 6014c4d491147c5ad51754e8d2601e7440a95d04 的 Release 建置 0 錯誤、68 警告，32 組 13,965／13,965，零失敗與略過。M2 基線 18／18、清理模型 6／6，隔離快照與具名本機測試庫已清。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-b-full-offline-20261206-041050/verification.json，SHA-256 1E56BA99111061680BCEC0A277F2758195F185B25CAA341B3AFA90F1B1C2AAF5。正式整合須以當時核定 HEAD 重驗。外部雙模型審查因供應商額度不足未完成。F12 實作與部署另候放行。

2026-12-06 08:20 Asia/Taipei (UTC+08:00)｜0a414d922 的 Release 全方案首輪 32 組 13,980／13,981，唯一失敗是隔離匯出未提供 Git 索引的 Source_NoLineNotifyEndpoint。同樹先重現失敗，再提供候選索引重跑 1／1；無程式碼變更。前後證據維持兩輪。G1-7 候選 e72d2c7f4 的草稿資料層定向 96／96。最新候選合入線 B 公告本機驗簽測試。外部雙模型審查因供應商額度不足未完成。正式整合仍須依核定 HEAD 重驗，M2 實機待 03 §6。

## CX-026／CX-030 共用審查待辦

2026-12-06 08:35 Asia/Taipei (UTC+08:00)｜CX-026 本地審查。已重算歷史候選雜湊 AC81DB11B4E0477EEA0EA3C4708840C6AE08B4FB9032CE30A9D2FAA014615870，逐項與四欄、一鍵及各自納入比對。期望只新增 goodshepherd20，固定組織及 Contact、邀請、Channel 的正式實體 ID。現況 G1BindingInvitePhase 仍為純離線，SchemaDeploymentEngine 的套用及稽核補正均在查詢前拒絕。

- 受控入口須獨立於既有 phase 和離線識別。先驗組織、部署身分與鎖，再核對已發布基線、四欄純值、三個舊鍵 Active、正式 Lookup 兩端及既有 PublishXml 範圍。替換或混入任一 plan operation 都須在首寫前拒絕。既有相符元件可讀回並從新增計畫扣除，原有同名差異不得修正。
- 新鍵建立後需獨立讀回 Active，若套用回 SQL 錯誤、遇 823／824／605 或出現過量差分，停止並保留同輪計畫與前後匯出。只使用核定部署工具，不得用離線計畫繞過擋寫。此入口的實作審查與全套正反例仍待完成，無發布回執。

2026-12-06 08:35 Asia/Taipei (UTC+08:00)｜CX-030 採用原 F12 專用設計，各列以本輪原清冊與有效 SDK 列版本重驗。共用審查需核對產品、組織、當輪正式帳戶及 F4 排空證據、清冊外列或額外參照的拒絕、全批回滾、遺失回覆的原操作查回，以及既有產品歷史與 Restrict。取得審查與 M2 放行前，SQLite 的六案僅屬合成驗證。外部雙模型審查因供應商額度不足未完成。

2026-12-06 09:19 Asia/Taipei (UTC+08:00)｜線 C 完整候選 933d662fa 的 Release 建置 0 錯誤、68 警告，32 組 13,206／13,206，零失敗與略過，具名 LocalDB 零殘留。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx032-lane-c-guard-20261206-0900/verification.json，SHA-256 8087AA8EE312AA827AEF120CC741A469920931D2B4882FABA48BF5C31CC16196。共享整合基底已納入線 A 8498e62de，本次文件差異依 02 §4 沿用程式同版的 92e27d52f 守門，該版 32 組 13,361 項全數通過。CX-026、F11 與 M2 實機驗收另以對應版本取證。外部雙模型審查因供應商額度不足未完成。

2026-12-06 10:15 Asia/Taipei (UTC+08:00)｜包含線 B G1-4 的 F11 候選 430d175c441a52dcc4c1e7e893cee7594285c41e 通過 Release 32 組 13425 項，零失敗與略過，具名 LocalDB 零殘留。F11 三個程式檔與 245a9b3d3 的指定單模型審查版本位元組一致。當輪回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx032-lane-c-g14-20261206-0945/verification.json，SHA-256 1B5B07293FA84F5E55209B0DF0DA040C482AD19A52E5A244C174EF38C49E26E3。外部雙模型審查因供應商額度不足未完成。實際 F11 取樣、維運備份及 03 §6 彩排備料待放行。

2026-12-06 10:56 Asia/Taipei (UTC+08:00)｜M2 載入器以核定範本 SHA-256 在 HTTP 前拒絕同筆數替換，載入與生命週期 5／5。線 B G1-6 的牧養入口與 28 個原始 TRX 案例同版，彩排腳本補 If-Match。完整候選 b4ec53336b6a6e0988a52ba83f012d04364591e9 共 32 組 13683 項通過，零失敗與略過，具名測試庫零殘留。全方案 C:\ProgramData\SpeechMessage\evidence\gs2\M2\template-scope-20261206-1020\formal-gate/verification.json，SHA-256 81953DD6A02D7855282215DF6796EF319D8DBCBAB50DA1DE1636A031D2D4F031。外部雙模型審查因供應商額度不足未完成。M2 實機待 03 §6。

2026-12-06 11:12 Asia/Taipei (UTC+08:00)｜GS2-B-G17-EXPORT-CLEANUP-001 的本機合成故障重現：目的檔受阻時，暫存檔的刪除錯誤覆蓋第一次搬移原例外。修正讓兩個檔案操作各有一秒有界重試；暫存永久占用時保留搬移例外並補充安全 HRESULT，未改舊快照或掃描別輪檔案。合成先紅 2／2，最後匯出套件 5／5。線 B 原環境占用者仍未知。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/export-cleanup-20261206/verification.json，SHA-256 8BBE9F79614C4150278795C9A6BEDFFC32FE014E4D1E98FC55B5B5D9D6330DF9。外部雙模型審查因供應商額度不足未完成；本輪未部署或寫 D365。

2026-12-06 13:51 Asia/Taipei (UTC+08:00)｜05 已原樣登錄。三包第一輪結案已合併 ad379824b，第二輪清冊已建。CX-034 平台外掛及 Xrm CAS／旗標 170／170，兩新表／影子鍵離線規劃 3／3；父 Action 登錄、時鐘、配發清冊及實機續辦。CX-033 部署測試 44／44，整合候選的乾淨樹全方案尚在執行；原站只讀 Readiness 200。外部雙模型審查因供應商額度不足未完成，列第二輪。

2026-12-06 15:23 Asia/Taipei (UTC+08:00)｜CX-026 四欄一鍵用獨立已發布／工作中 SDK、兩個 phase Verify 與前後只新增取證；首次欄序號拒絕可從原 wire 重播，修正只限核定新增與精確衍生欄。合併候選全方案已通過 13,702，CX-024／CR-B-005 回執工具離線 28／28，同交易及實機清理另待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-06 17:22 Asia/Taipei (UTC+08:00)｜CX-034 獨立候選 6f3b29f0b 基底 294fe5611。Release 建置 0 錯誤、68 警告。含本機測試庫的全方案 32 組 14,248／14,248，無失敗或略過。文件檢查 2,933 檔、編碼 31 檔及方案清單全通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/gate-6f3b29f0b/verification.json，SHA-256 52C73E7B5AF3B392007202E9379EEBF99609FD480821668AC94137E151AF157C。唯讀候選仍拒套用，父訊息有效註冊、正式角色、獨立時鐘、同交易及當輪回收仍待實機。外部雙模型審查因供應商額度不足未完成。

2026-12-06 17:52 Asia/Taipei (UTC+08:00)｜程式 ff57d96f4d561eaa1f09763266894ca00f65193e 的 Release 全方案共 32 組 14,331／14,331，零失敗、零略過。建置 0 錯誤、67 警告，檔案說明 2,947、編碼 36 檔及方案清單通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G3-G4/gate-ff57d96f4/verification.json，SHA-256 5D2E14B0EB722BD2B876927E3CD8979CED6408C1AF8B352FCB372173A13E46B6。 G3 與 G4 的套用入口持續拒絕，M2 只增加合成驗收。外部雙模型審查因供應商額度不足未完成。

2026-12-06 18:34 Asia/Taipei (UTC+08:00)｜M2 第 8、10、11 步合成及 G3 最小取樣同版 f47e26e048f05b2a7b3f1bd42776a671c5bc692b 通過 32 組 Release 14,346／14,346，零失敗、零略過，文件 2,949 檔及編碼 8 檔通過。回執 SHA-256 50457CA8CF34127732961004EFFA6CDAC77619DCF2CF17A683B820A16E4433F0。測試站部署整合 c9aea4c88，Readiness 200，保存同指紋與私有 profile，部署回執 SHA-256 122167D0BAE195A5B5B9459BA9F5E08C5207AD5AC7C105BE439EB92945706BCA。G1-7 與同輪正式 F12 尚待，完整 M2 模擬維持待執行。 外部雙模型審查因供應商額度不足未完成。

2026-12-06 20:14 Asia/Taipei (UTC+08:00)｜依核定 05 §2、§7 第一輪結案，狀態為「自動測試通過（實機待補）」。Release 同程式版 61300a20e 完整 32 組 14818／14818，零失敗與略過。週報先交正式原列的唯讀定位，合成驗驗收列的輸入、輸出及生命週期；正式歷史 List、持久寫入與快照、區長實際投遞仍待 R2-C-024。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-2/r1-locked-61300a20e/test-summary.json，SHA-256 B70E19C79A69060FEC9E392F47018B49FAC34D5026DD618B47FE2904D708BFB7。外部雙模型審查因供應商額度不足未完成。

2026-12-06 19:58 Asia/Taipei (UTC+08:00)｜限 goodshepherd20，程式 99e73ca53。持鎖按當次 phase 11 計畫重算兩個只新增取樣動作。19:46–19:52 的原工具回 1，已收到 CreateEntity 正式回應，於新增日期欄前停止。獨立 SDK phase 10 verify=0，已發布匯出確認 new_blockeddate cc628228-6bf1-f111-8cd3-00155d007916、new_name cd628228-6bf1-f111-8cd3-00155d007916，new_startdate 0。前後匯出分別為 B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36、E5FC02CAC74336E881ECF041EA708F115CCE1C68114AD24A9053D7BD42EC43E8。原始雙來源、正式回應與套用結果索引 C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/g3-dateonly-r1-20261206-194621/verification.json。讀回摘要 SHA-256 0DF615794A31642E5BFF54C249EC6481964CC2D6067ADEE6554AD5BA8A1A282E。D365APP01 自取樣起的 Windows 事件與 SQL ERRORLOG 無 2905／25、823／824／605，日誌磁碟剩 96.66%，SHA-256 53ED12E701537CDB0112987EC2EB8DFCF383B400D1C224E83E803A4A86008196。環境鎖已釋放。

原拒絕位置為 G3SamplingContinuation.VerifyTable:137。生效前後各自兩個來源等值，既有四個查閱端點完整 wire 相同，程序內 UI 守門已通過。差異限新表、主名稱及該表所觸發的 D365 自動新增。現正離線重播 13 表 15 欄的新增目標或實體代碼、16 個新表專屬訊息篩選以及 21 個專屬步驟。後續候選只可由同輪 SDK 已回的原 ID 精確續送原日期欄，並保全新欄前後 UI。尚無 DateOnly 已發布讀回。外部雙模型審查因供應商額度不足未完成。

2026-12-06 20:17 Asia/Taipei (UTC+08:00)｜G3-0 持鎖同操作續作只送 CreateAttribute，沒有重送建表或 PublishXml。D365 SDK 返回正式欄 58b47917-6ef1-f111-8cd3-00155d007916。當次已發布匯出確認 new_blockeddate.new_startdate 為 DateOnly 行為及格式、必填、稽核啟用、未受管，前後五表範圍 UI 雜湊皆 54468F2AE6F7D3FE6363EE64E4C033FF2A722477F2361B59ED25C40A0905ECEB。已發布／工作全量 wire 皆 2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4。續作回 1，原 VerifyColumnSource:223 拒絕了新欄服務端完整投影與前送候選差異。Phase 10 verify=0。只讀複驗的獨立匯出與正式 SDK 回應於 C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/g3-dateonly-recovery-r1-20261206-200659，讀回摘要 SHA-256 2D10C6BCA0BCD9D6C35BD771358D4E5DE325B02830C0A7CE653359AAA0B61A9B。尚未通過完整取樣守門，維持只讀比對與不重送。


## CX-037 復工守門

使用者 12/07 採用事件影響判讀並解除停線。測試入口使用 MSBuild 在方案 VSTest 派送前核對 02 §4。逐項移除七種排除、欠缺篩選、加入 OR、行內 runsettings 覆寫均須回非零。P7、P8 與 PaymentsLive 的固定舊組織案例保留供查原回執，實機入口在配置資源前拒絕。合成守門不需要任何外部設定或測試資料。平台端證據及 03 §2 書面版列 R2-C-027。外部雙模型審查因供應商額度不足未完成。


2026-12-06 20:53 Asia/Taipei (UTC+08:00)｜G3-0 固定十六份原件的唯讀 CLI 重播 371 項和 6 個待驗檢視，定向 71／71。原工具寫入回 1 仍保留。第一次合併守門發現三個既有 CLI 測試的反射簽名不相容，已維持原七參數並通過三案。另有同輪 LocalDB 握手及合成回覆逾時，需同篩選重跑。CX-034 隔離 78a31609f 全方案 14,901／14,901，合併版仍在守門。M5 原缺陷先紅後綠，修正候選 Core 各 19／19。外部雙模型審查因供應商額度不足未完成。

2026-12-07 10:09 Asia/Taipei (UTC+08:00)｜具封存原件的部署專案 Release 串行離線回歸 3,792／3,792，零失敗、零略過。TRX SHA-256 `9785BEA4143C5C113ABEBFCF796366661A4371F0DF00DFE3FC789803335651B8`。原寫入檢查點仍未完成，保留一般 apply 閘門。指定續作候選已驗原件／計畫雜湊、SDK 雙來源、六份新增檢視、鎖用途與完成前送出標記。具線上形狀的整批套用、中斷與發布後逐鍵讀回尚未驗完。最新唯讀計畫 SHA-256 `CEEE4EA958143C3A03F6F72AD025AF0D3E74A3AD830F405C99EFE6E01E507399`，371 項、6 份檢視。

2026-12-07 10:09 Asia/Taipei (UTC+08:00)｜持環境鎖，goodshepherd20 `12-platform` 唯讀 plan 回 1。當次依賴比對所需 22 張 G3 表只有 1 張存在。獨立 `12-lifecycle` plan 回 0，只列 account.new_lifecyclestatus 的「欠費」100000007 與「暫停」100000008。計畫 SHA-256 `F22696770A29F4B0CDD73295A7176F7C7AACAF89DCF560DBCE6658C05C2F25DD`。兩案均未套用，鎖已釋放。

G1 三包與 M2 模擬皆在更新後的遠端 `1a28e412344704f453b3c6c0dd6eab227393dea3` 歷史。G1／G2 已發布 verify 均回 0。M2 實機備料仍缺已發布 F12 父交易、權威選碼、同輪維運備份及資源基線。外部雙模型審查因供應商額度不足未完成。

2026-12-07 10:28 Asia/Taipei (UTC+08:00)｜續作增補兩個關卡。已發布前後差分保留樣本表原 ID 與原欄，允許四個核定欄與兩個 lookup 的固定衍生欄。前檔必須逐值等同十六份原件中的已發布投影。CLI 以測試專用寫入分類，原送出標記存在時於連線前拒絕重送，歸還鎖。G3 定向 5／5，TRX SHA-256 `4E981D7D07B2EE2C20B932E4EE863B141F7E541582C557F0160FD4FF8600A5F0`。全方案初跑 F5 掃描命中先前留在 artifacts 的匯出工作副本。跨磁碟搬移遇權限錯誤，已保留複製到證據目錄的部分，其餘以同磁碟重新命名留在 artifacts/bin。未修改掃描規則，F5 同案複驗 1／1，TRX SHA-256 `5504AF95ACD58453D0A38E0605FD29DC394BF60C892CBC5302192A8B3FCDDD8C`。外部雙模型審查因供應商額度不足未完成。

2026-12-07 10:53 Asia/Taipei (UTC+08:00)｜線 C 以 e42c401c8 在 test-env-d365.lock 下唯讀讀回 goodshepherd20。10:53:01 的 SDK 讀回為 9.1.49.13，RetrieveCurrentOrganization 與 WhoAmI 組織 GUID 均為 ec4d281b-bbe7-f111-8cce-00155d007916。五個父動作與舊別名在七類組件的 42 個查核均完整且為零；無未知或錯關聯。LiveGS2 1／1，test.exit=0。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/f12-component-inventory-20261207-105257/component-inventory.json，SHA-256 EB25E5D3DFC8B63A26172C767B494C8D99B446021D3FA192725D5AA0A4317005。控制台把含繁中的工作樹路徑轉成亂碼，原件依同一 observation ID 封存，未重跑查詢。環境鎖已釋放。此證據只證占名，正式父交易組合根、有效權限、權威時間和 stage 30 同一交易的證據仍待補。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:00 Asia/Taipei (UTC+08:00)｜G3 phase 11 DateOnly 以封存的實測原件重播。未啟用參照時新測試於旗標拒絕，修正後 5／5、零略過。正式樣本的 published 與 working 原子樹各逐值相等，新增欄序為 34，保留 OData 旗標、顯式行為和格式的完整比較。當次 134 個建立欄中的 46 個形狀有參照，仍有 88 個待證（字串 24、選項 19、memo 2、非 Contact 查閱 43）。一般 apply 與缺參照的續作均拒絕，phase 11／12 未套用。實測原件雙來源 SHA-256 2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4。離線定向 TRX SHA-256 29D640AC5351030FC1A14589F700D15390557F33889677536A99AA880A035F76。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:17 Asia/Taipei (UTC+08:00)｜goodshepherd20 持鎖 SDK phase 10 verify=0，11-readonly／12-platform／12-lifecycle 皆回 1，11:10:30 export-metadata 回 0，metadata SHA-256 1611B7627803CE79165224BC109A03EFDB42E9D5F3F0671B1E4431C8EB3FA840。依線 B 查核 13 個正式所需讀回，12 張未發布，new_blockeddate 缺 4 欄；沒有達到完整讀回的目標。生命週期只有 100000000–100000006。逐欄與 Active 鍵回執 C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/phase11-12-published-20261207-110435/lane-b-published-readback.json，SHA-256 C9ECAD80EBDEFE1D6EFEEDDED9515402CEFCA1280781437FF6A990A262F05D58。已交接 A、B，環境鎖已釋放。匯出完成後命令只印固定訊息，收件器無法擷取產物路徑，依當次唯一快照與寫入時間核對後封存，未重跑。

2026-12-07 11:17 Asia/Taipei (UTC+08:00)｜依已封存原件重播 G3 一般文字、Account 雙端查閱（兩衍生欄均為 160 字）及二至五項局部選項，累計 105／134 個欄位有參照；仍缺 22 個其他查閱、2 個 memo、5 個七或八項局部選項。回歸 115／115，TRX SHA-256 550DAF5D2C31571137E3AC4A550230457B640FD54BB5F0D1A6A8829EF6F8C2B6。逐欄缺項 C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/phase11-12-published-20261207-110435/remaining-wire-inventory.json，SHA-256 94C76A8EB4CE91C734D35D7A8F032C36ED36A443FFAF2E7684BA14EF0690AFDF。本輪未執行寫入或發布。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:24 Asia/Taipei (UTC+08:00)｜GS2-C-R1-TEST-FILTER-STOP-001。65df8a285 的全方案命令未帶入 02 §4 的完整排除條件，因 CLI 覆蓋 runsettings，觸發 6 個 goodshepherdback 舊版 LINE／永豐沙箱實機案例及 4 個電子發票案例。6 個 D365 案的正常清理回執確認測試列為零、覆寫還原、工作已排空；另 4 案缺 TestEndpoint。原始 TRX 留存，未以清理回執推論外部訊息或沙箱結果。依 00 §2 第 4 條停線 C 實機寫入與合併放行，改以 02 §4 精確篩選和原件續跑離線。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-65df8a285-release-20261207-110157/out-of-scope-test-incident.json，SHA-256 98BBEB2139ECC3B53E3190061449D3367AA995F40E9245567C8A6115B5CC05E6。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:32 Asia/Taipei (UTC+08:00)｜CX-037 本機對帳已回寫原單。付款三案 gatewayStarted=0、gatewayCompleted=0。LINE 三份原所有權清冊均無 task ID 或平台發送識別。可辨識六案的原時段為 11:15:46–11:16:09，發票四案缺 TestEndpoint。獨立平台結果仍未知。LINE 管理人與原沙箱紀錄保管人所需的唯讀資料及限制已記錄。線 C 保持停寫及停合併，原單待處理。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-65df8a285-release-20261207-110157/cx037-existing-evidence-reconciliation.json，SHA-256 1C69E1D1141EB10EB0D8A3E73C5C7C3E4D550F2CB72B2456EEB35778D033E186。

2026-12-07 11:39 Asia/Taipei (UTC+08:00) 補 CX-037 全方案最終回執：0320a89332d91a91e3b8f3aab06fe5693a1b6986 以 02 §4 七項排除執行，建置、測試 exit 均為 0，32 份 TRX 共 15,416／15,416，零失敗、零略過。已逐案核對無原誤跑案例；Gs2Sql 22／22、另核 EiSql 方法 54 個均有通過結果。文件 3,141 檔零失敗、編碼 48 檔、進度 28／28。摘要 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-0320a8933-exact-gate-20261207-111950/summary.json，SHA-256 C982E7E084F0CF028A89B6C27355A2C31E82C7EC41C473CA98714A95B6A5EA4D。篩選核對 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-0320a8933-exact-gate-20261207-111950/selection-and-outcomes.json，SHA-256 5070653A0AD5AD1BC21589E5AFE8818F3E7135DABDD0466A76D79D9DDCE10FD2。此證據確認新輪離線守門，原外部對帳仍未知，照 CX-037 維持要停。

2026-12-06 18:22 Asia/Taipei (UTC+08:00)｜補上同來源的正式欄與 LCID 1028 標籤讀回。無守門時五項故障注入及一次讀回契約共六項重現失敗（SHA-256 920954559856B067ECFAA3CF082DFDB8B249EC1A97C9CE73B448B350E3885512），補正後含歷史匯出七項全過（SHA-256 5F1D7C8A6C2E7932CC37A54AB9D77314EA682094DCD7250C816D64FD79A231E5）。goodshepherd20 持鎖實際 plan 回 0，既有七個正式標籤相符，仍只規劃新值 100000007、100000008。當次 plan SHA-256 066A5EFA1524282F6D66C5219C50E815494D4C4238C79D55BAEBD9F479D57E6C，實機唯讀回執 SHA-256 7A5EF6B2C0C44B51C46352AFD9475E4E0BE07A2BF9D0EA1E241EF11B7797B491，原件在 C:/ProgramData/SpeechMessage/evidence/gs2/G4-0/labels-20261206。此輪無套用或發布。

2026-12-06 19:27 Asia/Taipei (UTC+08:00)｜受限生命週期套用入口沿正式 CLI、固定 goodshepherd20、組織鎖與同一 SDK 租約。G3 的已發布結構、Active 鍵及檢視不全時回 1，零 G4 寫入；G3 完整時只允許 account.new_lifecyclestatus 新增「欠費」與「暫停」，只定向發布 account。G4 平台批次仍受原本寫入守門。兩個 CLI 案先依舊路由回 2 重現（4297C23AC943A862F0AB605A038C8B4B411C05C88AFC6EEDC21E5E84BE12A93D），新增入口後連同 G4 與寫鎖回歸 41／41（1CF6A142EF45141FEFD615A30EDD194C6AA7D3984F21DF0F028694AA52E08194）。本次僅合成，尚未套用。外部雙模型審查因供應商額度不足未完成。

2026-12-07 11:57 Asia/Taipei (UTC+08:00)｜已將 G4 平台與生命週期、額度與儀表板、G5 問卷與壓力以及 M3 本機候選保存在唯一指定線 C 工作樹；ad3804398 為 71f2e308 後代。無測試環境寫入或合併，CX-037 仍要停。外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/focused-scenarios.json，SHA-256 54082007C2DDCD2070F1CBD729EAA14746205DE45C992AAD32E77AF0386D87D1。

2026-12-07 12:11 Asia/Taipei (UTC+08:00)｜CX-037 後續同版複驗。含 G4-0／G4-3／G4-4／G5-0／G5-1 本機候選及 M3 離線案例的 ad38043987bcd18e62b9552767444597cabe24c6，以 02 §4 原篩選及啟動前案例列舉完成建置、32 組 Release 共 15,596／15,596，零失敗、零略過。逐案核對無原越界案例。檔案說明 3,174 檔、編碼 105 檔、進度 28／28，方案清單通過。摘要 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/offline-port-exact-ad3804398-20261207-115332/summary.json，SHA-256 3F2F3D20DCBC95FF031FD060DB2961EB93951214ECBB2B15FB901D9CC49C7C66。原外部結果仍缺獨立紀錄，線 C 寫入與合併放行依 CX-037 維持要停。外部雙模型審查因供應商額度不足未完成。

2026-12-07 14:25 Asia/Taipei (UTC+08:00)｜G3-1／G3-3 依 GS2-B-R1-CLOSEOUT-READBACK-001 複核版控選項與五組封存原件。Release net48、net10.0 各 33／33。完整首寫及已發布讀回仍待驗。CX-038 仍待原件處置，外部雙模型審查因供應商額度不足未完成。回執 SHA-256 70D92F6BF96DEC019ABB737C2FC7F526A5B927011A52042A985C5B3B42B6F5FD。[線 C 離線核對回執](<C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/lane-c-choice-contract-20261207-1422/lane-c-choice-contract.json>)

2026-12-07 15:34 Asia/Taipei (UTC+08:00)｜G5-4 測試站保留組態遷移。原部署按完整指紋在切換前拒絕。D365APP01 唯讀比對唯一差異是 ReadyMonitoring:AllowedSources 的兩個 loopback 值。以顯式參數、前後檔案固定 SHA-256、部署準備與提交同參數、切換前原始指紋複驗、回復後舊站指紋及健康檢查限定。離線部署測試 46／46。外部雙模型審查因供應商額度不足未完成。

2026-12-07 16:10 Asia/Taipei (UTC+08:00)｜G5-4 復工：線 C 一筆切換前失敗記錄已原樣封存，ACL 與 SHA-256 讀回相同。下一次套用通過 Prepare，於切換前因 Development JSON 的公開圖片兩鍵順序不同遭完整指紋拒絕。原站與集區 Started，ready=200。離線重現 46／47，固定為原站已讀回順序後 47／47，生成設定 SHA-256 07383171D5685A15AC10CE6350D2FF94E0A281716D31B43522EC503A39CADCE4 等於已安裝設定。保留完整指紋拒絕、原組態及回復路徑。外部雙模型審查因供應商額度不足未完成。

2026-12-07 17:36 Asia/Taipei (UTC+08:00)｜G3 已確認三個七值選項與三種非 Contact 查閱完整重播，依原方案清單處理 22 個查閱和三個七值欄。保留正式主欄長度、雙端關聯、舊欄不漂移、配置的標籤與值及未知節點拒絕。G3-0 尚待新建八值欄的新鮮伺服器預設。new_calendarevent.new_eventtype 與 new_servicerole.new_category 維持首寫拒絕；歷史八值的 DefaultFormValue=-1、IntroducedVersion=1.0 與同複本的七值新欄不同。CX-034 正式欄兼容修正、G3、原回放及 F12 相關回歸 216／216，外部雙模型審查因供應商額度不足未完成。TRX SHA-256 06B6052204B32D6AC191883F8A38E7334E5E7219DB02523B5FA516F9E36CA035。 [定向回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/phase11-f12/focused.trx>)

2026-12-07 18:26 Asia/Taipei (UTC+08:00)｜phase 11 行事曆八值欄定向 Release 58／58，零失敗、零略過。釘選原十六份 DateOnly 原件重算 371 筆，再以合成正式回應分別模擬兩次回應後取消，驗證兩筆各只送一次、讀回漂移及缺回應停止、合成方案根覆蓋後剩 366 筆。新版驗證核對三組原計畫 LCID 1028 標籤、Virtual 衍生欄及兩個 SDK 來源。尚缺現場首寫、職分類別同版參照及依新回執接續部署。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g3-calendar-integrated-v5/calendar.trx，SHA-256 474BC6622057395F8AC5834E3AB41D6F8ACC62935817F15252C590053187B26C。

2026-12-07 18:57 Asia/Taipei (UTC+08:00)｜goodshepherd20 18:41–18:54 持鎖取證。Apply=1，SDK 已回正式表 40dfd8b0-2bf2-f111-8cd3-00155d007916 與主欄 41dfd8b0-2bf2-f111-8cd3-00155d007916，建欄尚未送出。兩來源建表檔 SHA-256 C00EF31A47EB7392961CEC643353C95D3980DB2F6D2138A3990D4BD780613AA4，原五表 wire 無差異。SDK 將原生主鍵回傳為 AttributeMetadata 基底契約，原守門錯誤要求衍生型別。實機原件離線重現失敗後，以正式 GUID、IsPrimaryId 和 Uniqueidentifier enum 精確修正，定向 30／30。Phase 10 verify=0、phase 11 尚未驗收。已建立的表及其原件均保留，失敗回復點為同輪正式表 ID 與原 SDK 標記，僅接未送欄。原始證據 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g3-calendar-7f6-release/live-sampling。修正回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/calendar-table-actual-green/actual-green.trx，SHA-256 56E809E33592F3C411B2DF3BADDA0A2257972D51931F88663C275C8D6C1FAFE2。外部雙模型審查因供應商額度不足未完成。

2026-12-07 20:35 Asia/Taipei (UTC+08:00)｜G4 定向 Release 107／107，零失敗與略過。已用同複本已發布六值參照驗證帳期狀態，DateOnly 用原雙來源與核定 audit=false 合成重播，仍需原欄發布讀回。首批入口固定 goodshepherd20、127 操作、五檢視及首寫標記。外部雙模型審查因供應商額度不足未完成。C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g4-native-focus/g4-platform-first-final.trx，SHA-256 A47AF94741F5F2EF4D7E5818A8214FF7FDD2426395AA5473E5A560F5CF026450。

2026-12-07 22:37 Asia/Taipei (UTC+08:00)｜G5 d95b1cd0366e04532083858ae009e950773ec829 同版建置、全方案 Release 32 組 15,811／15,811、守門單元 3／3、程式檔說明、編碼、進度頁及方案清單通過。原十案零執行。整合遠端與本機 SHA 相同。G5 寫前 SDK 連線失敗，尚無任何 phase 13 寫入及已發布讀回。外部雙模型審查因供應商額度不足未完成。 [全方案回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g5-exact-release-20261207-215948/verification.json>)

2026-12-07 23:00 Asia/Taipei (UTC+08:00)｜M2 同版範本、匯入、牧養、精確回收、基線定向複驗通過。嚴格保留組態的測試站部署已讀回，仍缺當輪備份、正式 F12 與完整基線。外部雙模型審查因供應商額度不足未完成。 [本輪回執](<C:\ProgramData\SpeechMessage\evidence\gs2\M2\lane-c-section6-exact-20261207-224412\section6-verification.json>)

2026-12-07 23:10 Asia/Taipei (UTC+08:00)｜CX-027 維運來源邊界自動化。以原比對器重現無 Hangfire 維運回執仍回 0，補正後正式首寫及清理須有各階段回執並逐項核對範圍、時序與三計數。合成 19／19，涵蓋缺件、錯來源／部署／回合、重用、早於逐鍵清理與範圍完整但有殘留。D365APP01 的唯讀盤點未找到可交付的具名排程監控，F11 開關及固定取樣器仍待；監控來源沿 CX-027 A。本輪無測試教會資料寫入。 [來源盤點](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/monitor-source-inventory.json>) SHA-256 DF045D738CAA2639A0A849CF6C66857E0B83CC1A18F9A96578BDF4C3CF92536E。 [先紅](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/hangfire-red.log>) SHA-256 A2D3EE043A1E42F93DC28F398FDC4F1D17362025715DB567616EE9C7F23B4383。 [後綠](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-ops-sources-20261207-230520/hangfire-green.log>) SHA-256 3FB28AC8330AD07E1D5657FEDE030A750C5AC3517E79F1709DB4FF9E3007E068。 外部雙模型審查因供應商額度不足未完成。

2026-12-07 23:43 Asia/Taipei (UTC+08:00)｜F12 平台組件新增獨立的具名唯讀取證。封存已發布 metadata 確認 pluginassembly 的 name、version、content 為 string，versionnumber 為 BigInt。只在同名唯一時沿正式 ID 取內容。兩次的 SDK 資料版本相同後才雜湊、再核對當次同組件的 F12ParentV2Plugin。回執只留正式 ID、版號、SHA-256 與固定狀態。離線先紅 9 案，釘選已發布原件及相鄰 F12 契約後 66／66，零失敗、零略過。工作站至核定 SDK 主機仍逾時，未執行真組織組件查詢、註冊或父交易。 [原件與驗證](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-cx034-assembly-20261207-233801/assembly-evidence-preflight.json>)。 外部雙模型審查因供應商額度不足未完成。

2026-12-08 00:17 Asia/Taipei (UTC+08:00)｜G4-3 補齊每日排程接線。自審固定組織、產品、台北日及已驗證目錄，不保留跨回合狀態、秘密或外部連線。先歸還唯一目錄租約，再送對帳。定向 37／37，含八項具名新增。正式埠仍待維運及 T01 同日驗證。外部雙模型審查因供應商額度不足未完成。 [回執](<C:/ProgramData/SpeechMessage/evidence/gs2/G4-3/lane-c-reconcile-20261208/quota-dashboard-schedule.trx>)

2026-12-08 01:10 Asia/Taipei (UTC+08:00)｜M2 03 §6／CX-021 自審。回復原件分段計算 SHA-256，單一檔案控制代碼在比對返回前關閉。合成測試注入三份原件各自變更、跨組織、跨部署、跨回合、未驗證、越界時間與缺件；20／20。外部雙模型審查因供應商額度不足未完成。 [同版定向回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/green.log>) SHA-256 52E6B65145AF5B5C0C4B2280C7DD8107627A7BB805EEA342FDF330D9AF20AE0D。

2026-12-08 03:14 Asia/Taipei (UTC+08:00)｜G5-0 中斷續作已接上獨立入口。重驗同輪已發布與工作版、兩張外殼及 20 個原生 UI，原始 account／contact 完整資料另驗寫前固定指紋。續作使用新的不可覆寫標記，保留原兩個 Core 根，寫後完整差分仍對初次之前。定向 Release 106／106，零失敗、零略過。前一輪全方案未帶 42 項所需離線原件，且來源進入續作修改，未作合併依據。新版全方案讀入既有原件重驗。外部雙模型審查因供應商額度不足未完成。

2026-12-08 03:39 Asia/Taipei (UTC+08:00)｜goodshepherd20 phase 13 只新增續作，原剩餘 41 項只送一次。獨立 SDK verify=0，具名 LiveGS2 4／4。三表、19 個核定欄、三把 Active 替代鍵及三公用檢視，匿名答案無 Contact，十階段重播零變更。外部雙模型審查因供應商額度不足未完成，列第二輪。 [套用與獨立讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-resume-20261208-033521/phase13-resume-receipt.json>)（SHA-256 E45C1A00E45EACAE30364DFAA631C85B1BE047E676F158078831169F545BD624）。[整合版全方案](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-resume-gate-3ff22693e/verified-selection-and-outcomes.json>)（SHA-256 18461CEDA6A31E1D1B9E540EA778812B0BCD0D83058DEBC26ABC10F6BBB76406）。

2026-12-08 03:56 Asia/Taipei (UTC+08:00)｜線 C 完成 G5-2 核定測試組織的分表唯讀交接，53 項中根教會數 1、39 張直連業務表與 1 張場地時格間接歸屬表均為 0，12 張仍缺核定教會路徑。兩輪相向計數與兩份已發布指紋一致。SDK 具名 1／1、合成 11／11，最新同版 Release 32 組 15,860 項通過。外部雙模型審查因供應商額度不足未完成。 [原具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/g52-readonly-counts-20261208-035613/g52-test-church-counts.json>)（SHA-256 F4A6E52E279C3E0AD5691BE713C540DD3EDD41D2BB96A8CDBFA870DCDF2FAD9C）。

2026-12-09 03:01 Asia/Taipei (UTC+08:00)｜線 B CR-B-011 最新候選複核。VerseReply Release 定向重跑 42／42 通過，history／receipt 結構、Owner／Audit、Active key、RowVersion CAS 與同 ExecuteTransaction 候選有離線合成證據；GS-D15 保存期未決且清理停用。TRX SHA-256 `8EF1CEF47E280A33EBC429EBD7FEB936EF6AD0623EAD61521647DCCF59DE6409`，報告提交推送 `2678dcc7a4822cbc9e896ef2d8097a9b64f6b0ad`。另核對 G3-3 61 職分／5 互斥群組初始化投影，現有 schema 未承載 MaximumCount、Description、Reason；已請線 B 釐清版本化 seed 與租戶持久化邊界，若需保存先交正式只新增變更單。無 D365 plan、連線或寫入；外部雙模型審查未完成。詳見 `wp-reports/GS2-C-CR-B-011-原事件經文收據候選審查.md` 與 `wp-reports/GS2-C-G3-3-預設種子持久欄位盤點.md`。

2026-12-09 09:44 Asia/Taipei (UTC+08:00)｜依篩選守門 3／3 重跑 G5-1 二十教會隔離／排空／宮格預算 4／4、M4 Leave projection net10.0／net48 各 1／1 與 Web roster 1／1，以及 M5 BillingTimeline D1／D5／D8／D11／D12 net10.0／net48 各 16／16。所有 TRX 為當前線 C code，詳見 G5-1、M4、M5 報告。M4 同原案 F4/F9 24／48／72 Host 時間軸仍缺可呼叫 dispatcher，沒有以假排程冒充產品整合。第一輪維持進行中。

2026-12-09 09:53 Asia/Taipei (UTC+08:00)｜依線 B G2-1 通知複核 CR-B-014。既有 goodshepherd20 `new_auditentry` 是 OrganizationOwned、Audit=false，唯一鍵為 `(new_eventid,new_tenantid)`，不能替代 per-Contact 滑動視窗 CAS。兩張暫定旁表可續離線矩陣，但 RequiredLevel／Primary ID／Lookup Delete、OperationId 來源、正文及 audit 留存、提交時 F6 fencing 仍未定，正式 writer 關閉。外部雙模型審查維持未完成，未執行 D365 操作。

2026-12-09 10:19 Asia/Taipei (UTC+08:00)｜證據時間界線補記：`new_auditentry` 欄鍵與 Owner／Audit 結論依 2026-12-07 19:38 本機最新封存 metadata，非本日新鮮 SDK 讀回。已更新 CR-B-014 審查與 D365 變更紀錄，避免把封存基線表述為即時環境狀態。

2026-12-09 10:25 Asia/Taipei (UTC+08:00)｜另確認 `new_auditentry` 規劃鍵欄序 `(new_tenantid,new_eventid)` 與 12/07 封存已發布 metadata 的 Active 順序 `(new_eventid,new_tenantid)` 不一致。已記入 CR-B-014 報告與 D365 變更紀錄，要求後續精確 gate 以新鮮 SDK metadata 為準。

2026-12-09 10:37 Asia/Taipei (UTC+08:00)｜部署工具唯讀 export-metadata `goodshepherd20` exit 1。Release `Exception.log` 補出 10:34:23 Asia/Taipei、IncidentId `92ca58186ef34aa69bad2124da2415f8`、`CrmConnectionService.CreateOnPremiseClient`，尚未進 metadata 讀取；SHA-256 `ABADDD549F0A40212C2ED86B5E222F459644F36BEA622F68834E227A06A66D9E`。端點／認證／其他連線根因未定，不重試相同命令，不把 12/07 封存資料列為本日讀回；摘要證據 JSON SHA-256 `E1BD4BCD9EDD9342BD32D35C6C19F6B0312AE34707DE3B05C52035BC07A80FD6`。

2026-12-09 10:47 Asia/Taipei (UTC+08:00)｜M5 同帳期全時間軸定向測試 `Billing_FullTimelineWithFakeClock` Core net10.0／net48 各 1／1，篩選守門 3／3。D1 投影與 D5／D8／D11／D12 同帳期，第二帳期 D5／D12 的轉態有獨立 TRX 雜湊，詳見 M5 報告。全為合成離線測試，M5 D365 權威帳務與資源基線未驗。

2026-12-09 10:57 Asia/Taipei (UTC+08:00)｜線 C `實作進度資料-線C.js` 更新 M5 同帳期全時間軸結果與 lastUpdated。ProgressPage 28／28、JS syntax 與 diff check 通過。Edge 的既有本機頁仍顯示整合工作樹，CUA 拒絕導覽至線 C 工作樹 URL，故目視檢查目標頁未完成，不宣稱無紅色警告。

2026-12-09 14:17 Asia/Taipei (UTC+08:00)｜線 C 重核線 B CR-B-011 現行候選，既有 VerseReply Release 42／42 TRX SHA-256 `8EF1CEF47E280A33EBC429EBD7FEB936EF6AD0623EAD61521647DCCF59DE6409`。history／receipt Active key、UserOwned／Audit、RowVersion CAS 與同交易符合暫定候選；四條 Account／Contact 關聯已有 Delete=Restrict gate，Merge gate 仍缺。GS-D15 未提供權威收據保存期或來源重送上限，清理停用，沒有新鮮發布 metadata，未產生 plan 或 apply。G5-1 Gs2StressOffline 5／5、M2–M5 模擬 62／62；90 與線 C 進度資料日期已同步，M2–M6 均維持「待判定」。整合 SHA `066b6e0d3187e85af259819d3edb41af04c50220` 已推送且本機／遠端相同。外部雙模型審查因供應商額度不足未完成，未標為通過。線 C 第一輪與結案檔仍未完成。

2026-12-09 14:21 Asia/Taipei (UTC+08:00)｜任務摘要修正為整合遠端最新 SHA `713c7b8abfa1515068025092f47ea229fc4a2c40`。線 C 第一輪仍進行中；線 B G1-7 未完成，M2–M6 均維持待判定。CR-B-011 Merge gate 與 GS-D15 權威保存期限仍待線 B／資料負責者補件，收據清理維持停用。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。

2026-12-09 15:02 Asia/Taipei (UTC+08:00)｜核對線 B 提交 `9645c4fb0ca4b5b5319243848dd42965cf4b9f8a` 的 G2-1 代登 owner；提交後定向 Release 33／33 通過、零略過。`new_present_record.new_source` 是 phase 10 已有 Choice，phase 11 同名字串欄屬 `new_calendarday`，不構成型別衝突或新 D365 結構需求。已補線 C CR-B-011 報告。CR-B-011 Merge gate 及 GS-D15 收據保存期限仍缺，receipt 清理停用；第一輪未結案。外部雙模型審查因供應商額度不足未完成。


2026-12-09 18:20 Asia/Taipei (UTC+08:00)｜線 B CR-B-011 現行候選再核：history／receipt 欄型、必填性、Primary ID／Name、UserOwned／Audit=true、Active key 欄序、RowVersion IfRowVersionMatches 與單一 ExecuteTransaction 形狀符合暫定候選。線 B Release VerseReply 42／42，TRX SHA-256 54140D8FAC95CE9AB65F8DF12886147D050604FEACE68C0D3E6D520BF97471A7。四條 Account／Contact relationship Merge gate 未驗，GS-D15 權威保存期／重送上限未決，清理停用；無 D365 新鮮讀回。外部雙模型審查因供應商額度不足未完成。

G2-2/R2-C-008 離線 Published SavedQuery 查詢範圍測試 4／4，零失敗、零略過；新 helper 限定兩個核准實體／檢視配對並加入本輪 GUID 根層 AND。LiveGS2 未執行，沒有 D365 寫入。文件說明 3,247／0、ProgressPage 28／28、git diff --check 與變更 C# UTF-8／CRLF 位元組檢查通過。


2026-12-09 19:24 Asia/Taipei (UTC+08:00)｜G2-2 合併前守門：Release 全方案建置 0 錯誤／67 警告；串行篩選測試 15,946 通過、0 失敗、42 略過，略過為 F12 6／G3 30／G4 5／G5 1 LiveGS2，未計通過。第一次測試缺 EINVOICE_TEST_DB 導致電子發票 60 個 LocalDB fixture 即時拒絕，改設 EInvoice_Audit_Test 後完整重跑通過。文件 3,247／0、變更編碼 12／0、ProgressPage 28／28、方案 65 專案。完整 log SHA-256 675700A4A2063252BDF65F6FE6B96671F574016E95BC9E2E7F699FFAA1A84881。

2026-12-09 19:24 Asia/Taipei (UTC+08:00)｜G2-2 LiveGS2 測試執行呼叫在執行前遭環境政策拒絕，PowerShell command 未啟動，無鎖檔、無 D365 連線與寫入；未用替代入口重試，LiveGS2 保留實機待補。CR-B-015 現用 12/07 封存快照部分回覆，relationship Merge/Delete 與產品端 durable F4 owner 尚未證實，外部審查未完成。
2026-12-09 23:47 Asia/Taipei (UTC+08:00)｜按好牧人 2.0 計畫 02 §4 完成全方案 Release build 與一般測試守門。`dotnet build` exit 0、0 warnings／0 errors；測試使用完整七項排除篩選，保留 Gs2Sql／EiSql，設定 `GS2_TEST_DB=GS2_LaneC_Test`、`EINVOICE_TEST_DB=EInvoice_Audit_Test`，32 個測試回合 15,958 通過、42 跳過、0 失敗。42 項未計通過。完整輸出 `wp-reports/evidence/full-solution-build-20261209-lane-c-final.log` SHA-256 `5D43C78CFB5AA0326ACEF97982B12433291E910503DABD19E517C67C3A3FA7F6`；測試 log SHA-256 `EEDE7DD995AF96FEE92FFD8B8A926F0898754DD396724264C7176FBB2844C535`。測試前後 LocalDB 狀態已核對並回到 Stopped。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。第一輪未結案。

## 2026-12-10 00:51 Asia/Taipei (UTC+08:00)｜G2-2 本地複核

LiveGS2 保存證據顯示 Published SavedQuery 定位成功，而 FetchXML RetrieveMultiple 回 0x80040203／內層 0x80040216。證據含 olderthan-x-minutes value="0"，但缺完整 fault detail 及可隔離伺服器重現，根因未定，不能歸因於零分鐘條件。最新離線 G2ViewScenarioReadbackTests 10／10 通過，TRX SHA-256 A029EF0EFF731D99A3E1236160A1DAEA4BC86474EB6E78D6803678BEE1970236。文件說明 3,249／0、diff check 與兩個 C# 檔 UTF-8／CRLF 檢查通過。未重跑 LiveGS2，未連線或寫入 D365，合併鎖仍由線 C 持有。外部雙模型審查因供應商額度不足未完成。全方案守門需在本輪修改後重跑。
## 2026-12-10 01:16 Asia/Taipei (UTC+08:00)｜修改後全方案本地守門

方案篩選守門 3／3 通過。單一 MSBuild 節點 Release 全方案 32 個 target-framework 測試回合共 15,962 Passed、0 Failed、42 NotExecuted。42 個 Deployment LiveGS2 閘門未計為通過。27 個本輪各專案 TRX 及五個多目標專案 net48 獨立補測 TRX 已保存，五個補測均通過。Deployment.Tests 4,109 Passed、42 NotExecuted、0 Failed。G2-2 定向 TRX 10／10，SHA-256 A029EF0EFF731D99A3E1236160A1DAEA4BC86474EB6E78D6803678BEE1970236；文件說明 3,249／0、C# 位元組格式與 diff check 通過。此為離線／LocalDB 結果，不代表 LiveGS2 通過。FetchXML 實機拒絕根因仍未確認，未重跑 D365。外部雙模型審查因供應商額度不足未完成。merge lock 仍由線 C 持有，因此尚未合併。

## 2026-12-10 01:32 Asia/Taipei (UTC+08:00)｜線 C 合併與遠端讀回

依 02 §5.2，線 C WIP 提交 750283c2e9a451fb564c9152ad808a4fee48291e 是整合分支 b8c724860ed441d58b1f14acbe8f64fdcc4cd5e3 的後代；整合工作樹乾淨，fast-forward 合併及 push 成功。獨立 ls-remote 讀回與整合工作樹 HEAD 一致，均為 750283c2e9a451fb564c9152ad808a4fee48291e。全方案同版 Release 32 target-framework 回合 15,962 通過、0 失敗、42 LiveGS2 閘門略過未計通過。剩餘結案項目仍需對照 90 與第一輪逐包結案矩陣；G2-2 LiveGS2 FetchXML fault 根因未確認。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 01:49 Asia/Taipei (UTC+08:00)｜第一輪結案資料快照

已建立 wp-reports/GS2-第一輪結案.md，依 90 清冊列出 34 個工作包及三線第二輪待補 103 筆。當前整合 HEAD 750283c2e9a451fb564c9152ad808a4fee48291e 是 27 個清冊提交的祖先，尚有 G1-3、G3-4、G3-2、G4-1、G4-2、G5-1、G5-2 七個清冊提交未整合。線 A lane 仍進行中且其工作提交未整合，線 B G1-7 仍進行中並有未提交候選。M2–M6 的 90 彩排結果依 05 §4 保持待判定。報告明確標為未結案快照，未變更三線終點狀態。G2-2 LiveGS2 FetchXML fault 與外部雙模型審查仍未完成。

## 2026-12-10 02:06 Asia/Taipei (UTC+08:00)｜線 C 歷史合併與快照校正

線 C 遠端第一輪歷史已以 merge commit 46b5275accdd93f66ca6add9ca3c5901db6b9156 整合並推送。G5-1 清冊提交現為整合 HEAD 祖先，90 的 34 包中 28 已整合、6 未整合，六個均屬線 A。G2-2 與整合／線 C 遠端最新 HEAD 46b5275a 一致。第一輪結案快照已修正至此狀態，仍明確標為未結案。外部雙模型審查未完成，G2-2 LiveGS2 仍待補。


## 2026-12-10 02:28 Asia/Taipei (UTC+08:00)｜G2-2 FetchXML 欄位盤點

既有 2026-12-09 goodshepherd20 metadata 封存 SHA-256 `7F381956AE3E80CCA38266F1041EA2ECE0708A3165A24D49C34837132237B987` 確認 G2-2 FetchXML 引用的 `new_caretask` 欄位存在、`new_dueon` 為 DateTime／DateAndTime，三個 `new_taskstatus` 值存在。該快照早於 fault，不能證明 SavedQuery 當時可執行。RetrieveMultiple 的 0x80040203／0x80040216 根因未確認，不重跑 LiveGS2。外部雙模型審查未完成。


## 2026-12-10 02:36 Asia/Taipei (UTC+08:00)｜G2-2 Datetime 運算子相容性查核

Microsoft Learn 將 olderthan-x-minutes 定義為 Datetime 運算子並排除 DateOnly；封存 goodshepherd20 metadata 的 new_dueon 是 UserLocal／DateAndTime，故欄型不符不是現有證據支持的原因。文件未定義 value=0，D365 9.1.49.13 RetrieveMultiple 0x80040203／0x80040216 根因仍未知。不重跑 LiveGS2，不改已發布檢視。


## 2026-12-10 02:41 Asia/Taipei (UTC+08:00)｜G2-2 錯誤碼範圍

官方錯誤碼表中 0x80040203 為 InvalidArgument、0x80040216 為 UnExpected。兩者未指明具體 FetchXML 條件；本次無原始 fault message／trace，故不能判定 olderthan-x-minutes=0 是根因。LiveGS2 仍不重跑。


## 2026-12-12 21:41 Asia/Taipei (UTC+08:00)｜場地雙交易重疊驗收

G3-0 的 Venue_SlotLock_Overlap_Rejected 已接到獨立的 LiveGS2 寫入驗收類別。兩條獨立 SDK 租約在同一已發布 Active 場地時段鍵競爭。成功方的借用主鍵與兩個鎖須完整讀回，失敗方必須在指定重疊格回唯一鍵 fault，且借用與兩格皆查無。清理依同輪主鍵、合成標記及父查閱比對，再按子到父刪除；失敗或錯誤回覆保留原候選及失敗摘要，不重送。

線 C 共用專案安全入口的最終定向 19／19，零失敗、零略過，TRX SHA-256 7BA1B74056FEE657907000505A5FB6707E6257E7BFA12FCB789439CAB1D7CA25。完整部署專案回歸 4,317 通過、44 略過、0 失敗，TRX SHA-256 6C991FF9EBB181E728E502E41FB4DAFE1B529A47C6A5D1B4564BD14B70BB2BE7。完整回歸後僅將新案例分類改為 D365WriteReadback，已重做定向及測試列舉：G3-0 完整 LiveGS2 選集包含本案，ReadbackOnly 排除。TRX 位於 artifacts/gs2-venue-race-1212-final 與 artifacts/gs2-venue-race-1212-full。

STOP-002 仍記錄兩筆既有 Channel 異動，場地實機尚未執行。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 21:51 Asia/Taipei (UTC+08:00)｜同輪方案原件封存

第三版 §6 第 2 點的部署工具入口為 export-gs2-solutions --org goodshepherd20。固定正式複本及一次租約，使用同輪兩次已發布 metadata 指紋包住 SpeechMessageCore 與 SpeechMessagePlatformUi 的未受管理原始 ZIP；回執逐檔列位元組與 SHA-256。證據落於 ProgramData/SpeechMessage/evidence/gs2/solutions/<台北日期>/<操作識別>，套用者需在鎖內以該批回執引用同一份封存，結案時再取一次。匯出不自動匯入或發布，也不是 SQL 資料庫備份。

12/10 既有封存兩份原 ZIP 均核對 ImportExportXml、根層 solution.xml／customizations.xml、正式方案名稱與 Managed=0。新版入口的合成回歸 11／11，含錯組織、受管理、清單重複、Published 漂移、取消、第二份 ZIP 失敗與單租約歸還。完整部署 Release 4,328 通過、44 略過、0 失敗，文件守門 3,372／0。TRX artifacts/gs2-solution-backup-1212-final/tests_net10.0_20261212215010.trx，SHA-256 35DC0691A47186975572E0C012FD1C44475D2A97C3CC1F3EC93B09738F5691D7。此輪未連 D365，沒有新實機封存。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 台北｜G5-1 L2 同輪證據驗證

新增本機唯讀核對器，結合原交易清冊、清理前後逐 GUID 讀回及三階段資源取樣。固定 goodshepherd20 複本與 g050–g069，測試旗標、同部署／程序／Channel、二十教會峰值與首末排空、正式主鍵唯一性與歸屬均須具備。新測試 8／8，M2 調用相容回歸 20／20，無 D365 或外部服務呼叫。沒有 L2 執行器或實機結果；STOP-002 持續有效。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:13 Asia/Taipei (UTC+08:00)｜F12 獨立已提交時鐘錨點讀取

父交易的 SDK 轉接器現從 `new_f12clockauthority` 唯讀取得固定 D365APP01 錨點。以同一固定 `new_name` 查最多兩筆，逐欄核對正式主鍵、節點、啟動 GUID、世代、Int64 單調刻度、有效期與持久高水位。當次同機觀察仍由獨立來源提供，不從錨點推導。缺欄、重複、查詢不完整和錯節點均拒絕，SDK 例外原樣傳遞。合成父確認在 Claim 寫後讀回時注入缺錨點，確認交易替身完整回滾，輸出空白，原帳戶旗標與鄰教會保持原樣。

安全啟動器 Release 完整外掛專案 284／284，零失敗、零略過，其中 F12 145 項。TRX `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/f12-clock-sdk-20261212-final/tests_net48_20261212221313.trx`，SHA-256 `211914ECFB1ED3E0D5353A6C2EA16415B035CBEC44E3B444676FCFD506782386`。固定節點錨點格式及 Claim 回滾為離線契約，現場獨立錨點寫入、啟動身分、權限、實際交易及完整生產接線仍待證明。STOP-002 維持測試環境停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:29 Asia/Taipei (UTC+08:00)｜彩排基準保留讀回

只新增 F12 基準保留欄候選，以同案伺服器授權、原始帳戶 GUID 及同一子 Create 讀回鎖定保留。合成檢查涵蓋額外標記、錯 GUID、錯清冊用途、缺欄，以及保留教會拒絕清理時零 CAS／LINE／刪除，同名其他帳戶仍可精確清理。外掛 297 通過，部署器 4,330 通過／44 略過，兩者零失敗，完整 TRX 雜湊見 F12 持久層接點報告。受控一般更新否決、權限、正式註冊及實際資料仍待驗證。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:41 Asia/Taipei (UTC+08:00)｜F12 核准原案獨立讀取

伺服器回合清冊與同一 SDK 原案列互證後，才交付最小建戶投影。16 項負例核對錯回合在 SDK 入場前停止，原案陳舊或不明查詢在首寫前停止，原保留、旗標及鄰教會不變。外掛完整 313／313，零失敗與略過，回執及雜湊見 F12 持久層接點報告。正式持久清冊與原核驗證據、有效權限和實機父交易仍待。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:50 Asia/Taipei (UTC+08:00)｜F12 原案核驗來源補齊

同次 SDK 讀回原案 `new_verifychecklist`，在父交易首寫前檢查三項各自的核驗稽核，錯誤固定拒絕，原始 JSON／操作者身分不回傳。紅測 13 項重現缺口，外掛 Release 326／326，零失敗與略過。封存 metadata 只證明欄位形狀。測試與回執見 `wp-reports/GS2-C-CX034-F12-第一輪持久層接點.md`。持久回合授權、執行身分、時鐘、有效權限與實機仍待。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:55 Asia/Taipei (UTC+08:00)｜F12 保留欄清理範圍

線 A 測試起始清理及壓力彩排終結清理均讀同一正式帳戶的基準保留欄；有值先拒絕，保留 CAS、清冊核對及刪除皆為零。外掛 Release 328／328。發布欄位、一般更新守門與真實回合仍待，外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:11 Asia/Taipei (UTC+08:00)｜F12 持久回合授權

WhoAmI 與唯一回合讀回均在父交易首寫前驗證。外掛 Release 348／348，結構定向 9／9，含封存同組織重播，兩者零失敗與略過。新增清冊尚無 Published 回執，正式執行權限、註冊、時鐘及回收證據待補。STOP-002 維持停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。TRX 與雜湊見 wp-reports/GS2-C-CX034-F12-第一輪持久層接點.md。

## 2026-12-12 23:16 Asia/Taipei (UTC+08:00)｜F12 帳戶保留欄 Update 守門

專屬 net462 入口在同一同步事務拒絕明示空值、直接覆寫或同值的一般 Update；正常沒有送保留欄時原樣交還。外掛 Release 366／366，方案清單／配置與文件守門通過。尚無部署包、步驟註冊或實機。STOP-002 維持停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:22 Asia/Taipei (UTC+08:00)｜F12 同交易子 Create

專屬組件以當次 SDK 讀回父事務原保留與核准原案，驗一案一主鍵及明確欄集合。既有 C-041 不送專用欄時不取得 SDK。外掛 Release 381／381，文件 3,381 檔零失敗。F3、C-019 既有公開面及 F12 新組件歸屬已測。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:26 Asia/Taipei (UTC+08:00)｜F12 專屬組件驗收入口

定向 12／12，測試涵蓋專屬組件與同資料版本、守門型別錯父鍵、共享正式主鍵及取消。LiveGS2 唯讀案例僅列舉確認選取；STOP-002 仍停寫及共享整合。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:35 Asia/Taipei (UTC+08:00)｜F12 影子代碼 Update 守門

同步 account Update 守門也拒絕以直接更新覆寫、重送原值、明示 null 或大小寫別名改動 new_f12protectedcode。既有一般更新與 F12 確認只寫 new_istesttenant 的 CAS 維持原流程。步驟若配置欄位篩選，須包含保留識別及影子代碼。三個故障案例修改前皆未被拒絕，修改後全外掛專案 Release 385／385，零失敗、零略過；文件 3,381 檔零失敗。六個實機證據閘門仍未執行。STOP-002 維持停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:38 Asia/Taipei (UTC+08:00)｜goodshepherd20 合批環境標記

goodshepherd20 合批套用的環境標記固定在 C:/ProgramData/SpeechMessage/lanes/gs2/test-env-d365.lock。以專用暫存檔在該目錄驗證建立、flush 與關閉後移除；未建立實際操作鎖。測試驗證有效租約期間排除競爭寫入，關閉或拒絕後可立即重新獨占開啟。機器組織寫鎖與正式組織逐張程序沿既有契約。合批定向 40／40、文件 3,381 檔零失敗。STOP-002 期間僅離線。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:51 Asia/Taipei (UTC+08:00)｜F12 同步守門的首寫前查證

F12 父註冊在核對組織及部署者後，首寫前向同一 SDK 租約查回專屬組件的兩個型別、各自的 SDK 訊息、account filter 及唯一啟用步驟。核對同步 stage 20、伺服器執行、無指定代理身分，以及 Update 涵蓋保留識別與影子代碼。步驟缺漏、重複、不完整、錯組件或縮窄 Update 欄位等故障皆零新增。成功時保全當次觀察 ID、組件 ID、已核准雜湊及步驟正式識別。

F12Parent 定向 51／51，文件 3,382 檔零失敗。已核准雜湊取自既有預檢，本次未重新讀取現場組件內容。封存資料與合成 SDK 的離線結果無法證明實機註冊、專用權限、父子交易回滾或時鐘來源。六個仍需實機的證據閘門維持原待驗狀態。STOP-002 維持停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 23:56 Asia/Taipei (UTC+08:00)｜F12 同租約重驗現行組件

F12 父註冊在首寫前沿固定名稱找唯一組件，再按核定正式 ID 及同一資料版本讀回組件內容，核對 SHA-256、父型別正式主鍵與兩個 account 同步步驟。換包、內容格式錯誤、超過上限、世代漂移及父型別不符皆在 SDK Create 前拒絕。雜湊只使用不超過 4 MiB 的本次暫存，離開時清除。

F12Parent 51／51、組件讀回 12／12、文件 3,382 檔零失敗。外部雙模型審查因供應商額度不足未完成。STOP-002 仍停寫與暫停共享整合。本輪是合成 SDK 與封存資料重播；尚無新 goodshepherd20 讀回、簽署與正式發佈證據，六個實機證據閘門仍待。

2026-12-14 21:01 Asia/Taipei (UTC+08:00) goodshepherd20 三個測試帳號跨兩份清冊逐一比對 systemuserid，均啟用、互異、直接角色與有效權限均為零，均非部署者。名稱含 F12 的 18 項權限全屬三張業務表的資料操作。專用 ExecutePrivilege 尚待確認。未指派角色、未註冊，兩次用後均釋放操作鎖。 離線 8／8。D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-inventory-2055\tests_net10.0_20261214205812.trx。外部雙模型審查因供應商額度不足未完成。

2026-12-14 21:38 Asia/Taipei (UTC+08:00)｜G3-0 goodshepherd20 LiveGS2 46／46。22 表缺範圍拒絕、20 鍵拒重、競爭、精確清理與兩項結構均通過。場地鎖獨立組件僅新增組件、型別及同步 Create PreValidation 步驟，verify 回零。 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\g30-venue-2137\tests_net10.0_20261214213848.trx。外部雙模型審查因供應商額度不足未完成。

2026-12-14 22:01 Asia/Taipei (UTC+08:00)｜F12 V2 入口、執行期檢查與註冊回收離線通過。外部雙模型審查因供應商額度不足未完成。專用權限與獨立驗收清冊尚未接通，禁止啟用。
D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/f12-v2-2153/tests_net48_20261214215422.trx 292／292
D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/c-guard-1214-v22156/tests_net10.0_20261214215709.trx 13／13
D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/plugins/f12/Release/net462/SpeechMessage.Dynamics.F12.Plugins.dll SHA-256 114C35346310C1D62C9099954F8AB8E92CDFDCB766D9CAA4AD1BE516CEBD1E8A，sn -vf 成功，尚未部署。

2026-12-14 22:25 Asia/Taipei (UTC+08:00)｜部署工具後段本機失敗診斷改為有界遮罩回執。局部定向 2／2。
D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/apply-local-fault-2225/tests_net10.0_20261214222437.trx
外部雙模型審查因供應商額度不足未完成。

2026-12-14 22:58 Asia/Taipei (UTC+08:00)｜F12 封裝 66／66，外掛 294／294，部署 149／149。CR-A-016 已讀回，G4-4 已交接待核定平台配對，G3-0 46／46。三個測試主體確認零權限。續辦 F12 專用權限、主動作身分分離、獨立時鐘和清理清冊，首次註冊六項實機證據待驗。外部雙模型審查因供應商額度不足未完成。
D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/wp-reports/GS2-C-請假試用合批與F12前置-20261214.md
