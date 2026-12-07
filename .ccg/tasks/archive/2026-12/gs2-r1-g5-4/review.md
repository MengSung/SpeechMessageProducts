# G5-4 營運演練　本地檢查

2026-12-06 19:48 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。已檢查就緒入口權限、一般故障與忙碌、原 F4 保留時程、資源交易與清理證據責任。實際 IIS、正式監控與 F12 讀回待補。

2026-12-06 22:44 Asia/Taipei (UTC+08:00)｜自動測試通過（實機待補）。整合候選 720bb7f4a 與串行全方案 Release 的 4eb897078 只有 G5-3 文件、任務與進度資料差異。建置成功，逐份核對 32 組 TRX，共 15,163／15,163，零失敗、零略過。含 Gs2Sql、EiSql、13:16 Windows 匯出讀鎖及持續讀鎖案例。摘要 C:/ProgramData/SpeechMessage/evidence/gs2/G5-4/r1-final-4eb897078-20261206/summary.json，SHA-256 832BFA6AE4AA270C78AD043D10A7486DC14E26F7F5D1DE9E3B006162037F730A。

同一程式的 PreserveConfiguration 乾跑完成，遠端驗證仍待。以最後一次登錄部署 dac8643a4 的公開組態作比對，G5-4 唯一設定差異為 ReadyMonitoring:AllowedSources。現行等值守門僅有 CX-033 精確例外。沿 GS2-B-R1-G54-READY-RETENTION-001 由線 C 交付單欄位保留組態遷移、就緒來源與回復收據。乾跑與比對 deploy-preflight.json，SHA-256 FB59AEA28CC7D6E7BA4CFD4C8CACDEC1B295BE24B906C7CB7C02EB0BA3A940B5。

實機待補：原站保留組態的監控來源交接、線 C 監控腳本、核定工作正式排程及 F12 同 Channel 一小時停用與清理。外部雙模型審查因供應商額度不足未完成。詳 R2-B-037～039。

2026-12-07 13:47 Asia/Taipei (UTC+08:00)｜M6 步驟 4、5 同版定向 54／54，零失敗、零略過。宮格逐版讀回及容量 23／23，就緒來源、排空、到期草稿及記錄輪替 31／31。現站 200／403、組態遷移與回復、實際監控腳本、正式排程及 F12 一小時停用清理仍待。

回執 SHA-256 F5DDDDB3EC11CE7999C43A760FD8BB2E47A818CB79C489DE959C3651BCB81B39。[M6 離線驗收摘要](<C:/ProgramData/SpeechMessage/evidence/gs2/G5-4/m6-ops-evidence-20261207-134646/summary.json>)
