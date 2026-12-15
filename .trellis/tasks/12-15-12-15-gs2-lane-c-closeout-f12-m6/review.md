# 本機驗證與外部審查狀態

2026-12-15 23:28 Asia/Taipei (UTC+08:00)

## 本機結果

- 整合遠端及線 C 重基提交 SHA 為 `260bf04b7e9d9b8181d7828bb95110bd71591365`。
- M2–M5 15 組安全啟動器測試 196／196 通過，0 失敗、0 略過。每個 TRX 絕對路徑與 SHA 列於 `wp-reports/GS2-C-第一輪最新整合SHA模擬複驗-20261215.md` 所指 summary.json。
- 完成上述報告後，M6 G5-1 `TwentyChurchesConcurrentTests` 4／4 通過，0 失敗、0 略過。此為離線合成測試。
- F12 執行者與操作者各有一個 F12 Read 角色，拒絕者無角色。唯讀清冊見 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-230700.json`，SHA-256 `45D82F97E1869FA3888F23A272B879862F04B521717F8CBB1D8D2042B9D2CAA2`。

## 尚未完成

M3／M4／M5 owner 報告待線 A、B 更新。沒有本 SHA 的測試站部署讀回。F12 父 Action 未註冊／未啟用，獨立時鐘錨點來源、可信 evidence collector、受控 register／verify／rollback CLI、六項實機證據及零殘留讀回均未完成，apply 維持關閉。M4 同案 F4／F9 權威時間軸、M5 測試站帳期與同輪資源、M6 L2／L3／T01 與測試站清場待補。

## 外部雙模型審查

外部雙模型審查因供應商額度不足未完成。未標記為已通過的雙模型審查，也未呼叫 Gemini、Claude 或 codeagent-wrapper。本次僅完成本機測試與文件核對，不能作為高風險 F12 部署的外部安全審查。

第一輪結案條件尚未齊備，不得把 `lane-C.md` 改為「階段完成（第一輪）」，也不產生最終結案宣告。

## 2026-12-16 00:46 Asia/Taipei (UTC+08:00)｜本機驗證更新與阻擋

- 整合遠端最新 SHA `facfc4dde29e0f351f09a905fd48398182c8e828` 的 M2–M5 離線串行回歸 196／196、零失敗／略過；在其後執行的 M6 G5-1 5／5、零失敗／略過。回執及全部 TRX 路徑見 `wp-reports/GS2-C-第一輪最新整合SHA模擬複驗-20261215.md`、`wp-reports/GS2-M6-彩排報告.md`。此為離線模擬，不是測試站部署／實機。
- 線 C HEAD `7332f3de884e6445e50143bf82909d4b43938301` 的 F12Parent 定向測試 95 通過、14 略過、0 失敗；14 項不計通過。Platform F12 301／301、F12WindowsClock 10／10，均 0 失敗／略過。TRX 完整路徑與 SHA 已寫入 F12 來源缺口報告。
- goodshepherd20 只讀主體清冊顯示 exec／op 各有單一 `GS2 F12 最小測試讀取` 角色及有效 `prvReadnew_f12execute` 權限，deny 零角色／零權限。完整受限清冊路徑及 SHA 已記於 F12 最小角色報告。未重複指派、未呼叫父 Action、未寫 D365。
- 線 A 候選報告 `ad0644c` 已補 facfc4 同 SHA 的 M5 118／118 旁證；線 B M3／M4 owner 報告尚未補 facfc4 結果。待 B 補齊後，仍須依序重跑同 SHA M6。
- 線 C 自有 `gs2-merge.lock` 清除命令遭執行政策拒絕，鎖保持不變；協作檔已列出完整命令與單一路徑。沒有合併、強推或替代整合。

## 外部雙模型審查仍未完成

外部雙模型審查因供應商額度不足未完成。以上本機結果不構成 Claude／Gemini 審查，也不標記雙模型通過。F12 父 Action 未註冊／啟用，獨立時鐘錨點權威、可信 evidence collector、受控 register／verify／rollback CLI、六項首次註冊證據與回滾零殘留讀回未齊，apply 維持關閉。第一輪結案條件未達成。
