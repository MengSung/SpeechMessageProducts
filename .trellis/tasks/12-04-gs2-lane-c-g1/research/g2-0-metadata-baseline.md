# G2-0 結構離線基線

2026-12-04 17:08 Asia/Taipei (UTC+08:00)｜以 G1-0b 既有 goodshepherd20 metadata 匯出對照規劃書 §4.6.2。資料來源為 2026-12-04 15:22 Asia/Taipei (UTC+08:00) 匯出，SHA-256 為 0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C。phase 10 執行前須重匯比對。

四個計畫新實體在該次匯出均未出現：new_caretask、new_carelog、new_greetinglog、new_verse。

| 既有實體 | 樂觀並行 | 匯出中尚未出現的計畫欄位 |
|---|---|---|
| new_present_record | True | new_weekkey、new_source、new_dedupekey |
| new_group_present_weekly_report | True | new_weekkey、new_submittedon、new_nodepath、new_dedupekey |
| new_disciple_lessons | True | new_capacity、new_feeamount、new_enrollstart、new_enrollend、new_coursestatus |
| new_stor_lessons | True | new_capacity、new_feeamount、new_enrollstart、new_enrollend、new_coursestatus |
| new_registration_form | True | new_dedupekey、new_paydueon |
| new_fee | True | new_merchantorderno、new_paymentoutcome、new_providerstatus、new_providermessage |
| new_dedication | True | new_merchantorderno、new_reconciledbycontactid、new_reconciledon、new_receiptyear |
| new_dedication_booking | True | new_merchantorderno、new_reconciledbycontactid、new_reconciledon、new_receiptyear |

共 31 個計畫欄位未出現。資料列衝突與空值筆數須從當次唯讀查詢取得，metadata 無法提供筆數。補值前以正式記錄 ID 建立 legacy:<記錄 ID>，逐筆只補空欄位並核對原值與競態條件。非空重複值須列出衝突數並進入處置。

phase 10 交付仍待 G1-0b、當次匯出、六個檢視宣告、唯讀衝突與空值統計、必要補值、只新增計畫及 LiveGS2 讀回。

2026-12-04 18:07 Asia/Taipei (UTC+08:00)｜核對部署工具行為。現有共用層載入要求組成檔相同 ActivePhase，phase 9 的 G1 驗收依賴此版本。phase 10 候選須先在獨立定義驗證並保留三組織的現行 phase 9 清單。後續擴充既有實體時，把新增欄及鍵逐項寫入現行白名單的精確規則。

依現有匯出，六個舊表的候選鍵欄尚不存在，資料補值不能先於欄位建立。第一個只新增計畫先建立必要欄位並讀回。第二步唯讀統計全部候選及重複值。需要補值時用原 RowVersion 條件只補空欄。複驗後才另行規劃建立替代鍵，驗每個鍵為 Active 並讀回六個檢視。第一組候選鍵為 new_present_record、new_group_present_weekly_report、new_registration_form 的 new_dedupekey。第二組為 new_fee、new_dedication、new_dedication_booking 的 new_merchantorderno。

2026-12-04 18:18 Asia/Taipei (UTC+08:00)｜舊值回填核心以規劃書 §4.6.2 的六組單欄鍵為範圍。收費單的訂單編號上限是 40，故完整 GUID 採 32 位十六進位表示，保留 legacy: 前綴後總長 39。離線盤點不輸出 ID 或鍵值。偵測任一表的既有重複值或候選碰撞時，六表均零寫入。套用只補 null 或空字串，以伺服器列版本保護並行寫入。部署入口、發布後欄位驗證、當次實機統計與索引讀回待續。

2026-12-04 18:25 Asia/Taipei (UTC+08:00)｜部署工具 backfill-legacy-keys --org goodshepherd20 預設唯讀，--apply 才持同組織部署鎖及更新。命令先驗六欄的已發布字串與核定長度，套用另要求可更新及樂觀並行。合成測試已走過實際 CLI 分流，實機使用仍依 G1-0b、當次匯出、欄位先行部署及協作鎖順序。
