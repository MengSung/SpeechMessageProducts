# GS2 線 C 決策紀錄

| 時間 | 工作包 | 依據 | 決定與驗證 |
|---|---|---|---|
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
