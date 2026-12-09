# CR-A-015 G4-2 試用世代與續作鍵候選審查

2026-12-08 22:57 Asia/Taipei (UTC+08:00)

## 範圍與證據

審查線 A 2026-12-08 22:49 提出的 goodshepherd20 暫定 CR-A-015，只做離線結構與權威交易能力核對。依據為 `d365/schema/goodshepherd.schema.json`、`d365/schema/goodshepherd.phase12.schema.json`、`G4ProductPhase`、`SchemaDefinition`、`SchemaFiles`、`SchemaDeploymentEngine`，以及 G4-2 Core 的 `ITrialMaintenanceStore`、`ITenantCleanupAuthority`、`ITrialMenuSwapAuthority` 契約。本輪未產生 D365 plan、未連線或寫入 D365，也未啟用 LINE／沙箱操作。

## 已發布結構核對

- `account` 目前有 `new_lifecyclestatus`、`new_trialenddate`、`new_reserveuntil`、`new_periodend`，沒有 `new_trialgeneration`。G4-0 的 phase 12 lifecycle allowlist 僅接受既有 `account.new_lifecyclestatus` 的九個固定選項，不接受新增 account 欄位或新實體。
- 目前部署 schema 型別白名單支援 `string`、`memo`、32-bit `integer`、`choice`、`lookup` 及 `datetime`。引擎以 `IntegerAttributeMetadata` 建立 integer。BigInt 只在已知系統欄 `versionnumber` 的 metadata 讀回白名單中辨識，不能用目前 schema 檔建立或嚴格讀回自訂 Int64 欄位。
- phase 12 G4 作用範圍固定為七張平台表、五個檢視，或 account 生命週期選項。三張 G4-2 旁表與一個 account 欄位均無目前受支援的 plan／apply 範圍。故本候選可作離線設計，尚不能排入現有部署入口。

## 結構建議

若維持 Int64 世代契約，需先擴充部署清單、純值 metadata model、SDK 建立及 strict verify，為自訂 BigInt 建立失敗注入與已發布 metadata 讀回測試；不能把 32-bit integer 或 Dataverse RowVersion 字串冒充 Int64 業務世代。`account.new_trialgeneration` 應新試用建立時設定正值，歷史 account 保留 null、不回填。此欄代表試用生命週期 epoch，只在建立新試用 epoch 時增加，不隨同一 epoch 內每次狀態轉移增加。狀態轉移以 account 原生 RowVersion 的 `IfRowVersionMatches` CAS，並在同交易確認 epoch 未變。

三張旁表候選可沿用既有 `LifecycleScope` 的產品／組織／tenant 隔離，以及 Core 已定義的 claim、清理計畫與宮格換版 saga。所有新表為 `UserOwned`、`Audit=true`，所有 tenant 業務查詢都明列並重驗 `new_tenantid`。下列 logical name 與欄位屬候選，待新鮮 metadata 和部署工具能力確認。

| 實體 | 建議正式主鍵 | 核心欄位與必填性 | Active alternate key |
|---|---|---|---|
| `new_gs2trialclaim` | `new_gs2trialclaimid` | 必填 `new_name` String(100)、`new_tenantid` Account Lookup、`new_trialid` Account Lookup、`new_generation` BigInt、`new_operationid` String(36)、`new_action` Choice（P／C）、`new_claimstatus` Choice、`new_claimedon` DateTime UserLocal／DateAndTime、`new_expireson` DateTime UserLocal／DateAndTime、`new_fence` BigInt。`new_completedon` 可空，僅終態填入。 | `new_ak_gs2trialclaim_scope(new_tenantid,new_trialid,new_generation)` 令 P／C 競爭同一世代只能有一筆 claim；另加 `new_ak_gs2trialclaim_operation(new_tenantid,new_operationid)` 支援原操作重送及防止同教會跨案件重用操作鍵。 |
| `new_gs2cleanupresource` | `new_gs2cleanupresourceid` | 必填 `new_name` String(100)、`new_tenantid` Account Lookup、`new_trialid` Account Lookup、`new_generation` BigInt、`new_resourceentity` String(64)、`new_resourceid` String(36，canonical GUID)、`new_resourcekind` Choice、`new_cleanupstatus` Choice、`new_operationid` String(36)、`new_fence` BigInt。`new_completedon` 可空，只有該資源權威完成後填入。 | `new_ak_gs2cleanupresource_resource(new_tenantid,new_trialid,new_generation,new_resourceentity,new_resourceid,new_resourcekind)`。原候選少了實體邏輯名稱，單靠資源種類及 GUID 未完整描述跨實體資源身分。 |
| `new_gs2menuswap` | `new_gs2menuswapid` | 必填 `new_name` String(100)、`new_tenantid` Account Lookup、`new_trialid` Account Lookup、`new_generation` BigInt、`new_operationid` String(36)、`new_channelid` Lookup(`new_linechannel`)、`new_trialmenusetid` Lookup(`new_menuset`)、`new_activemenusetid` Lookup(`new_menuset`)、`new_swapstatus` Choice、`new_fence` BigInt。時間欄位採 DateTime UserLocal／DateAndTime，服務端 UTC 寫入及正規化讀回。 | `new_ak_gs2menuswap_trialgeneration(new_tenantid,new_trialid,new_generation)`；另加 `new_ak_gs2menuswap_operation(new_tenantid,new_operationid)` 做原操作對帳。 |

所有 key 欄位必填且需在部署後逐把讀回 `Active`。Choice 數值、各狀態轉移及 P／C 對應應在 D365 變更單列完整固定值，不得只依表格順序。新增 Lookup 至 account、new_linechannel、new_menuset 的 cascade、刪除、合併及指派行為需與部署器可表達的關聯規則一致並逐項驗證；不得讓帳戶刪除或合併意外刪除未完成 claim、清理帳本或換版 saga。

F4 的 `LifecycleScope` 同時帶 tenant ID 與原 trial ID，而候選把兩者都建成 Account Lookup。需由既有 activation／trial 關係明確規定兩者可否指向同一 account，並在每次 claim、清理及換版讀寫時由伺服器驗證該關係；不能只因呼叫端傳入相同 GUID 就當作已授權。歷史列不回填代表既有試用 account 的 `new_trialgeneration` 會是 null，這些列必須保持 fail closed，不能拿 0 或預設值猜 epoch。若第一輪測試對象已有有效試用而需處理，須先有具名原鍵、精確範圍及前後讀回的核准初始化方案，不能靜默回填。

## 交易與續作條件

- 跨主機 P／C 互斥由同一 `ExecuteTransactionRequest` 中 account RowVersion 條件更新及同世代唯一 claim 建立共同保護。競爭失敗只依 `(tenant,trial,generation)` 或原 `operationid` 讀回既有 claim，核對 action／payload／原世代後回原結果；禁止建立新商戶單或換操作鍵。
- Lease 過期接手須以 claim RowVersion CAS 取得新 fence，所有 F4 worker、商戶轉接與狀態回寫都必須重驗同一 claim／fence。單有 `expireson` 不能阻止停頓後復活的舊 worker 執行外部副作用。銀行 P／C 使用既有原商戶單及供應商冪等契約，未知結果只查同原單。
- D365 transaction 不能涵蓋 SQL/F4 scheduler、銀行或 LINE 的外部副作用。claim 必須同時作為可恢復 outbox／工作意圖，使用固定排程鍵及原事件識別；消費與結果回寫各自可重入並保留未知狀態。不能宣稱 account、D365、SQL、銀行與 LINE 是一個分散式原子交易。
- 清理前先凍結完整、具型別的資源清冊。每筆清理列按同一資源鍵 CAS，依 `CleanupResourceKind` 順序恢復；任何失敗保留原列與異常，只有前置步驟全完成且名額仍屬原世代時才釋放名額。換版先建立並連結目的宮格、權威讀回可用後才退役原宮格；重播沿原 saga 和目的地續作。
- claim、cleanupresource、menuswap 的保留期間與可清理終態須先對照 GS-D15 核定。未核定前不刪除任何 ledger 或未決 claim。

## 結論

三表的 UserOwned／Audit=true、tenant／trial 關聯及世代範圍可支援離線設計跨主機 claim 與 saga。現有 G4-2 Core 介面已表達同一 trial generation、一次性 claim、逐資源恢復及宮格換版 fence，但本線尚無 D365 轉接實作、原子 request 證據或新鮮發布 metadata。現有 phase 12 部署器既不允許這些實體，也不能建立 custom BigInt，故目前無法用核准部署工具實際支援提案。

線 C 回覆線 A：可在擴充部署工具並補齊上述欄位、雙 Active key、fence、交易／outbox、cascade 與 retention 契約後，繼續只新增候選及 SDK 驗收；在工具與 fresh metadata gate 完成前，不產生 plan、不寫 D365，線 A 的 G4-2 可寫 adapter／F4 外部操作維持 fail closed。外部雙模型審查仍暫停且未完成。

## 2026-12-08 23:06 補充邊界

既有 F4 `LifecycleScope` 同時攜帶 tenant ID 與 trial ID，而新候選把兩者都設為 Account Lookup。資料契約需定義兩個欄位是否必須相同，或若不同則其權威關聯來源為何；claim／清理／換版每次操作都需由伺服器重驗，拒絕 caller 提供的任意組合。因歷史 generation 不回填，null 世代的既有試用不可進 P／C、資源清理或換版。若第一輪要處理已有試用資料，須有獨立核准的具名原鍵初始化及前後讀回證據。本補充未產生 schema plan、未連線或寫入 D365。

## 2026-12-09 20:18 Asia/Taipei (UTC+08:00)｜CR-A-015 20:03 欄鍵與部署能力續核

依線 A 20:03 補充核對暫定候選、目前 phase 12 G4 部署工具及唯一可用的 2026-12-07 19:38 goodshepherd20 metadata 快照。該快照 SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`；搜尋其中 `new_trialgeneration`、三個 CR 原旁表及新增 `new_gs2trialjob`／`new_gs2lifecycleincident` 均不存在，故只能證明舊快照沒有這些項目，不能當成本日發布讀回。

### 現行工具與已知 metadata

`G4ProductPhase` 的 phase 12 platform scope 固定七張平台表及五個檢視，`LifecycleScope` 僅放行 account 生命週期 Choice 的既有選項新增。`SchemaMetadata` 可讀取完整發布 metadata、Owner、Audit、optimistic concurrency 與 Active key；Schema 定義白名單沒有自訂 BigInt 型別，只有系統 `versionnumber` 的 BigInt 讀回辨識。phase 12 不允許擴充既有 account，也不允許建立 CR-A-015 的五張新實體。因此現行部署工具不能為 `account.new_trialgeneration` 或這些新表產生核准 plan／apply；缺少已發布結構時也沒有可宣稱通過的逐表 metadata／key-index／RowVersion 證據。

依 02 §7 使用部署工具執行一次唯讀 `export-metadata --org goodshepherd20`，程序以 exit 1 回傳 `Schema command failed (TimeoutException)`。當次操作目錄 `d365/snapshots/goodshepherd20/20261209-121359-8073400-8c50776a689747299dd7cafc48bb5492/` 為空，沒有 `metadata.json`，故未取得新快照；沒有 plan、apply、D365 資料列寫入或其他組織連線。此為新的受限唯讀嘗試，沒有改用第二種連線途徑重試。

### 20:03 候選尚需補齊的形狀

- `account.new_trialgeneration`：候選 BigInt，舊列 nullable，新試用由應用程式設正值；以 Account 原生 RowVersion CAS，世代不可由 RowVersion 派生。當前工具不能建立自訂 BigInt。
- `new_gs2trialclaim`：已列 Primary ID／Name、UserOwned、Audit、optimistic concurrency 及候選欄位，但逐欄 RequiredLevel、四個 Choice 的精確標籤／終態規則、Lookup cascade 行為仍未完整列明。原 key `(new_tenantid,new_trialid)` 不含 `new_generation`，若同一 trial account 可進入下一世代，舊 claim 會佔住新世代；【暫定】應改為 `(new_tenantid,new_trialid,new_generation)`，另增 `(new_tenantid,new_operationid)` 供原操作重送唯一查回。
- `new_gs2cleanupresource`：新增 `new_entitylogicalname` 後，候選 key 仍只含 tenant／trial／generation／resourcekind／resourceid。因 `resourceid` 是 canonical GUID 字串而非跨實體全域主鍵，【暫定】key 應納入 `new_entitylogicalname`，或先以嚴格 enum 明證每一 resourcekind 唯一對應單一 entity，並加跨實體同 GUID 碰撞測試。其逐欄 RequiredLevel 與 relationship Delete 行為亦未明定。
- `new_gs2menuswap`：Primary ID／Name、Owner／Audit／Concurrency、世代鍵與 lookup 目標已有候選；每個狀態／時間欄 RequiredLevel、Channel／MenuSet 關聯 Delete／Merge 行為及逐階段讀回矩陣仍需補完整。
- 新增 `new_gs2trialjob`、`new_gs2lifecycleincident`：20:03 只給部分業務欄／唯一鍵意圖，尚缺 Primary ID／Name、完整 logical name／型別／長度、RequiredLevel、Owner／Audit、optimistic concurrency、lookup targets／cascade、完整 Active key 名稱與欄序、option set 固定值／標籤。它們不能進嚴格 schema gate 或 deployment plan，直到契約補足。

D365 的 ExecuteTransaction 可原子提交同一 Dataverse 內的 account／claim／resource／menu／job／incident 列；它不能把 Hangfire／SQL enqueue、銀行或 LINE 副作用包進同一交易。F4 應由持久 D365 job/outbox 作權威，dispatcher 以穩定 JobKey、fence 與可重入回寫續作；若缺少這條持久邊界，Core writer 保持 fail closed。CR-A-015 只作離線候選，未部署、未讀回或批准；P／C、清理、名額釋放、F5／LINE 都沒有執行。

外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 22:36 Asia/Taipei (UTC+08:00)｜phase 12 lifecycle-persistence 離線守門與 fresh metadata 複核

本輪在 `gs2-lane-c` 將 CR-A-015 定義為獨立 `12-lifecycle-persistence` 候選，將 BigInt schema 型別限制於此 scope，增加 account 世代欄與五張 UserOwned／Audit=true lifecycle 旁表的精確欄位清冊、Active key 欄序與 add-only plan gate。部署 CLI 只允許 goodshepherd20 的 plan／verify 語法，apply 在連線前拒絕；引擎亦對直接呼叫保持 read-only candidate guard。Release/net10.0 定向測試 21／21 通過、零失敗、零略過，TRX `wp-reports/evidence/g4-lifecycle-persistence-20261209.trx` SHA-256 `0414990ED6EA49AA26787C399C6446E6B03F763F51D799F7E81AAD26F644D118`。測試包含 schema 正負向、未核欄位與 key drift 拒絕、BigInt 投影、非該 phase 禁止 BigInt、plan 動詞白名單與 CLI apply 零連線拒絕。

持有 `test-env-d365.lock`，只透過核准 Deployment 工具執行一次 `export-metadata --org goodshepherd20`，exit 0。快照 `d365/snapshots/goodshepherd20/20261209-142546-7428105-75346a8812b34bce818424b7efe3ef0f/metadata.json`，SHA-256 `7F381956AE3E80CCA38266F1041EA2ECE0708A3165A24D49C34837132237B987`，組織版本 9.1.49.13、625 個實體、LCID 1028。該快照中 `account.new_trialgeneration` 與五張 CR-A-015 旁表均不存在；`new_menuset` 存在；CR-A-015 的 account、new_linechannel、new_menuset 14 個 lookup 目標均存在；phase 11 的 22 張 G3 表及 phase 12 lifecycle 九值基線均在快照中。這些觀察只描述該匯出快照，不代表候選欄鍵已發布。

同一測試鎖窗口另執行候選 `plan` 與 `verify`，兩命令皆在 SDK 呼叫端回 `TimeoutException`、exit 1，沒有產生本輪 plan artifact。輸出分別保存在 `wp-reports/evidence/g4-lifecycle-persistence-plan-20261209.log` 與 `...-verify-20261209.log`，兩者 SHA-256 皆為 `1DC52F3FC2E21C1503FC88B7A3E8254F48BFC42F04AADC537B4A9299623B62F1`。PowerShell finally 已確認 `test-env-d365.lock` 釋放。沒有 apply、結構／資料寫入、SQL 存取或其他組織連線。因 fresh metadata 已取得但 plan／verify 均逾時，本輪不重播相同命令；需先恢復 SDK plan／verify 路徑再取得正式伺服器重算證據。

CR-B-011 Merge 結論依線 C 2026-12-09 20:01 決策紀錄更正為已採【暫定】`Merge=Cascade`，不再列為無決定。GS-D15 原事件收據保存期限與來源重送上限仍待決，cleanup 停用。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 22:47 Asia/Taipei (UTC+08:00)｜Deployment 專案完整 Release 回歸

對本輪修改後的 `SpeechMessage.Dynamics.Deployment.Tests.csproj` 執行完整 Release 測試，TRX `wp-reports/evidence/deployment-release-20261209-lane-c.trx` SHA-256 `2956F2DBD0DBE73E4DAB353BC803134D1503805BFC17944EA71368FDD2D5ACBF`。結果 4,146 項中 4,104 通過、42 項由測試執行器標為 NotExecuted、零失敗；不得把 42 項算成通過。本結果限 Deployment.Tests 專案，不是整個 solution 測試或 D365 實機驗收。文件說明 3,249 檔零失敗、變更編碼 13 檔零問題、`git diff --check` 通過。

## 2026-12-09 22:55 Asia/Taipei (UTC+08:00)｜BigInt 快照相容修正及 Deployment 專案最終回歸

BigInt metadata 投影已收窄至 `account.new_trialgeneration`，其餘系統與歷史 BigInt 欄（包括 `versionnumber`）保留既有投影字串，避免全組織 metadata fingerprint／舊 plan 雜湊因版本欄映射改變。合成 metadata 回歸同時斷言新候選欄映射為 `bigint`、系統 `versionnumber` 仍為原 `BigInt`。

此修正後再次執行完整 Deployment.Tests Release，TRX `wp-reports/evidence/deployment-release-20261209-lane-c-final.trx` SHA-256 `D4E3648954F0FD286161444E1FF03D7BF04B48DDC4EB37B829AE8089304263D6`。共 4,146 項，4,104 通過、42 個結果標為 `NotExecuted`、零失敗；42 項未執行不計作通過。這是 Deployment.Tests 專案，不是全方案守門或 D365 驗收。

## 2026-12-09 23:00 Asia/Taipei (UTC+08:00)｜BigInt 純 SDK builder 合約測試

新增一項合成 metadata-builder 案例，直接確認 CR-A-015 `account.new_trialgeneration` 會建立 `BigIntAttributeMetadata`、維持 Optional／未加密設定；同時 BigInt reader 仍保留系統 `versionnumber` 舊投影。phase 與 apply 拒絕守門、欄鍵清冊測試一併重跑，合計 22／22 通過、零失敗、零略過。TRX `wp-reports/evidence/g4-lifecycle-persistence-final-20261209.trx` SHA-256 `7FE0F206E0AC4FE0E00F58589F9572C4DEACF63844F1C8EA12EDD4A0F7641B69`。這些均為離線 schema／builder 驗證，不代表已發布 metadata 或 D365 寫入。

## 2026-12-09 23:04 Asia/Taipei (UTC+08:00)｜含 BigInt builder 案例之最終 Deployment.Tests Release 結果

加入 BigInt builder 正向測試後再次執行 Deployment.Tests 完整 Release：4,147 項中 4,105 通過、42 項由 runner 標為 NotExecuted、零失敗。最終 TRX `wp-reports/evidence/deployment-release-20261209-lane-c-final.trx` SHA-256 `B647594CC9DAE71669D28ED218F7A03FC14231D835EBB6EABF9F89B6BD025A12`。僅表示該測試專案的離線結果，不是全 solution／D365 驗收。
