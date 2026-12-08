# CR-B-011 G2-1 原事件經文收據候選審查

2026-12-08 21:41 Asia/Taipei (UTC+08:00)

審查範圍限線 B 2026-12-08 21:31 提出的兩張 `goodshepherd20` 只新增候選。未修改線 B 工作樹，未產生 schema plan，未連線或寫入 D365。結論為**欄位與鍵候選有條件可進入離線 SDK 矩陣**。正式結構驗收仍需補齊下列操作與保留契約，並以新鮮已發布 metadata 讀回確認。

## 結構核對

| 項目 | 核對結果 |
|---|---|
| `new_gs2versehistory` | `UserOwned`、`Audit=true` 符合逐會友最近經文狀態；`new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000) 可承載至多十筆正式經文 ID。初始空值應用固定 JSON `[]` 表示；解析時拒絕非 canonical GUID、重複 ID、超過十筆、錯教會 Contact 或不存在的 `new_verse`。 |
| 歷史 Active key | `new_ak_gs2versehistory_contact(new_tenantid,new_contactid)` 欄序可表達一間教會內每位 Contact 一筆歷史。兩欄須必填，並在每次讀寫確認 Contact 的 `parentcustomerid` 等於同列 `new_tenantid`。 |
| `new_gs2versereceipt` | `UserOwned`、`Audit=true` 符合需依原事件查回結果的收據用途。`new_name` String(100)、Account／Contact／Channel／Verse Lookup、`new_operationid` String(36) 均為可行欄型。OperationId 必須是原始 Webhook 事件的穩定伺服器識別，重送沿用同值，不得每次處理重新產生 GUID。 |
| 收據 Active key | `new_ak_gs2versereceipt_operation(new_tenantid,new_operationid)` 欄序可阻止同一教會的同一原事件重複建立收據。兩欄必填；`new_contactid`、`new_channelid`、結果及經文不一致時須拒絕，不能覆寫既有收據。 |
| `new_selectedon` | 以絕對事件時間儲存時，欄位契約應明定 DateTime、`DateAndTime`、`UserLocal`，服務端寫入 UTC，讀回依 SDK 契約正規化後比對 UTC。線 C 部署模型的 DateTime helper 已採此型別組合。僅寫「DateTime/UTC」不足以描述 metadata behavior。 |

## 交易與重播條件

- 歷史首次建立使用 Active key；既有歷史更新使用系統 RowVersion，metadata 必須啟用 optimistic concurrency，SDK 使用 `UpdateRequest.ConcurrencyBehavior=IfRowVersionMatches`。RowVersion 是平台版本，不新增自訂版本欄。
- 歷史 Create／CAS 與該原 OperationId 的收據 Create 必須同一 `ExecuteTransactionRequest`。任一 key 衝突或版本衝突使整筆交易回滾，再依原教會與原 OperationId 查收據。收據存在時驗證完整來源及結果並回原結果，不再改寫 Contact 歷史。
- 回覆遺失或提交結果未知時固定沿用原 OperationId。只有查明同鍵收據不存在後才可按最新歷史重規劃，最多三次；無法確認同鍵狀態時保留未知，不換 OperationId。
- 目前提案「沒有可用經文時不建收據」會使同一事件的重送在後續歷史變動後可能改選經文。需增加可持久化的終態「沒有可用經文」結果，並使 `new_verseid` 可空，或提供等效的原事件冪等記錄。相同事件再送時必須重播原本無選擇結果，而不是重新抽選。
- `UserOwned` 不等同教會隔離。每次操作仍須由服務端授權取得 Organization、教會、Contact、Channel 與 Webhook OperationId，驗證 Contact 隸屬該教會，查詢精確限定 `new_tenantid`。明確定義 Account／Contact 刪除、合併時兩個 Lookup 關係的 cascade 行為，避免未核准的連帶清除收據。

## 保留與清理

Active `90_工作包清冊.md` 的 GS-D15「資料保留表」仍為「待決定」。01B G2-1 規定最近十節，但沒有核定 Webhook 原事件收據的保存天數；G1-7 草稿或邀請期限不能推定為收據期限。故目前無權威收據保留期間，本審查不核定 TTL、排程或刪除行為。`Audit=true` 的稽核日誌期限也不等同應用程式收據列期限。待 GS-D15／資料擁有者提供核定期間及來源重送上限後，再定義過期狀態、待清理標記、受限清理者、鎖、回收清冊與逐鍵基線讀回；此前不得清理收據。

## 離線驗收建議

線 B 的合成 SDK 矩陣至少覆蓋兩 Contact 隔離、同 Contact 不同 OperationId 並行、同 OperationId 併發單一收據、歷史首次 Create key 衝突、RowVersion CAS 衝突後完整回滾、收據 key 衝突讀回、舊事件重送、提交回覆遺失、無可用經文的終態重送、最多十筆歷史格式與資源釋放。所有案例均為離線證據，不能替代 D365 欄鍵發布讀回。

Microsoft Learn 對 Dataverse optimistic concurrency、`ExecuteTransactionRequest` rollback 及 DateTime behavior 的說明已作為 API 契約參照。此審查不代表線 B 的合成測試已完成，也不構成 D365 權威讀回或 schema 核准。
