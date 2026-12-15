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

2026-12-16 00:31 Asia/Taipei (UTC+08:00)

- 重新讀取 lane-A、第二輪待補、協作通知及整合／線 C 紀錄。整合 SHA 仍為 `facfc4dde29e0f351f09a905fd48398182c8e828`，線 A 候選 HEAD `b763138d7092dcd0d81010426ed07716660db99b`。候選含 `486c55e` 的 M5 精確清理修正及其 4／4 離線複驗，尚待合併鎖釋放後整合。
- 線 C 最新 lane 紀錄仍顯示 F12 父 Action 未註冊／啟用、可信權威及受控註冊／回滾入口未齊；M5 manifest、g190–g199 測試教會清理交接與同輪資源基線沒有交付。未開 D365 寫入窗口，未執行 LiveGS2。
- 核對 M2 報告符合 05 §4，無需重跑；90 的 M5 維持「待判定」。
- 下一步：整合鎖釋放後依 02 §5.2 合併候選，待線 C 提供 F12 manifest／測試教會清理交接及資源首末基線後，開窗口以本機全 Host 執行唯一 M5 LiveGS2 案例。

2026-12-16 00:38 Asia/Taipei (UTC+08:00)

- 透過安全入口在正式 `gs2-lane-a` 工作樹執行 WP=M5 LiveGS2 唯一案例。因 `GS2_M5_F12_MANIFEST` 未設定，`ReadManifest()` fail closed，1 失敗、0 通過、0 略過；堆疊未進入 D365 組態讀取，沒有 D365 連線或寫入。入口鎖已釋放。
- TRX `C:\ProgramData\SpeechMessage\evidence\gs2\M5\missing-f12-manifest-20261216\tests_net10.0_20261216003815.trx`，SHA-256 `E993A2BDB35CDDA7B653E5B8A72D6DAB5C685BB93984DD2E775CBF708BB10FBF`。這是前置缺失的安全拒絕證據，不列為 M5 通過或修復完成。
- 下一步仍為取得 F12 前置及測試教會清理交接、同輪資源基線，並於整合鎖釋放後整合精確清理候選。


2026-12-16 01:01 Asia/Taipei (UTC+08:00) 已透過共用安全入口定向重跑 G3LeaveChangeOrderSchemaTests，Release net10.0 10/10 通過，0 失敗、0 略過。CR-A-012 版控基準檔存在且 SHA-256 為 CE1CD74979CB4498D6DDD3F1E0E715A1C6E21317EBDDEAF5FF7E1E42787D4D02，未使用其他快照。TRX C:\ProgramData\SpeechMessage\evidence\gs2\closeout\cr-a-012-baseline-20261216\tests_net10.0_20261216010150.trx，SHA-256 424309F1C2C55F88328B326828663FF22908339A240DD79BC3A7ABB5CA0C78E2。本次未觸發待線 C 提供基準條件。M5 仍待 F12 前置、教會清理交接及資源首末基線。
