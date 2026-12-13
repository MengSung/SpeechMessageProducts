# G2-3 關懷核心與派送 readiness 分層

## Goal

讓 G2-3 的關懷核心任務／結果路徑只依賴其已發布核心結構，同時保留建立、F4 派送與週快照使用的獨立嚴格結構閘門。核心讀取與結果路徑依自身結構運作，建立及派送仍受完整 outbox／週快照及正式 F4 owner 閘門約束。

## Requirements

- 將 CareTask／CareLog 核心結構檢查與 outbox／週快照檢查拆分為明確 readiness 路徑。
- 建立操作仍須在資料列 I/O 前驗證核心、outbox、週快照完整結構。
- F4 派送仍須驗證核心及 outbox 結構，並在任何業務列讀取前 fail closed。
- CareTask／CareLog 清單及結果路徑只檢查核心結構，不因 F4 專用 schema 缺件而誤阻擋。
- 新增合成 SDK 測試，驗明核心 readiness 不查寫業務列，且 outbox 專用路徑仍拒絕缺失／非 Active key。
- 不部署、不寫 D365、不呼叫 LINE，不將離線證據宣稱為 LiveGS2。
- 外部雙模型審查維持「因供應商額度不足未完成」。

## Acceptance Criteria

- [ ] 定向 Release 測試經 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 通過，零失敗、零略過。
- [x] goodshepherd20 唯讀 Published 閘門 3／3 通過，按 CR-B-015 型別精確檢查；沒有業務列 I/O。
- [x] 更新 G2-3 報告、90、進度 JS 與 lane-B 歷程；Published 欄鍵已有唯讀讀回，正式 F4 owner 與本包業務資料列閉環仍待。
- [ ] 提交只包含本線變更，使用繁體中文 `G2-3 fix:` 訊息，推送後讀回遠端 SHA。
- [ ] 共用整合工作樹不被修改，D365 寫入窗口期間不連線或寫入。

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
