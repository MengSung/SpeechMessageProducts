# GS2 線 C 決策紀錄

| 時間 | 工作包 | 依據 | 決定與驗證 |
|---|---|---|---|
| 2026-12-08 20:26 Asia/Taipei (UTC+08:00) | G5-1／第一輪 | 02 §4／§5.2、05 §4、CX-034／036 | 全方案首跑因未設定核准的 `EINVOICE_TEST_DB` 有 6 個環境設定失敗，不採通過；依固定白名單設 `EInvoice_Audit_Test` 後串行 Release 32 TRX／15,930 項、15,888 通過、0 失敗、42 略過。F12 6、G3 30、G4 5、缺 G4 wire archive 的 G5Answers 1 項皆未計入通過。篩選、文件、編碼、進度頁與方案清單閘門通過。線 C 分支已保全並推送至 `2113fe083`；整合樹含線 B 未提交檔案且落後線 A 三提交，依 02 §8 不碰線 B 內容、不在髒樹合併。外部雙模型審查維持未完成。 |
| 2026-12-08 06:07 Asia/Taipei (UTC+08:00) | M2／第一輪 | 02 §4、05 §4、CX-019 | 候選 b18d4ad04 的同版 Release 32 組 15,868／15,868，零失敗、零略過；整合樹 HEAD／遠端同 952ee96a0ed2831c881fb52759a3e98e446bad19 且乾淨。 F11 合成產品取樣比較器核對保留 3／2、排空 0／0，正式測試站受限取樣能力仍待。 外部雙模型審查因供應商額度不足未完成。回執 SHA-256 70C1D710048C7B3BE21897FE58FAE52C60D21EAB0A5EE0B47723A763EAA5D329。 |
| 2026-12-06 13:21 Asia/Taipei (UTC+08:00) | 第一輪 | GS2-AUD-002／05 §11 | 已讀 05 補充，原樣登錄為必修讀補充。G1-0b、G1-8 與 G2-0 依既有實機與自動證據作第一輪結案，缺件載於第二輪待補-線C.md。 |
| 2026-12-05 22:21 Asia/Taipei (UTC+08:00) | G1-2／G1-3／G1-5／G1-7／M2 | 使用者採用 Codex CX-015～021 | F12、F3 提案須修正，F11 實作 Claude 單模型未見 Critical／High。CX-017 當次匯出與 10 項只新增候選已交接 A、B；F6、C-047、M2 實機保持各自放行條件。詳見 [線 C 交接](GS2-CX015-CX021-線C交接.md)。 |
| 2026-12-05 20:27 Asia/Taipei (UTC+08:00) | G1-0b／圖示 | C-016／C-017，Channel 名額 | 先以獨立部署唯讀入口核對 goodshepherd20 的固定複本、目標實體及未受管理 SpeechMessageCore 方案。三個屬性目前皆空，三個固定 Web 資源都缺；原圖檔已進計畫並逐項保存雜湊。首批 plan SHA-256 BED8D35D9CFCEF0CDA1F14CDFCB44B96DCE4646878B52CDA02DE427AF7333E74，10 項定向測試通過。此回合零 D365 寫入。下一步沿 C-016 白名單驗證只新增三個資源、三個屬性更新及定向發布讀回。 |
| 2026-12-05 20:00 Asia/Taipei (UTC+08:00) | G1-5／G1-6／G1-7 | C-047、CX-008、GS2-C-C047-G201-READBACK-002 | 持 D365 鎖以 SDK 核對 goodshepherd20 原 F12 g201，T01 配發、唯一啟用 admin、啟用的教會級 memberregistration_review Update 皆相符。有效管理員會友指派仍為 0。零 D365 寫入，已放鎖並交 A、B。線 B 沿原清冊交有效指派與同 T01 綁定回執後，線 C 才續辦 C-047 獨立種子。回執 SHA-256 443FDCE68D6508C2EFC57246EA09F8322DC8F947E01CE40552E2A6AF8303B5BB。 |
| 2026-12-05 19:57 Asia/Taipei (UTC+08:00) | G1-4 | CX-007、GS2-C-CX007-WIRE-ACK-001 | 工作站合成檔已驗線 B 實際解析器，3／3。正向接納，雜湊綁定後的位元組變動及誤用 authority 到期時刻皆拒絕。權威窗口自第一把鎖起最多十五分鐘，enable 另用收檔時的未來十五至三十分鐘，站內工作最長十二分鐘。實機待共用 F4 核定、站內候選整合及原組態部署。回執 SHA-256 FB6F7A79644519B4C33B91CF55E8E1E6DBF6E038A74FA7F6B89001A56D09603B。 |
| 2026-12-05 18:12 Asia/Taipei (UTC+08:00) | G1-4／M2 | CX-007、GS2-B-CX007-DEPLOY-001 | 保留設定模式通過 42 項離線測試。現行測試站與本機預設候選公開設定相符，既有 APPDATA 與同站發佈一致。正式使用待整合 HEAD、線 B 站內工作權威鎖及共用 F4 變更核定。 |
| 2026-12-05 17:54 Asia/Taipei (UTC+08:00) | G1-5／G1-7 | CR-A-007、GS2-C-CR-A007-INVENTORY-001 | goodshepherd20 SDK 唯讀核對 1 好牧人教會、1 會友、1 空值、同教會重複與異常皆 0。回執 SHA-256 2ADDDFF4DA2CB843719168F1661943E1022F641D56B405D6723A2E1B22FA8D09。只新增候選及舊資料接續待 GS2-C-CR-A007-CRB003-PLAN-001 核定。 |
| 2026-12-05 17:45 Asia/Taipei (UTC+08:00) | G1-2 | CX-001、GS2-A-CX001-F12-CASES-003 | 三個合成案件識別已收，均唯一且非空。組織、產品及正式帳戶 Lookup 約定一致。受限交接回執 SHA-256 09ACBAD26124F9E487E7EFEA1D439477B211CCCC0C7375747D4E4038A8A181B8。共用入口、案件寫入與正式讀回仍待續。 |
| 2026-12-05 17:45 Asia/Taipei (UTC+08:00) | G1-5／G1-7 | CR-A-007、CR-B-003、GS2-C-G1-7-BINDINVITE-CONTRACT-001 | 保存的已發布匯出證明 Contact 無鍵，邀請表已開稽核及樂觀並行，現有邀請雜湊、稽核事件與角色指派的鍵皆 Active。候選三欄尚未存在。回執 SHA-256 0DE09DDC6F8C1446337E0748EA3C1830234DC0665DA27BDDD61935E6EFC47CC9。 |
| 2026-12-05 17:45 Asia/Taipei (UTC+08:00) | M2 | 03 §6、C-006、GS2-C-M2-F12-HANDOFF-001 | 現行 F12 create 會先建試用 account，無法直接接到步驟 1–3 真正新開通的甲。提出將通過原案、正式帳戶、組織、產品與保留碼檢查的 F12 接點限本輪彩排代碼沿用，或請 A 提供已核定的等價接點。 |
| 2026-12-05 16:08 Asia/Taipei (UTC+08:00) | G1-2 | CX-001、GS2-C-CX001-F12-CR-001 | 缺線 A 本輪正式合成案件與預期關聯。共用入口待審查。離線驗證矩陣以同案雙核准只發一組保留及至多一次旗標 CAS、提交成功後回覆遺失只沿原帳戶讀回、寫前發現既有帳戶則零寫入且清理不觸碰既有列為判定。 |
| 2026-12-05 16:08 Asia/Taipei (UTC+08:00) | G1-3 | CX-003、GS2-C-CX003-F3-CR-001 | 線 A 已交原配發鍵及付款正向讀回。共用入口及獨立新增方案待審查。離線驗證矩陣涵蓋池滿後重按、同意圖雙請求、跨教會並行、付款或原配發不符及成功後回覆遺失。池滿保留原已付款狀態，成功讀回同一續配主鍵及同教會名額，銀行新增訂單維持零。 |
| 2026-12-05 12:45 Asia/Taipei (UTC+08:00) | G1-3 | CX-003、GS2-A-CX003-F3-ORIGINAL-001 | 線 A 已交原配發鍵及付款確認欄。以原付款意圖 GUID 作原配發 correlation，用同一資料列鎖重驗正式教會、產品、已確認狀態、原單和已保存啟用方式。續配結果讀回須含三個原始／續配識別及配發、名額、Channel；依共用變更單審查入口、唯一性與新增部署。 |
| 2026-12-05 12:42 Asia/Taipei (UTC+08:00) | G1-7 | CX-008 方案 A、GS2-B-CX008-G201-HANDOFF-001 | 2026-12-05 12:42 Asia/Taipei (UTC+08:00)｜CX-008 依線 B 清冊，在 goodshepherd20 持鎖核對 g201、T01、唯一啟用 admin 與 Active 四欄權限鍵。部署工具新增一筆 memberregistration_review 教會級 Update，獨立讀回符合一筆、啟用一筆。唯讀回執 SHA-256 6333415D74ACA13AE973E0FD7037B1D937BCEC7AEC8A397761A3F654BC8AFA4A，位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx008-grant-20261205-124207。該角色的同教會有效會友指派仍為 0，已交線 B 接續同 Channel 收件驗證。 |
| 2026-12-05 12:28 Asia/Taipei (UTC+08:00) | G1-7 | 使用者採用 Codex CX-008 方案 A、C-049 | 線 B 尚未交接本輪 G1-7 的 F12 清冊、指定教會正式 ID 與有效管理員角色代碼。協助單原列保持待處理，另列通知回 B。g201 已驗的小組長指派不具管理員資格。在指定教會以有效管理旗標、角色唯一性、權限鍵和正式清冊逐項核對。相符則沿用或只新增教會級 memberregistration_review Update，既有衝突或缺角色回 B。 |
| 2026-12-05 12:28 Asia/Taipei (UTC+08:00) | G1-2 | 使用者採用 Codex CX-001、C-041 | 收到 GS2-A-CX001-F12-HANDOFF。F12 使用 g101–g199 中當下未用的代碼，先以受限清冊記錄原案件 ID 及帳戶不存在的基線，再讓 C-041 建立。只在同組織、產品、正式案件 Lookup、代碼、帳戶 ID 與寫前基線都吻合時，對本次新建帳戶用 RowVersion 條件設定測試旗標並讀回。共用落點及清理順序見 GS2-C-CX001-F12-CR-001；未建立 D365 帳戶或發放保留碼。 |
| 2026-12-05 12:28 Asia/Taipei (UTC+08:00) | G1-3 | 使用者採用 Codex CX-002、CR-A-008 | phase 10 後匯出證明 new_paymentintent 已啟用稽核與樂觀並行，兩鍵 Active，候選欄尚不存在。建議只新增選填、納入稽核的局部單選：100000000 尚未提交、100000001 綁卡提交已保留、100000002 綁卡已確認、100000003 原訂單提交已保留。新增的試用意圖建立時明填 100000000。歷史缺值維持未知，同一意圖及原單以 IfRowVersionMatches 更新並立即讀回，只有取得保留者可送銀行。 |
| 2026-12-05 12:28 Asia/Taipei (UTC+08:00) | G1-3 | 使用者採用 Codex CX-003、C-042 | 收到 GS2-A-CX003-F3-HANDOFF。新增獨立的同步續配請求，由 F3 原資料列交易鎖保護。以產品、同教會、原付款意圖、原配發作業識別查回已核准原單，採資料庫唯一鍵保存一次成功結果。共用落點及拒絕條件見 GS2-C-CX003-F3-CR-001。 |
| 2026-12-04 07:04 Asia/Taipei (UTC+08:00) | G1-0b | C-005，01 §6、02 §7 | F3 精確驗收既有基線，G1 精確驗收 phase 9 新增；增加唯一驗收歸屬測試。這是驗收範圍調整，各自的精確比對及拒絕條件仍適用。 |
| 2026-12-04 07:04 Asia/Taipei (UTC+08:00) | G1-8／M2 | C-006，03 §6、01C G1-8 | 03 §6 用語修正。M2 以 G1-8 載入範本會友，以 G1-6 牧養節點服務建立腳本所需小組。M2 不載入課程。清理須精確刪除本次資料並確認資源回到基線。 |
| 2026-12-04 07:04 Asia/Taipei (UTC+08:00) | G1-0b | C-007，02 §8 | 四份草稿已保全並逐項比對。整合工作樹只清理指定四個路徑，驗證乾淨，已通知線 A。 |
| 2026-12-04 07:58 Asia/Taipei (UTC+08:00) | G1-0b | C-013，01 §6、01C、AGENTS.md | 新增 net462 平台 PreValidation guard；G1 教會業務實體由 phase 9 的新 UserOwned entity、required account lookup 條件衍生。Create 要求非空 account lookup；Update 只允許保留原 account ID；Host 寫入層並須驗證並授權，已通知線 A。Microsoft 文件確認 ApplicationRequired 由應用表單執行，SDK 端需伺服器 Plugin 驗證。離線 Plugin 守門測試 22 項通過。 |
| 2026-12-04 08:20 Asia/Taipei (UTC+08:00) | G1-0b | C-015，02 §7 只新增限制、AGENTS.md 新專案規則 | Claude 不核准更新既有 Platform.Plugins 組件，守門改為獨立 net462 組件並由部署工具新增。部署工具支援第四組件估計超過半天，已提 C-017 並由 C-019 轉使用者；待使用者決定前不做該擴充、不 apply 含 UpdateAssembly 的 plan。PreValidation Update PreImage 與 SDK 實機案例仍待驗。 |
| 2026-12-04 09:40 Asia/Taipei (UTC+08:00) | G1-0b | C-019，C-013／C-015、AGENTS.md 新專案規則 | 使用者核准選項 A；新增獨立 net462 強式簽章組件、部署工具支援第四組件並同一步加入方案，plan 必須只新增且不得含 UpdateAssembly。實作及實機註冊尚未完成。 |
| 2026-12-04 09:30 Asia/Taipei (UTC+08:00) | G1-0b | C-020，AGENTS.md 重複列防範、01 §6 第 4 條 | 核准 CR-B-001；`new_ak_menuset` 使用租戶、Channel、角色與模板版本四欄穩定身份。候選尚未 apply，線 C 只更新本批新增鍵並以歸屬測試精確鎖定四欄。 |
| 2026-12-04 08:45 Asia/Taipei (UTC+08:00) | 圖示 | C-016／C-017，使用者直接指示 | 使用者核定各自訂實體使用功能相符且 16px 可辨識的唯一圖案；先完成 `new_channelslot` 的 SVG、16×16／32×32 PNG 與預覽。現已建立離線候選；既有 Entity 的三個 icon metadata 更新必須獨立成批，排在 G1-0b 讀回之後，尚未執行。 |
| 2026-12-04 21:29 Asia/Taipei (UTC+08:00) | 圖示 | C-016／C-017 | Channel 名額系列原創候選已補齊。new_channelslot 以訊號波及四格表示名額，new_slotallocationlock 以訊號波及掛鎖表示配發互斥，new_slotrequest 以訊號波及加號文件表示名額申請。逐檔核對透明 PNG、16×16／32×32、10 KB 限制與 SVG 的 32×32 畫布；16px 三案皆有獨立圖形。預覽見 GS2-實體圖示預覽.html。D365 Web 資源與三個 icon metadata 屬性的獨立套用及讀回待停寫解除。 |
| 2026-12-04 15:09 Asia/Taipei (UTC+08:00) | G1-0b | C-023／C-025／C-028 | 維持先過 FS。部署工具確認核准 Channel 檢視為唯一原始差異，正規化差異為零，限定單一實體發布後完整 metadata SHA-256 與發布前相同。 |

2026-12-07 12:39 Asia/Taipei (UTC+08:00)｜CX-037 採使用者 12/07 判讀解除停線，先驗 02 §4 啟動守門與舊實機拒絕，再以同版測試恢復寫入與合併。原平台證據保留未知，維運唯讀對帳及 03 §2 書面稽核列 R2-C-027。

2026-12-07 14:56 Asia/Taipei (UTC+08:00)｜CX-038：使用者核定解除三線整合停線。Claude 移出評估稿，SHA-256 EB4A4602AB1B57AA3592F9C1C721BF30EBCBBE4A54A1DA1E2B30602C7229A0FF。持鎖確認本機與遠端同 a74d034feed471eca5c1bb27d09adeb880989724 且 Git 狀態乾淨。評估稿、草稿一律放協作目錄，不放整合工作樹。[乾淨基底回執](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cx038-release-20261207/clean-integration.json>)

2026-12-08 00:17 Asia/Taipei (UTC+08:00)｜G4-3 每日對帳沿 F4 設台北 03:30，先於 G4-4 的 04:00 彙總。只在唯一正式排程、目錄、台北時鐘與對帳埠齊備時顯式啟用；逐 Channel 同日鍵沿既有快照唯一條件。

2026-12-08 01:38 Asia/Taipei (UTC+08:00)｜M2 同版部署首輪因保留上限在 Publish 階段退出。持測試環境鎖只移存線 C 自有的舊部署組到封存目錄，保留原檔與 ACL，核對現役與回復版後再部署。[本機移存回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/site-local-retention-archive.json>)（SHA-256 40C86C26CDE4C3AD5AA4E1BD215CCAB0E4DD7A7ECF852155096E7A8ED5334C92）、[VM 移存回執](<C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/site-remote-retention-archive.json>)（SHA-256 77D35B2228409BECD3AC26B65ACBD39F9B0214215A512981E53919DB0E8F0B1E）。
2026-12-08 07:42 Asia/Taipei (UTC+08:00)｜CX-037 復工後以封存 SDK 讀回離線核對 phase 11／12，13 實體、90 欄位、12 把 Active 鍵均與線 B 必要清冊相符；本次未重新讀回 D365。外部平台對帳維持第二輪。
2026-12-08 08:52 Asia/Taipei (UTC+08:00)｜G5-2 離線補入問卷三表查詢，18／18 通過；唯一 SDK count-only 讀回嘗試在 goodshepherd20 連線逾時、尚未送查詢，鎖已釋放。M4 離線 3／3、M5 同帳期 D1–D12 離線 Core net10.0／net48 各 5／5 通過；F4／F9 權威同案與 M5 實機資料列第二輪。外部雙模型審查仍未完成。
2026-12-08 18:18 Asia/Taipei (UTC+08:00)｜採用 CR-B-009／010 的既有欄位形狀，僅新增離線 phase 候選並以 13／13 部署測試核對；D365 端點 TCP 443 不可達，停止本輪寫入路徑，不用舊匯出作基線，鎖已釋放。CR-B-011 暫不產生 schema，因只存最後 OperationId 無法保證較舊事件在後續事件後重播同一結果，已請 B 修訂原事件收據契約。M4 重跑可用分段向量，缺同一 F4／F9 正式 adapter，沿 R2-C-030；M5 同帳期雙目標 16／16、G5-1 定向 4／4 已取回執。外部雙模型審查仍未完成。

2026-12-08 22:57 Asia/Taipei (UTC+08:00)｜CR-A-015：account 無既有試用世代欄；phase12 apply 僅允許 lifecycle 選項，現有部署 schema 不支援自訂 BigInt 或所提三個旁表，故只完成離線結構審查、不 plan、不連線或寫入 D365。世代定義應限定為 epoch；以 Account RowVersion CAS 加同世代 claim 唯一鍵保護 P／C，lease 接手需 fence；逐資源清理及宮格換版各保留可恢復 saga，GS-D15 未核定前不清 ledger。回執見 GS2-C-CR-A-015-G4-2試用世代與續作鍵候選審查.md。
2026-12-08 23:06 Asia/Taipei (UTC+08:00)｜CR-A-015 補充：F4 scope 另含 trial ID，要求確認 tenant／trial account 的權威關係並每次重驗；舊試用世代 null 時禁止外部操作，若需初始化須先有核准原鍵清冊及前後讀回。
2026-12-08 23:15 Asia/Taipei (UTC+08:00)｜CR-B-013：以封存 goodshepherd20 metadata 及 Core 契約完成離線核對。既有帳期列為 OrganizationOwned、Audit=true 且支援 RowVersion，Active key 欄序保留 `(new_periodkey,new_tenantid)`；舊列不回填、候選三欄可空，Revision 僅接受正 Int64。phase 12 部署器拒絕既有平台欄位寫入且不支援自訂 BigInt，因此不產生 plan、不連線或寫 D365；回執列明合成矩陣條件。
2026-12-08 23:30 Asia/Taipei (UTC+08:00)｜CR-B-013 補核：本地 phase 12 schema 的 Active key 欄序與封存 metadata 回報不同，沒有新鮮匯出不能判定發布端是否一致。保持原 key、不重建；任何後續候選先取當次匯出核對，並處理 BigInt／既有表欄位部署器缺口。
2026-12-08 23:49 Asia/Taipei (UTC+08:00)｜合併核對：線 C `d7c1c9436` 已推至遠端；整合遠端仍為 `84ec2cfd1`，本機整合工作樹有線 B 未提交／未追蹤檔且落後遠端 17 個提交。依 02 §5.2 不在髒工作樹合併、不改他線檔；已用通知回寫協作表，續做獨立離線工作。
2026-12-09 01:36 Asia/Taipei (UTC+08:00)｜CR-B-011：線 B 未提交候選之 history 複合 Active key、receipt 全域單欄 Active key、UserOwned／Audit、Primary ID／Name、RequiredLevel、四個 Delete=Restrict 關聯 gate 與 RowVersion／同交易形狀，經唯讀程式核對及定向 Release 合成測試 42／42 通過。首次編譯失敗未計成功。GS-D15 無權威 receipt 保存期／原事件重送上限，清理維持停用；未有 D365 新鮮發布讀回，故僅供離線續驗、不核准 schema 或正式 DI。外部雙模型審查未完成。
2026-12-09 11:54 Asia/Taipei (UTC+08:00)｜CR-A-014：以最新可用的 12/7 封存快照核對既有帳務 Owner／Audit／Active key；billingperiod、paymentattempt sequence、billingcontact 三把鍵序與版控 schema 不同。12/9 fresh export 在建立 client 時失敗，候選新欄與新表未讀回。G4 phase 12 不支援本案增欄／新旁表，F8 feature 未見發布權限讀回，線 A F4／付款／欠費交易 fail closed、F5 D1 回 Unavailable。未產生 plan、未連線／寫入 D365，外部雙模型審查未完成。詳見 CR-A-014 G4-1 審查報告。
2026-12-09 12:16 Asia/Taipei (UTC+08:00)｜CR-A-014 D1／F5 組合續核：篩選守門 3／3；線 A G4-1 authority／D1／composition 定向 Release 67／67 通過，SHA-256 `15DB0B5B56502672185E1B4B20FA5B3C3C9DC1273DA79CC60D7D8037B01018B7`。正式 D365 recipient authority 仍回 `Unavailable`，無原 job／F3 binding 持久讀回或 grant；測試為離線合成，未連 D365／LINE。審查回執補記此界線。

2026-12-09 19:22 Asia/Taipei (UTC+08:00)｜CR-B-015【暫定】以 new_originalgroupid 選填 Lookup 保存新建任務原牧養節點，舊列不回填；如無等效持久 owner，新增同交易 CareDelivery outbox，重用 F4 IJobScheduler 穩定 JobKey 做跨 SQL／D365 可恢復派送。正式欄鍵、Delete／Merge、F4 durable owner 及 fresh metadata 讀回待驗；未產生 plan、未連線或寫入 D365。詳見 GS2-C-CR-B-015-原任務小組與F4持久意圖盤點.md。
2026-12-09 20:01 Asia/Taipei (UTC+08:00)｜【暫定】CR-B-011 四條 Account／Contact 關聯 Merge 值採 Cascade，Delete=Restrict 維持。依 D365 9.1 官方關聯行為，Account／Contact 作為被參照實體時 Merge 會級聯；線 B 應將四條關聯逐一加進 strict metadata gate 與正反測試。此判定不代表 goodshepherd20 新鮮讀回或結構發布。GS-D15 收據期限未核定，清理停用。外部雙模型審查因供應商額度不足未完成。
2026-12-09 20:18 Asia/Taipei (UTC+08:00)｜【暫定】CR-A-015 claim key 加 `new_generation`，操作鍵另以 `(new_tenantid,new_operationid)` 唯一讀回；cleanup resource key 加 `new_entitylogicalname`，避免不同實體同 GUID 撞鍵。phase 12 目前只支持七表及 account lifecycle 選項，不支持自訂 BigInt／CR-A-015 新表。fresh export 命令 TimeoutException 且無 metadata.json，無當日發布讀回。D365 writer 與 F4／銀行／LINE 副作用維持 fail closed；外部雙模型審查未完成。

2026-12-09 22:22 Asia/Taipei (UTC+08:00)｜更正 CR-B-011 Merge：20:01 決策紀錄已採【暫定】Merge=Cascade，線 B dbb6a31b6 gate／負向測試符合，不再列無決定；仍待 fresh metadata。CR-A-015 僅新增 goodshepherd20 離線候選，BigInt 僅限獨立 phase，plan gate 精確欄表／操作白名單、apply 連線前拒絕；定向 21／21（TRX SHA-256 0414990ED6EA49AA26787C399C6446E6B03F763F51D799F7E81AAD26F644D118）。未產生 plan／未連線或寫 D365；GS-D15 receipt 保存期未定、清理停用。外部雙模型審查因額度不足未完成。

2026-12-09 22:36 Asia/Taipei (UTC+08:00)｜CR-A-015 phase 12 lifecycle-persistence 離線 schema／BigInt／欄位清冊與 add-only plan gate 已加，定向 Release 21／21；fresh goodshepherd20 export exit 0，snapshot SHA-256 7F381956AE3E80CCA38266F1041EA2ECE0708A3165A24D49C34837132237B987，確認 account 欄及五表不存在、引用目標在場；候選 plan／verify 各逾時 exit 1，未產生 plan，鎖已 finally 釋放，無 D365 寫入。CR-B-011 Merge 按 20:01【暫定】決策更正為 Cascade 已採用；GS-D15 保存期仍待決，收據清理停用。詳見 GS2-C-CR-A-015-G4-2試用世代與續作鍵候選審查.md。外部雙模型審查額度不足未完成。

2026-12-09 22:47 Asia/Taipei (UTC+08:00)｜修改後 Deployment.Tests Release 全套 4,104 通過／42 未執行／0 失敗（TRX SHA-256 2956F2DBD0DBE73E4DAB353BC803134D1503805BFC17944EA71368FDD2D5ACBF），文件說明 3,249／0、變更編碼 13／0、diff check 通過；僅代表 Deployment.Tests 專案。fresh metadata 匯出成功但 phase lifecycle plan／verify 逾時，沒有 D365 寫入。

2026-12-09 22:55 Asia/Taipei (UTC+08:00)｜BigInt投影限 account.new_trialgeneration，系統 versionnumber 保留舊 BigInt 投影，防止既有 metadata fingerprint 漂移。修改後 Deployment.Tests Release 4,104／4,146 通過、42 NotExecuted、0失敗，TRX SHA-256 D4E3648954F0FD286161444E1FF03D7BF04B48DDC4EB37B829AE8089304263D6。只代表 Deployment.Tests，plan／verify 仍逾時，無 D365 寫入。詳見 CR-A-015 審查報告。

2026-12-09 23:00 Asia/Taipei (UTC+08:00)｜CR-A-015 BigInt builder 與系統 versionnumber 相容性測試及 G4 專用 scope／apply reject 定向 22／22 通過，TRX SHA-256 7FE0F206E0AC4FE0E00F58589F9572C4DEACF63844F1C8EA12EDD4A0F7641B69；均為離線候選。

2026-12-09 23:04 Asia/Taipei (UTC+08:00)｜加入BigInt metadata builder 正向測試後完整 Deployment.Tests Release 4,105／4,147 通過、42 NotExecuted、0 失敗；最終 TRX SHA-256 B647594CC9DAE71669D28ED218F7A03FC14231D835EBB6EABF9F89B6BD025A12。

2026-12-11 05:21 Asia/Taipei (UTC+08:00)｜G3-0 D365 將空白選填字串讀回為 null。依 g301 的 95 筆 seed 單一交易回執與逐鍵唯讀比對，將 13 筆空白 `new_qualification` 從 Create 候選省略，保留該欄 null；理由是 Dataverse 對空白 optional string 的實際讀回語意為 null，逐欄核對不應要求不可保存的空字串。非空描述維持原值，加入定向回歸測試。

2026-12-11 06:08 Asia/Taipei (UTC+08:00)｜依 D365 9.1 on-prem 官方 metadata 契約，CR-A-012 未部署的 Int64 版次改為固定 19 位補零字串，避免使用內部限定 BigInt 屬性；原 apply request fault detail 遺失，故根因仍標推論。既有欄位與已成功 additions 保留，產生新 plan 後依 02 §7.2 驗證。

2026-12-11 06:08 Asia/Taipei (UTC+08:00)｜CR-A-012 線上錯誤定位：D365 9.1 on-prem 官方 metadata 契約把 BigIntAttributeMetadata 限於內部用途；本次部分 Apply 排序首個未完成 CreateAttribute 為 new_leaverequest.new_businessversion BigInt，已成功新增的三個先前欄位和後續未完成欄讀回吻合。缺 request 原文，記為高度可信原因而非直接 fault 內容。未部署版次欄改為正 Int64 的固定 19 位十進位補零 String，以符合現場支援型別且保持版次精度；RowVersion 照舊獨立。

2026-12-11 07:26 Asia/Taipei (UTC+08:00)｜CR-A-011／012／015 與 G2-2 的尚未部署業務版次、世代、fence、原操作 GUID 欄位，統一採 Int64 固定 19 位補零字串或 canonical GUID String(36)，不再讓部署工具建立自訂 BigInt／UniqueIdentifier 欄。此修正只影響尚未 Published 的候選；讀回投影仍辨識既有 metadata 型別並在不相符時拒絕，不改任何已存在欄位。CR-A-012 原因仍以讀回順序推論，待重產 fresh plan 後依 CR-A-011→CR-A-012 順序續作。外部雙模型審查因供應商額度不足未完成。

2026-12-11 06:05 Asia/Taipei (UTC+08:00)｜CR-A-012 與 CR-A-016 的部署計畫分開：先按 02 §7.2 修復並續辦 CR-A-012 剩餘既排入結構；CR-A-016 新結構不回併該單舊計畫，須另行 fresh export／plan／apply／verify。G3-4 writer 仍待兩邊必要發布讀回。
| 2026-12-12 09:29 Asia/Taipei (UTC+08:00) | CR-A-011／CR-B-014／專案測試 | 12/12 08:40 核定、02 §4／§8、03 §2 | 兩張變更單改用共用新表只新增路由。專案層錯誤篩選的實際回執分開保全，開 GS2-C-R1-TEST-PROJECT-FILTER-STOP-002，停測試環境寫入與整合並先補專案啟動守門；外部雙模型審查因供應商額度不足未完成。 |

2026-12-12 13:02 Asia/Taipei (UTC+08:00)｜批次預檢先整理共用能力，再將所有清冊置於同一 fresh export 驗證；只要任一必需元件在 Published metadata 中缺少或投影不完整，該單拒絕計畫且不據此 apply。補上 CR-A-012 精確 Integer 範圍投影後以新 fresh export 重跑全批，21／21 離線計畫回 0。這不解除 GS2-C-R1-TEST-PROJECT-FILTER-STOP-002，也不放行任何 D365 寫入或整合。

2026-12-12 13:16 Asia/Taipei (UTC+08:00)｜依新共同測試入口逐項重跑 M2–M5 所列離線案例，串行使用 GS2_LaneC_Test 與 EInvoice_Audit_Test。183／183、0 失敗、0 略過；把按階段 TRX 與未完成條件附入各彩排報告。這不改 90 彩排狀態，不替代 F12／D365／T01 同輪證據。STOP-002 仍未解除，沒有實機寫入或整合。
| 2026-12-12 14:12 Asia/Taipei (UTC+08:00) | CR-A-011／CR-A-018／佇列 | 02 §7.2、14:10 前後 Published export | CR-A-011 部分新增後因新 Lookup Published Audit=false 退回且不重試；CR-A-018 apply 在首個 D365 結構請求前失敗，verify／after export SHA 不變，單獨退回。已通知 A／B，佇列續至 CR-B-009，CR-B-014 暫緩核對 Lookup Audit 路徑。外部雙模型審查因供應商額度不足未完成。 |

2026-12-12 14:22 Asia/Taipei (UTC+08:00)｜更正上一筆佇列決策。STOP-002 原列待處理。CR-A-018 首寫前存在清冊工作包和操作鎖不符，後續僅離線核對。

2026-12-12 14:25 Asia/Taipei (UTC+08:00)｜依本輪目標續行，STOP-002 因安全入口回歸7/7不再阻擋；平台獨立對帳列第二輪待補。CR-A-018 首次拒絕為鎖wp與清冊G2-5不符，確認SDK前拒絕，以正確鎖參數續辦。

2026-12-12 15:38 Asia/Taipei (UTC+08:00)｜CR-B-010 清冊已加至共用 add-only 路由，使用 14:53 Published 快照作離線預檢 2／2、0 pending key，定向安全測試 28／28 通過。此不代表 Published 讀回；ProgramData 操作鎖在目前命令政策下無法建立，未 fresh export／apply。CR-B-009 新 Lookup Audit 缺口仍保留，先續不依賴該缺口的清冊。外部雙模型審查因供應商額度不足未完成。

2026-12-12 16:05 Asia/Taipei (UTC+08:00)｜查核 CR-B-009／CR-B-014 Lookup Audit 路徑。CreateOneToManyRequest 建立 Lookup 時已送 Audit=true，D365 Published readback 仍為 false；官方 SDK 以 UpdateAttributeRequest 變更現存欄位稽核。沒有符合禁止 Update 的補正方法，相關 scope 保留前置阻擋，其餘清冊繼續。外部雙模型審查因供應商額度不足未完成。

2026-12-16 12:02 Asia/Taipei (UTC+08:00)｜使用者核定 F12 父 Action V2 首次註冊移第二輪維運交件 R2-C-033。保留第一輪 CR-A-023、exec／op／deny 角色及離線回執，停止 F12 開發，未註冊、apply 關閉。獨立時鐘、身分、高水位、collector、受控 CLI、六項現場證據及回滾零殘留依 R2-C-033 辦理。
