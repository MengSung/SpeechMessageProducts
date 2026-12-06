# CR-A-009｜課程教會歸屬與並行占席讀回

2026-12-06 17:39 Asia/Taipei (UTC+08:00)｜核對 goodshepherd20 已發布中繼資料及線 A 的 G2-5 接線。雜湊 B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36 的當次 SDK 匯出在 `C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/gate-bdd035b42/metadata-before-preflight.json`。

| 範圍 | 已發布讀回 | 判定 |
|---|---|---|
| 課程教會 | `new_stor_lessons.new_account_new_stor_lessons` 指 account。`new_stor_lessons.new_new_disciple_lessons_new_stor_les` 指 `new_disciple_lessons`。兩課程表仍 UserOwned 且支援 RowVersion。 | `new_stor_lessons` 的 account 必須是同教會。`new_disciple_lessons` 無直接 account 欄，既有教師、會友或名單連結不足證明課程租戶；也不能由任一舊子課程推定。 |
| 報名同案 | `new_registration_form` 維持 OrganizationOwned，Contact 和 roll card 欄已存在，Active 單欄鍵為 `new_ak_registration_dedupe`。`new_stor_lessons.new_registration_form_new_stor_lesson` 是正式 Lookup。 | 選擇目前課程時須比對組織、教會、課程實際類型與 ID、正式會友。既有代碼或空值不直接認領。 |
| 收費原單 | `new_fee.new_disciple_lessons_new_fee` 與 `new_stor_lessons_new_fee` 各指正式課程，`new_contact_new_fee` 指 Contact。`new_ak_fee_orderno` 為 Active。 | 每個原報名只保留原商戶訂單與同一費用列。未知先查原單，逾期回補須證明原報名仍可取消及費用沒有尚待權威查詢的付款。 |
| 防漏資料 | 既有容量／報名數及課程、報名、收費的 RowVersion 可以提供條件比較。舊來源使用自己的流程。 | 無證據證明所有 writer 在同一 scope 用相同版本仲裁，或 `courses.manage` 教會級 Create／Update 已在有效角色實機授權。C-013 的直接必填 `new_tenantid` 不能從別表推定適用。 |

【暫定】保留舊三表所有權與呼叫契約。先試映射 `new_stor_lessons` 的真教會以保留原資料動線，並以只新增的 GS2 受稽核 UserOwned 資料結構提案處理所缺的權威教會、占席、回收及付款關聯。可信教會必填 account Lookup；每個正式課程的占席條件須使用固定課程類型、主鍵及版本，同人重送用教會＋課程＋Contact 的伺服器識別。旁表所保存的原報名及費用 Lookup 僅允許同教會原案。套用前須先由線 A 對齊名額關聯與既有 writer，不能以旁表取代未核對的舊計數。F8 只驗 `courses.manage` 的教會級角色結果，角色有效範圍未核對時維持拒絕。

正式驗收需有兩程序同搶最後一席、不同教會同課程樣例、回應遺失保留原報名與費用、已確認繳費擋逾期釋放、未明付款只查原單、角色撤權以及逐鍵回收。此次只讀結構與版控，無欄位套用、回填、權限擴張或實際占席。
