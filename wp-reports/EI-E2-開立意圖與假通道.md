# EI E2 開立意圖與假通道驗收

2026-12-02 13:29 Asia/Taipei (UTC+08:00)｜線 A。驗收程式提交 `085a92a2b2a71068340a3e1d4cdc8926da6168ad`，起點 `09bf0b8aefd99660cff6566ce2a26559b59ad6e7`。所有證據來自離線或本機 LocalDB。

| 驗收 | 預期與結果 |
|---|---|
| `Issue_SameSource_Concurrent20_CreatesOneInvoice` | 二十個並行請求只留下發票、明細、原始開立操作和工作各一筆，所有回覆的發票 ID 與通道訂單一致。通過。 |
| `Issue_DifferentSourceSameContent_CreatesTwoInvoices` | 同品名、同金額、同內容但來源不同，各保有發票、明細與原操作；再次讀回分別匹配自身。通過。 |
| `StateMachine_IllegalTransitions_AllRejected` | 十一種狀態的一百二十一種配對均與明列允許表一致。通過。 |
| `Fake_Accepted_MarksIssued` | 保存已驗證的合成號碼與四位隨機碼。通過。 |
| `Fake_KnownRejection_MarksNeedsFix` | 保存已知拒絕代碼與去敏說明原文。通過。 |
| `Fake_Timeout_MarksUnknown`、`Fake_Malformed_MarksUnknown`、`Fake_LostReplyAfterAccept_MarksUnknown` | 三種情況皆 Unknown，票號與隨機碼保持空值，同一租約只有一次能送件。通過。 |
| `Fake_DuplicateOutOfOrderCallbacks_SameFinalState` | 存證後收到舊拒絕、舊開立與重複存證，狀態及原號碼保持。通過。 |
| `Validation_NegativeTotals_Rejected`、`Validation_LineSumMismatch_Rejected`、`Validation_CarrierDonatePrint_Rules` | F0401 負彙總、明細與總計不符、交付欄位衝突一律拒絕，五種合成選項均有驗證。通過。 |
| `Fake_NotRegisteredInProduction` | 正式環境的容器無法解析假通道。通過。 |

補充證據包括跨賣方相同來源互相不可見、Outbox 寫入失敗整套意圖回滾，以及先收到拒絕再收到權威開立時與反序回執收斂。SQL 死結只有明確收到 1205 才用同一原候選有限重試。送件前先在交易保存需查詢旗標，直接送件入口會拒絕再次送出。授權來源重送沿用原意圖，資料庫保留最初提交的內容。

## 自動閘門與審查

- Release 建置通過。SHA-256 `582316FA25DEBA97F76EEFE78DD47CF91FDC329BDE46C1715FB92CB3F04C8345`。
- 全方案指定篩選含 EiSql，11695 項通過，0 失敗。SHA-256 `4E6A52C5E6DF17DAD1D32FAC86B137664EA01DE83750B64A241B1FC163DC5757`。
- 本包定向核心測試 43 項通過。SHA-256 `352237185F870BAA1DFBECA9DA0A03E11FE29E96F96C1754CCBE53C632982355`。
- 檔案說明、編碼及六個電子發票專案的方案清單皆通過。
- 單模型（使用者指定 ClaudeOnly）。審查無 Critical／High。已核對同步 E8 前後的 E2 程式差異逐字相同。摘要 SHA-256 D021D3534C32E9CDF9B0F966A2F9DA4D553DE2C16825000E608B5639CE4538A3。
- 前置分析經共用入口完成 Claude 部分。Gemini 重試收到 HTTP 503；本包正式放行審查依計畫使用 ClaudeOnly。
- 審查中的兩項非阻擋觀察已納入 E3：租約逾期後借原操作查詢，以及相同 Unknown 對佇列退避的推進。

## 實機待補

本包使用真 LocalDB 及合成假通道，沒有財政部測試平台驗收項目。背景領件、權威查詢、重試及存證期限由 E3 驗收。

## 賣方範圍補驗

2026-12-02 13:59 Asia/Taipei (UTC+08:00)｜修正提交 9d6a187cfb2d062b55965f0bf911c6962aada013。混用他租戶、產品、種類或賣方識別時，原發票與原操作皆回傳空值。回執交易核對相同範圍，條件不符不更新。Issue_MixedSellerScope_CannotReadInvoiceOrOperation 先由 LocalDB 重現，再於修正後通過。

- Release 建置通過，SHA-256 D4B6E47944570AC741EB9608CD069B192E5027D0018A47C808CEFB409C9FD462。
- 全方案指定篩選含 EiSql，11723 項通過，0 失敗。SHA-256 EDE830E492BED5CE7B1C157296A7A635A61D0D5E39E8A843E9D76387D07A7219。
- 核心定向 44 項通過，SHA-256 FF00CA4C386F972B1143C05C977520A782807CFD6B2E79B84C186CF4C38052E7。檔案說明、編碼及方案清單通過。
- 單模型（使用者指定 ClaudeOnly）複審無未處置 Critical／High。摘要 SHA-256 3B80EF4AA57ABCC7FA935753974C0F78327622223E9E8BCECBBD5D4BD7BCFE4B。
