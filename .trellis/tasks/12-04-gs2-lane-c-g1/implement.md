# 執行計畫

## 0. 規劃與基線

- [x] 確認線 A「開工完成」、`gs2/lane-c` 分支、乾淨工作樹及鎖規範。
- [x] 檢查 G1-0b、G1-8、G2-0 需要的既有 schema、部署 loader、SDK helper、LiveGS2 基底與測試模式。
- [ ] 取得 Gemini 與 Claude 雙模型分析，記錄 runner summary；首次 runner 的兩次重試皆無可用輸出，待後端恢復後以同一 prompt 重跑。
- [x] 以 `export-metadata` 與 `verify` 建立三個核准測試組織的唯讀基線。

## 1. G1-0b

- [x] FS 交接實機通過，C-025 正規化、單一實體發布與前後雜湊見 G1-0b 報告。
- [x] 實作 deterministic FormXml manifest/generator/new-entity 部署限制與單元測試；離線 schema／UI測試通過，尚未取得 D365 實機讀回。若時間盒觸發，依核定可延後項第 9 項切換白名單 `ui-import`，留決策紀錄。
- [x] 新增 G1 平台與好牧人 schema、八個 G1 views、八份新實體 forms manifest 與受限 typed view conditions；schema／UI離線測試通過，CR-A-001 未決欄位未納入。
- [x] 第一批已完成 `goodshepherd20` 的只新增套用及唯讀 SDK verify=0，並通知線 A、B。依 2026-12-04 使用者範圍調整，G1-0b 驗收及第二批限 `goodshepherd20`。construction 部分套用與 130 個剩餘項保留證據，construction／association 平台同步延至各產品開工前。
- [x] 依 C-037 及使用者 12 月 5 日維護證據解除 goodshepherd20 停寫。第二批當次匯出、只新增規劃、三鍵 Active 及獨立 SDK 複驗均已交接。construction／association 延後。
- [ ] 執行 G1-0b LiveGS2、唯一鍵拒重、lookup 必填、檢視表／表單雜湊、測試教會精確清理、前後匯出比較。
- [x] G1-0b 報告、D365 變更紀錄、90 及線 C 進度已隨合併更新。外部安全審查列為待補。

## 2. G1-8

- [ ] 檢查 G1-0a LaneC 組合入口、已合併 G1-0b 結構與現有 CSV／匯入／D365 交易 API。
- [ ] 先寫測試骨架，再實作驗證、預覽、交易 writer、摘要、端點與通知；嚴守 2 MB、每批 1,000 列、原檔不留存與教會隔離。
- [ ] 執行計畫六項測試、隔離／穩定 ID／併發與資源釋放測試。
- [x] G1-8 已實機匯入 20 筆範本會友，讀回、同檔重送、精確清理並確認零殘留。F5 測試站通知與手機待補。
- [x] G1-8 已更新報告、90 與進度，依鎖合併。

## 3. G2-0

- [x] 匯出並檢查 `goodshepherd20` 既有 metadata，依實際現況合併 G2 schema，不重建已存在欄位。
- [x] 唯讀統計預定替代鍵衝突及空值。六表精確補空 156 筆，補後盤點零空值、零衝突。
- [x] 建立 phase 10 schema／六個 view 與 LegacyKeyBackfill 單元、實機讀回測試。
- [x] 以 SDK 確認六先行欄的已發布、未發布純值一致，實測序號重現拒絕後修正，保留原功能值及未知節點的拒絕測試。
- [x] 核對既有表其餘新欄、衍生名稱欄、雙端關聯及鍵的發布前服務端預設，以 G1 實際唯讀投影建立 phase 10 離線回歸證據。
- [x] 執行部署工具 plan（僅新增）／apply／verify／LiveGS2／前後匯出差異。goodshepherd20 LiveGS2 17／17，九鍵 Active，六檢視，操作鎖已釋放。
- [x] G2-0 已更新報告、D365 變更紀錄、90 與進度，並以本地全方案驗證持鎖合併 b4236d316。

## 4. M2 彩排準備與階段結案

- [ ] 確認 G1 全線合併及稽核清單無未處理要停／必修。線 A、B 仍有 G1 套件未合併。
- [ ] 部署整合分支 HEAD；完成 UI、平台資料庫與前版部署包備份。
- [ ] 以 F12 建立尚未使用的測試教會代碼，依 C-006 以 G1-8 匯入範本會友、以 G1-6 牧養節點服務建立必要小組，M2 不載入課程；腳本記錄精確清理與基線讀回。
- [ ] 取得並記錄佇列、Hangfire、宮格、alias、名額、連線與 D365 測試教會資料基線。
- [ ] 撰寫 M2 彩排腳本與通知，更新 90 及進度資料。
- [ ] 寫入 `lane-C.md`「狀態：階段完成（G1）」並完成終檢。

## 驗證命令與證據

- `dotnet test SpeechMessage.Dynamics.Deployment.Tests -c Release --filter "Category=LiveGS2&Kind=D365Readback&WP=<包>"`
- `Schema_Verify_NoDrift`、`Schema_AddOnly_BeforeAfterExport` 及 01C 各包具名測試。
- `python tools/RepoQuality/check_file_documentation.py`
- 對本次修改的 C# 檔案做 UTF-8 無 BOM、全 CRLF、末尾 CRLF 位元組檢查。
- 02 §4 列出的建置、測試、隔離、編碼與外部審查閘門。

## 風險與停止條件

- D365 plan 含修改／刪除或目標組織超出核准清單：停止，勿 apply。
- metadata verify 發現既有漂移：依 01C 每日漂移規則記錄並停止寫入。
- D365 衝突／鍵狀態未 Active、跨教會隔離失敗、資料部分發布或資源未回基線：該包不得合併。
- 任何申請資料欄位尚未核准：不得以推測型別加入 schema。

2026-12-05 15:59 Asia/Taipei (UTC+08:00)｜整合候選 3be479f5409c4afc711bf75f4209018af37bf886，以 a5c71673a9302cd0426cf4f30deaad6f87f67eb0 為整合基底。Release 0 錯誤、68 警告；全方案串行 32 組、12,853 項通過、0 失敗、0 略過。檔案說明 2,719 檔、編碼 27 檔及方案清單通過。測試回執 SHA-256 7E9B42B7B3C0DF6D489A48A016369D199B20D069607698E8BB05EA55EAA7980F，證據 C:/ProgramData/SpeechMessage/evidence/gs2/G2-0/integration-cx-20261205-153349。線 C 清冊、進度及報告僅文字更新，另執行進度頁 28 項及兩頁瀏覽器渲染。外部雙模型審查因供應商額度不足未完成。外部安全審查與最終驗收待補。

2026-12-05 16:07 Asia/Taipei (UTC+08:00)｜以已合併的 b4236d316 接回牧養清理及資源比較候選，保留線 A／B／C 合成教會代碼、g201 小組長及 CX-008 的單一管理角色授權。F12 定向 296／296，部署套件離線 3,606／3,606，基線比較器 6／6。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/offline-20261205-160315；部署套件 SHA-256 C2F674DD830D6CEFF409AC71E5AA34C55606280820729F8B969868DE31B55F99，資源比較器 SHA-256 FFD6DCBF9A1BC8D16C4976179003CDFA93794BD43043EDCBDB36E2300474DCF5。 M2 準備仍依 03 §6。外部雙模型審查因供應商額度不足未完成。

2026-12-05 17:45 Asia/Taipei (UTC+08:00)｜核對精確 M2 候選 c964c7056430d58bd291944840142d3969274ed2，基底 b4236d316209474392538b82d999e3a855dd4fa7。Release 0 錯誤、68 警告，32 組 12,859 項通過，0 失敗、0 略過。檔案說明 2,722 檔、編碼 8 檔、方案清單通過。測試 SHA-256 50277D2FF36466B29E04AFF7C9992DDCDAFA3F5CFE044DF2FA54706286A75EA9，完整回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-20261205-161921。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:56 Asia/Taipei (UTC+08:00)｜整合候選 4cc875f71dfe2d84141809a6684ee54d6934e456 的 Release 建置零錯誤、68 警告。首輪平行測試有四個排程案例在本機 LocalDB pre-login 握手逾時，回執 SHA-256 39CE7483F0E411126668E0CF43CC2ADE5F7C96EFFC12289A7FA4B6272C848D36。排程套件單獨複驗 61／61，SHA-256 BCB77BBCA4691B6E69FAF5475AE645D9BE14C99491B29D6C293409B360604C86。相同候選以原離線篩選串行重跑，32 組 12863 項全數通過，零失敗及略過，回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/integration-cx007-serial-20261205-184245，測試 SHA-256 A3CB32A4A036F6292AAA1DF1A2FB53010B6F3891F85B2E55B4F16482C0AF14CD。部署定向 42／42、F7 檔案生命週期 6／6，原設定模式乾跑回驗 D365APP01 及 9443，遠端狀態為 Pending。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-preserve-deployment/dry-run-20261205-185254。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:56 Asia/Taipei (UTC+08:00)｜M2 取樣複核。合成程序在 listener 加入前已保留 1，listener 累計 0，排空後 listener 累計 -1、程序即時快照為 0。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/observability/meter-listener-20261205-184957/result.log，SHA-256 063F1FDC663577CF5DFFA68ED8F4705A2DF498ED47E050D3CF79985AB9C0D26D。現行 F11 收據的 HostStopped 只證明停機排空。GS2-C-M2-F11-SAMPLE-001 記錄運作中絕對值取樣缺項，實機仍待 03 §6 前置。


## 2026-12-08 第一輪連續續作

- [x] 對線 B phase 11／12 必要清冊比對封存 SDK 讀回：13 個實體、90 個欄位、12 把 Active 鍵；明確標示為離線對照而非本日新讀回。
- [x] 執行方案篩選守門合成測試 3／3，及 G5-1 `Gs2StressOffline` 定向測試 4／4。
- [x] G5-2 count-only 範圍由 53 列擴充至含 phase 13 問卷三表；新增匿名答案與具名舉手的已發布 Lookup 路徑測試、唯一根教會前置測試及多型／缺欄拒絕測試，原 12 個未核驗路徑保持未核驗。
- [x] G5-2 query-shape 定向測試 18／18 通過；SDK 唯讀入口已持鎖嘗試一次，於 goodshepherd20 服務端點連線逾時，尚未送出 SDK 查詢，TRX 已保存。線 C 不重試連線，將 D365 新鮮讀回列第二輪。
- [x] M4 可執行離線向量在本候選重跑：Core net10.0 1／1、Core net48 1／1、Web net10.0 1／1；同一原請假案經實際 F4／F9 的權威完整時間軸缺項已列第二輪。
- [x] M5 D1／D5／D8／D11／D12 假時鐘帳期回放在本候選重跑：Core net10.0 5／5、Core net48 5／5；測試站正式帳務資料端及同輪資源仍列第二輪待補。
- [x] G4-3／G4-4 依 05 §2 結案為自動測試通過（實機待補）；T01 權威用量、F8／排程與同世代營運數字列 R2-C-031。
- [x] M6 第一輪模擬：M2–M5 同版 357／357、phase 13 重播零新增、G5-1 Gs2StressOffline 5／5 及步驟 4／5 離線回執已齊，無未修阻擋缺陷；90／進度資料結果記「待判定」。L2／L3、逐鍵同輪清場及權威資源基線列 R2-C-028。
- [x] 建立並執行具名彩排入口 `Rehearsal_M2ToM5_AllSimulatedStepsPass`：M2 2／2、M3 2／2、M4 Core 1／1＋Web 1／1、M5 Core 26／26＋Web 30／30，總計 62／62、零失敗、零略過。六份 TRX 與 SHA-256 見 M6 彩排報告。
- [x] 方案篩選實際 VSTest 入口守門 3／3 通過；缺漏、額外 OR 與 runsettings 覆寫均拒絕，核定離線及單包 LiveGS2 模式接受。
- [x] 設定 `GS2_TEST_DB=GS2_LaneC_Test`、`EINVOICE_TEST_DB=EInvoice_Audit_Test` 並啟動本機 MSSQLLocalDB 後，在本候選完成 Release 建置及全方案核定篩選串行測試：27 個 TRX、13,085 通過、0 失敗、0 略過；詳細結果與逐檔雜湊另附報告。
- [x] 以遠端整合 HEAD `f16b800fc81d99d01d3b6619987700454ebbdc9d` 重基後執行 02 §4 全方案守門；G5-2 變更提交 `ba6acbf7f213487d5ad514089b3a0f4f563de7d5` 已依 02 §5.2 快轉合併與推送，整合本機及遠端 SHA 均為 `ba6acbf7f213487d5ad514089b3a0f4f563de7d5`。線 C 遠端分支原有 `728732b099b871ec055591a511fc78f6ade9c9d1` 已在此候選歷史中。
- [x] G5-1 定向 Release 5／5、篩選守門 3／3；M2–M5 離線彩排 62／62；M6 第一輪模擬完成，彩排結果仍依規則記「待判定」。L2／L3 與權威同輪資料已列 R2-C-028、030、031。`lane-C.md`、90、進度資料與結案彙整仍待本輪合併核對。

## CX-037 復工守門

- [x] 以合成方案測試實際 VSTest 入口。02 §4 七項排除逐項缺漏、整串遺漏、額外 OR 與實機選擇覆寫都應在任何 testhost 啟動前失敗。保留 02 §4 明列的 LiveGS2 單包模式與兩組 LocalDB。
- [x] 讓固定指向已退出範圍組織的 P7、P8、PaymentsLive 直接選取也在資源初始化前失敗，離線核對拒絕與無後續動作。
- [x] 完成受限本機測試、依同候選樹跑全方案守門並逐份讀回 TRX，復工後依 02 §5／§7 辦理各包。
- [x] 回寫原協助單、CX-037 與決策紀錄，第二輪列維運唯讀對帳與 03 §2 稽核書面版。

2026-12-09 00:33 Asia/Taipei (UTC+08:00)｜復核 CX-037 復工守門項目。`python -m unittest tools.RepoQuality.Tests.test_solution_test_filter` 重跑 3／3 通過。舊 P7／P8 `LiveOwner`、奉獻 `P8Live` 入口與 `PaymentsLive` `LiveFixture.CreateAsync` 均在設定、HTTP／SDK 資源與秘密讀取前以 `GS2TEST002` 拒絕。合併前同版 Release 回執位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-final-rebased-20261208-1605/`，一般 32 TRX 合計 15,927，執行／通過 15,885，失敗 0；摘要分類 42 項未執行，不計通過。封存輸入回放 32 TRX 為 15,978 總計、15,972 通過、6 項 F12 閘門略過。協助單、CX-037 採用紀錄、決策紀錄及 R2-C-027 均已核對；LINE／永豐及維運平台端紀錄仍未知，列第二輪。
