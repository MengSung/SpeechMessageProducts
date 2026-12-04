# 好牧人 2.0 線 C G1 階段

## Goal

完成好牧人 2.0 實作計畫 1.0 的線 C G1 階段，依序交付 G1-0b、G1-8、G2-0，並完成 M2 彩排準備。線 C 是唯一可寫 D365 結構的線，所有 D365 操作只經核定部署工具、只新增，組織範圍限定為 `goodshepherd20`、`construction`、`association`。

## Requirements

- 只在指定的 `gs2/lane-c` 工作樹與分支執行，遵循 `AGENTS.md`、核定計畫 00、01、01C、02、03。
- G1-0b 完成 FS 交接驗證、可重現的新實體表單產生或核定白名單匯入替代方案、G1 結構 phase 9、新增前後匯出與三組織讀回；平台層套用三個測試組織，產品層只套 `goodshepherd20`。
- G1-8 只實作會友匯入。原檔大小上限 2 MB、預設每批 1,000 列，逐列驗證後才交易式寫入；同名不同 ID 必須保留，跨教會參照拒絕，原始檔不得留存。
- G2-0 在 `goodshepherd20` 讀取既有 metadata，確認既有結構與新鍵衝突／空值後再進行 phase 10；必要補值只補空欄位，保留資料並記錄筆數。
- 一律先取得規定的測試環境鎖，使用部署工具的 `export-metadata`、`plan`、`apply`、`verify`、白名單 `ui-export`／`ui-import` 與 LiveGS2 測試流程。任何非新增計畫立即停止並通報。
- CR-A-001（2026-12-04 04:45 Asia/Taipei）現提案新增選填 `new_orgaddress` string(500) 與 `new_estimatedmembercount` integer；線 C 可先納入離線候選，plan 階段核對名稱、型別、長度及 D365 限制後再決定是否排入 phase 9。未經部署 plan 審核不得 apply。
- `new_verifiedon`、`new_consenton` 仍缺型別定義，地址／預估人數仍以外部變更單狀態為準；其他未核定欄位不得推測。只有新增欄位可進候選，不得改動既有欄位。
- 更新每包一頁報告、`GS2-D365變更紀錄.md`、90 與線 C 進度資料，按鎖定流程合併。依 03 §6 完成 M2 彩排資料包與資源基線，最後在 `lane-C.md` 寫明 G1 階段完成。
- 所有新增或實質修改的 C# 檔案遵守檔首繁體中文整體說明、XML 文件、UTF-8 無 BOM、CRLF、末尾 CRLF，並通過檔案說明檢查。

## Acceptance Criteria

- [ ] G1-0b 離線單元／schema／部署測試通過；指定測試組織實機 `LiveGS2` 讀回、唯一鍵拒重、表單與檢視表雜湊、測試教會精確清理通過；前後 metadata 匯出證明只有新增。
- [ ] G1-8 的六個計畫測試全部通過，並在測試教會完成 20 筆假會友匯入、讀回、同檔重送冪等與精確清理。
- [ ] G2-0 通用讀回與 legacy 回填測試全部通過；實機衝突統計、必要空值回填、唯一鍵讀回及前後匯出證明符合只新增規則。
- [ ] 每包的報告、D365 變更紀錄、90 與線 C 進度資料已更新並合併；所有外部審查的 Critical／High 已處理，所有 02 §4 閘門通過。
- [ ] M2 依 03 §6 備妥測試站版本、UI 與資料庫備份、前版部署包、未使用測試教會代碼、範本資料、資源基線及彩排腳本。
- [ ] `lane-C.md` 明確記錄「狀態：階段完成（G1）」；測試、實機與彩排準備證據均可追溯，且沒有正式環境操作或新增以外的 D365 變更。

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
