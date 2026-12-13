# 本機審查紀錄

2026-12-14 02:00 Asia/Taipei (UTC+08:00)

外部雙模型審查因供應商額度不足未完成。本紀錄不是雙模型審查通過標記。

本機核對摘要

- CR-A-012 合批來源需逐項等值 CR-A-012 專用 planner。定向 24／24、Deployment.Tests Release 4,412 通過、50 略過、0 失敗。
- 文件說明守門 3,402 檔零失敗，C# UTF-8 無 BOM／CRLF／末尾 CRLF，git diff --check 通過。
- 審查時 fresh plan 含 24 個 CR-A-012 操作、8 個零操作來源，尚未套用。後續 apply 與 Published verify 結果另見 2026-12-14 02:38 紀錄。
- CR-A-012 Apply 與後續資料端接線仍屬高風險工作。外部安全審查未完成前不得宣告最終審查或第一輪驗收完成。

2026-12-14 02:38 Asia/Taipei (UTC+08:00)

本機 CR-A-012 定向 9／9 及文件說明守門 3,402／0 通過。線上合批 Published verify 24／24，LiveGS2 唯讀匯出比對 1／1。外部雙模型審查因供應商額度不足未完成，仍不是通過狀態。

2026-12-14 05:49 Asia/Taipei (UTC+08:00)

本機 G3 種子部署定向測試經共用安全入口 Release 16／16 通過，TRX 為 `artifacts/test-results/lane-c-g3-seed-deployment-20261214/tests_net10.0_20261214054843.trx`。有效篩選為 `FullyQualifiedName~Gs2SeedDeployment`，並明確排除七類實機測試。

G3-0 LiveGS2 尚未啟動。必要鎖 `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock` 的建立命令遭執行政策拒絕，沒有取得鎖、建立測試程序、連線或寫入 D365。已通知使用者需開放此目錄寫入，等待期間續做離線工作。

外部雙模型審查因供應商額度不足未完成。本地測試結果不構成雙模型審查通過，也不解除最終審查與第一輪驗收限制。

2026-12-14 07:07 Asia/Taipei (UTC+08:00)

透過共用安全入口執行 G5-1 `TwentyChurchesConcurrentTests` Release 定向測試，4／4 通過、0 失敗、0 略過。有效篩選為 `FullyQualifiedName~TwentyChurchesConcurrentTests` 並排除 02 §4 七類實機分類。TRX SHA-256 `75FA49AB7AC6CA96E8FC379DA692D17A6DFC0AB7B2877A2D52B6420F948EF341`。此為離線合成壓力案例，不代表 L2／L3、測試站權威讀回或同輪清理完成。

同一時段嘗試啟動 G3-0 LiveGS2 前，Codex 執行政策拒絕建立 `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock`，因此沒有啟動測試程序、連線或寫入 D365。已在協作《需要你協助.md》新增「要你做」列，請開放該目錄的鎖檔建立、持有及移除權限。外部雙模型審查因供應商額度不足未完成，狀態仍為未完成。

2026-12-14 07:13 Asia/Taipei (UTC+08:00)

部署專案的 `PhaseReadbackFixtureTests` Release 19／19 通過，TRX SHA-256 `7FFA573591851B1C9935B6BAE0D6E4BA974B4A979C0019B0758C70F28560D4A6`。`SchemaChangeOrderBatchTests` Release 23／23 通過，TRX SHA-256 `0B823DC7FF6D0B93A3EF4D742482537260F314A20F53ED39B7378633C26135ED`。`SchemaCliTests` Release 16／16 通過，TRX SHA-256 `0403A41DA88F7F1034729614ECDB8C0BDED535EB7A0447147058D9BE4FB2A513`。三者經共用安全入口並排除 02 §4 七類實機分類執行，僅證明離線清冊、合批及 CLI 範圍規則，沒有 D365 I/O。線 A、B 已收到線 C 無持鎖且未啟動 D365 測試的通知。

2026-12-14 07:22 Asia/Taipei (UTC+08:00)

透過共用安全入口逐一重跑 M2–M5 十組離線彩排案例，13 份 TRX 共 117／117 通過、0 失敗、0 略過。M4 Core Leave net10.0／net48、M4 Web Roster 均通過。M5 BillingTimeline 與 TrialLifecycle 的 net10.0／net48 均通過。完整逐案清單與證據雜湊已補入 `wp-reports/GS2-C-M4-M5-G5-1-離線續作-20261212.md`。此輪沒有 D365、T01、LINE、付款或測試站 I/O，不能代替 M4 同原案 F4／F9 權威時間軸、M5 測試站同帳期權威讀回或 M6 同輪資源清場。外部雙模型審查仍未完成。
