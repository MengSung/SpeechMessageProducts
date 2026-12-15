# M5 第一輪模擬續作

2026-12-15 22:25 Asia/Taipei (UTC+08:00) 整合 SHA `0bddf85b8ab49532d492b232ddf44fd89af67752` 上，安全入口定向重跑 M5 帳期時間軸 Core net10.0／net48 各 1／1，以及 Published 試用中／進行中生命週期向量 Web 2／2；共 4／4 通過，完整路徑與雜湊見 `wp-reports/GS2-M5-彩排報告.md`。

M5 模擬報告已按 05 §4 保留「第一輪模擬」、逐步結果、手機第二輪與 90「待判定」。仍待 F12 g190–g199 測試教會與權威交接、同輪 D365 資源首末回讀及精確清理、同 SHA 測試站部署或可用的本機全 Host M5 LiveGS2。沒有 M5 LiveGS2 案例可用安全入口執行，故未拿其他工作包案例替代，也沒有 D365 寫入。

c8c5745d1 規格說明及兩個離線狀態向量已有報告記錄；依 01A G1-3 步驟 3、G4-2 前置與產品規劃書 v1.1 §10.1，保留已發布「試用中」及「進行中」兩值，未放寬其他狀態。

外部雙模型審查因供應商額度不足未完成，依使用者指示不呼叫外部模型。

下一步：取得 F12 測試教會與權威交接後，先開通知寫入窗口，依 M5 腳本僅補未通過／未執行的測試環境步驟與首末資源讀回。90 維持「待判定」。
2026-12-15 22:48 Asia/Taipei (UTC+08:00)

- 最新 SHA `f264bf01dcd029e076701429cdb55a35420ef3a9` 的安全入口 LiveGS2/M5 清單列舉已完成；Web net10.0、Core net10.0/net48、Deployment net10.0 均無符合案例。列舉不是測試通過，實際案例數為 0。原始輸出及 JSON 回執位於 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\live-discovery-capture-20261215\`。
- 未啟動 Host、未連線或寫 D365。M5 LiveGS2 測項與 F12 g190–g199 建戶／權威交接仍缺，故資源首末讀回及精確清理也無法做。90 繼續「待判定」。
- 停止點為 M5 測試環境前置，下一步等待線 C F12 交接及補齊具名 M5 LiveGS2 案例後，開通知窗口只跑缺項。
- 已核對 wp-reports/GS2-M2-彩排報告.md：標題、逐步結果、第二輪手機標註及「待判定」均符合 05 §4，未重跑已通過案例。

2026-12-16 00:05 Asia/Taipei (UTC+08:00)

- 新增 `SpeechMessageProducts.GoodShepherd2.Web.Tests/Billing/M5BillingLiveTests.cs`。Release 建置 0 警告／0 錯誤；安全入口 `ListTests` 現在列出唯一 `Category=LiveGS2 AND WP=M5` 測項。
- 案例只接受受控 `GS2_M5_F12_MANIFEST`，先核對 goodshepherd20、g190–g199、測試旗標與 Account，再建立／重播／讀回／精確清理自有帳期與付款嘗試。F12 manifest 未交付前未執行 D365 寫入。
- M5 仍待 F12 父 Action、測試教會、權威清理交接及資源首末基線，90 維持「待判定」。

2026-12-16 02:37 Asia/Taipei (UTC+08:00)｜正式線 A 續驗與清理修正

- M5 LiveGS2 清理由月份／教會範圍讀列改為以本輪帳期主鍵、方案識別、付款嘗試主鍵及原商戶單欄位核對；帶 RowVersion 的精確刪除置於單一 ExecuteTransactionRequest。正式線 A 安全入口定向 Web 生命週期案例 2／2 通過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\artifacts\test-results\m5-exact-cleanup-formal-20261216\tests_net10.0_20261216020537.trx`，SHA-256 `2904549F6AD60DB28DB051AEBB0C7AD741E7D6AE765F42125AE4D26B4549DF2A`。
- M5 CR-A-012 版控基準存在，SHA-256 `CE1CD74979CB4498D6DDD3F1E0E715A1C6E21317EBDDEAF5FF7E1E42787D4D02`；本輪沒有三案因基準缺失失敗，未替換快照。
- c8c5745d1 相容修正依 01A G1-3 步驟 3、G4-2 前置及產品規劃書 v1.1 §10.1 支持「試用中」與「進行中」。現行基線 F4 `Lifecycle_` 30／30、`ScheduledJobScopeValidator` 49／49 通過，詳細回執見 G4-2 工作包報告。
- G4-2 四權威正式 Host 組合案例在真實 `Program.BuildApplication` 管線 1／1 通過，確認四個 port 使用正式 D365 scoped adapter；缺 Published 契約時受控失敗、不回 503，並清理 Host／port/lease 資源。完整 TRX 與限制見 G4-2 工作包報告。
- 線 C 02:23 交接顯示 F12 父 Action apply 仍關閉、六項首次註冊實機證據未完成；M5 manifest、g190–g199 測試教會權威清理交接及 D365 資源首末基線仍缺。未執行 D365／銀行／LINE。
- 外部雙模型審查因供應商額度不足未完成；依使用者指示不重試。M5 與 90 繼續維持「待判定」。
