# G4-2 試用轉正取消與名額釋放 本地檢查

## 2026-12-10 09:35 Asia/Taipei（本地複核）

- 本地檢查：`D365TrialLifecycleStore` 對六個目標 Published metadata 先行守門。CR-A-015 兩個支援實體須符合暫定 Primary ID／Name、Owner／Audit／RowVersion、必填欄位、RequiredLevel、型別、Account Lookup 與精確 Active key；任何 gate 不符都不能觸碰業務列。四個 authority 在 metadata 全部符合後仍回固定契約拒絕，因此沒有假報持久操作成功。
- 驗證：G4-2 metadata gate Release 34／34；完整 Web.Tests Release 2,430／2,430，零失敗、零略過；文件守門 3,269 檔零失敗；五個 G4-2 修改 C# 檔 UTF-8 無 BOM、純 CRLF、末尾 CRLF；`git diff --check` 通過。
- 實際邊界：CR-A-015 的世代欄與五個旁表均未有本輪 Published SDK 讀回。兩個支援實體 RequiredLevel、Choice 標籤、Lookup cascade 與 F12／F4 同交易入口仍待線 C 核對。沒有連 D365、銀行或 LINE，沒有建立測試資料或沙箱訂單，CX-004 未知原單未碰。
- 外部雙模型審查因供應商額度不足未完成。未呼叫外部模型，本地結果不代表雙模型審查通過，也不代表 G4-2 或第一輪交付驗收完成。

## 2026-12-10 10:06 Asia/Taipei (UTC+08:00) 候選欄位形狀續驗

- 加嚴 CR-A-015 支援表 gate，檢查 String 最大長度、UTC due 欄的 UserLocal／DateAndTime、四組 Choice 固定候選值，以及必填 RequiredLevel。新增長度、時間語意與 Choice 漂移故障向量；G4-2 gate Release 38／38 通過，業務列讀寫仍為零。
- Choice 的繁體中文 LCID 1028 標籤及所有欄鍵仍待線 C 新鮮 Published metadata 讀回。所有權威介面仍 fail closed。
- 外部雙模型審查因供應商額度不足未完成，沒有呼叫外部模型或標記通過。

完整 Web.Tests Release 2,434／2,434 通過；文件守門 3,269 檔零失敗、ProgressPage 28／28、I18n 資源產生檢查 9 檔通過。以上均為本地檢查，不含 D365 或 LiveGS2。

2026-12-06 18:37 Asia/Taipei (UTC+08:00)｜候選 c4bd5e394，合併與推送仍待本包整合次序及 05 §4 門檻。

- 本地證據：Release Core 雙目標各 694，其中定向 10；Web F4 原試用鍵與 F6/F8 核驗 56。原單 P/C 互斥、同名額 30 天、雙教會清理與確定排空。
- 第二輪待補：R2-A-027～030；永豐 P/C 原單、F4 保留教會具名授權、精確回收和測試讀回。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終交付驗收續列待補。
## 最新離線驗證

2026-12-06 18:46 Asia/Taipei (UTC+08:00)｜候選 c4bd5e394。

- 結果：Core Release net10.0、net48 各 694，Lifecycle 10；Web F4／Composition 56。覆蓋原意圖、同名額保留、同 Channel A/B 清理與不同 scope 拒絕。
- 外部雙模型審查因供應商額度不足未完成。付款、權限、跨教會與資源安全的外部審查及最終交付驗收待第二輪。
- 待補：保留中租戶目前被通用 F4 scope validator 全略過，報告列專屬工作權威接線待補。沒有做 P/C、D365 回收或真人通知。

2026-12-07 07:51 Asia/Taipei (UTC+08:00)｜Release 全方案 32 組 15,371 項通過，零失敗、零略過，LocalDB 前後皆為零。候選 20e5a0db5 與清理重複歷史後的 dbb3bd71e 檔案完全相同。測試日誌 SHA-256 2057C9C3A94B8758EAECE985D4B452703BD89CD0B311AB36C6E69830CBAD7787，回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/gate-20e5a0db5。仍待依序整合與 M4 第一輪模擬回執。外部雙模型審查因供應商額度不足未完成。

2026-12-07 14:36 Asia/Taipei (UTC+08:00)｜整合 a74d034fe 上含 CX-037 守門及 G2-5 QR 測試修正的候選 383212fcb，Release 全方案 32 組 15,387 項通過，零失敗及略過，LocalDB 前後零殘留。第一輪整合仍待 M4 完整模擬回執與乾淨共享基底。 G4-2 依序接 G4-1。 外部雙模型審查因供應商額度不足未完成。

回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-2/gate-383212fcb/test-summary.json，SHA-256 A5126EFBB87882643CDE3C192FB7D8D7AC2EA30CC3436F73D0D3F91D394F64C3。
