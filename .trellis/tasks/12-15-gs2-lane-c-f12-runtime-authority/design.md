# F12 V2 技術設計

## 執行權威邊界

`F12ParentV2Plugin.Execute` 是唯一組合根。每次同步根交易建立一份 `IOrganizationService` 借用與一份 `F12DataverseRuntimeAuthority`，建立後只供該次呼叫使用。provider 不接受 `InputParameters`、`SharedVariables`、使用者輸入、靜態快取或任意 JSON 作為權威，不保存跨請求狀態。

執行資格依序由正式 D365 來源重驗，包括 WhoAmI／固定 goodshepherd20、根同步交易與動詞、原案回合清冊、Custom API 唯一繫結及 ExecutePrivilege、實際 caller 權限、發佈中 schema/key、獨立時鐘錨點，以及可查證的帳戶與原案清理基線。每一項的來源與 SDK 查詢形狀須由現有類別、Published metadata 和合成故障測試核對後才實作；無法取得獨立證據的條件維持拒絕。

`PrepareAccountRemoval` 只依同一回合的正式保留列、原帳戶 ID、版本、原案鍵與可列舉的精確資源指紋判斷是否可刪除。`CleanupMatchesBaseline` 必須查詢原案所有納管資源，確認原帳戶及本輪暫存列均已按範圍清理。不能以單一帳戶不存在或 caller 提供的 SHA 代替完整基線。

## 註冊與回滾流程

受控 CLI 使用固定 goodshepherd20 目標、固定 manifest／簽署 DLL、一次性窗口確認及 ACL 封閉的 `CreateNew` 取證目錄。先唯讀盤點七類保留名稱、外掛 identity、權限和完整 Published metadata。僅在所有占名範圍明確為零、原件完整、同一核准 SHA 重算一致時，按固定順序建立五個 Custom API、request／response 欄及其同步父外掛繫結。

建立後使用獨立 SDK lease 讀回每個正式 ID 及完整欄鍵。再按五動詞執行專用允許／拒絕、父子交易與故障注入案例。每案以獨立 lease 比對執行前後的完整資源基線。任何失敗時停止後續案例，僅按本次建立的正式 ID 反向回收，不觸碰既有元件，最後獨立讀回七類元件零殘留。成功案例全部通過前不回報啟用。

註冊 API 若因平台語意只可提供 Custom API 主處理器而不能建立一般 step，須以 SDK metadata／官方可驗行為確認實際同步交易路徑，不建立額外或重複 step。此處仍只允許核定的新 F12 元件。

## 故障與資源

SDK、服務、同步交易由平台唯一擁有，provider 不 Dispose 或另開連線。每個查詢有 TopCount／固定 ColumnSet／唯一主鍵與完整結果界限。D365 寫入每個窗口先公告，窗口結束時釋放鎖並通知線 A、B。apply 結果不確定時不盲目重送，先用獨立唯讀匯出和現場元件 ID 對帳。

外部雙模型審查因供應商額度不足未完成，僅做本機審查與測試，不能標記審查通過。
