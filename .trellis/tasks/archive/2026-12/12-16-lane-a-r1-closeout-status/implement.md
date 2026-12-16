# 實作計畫：線 A 第一輪結案狀態回寫

1. 核對本工作包 PRD、R2-A-015／027／034 原始歷史及目前整合遠端；不重跑已通過的產品案例。
2. 依裁示更新 `C:\ProgramData\SpeechMessage\lanes\gs2\第二輪待補-線A.md`，把拒絕／取消新單列為第二輪；恢復 R2-A-034 並標明結案與測試證據限制。
3. 更新計畫目錄 `90_工作包清冊.md` 與 `實作進度資料-線A.js`，使 G1-3／G4-1 第一輪狀態、第二輪待補、提交識別與時間一致。
4. 更新 G1-3／G4-1 工作包報告，明確保留原未知付款單不得查詢或重建、未呼叫銀行、缺失前置屬第二輪的事實。
5. 對照所有線 A 工作包、90 和第一輪實際完成條件。若有未完成的第一輪項目，不寫階段完成，改為如實列出缺項。
6. 更新協作 `lane-A.md` 及需要你協助.md 的線 C 整合通知。新增「階段完成（第一輪）」只在證據足以支持全線完成時執行。
7. 驗證 JavaScript 語法、`node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs`、`python tools/RepoQuality/check_file_documentation.py`、UTF-8／CRLF 與 `git diff --check`。
8. 提交繁體中文訊息、推送線 A owner 分支並讀回相同 SHA；不接觸共享整合分支與鎖。

## 驗證與停止條件

- 全線完成條件逐包由 90 與回執證明。任何第一輪條件缺少時停止「階段完成」狀態變更，但完成清冊與報告的正確分類。
- 只有線 A owner push 成功及遠端 SHA 相同，才記錄已推送。
- 共享整合只通知線 C，不代替線 C 整合。

# 實作回報

- R2-A-015 與 R2-A-027 已依 2026-12-16 採用裁示將 G1-3／G4-1 新沙箱拒絕／取消列入第二輪，原未知銀行單未觸碰。
- 核對 R2-A-034 原列存在且已結案，保留 32 回合 15,885／42／0 及 27 TRX 13,085／42／0 的歷史差異。
- 已更新 90、實作進度資料-線A.js、G1-3／G4-1 報告與協作 lane-A／需要你協助紀錄。CR-A-019 依線 C Published 零操作預檢確認已存在，沒有重做套用。
- `node --check` 與 UTF-8 無 BOM／CRLF／末尾 CRLF 位元檢查通過。
- `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28／28。
- `python tools/RepoQuality/check_file_documentation.py` 通過 3,586／0；`git diff --check` 通過。
- 外部雙模型審查因供應商額度不足未完成。M5 第一輪模擬已完成，但 90 仍依先前核定保留「待判定」。
- 不操作共享整合分支與 gs2-merge.lock，等待線 C 整合。

主結案提交 20d7eecec326442d9305b0b0683a98480a8202e0 已推送至 origin/codex/gs2-a-annual-1214，遠端讀回相同 SHA。線 C 整合通知已登記於 ProgramData 協作檔。
