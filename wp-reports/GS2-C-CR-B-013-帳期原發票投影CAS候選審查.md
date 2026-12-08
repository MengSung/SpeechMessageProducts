# CR-B-013 帳期原發票投影 CAS 候選審查

## 審查結果

2026-12-08 23:15 Asia/Taipei (UTC+08:00)｜依線 B 22:58 提出的 CR-B-013，完成既有程式契約、phase 12 部署定義及 goodshepherd20 封存 metadata 的離線核對。現有帳期表沒有持久保存原 SellerId、共通層 InvoiceId 或來源 Revision 的欄位。提案三欄可作為只新增的離線候選，歷史資料不得回填；這次沒有產生 plan、連線 D365、套用結構或寫入資料列。

## 已核對證據

- `d365/snapshots/goodshepherd20/20261207-193838-1820587-104c4cf241134960af54636c1977238a/metadata.json` 的 SHA-256 為 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。這是封存快照，並非本輪新鮮匯出。
- 快照中 `new_billingperiod` 的 Primary ID 為 `new_billingperiodid`，Ownership 為 `OrganizationOwned`，`audit=true`，`optimisticConcurrency=true`。現有 Active key 為 `new_ak_billingperiod`，metadata 列出的 attributes 順序是 `new_periodkey`、`new_tenantid`。保留這把鍵及其既有順序，不以提案敘述改寫已發布結構。
- 既有發票欄只有 `new_invoiceno` String(10) 與 `new_invoicestatus` Choice。phase 12 候選定義的四個狀態值是 `100000000=未開立`、`100000001=已開立`、`100000002=開立失敗`、`100000003=待查`。本輪未從 D365 重新讀回這些值。
- Core 的 `BillingInvoiceStatusUpdate` 同時帶 `Source`、`SellerId`、`InvoiceId`、`State`、`Revision` 與 `InvoiceNumber`；`Revision` 型別為 `ulong`。`IBillingInvoiceStatusStore.ApplyAsync` 把原子持久比較責任交給 Store，但介面未暴露 D365 RowVersion。正式 adapter 必須在同一筆 `new_billingperiodid` 上讀取伺服器 RowVersion，使用 SDK 的 `IfRowVersionMatches` 更新語意，遇競爭重新讀回並按原帳期、原 SellerId、原 InvoiceId 及完整狀態判定，不可退化成應用程式鎖。
- 目前部署 schema 的 `SchemaField.Type` 僅接受 `string`、`memo`、`integer`、`choice`、`lookup`、`datetime`，欄位建構器沒有自訂 BigInt。G4 phase 12 PlatformScope 與 LifecycleScope 在部署引擎中明確拒絕寫入，phase 12 平台結構目前是唯讀候選。故本線現行核准部署工具無法為既有 `new_billingperiod` 建立這三欄，也不能產生可 apply 的受控 plan。

## 候選欄位與必要契約

CR-B-013 的 `new_invoicesellerid` String(36)、`new_invoiceledgerid` String(36) 與 `new_invoicerevision` BigInt 可保留為線 B 離線合成矩陣候選。三欄在 metadata 層須維持可空，以容納未回填的舊帳期。應用層對新投影採全有或全無驗證，兩個 GUID 必須是 canonical D 格式，Revision 必須落在 `1..Int64.MaxValue`。舊列任一欄為 null 時，正式 writer 必須 fail closed，不能依期別、票號或目前租戶推導後回填。

`ulong Revision` 可大於 D365 BigInt 的正 Int64 範圍。正式 adapter 在任何 Dataverse 請求前必須拒絕超界或零值，不得截斷、轉型溢位或把 revision 寫成文字。新增投影須把三欄與既有狀態及票號放在同一個 Dataverse 更新內，以 RowVersion CAS 拒絕舊版覆蓋。失去回覆後只以原 `new_billingperiodid` 讀回，並逐項比對教會、原 SellerId、原 InvoiceId、Revision、四態與票號；吻合才可視為已提交。同版異值、賣方或發票識別改變、票號變更、終態倒退與不完整欄組均拒絕。

資料庫 BigInt 能力、現有 entity optimistic concurrency metadata 及版本欄位 `versionnumber` 的存在，不代表自訂 BigInt 欄位已受部署工具支援。`versionnumber` 是 D365 系統版本，不可拿來代替共通發票來源 Revision。D365 CAS 僅保護這筆帳期投影，不應宣稱與外部財政部平台或共通發票服務的跨系統副作用形成分散式原子交易。

## 後續處理

1. 線 B 可在合成 SDK adapter 中驗證 nullable 舊列 fail-closed、三欄全有或全無、GUID canonicalization、Revision 的 0／Int64.MaxValue／超界邊界、RowVersion 成功／競爭失敗、回覆遺失讀回、同版異值及終態拒絕；不得註冊正式 writer 或執行 LiveGS2。
2. 只有部署工具明確支援既有表只新增欄位、自訂 BigInt strict verify、RowVersion CAS 及 phase 12 精確範圍後，線 C 才可依新鮮 goodshepherd20 匯出重新評估只新增 plan。這份回執不核准工具擴充、schema apply 或測試字軌操作。
3. E0／測試字軌、正式 Outbox 及財政部測試端點仍依原工作包條件處理，CR-B-013 不替代其權威來源與放行條件。

外部雙模型審查因供應商額度不足未完成，且依使用者指示維持暫停；本回執是本地離線核對，不是外部審查通過，也不是實機結構讀回。

## 2026-12-08 23:30 欄序差異補核

對照本地 `d365/schema/platform/gs2-g4-billing.schema.json` 後，發現該版定義的 `new_ak_billingperiod` attributes 順序為 `new_tenantid`、`new_periodkey`，但封存 goodshepherd20 metadata 的 Active key 順序為 `new_periodkey`、`new_tenantid`。兩者是相同 key logical name 與欄位集合，但本輪沒有新鮮匯出，無法判定差異源自既有部署差異或 metadata 序列化慣例。CR-B-013 不新增或重建此 key；後續若需產生候選 plan，必須先用當次新鮮匯出確認已發布 key，並原樣保留，不得依本地 schema 陣列重排既有 key。
