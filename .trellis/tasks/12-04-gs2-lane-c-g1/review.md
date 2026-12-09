# 線 C 第一輪本地檢查記錄

2026-12-06 23:57 Asia/Taipei (UTC+08:00)

- 隔離候選 c004298cda0843bc0b305e297aefaae8bb35c9e：Release build exit 0；32 個 TRX 共 15,477 passed、0 failed、0 skipped。原始結果與逐檔雜湊彙總位於 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g45-4c9-final-20261206-2334/summary.json，SHA-256 D948779787B6EEAE93F908B78E1C2EAD46F7F73CFEAF8CA466EF54B2807318F4。
- 本檢查只核對隔離候選與本地 TRX，未審查 gs2-lane-c 尚未套用的程式差異，也未做 D365 結構讀回。
- 外部雙模型審查因供應商額度不足未完成，未標記為雙模型通過。
- 待在指定 gs2-lane-c 工作樹以 TDD 實作並驗證 phase 11 的證據綁定續作安全邊界，再在同一線 C SHA 重跑全方案與文件／編碼守門。

## G1 與 M2 複核

2026-12-07 07:56 Asia/Taipei (UTC+08:00)｜以遠端整合 `4c9af2b3d211d5a0a9dcb8bc28a449cbcf521033` 核對 G1 三包結案提交 `ad379824b584eb751b175a7bce55ac7dde95d7d4` 與 M2 模擬報告提交 `e3682419fa3f9e9aac0ec16740bf9601f47e8178` 均在整合歷史。三包報告、D365 變更紀錄、90 與線 C 進度資料均已登錄。本輪 goodshepherd20 已發布 `9-trial-stage`、`10` 唯讀 verify 均回 0，測試站公開 Readiness 回 HTTP 200。回執目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912`。會友範本 SHA-256 `76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF` 與核定值一致，進度頁守門 28／28。

原 03 §6 的實機備料仍缺同輪平台備份與驗證回執、甲乙測試教會歷史覆蓋、F12 父交易的已發布讀回，以及同部署首寫前可核的 F11／Hangfire／LINE／D365 資源基線。沿原清冊 R2-C-009、012–018、021 追蹤。M2 第一輪模擬已記「待判定」，當輪正式會友／小組尚未載入。外部雙模型審查因供應商額度不足未完成。

2026-12-07 08:09 Asia/Taipei (UTC+08:00)｜08:01 持環境鎖唯讀測試 1／1。goodshepherd20 的五個 F12 父 Action 與舊建戶別名登錄各 0 筆。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/f12-registration-capability.json`，SHA-256 `C69B86D342B8DB2683803479D2ED8A86F3F0041B0DDA540D87BE9E03D6BCA165`。08:08 的 UI 匯出首輪因原目的地已存在而回 1。改在同工作樹的隔離輸出目錄後成功，原版控 UI 檔案保留。三份 XML 逐檔雜湊及 ZIP 內文均已核對。封存 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912/ui-solution-export.zip`，SHA-256 `97BD2A4E2C63E96E520857A5A85470632120C28AB4A4C3DFCB37A06C60DC0647`。匯出回執 SHA-256 `3BB83D4EBD595035F6FC59DDB120656BF4225743C33288EBF34623F3C489E34D`。本次僅為前置快照，正式彩排首寫前仍須取同輪 UI 匯出與其餘基線。

2026-12-07 10:26 Asia/Taipei (UTC+08:00)｜goodshepherd20 的 CX-034／F12 持鎖只讀 `9-f12-readonly`：plan 回 0，86 項均為建立或納入，包含兩張新表、35 欄、5 個鍵及 44 個納入操作。已發布 verify 回 1，父 Action 登錄各零筆。計畫 SHA-256 `0A2F48A8941553BD139F462CFE942A8B5173A61634C0E66E8E91A420544A772B`，回執 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/g1-closeout-audit-20261207-074912`。後續用同一 D365 身分證明父 Action、權威時鐘、職權及逐鍵回收；M2 保留實機待備料。外部雙模型審查因供應商額度不足未完成。

2026-12-07 16:10 Asia/Taipei (UTC+08:00)｜G5-4 復工：線 C 一筆切換前失敗記錄已原樣封存，ACL 與 SHA-256 讀回相同。下一次套用通過 Prepare，於切換前因 Development JSON 的公開圖片兩鍵順序不同遭完整指紋拒絕。原站與集區 Started，ready=200。離線重現 46／47，固定為原站已讀回順序後 47／47，生成設定 SHA-256 07383171D5685A15AC10CE6350D2FF94E0A281716D31B43522EC503A39CADCE4 等於已安裝設定。保留完整指紋拒絕、原組態及回復路徑。外部雙模型審查因供應商額度不足未完成。

2026-12-07 17:36 Asia/Taipei (UTC+08:00)｜G3 已確認三個七值選項與三種非 Contact 查閱完整重播，依原方案清單處理 22 個查閱和三個七值欄。保留正式主欄長度、雙端關聯、舊欄不漂移、配置的標籤與值及未知節點拒絕。G3-0 尚待新建八值欄的新鮮伺服器預設。new_calendarevent.new_eventtype 與 new_servicerole.new_category 維持首寫拒絕；歷史八值的 DefaultFormValue=-1、IntroducedVersion=1.0 與同複本的七值新欄不同。CX-034 正式欄兼容修正、G3、原回放及 F12 相關回歸 216／216，外部雙模型審查因供應商額度不足未完成。TRX SHA-256 06B6052204B32D6AC191883F8A38E7334E5E7219DB02523B5FA516F9E36CA035。 [定向回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/phase11-f12/focused.trx>)

2026-12-07 18:26 Asia/Taipei (UTC+08:00)｜phase 11 行事曆八值欄定向 Release 58／58，零失敗、零略過。釘選原十六份 DateOnly 原件重算 371 筆，再以合成正式回應分別模擬兩次回應後取消，驗證兩筆各只送一次、讀回漂移及缺回應停止、合成方案根覆蓋後剩 366 筆。新版驗證核對三組原計畫 LCID 1028 標籤、Virtual 衍生欄及兩個 SDK 來源。尚缺現場首寫、職分類別同版參照及依新回執接續部署。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g3-calendar-integrated-v5/calendar.trx，SHA-256 474BC6622057395F8AC5834E3AB41D6F8ACC62935817F15252C590053187B26C。

2026-12-07 22:37 Asia/Taipei (UTC+08:00)｜G5 版本 d95b1cd0366e04532083858ae009e950773ec829 已整合，全方案 15,811／15,811、32 組、原十案零執行。SDK 寫前匯出在初始化連線回 1，原件保留。外部雙模型審查因供應商額度不足未完成。 [全方案回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g5-exact-release-20261207-215948/verification.json>)

2026-12-08 02:24 Asia/Taipei (UTC+08:00)｜M2 只讀 SDK 連通，UI 匯出與 CX-034 組件回執齊。G5-0 唯一首批在通訊異常後保留兩張新表外殼，已發布獨立驗證為 1，剩餘 41 項為原只新增計畫子集。首批標記完整保留，展開續作守門前只讀。外部雙模型審查因供應商額度不足未完成。[M2 採證](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/sdk-preparation-20261208-021156/sdk-preparation.json>)（SHA-256 241CC0C915F8E2FD88080D28B404BD2DE464D12C54E27237369CC7F66CD2EC8A）、[G5 只讀回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-partial-readonly-20261208-022415/verification.json>)（SHA-256 08381DE0206039590F04002EB0DEBBA1A61F2AF9CADD6BB78C93BBE47CF0FA5F）。

2026-12-08 02:48 Asia/Taipei (UTC+08:00)｜G5-0 已取得兩張表的雙來源 SDK 正式身分、完整 wire、同輪 UI 與剩餘 41 項順序。定向 94／94，具名測試 1／1 僅做讀回。續作套用端尚未接線。外部雙模型審查因供應商額度不足未完成。[同輪回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-dual-readback-20261208-024715/verification.json>)（SHA-256 DE552D211FD85F4B01D1DA4BDDA112968BD4D0473C1BA872F2E2CC051C969519）。

2026-12-08 03:14 Asia/Taipei (UTC+08:00)｜G5-0 中斷續作已接上獨立入口。重驗同輪已發布與工作版、兩張外殼及 20 個原生 UI，原始 account／contact 完整資料另驗寫前固定指紋。續作使用新的不可覆寫標記，保留原兩個 Core 根，寫後完整差分仍對初次之前。定向 Release 106／106，零失敗、零略過。前一輪全方案未帶 42 項所需離線原件，且來源進入續作修改，未作合併依據。新版全方案讀入既有原件重驗。外部雙模型審查因供應商額度不足未完成。

2026-12-08 03:39 Asia/Taipei (UTC+08:00)｜goodshepherd20 phase 13 只新增續作，原剩餘 41 項只送一次。獨立 SDK verify=0，具名 LiveGS2 4／4。三表、19 個核定欄、三把 Active 替代鍵及三公用檢視，匿名答案無 Contact，十階段重播零變更。外部雙模型審查因供應商額度不足未完成，列第二輪。 [套用與獨立讀回](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-resume-20261208-033521/phase13-resume-receipt.json>)（SHA-256 E45C1A00E45EACAE30364DFAA631C85B1BE047E676F158078831169F545BD624）。[整合版全方案](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/phase13-resume-gate-3ff22693e/verified-selection-and-outcomes.json>)（SHA-256 18461CEDA6A31E1D1B9E540EA778812B0BCD0D83058DEBC26ABC10F6BBB76406）。

2026-12-08 03:56 Asia/Taipei (UTC+08:00)｜線 C 完成 G5-2 核定測試組織的分表唯讀交接，53 項中根教會數 1、39 張直連業務表與 1 張場地時格間接歸屬表均為 0，12 張仍缺核定教會路徑。兩輪相向計數與兩份已發布指紋一致。SDK 具名 1／1、合成 11／11，最新同版 Release 32 組 15,860 項通過。外部雙模型審查因供應商額度不足未完成。 [原具名回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/g52-readonly-counts-20261208-035613/g52-test-church-counts.json>)（SHA-256 F4A6E52E279C3E0AD5691BE713C540DD3EDD41D2BB96A8CDBFA870DCDF2FAD9C）。

2026-12-08 06:07 Asia/Taipei (UTC+08:00)

- 本地品質檢查：32 份 Release TRX 共 15,868／15,868 通過，零失敗、零略過。進度頁測試 28／28 通過，git diff --check 通過。
- F11 產品 Hosting 合成程序的保留與排空 CSV 已由既有 compare_m2_baseline.py 讀回，兩項 gauge 分別為 3／2 與 0／0。此為產品組件合成程序證據，不等同 GoodShepherd2Test IIS worker 的正式同輪基線。
- 整合工作樹唯讀核對為乾淨，本機與遠端同 952ee96a0ed2831c881fb52759a3e98e446bad19，第二輪評估稿不在工作樹。
- 外部雙模型審查因供應商額度不足未完成，未標記為已通過的雙模型審查。正式 F11、維運備份、F12 歷史、M2 首寫與第一輪終點仍未完成。

## 2026-12-08 G5-2、M4、M5 續作本地檢查

2026-12-08 08:52 Asia/Taipei (UTC+08:00)

- `G52CountScopeTests` 18／18 通過，包含三問卷表已發布 Lookup 查詢形狀、匿名答案不連 Contact、舉手直接及原問卷雙路徑、缺欄／多型拒絕與根測試教會恰好唯一。
- G5-2 SDK 只讀測試使用 `goodshepherd20` 與專用 readback 開關，持有後釋放 `test-env-d365.lock`。連線在 metadata 及業務查詢前逾時，沒有 count 回執或 D365 寫入。TRX SHA-256 `B59B6B05EFBBAD4340F6A45667DC53A467654F5546DDDD349D5E0B94860F8DBC`。
- M4 Core net10.0 1／1、Core net48 1／1、Web net10.0 1／1；M5 同帳期 D1–D12 Core net10.0 5／5、net48 5／5。各框架 TRX 及 SHA-256 記於 M4／M5 報告。
- 外部雙模型審查因供應商額度不足未完成，未標記為雙模型通過。以上是本地檢查，尚非全方案合併前守門或第一輪最終審查。
- 尚待 goodshepherd20 新鮮 G5-2 count-only 讀回、M4 同案 F4／F9 權威時間軸、M5 測試站帳務資料端及同輪資源基線，均已列入第二輪清冊。

## 2026-12-08 本候選合併前全方案本地檢查

2026-12-08 09:41 Asia/Taipei (UTC+08:00)

- 方案篩選實際 VSTest 入口測試 3／3 通過，缺任一核定排除、額外 OR、runsettings 覆寫均在 testhost 前拒絕，核定一般離線與單包 LiveGS2 模式保留。
- 使用 `GS2_TEST_DB=GS2_LaneC_Test`、`EINVOICE_TEST_DB=EInvoice_Audit_Test`，啟動既有本機 MSSQLLocalDB；Release 建置 exit 0。相同候選以 02 §4 完整排除式和 `-m:1` 串行跑完整方案，27 份 TRX 共 13,085 passed、0 failed、0 skipped，exit 0。首次未預熱 LocalDB 的平行全方案曾有 2 項 pre-login timeout；啟動 LocalDB 後定向重驗 2／2 通過，串行全方案同樣通過。
- 全方案逐項 TRX SHA-256 及原始 log 位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208-0851/solution-release-tests-serial.log`；篩選守門 `python -m unittest tools.RepoQuality.Tests.test_solution_test_filter -v` 3／3。
- 文件說明守門 3,234 檔零失敗；文字編碼守門在全方案前對 9 個變更檔 0 問題，`git diff --check` 通過。外部雙模型審查因供應商額度不足未完成。
- 線 C 遠端分支原有 HEAD `728732b099b871ec055591a511fc78f6ade9c9d1`，不是整合分支 HEAD；整合遠端維持 `f16b800fc81d99d01d3b6619987700454ebbdc9d`。此候選含線 C 提交並以 `-m:1` 在同版整合基底完成合併前全方案檢查，提交 `ba6acbf7f213487d5ad514089b3a0f4f563de7d5` 已快轉推送，整合遠端 SHA 相同。

## 2026-12-08 G4-3／G4-4、M6 第一輪狀態更新

2026-12-08 09:58 Asia/Taipei (UTC+08:00)

- G4-3 與 G4-4 的既有定向驗收、同版整合測試均通過。本候選全方案串行 Release 為 27 TRX、13,085 passed、0 failed、0 skipped；依 05 §2 將狀態記為「自動測試通過（實機待補）」。權威 T01／帳本、測試站 F8／排程與同世代畫面讀回列 R2-C-031。
- M6 第一輪模擬回執包含既有 M2–M5 357／357、phase 13 真已發布結構零新增重播、本輪 G5-1 離線壓力 5／5，及既有步驟 4／5 離線向量。M6 在 90 與進度資料保留「待判定」，未宣稱 Pilot 或測試站完整通過。
- G5-1 尚待核對可自行完成的 L2 條件及包結案資料，L3 管理員、T01 與本輪逐鍵資源證據保留 R2-C-028。外部雙模型審查仍未完成。


## 最終全方案閘門

2026-12-08 11:38 Asia/Taipei (UTC+08:00)

- 02 §4 全方案 Release 串行建置與測試 exit 皆為 0。32 份 TRX 合計 15,978 通過、0 失敗、0 略過。十三份條件式封存來源依既有 offline-inputs.json 路徑及摘要逐項核對後，條件式原件回歸均執行，未以略過代替驗收。
- 篩選守門 3／3、文件說明 3,235 檔、進度頁 28／28、變更檔編碼 11 檔均通過。TRX 摘要、逐案 SHA-256 與原始日誌位於 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-final-gate-20261208-1045。
- 外部雙模型審查因供應商額度不足未完成。本紀錄是本地驗證，不代表雙模型審查通過。


## 2026-12-08 12:22 Asia/Taipei (UTC+08:00)｜CX-034／CX-036 狀態補記

- 六個 F12 環境變數證據閘門因環境變數未設定而跳過，不能標成測試通過。手動指定封存檔的 focused replay TRX 不沖抵這六項。
- 無受支援的 F12 apply 入口；權限、核准執行者、權威時鐘與同交易／回滾證據不足，保持 apply 關閉。
- 外部模型分析與審查維持暫停。
- G1-7 唯讀執行於組織驗證連線階段失敗，沒有取得讀回；後續本次狀態更新不再連線 D365。


## 2026-12-09 00:56 Asia/Taipei (UTC+08:00)｜CR-B-011 現行候選複核

- 線 B `Daily.D365VerseReply` 定向測試 11 項中 10 通過、1 失敗。`ExecuteWithChannel_OriginalEventReplayAfterChurchChangeDoesNotCreateSecondReceipt` 未拒絕換教會重播，實際 adapter 按新 tenant 與原 OperationId 查收據，讀不到原列後允許交易。這是阻斷缺陷，候選不可視為通過。
- metadata gate 未驗全部必填欄位 RequiredLevel 或 PrimaryNameAttribute。CR-B-011 也需明確逐欄 requiredness、receipt `new_name` 穩定來源及 Account／Contact cascade 行為。GS-D15 保留期限未知，收據清理維持停用。
- 本地檔案說明守門 3,244 檔、零失敗；外部雙模型審查因供應商額度不足未完成，未標記通過。整合工作樹仍有線 B 未提交差異，且本機落後遠端 17 個提交，未合併。


## 2026-12-09 01:03 Asia/Taipei (UTC+08:00)｜CR-B-011 全域鍵修正複核

- 線 B 將收據鍵改為單欄全組織唯一 `new_operationid`，並改為全域按原 OperationId 讀回、再比對 tenant／Contact／Channel。Dataverse 9.1 on-premises 文件允許單行文字作 Alternate Key，900 bytes、16 欄上限；`String(36)` canonical GUID 候選符合形狀。此為離線候選，不是已發布結構。
- 線 B `FullyQualifiedName~VerseReply` 定向測試 29／29 通過；較窄 `FullyQualifiedName~Daily.D365VerseReply` 15／15 通過，包含原跨教會重播 fail-closed 案例。RequiredLevel 負向案例尚未逐項覆蓋所有必填欄位。
- CR-B-011 仍缺 receipt `new_name` 穩定來源／格式與 Account／Contact relationship cascade 契約。GS-D15 保存期限、重送上限未核定，清理停用。沒有新鮮已發布 metadata，故不批准 schema／正式 DI／LiveGS2。外部雙模型審查因供應商額度不足未完成。

- 2026-12-09 01:15 Asia/Taipei (UTC+08:00)｜線 B 工作樹檔案說明檢查 3,274 檔、零失敗。CR-B-011 三個 adapter／協議檔及三個測試檔均 UTF-8 無 BOM、CRLF、末尾 CRLF。此為文件與編碼檢查，不是 D365 發布或外部審查結果。

- 2026-12-09 01:23 Asia/Taipei (UTC+08:00)｜整合遠端 `84ec2cfd1a6ee12bd7423ec1f67225e4ded932f1` 的祖先檢查確認 G1-0b／G1-8 提交 `da160a16010022a1a7d0f1e3cfbbf4fa37f022f8` 與 G2-0 提交 `3be479f5409c4afc711bf75f4209018af37bf886` 已在遠端。三份報告、D365 變更紀錄、90、線 C 進度 JS、M2 報告及腳本均存在於該遠端樹。M2 模擬已記錄但 90 結果仍為「待判定」；03 §6 正式首寫備料缺項續列 R2-C-009、012、014–018、021。整合工作樹仍髒且落後遠端 17 個提交，本次只讀核對，未合併。
- 2026-12-09 12:36 Asia/Taipei (UTC+08:00)｜線 C 先執行 `python -m unittest tools.RepoQuality.Tests.test_solution_test_filter -v`，3／3 通過；再執行 `dotnet test .\SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore --configuration Release --filter "Category=Gs2StressOffline"`，5／5 通過、零失敗、零略過。TRX SHA-256 `0A43134C9A64DF4052FA159ECF474528CC8951A274DBA0817C8E194F203FC846`，篩選守門輸出 SHA-256 `1E41265E2F31548F5FC83B858EA1493FD7CD54E7C234E7325A582EFE00ECB8AA`。均為離線測試，L2／L3 與同輪權威清理未驗；外部雙模型審查未完成。
- 2026-12-09 13:22 Asia/Taipei (UTC+08:00)｜候選重基整合 HEAD `b7315b7f468f1c65b64bcb0c660f424edfb27143` 後執行完整 02 §4 守門。篩選守門 3／3，Release 建置 0 錯誤／68 警告；全方案 32 TRX、15,982 項，15,940 通過、0 失敗、42 未執行（F12 6、G3 30、G4 5、G5 1）。檔案說明 3,246／0、編碼 25／0、進度頁 28／28、進度 JS 語法通過、方案清單 65 專案且零重複。TRX／log 目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-rebase-d25b349-20261209/`，彙總 SHA-256 `F7EE4BF1007A2C4D14164F63C8718DE49A93430D6D692FE38D1C266AF842CD1F`。42 項未執行不列通過；外部雙模型審查未完成。
