# G4-5 電子發票　本地檢查

2026-12-06 19:30 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。同帳期賣方變更重現會重複開立意圖，已把原賣方固定到權威帳期原意圖並增隔離回歸。實際 Host、SQL、帳期投影與 E0 待補。

2026-12-07 14:20 Asia/Taipei (UTC+08:00)｜既有 Release 本機定向 62／62。已核對共通六態與 phase 12 四個顯示選項。Unknown 與 ManualReview 的候選投影保留待查，原共通通道號、票號和存證證據仍須從同一權威讀回。正式帳期原子版次與相同事件回執待 C、A。外部雙模型審查因供應商額度不足未完成。

回執 SHA-256 F2B2A2C827E435076C9468E0A4005CAAF90C2DFA4E7F691DF366C41883B14254。[定向測試與候選對照](<C:/ProgramData/SpeechMessage/evidence/gs2/G4-5/phase12-invoice-projection-20261207-141856/summary.json>)


2026-12-14 02:08 Asia/Taipei (UTC+08:00)｜本地實作檢查：未提交的 G4-5 LiveGS2 測試加入限定 goodshepherd20／g201 的正式帳期 adapter 寫入、逐欄讀回、同版重送、唯一原鍵對帳與精確清理。修正入口缺少 Onboarding 測試命名空間、xUnit ConfigureAwait 分析器違規，以及清理錯誤不得從 finally 拋出的問題；清理使用獨立兩分鐘取消期限。

定向離線 Release 17／17 通過。LiveGS2 經 Invoke-Gs2ProjectTest.ps1 1／1 通過，TRX SHA-256 1281E28D5AB4B2203CBA003C5CE6EA7D16C58241C56E7842E32F49F8D723BB11。受限回執 CleanupConfirmed=true，OperationFailureType／CleanupFailureType 均 null；鎖檔已釋放。外部雙模型審查因供應商額度不足未完成，沒有標示為通過。

2026-12-14 14:48 Asia/Taipei (UTC+08:00)｜InvoiceHosting 在已驗來源、帳務權威與共用帳本齊備時組合 BillingInvoiceAuthority／BillingInvoiceLedger。平台測試賣方、金額與原事件逐案比對，結果未知按原號查回。線 A 原交易與來源綁定、E0 與測試字軌仍待實機。 安全入口 Release 32/32。C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/invoice-host/tests_net10.0_20261214144406.trx SHA-256 52EB430ED54B9A86F0FEEB1A5E3F9E2D71EDB3D4079212C3A599681AF7EC2B0F。外部雙模型審查因供應商額度不足未完成。
