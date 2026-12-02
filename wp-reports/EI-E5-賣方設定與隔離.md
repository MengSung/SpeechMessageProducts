# EI E5 賣方設定、模式與隔離

2026-12-02 14:48 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `2311eb3c1e0a15047b74c7c21905f634cbbd58ca`，整合驗收基準 `8a47a1c8b288775c47b7341be92f85c488d38df3`。

| 自動驗收 | 結果 |
|---|---|
| `Isolation_TwoSellersConcurrent_NoCrossRead` | 合成同產品 A／B 租戶並行開立。相同業務來源在不同賣方各自唯一；混用 ID、租戶或產品大小寫讀不到其他賣方。 |
| `Isolation_OutboxClaim_NeverReturnsOtherSellersWork` | LocalDB 並行領取只回各賣方工作。區隔錯產品、跨賣方釋放及過期版次。同一賣方仍能釋放自己的原租約。 |
| `Resolver_CallerSuppliedSellerId_Ignored`、`Resolver_UnknownScope_FailsClosed` | 主機驗證過的產品及租戶決定權限；以他人賣方 ID 作資料只進自己的範圍，不存在的租戶無業務寫入。 |
| `CredentialRotation_OldEpochWork_NotSentWithOldSecret` | 同賣方借用持鎖時輪替拒絕，另一賣方可獨立輪替。廢棄密鑰緩衝歸零；版次增加與重排同一交易，保留原操作、查詢標記及下次派送時間。舊版無法再借用，且新版不能以另一份參照取得材料。 |
| `ModeA_TenantSeller_TransmissionDisabled` | 租戶賣方建立開立資料，但傳輸一律拒絕。固定原因「待財政部答覆」。 |
| `ModeB_PaymentProvider_RegistersWithoutSending` | 只接受已有發票號碼及開立日期，保存原值；未產生開立或送件工作。 |
| `ModeC_RegisterExternal_DuplicateNumber_Rejected` | 同來源重試讀回原發票；不同來源登錄同一發票號碼時，唯一限制拒絕且只保留原列。 |
| `ModeD_RequestIssue_CreatesNothing` | 結果為 `NotApplicable`，發票、操作及佇列均無寫入。 |
| `Diagnostics_NoSecretsOrFullPersonalDataInLogs` | 擷取實際 `ILogger` 格式化內容。載具末四碼、電子郵件網域與買方名第一字分別保留；完整值和秘密均未出現，異常輸入使用固定遮罩。 |

E2 候選曾能以真實賣方 ID 搭配錯誤租戶讀回。線 B 以 LocalDB 重現，線 A 負責修正；本包留有回歸斷言。

## 自動閘門與審查

- Release 方案建置通過。SHA-256 `61320131929B7A1D5F1857AC0DA19F22E6975590F3C23A391A168B4E905B6A29`。
- 全方案指定篩選（含 EiSql）11746 項通過、0 失敗、0 略過。SHA-256 `540647D2BAA67A67EC73239F797BE12457A34DCD7F5043BB3D4EB6D7BA009AC3`。
- 本包定向測試 10 項通過。SHA-256 `B7B56009F9B295FB5016B672156A2DB657D6E49F36A14A527419AA0CD6C5B070`。
- 檔案說明、變更編碼、方案清單均通過。SHA-256 依序 `1CBBB0A8EF61D70BEE77C002DAAB92F994F7DB3B394B62D06DFFBC8A0D98DE1F`、`33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）。未解 Critical／High 為 0。SHA-256 `621DA332112B5646FF179710232EFE1EE127FAF49F8346BDC67B6F4AEFFEA121`。

## 實機待補

E5 的驗收使用本機 LocalDB、可信主機替身和合成秘密。租戶代傳維持關閉，待財政部書面答覆。
