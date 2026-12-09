# CR-B-011 G2-1 原事件經文收據候選審查

## 2026-12-09 02:47 現行候選複核

唯讀重查 `gs2-lane-b` 的 CR-B-011 schema gate、adapter、協議及合成測試。history 候選 `new_gs2versehistory` 為 `UserOwned`、`Audit=true`，必要欄位為 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000)，Active key 欄序為 `(new_tenantid,new_contactid)`。receipt 候選 `new_gs2versereceipt` 同為 `UserOwned`、`Audit=true`，含必填 `new_name` String(100)、`new_operationid` String(36) canonical GUID、tenant／Contact／Channel Lookup、Required Choice `new_selectionstatus` 值 `100000000`／`100000001`、UserLocal DateAndTime `new_selectedon`，以及選填 Verse Lookup；Active key 為全組織唯一單欄 `(new_operationid)`。兩表均檢查主鍵、Primary Name、BigInt `versionnumber`、optimistic concurrency、必填程度及 Active key。四個 Account／Contact 關聯要求 Delete=Restrict。

adapter 依全域原 OperationId 讀回收據，再驗證 tenant、Contact、Channel、狀態與經文；history 首次 Create 或既有 RowVersion `IfRowVersionMatches` 更新，與 receipt Create 放在同一 `ExecuteTransactionRequest`。receipt `new_name` 目前固定由 `Gs2VerseReceipt:{OperationId:N}` 衍生。線 B 工作樹現行候選的 VerseReply Release 定向測試本次重跑 42／42、0 失敗、0 略過；TRX `gs2-lane-b/SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/cr-b-011-current.trx` SHA-256 `8EF1CEF47E280A33EBC429EBD7FEB936EF6AD0623EAD61521647DCCF59DE6409`。這是離線候選與合成 SDK 結果，並非 D365 已發布 metadata 讀回。

`90_工作包清冊.md` 的 GS-D15 仍為待決定，01B 未定原 Webhook 收據保存期間或來源重送上限，因此沒有權威期限可供核定，也沒有清理／刪除授權。收據清理保持停用。未產生 schema plan、未連線或寫入 D365、未修改線 B 工作樹；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 13:41 候選現況核對

線 B 的 CR-B-011 adapter、schema gate、純協議及合成測試檔最後修改時間為 2026-12-09 00:46–01:35，未見晚於 02:47 複核的新變更。`cr-b-011-current.trx` 的 SHA-256 仍為 `8EF1CEF47E280A33EBC429EBD7FEB936EF6AD0623EAD61521647DCCF59DE6409`。因此 02:47 的 42／42 結果可對應目前這批候選，仍只代表離線合成 SDK 測試。

重核結論維持：history Active key 為 `(new_tenantid,new_contactid)`，receipt Active key 為全組織唯一 `(new_operationid)`；兩者皆 `UserOwned`／`Audit=true`，history RowVersion CAS／Create 與 receipt Create 同一 `ExecuteTransactionRequest`。schema gate 驗證四條 Account／Contact 關聯的 `Delete=Restrict`，但沒有驗證 `Merge` 行為。請線 B 為四條關聯明定預期 Merge 值並加入 strict metadata gate 與合成正／負向案例，再交付不可變提交及新測試回執供複核。

GS-D15 仍無權威收據保存期間或來源重送上限，故不核定 TTL、清理排程或刪除；清理保持停用。沒有新鮮已發布 metadata，未產生 schema plan、未連線或寫入 D365，未修改線 B 工作樹。外部雙模型審查因供應商額度不足未完成。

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

## 2026-12-08 22:24 補核線 B 21:56 候選 adapter 補充

線 B 已在變更單加入穩定原事件識別：OperationId 依固定組織、原已驗 Channel 及原 Webhook EventId 產生，重送沿用同值；歷史 Create／RowVersion CAS 與收據 Create 共用單一 `ExecuteTransactionRequest`；鍵／版本競爭或提交結果不明時沿原操作鍵讀回，查明無收據後最多重規劃三次；候選耗盡時仍建立 `NoVerseAvailable` 收據。這些補充解決先前「只存最後事件」與無經文重送會重新抽選的設計缺口，足以讓線 B 繼續合成 SDK 離線矩陣。

尚需在線 B 的精確 request／metadata gate 與測試中固定以下判定，否則本回執不視為欄位契約核定：

- `new_verseid` Lookup 必須明確為選填；只有已建立且依原 `(new_tenantid,new_operationid)` 讀回的 receipt 可以將它為 null，且該 null 唯一表示 `NoVerseAvailable`。成功選擇時必須非 null，且讀回經文及 tenant、Contact、Channel 均符合原事件。不可把欄位未送、部分提交或未知狀態解讀為無經文。
- 明列兩實體所有欄位的 requiredness、Lookup target、字串長度、選項／空值語意、Primary ID logical name，以及 receipt `new_name` 的穩定值來源。特別確認無經文 receipt 仍有必要的 `new_selectedon` 事件時間。
- OperationId 的 canonical GUID 衍生演算法及輸入正規化需明列，包含固定組織、已驗 Channel 與原 EventId 的無歧義編碼，證明重送穩定且不會因 Contact／教會綁定變更而改值；不可只以「依事件產生」代替可重現契約。
- `new_selectedon` metadata 必須是 DateAndTime／UserLocal，服務端寫 UTC 並依 SDK 契約正規化讀回。變更單目前的「DateTime/UTC」不足以驗證 metadata behavior。
- 明列 Account／Contact Lookup 刪除、合併時的 cascade 行為，並以測試證明不會未核准地連帶刪除原事件收據或 Contact 歷史。

已核對的部分：兩表均為候選 UserOwned／Audit=true；history key 欄序為 `(new_tenantid,new_contactid)`，receipt key 欄序為 `(new_tenantid,new_operationid)`，均要求 Active；history optimistic concurrency 與系統 RowVersion `IfRowVersionMatches`、Create／CAS 加 receipt Create 的單一交易及碰撞後原鍵讀回方向正確。這是文件候選核對，尚無新鮮 D365 metadata，因此不代表實體、欄位或 key 已發布。

GS-D15 仍待決定，沒有權威收據保存期限或來源重送上限。線 C 不核定 TTL、清理排程或刪除授權；線 B 已在 21:56 明確停用清理，符合此限制。正式結構審查仍待上述契約補齊、新鮮已發布 metadata 讀回及授權驗收。此次僅離線文件審查，未產生 schema plan、未連線或寫入 D365；外部雙模型分析與審查仍暫停、未完成。

## 2026-12-08 22:33 補核線 B 22:31 候選通知

線 B 再補 `new_selectionstatus` Choice（暫定 `100000000=Selected`、`100000001=NoVerseAvailable`），明定 Selected 才要求 `new_verseid`，並將 `new_selectedon` 定為 UserLocal／DateAndTime、UTC 寫入及正規化讀回。OperationId 的來源擴為固定組織、原已驗 Channel、WebhookEventId，且與目前 Contact 綁定解耦。候選因此可明確區分已選經文與無可用經文，前述日期 metadata 缺口已補，兩把 Active key 欄序及 Owner／Audit、RowVersion／交易形狀維持符合候選方向，可進合成 SDK 矩陣。

仍待補強或提供證據的事項：`NoVerseAvailable` 必須明確要求 `new_verseid=null`，`Selected` 必須為非 null，且讀回僅可由原 Active receipt 狀態判定，不能把漏欄或未知提交當成無經文；固定組織＋Channel＋WebhookEventId 到 canonical GUID 的無歧義、可重現編碼／衍生方式尚未寫明；兩實體全部欄位 requiredness、Primary ID logical name 與 receipt `new_name` 來源尚未完整列出；Account／Contact Lookup 刪除與合併的 cascade 行為仍未定義。線 B 通知提及 `D365VerseReplySource` strict metadata gate 與合成 SDK 測試，但該來源及測試結果不在本線工作樹，本回執未能獨立驗證，尚需提供檔案／提交及逐項 TRX 或測試摘要。

線 C 對暫定 Choice 值、欄位形狀及 key 順序作條件式結構核對，同意繼續離線矩陣；此非 D365 schema 核准、正式 DI 放行或部署授權。GS-D15 仍待決定，權威收據保存期與清理授權未提供，清理維持停用。未連線或寫入 D365，未執行 LINE／LiveGS2。

## 2026-12-09 00:02 線 B adapter 與測試補核

唯讀檢視線 B 工作樹 `gs2-lane-b` 的 `D365VerseReplySchemaCapability.cs`、`D365VerseReplySource.cs`、`VerseReplyPersistenceProtocol.cs` 及其 CR-B-011 合成測試。離線候選的結構方向如下，均不是已發布 D365 讀回：

- `new_gs2versehistory` 使用 Primary ID `new_gs2versehistoryid`、`UserOwned`、`Audit=true`、`versionnumber` 與啟用的 optimistic concurrency。欄位候選為 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_recentverseids` Memo(4000)。Active key 欄序為 `(new_tenantid,new_contactid)`。
- `new_gs2versereceipt` 使用 Primary ID `new_gs2versereceiptid`、`UserOwned`、`Audit=true`、`versionnumber` 與啟用的 optimistic concurrency。欄位候選為 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_channelid` Lookup(new_linechannel)、`new_operationid` String(36)、`new_selectionstatus` Choice（100000000 Selected、100000001 NoVerseAvailable）、選填 `new_verseid` Lookup(new_verse)、`new_selectedon` UserLocal／DateAndTime。Active key 欄序為 `(new_tenantid,new_operationid)`。
- adapter 對兩表檢查 Primary ID、UserOwned、Audit=true、BigInt `versionnumber`、optimistic concurrency 及兩把 key 的唯一名稱、Active 狀態與欄序。既有 history 使用 RowVersion 和 `IfRowVersionMatches` 更新；首次 history Create（若需要）及 receipt Create 放在單一 `ExecuteTransactionRequest`，競爭或結果不明後沿原 OperationId 查回。測試源碼有核對該 request shape、NoVerseAvailable 的 null verse 收據及重播；這些是合成 SDK 測試，不是 D365 實機結果。

發現 metadata gate 尚未驗證全部必要欄位的 `RequiredLevel`，也沒有核對 `PrimaryNameAttribute`。目前 `RequireString`／`RequireLookup` 只核型別、長度或 target；`new_recentverseids`、`new_name`、`new_channelid`、`new_selectionstatus`、`new_selectedon` 等必要性不符時仍可能使 gate 回報 Ready。線 B 應將 requiredness 與 Primary Name logical name 納入 strict gate，並以合成錯誤 metadata 測試證明 fail closed。此缺口不改變上述欄型候選，但在修正及測試前，metadata gate 不足以作為完整 schema acceptance。

收據保存期限仍無權威值。Active 90 的 GS-D15「資料保留表」為待決定，01B G2-1 僅規定最近十節，未規定原 Webhook 收據期限或來源重送上限。Audit log 期限、邀請期限或自行設定 TTL 都不能代替該決定。因此不核定期限、清理排程或刪除授權，收據清理保持停用，亦不因未定期限而阻止線 B 繼續離線 SDK 矩陣。正式欄鍵驗收仍需新鮮已發布 metadata 讀回及 GS-D15 權威決定。

本次僅唯讀檢視線 B 工作樹與計畫文件，未修改線 B 檔案，未產生 schema plan，未連線或寫入 D365；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 00:16 原事件鍵與教會範圍補核

另核對 `CheckInHandler`、`VerseReplyPersistenceProtocol.CreateOperationId` 與 `D365VerseReplySource.ReadReceipt`。OperationId 只依固定組織、Webhook 原 Channel 與 EventId 產生，刻意不含 Contact／目前教會；但 receipt Alternate Key 是 `(new_tenantid,new_operationid)`，資料讀取也必須先以當次 `scope.ChurchId` 篩選 `new_tenantid`。因此 tenant-scoped key 只保證同一教會內唯一，不能單獨保證跨教會重綁後仍找到同一原事件收據。若原事件在重送時解析至不同教會，adapter 可能查不到原教會的收據；在同一 Channel 被重新歸屬且伺服器接受新範圍的情況下，資料庫鍵也允許另一教會建立相同 OperationId 的第二張收據。

此為需線 B 明確解決的操作契約，不據此自行改 schema。請證明原 Webhook 的教會範圍在所有重送期間由權威來源固定且不能改派，並測試同 OperationId 換教會／Contact 時 fail closed；若此不變條件不能成立，應調整原事件定位／鍵模型，使原事件先被唯一識別並可拒絕範圍變更，而不跨教會暴露收據。既有測試只證明 `CreateOperationId` 不以 Contact 作輸入，沒有驗證 adapter 對改變 tenant scope 的重播行為。

本補核仍為唯讀源碼／測試契約檢查，未修改線 B 工作樹、未產生 schema plan、未連線或寫入 D365；外部雙模型審查維持未完成。

## 2026-12-09 00:45 線 B 現行候選與定向測試複核

唯讀複核 `gs2-lane-b` 現行 `D365VerseReplySchemaCapability`、`D365VerseReplySource`、純協議及 CR-B-011 測試。欄型候選、兩表 `UserOwned`／`Audit=true`、Primary ID 名稱、BigInt `versionnumber`、optimistic concurrency、兩把 Active key 欄序 `(new_tenantid,new_contactid)` 與 `(new_tenantid,new_operationid)`，以及 history RowVersion `IfRowVersionMatches` 更新和歷史變更／receipt Create 同一 `ExecuteTransactionRequest` 的方向仍符合暫定契約。`new_selectedon` 為 UserLocal／DateAndTime；`new_selectionstatus` 區分 Selected 與 NoVerseAvailable，後者明確以 null verse 表示。此為候選程式核對，不是已發布 D365 metadata 讀回。

定向執行 `dotnet test SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore --filter FullyQualifiedName~Daily.D365VerseReply`，11 項中 10 通過、1 失敗。失敗 `D365VerseReplySourceTests.ExecuteWithChannel_OriginalEventReplayAfterChurchChangeDoesNotCreateSecondReceipt` 預期拒絕跨教會重播，實際沒有丟出例外。原因可由現行程式及替身重現：`ReadReceipt` 同時按新 `scope.ChurchId` 與原 OperationId 查詢，因 tenant 不同讀不到原教會收據；接著新教會歷史讀回成功並送出新交易。該測試沒有證明目前 adapter 能阻止同一原事件跨教會建立第二張收據，這是候選的阻斷缺陷。線 B 須修正事件唯一定位／讀回契約或提供可驗證的權威不可改派不變條件，且定向測試全數通過後再交核。

metadata gate 仍只對 `new_verseid` 核 `RequiredLevel.None`，未對其餘必填欄位驗 RequiredLevel，亦未核 `PrimaryNameAttribute`；現有負向測試只注入部分 Owner／Audit／key／選項差異，未覆蓋這兩種 gate 缺口。CR-B-011 仍未逐欄列出完整 requiredness，receipt `new_name` 雖在 adapter 以 OperationId 衍生，變更單未明定該來源及穩定格式；Account／Contact Lookup 刪除或合併的 cascade 契約亦未定義。請補明並加入 fail-closed 負向測試。OperationId 使用 `DeterministicGuid.Create("Gs2.CheckIn.VerseReply.v2", organizationId, channelId, webhookEventId)`，為固定組織、原 Channel 與原 EventId 的穩定識別，但不含教會。收據 Active key 仍含 tenant，故必須另外解決跨教會原事件定位，不能以此衍生鍵代替。

GS-D15 沒有原 Webhook 收據權威保存期間或來源重送上限，線 C 不設定 TTL、不核准排程或清理，收據清理維持停用。線 B 工作樹有未提交變更，本次未修改其檔案；未產生 schema plan、未連線或寫入 D365。正式 DI／LiveGS2 維持關閉。外部雙模型審查因供應商額度不足未完成，未標記通過。

## 2026-12-09 01:03 線 B 全域原事件鍵修正複核

線 B 00:48 修正後，`new_gs2versereceipt` 的暫定 Active key 改為單欄 `(new_operationid)`，`ReadReceipt` 只按全組織唯一 OperationId 查詢，再逐項驗證保存的 tenant、Contact、Channel、狀態及經文；scope 不符即拒絕。原跨教會重播案例現在可讀到原教會收據並在交易前 fail closed。定向 `dotnet test SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore --filter FullyQualifiedName~VerseReply` 為 29／29 通過；較窄的 `FullyQualifiedName~Daily.D365VerseReply` 為 15／15 通過。這些是線 B 離線合成測試，不是 D365 發布讀回。

全組織單欄鍵的欄型可行性已核對。Microsoft Dynamics 365 Customer Engagement on-premises 9.1 文件列 `StringAttributeMetadata`（單行文字）為有效 Alternate Key 欄型，並限制每鍵 900 bytes、16 欄。候選 `new_operationid` 為必填 `String(36)`，只存 canonical GUID D 格式，單欄且不含文件列出的特殊字元，因此在平台限制內可作唯一鍵。此僅確認候選形狀可行，仍需以部署工具及新鮮已發布 metadata 確認 key 存在且索引狀態為 Active。

RequiredLevel gate 現已涵蓋候選必填欄及 PrimaryNameAttribute `new_name`。負向測試包含兩實體 PrimaryName、history `new_name`、receipt `new_operationid` 及選填 `new_verseid` 的 RequiredLevel 差異；尚未逐項注入 `new_tenantid`、`new_contactid`、`new_recentverseids`、`new_channelid`、`new_selectionstatus`、`new_selectedon` 的錯誤 RequiredLevel。程式均使用共同 `IsRequired` 守門，但建議補齊逐欄 metadata 突變測試以防日後欄位各自偏離。

尚未補入 CR-B-011 的兩項持久契約是 receipt `new_name` 的穩定來源／格式（現 adapter 使用 `Gs2VerseReceipt:{OperationId:N}`），以及 Account／Contact 刪除或合併時的 relationship cascade 行為。GS-D15 原事件 receipt 權威保存期限與來源重送上限仍未核定；線 C 不設定 TTL、不授權清理，清理保持停用。故本次只條件式確認全域唯一字串鍵與程式 gate 候選，不批准 D365 結構，不產生 schema plan、不連線或寫入 D365，也不開啟正式 DI／LiveGS2。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 01:15 線 B 檔案品質補核

線 B 工作樹 `python tools/RepoQuality/check_file_documentation.py` 檢查 3,274 個檔案、零失敗。CR-B-011 的三個新 adapter／協議檔及三個新測試檔均核對為 UTF-8 無 BOM、CRLF、末尾 CRLF。此項只證明文件結構與位元組格式，不替代完整語意審查、外部雙模型審查或 D365 已發布 metadata 讀回。線 B 工作樹仍有未提交變更，本次未修改其檔案。

## 2026-12-09 01:36 線 B CR-B-011 候選續核

唯讀核對線 B 最新未提交的 `D365VerseReplySchemaCapability`、D365 adapter、純協議及合成測試。`new_gs2versehistory` 候選為 `UserOwned`、`Audit=true`、Primary ID `new_gs2versehistoryid`、Primary Name `new_name`、BigInt `versionnumber` 且啟用 optimistic concurrency；必填欄位是 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_recentverseids` Memo(4000)。其 Active key 為 `new_ak_gs2versehistory_contact(new_tenantid,new_contactid)`。

`new_gs2versereceipt` 候選亦為 `UserOwned`、`Audit=true`、Primary ID `new_gs2versereceiptid`、Primary Name `new_name`、BigInt `versionnumber` 且啟用 optimistic concurrency；欄位含必填的 tenant／Contact／Channel、String(36) canonical GUID `new_operationid`、Selected／NoVerseAvailable Choice、必填 UserLocal／DateAndTime `new_selectedon`，以及選填 `new_verseid`。其 Active key 已改為全組織唯一單欄 `new_ak_gs2versereceipt_operation(new_operationid)`，與 history 複合鍵不同。adapter 按原 OperationId 全域讀回後逐欄比較 tenant、Contact、Channel 及終態，範圍不符拒絕；`new_name` 目前由 `Gs2VerseReceipt:{OperationId:N}` 穩定產生。候選結構欄型及 D365 9.1 字串鍵限制相容，但尚未有 goodshepherd20 新鮮已發布 metadata 讀回。

既有 history 以系統 RowVersion 和 `IfRowVersionMatches` 更新，首次 history Create 或 CAS Update 與 receipt Create 放在同一 `ExecuteTransactionRequest`。測試定義也涵蓋 no-verse 終態收據及跨教會重送拒絕。Schema gate 對四個 Account／Contact relationship 都要求 Delete=Restrict，負向測試各注入 Cascade 漂移；必填欄位 RequiredLevel 與 PrimaryName 的負向項目已列入測試矩陣。線 C 首次定向執行曾在測試檔兩個 `Relationship` helper 呼叫編譯失敗，測試檔隨後更新，再執行 `dotnet test .\\SpeechMessageProducts.GoodShepherd2.Web.Tests\\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore -c Release --filter FullyQualifiedName~VerseReply` 得 42／42 通過、0 失敗、0 略過。保存輸出於 `C:/ProgramData/SpeechMessage/evidence/gs2/G2-1/cr-b-011-lane-c-review-20261209-0133/dotnet-test.log`，SHA-256 `A4C3F699B886D6955915A63AEDDCD3002A7A6105364F220A9085ECA8A039940F`。所有結果均為離線合成候選驗證。

GS-D15「資料保留表」仍為待決定，沒有原 Webhook receipt 的權威保存期限或來源重送上限。線 C 不推定 TTL、不核准清理排程或刪除；清理保持停用。結論為欄鍵與交易候選可繼續離線驗證，並非 D365 schema 核准、正式 DI 註冊或部署放行。未產生 schema plan、未連線或寫入 D365、未修改線 B 工作樹。外部雙模型審查因供應商額度不足未完成，維持未完成。

## 2026-12-09 02:14 線 B CR-B-011 再核

重新唯讀核對 `gs2-lane-b` 現有候選檔與測試，並執行 `dotnet test SpeechMessageProducts.GoodShepherd2.Web.Tests/SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore -c Release --filter FullyQualifiedName~VerseReply`，42／42 通過、0 失敗、0 略過。history 欄型為 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000)，history 與 receipt 皆為 UserOwned、Audit=true，Primary ID／Primary Name、BigInt `versionnumber` 與 optimistic concurrency 均由 strict metadata gate 核對。history Active key 欄序為 `(new_tenantid,new_contactid)`；receipt Active key 欄序為全組織唯一 `(new_operationid)`。receipt 其餘候選欄位及 `new_selectedon` UserLocal／DateAndTime、Selected／NoVerseAvailable 終態與選填 `new_verseid` 亦由 gate 核對。

adapter 以系統 RowVersion 和 `IfRowVersionMatches` 更新既有 history，首次 history Create 或 CAS Update 與原事件 receipt Create 位於同一 `ExecuteTransactionRequest`。receipt 依全組織唯一原 OperationId 讀回，再核對 tenant、Contact、Channel、狀態及經文；跨 scope 不符拒絕。候選 metadata gate 對四個 Account／Contact 關聯要求 Delete=Restrict，測試注入四種級聯差異並驗證 fail closed。以上均為線 B 未提交候選的離線核對與合成測試，不代表 goodshepherd20 已發布 metadata 讀回或 schema 核准。

計畫 `90_工作包清冊.md` 的 GS-D15 仍為「待決定」，01B G2-1 亦未提供 Webhook 原事件 receipt 的保留期限或來源重送上限。故無可引用的權威期限或清理授權；receipt 清理保持停用，不推定 TTL，不排清理工作。正式 DI／LiveGS2、D365 plan／apply 仍未放行。外部雙模型審查因供應商額度不足未完成，未標示通過。

## 2026-12-09 11:43 線 B CR-B-011 最新候選複核

唯讀檢視 `gs2-lane-b` 當前未提交候選，並重新執行 `dotnet test .\SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore -c Release --filter FullyQualifiedName~VerseReply`，net10.0 42／42 通過、零失敗、零略過。TRX 位於線 B 工作樹 `SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/crb011-review.trx`，SHA-256 `5D1E9EA4E5C47490184D727793C3BF6BBA3633A0484CF67A56C4BA47242AB168`。

現有候選欄型、兩表 UserOwned／Audit=true、Primary ID／Name、必填欄位 RequiredLevel、版本欄與 optimistic concurrency、history Active key `(new_tenantid,new_contactid)`、receipt 全組織唯一 Active key `(new_operationid)`，以及 history Create／RowVersion CAS 與 receipt Create 同一 `ExecuteTransactionRequest`，均與暫定方案一致。`CreateOperationId` 使用固定 purpose `Gs2.CheckIn.VerseReply.v2`，依序輸入 organization GUID、原 Channel 與 Webhook EventId，底層以帶型別及長度的 UTF-8 SHA-256 輸入產生穩定 GUID；不依目前教會或 Contact 綁定。Receipt `new_name` 使用 `Gs2VerseReceipt:{OperationId:N}`，實際長度為 48 字元，修正 01:36 審查文字所載 51 字元。

仍有一項 metadata gate 缺口：`D365VerseReplySchemaCapability` 僅核對四個 Account／Contact relationship 的 `CascadeConfiguration.Delete=Restrict`，未檢查 `CascadeConfiguration.Merge` 或定義父 Account／Contact 合併時子列應有的權威行為。既有 42 項結果只證明 Delete 差異 fail closed，不足以證明 Merge 語意。已通知線 B 補明預期 Merge 行為，並在 metadata gate 與合成負向測試驗證；補齊前本候選仍屬條件式離線核對。

GS-D15 仍無原 Webhook receipt 權威保留期或來源重送上限；receipt 只新增而無授權清理時會持續累積。線 C 不推定 TTL、不核准排程或刪除，清理停用。此次未產生 schema plan、未連線／寫入 D365、未改線 B 工作樹，未開正式 DI／LiveGS2；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 14:51 Asia/Taipei (UTC+08:00) 線 B 交接再核

依線 B 新交接再次比對協作 `D365變更單.md` 的 CR-B-011、線 B `gs2/lane-b` 的 `D365VerseReplySchemaCapability`／`D365VerseReplySource` 與前次保存的 VerseReply Release TRX。線 B 工作樹目前未提交變更是代登出席，不包含 CR-B-011 adapter 或 metadata gate 更新；CR-B-011 檔案仍為 2026-12-08 17:34–17:35 UTC 修改版本，因此沒有新的 CR-B-011 測試回執可替代前次結果。

CR-B-011 暫定候選欄位仍為：`new_gs2versehistory` 的 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000)；`new_gs2versereceipt` 的 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_channelid` Lookup(`new_linechannel`)、`new_operationid` String(36)、`new_selectionstatus` Choice（100000000 Selected、100000001 NoVerseAvailable）、選填 `new_verseid` Lookup(`new_verse`) 及 `new_selectedon` DateTime/UserLocal/DateAndTime。兩表候選皆 UserOwned、Audit=true，Primary ID／Primary Name 及必要欄位 RequiredLevel 由 metadata gate 檢查。History Active key 欄序為 `(new_tenantid,new_contactid)`；receipt 是全組織唯一 Active key `(new_operationid)`。History 首次 Create 或 RowVersion `IfRowVersionMatches` CAS Update 與 receipt Create 使用同一 `ExecuteTransactionRequest`。

剩餘阻斷項未變：strict metadata gate 只驗四條父 Account／Contact 關聯的 Delete=Restrict，沒有定義或驗證 Merge；GS-D15 仍沒有原事件 receipt 的權威保存期間及來源重送上限。故 receipt 清理維持停用，不設定 TTL、排程或刪除授權。前次 42／42 是離線合成測試，沒有 D365 新鮮已發布 metadata 讀回；不核准 schema、DI 或 LiveGS2。

另對線 B 未提交的 `D365ProxyAttendanceOwner` 做結構唯讀交叉核對：它以 `OptionSetValue` 將伺服器來源 `D365AttendanceSource.Proxy=100000001` 寫入 `new_present_record.new_source`。phase 10 候選及 2026-12-07 19:38 goodshepherd20 metadata 快照均將該欄定義為 Choice，含 100000000–100000003 四值，快照 SHA-256 為 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。因此 Proxy 值不是新 D365 結構需求；此快照屬歷史封存資料，不是本日新鮮讀回，也不授權部署。

另依線 B 候選執行 `dotnet test .\SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~DailyProxyAttendance|FullyQualifiedName~D365AttendanceWeeklyStore"`，net10.0 33／33 通過、零失敗、零略過。測試涵蓋來源選項寫入、既有來源保留與代登 Host 組合；此為線 B 未提交候選的離線測試，未執行 CR-B-011 測試，不代表 D365 發布讀回。建置輸出有既存 `ToolUtility/Channels/ChannelCredentialExecutor.cs` CS8632 nullable context 警告。

本次僅做協作單、候選源碼、schema 清單及歷史快照的唯讀核對與定向離線測試，未修改線 B 工作樹，未產生 plan／apply，未連線或寫入 D365。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 15:02 Asia/Taipei (UTC+08:00) 線 B 代登出席提交複核

重新核對線 B `gs2/lane-b` 最新提交 `9645c4fb0ca4b5b5319243848dd42965cf4b9f8a`（`G2-1 feat: 接入小組代登週列寫入 owner`），其工作樹乾淨。此提交加入 `D365ProxyAttendanceOwner`，由伺服器固定來源 `D365AttendanceSource.Proxy=100000001` 委派既有 `D365AttendanceWeeklyStore` 建立 G2-1 週列，並以合成測試驗證來源 Choice、既有來源不被改標及 Host 組合。提交後重跑 `dotnet test .\SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj --no-restore -c Release --filter "FullyQualifiedName~DailyProxyAttendance|FullyQualifiedName~D365AttendanceWeeklyStore"`，net10.0 33／33 通過，零失敗、零略過。建置仍有既存 `ToolUtility/Channels/ChannelCredentialExecutor.cs(30,78)` CS8632 nullable context 警告。

欄位歸屬複核：phase 10 `new_present_record.new_source` 是 Choice，既有候選選項值為 100000000–100000003；2026-12-07 19:38 goodshepherd20 封存 metadata 亦為 Choice，快照 SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。phase 11 schema 中同名字串欄屬 `new_calendarday.new_source`，並非 `new_present_record`，兩者沒有 entity/type 衝突。封存快照不是本日新鮮讀回。這次候選未提出 D365 結構變更單，無新 schema plan 或 apply 需求。

CR-B-011 不隨本次代登提交更新：Merge 語意 gate 及 GS-D15 收據保存期限仍待補，receipt 清理維持停用；沒有新鮮已發布 metadata，正式 DI／LiveGS2 仍關閉。上述測試只驗證線 B 已提交的離線候選，不代替 CR-B-011 的 42 項測試或 D365 讀回。未連線或寫入 D365、未修改線 B 工作樹。外部雙模型審查因供應商額度不足未完成。## 2026-12-09 18:09 Asia/Taipei (UTC+08:00) 線 B 最新交接複核

唯讀檢視線 B `gs2/lane-b`，HEAD 為 `42edd77f9 docs: 更新 G2-1 實機前置進度`，工作樹乾淨。現行候選核對結果如下。

- `new_gs2versehistory`：`UserOwned`、`Audit=true`；Primary ID `new_gs2versehistoryid`、Primary Name `new_name`；必填 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_recentverseids` Memo(4000)。要求 BigInt `versionnumber` 及 optimistic concurrency。Active key `new_ak_gs2versehistory_contact` 欄序為 `(new_tenantid,new_contactid)`。
- `new_gs2versereceipt`：`UserOwned`、`Audit=true`；Primary ID `new_gs2versereceiptid`、Primary Name `new_name`；必填 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_channelid` Lookup(new_linechannel)、`new_operationid` String(36) canonical GUID、`new_selectionstatus` Choice（100000000 Selected、100000001 NoVerseAvailable）、`new_selectedon` UserLocal／DateAndTime；選填 `new_verseid` Lookup(new_verse)。要求 BigInt `versionnumber` 及 optimistic concurrency。Active key `new_ak_gs2versereceipt_operation` 是全組織唯一單欄 `(new_operationid)`。
- 既有歷史更新使用系統 RowVersion 與 `IfRowVersionMatches`；新歷史 Create 或 CAS Update 和該原事件 receipt Create 置於單一 `ExecuteTransactionRequest`，交易失敗會整體回滾。`NoVerseAvailable` 不改歷史，只需在同事件鍵下原子建立終態 receipt。結果未知時以原 OperationId 新租約唯讀讀回，最多三次；不換鍵或重送原交易。
- 以線 B 當前 Release/net10.0 候選重跑 `FullyQualifiedName~VerseReply`，42／42 通過、0 失敗、0 略過。新 TRX `gs2-lane-b/SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/crb011-lane-c-review-20261209-1808.trx` SHA-256 `54140D8FAC95CE9AB65F8DF12886147D050604FEACE68C0D3E6D520BF97471A7`。此為離線合成 SDK 測試。

仍有兩個未閉合項目。metadata gate 只驗四條 Account／Contact 關聯的 `Delete=Restrict`，未定義或驗證 Merge 行為，需線 B 補權威預期值與 strict gate 測試。GS-D15 尚未核定原 Webhook receipt 保存期限或來源重送上限，故無權威清理期間；不設定 TTL、不排清理、不刪除，receipt cleanup 維持停用。

無 goodshepherd20 新鮮已發布 metadata 讀回；本次不產生 schema plan、不核准結構、正式 DI 或 LiveGS2，也未連線／寫入 D365。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 19:50 Asia/Taipei (UTC+08:00) 線 B CR-B-011 候選再核

唯讀檢查線 B `gs2/lane-b` 現況。分支 HEAD 為 `49b816ab7f5a82662bb5c8145e17bf85cdd897da`；工作樹有三個 CareTask 檔案未提交修改，CR-B-011 的 schema gate、adapter 與測試檔未列為修改。本輪未碰線 B 檔案。

欄型與交易候選符合變更單目前標示的暫定形狀：兩表均為 `UserOwned`、`Audit=true`，`new_gs2versehistory` 必填 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000)，Active key 欄序 `(new_tenantid,new_contactid)`；`new_gs2versereceipt` 必填 `new_name` String(100)、tenant／Contact／Channel Lookup、`new_operationid` String(36)、兩個固定 Choice 值及 `new_selectedon` UserLocal／DateAndTime，`new_verseid` 為選填 Lookup，Active key 為全組織單欄 `(new_operationid)`。adapter 以固定組織、原 Channel、原 Webhook EventId 產生不含可變教會／Contact 的原事件鍵，讀回後比對保存範圍及終態；history Create 或 RowVersion `IfRowVersionMatches` 更新與 receipt Create 置於同一 `ExecuteTransactionRequest`。`NoVerseAvailable` 不改歷史且 receipt 不帶 verse。

本輪以線 B 當前程式重跑 Release/net10.0 `FullyQualifiedName~VerseReply`，42／42 通過、0 失敗、0 略過。TRX：`gs2-lane-b/SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/crb011-lane-c-followup.trx`，SHA-256 `097A5812C93E3A48E03AF78C97E491711EE3B10A01FF121C7DA337302D48F607`。結果是離線合成測試。

阻擋仍在：metadata gate 對四條 Account／Contact relationship 僅核 `Delete=Restrict`，沒有定義或核對 `Merge` 行為，也沒有 Merge 漂移負向測試；不得據此宣稱父列合併語意已驗收。GS-D15 未提供原 Webhook receipt 權威保存期及來源重送上限，故保留／清理期間無法核定，receipt 清理維持停用。沒有 goodshepherd20 新鮮已發布 metadata 讀回，不批准 schema、正式 DI、LiveGS2、plan 或 apply。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 20:01 Asia/Taipei (UTC+08:00)｜CR-B-011 Merge 行為決定

依 05 §7 對尚未寫明的平台選擇作【暫定】判定：CR-B-011 四條父 Account／Contact 關聯的預期 `CascadeConfiguration.Merge` 一律為 `CascadeType.Cascade`，原 `Delete=Restrict` 不變。Microsoft Learn 的 Dynamics 365 Customer Engagement on-premises 關聯文件說明 Merge 使用 Cascade All，且當被參照實體為 account、contact 或 lead 時會執行級聯。此平台規則適用於本案四條 Account／Contact lookup 關聯。參考 [Create 1:N relationships in Dynamics 365 Customer Engagement (on-premises)](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/customize/create-and-edit-1n-relationships) 與 [Configure table relationship cascading behavior](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/configure-entity-relationship-cascading-behavior)。

已在協作通知交線 B 依此值補 strict metadata gate，對四條 relationship 各自注入非 Cascade 的負向測試，並保留正向精確讀回。這是暫定欄鍵／gate 設計決策，不是 goodshepherd20 新鮮已發布 metadata、schema plan 或 apply 證據；沒有 D365 操作。GS-D15 收據保存期與來源重送上限仍缺權威值，receipt 清理繼續停用。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 20:20 Asia/Taipei (UTC+08:00)｜線 B Merge gate 提交複核

線 B 已提交 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520`（`G2-1 fix: 驗證經文關聯合併行為`）。提交內 strict metadata gate 對四條 Account／Contact relationship 要求 `Delete=Restrict` 及 `Merge=Cascade`，合成 metadata 對每條 Merge 注入 `NoCascade`，未就緒且資料寫入數為零。線 C 對該提交後乾淨工作樹以 Release/net10.0 重跑 `FullyQualifiedName~VerseReply`，46／46 通過、0 失敗、0 略過；TRX `gs2-lane-b/SpeechMessageProducts.GoodShepherd2.Web.Tests/TestResults/crb011-merge-commit-dbb6a31.trx`，SHA-256 `FF1BD20C7B619DC98C0771DBE2A77067F8F0FB3AD43D9285A830A0C661B98EFF`。此為離線合成 gate 與 adapter 測試，不是 goodshepherd20 新鮮 metadata 或 schema 核准。

CR-B-011 候選的欄型、Owner／Audit、history／receipt Active key 與 CAS／同交易形狀仍符合暫定設計。GS-D15 收據權威保存期及來源重送上限仍無依據，清理停用；正式 DI／LiveGS2／schema plan／apply 保持關閉。外部雙模型審查因供應商額度不足未完成。
## 2026-12-09 21:28 Asia/Taipei (UTC+08:00) CR-B-011 Merge gate 與現行結構再核

唯讀核對線 B `gs2/lane-b` 提交 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520` 的 metadata capability、adapter、合成測試及協作變更單。線 B 工作樹另有未追蹤 `SpeechMessageProducts.GoodShepherd2.Web.Tests/Daily/AttendanceLiveTests.cs`，與本次 CR-B-011 無關；未修改或移動。以該提交內容重跑 Release/net10.0 `FullyQualifiedName~VerseReply`，46／46 通過、零失敗、零略過。TRX 已複製至本工作樹 `wp-reports/evidence/crb011-lane-c-rereview-20261209.trx`，SHA-256 `E62455268357A9B3E346370BD73AFFCD243614D3F91B816FCC00D508070713BB`；線 B 測試產出的臨時 TRX 已移除。

- 欄位候選與 gate：history `new_gs2versehistory` 為 UserOwned、Audit=true、Primary ID `new_gs2versehistoryid`、Primary Name `new_name`、BigInt `versionnumber`、optimistic concurrency；必填欄位為 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_recentverseids` Memo(4000)。receipt `new_gs2versereceipt` 為 UserOwned、Audit=true、Primary ID `new_gs2versereceiptid`、Primary Name `new_name`、BigInt `versionnumber`、optimistic concurrency；必填欄位為 `new_name` String(100)、`new_tenantid` Lookup(account)、`new_contactid` Lookup(contact)、`new_channelid` Lookup(new_linechannel)、`new_operationid` String(36)、`new_selectionstatus` Choice、`new_selectedon` UserLocal／DateAndTime；`new_verseid` Lookup(new_verse) 選填，只有 Selected 必須有經文，NoVerseAvailable 必須為 null。metadata gate 逐項檢查上述 RequiredLevel、Lookup target、日期行為、主鍵／主名稱、Owner、Audit、版本及並行設定。
- Active key 欄序：history `new_ak_gs2versehistory_contact(new_tenantid,new_contactid)`；receipt `new_ak_gs2versereceipt_operation(new_operationid)`，後者為全組織唯一。gate 精確檢查兩鍵名稱、Active 狀態及欄序。變更單第 115 列及本次候選皆採單欄全域 OperationId 鍵；正文較早的第 65 行仍留有已被取代的 `(new_tenantid,new_operationid)` 舊候選，應視為歷史文字，避免與後續明確修正混淆。
- 交易候選：OperationId 依固定組織、原已驗 Channel 及 WebhookEventId 穩定產生，不受目前 Contact／教會綁定改變。既有 history 更新使用 RowVersion 與 `IfRowVersionMatches`；新 history Create 或 CAS Update 與原事件 receipt Create 共用一個 `ExecuteTransactionRequest`。競爭／結果不明後沿原 OperationId 讀回並驗證 tenant、Contact、Channel 及終態；scope 不符拒絕，不能另建 receipt。合成測試覆蓋 request 形狀與原鍵重播，均不構成 D365 實機讀回。
- 父列關聯：提交 `dbb6a31b6` 已新增四條 Account／Contact 關聯的 `Merge=Cascade` 嚴格 gate，並以每條關聯的 NoCascade 負向案例驗證拒絕；原有 Delete=Restrict 驗證保留。這證明 gate 會拒絕策略漂移，但 CR-B-011 變更單目前只明定 Delete=Restrict，未找到 Merge=Cascade 的權威決定或合併後歷史／receipt 歸屬語意。因此 Merge 預期值仍屬未核定候選，不能僅由測試通過推成已核准契約。
- 保存／清理：目前計畫 90 的 GS-D15 仍為「待決定」，01B G2-1 未規定 Webhook 原事件 receipt 的權威保存期間或來源重送上限。無可核實 TTL、過期標記時點或清理授權。維持 receipt cleanup 停用，不新增 TTL、清理排程或刪除；不得把 Audit log 保存期替代應用 receipt 保存期。

本次只作離線文件、源碼與合成測試核對，沒有新鮮 goodshepherd20 已發布 metadata，不代表兩表、欄位或 key 已部署／發布，也不核准正式 DI 或 LiveGS2。未產生 schema plan，未連線或寫入 D365。外部雙模型審查因供應商額度不足未完成，未標示通過。

## 2026-12-09 22:22 Asia/Taipei (UTC+08:00)｜更正 Merge 契約狀態並更新 G4-2 離線候選驗證

更正 21:28 記錄的 Merge 結論：線 C `GS2-決策紀錄-線C.md` 已於 2026-12-09 20:01 明列 CR-B-011 四條 Account／Contact 關聯 `Merge=Cascade` 為【暫定】採用決定，來源為 D365 9.1 關聯行為判讀；因此不再把 Merge 值列為無決定或待決。線 B `dbb6a31b6` 的四條 strict Merge gate 與 NoCascade 負向測試符合此暫定決定。該決定仍不構成 goodshepherd20 新鮮 metadata 讀回或結構發布證據。

重核 G4-2 CR-A-015 離線候選時，將 phase 12 自訂 BigInt 支援限制於 `12-lifecycle-persistence`，其餘 schema scope 不接受 BigInt；為五張旁表建立精確欄位清冊與只新增 plan gate，明確限 goodshepherd20，CLI apply 在連線前拒絕。Release/net10.0 定向測試 21／21 通過、零失敗、零略過，包含欄鍵清冊、未核欄位拒絕、plan 動詞白名單、錯誤組織、BigInt metadata 投影、非 lifecycle scope BigInt 拒絕及 apply 零連線拒絕。TRX `wp-reports/evidence/g4-lifecycle-persistence-20261209.trx` SHA-256 `0414990ED6EA49AA26787C399C6446E6B03F763F51D799F7E81AAD26F644D118`。

這是離線定義與部署工具候選，不是 plan/apply 或 D365 讀回。沒有新鮮 goodshepherd20 metadata，未連線或寫入 D365。GS-D15 原事件 receipt 權威保存期限與重送上限仍待決，receipt 清理保持停用。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 23:16 Asia/Taipei (UTC+08:00) 線 B CR-B-011 最新候選核對

線 B `gs2/lane-b` HEAD 為 `615690d0bfaee6ec26f7c93003452b7a3374e078`。唯讀比較確認 CR-B-011 schema capability、adapter 與兩個合成測試檔相對 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520` 無差異；線 B 的其他未提交檔案與本案無關，未修改。

- 欄位與擁有權：`new_gs2versehistory`、`new_gs2versereceipt` 候選均為 `UserOwned`、`Audit=true`，各自 Primary ID、`new_name` Primary Name、BigInt `versionnumber` 及 optimistic concurrency 均由 strict gate 精確檢查。History 的必填欄為 String(100)、Account／Contact Lookup、Memo(4000)；receipt 的必填欄為 String(100)、Account／Contact／`new_linechannel` Lookup、String(36) OperationId、兩值 Choice、UserLocal／DateAndTime `new_selectedon`。選填 `new_verseid` 只允許 `NoVerseAvailable` 為 null；Selected 必須指向正式經文。
- Active key：history `new_ak_gs2versehistory_contact` 欄序 `(new_tenantid,new_contactid)`；receipt `new_ak_gs2versereceipt_operation` 為全組織唯一單欄 `(new_operationid)`。兩者都要求 metadata 狀態為 Active，欄序逐項相等。
- RowVersion／原子性：history 既有列帶原生 RowVersion 並使用 `UpdateRequest.ConcurrencyBehavior=IfRowVersionMatches`；首次 history Create 或 CAS Update 與 receipt Create 放進同一 `ExecuteTransactionRequest`。交易錯誤／回覆未知後使用新租約依原 OperationId 唯讀查 receipt，核對 tenant、Contact、Channel 與終態；不換鍵、不重送該交易。四條父 Account／Contact relationship gate 精確要求 `Delete=Restrict`、【暫定】`Merge=Cascade`。
- 保存／清理：實作計畫 90 的 GS-D15 仍為「待決定」，01B 未給 Webhook receipt 權威保存期限或來源重送上限。沒有可核定的 TTL、到期狀態或刪除授權；receipt cleanup 維持停用，不排程、不刪除。這是未閉合的權威資料缺項。

最近可對應此程式候選的 VerseReply Release 合成回執為 46／46，TRX SHA-256 `E62455268357A9B3E346370BD73AFFCD243614D3F91B816FCC00D508070713BB`。本次是文件與源碼唯讀核對，未重跑測試、未取得 goodshepherd20 新鮮已發布 metadata，未產生 schema plan，未連線或寫入 D365。候選符合離線 gate 與同交易方向，仍不構成已發布讀回或清理期限核定。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 03:01 Asia/Taipei (UTC+08:00) CR-B-011 線 B 最新候選覆核

唯讀檢查線 B `gs2/lane-b`，目前 HEAD 為 `ec4a7e398da8078630cfb4dd0cf4e2b83ca0038c`。相對 Merge gate 提交 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520`，CR-B-011 的 schema capability、D365 adapter、純交易協議與相關測試沒有變更；線 B 工作樹的未提交內容是其他每日出席測試、90 清冊與進度資料，未碰觸。

- 欄位與結構候選：兩表均為 UserOwned、Audit=true，Primary Name 為 `new_name`，Primary ID、BigInt `versionnumber` 與 optimistic concurrency 由 strict metadata gate 核對。History 的必填欄位為 `new_name` String(100)、`new_tenantid` Account Lookup、`new_contactid` Contact Lookup、`new_recentverseids` Memo(4000)。Receipt 的必填欄位為 `new_name` String(100)、tenant／Contact／Channel Lookup、`new_operationid` String(36)、`new_selectionstatus` Choice、`new_selectedon` UserLocal／DateAndTime；`new_verseid` Lookup 為選填，Selected 必須有正式 Verse，NoVerseAvailable 必須為 null。選項值為 100000000 與 100000001。
- 唯一鍵：History `new_ak_gs2versehistory_contact` 必須 Active，欄序 `(new_tenantid,new_contactid)`。Receipt `new_ak_gs2versereceipt_operation` 必須 Active 且全組織唯一，欄序 `(new_operationid)`。此單欄全域鍵與當前變更單表格一致，正文較早的 tenant 複合鍵文字已由後續修訂取代。
- 併發與交易：既有 History 以原生 RowVersion 搭配 `IfRowVersionMatches` 更新；首次 History Create 或 CAS Update 與原事件 Receipt Create 同置一個 `ExecuteTransactionRequest`。未知結果只依原 OperationId 讀回並驗證 tenant、Contact、Channel 與終態，不換鍵、不重送原交易；查明無收據後最多三次重規劃。OperationId 由固定組織、原已驗 Channel、Webhook EventId 及固定用途版本衍生，不受現行教會或 Contact 綁定影響。
- 關聯閘門：四條 Account／Contact 關聯均要求 `Delete=Restrict` 與 `Merge=Cascade`。Merge 值依線 C 2026-12-09 20:01【暫定】決定，線 B 已以 strict gate 及逐關聯 NoCascade 負向案例覆蓋。這是離線 gate 核對，不是 D365 實際關聯讀回。
- 保存與清理：90 的 GS-D15「資料保留表」仍為待決定，01B G2-1 沒有 Webhook 原事件 Receipt 的權威保存期間或來源重送上限。不能從最近十節歷史上限、Audit log 保存期或其他資料的期限推定 Receipt TTL。故無法提供權威保留期或清理時點，Receipt cleanup 必須維持停用，不排程、不刪除。

線 B 最近可對應現行 CR-B-011 程式候選的定向 Release 合成測試為 46／46，零失敗、零略過，TRX SHA-256 `E62455268357A9B3E346370BD73AFFCD243614D3F91B816FCC00D508070713BB`；測試回執對應 `dbb6a31b6`。本輪未重跑測試。沒有新鮮 goodshepherd20 已發布 metadata，未核准 schema、正式 DI、LiveGS2、schema plan 或 apply；未連線或寫入 D365。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 03:55 Asia/Taipei (UTC+08:00) 合併前全方案守門

本輪先前一次全方案 Release 回合有 60 項失敗，均為 `EINVOICE_TEST_DB` 未設定造成的測試資料庫前置拒絕；沒有程式錯誤證據。補設核准測試資料庫 `EInvoice_Audit_Test` 後，發票兩個定向專案分別 118／118、99／99 通過。再以相同候選執行完整 Release 守門，32 份 TRX 合計 15,962 通過、0 失敗、42 項略過；42 項為核准 LiveGS2 分類，未計為通過。建置 0 警告／0 錯誤，文件說明檢查 3,249／0，變更編碼檢查 3 個檔案、0 問題，方案清單 65 個專案。完整證據在 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/crb011-report-425b4a04-20261210-0301/full-configured/`；`test.log` SHA-256 `8E9E0E48475C040A97C186674C0BACCDE724E9EDC908F4A3B6905337E619EE76`。

本段報告與任務紀錄更新只改 Markdown／JSON 文件。候選程式與 D365 結構未改；無新鮮 goodshepherd20 metadata，未連線或寫入 D365。Merge gate 尚待取得 `gs2-merge.lock` 後在整合工作樹重驗乾淨狀態並 fast-forward。外部雙模型審查因供應商額度不足未完成。
