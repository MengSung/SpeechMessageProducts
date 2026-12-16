# 好牧人 M3／M4 第一輪模擬續行

## Goal

依使用者 2026-12-16 裁示，在隔離線 B 工作樹以 g280–g289／g290–g299 完成 M3、M4 模擬及可做的 goodshepherd20 LiveGS2 資料列閉環，記錄同 SHA 離線回執、首末基線、第二輪依賴，推送 owner 分支並通知線 C。不得呼叫銀行、真實 LINE、正式組織或整合分支。

## Requirements

- 使用整合 SHA `520f20402e8c23a81a2457548c52ab54d8bc940f` 作為模擬基線，引用線 C `facfc4dde29e0f351f09a905fd48398182c8e828` 的 M2–M5 同 SHA 196／196 離線回執及完整 TRX 路徑。
- M3 僅使用 g280–g289，M4 僅使用 g290–g299。每次建立前核對 Published 欄鍵及 test-tenant 清冊，使用正式 Deployment CLI 建戶與清理，只清理本輪建立的代碼及標記。
- 以本機完整產品 Host 執行可行的正式資料 adapter LiveGS2，測試站未部署同一 SHA 時不得聲稱站內驗收。不得呼叫銀行、推播真實會友、使用 F12 父 Action 或跨包 F4／F9 權威。
- 權威接點或 Published 結構不足時維持 fail closed，將受影響步驟列第二輪或記錄阻擋缺陷，不以測試替身冒充產品正式授權。
- M3／M4 報告記錄 SHA、逐步結果、資源首末讀回、完整證據路徑和第二輪項目。90 保持「待判定」，註明第一輪模擬完成、手機步驟與使用者判定在第二輪。
- 完成後推送線 B owner 分支並通知線 C 整合與依序重跑 M6，不推整合分支。

## Acceptance Criteria

- [ ] 本機全 Host 的 M3／M4 定向模擬結果與同 SHA TRX 已記入報告。
- [ ] 每個實際建立的測試租戶均有建立、精確清理及清理後零殘留讀回。
- [ ] 已執行的 LiveGS2 僅操作本包自有表與本輪資料，並留完整首末讀回證據；未執行項目明確列第二輪或缺陷。
- [ ] 90 仍為「待判定」，報告含完整限制與資源基線。
- [ ] 文件、測試及位元組守門結果已記錄，提交已推至線 B owner 分支。

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
