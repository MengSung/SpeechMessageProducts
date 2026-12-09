# CR-B-015 原任務小組與 F4 持久意圖盤點

2026-12-09 19:22 Asia/Taipei (UTC+08:00)｜依線 B 2026-12-09 19:13 的協作請求，唯讀核對線 C 可見的 phase 10 候選、2026-12-07 goodshepherd20 metadata 封存及 CareTask／F4 程式契約。metadata 封存 SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。封存資料不是本日新鮮讀回；本次不連線或寫入 D365，不建立 schema plan。

## 現有結構與邊界

封存 `new_caretask` 為 `UserOwned`、`Audit=true`、啟用 optimistic concurrency，Primary ID `new_caretaskid`、Primary Name `new_name`。必填程度為 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_triggerweek` String(8) 均 `ApplicationRequired`；`new_reason` 與 `new_taskstatus` 是 Choice，`new_dueon` 是 UserLocal／DateAndTime，`new_assigneecontactid` 為選填 Contact Lookup。無 `new_groupid` 或 `new_originalgroupid`，也無任何指向 `new_pastoralnode` 的任務關聯。Active `new_ak_caretask` 封存欄序為 `(new_contactid,new_reason,new_tenantid,new_triggerweek)`；版控 phase 10 候選列為 `(new_tenantid,new_contactid,new_reason,new_triggerweek)`。正式欄鍵順序及其當前有效狀態須由新鮮 metadata 重新比對。

`new_carelog` 封存為 `UserOwned`、`Audit=true`、optimistic concurrency，必填 tenant／task Lookup，沒有關懷事件原操作識別欄。此封存只收錄 Entity／Attribute／Key 摘要，不含 OneToMany／ManyToOne relationship metadata，故不能確認 `new_caretask` 或 `new_carelog` Lookup 的實際 Delete／Merge cascade。

程式中的 `CareTaskSubject` 有當次 `GroupId`，`CareTaskKey` 卻只含 organization、church、Contact、reason、trigger week。`CareTaskCreate` 透過 `CareDeliveryIntent` 攜帶候選小組長，但不是正式持久化欄位或資料庫保證。`ICareTaskTransactions` 與 `ICareDispatchAuthority` 目前是介面，未找到產品端的具體持久化實作；`CareDispatchJob` 是 F4 handler，需透過權威介面重讀原事件及原 Channel。共用 `IJobScheduler`／Hangfire 是 SQL 持久排程器，可依固定 `JobKey` 覆寫或查重，但其 SQL 提交不會和 Dataverse `ExecuteTransaction` 原子提交，所以目前證據不足以證明有可與 CareTask 同交易保留的 F4 outbox owner。

## 【暫定】建議的只新增契約

1. 在 `new_caretask` 只新增選填 metadata 欄 `new_originalgroupid`，型別 Lookup(`new_pastoralnode`)。新建任務由伺服器從已核對的正式牧養節點填入，交易端必須重驗同一教會及當輪來源；舊列保持 null，不回填。UserOwned、Audit、RowVersion 與既有 Active key 保持原契約。關係候選為 Delete=Restrict、Merge=NoCascade，保留任務建立時的原小組識別；以已發布 relationship metadata gate 與合成正／負向測試核定實際支援值。
2. 若權威盤點未發現等效原事件持久 owner，提議新增 UserOwned、Audit=true 實體 `new_caredeliveryoutbox`。候選欄位為必填 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_caretaskid` Lookup(new_caretask)、`new_eventid` String(36) canonical GUID、`new_recipientcontactid` Lookup(contact)、`new_channelkey` String(20)、`new_liffid` String(128)、`new_level` Choice（Group／Area／Pastor）。Active key 候選為 `(new_tenantid,new_eventid)`。原小組由 CareTask 的 `new_originalgroupid` 讀回，不重複保存。候選資料只存派送所需的穩定事件與路由識別，不存 LINE userId、文字本文或憑證。清理期限未核定前不刪事件列。
3. D365 交易 owner 必須在同一個 `ExecuteTransactionRequest` 中建立 CareTask 與初次 outbox 事件；關懷結果更新／CareLog 與所需事件也同交易，使用 RowVersion `IfRowVersionMatches` 和原操作 Active key。未知提交後只沿原 `(tenant,eventId)` 讀回；相符則回原結果，查不到時保持未知並以相同 event ID 重試，不能另建事件鍵。並行同案最多留一列，跨教會範圍不符即拒絕。
4. outbox poller 在交易提交後將事件交共用持久 `IJobScheduler`，使用 handler `care-dispatch` 及原 event ID 組成穩定 `JobKey`，payload 僅含 event ID。重送同鍵，利用 F4 Hangfire ledger 去重；F4 執行時仍由 `ICareDispatchAuthority` 重讀原任務、小組、接收者、Channel／LIFF，再交既有 F5。這能補上 Dataverse／SQL 跨資料庫無法同交易提交的窗口。若已部署產品內存在可證明同等保證的 durable outbox，優先使用該 owner，並提供同輪讀回代替新增結構。

## 驗收及精確讀回

取得可用 D365 連線後，依 02 §7 先用部署工具取得 goodshepherd20 當次匯出；以 SDK `RetrieveEntityRequest`（`RetrieveAsIfPublished=false`，Entity／Attributes／Relationships／Keys）唯讀讀回 `new_caretask`、`new_carelog`、`new_pastoralnode`、`account`、`contact` 與核定 outbox，逐欄核 Primary ID／Name、Owner、Audit、RequiredLevel、Targets、optimistic concurrency、Active key 名稱及欄序、以及每條 Lookup 的 Delete／Merge 行為。精確差分須證明只含已核定新增項。

LiveGS2 `WP=G2-3` 使用本輪前綴合成教會、Contact、小組、任務及唯一 outbox event。依原正式鍵讀回 CareTask 的原小組與兩教會隔離；故障注入覆蓋 Create／CAS 競爭、交易中止、回覆遺失、原事件重播及 F4 enqueue 結果未知。核對原 D365 event、同一 F4 `JobKey` ledger、F4 完成狀態及精確回收；任何環節未知均不得改鍵重送。刪除或合併關係以獨立合成 metadata gate 驗證，完成後按原 ID 讀回零殘留及基線。

目前可用 metadata 僅為 2026-12-07 封存快照。線 C 2026-12-09 曾有 goodshepherd20 export 在 `CrmConnectionService.CreateOnPremiseClient` 階段失敗的記錄，依既有規則沒有重試相同命令。故 Delete／Merge 現況、新增欄鍵可部署性、outbox 是否另有 VM／平台持久實作及 LiveGS2 實機結果仍未確認。本回覆為封存基線條件式盤點與【暫定】設計交接，不是新鮮 D365 讀回、結構核准或部署授權。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 20:21 Asia/Taipei (UTC+08:00)｜CR-B-015 fresh metadata 嘗試

依 02 §7 以部署工具對 goodshepherd20 執行唯讀 `export-metadata --org goodshepherd20`，命令 exit=1，固定安全輸出為 `Schema command failed (TimeoutException)`。當次操作目錄 `d365/snapshots/goodshepherd20/20261209-121359-8073400-8c50776a689747299dd7cafc48bb5492/` 為空、未產生 metadata.json；最新可用仍是 2026-12-07 19:38 快照，SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。因此 `new_caretask` 目前原小組欄、Active key、Merge/Delete 現況及 durable F4 outbox 本輪仍無新鮮 metadata 證據，既有封存基線與【暫定】欄位／交易交接維持部分交付。沒有 plan／apply、D365 資料列寫入或其他組織操作；未另起替代連線途徑。外部雙模型審查因供應商額度不足未完成。
