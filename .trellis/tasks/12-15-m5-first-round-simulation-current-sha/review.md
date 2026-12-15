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

2026-12-16 02:40 Asia/Taipei (UTC+08:00)｜最新本地驗證

- M5 精確清理修正已於 `e528ca2ddc853bf77b6be9a3b44aba6ca61b525c` 推送線 A 遠端；測試 Web 狀態案例 2／2 通過。
- F4 九值生命週期現行基線測試 30／30、ScheduledJobScopeValidator 49／49 通過。
- G4-2 四 authority 的完整 Host 組合測試 1／1 通過；此為離線、合成 SDK lease 測試，證明缺契約時受控錯誤且不回 503，不代表 D365 實機寫入。
- 文件說明守門 3,586 檔／0 失敗。Release 建置輸出含既存 `ChannelCredentialExecutor.cs` CS8632 警告。
- 外部雙模型審查因供應商額度不足未完成，未呼叫或重試，不能記為通過。
- M5 LiveGS2 尚待線 C 交付 F12 manifest、測試教會及權威清理交接與同輪資源首末基線；90 維持「待判定」。
