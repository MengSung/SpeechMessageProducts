# E6 查詢與後台 API、買受人資料、中獎對照

2026-12-02 19:50 Asia/Taipei (UTC+08:00)｜E6 完成離線自動驗收；同步 E10 後基準 3e0a883e1060dac354b0d4dff84ee8e9ba0fb777，功能候選 cc7bd3f6fd579f84cc64ba2f688611d2198fa41a。

| 驗收條件 | 離線結果與證據 |
|---|---|
| `List_DuplicateStableId_FailsClosedAndAlerts` | 通過：重複穩定識別拒絕整頁，固定告警 6101 恰一次。 |
| `List_SameNameDifferentIds_BothReturned` | 通過：不同資料庫 ID 的同名列均發布。 |
| `List_OtherSeller_NotVisible` [EiSql] | 通過：LocalDB A／B 頁面、同時刻 GUID 排序、無跳頁、字軌只計同賣方當期同環境。 |
| `Timeline_ShowsEveryStepWithEvidence` | 通過：已有的驗證及開立證據依時序呈現，無證據不補造；LocalDB 另核對建立及實際持久事件。 |
| `Health_Lights_FromFakeClock` | 通過：假時鐘越過明確黃／紅界線，核對七天憑證門檻及存證倒數。 |
| `BuyerPreference_PlatformUnavailable_SavedAsPending` | 通過：平台傳輸故障保留待確認；無輸出原始敏感值。另驗證重新查詢及 SQL 資源排空。 |
| `BuyerPreference_PlatformSaysNotExist_Rejected` | 通過：平台明確不存在才拒絕，未觸發 SQL 寫入。 |
| `Award_E0504_MatchesOwnInvoicesOnly_PaperTypeFlagged` [EiSql] | 通過：同賣方匹配，Y 另計需處理，他賣方不寫入；來源故障不部分發布。 |
| `Recon_MissingAndExtra_CreateDifferences` [EiSql] | 通過：缺少與多出各一筆，重試仍僅兩列，持久參照不含來源明文。 |
| `Endpoints_WithoutScope_Return401_NoData` | 通過：六個實際註冊路由回無本文 401，不解析賣方或資料依賴；PUT 不讀本文。 |
| `Endpoints_ResponseContainsNoSecrets` | 通過：成功偏好回應只帶遮罩，解析故障回無本文 500；不回傳完整合成載具、統編、信箱或秘密參照。 |

## 品質閘門

- 定向 Release 驗收 32 項通過，未排除 EiSql。
- ClaudeOnly 首跑與重跑均由供應商額度阻擋，`quotaBlocked=true`、無完成後端；未取得外部審查，不宣稱已複審通過。摘要 SHA-256 `A4851415D8099CF9EFD5D1AF4DFE043B62CF7A5D27603174F6DA4E7E142815C0`、`D02E00D65119F4A87828F766BC03DA927362F3377EB59852F944FA9BFB7C2BA6`。

- Release 建置 0 錯誤，SHA-256 `E0ACF9594CF2D1F1833F58614375EDEA523E05273735EE6B1A5CDD5F25F6AF36`。
- 計畫指定篩選、含 EiSql 的全方案測試：32 組，11,820 通過、0 失敗、0 略過；SHA-256 `1457465AFF0EEFA15FC2C223D4DD61D5425FEBBED3EA7513A7CA0DBCE26B3EFC`。
- 檔案說明 2,491 個檔、編碼 28 個變更文字檔、方案清單與 28 項進度頁檢查均通過。
- 依 02 §4 使用本機自審：授權先於資料處理、SQL 重驗賣方、同時刻游標使用一致 GUID 比較、重複候選拒絕、固定診斷／回應、短連線與交易排空；E6 無正式端點或配置變更。引用的獨立隔離清單不在此分支，依 AGENTS.md 及 00 §2 列出的隔離、資源及放行項目逐條核對。

## 已知限制

- 產品 Host 必須供應已驗證賣方／買方參照、受控 HMAC 金鑰及健康門檻；本包不替產品接上畫面或正式收費。送件前重驗提供可信呼叫入口；實際產品串接必須以將送出的當次快照呼叫，不重用舊結果。
- 時間軸不製造未持久化的步驟；缺少實際事件或證據時不宣稱有完整的營運紀錄。作廢倒數須由 Host 提供與實際作廢一致的截止政策，不把離線預設當官方規則。
- 對帳已驗收產品帳冊與發票的缺少／多出。平台 SummaryResult 的權威關聯、每日排程接線與產品帳冊接入尚未完成；不猜測報文、日期或批次對應，也不宣稱已完成三方對帳。

## 實機待補

E6 無獨立 LiveEI 項目。外部平台查詢、中獎實檔與平台彙總需待 E0／E7／E8／E9 提供可信格式及測試平台條件後另驗。本包只用 LocalDB、假時鐘及合成資料，未連財政部平台、未用正式字軌。
