# CR-A-010｜奉獻原單與財務核銷結構讀回

2026-12-06 17:28 Asia/Taipei (UTC+08:00)｜以 goodshepherd20 16:48 當次 SDK 匯出核對 CR-A-010 與線 A G2-6 離線候選 f0ef54aa4。以下是已發布中繼資料與寫入契約邊界。

| 用途 | 已發布讀回與接線條件 |
|---|---|
| 同教會與原案 | `new_dedication.new_contact_new_dedication`、`new_dedication_booking.new_contact_new_dedication_booking`、`new_fee.new_contact_new_fee` 均指 Contact。奉獻及收費單各有指向 `new_dedication_booking` 的 Lookup。認獻和收費單的 `new_offeringcategoryid` 指向 `new_offeringcategory`，類別由 `new_accountid` 及 `new_code` 的 Active 鍵約束。先核對 Contact 的 `parentcustomerid` 為本教會 account，原案、收費單、類別均須對同一教會；三主表沒有直接教會欄，不得用同名或單一 GUID 當範圍。 |
| 三個現有鍵 | `new_ak_dedication_orderno`、`new_ak_dedicationbooking_orderno`、`new_ak_fee_orderno` 均 Active，各自只含 `new_merchantorderno`（選填字串 40）。每次新寫先驗伺服器產生的固定非空原單，三個獨立鍵可以 per-table 拒重；同交易及同教會確認須另驗。舊空值及 `legacy:` 值保留。 |
| 原單狀態 | `new_fee.new_paymentoutcome` 為 100000000 成功、100000001 明確失敗、100000002 未知、100000003 查詢中，沒有 Prepared。既有 `new_merchantorderno` 是訂單號，不保存可信商店設定識別。`new_fee.new_payment_records` 是舊 memo，不足以作商店、原案狀態或防重唯一性的結構證據。`new_paymentintent` 的 `new_ak_paymentintent_tenant` 是教會加用途，現行啟用流程每教會只有一個相同用途，不能供同教會多筆奉獻原單直接共用。 |
| 現金與核銷 | `new_dedication`、`new_dedication_booking` 已有 `new_reconciledbycontactid`、`new_reconciledon`，三主表均支援 RowVersion。實際操作者須為本教會財務 F8、源會友及類別仍在權限範圍，核銷時間取伺服器 UTC。把費用原版、奉獻、原操作唯一稽核與財務核銷一併提交；`new_ak_auditevent` 的鍵為原事件加教會。未取得具名執行權限前保持拒寫。 |

【暫定】保留三表原語意與既有鍵。卡付如沿 `new_fee`，需要新增可持久驗證的 G2-6 專用原單投影，至少區分正式教會、原草稿、同案前次已確認付款（可空）、固定商店設定識別、原訂單、明確整數 TWD 金額、Prepared／Unknown／Paid 與各階段正式版本。優先評估獨立旁表，使其建立牌記與原費用／奉獻同交易。分開使用原操作鍵與商店原單鍵，避免兩主機為同一意圖建立不同訂單；允許同一會友在前案已確認後做下一筆。線 A 已有合成模型，可先沿此契約續辦。尚待對齊原稿主鍵、正式寫入責任及長度後才固化新增方案。

驗收需覆蓋同教會雙主機競爭、異教會相同會友或原單號、金額／幣別不符、原成功回覆遺失、現金同事件重送、財務人員撤權與交易回滾。狀態未知先查相同商戶訂單，只有已驗簽、相關性與明確拒絕代碼均相符才判定失敗。保留原歷史資料及外審未完成狀態。

原件 `C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/gate-bdd035b42/metadata-before-preflight.json`，SHA-256 `B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36`。本次沒有套用結構、授權變更、付款或核銷實機。
