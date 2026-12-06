# 好牧人 2.0 G1 線 A

## Goal

依核定計畫完成 G1-0a、G1-1、G1-2、G1-3、G1-5，按順序整合至好牧人 2.0 整合分支。

## Requirements

- 唯一產品規格為計畫資料夾中的 00、01、01A、02、03、90，以及各工作包明列的產品規劃書章節。此任務文件只索引範圍，不取代或改寫上述規格。
- 依序完成線 A 工作包 G1-0a、G1-1、G1-2、G1-3、G1-5。各包的建立／修改檔案、驗收條件、測試環境項目與排除範圍均依 01A 該包條目執行。
- 僅使用核定的測試環境。線 A 不建立、不修改 D365 結構；需要結構時依 02 §7.4 寫入變更單交線 C。
- 每包依 00 §2 完成定義和 02 §2 循環驗證、產生報告、更新 90 與線 A 進度資料，按 02 §5.2 合併後才開始下一包。
- G1-5 的手機步驟依 03 §5 建立驗收紀錄；未有使用者手機回覆時，不得標成測試環境實機完成。

## Acceptance Criteria

- [ ] 五包依核定順序完成並合併至 `1.0.2.0.ImpletementGoodShepherd2.0.worktree`。
- [ ] 每包 01A 列明的驗收測試、建置與自動閘門均有可重現結果，沒有未處理 Critical／High。
- [ ] 每包一頁報告、90 對應列與線 A 進度資料列已更新，狀態依 00 §2 使用。
- [ ] G1-5 手機驗收依 03 §5 留存使用者回覆及伺服器讀回證據；若尚未完成，狀態如實標示待補。
- [ ] 整合分支上的 90 與 `實作進度資料-線A.js` 均反映五包結果，協作資料夾 `lane-A.md` 寫入「狀態：階段完成（G1）」。

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
