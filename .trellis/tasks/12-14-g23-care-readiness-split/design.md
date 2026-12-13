# G2-3 關懷核心與派送 readiness 分層設計

## 現況與邊界

G2-3 的 CareTask、CareLog 與原小組結構已由現有核心 capability 驗證。CR-B-015 的 outbox Lookup／Active key 已有 Published 唯讀讀回。週快照仍是建立流程的專用依賴，正式 F4 原事件及 claim／ack owner 未提供。將這些表一概放在同一 readiness 中，會使不讀取 outbox 的既有清單與結果流程也被阻擋。

## 設計

- `ReadCoreSchemaReadiness` 僅核對 CareTask、CareLog 與必要牧養節點關聯。
- `ReadDeliverySchemaBlockers` 核對完整 outbox 與週快照，供新任務建立路徑使用。
- `ReadOutboxSchemaBlockers` 僅核對 outbox 主鍵、併發、欄位與 Active event key，供 F4 既有派送使用。
- 派送 adapter 先合併核心與 outbox 缺項，再讀業務列。
- 清單與結果 adapter 只使用核心 readiness。結果交易仍保留其原有授權、CAS 與 CareLog 對帳檢查。

## 風險與回復

這項修改縮小的是各操作對 schema 的依賴集合，不放寬任何資料授權或發布結構檢查。若定向測試指出某核心操作仍讀寫 outbox 或週快照，應把相應 readiness 移回該操作入口並保留負向測試。D365/Host 自有資料列驗收仍需正式 F4 owner 契約，且需確認組織寫入鎖已釋放；唯讀 metadata 驗收已由安全入口完成。
