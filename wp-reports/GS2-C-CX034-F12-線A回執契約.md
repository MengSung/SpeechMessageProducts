# CX-034 A　C-041 受限測試建戶與 F12 回執（線 A）

2026-12-06 12:50 Asia/Taipei (UTC+08:00) 核定隔離離線候選。接 GS2-C-CX022-F12-IMPLEMENTATION-001、GS2-A-CX022-PRODUCT-CONNECTION-001。限固定 goodshepherd20 組織、正式線 A 測試用途 g101–g199，或當輪已授權 M2 清冊唯一 g001–g049 代碼。普通 C-041 核准、建戶與原案重送沿現行契約。

| 接點 | 受限資料與處理 |
|---|---|
| 原案識別 | 用同一案件 GUID、權威案件版本、處理用途、回合與伺服器核定的操作者範圍。C-041 由簽章 Host 送既有建戶欄位的受限分支；瀏覽器不持作業憑據。 |
| Reserve 與建戶 | 保存穩定 Reserve、Create 操作 GUID，各自獨立；重播用原值。回執含正式 ReservationId、CAS 世代、權威 UTC 及期限，建戶回執含 AccountId、原案件 Lookup、正規測試代碼與 Account RowVersion。受保護建戶只能經 F12CreateReservedAccount 的同步父 Action 與精確子 Create 守門。 |
| Confirm | 帶正式 ReservationId、原案件和 AccountId、原 Confirm 操作 ID 及預期版本。在同一權威交易保存旗標及不可變的 ConfirmReceiptId、確認 UTC、原帳戶列版本與當時保留世代。重送先查原回執及當前帳戶歸屬與旗標，舊預期版本或已過期不阻擋合法已提交回執，歸屬／旗標變更或進入清理即拒絕。 |
| 回覆遺失與衝突 | 依同用途、操作者範圍、原案件／保留／動詞操作 ID 查回。未知先回查，禁止建立新保留或另發建戶／確認。只有已驗證同案、同碼、同原 Lookup 的已提交結果能前進。衝突／無證據／待清理結果保留舊意圖。 |
| 清理 | 各次交回同一原案件、ReservationId、AccountId、原 Lookup、各作業 ID、回執及當輪可證關聯主鍵。依原 CleanupOperationId 重入，伺服器自行核對正式主鍵及資源基線後才退休。身分、原保留與狀態錯配即保持待補。 |

請線 A 核對 D365TenantApplicationAccountLookup、ReviewService 及簽章 Host 的回執消費點，涵蓋一般 C-041 零變更與未知結果沿原回執的行為，回覆共用契約審查。現行 Host 尚無此接線。請保留原會眾／教會資料與既有欄位，真實主鍵與私有資料只經原受限管道傳遞。

線 A 既有接線回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-2/cx022-product-connection-20261206-094151/verification.json，SHA-256 3D2659BC4E235A3C72EB1D753DCC59B525DE70B7977F32C7816525682AEA44B5。實作候選僅供離線檢查；共用實作審查、合併、D365 套用與 M2 分別依已有放行條件。外部雙模型審查因供應商額度不足未完成。
