# E4 作廢、折讓、註銷重開與期別規則

2026-12-02 17:06 Asia/Taipei (UTC+08:00)｜E4 完成離線驗收。本包起點 `2dac69247eeb65efc4298e663714c2fa3443b76f`；功能與修補提交依序為 `bc9502e9c`、`9fd853fbd`、`1511344b1`、`96cfcca9e`、`fc2e6cd94`、`70434eca8`、`d9090f0a1`。最後候選 `d9090f0a1de74a0e8c6fd049c0278f9a6c64268a`。

| 驗收條件 | 結果與證據 |
|---|---|
| `Refund_FullBeforeCutoff_RoutesToVoid` | 通過。全額且仍在作廢截止內選作廢。 |
| `Refund_AfterCutoff_RoutesToAllowance` | 通過。截止後選折讓，不把逾期資料修正轉成退款。 |
| `Refund_Partial_RoutesToAllowance` | 通過。部分退款選折讓。 |
| `Refund_DataFixOnly_RoutesToCancelReissue` | 通過。只修資料且未逾期才選註銷重開。 |
| `Void_AfterCutoff_Rejected` | 通過。臺灣時間截止時刻可作業；逾一毫秒即拒絕。預設次期首月 7 日 23:59:59 為計畫值，待 E0 正式確認。 |
| `Allowance_WithoutConsent_CannotSend` | 通過。缺少買方同意證據時不進 SQL。 |
| `Allowance_ConcurrentCumulative_CannotExceedOriginal` | 通過。LocalDB 同發票兩筆競爭，只允許不超過原發票及明細金額的折讓；同一穩定 ID 可讀回同一操作。 |
| `Allowance_TypeIsAlways2` | 通過。產品值及持久化列都固定為 2；16 字元單號由穩定 ID 雜湊產生，符合 MIG 4.1 表 4-5 的 1 至 16 字元範圍且重試不改值。 |
| `CancelReissue_KeepsNumberAndDate` | 通過。註銷前不可重傳；註銷確認後以同一發票號碼及日期重傳，買方快照不同或開立日期不同的回執不被接受；同一重傳階段可在重入後取回。 |
| `CancelReissue_ReissueRejected_AfterCancellation_GoesToManualReview` | 通過。已註銷後重傳遇已驗證明確拒絕轉人工，不產生新票號；遲到的首階段拒絕不得把已註銷原票回復成可用狀態。 |
| `Allowance_KnownRejection_ReleasesReservation` | 通過。未驗證拒絕不接受；已知代碼的已驗證拒絕才釋出折讓額。已成功的作廢折讓操作不接受遲到拒絕。 |
| `TrackRange_Concurrent50_NoDuplicateNumbers` | 通過。LocalDB 50 路並行取得連續唯一的測試號碼，下一號未超出界線，所有未開立保留均可追查。 |
| `TrackRange_WrongPeriod_Rejected` | 通過。錯期、混入其他賣方產品不得取號，下一合法呼叫仍得到原第一號。 |
| `BlankTrack_UnusedRanges_IncludeSkipped` | 通過。純值運算保留並合併明確未開立的連號區間，重複跳號拒絕發布。 |
| `BlankTrack_UnknownAllocatedNumber_IsNotReportedAsBlank` | 通過。LocalDB 證明未知號碼及 `NeedsFix`（此狀態仍允許同操作以權威成功收斂）的連結號碼會阻止整期 E0402 清冊發布，不會被聲稱為未使用。當期或未來期別拒絕查詢。 |
| `Period_YearMonth_IsRocEvenMonth` | 通過。假時鐘涵蓋臺灣日界、月底及民國偶數月跨年。 |

## 整體守門

- Release 建置通過，0 錯誤；完整輸出 SHA-256 `2C37E7365B0C418E2164A6CA658D3DFD7CCA9CE2B4452D602D2604C27570EA91`。
- 在同步 E5、E9 後以計畫指定篩選執行全方案測試：32 個測試專案、11,783 項通過、0 失敗；完整輸出 SHA-256 `7936680B1E1A2CAD2A5C30F41B55EBF6A3B399FA4F2D6B51F357C8A4DD4DD42E`。
- 檔案說明 2,465 個檔案通過；變更檔案 UTF-8／CRLF 檢查通過，涵蓋 19 個檔案。
- `SpeechMessageProducts.sln` 專案清單通過，未新增專案或變更方案。
- 單模型（使用者指定 ClaudeOnly）複審無 Critical／High；摘要 SHA-256 `CB1A3A090C7E35C726D275F098409F441E1267873A43BA599F3AFF452195D310`。

## 保守界線與待確認

- 本包所有結果都是本機 LocalDB、假時鐘及離線合成通道，沒有財政部連線或正式字軌。
- `NeedsFix` 尚可接收同操作的權威成功證據。因此它與未知、待人工等未終局狀態一樣會阻止整期空白字軌清冊；如有此類案件，E0402 不會發布部分清單。這避免在 late authoritative success 後，把已使用號碼申報為空白。
- 次期首月 7 日 23:59:59 作廢預設值及註銷重開是否沿用原通道訂單編號，仍受 E0 官方書面答覆／傳輸規格限制。本包只驗證離線契約，不能視為正式規格或平台驗收。

## 實機待補

E4 沒有指定 `LiveEI` 項目，本包不連財政部平台。E9／E10 依 E0 測試網址、註冊與官方格式條件進行的實機驗收仍待完成；本報告沒有宣稱任何平台結果。
