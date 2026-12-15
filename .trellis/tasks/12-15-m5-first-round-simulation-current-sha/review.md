# 本地檢查記錄

2026-12-15 22:25 Asia/Taipei (UTC+08:00)

- 整合 SHA `0bddf85b8ab49532d492b232ddf44fd89af67752` 上，安全入口定向測試 4／4 通過，0 失敗、0 略過。
- 檢查 M5 報告與 90 均明確保留「待判定」，不把離線測試寫成 LiveGS2。
- F12 測試教會／權威交接、資源首末基線、精確清理與同 SHA 測試站／本機全 Host 回合仍缺。
- 外部雙模型審查因供應商額度不足未完成，未標示通過，亦未重試。
2026-12-15 22:48 Asia/Taipei (UTC+08:00)｜本地追加核對

- 最新整合 SHA `f264bf01dcd029e076701429cdb55a35420ef3a9` 上，只列舉 `Category=LiveGS2 AND WP=M5`，沒有執行測試。Web/Core/Deployment 相關測試組均無符合案例。列舉回執在 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\live-discovery-capture-20261215\`。
- 外部雙模型審查因供應商額度不足未完成；依使用者指示不呼叫或重試，不標示通過。
- M5 仍有測試註冊、F12 建戶／權威交接、資源首末讀回與精確清理缺口；90 保持「待判定」。
2026-12-16 00:12 Asia/Taipei (UTC+08:00)｜本地檢查

- 新增 M5BillingLiveTests，正式資料端測項具備 F12 manifest 守門、組織／測試旗標／g190–g199 核對、同鍵重播、RowVersion 精確清理及零殘留斷言。
- Release Web.Tests 建置 0 警告／0 錯誤，文件說明守門 3,586／0；ListTests 列出唯一 WP=M5 LiveGS2 案例，尚未執行寫入。
- 外部雙模型審查因供應商額度不足未完成，依指示不呼叫或重試。
2026-12-16 00:31 Asia/Taipei (UTC+08:00)｜本地檢查

- 對照 05 §4、03 §6／§8 與 M5 報告，報告具「第一輪模擬」標題、逐步結果、手機第二輪及 90「待判定」；M2 報告亦符合，未重跑已通過測項。
- M5 精確清理程式修正只在候選提交 `486c55ec9ff646b5cf00bb4391286c9320be698f`，線 A 定向離線 4／4 已有回執；整合 SHA `facfc4dde29e0f351f09a905fd48398182c8e828` 尚未包含此候選。整合鎖仍由線 C 持有，不觸碰共享樹。
- 線 C 最新狀態顯示 F12 父 Action 未註冊／啟用，M5 manifest、教會精確清理交接及同輪資源首末讀回未交付。本次未執行 LiveGS2 或 D365 寫入，避免越過前置閘門。
- 外部雙模型審查因供應商額度不足未完成，依使用者指示不呼叫或重試，未標示為通過。
2026-12-16 00:38 Asia/Taipei (UTC+08:00)｜前置拒絕驗證

- 正式 `gs2-lane-a` 工作樹的安全入口執行 M5 唯一 LiveGS2 案例。因缺少 `GS2_M5_F12_MANIFEST`，案例在 `ReadManifest()` fail closed，1 失敗、0 通過、0 略過；未進 D365 組態或連線階段。TRX 完整路徑 `C:\ProgramData\SpeechMessage\evidence\gs2\M5\missing-f12-manifest-20261216\tests_net10.0_20261216003815.trx`，SHA-256 `E993A2BDB35CDDA7B653E5B8A72D6DAB5C685BB93984DD2E775CBF708BB10FBF`。
- 本次入口鎖執行後已釋放。此為預期的 F12 缺件拒絕，不代表 M5 LiveGS2 通過。建置輸出含既有 CS8632 警告。
- 最初從名稱為 `gs2-g1-1-candidate` 的候選工作樹呼叫 Live 入口，安全入口依工作樹名稱回 `GS2TEST004`，未啟動測試程序或建立 D365 鎖；改由正式 `gs2-lane-a` 工作樹重跑後取得上列 TRX。
- 外部雙模型審查因供應商額度不足未完成，未呼叫、未重試，亦未標示通過。


2026-12-16 01:27 Asia/Taipei (UTC+08:00)｜候選 SHA 續驗

- 安全入口定向 M5 離線 Core 2／2、Web 2／2；CR-A-012 基準守門 10／10。TRX 完整路徑見 wp-reports/GS2-M5-彩排報告.md。
- 版控基準存在，本回合沒有三案因基準缺失失敗。
- M5 LiveGS2 仍受控於 F12 manifest／父 Action 權威交接、測試教會清理及資源首末基線；未進 D365 連線。
- 外部雙模型審查因供應商額度不足未完成，依指示不重試。
