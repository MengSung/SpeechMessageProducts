# G2-2 週報正式資料端設計

## 範圍與已知結構

G2-2 由線 C 實作 Web／F4 資料端，沿用 Core 的 `WeeklyReportService`、`WeeklyRollupJob`、`PastorDashboardQuery` 與 F5 發送邊界。goodshepherd20 的已發布 `new_group_present_weekly_report` 有 Active `new_ak_groupweekly_dedupe(new_dedupekey)`，`new_nodepath` 為 String(400)。`list.new_pastoralnodeid` 為目前關聯且 metadata audit=false，無法從 List 列還原過往節點路徑。

## 邊界與資料流

```text
固定授權與教會週鍵
  → G1-6 牧養樹及同週 roster snapshot
  → G2-1 attendance 查詢及每週 report 原列
  → Core 完整純值候選
  → D365 `new_gs2weeklysnapshot` 單列 CAS 發布
  → 牧師／區長依當次授權讀取
  → F5 原 EventId 送達
```

- 每週台北星期六 00:05 的既有 F4 組織工作，對新週建立正式小組與完整路徑快照，並排入上一週彙總。初始 roster 使未回報小組保有該週的路徑。已提交回報另保存送出時路徑，之後的牧養搬移不改歷史值。
- 回報寫入沿 `WeeklyReport.Id` 與 `new_dedupekey` 重播。report Create 及所有出席列的 report Lookup 更新使用同一 `ExecuteTransactionRequest`。出席列以 RowVersion 條件更新。傳輸結果未知時淘汰原租約，開新租約只按原去重鍵與固定原 ID 對帳。
- 現行 400 字 `new_nodepath` 保留作既有格式。新增 `new_nodepathsnapshot` String(1000) 保存包含正式節點 ID 與名稱的有界路徑，新增 `new_gs2weeklycontent` Memo(4000) 保存經 schema 驗證的出席／新朋友計數及代禱／備註。
- 新增 UserOwned、Audit=true 的 `new_gs2weeklysnapshot`。Active key 為 `(new_tenantid,new_weekkey)`，列保存 BigInt 業務 Version、完整不可變純值 payload、期限與保留狀態。單次候選最多 1,000 小組、payload 最多 1,000,000 UTF-16 字元。唯有資料完整驗證後才以 rowversion CAS 更新單列，讀者只會看到舊完整版或新版。
- F4 每日檢查超過 15.6 建議保留期限的週報內容與彙總列，期限到達只將保留狀態標為 `PendingCleanup`，不刪除或匿名化。期限設定可配置，第一輪採【暫定】365 天，依第 15.6 節的資料治理規則保留後續覆核。
- `AddLaneC` 只在固定 goodshepherd20 組態及全部必要依賴同時存在時註冊正式 reader、writer、snapshot store、名冊、權限與 F4 handlers。缺任一依賴時端點維持拒絕，DI 不建立記憶體正式資料替身。

## 驗證約束

所有 SDK 呼叫使用單命令／單請求租約，完成同步 I/O 後再歸還或淘汰。組織、教會、List、牧養節點、期別及正式列 ID 在每個資料邊界重新驗證。`list.new_pastoralnodeid` 只用來驗證同一 List 的節點識別，週初快照與 report 的 `new_nodepathsnapshot` 保留該週原路徑。原列缺歷史資料、範圍多筆、RowVersion 不符或交易結果無法按原鍵確認時一律拒絕發布。

測試以固定 metadata 及 operation-local SDK 替身驗證：雙主機同週競爭、重複提交、原列結果未知、錯教會／List／node、舊路徑容量、出席 RowVersion 衝突、snapshot CAS、完整候選原子發布、F4 週界、過期標記與資源排空。LiveGS2 使用兩個已回報小組及一個未回報小組，另驗原鍵重送、區域範圍、F5 EventId 與精確清理。

CR-A-011 apply 的 `FileNotFoundException` 根因尚未確認。在相同工具錯誤階段由離線案例重現、修正後轉綠、回復路徑有證據及報告更新前，不執行任何新 schema apply。
