# P1 結構部署與只讀metadata契約

## 適用範圍與命令

P1-11延伸既有Deployment工具，只有明確`--schema`或`export-metadata`進入新路由。
原P0 registration清單、Plugin DLL驗證與plan/apply/verify/export/rollback/smoke保持原樣，不能藉結構指令略過原62案。

```text
export-metadata --org goodshepherdback
plan --org goodshepherdback --schema d365/schema/speechmessagecore.schema.json
apply --org goodshepherdback --schema <repo內schema> --plan <該組織artifacts內plan>
verify --org goodshepherdback --schema <repo內schema>
```

新模式不需要Plugin DLL。共用單一User Secrets固定HTTPS connector，每命令一個獨占lease，
apply使用既有OrganizationWriteLock，先Dispose client再釋放寫鎖；不開另一個pool或讀環境變數憑證。

## 唯一定義與嚴格輸入

`d365/schema/speechmessagecore.schema.json` 的 activePhase 會隨核定階段前進。P8 將其設為 8，受管實體增至9、欄位增至41，包含兩個 phase 8 optional lookup；原有4個唯一鍵及 P1／P4／P5 欄位契約不變。
Account的五個語系欄之外，附錄A.1的LINE lookup屬P1；`new_sinopacprofile`保留phase4，不提前apply。
既有transactioncurrencyid/new_lineid/statecode沿用；其餘A.7舊業務表lookup等P8盤點，不猜表名。
P5-07精確納管既有 `new_stor_lessons` 表，只新增 `account.new_lessonprogressionprofile`（Optional string64）及 `new_stor_lessons.new_saved_flag`（Optional string2000）。P8僅額外允許既有 `new_fee.new_offeringcategoryid` 與 `new_dedication_booking.new_offeringcategoryid`，皆為指向 `new_offeringcategory` 的 optional lookup、phase 8。既有表擴充採實體＋欄位精確白名單，不重建既有表、不修改任何其他舊欄位或放寬未知表／欄。P1／P4／P5測試使用原phase投影，不能以正式schema成長放寬原本欄位斷言。

- schema最多1MiB、plan最多4MiB、JSON深度32；open後重驗大小，拒未知／重複屬性。
- 固定SpeechMessageCore、清單指定publisher、new前綴；表／欄／key邏輯身份唯一且有界。
- 新表主名稱必須在P1字串欄存在；key欄須存在且不重複；lookup僅指向已宣告表。
- 欄位支援string/memo/integer/choice/lookup/datetime；日期時間點UserLocal/DateAndTime存UTC，沒有資料轉換入口。
- 加密token/secret欄啟用IsSecured；本工具不建立角色、帳號或FieldSecurityProfile擴權。

SchemaFiles.Validate 必須在任何既有實體白名單 helper 讀取集合前驗證
`Fields`／`Keys` 非 null。Null 集合屬無效輸入，應以受控
`InvalidDataException` 拒絕，不可讓它變成 `NullReferenceException`。
- 新localizedtext/offeringcategory開entity及field audit；outbound必須具樂觀並行。
  SDK IsOptimisticConcurrencyEnabled是readonly，不能反射／直接設定；官方說明custom table預設true，建立後重讀核對，不符驗收失敗。

## 完整metadata與真實身份

`SchemaMetadata.Read`只取server組織ID/uniqueName/版本/基礎LCID、完整entity metadata及
solution/publisher/component/filter/step定義，不讀業務列、configuration本文、trace或credential。
基礎語言用server LCID建立label，不以本機文化或假設語系替代。

- entity最多4096、每表2048欄、總欄100000；正式metadata ID與同集合邏輯身份皆須唯一。
- D365多型lookup可指向數百表。2026-11-06只讀真組織566表/22678欄，最大379個目標；
  完整metadata目標預算為4096，保留全部不同目標，仍拒重複／非法／4097超量。P1正式單目標lookup仍exact比對。
- 內建publisher可沒有custom prefix，唯讀投影保留其正式身份與空值；空值不代表符合new。
- prefix不是publisher身份，多個舊publisher可合法共用new。沒有本solution時只用清單指定正式publisher名稱；
  該名稱不存在就規劃自己的publisher，不猜選其中一個舊產品publisher。既有solution仍核對其實際publisher與new前綴。
- metadata註冊集合可超5000列；只使用Core單頁驗證作十頁/50000列的專屬聚合，
  跨頁重複ID、空續頁、壞/重複cookie及超量整體拒絕。**Core業務查詢5000限制不變**。
- 投影只保存純值與不可變集合，全部完成才回snapshot；來源mutation不得改已回結果，沒有跨命令cache或背景Task。

## 完整計畫與只新增套用

plan含真orgID、publisherID、UTC時刻、schema hash、完整metadata fingerprint、有序操作、pending keys與plan hash。
hash是漂移／完整性檢查，不是授權或數位簽章。apply重新讀server並完整重算plan後才可寫。

1. 全部既有表/欄/key及solution政策衝突先拒絕：型別、長度、lookup目標、選項值、日期behavior/format、required、security、audit、owner、concurrency、managed與key欄位。
2. 建立順序publisher→solution→所有新表→一般欄→lookup→key→Include元件，不能依schema列順序碰巧滿足依賴。
3. 若涉及既有表，先比較published/unpublished的可投影功能約束；有差異停止，不順帶發布未審核結構。
4. `before-metadata.json`必須CreateNew、flush(true)、close成功，才發第一個SDK寫入；metadata snapshot不是資料庫備份。
5. 只Create及AddSolutionComponent；新ID必須由SDK回應，不能用臨時Guid／request token替代。
6. 只定向PublishXml受影響表，不PublishAll；再讀已發布metadata。仍有新增差異為失敗，pending key為未完成。
7. 失敗保留before與原Exception，不Delete舊元件、不改日期／權限、不自動rollback VM。
   重新讀取及審核plan後可接續剩餘新增；不得重放失效plan繞過hash。

JSON/Markdown輸出共用單一writer：操作專屬temp CreateNew→flush/close→禁止覆寫File.Move，UTF-8無BOM/CRLF，最多100MiB。
路徑必須限制repo schema／該組織artifacts，逐層拒link/junction，不只比較字串前綴。

## 好牧人變更單寫入窗口與環境鎖位置（2026-12-15）

好牧人 change-order-add-only 與 change-order-batch 共用機器協作鎖目錄
`%ProgramData%/SpeechMessage/lanes/gs2`，固定檔名 `test-env-d365.lock`。
單張變更單鎖須逐項驗證線別、schema 工作包、臺北時間、固定用途及有效期限；
合批另驗 scope。兩者都保留獨立的組織寫鎖與單一 SDK lease，不能把通知窗口當成
schema 白名單、Published 重驗或組織互斥鎖的替代品。通知窗口只負責讓 A/B 知道
寫入期間應暫停同組織 writer。

## 結果與例外矩陣

| 條件 | 結果 |
| --- | --- |
| 白名單／選項／路徑拒絕 | 2，Connect前停止 |
| metadata有差異 | verify=1，不自動修改 |
| key Pending/InProgress | 3，不能當Active或重建 |
| key Failed或既有功能約束衝突 | 失敗，須審核修復，不Delete/Update掩蓋 |
| 完整一致且全部key Active | 0 |
| 明確caller token取消 | 130，不告警；已入場同步SDK仍drain |
| 內部timeout／SDK故障 | 原Exception交Program共用ExceptionDiagnostics，安全摘要不印本文 |
| 通知器本身故障 | 固定stderr，不覆蓋原故障、不遞迴 |
| 同組織兩apply用同plan | 第一個新增，第二個取得寫鎖後重新驗plan並拒絕漂移，無重複元件 |

## 必要驗證與證據限制

`SchemaDefinitionTests`獨立核對附錄A、strict JSON與schema hash；`SchemaMetadataTests`驗完整頁／scope／
實測多型lookup、publisher空prefix、不同server ID千次並行、來源mutation與百快照弱參照全死亡。
`SchemaPlannerTests`逐條故障約束與漂移；`SchemaEngineTests`真SDK訊息→合成metadata DB→重新plan，
驗before先落檔、四日期/四key/兩安全欄與第二次零寫入；`SchemaCliTests`真路由與真共用日誌、取消／路徑／寫鎖。

新部署摘要只經正式Localization resx，生成檔由I18nCheck產生，原英文六命令與未發布政策不變。
SystemTextCatalogTests獨立列完整24鍵，不能以固定原12鍵阻擋合法資源，也不能以被測Count反推oracle。
Deployment與Localization各目標獨立coverage≥80%、strict、完整方案、00§8及打包／套件／duplicates／編碼守門都須通過。

P1-11的離線套用與真正只讀export/plan不等於P1-12。VM用途、隔離、適當備份與可驗證復原未取得前，
不apply、不建測試業務列、不還原checkpoint。P1-12另須真apply、verify=0、後台元件、Active索引拒第二筆與自身測試資料清理證據。

## 已發布驗收補證（2026-11-06）
verify必須經SchemaDeploymentEngine.Verify以RetrieveAsIfPublished=false讀取已發布結構，plan仍讀完整未發布候選供衝突盤點。不能共用plan入口而將尚未發布的P1欄位視為實機完成。SchemaCliTests獨立合成缺少已發布new_defaultlanguage，先assert來源確實有此欄，再斷言verify=1、零寫入及全部租約歸還；真紅Expected1/Actual0修後117案全綠。最初fixture誤用不存在的new_textculture造成修後仍紅，已保留該失敗，另以正確fixture在舊入口重現confirmed-red，沒有放寬斷言。

## 新建查閱稽核與實機欄位順序 2026-11-06

D3659.1.45.11實際忽略CreateOneToMany.Lookup.IsAuditEnabled；正式audit要求不放寬。新建查閱後僅用本次SDK回傳欄位ID送UpdateAttribute，payload只有MetadataId、LogicalName、IsAuditEnabled=true；不帶IsSecured／RequiredLevel／型別／日期。這是新建設定完成步驟，不是通用Update。部分完成必須持原plan/before完整hash與同serverID，欄位必須原先不存在且原plan明確CreateLookup，只允許新且需audit的表；將唯一audit差異修到候選後，完整planner仍須零其他操作，發布前比較受影響表的published/unpublished投影。先保存before-audit-completion與精確ID清單再寫，寫後已發布完整驗證。

複合alternate key是完整欄位集合，不是SDK回傳陣列順序。實機new_localizedtext回傳new_accountid/new_culture/new_key，與清單new_accountid/new_key/new_culture有相同唯一性。投影按Ordinal排序作canonical表示，planner排序後逐一精確比較數量／名稱；缺欄、重複欄、替換欄仍拒絕。真紅為1失敗/3通過，修後完整Deployment138案通過。

受限smoke --schema讀repo固定fixture，要求已發布結構及全部key Active；ownership先flush、候選ID先查不存在、Create確認正式ID；明確0x80060892，或9.1的0x80040237加完整差分實驗，才接受為預期重複鍵拒絕。finally精確ID加標記確認後，文字先教會後清理，不用caller已取消token跳過；真故障原例外保留，cleanup失敗聚合。原P0 smoke及普通plan/apply的既有metadata衝突拒絕不變。

## Solution根元件包含契約
solutioncomponent的rootcomponentbehavior官方值0為Include Subcomponents、1不含、2僅外殼；rootsolutioncomponentid為Uniqueidentifier，不是EntityReference。D365新表可只回根列而不逐筆列出全部欄/key。只有同solution中Type=1、ObjectId精確等於當前entity正式ID、RootId為null且RootBehavior=0，才承認該完整metadata表內既有欄/key已包含。欄/key不存在仍須新增，全部功能約束與Active檢查保持；未知/1/2/不同表/非根不推論包含。新增nullable投影為null時省略序列化，舊before/plan的fingerprint必須相容，不能重寫原證據。參考Microsoft官方solutioncomponent表格；紅綠及SDK往返保存在p1-12 root-membership。

## D3659.1通用唯一性故障的差分驗收
真實9.1.45.11的第二筆相同鍵回官方DuplicateRecord 0x80040237；SQL本文隱藏，不能解析或輸出，不能將任意SQL fault當通過。已唯讀核對實體索引ndx_for_entitykey_new_ak_localizedtext為啟用的唯一索引，三欄恰為account/culture/key。正式probe只在已發布完整verify及4key Active後執行：對0x80060892保留明確拒絕；對0x80040237另需精確查回本次account、第二ID不存在、原三欄tuple僅原第一ID，並實際建立/讀回同鍵不同culture=zh-TW控制列，重查原tuple仍唯一。控制故障、回應遺失、錯集合、第二筆已提交及caller取消皆拒絕並finally清理；原fault與控制故障聚合保真。第四候選ID也先寫ownership，倒序控制文字/第二/第一/教會清理，正常取消分類不變。結果記實際錯碼與LegacyIntegrityDifferentialPassed，不偽填0x80060892。5案真紅後綠，增加控制列取消實測，共157案通過。這是以更多服務端證據替代原先不適用的錯誤碼假設，不降低唯一性/清理驗收。

## P1-12接續與驗收的可執行補充

### 1 適用範圍
唯一測試組織的部分新增完成、SDK與9.1服務端語意不同時使用。隔離、備份與實際復原證據先於寫入；正式資料/帳號權限/日期轉換不在範圍。

### 2 命令與簽章
`complete-created-audit --org goodshepherdback --schema <repo schema> --plan <org artifacts plan> --before <原before>`；`smoke --org goodshepherdback --schema <repo schema>`。引擎內部`CompleteCreatedAudits(SchemaPlan,SchemaSnapshot,SchemaDefinition,CancellationToken)`與`SchemaAcceptanceProbe.Run(IOrganizationService,string,string,CancellationToken)`借用外層lease/寫鎖，不自建連線。

### 3 請求與輸出契約
稽核payload只含MetadataId/LogicalName/IsAuditEnabled=true，before與精確ID先flush；根資訊nullable且null省略。probe ownership包含本次account/first/duplicate/cultureControl正式候選ID，Create先查不存在；結果含真duplicateErrorCode、legacyIntegrityDifferentialPassed、testRowsRemaining=0。CLI只固定摘要，不輸出SQL本文或SDK detail。

### 4 驗證與錯誤矩陣
| 條件 | 結果 |
| --- | --- |
| before/hash/server不符、舊欄、額外metadata差異或未發布漂移 | 補正寫入前拒絕 |
| root未知/1/2/外殼/別表 | 不推論子元件，要求精確ID |
| key完整集合不符 | 失敗，不去重掩蓋 |
| probe第二筆60892 | 預期拒絕，仍查第一筆與清理 |
| probe第二筆40237 | 必須原tuple唯一、第二ID無列、文化控制可持久化、原tuple重驗；任一失敗聚合原fault |
| 其他fault、控制故障、清理失敗 | 失敗，保留原Exception及ownership |
| caller取消 | 清理/同步drain後130；內部timeout仍失敗 |

### 5 正常與錯誤案例
正常：同表根0雖無顯式欄/key列仍可通過，但metadata全約束與Active要成立。基本：根1的account只承認本次明列欄位。錯誤：只有40237就接受、按顯示名刪資料、用Mock冒充D365或把未發布當完成。

### 6 必要測試
Root6政策/舊hash、Metadata5型別邊界、Engine真SDK替身二次零寫入、Probe legacy5故障與控制取消；精確斷言原fault、無假result、所有Rows清零。真機另外執行verify/zero-plan/zero-apply/smoke/官方solution匯出/獨立SQL索引/全部候選ID清理重查，兩類證據不可互換。

### 7 錯誤與正確作法
錯誤：`catch(FaultException){ success=true; }`，或為了通過把audit刪掉。正確：只在第三筆固定資料識別已驗證的拒絕，40237增加完整差分控制，finally精確ID/marker清理；audit只完成本次新建設定並保留原規格。

## P7 AddOptionValue（2026-11-17，C-a離線）

### 1. 適用範圍
既有choice缺核定值時只補值；多餘選項不刪、已有標籤不讀入改寫。其他型別／安全／稽核約束不變。

### 2. 簽章
SchemaOperation.Kind="AddOptionValue"；Entity/Name/Id為既有正式欄位，OptionValue/OptionLabel為schema核定的新值。
nullable新增欄省略JSON，舊操作hash保持相容。SchemaFieldState.ChoiceIsGlobal由metadata投影，未知保持null。

### 3. 契約
只有ChoiceIsGlobal=false才可補局部選項；global或未知缺值先於plan發布拒絕。
InsertOptionValueRequest帶EntityLogicalName/AttributeLogicalName/Value/Label(server LCID)/SolutionUniqueName，
確認NewOptionValue等於核定值。after必讀已發布metadata，定向PublishXml必含補值涉及表；不PublishAll。

### 4. 驗證與錯誤矩陣
缺值→AddOptionValue；多餘值→保留、無Delete；global/unknown缺值→拒絕；未發布差異→寫前拒絕；
回應值不同→失敗；apply先重算整份plan／fingerprint、flush before，再寫入。原失敗保留證據、不盲目重放。

### 5. 案例
正常補100000003 MemberNotifyRelay、第二次零寫入；基本完整快照零操作；錯誤不得改server-owned-label或刪額外100000099。

### 6. 必要測試
Schema_MissingOptionValue_PlansAddOptionValue、Schema_AddOptionValue_TwiceIdempotent、Schema_ExtraOptionOnServer_NotRemoved；
另驗global/unknown拒絕。引擎替身核對真SDK請求與server LCID，9.1實際發布／solution行為仍待C-b。

### 7. 錯誤與正確
錯誤：選項完全相等才接受，或重建欄位改既有label。正確：保留server集合，逐個缺值產受審操作，安全約束與已發布驗收維持。

## P7-01a catalog傳遞
上述固定測試指令保留。正式白名單以--org <name> --production操作，寫入先精確stdin名稱確認；catalog/target從共同入口顯式傳到SchemaDeploymentEngine/Metadata/Planner，不使用ambient static。
Metadata核server uniqueName等於指定target，planner再查白名單；apply沿完整原hash重算，OrganizationId漂移仍拒絕。路徑為artifacts/d365/<canonical-name>與d365/snapshots/<canonical-name>。
smoke仍由共同關卡禁止production，原probe test身分不擴張。舊方法簽章委派repo唯一test描述，不能把任意server名稱當授權。全程SDK借用至同步I/O排空，由命令lease釋放。

## FS 原始表單 XML 與查詢轉換（2026-11-28）

D365 9.1 一般 published／unpublished 的 formxml 可能依語系投影不同。正式 UI 兩來源只從相同 FetchXML alias 取得原始 XML，保留所有 label 原文逐字比較；不得以忽略翻譯或正規化來放寬 pending 檢查。QueryExpression 的 EntityName 條件先由目前同組織的 QueryExpressionToFetchXml 官方唯讀訊息轉成數字 ObjectTypeCode，不硬編代碼、不共用跨組織字典。轉換 XML ≤64KiB、禁止 DTD／外部解析；只允許固定 systemform 欄位、單一 objecttypecode IN 範圍及 formid ASC，分頁／cookie 保真。AliasedValue 的來源實體與屬性必須精確匹配，缺 alias／普通 formxml 混入／無效UTF-8／身份、scope 或預算故障皆拒絕整頁，不 fallback。UiFormXmlReaderTests 另保護真 label 變更仍被拒絕、候選不修改 SDK 原快照、轉換／讀取取消及容量上限；實機診斷與正式 FS 驗收必須分開記錄。

## FS savedquery 執行期版面契約（2026-11-28）

D365 9.1 的 solution 匯出 XSD 不等於 savedquery Create 的執行期 XSD。D365APP01已安裝 LayoutXmlValidator 的內嵌契約要求 grid name／object／select／preview／icon／jump 齊全；缺少屬性時callback拋CrmException(string)，該版本預設錯碼為0x80040216。ViewDefinitions固定產生icon=1及jump=第一個已核准顯示欄位，不新增Fetch欄、不猜主鍵或ObjectTypeCode。UiRuntimeLayoutContractTests以獨立合成子集先重現同型SDK fault再驗正常產物；不能把離線通過或ValidateSavedQueryRequest的Fetch驗證當成Create／發布成功。

測試專用UiSavedQueryValidationProbe只允許固定new_linechannel／new_name與同表主鍵對照，官方Validate訊息不持久化；layout比較只有固定管理列、最多16列、128 XML節點／64KiB字元。末頁MoreRecords=false仍可帶cookie，cookie先限字元再限UTF-8至16KiB後捨棄，不重播、不輸出。MoreRecords=true、超限、重複正式ID、錯scope／投影／型別皆拒絕，不以顯示名稱去重。Live owner先ProductionGuard與真身分、單一租約，退出SDK／組態／CTS後排空ExceptionDiagnostics，不保存跨案例資料。

## FS 新建lookup固定補值與完整基準（2026-11-28 22:05決策）

正式分層清單對account/contact為主實體lookup明列`cascadeMerge: Cascade`，SchemaField nullable欄省略null保留歷史canonical hash；嚴格parser拒絕錯型別／錯目標政策。三個本計畫組織的plan/apply在SDK寫入前另拒絕缺明列值；歷史清單僅純解析／hash可保留舊null供唯讀事件診斷，不能經本計畫寫入入口部署。

`CapturePlannedLookup`只對本輪CreateLookup寫前無ID的候選啟用固定補值，正式回應ID綁定後仍要求baseline不存在同一原子樹。舊CaptureLookup仍精確；新關聯只明列AssociatedMenuConfiguration固定空Label／10000順序／空ViewId、IsCustomizable固定managed property、RollupView及其餘實機fixture核實的固定值。navigation名稱只從寫前schema／欄位推導；不複製寫後值、不依prefix忽略未知子樹、不改舊label／cascade。Merge必須寫前正確，不把錯NoCascade吸收成可接受。完整字典比較仍拒絕新未知節點／錯預設／任何舊節點漂移。

Schema Apply在第一個SDK寫入前，將完整發布範圍既有表的wire純值排序保存為`before-ui-metadata-baseline.json`，綁正式OrganizationId、plan SHA及schema hash；兩來源已完整相等才形成基準。先從寫前UTF8／CRLF本文計算SHA，CreateNew→Flush(true)→關閉→禁止覆寫發布，再串流開檔讀回SHA比對，成功才保存`.sha256.json`憑據並繼續。寫入／讀回／容量／取消／SHA不符全部拒絕首寫，100MiB上限，handle在返回前關閉。沒有既有端點則明確保存空值，不假稱新表原已存在；它是metadata證據，不是組織資料庫備份。

真node-differences fixture四次觀察110節點、完整wire正向及未授權／錯預設／未知節點／舊label負向，另以真引擎證明完整檔衝突零寫入、首寫故障前已保存完整節點與SHA、竄改拒絕。goodshepherd20歷史原完整基準缺口仍為false；核定只以三表當前published=unpublished及兩新關聯限定差異作替代，不能由新baseline宣稱原件復原。

## FS construction新增元件預期補值（2026-11-29）

適用於02A§12.3委派下對2026-11-28 18:55／22:05既有決策的專案Claude解釋；不增加重試額度。每個原子樹仍須是當次plan的CreateAttribute/CreateLookup/CreateKey、baseline不存在並由正式SDK回應綁定ID。只列account.new_istenant/new_tenantcode/new_istesttenant/new_timezone/new_logourl/new_themecolor/new_channelslot、contact.new_lineid與account.new_ak_tenant；其他新增仍精確原候選比較。

固定補值只由寫前候選及具體型別規則推導：managed property完整四節點、空Description、LCID／原Label副本、EntityLogicalName、字串儲存長度、選項已核定值／Label及固定版本。不採任意actual屬性；非null候選功能值不覆蓋，未知節點仍由完整Equal拒絕。Label／OptionSet的GUID與ColumnNumber／CreatedOn／ModifiedOn是服務端配置的技術收據，固定成員、CLR型別及範圍逐項驗；正式metadata GUID非空、UserLocalizedLabel必與同LCID原文及正式Label ID相同、日期有效且修改不早於建立且最多晚一分鐘、欄序號≥10000。同時存在兩來源的每個非集合節點必須相等，只保留已核定的新key indexstatus0至2轉換。

Active新key的AsyncJob可以是固定asyncoperation空參照占位（Id=Guid.Empty、Name/RowVersion=null、KeyAttributes=0），此占位不代表另一筆job、也不是正式元件空ID豁免。Pending／InProgress／Failed不能以空job占位通過。未知job子節點、其他邏輯名及已存在key均拒絕。

衍生名稱欄只准account.new_istenantname／new_istesttenantname／new_channelslotname，AttributeOf必須精確指向本輪新父欄；原baseline不存在，正式ID與root相同且異於父ID。依固定Virtual或String型別產完整80／90節點，column=父column+1、建立在父建立後一分鐘內且修改等於建立；計數由原預期加一，不能抄actual。原樣合成SDK候選沒有伺服器EntityLogicalName時不要求衍生欄，完整Equal仍保留。已發布衍生root不得在未發布來源換成另一個ID。

真891差異fixture只含6個原baseline哨兵／計數，明標不含完整原baseline；來源SHA綁完整67291節點證據。RED必重現正式Equal的同InvalidDataException；未知屬性／元件、舊變更／遺失、錯Label／型別／選項／target、錯衍生父欄／名稱／計數／時間／ID、跨來源收據漂移、取消及來源mutation隔離必須通過。唯讀重播成功不等於原apply成功或外部寫入授權。
