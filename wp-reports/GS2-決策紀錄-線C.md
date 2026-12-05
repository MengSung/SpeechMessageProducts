# GS2 線 C 決策紀錄

| 時間 | 工作包 | 依據 | 決定與驗證 |
|---|---|---|---|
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
