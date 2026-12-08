# 設計

## 邊界與依賴

本任務只擁有線 C 的 D365 schema、部署工具、G1 匯入模組及線 C 報告／進度產物。線 A、B 的程式與資料檔由各線持有。D365 結構操作唯一入口是 `SpeechMessage.Dynamics.Deployment`，SDK 實機寫入僅限已核准的測試組織及明確測試教會資料。

## 資料流程

結構批次依序執行鎖定、變更前 metadata 匯出與雜湊、schema 宣告、plan 只新增檢查、apply、verify、LiveGS2 讀回、變更後匯出與差異檢查、紀錄與放鎖。G1-0b 的平台 schema 套用於三個測試組織，產品 schema 只套用於 `goodshepherd20`。G2-0 只套用於 `goodshepherd20`。

會友匯入以伺服器驗證的教會範圍作為信任邊界。上傳位元組先受 2 MB 上限約束，再在操作範圍內解析、驗證全批資料、建立預覽並以 D365 交易寫入。重複檔案以穩定伺服器雜湊／業務鍵冪等處理。操作完成後立即釋放原始位元組與解析候選，不將原檔寫入磁碟、Session、佇列或 D365。

## 不變條件

- D365 plan 含修改或刪除時 fail closed，不執行 apply。
- 匯入只在全批通過驗證後發布；任何列錯誤都不留下部分寫入。
- 穩定資料列身份以資料庫 ID／核定 alternate key 表示。同名不同 ID 保留；同一消費集合重複 ID 拒絕發布。
- 租戶範圍必須由伺服器驗證與推導，不能由匯入檔或呼叫端指定值授權。
- D365 組織連線、SDK、鎖、串流與暫存皆有單一 owner、有限生命週期與確定清理路徑。
- CR-A-001 於 2026-12-04 04:45 提案的 `new_orgaddress` string(500) 與 `new_estimatedmembercount` integer 已加入 phase 9 離線候選，僅在部署工具 plan 明確列為純新增且通過線 C 核對後才可 apply；`new_verifiedon`、`new_consenton` 型別仍缺，不納入候選。

## 相容性與回復

先以部署工具唯讀匯出與 verify 作為基線。apply 若中途失敗，先 verify 確認已套用的新增項，不重做整批，不刪除成功新增的結構。修正後重試須符合 02 §7.2 的離線重現、測試轉綠、回復路徑與報告條件，最多兩次。測試教會清理僅以 F12 精確清理本次建立的教會與其資料。

## M2 準備

只有 G1 全部合併且 M2 前稽核無未處理要停／必修時執行。部署整合分支 HEAD，保留 UI 匯出、`GoodShepherd2Platform` 備份及前一版部署包，配置未用 `g001`–`g049` 測試教會，依 C-006 以 G1-8 引擎匯入範本會友，使用 G1-6 牧養節點服務建立必要小組，M2 不載入課程。以本次教會及正式 ID 精確清理小組、會友與測試教會，逐項確認回到基線。在彩排開始前，記錄資源基線並撰寫逐步標示【手機】或【模擬】的 M2 腳本。

## 2026-12-08 第一輪續作：G5-2 count-only

G5-2 延續既有 53 個具名清冊列，另納入 G5-0 phase 13 的 `new_survey`、`new_surveyanswer`、`new_surveyhandraise` 三表。所有查詢只聚合正式主鍵數量，保留 Published metadata 指紋、兩輪結果相同、固定測試組織及旗標限制；不得讀取業務列或輸出任何主鍵、名稱、答案或 Contact 資料。

- `new_survey` 以已發布的單一 `new_tenantid -> account` 關聯及三個權威測試旗標計數。
- `new_surveyanswer` 僅經 `new_surveyid -> new_survey -> new_tenantid -> account` 計數，不加 Contact 條件，維持匿名答案只依原問卷歸屬。
- `new_surveyhandraise` 同時驗證自己的 `new_tenantid -> account` 與原 `new_surveyid -> new_survey -> new_tenantid -> account` 均命中唯一測試教會；任一欄不存在、型別或單一目標不符時保留未核驗。
- 其餘 12 個 `ownership-unverified` 列只有在已發布 metadata 證明精確、單一且權威的教會路徑後才可計數；不可依名稱、狀態或候選 schema 推測。
- 回執只存實體、覆蓋狀態、計數、觀測時間與 metadata 指紋。若測試教會非唯一、兩輪不一致、聚合回應截斷或查詢不完整，整體不得宣稱完整覆蓋。
- 在任何子表聚合前，以固定三項測試教會旗標連續讀取根 Account 數量兩次，兩次都必須恰為 1；缺欄、零筆、多筆或結果未知時立即拒絕後續查詢。
