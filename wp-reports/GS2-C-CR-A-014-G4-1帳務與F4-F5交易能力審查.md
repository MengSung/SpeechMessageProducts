# CR-A-014 G4-1 欄鍵與 F4／F5 持久化候選審查

## 2026-12-09 11:54 Asia/Taipei (UTC+08:00)

本次只讀檢查 CR-A-014、線 A 的 `D365BillingAuthority`、G4 phase 12 部署工具範圍，以及目前工作樹最後一份 goodshepherd20 已發布 metadata 快照。新鮮 metadata 匯出於 2026-12-09 10:34:23 在 `CrmConnectionService.CreateOnPremiseClient` 失敗，未進入讀取；診斷摘要 IncidentId `92ca58186ef34aa69bad2124da2415f8`、SHA-256 `E1BD4BCD9EDD9342BD32D35C6C19F6B0312AE34707DE3B05C52035BC07A80FD6`。故下列 D365 值只描述 2026-12-07 19:38 歷史快照，SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`，不是本日即時讀回。

## 已知平台結構

歷史快照中的 `new_billingperiod` 為 OrganizationOwned、Audit=true、啟用 optimistic concurrency；Primary ID `new_billingperiodid`、Primary Name `new_name`。既有欄位含 `new_periodkey` String(7) 必填、`new_tenantid` Account Lookup 必填、`new_dueon` 與 `new_paidon` UserLocal DateAndTime、`new_amount` Integer 及帳期狀態 Choice。Active key `new_ak_billingperiod` 實際欄序為 `(new_periodkey,new_tenantid)`，與本地候選 schema 的 `(new_tenantid,new_periodkey)` 相反。沒有 `new_timezoneid`。

`new_paymentattempt` 為 OrganizationOwned、Audit=true、optimistic concurrency，Primary ID `new_paymentattemptid`、Primary Name `new_name`。已有必填 `new_tenantid` Account Lookup、`new_billingperiodid` Lookup、`new_attemptno` Integer、`new_merchantorderno` String(40)，以及 `new_outcome` Choice 和查詢時間。兩把 Active key 實際分別為 `(new_merchantorderno)` 與 `(new_attemptno,new_billingperiodid)`；第二把與版控 schema `(new_billingperiodid,new_attemptno)` 欄序不同。未見 `new_transportstate` 或 `new_transportclosedon`。

`new_billingcontact` 為 UserOwned、Audit=true、optimistic concurrency，Primary ID `new_billingcontactid`、Primary Name `new_name`；已有必填 Contact 與 Account Lookup 及 Integer `new_rank`。Active key 實際欄序 `(new_contactid,new_tenantid)`，不同於版控 schema 的 `(new_tenantid,new_contactid)`。讀聯絡人時仍須即時驗 F8，不可把此表存在或 UserOwned 欄位視為授權證明。

account 歷史快照為 UserOwned、Audit=false。已有 `new_timezone` String(64)、`new_lifecyclestatus` Choice、`new_trialenddate`、`new_reserveuntil`、`new_periodend` 等欄位，未見 `new_timezoneid`、`new_lastdelinquencyperiod`、`new_consecutivedelinquency` 或 `new_delinquencyversion`。`new_timezone` 未能證明是不可變、建帳期時保存的 IANA 時區快照，不能當作 CR-A-014 欄位替代。account.RowVersion 可作平台列 CAS；新增業務 BigInt 欄位仍需 schema 部署支援及精確發布讀回。

上述 owner、audit、欄位與 key 證據皆來自封存快照。CR-A-014 新欄與三個新實體未出現在該快照，現況未知，不能據此宣稱已發布或為新增項目產生部署差分。

## 部署與交易能力

G4 phase 12 平台部署器的表白名單固定為七張首次新增表，並要求現有表尚未存在；`new_billingperiod`、`new_paymentattempt` 增欄以及 `new_gs2billingjob`、`new_gs2billingeventoutbox`、`new_gs2billingincident` 均不屬該白名單。phase 12 的 `new_gs2billingjob` 等新表和 `new_timezoneid`、transport fence、outbox、incident 欄位沒有核准部署入口。不得用目前 G4 phase 12 工具建立或改寫這些項目。

線 A 現有 `D365BillingTransaction` 對 `FindOrder`、付款更新、`StagePaidEvent`、`RecordIncident`、`FindCycle`、`CreateCycle`、`StageJob`、`StageAttempt`、欠費狀態讀寫都回傳固定 ContractGap 或拒絕；`D365BillingD1RecipientAuthority` 一律回 `Unavailable`，不呼叫 F5。這些 fail-closed 路徑保留正確安全邊界，沒有實機交易完成證據。

F8 暫定 `billing.contacts`／Tenant Read 目前只見線 A 程式端的即時授權守門，未找到本輪已發布 F8 feature／角色種子讀回；`CanEditAsync` 固定 false，`SaveAsync` 拒絕。這不能視為授權設定已核驗。即使讀權確認，權限撤回與聯絡人異動同交易序列化仍須正式權威入口。

F4 候選 job 必須先定義由 D365 job 列作 durable source of truth，或以 outbox 對外部 Hangfire／SQL dispatcher 交付，並定義 claim、lease、RowVersion CAS、重試與完成讀回。Hangfire／SQL 與 Dataverse 不在同一 ExecuteTransaction，不能宣稱跨資料庫原子交易。F5 的原 Contact、原 Channel、綁定世代與短期授權 grant 仍需可驗證 F3 權威；交易前讀取不能封閉其後撤權競爭。

## 候選待補

- `new_gs2billingjob` 需列出每個欄位的 RequiredLevel、Primary ID、Lookup cascade 行為、Choice 標籤、狀態轉移、RowVersion CAS、原鍵讀回與保留期限；目前 jobkey 欄與 Active key 只有概念描述。
- `new_paymentattempt` transport choice 需列出欄位 RequiredLevel、選項標籤、狀態合法轉移、Submitted 在傳輸中斷時的恢復規則，以及原商戶訂單唯一鍵如何阻止重複外送。
- outbox、incident 欄位的精確 logical name、型別、RequiredLevel、Lookup 目標、Primary ID、Active key、Audit／Owner、消費／告警去重與清理契約尚不完整。
- 欠費 BigInt 欄位沒有受支援的本次部署工具路徑；如沿用 account，須明確說明本地業務世代與原生 RowVersion 的不同責任，並提供 CAS／讀回矩陣。
- 新鮮 goodshepherd20 已發布 metadata、精確 key 順序、欄位與同交易讀回前，不產生 plan、不套用、不註冊正式 writer、不建立付款訂單、不入帳、不清理、不發送 LINE。

## 結論

候選方向可供線 A 離線合成測試，但沒有新鮮發布讀回，也沒有可支持 CR-A-014 欄位／表的部署入口。歷史已發布快照確認三把既有 key 的欄序與版控 schema 不同。F8 feature／讀寫權限、F4 durable job 原子來源及 F5 綁定 fence 尚未形成已驗證權威契約。此為條件式離線結構與交易能力審查，不是 schema 核准、部署放行或實機通過。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 12:16 D1／F5 組合接線複核

唯讀檢查線 A 最新未提交候選後，執行篩選守門 3／3，再跑 `D365BillingAuthorityTests`、`BillingD1NotificationTests` 與 `CompositionTests`，net10.0 共 67／67 通過、零失敗、零略過。TRX SHA-256 `15DB0B5B56502672185E1B4B20FA5B3C3C9DC1273DA79CC60D7D8037B01018B7`。Host 組合根現在條件式註冊 `BillingD1NotificationDispatcher`，在固定產品／組織、manager 與 Host 排程組態齊備時可解析；離線 tests 以合成 IAccessPolicy、SDK、F5 gateway 驗 Tenant Read、Self scope 拒絕、收件資料隔離及 D1 proof 比對。

但正式 `D365BillingD1RecipientAuthority.WithCurrentRecipientAsync` 仍固定回 `Unavailable`，不讀原 D1 job、帳期、Contact、Channel、F3 配發／綁定世代，也不執行 delegate。proof 介面要求原 D1 intent、同帳期、同教會有效聯絡人、已凍結 Channel／BindingVersion 與不超過一分鐘的 UTC grant，尚無可取得該 proof 的持久權威實作。故 67／67 只證明離線合成契約與 Host 註冊，不證明有可推播的正式 F3/F4 fence、D365 讀回或 LINE 傳送。CR-A-014 仍未具備可寫交易及部署條件。

## 2026-12-09 20:07 Asia/Taipei (UTC+08:00)｜CR-A-014 20:01 補充續核

依線 A 20:01 補充對照 D365 變更單、既有 2026-12-09 11:54／12:16 審查、線 A 當前 Core／Web 候選，以及唯一可用的 2026-12-07 19:38 goodshepherd20 metadata 快照（`d365/snapshots/goodshepherd20/20261207-193838-1820587-104c4cf241134960af54636c1977238a/metadata.json`，SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`）。這不是新鮮讀回。

- `BillingOrder.Version` 是正 Int64 業務版次，不可取代或從原生 RowVersion 推導。Core 已定義 `long Version` 並拒絕 `<= 0`，但 D365 transaction `TryUpdateOrder` 目前為 ContractGap；快照無 `new_businessversion`。補充提出的 BigInt 欄與遞增規則仍屬【暫定】只新增候選，phase 12 部署器不支援既有表增欄／自訂 BigInt，故此欄沒有可用 apply 路徑或發布證據。
- D1 唯一開帳：Core `OpenAsync` 先建立／讀取 cycle，再呼叫 `TryMarkTimelineOpened`，成功才同一抽象交易內 stage D1 與 D5／D8／D11／D12 jobs；D365 實作 `TryMarkTimelineOpened`、`StageJob` 目前均 fail closed。歷史快照無 `new_timelineopened` 或 `new_timelineopenedon`。欲使用兩欄及原 `new_billingperiod` RowVersion CAS，仍需支援既有表增欄的部署工具與具名已發布讀回；D1 標記、版次、durable job／outbox 必須由同一 Dataverse transaction owner 原子提交。外部 Hangfire／SQL 不可冒稱與 Dataverse 同一交易，應由 D365 持久 outbox/job 作權威並以穩定 JobKey、可恢復 dispatcher 和消費端冪等處理。
- 原虛擬帳號來源：已發布快照的 `new_paymentattempt` 沒有 `new_virtualbankcode`、`new_virtualaccount`、`new_virtualaccountexpireson`，沒有可證明原帳號來源的讀回欄。`D365VirtualAccountBilling.ReadOriginalAsync` 目前明確回 ContractGap，沒有呼叫銀行或建立新帳號的路徑。因此不能提供來源或授權讀回欄，補充欄位仍未發布／未部署。不得查銀行、建立新帳號或以目前付款帳號代替原帳單帳號。
- F8／F4／F5 權威：`billing.contacts` 的 Tenant Read 是線 A 程式端暫定 policy code，未有已發布 F8 feature／角色種子讀回；`CanEditAsync` 固定 false，更新拒絕。F4 `IBillingAuthority`／`IBillingTransaction` 介面存在，但 D365 transaction 的交易方法仍回 ContractGap；D1 `D365BillingD1RecipientAuthority` 固定回 `Unavailable` 且不呼叫 F5。未找到可把付款狀態、帳期版次、D1 唯一標記、F4 job/outbox、incident 及 F5 原事件 Contact／Channel／BindingVersion fence 序列化的已驗證持久 owner。故正式 writer、入帳、虛擬帳號讀取、F4 job 消費、F5 發送仍維持 fail closed。

結論：20:01 的欄位與契約方向可留在線 A 離線合成候選，未能從既有發布證據核成現況或批准 schema。此快照 key 欄序差異、phase 12 工具能力不足與 fresh export 缺失仍是結構限制；不建立 schema plan，不套用、不連 D365、不查付款原單、不入帳、不發送 LINE。外部雙模型審查因供應商額度不足未完成。
