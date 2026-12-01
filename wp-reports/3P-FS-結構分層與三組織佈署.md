# FS 結構分層與三組織佈署
更新：2026-11-29 17:39 Asia/Taipei (UTC+08:00)
本包原始起點：`601d5056825eec30299432c054e867deb1e6b790`；歷史同步基線：`2da59fac62aab177a05efcba07132b69616b4243`（2026-11-26）；2026-11-28 15:50修正起點：`36d4c49724fe90b522304048d3bec051ea710134`；本輪程式原提交 `2e6de8d0e14bc5a3d86423cc33104ef08db5519c`（重基線後 `c4cf53a63`）；當時整合基線 `e2eac3c38587469c9a250362493b2ba3908e102c`；重基線報告提交 `1bfe1a23e945118cd38dc578247a6f16ad087115`。原程式與先前修正提交：`64679a87f`、`9af227811`、`bd22905fc`。
狀態：自動測試通過（實機待補）。三組織結構唯讀 Live3P 3/3，結構專用新 plan 均零操作、零待索引、無 UI。好牧人匯出成功。好管家匯入修正後第 1 次於發布守門拒絕，待發布差異僅為既有檢視的 layoutxml。前後 verify 均為 0。結構專用 apply／verify 待完成，FS 尚未結案。
本輪新增元件修正起點：`5b939764d0e36b6d12a772d7013c6a9ee996bbb2`；下表為逐項驗收追溯，當前實機事實以本段及各日期的後補證據為準。

## 驗收狀態

| 01 FS 條件 | 目前結果與證據 |
|---|---|
| 組織分層、跨層 lookup、欄位歸屬與 ownership | 已補足公開分層讀取及平台三表／產品奉獻類別；construction／association 的離線合併不含四張教會專屬表。legacy 原始 bytes SHA-256 保持 `AE008B2B75F9AB35EAFC78A18197CC9300676AA5A53272D33AC0B05BE3185310`。三份完整 plan 修正後重試 1/2 均成功（詳末段）；新表 ownership、平台／產品範圍尚待合併審查，不直接套用 |
| goodshepherd20 既有 metadata 相容 | 570 表／22,837 欄；metadata SHA-256 `3F7236983F803C68C57C6411B800DBA8884A5A42085EC3DBC601E997E06709F7`。既有兩表的不可變 owner 只在精確組織／metadata ID 相符時沿用；contact.new_lineid 採既有長度500。其他 owner／audit／managed／security／長度漂移仍拒絕 |
| Plugin --org 與 server 身分 | 新三組織 plan／apply 核對精確名稱與非空 OrganizationId；ID 納 plan hash，apply 再讀。null 省略保留 legacy JSON bytes／hash。整合身分及組織回歸70/70，log SHA-256 `CFEE7FB7024E3DDA991FE43C3E2BCE038D10E57535DFB5FB797D60AC68C543F1` |
| 跨工作樹寫鎖與失敗清理 | 部分取得失敗由 finally 依共享→本地清理；真檔案系統 UnauthorizedAccessException 已離線重現後修復，既有互斥與生命週期9/9；最終同步後全方案閘門通過，見下方最終證據 |
| 公開 UI plan／apply／verify、指紋、定向發布 | 已接真正 SDK savedquery、平台 UI 方案、正式 ID／XML hash ledger；UI 精確組織配對30/30。已／未發布定義必須比較，不能將 RetrieveUnpublishedMultiple 的所有 ID 視為待發布。完整來源／續頁及 fixture 已納入最終 Deployment 1,855 項離線測試；實機待補 |
| UI ZIP 有界生命週期及 D26 | 匯入配置前16MiB、最多128成員、單成員8MiB、累計解壓及輸出含中央目錄16MiB；保留account／contact表單剝除。離線正反例及最終回歸已通過；真正匯出入實機待補 |
| quiesce Step 3b | 2026-11-28 08:47 Asia/Taipei (UTC+08:00)依02A §2.6各項一次讀回；待處理流程執行個體0、候選Workflow 0、未分類Plugin 0。H1依停用政策結案；211個信箱仍有個別未確認不投遞，依§2.6記錄且不阻擋FS。goodshepherdback基線一致SHA-256 `227FA949B78311F0A7A32019E65C5D36AED9C63A695A24F56C2513F074B7B91C`；讀回證據SHA-256 `9D23E42C1807EE2BD8124C9F2D6C073802E9CDA48BF5168A143090832AC9FFA0`；零D365寫入。|
| 三組織 plan→受審→apply→verify | 原結構作業已有證據。goodshepherd20 特別第 3 次 apply／verify 成功，construction 修正後第 1 次 apply／verify 成功，association 首次 apply 的索引稍後由唯讀 verify 確認全部 Active。依 02A §12 準備的三份新結構計畫皆零操作。專用 apply／verify 待完成。 |
| 真 Live3P FS、UI export／import | 原 WP=FS 未通過。WP=FSStructure 唯讀三組織 3/3。三組織 UI 外殼 apply／verify 成功，好牧人匯出成功，好管家匯入停在發布守門。 |

## 盤點失敗與未完成項目

完整 F0 inventory 的兩次原始失敗均保留：第一次混合大小寫欄名、第二次 aggregate count 回應形狀；兩份摘要 SHA-256 均為 `1C97615A4B561BC9A84C00A2132ED87F5225331A8B9BAFC48AF23726DD8C7680`。此前離線 107/107 只驗證相容案例，並非現場根因修復。依 02A §1，接續先做逐實體／欄位等唯讀診斷；只有重現同型失敗、修正後測試全綠、回復路徑備妥且持有 test-env.lock，才可修正後重試（每操作最多兩次）。上述為原始故障歷史；2026-11-28 已完成方案內診斷、相容修正及 F0 inventory 唯讀重試，完整 plan 修正後重試 1/2 亦已成功，詳末段。不以更名或拆小寫入繞過限制。

三個產品及T01／T02／LIFF交接狀態以共享交接檔為準。本包未呼叫任何Channel、正式組織或金流。複製帶來的舊Channel永不登錄、載入、解密或呼叫。

## 自動閘門與歷史更正

2026-11-26 07:27記錄的是先前helper測試；當時將FS寫為完成並不代表公開CLI或實機完成，已於10:14更正為進行中。當時的Release建置、Deployment1085項、文件1920/0與編碼22/0僅屬歷史基線，不能當作本次補正的最終閘門。

以下保留歷次守門與修正歷史；最終結論以本報告末段的同步後證據為準。依00 §5.10執行「單模型（使用者指定 ClaudeOnly）」；沒有執行雙模型審查，沒有把免雙模型解讀成免單模型。

### 2026-11-26 13:27 Asia/Taipei (UTC+08:00) 續跑證據

- Schema CLI漏接既有安全數字錯誤碼診斷，已先見2項RED再修復至30/30；保持原例外上報、先釋放lease、最多四碼，不讀錯誤本文。RED SHA-256 `6D1C40930BAED08613EE92EE94B4A8C786D113FBD445D797C6D25C75AAC5B78A`；GREEN `F2568030899B232EAAECD1469EC6852CB95F0919B220F348218591F335A3D17C`。
- UI讀兩來源重用查詢，第二次重複主鍵排序，已先見2項RED，再修復至相關89/89。RED SHA-256 `EE1ADF807AE2BD774DE313BEE2A2F33C9DD57A64DA7BA11627EC36767FAC53C7`；GREEN `F2A1E03278081744A98A8A2D3AFD6DA38E320C602D5187D8842AC0B7E430A5B3`。這只證明查詢組裝缺陷，不代表已證明實機FaultException的根因。
- 最新全方案Release建置exit0、65個既有warning、0error，log SHA-256 `C502EEF3CA75B64EE75BA1C54CEBD129C0564AE03F614C904043619155B3DB7B`；當時文件1959/0、Changed編碼51/excluded1/issues0、方案清單exit0、進度頁28/28。後續修改仍須對應重驗。
- 正式完整排除式一般測試尚未結束，Deployment已回報28失敗／1614通過。失敗集中於新UI metadata護欄對SDK非公開DataMember的拒絕，合法匯入控制亦失敗；正在根因修復，不能拿代理的先前定向結果替代正式守門。代理未完成正式交接與本包ClaudeOnly。
- 兩次獨立PowerShell取證失敗：首次程序基址不在repo，尚未Connect；第二次assembly resolver在無runspace的WCF背景執行緒遞迴失敗，未進UI查詢、程序已結束、自持鎖已清理。不做第三次該取證腳本，不將其結果視為實機驗收。

### 2026-11-26 13:46 Asia/Taipei (UTC+08:00) 安全審查與補正進度

- 上次全方案正式一般測試最終 exit1，Deployment 28失敗／1614通過、Hosting208/208；失敗不可當環境限制。SDK反射已確認 EnumAttributeMetadata.ParentEnumAttributeLogicalName 是非公開 DataMember。護欄沿繼承鏈收集正式契約，保留未知資料及容量拒絕；真wire回歸先2項RED、再UI相關92/92。RED SHA-256 `F2BCC3D41A4BFBBEF2A87A0A440994E9D296915A01E40C5A8BBD6DCA72802AF4`；GREEN `82E5D20101CBEBDF9D09670A1F8498552C06E21E7B469345E4DF4907B261BD07`。
- 上述修復後正式Deployment一般篩選1644/1644、exit0，log SHA-256 `5F536EB3DE4FD8B12C0573D93CA4F5B2D8756217F00873905607D4CB8C5E7B2E`。這不取代後續安全修復完成後的全方案最終閘門。
- 本包首輪單模型（使用者指定 ClaudeOnly）有可用輸出，無Critical、1 High：Schema Apply的UI-only路徑只比較規劃投影，仍可能一併發布未審label／cascade。現由線A補完整metadata前置檢查及發布前漂移驗證，尚未複審。輸出SHA-256 `C127464991E3EB9CD5CA60DA932F0E5600E9224715E5BB5D0A42DB39C7E268F2`；這不是三份真正plan摘要審查。
- quiesce政策另經靜態安全核對，有3 High：全部managed來源不足以證明可保留；ACT None官方參照值為2而非0，仍須目標9.1版本證據；信箱三欄原值及真正apply同一候選尚未先落檔flush。程式兩項正在TDD補正，政策行為分類仍未知，草案不apply、不放行其他FS寫入。審查SHA-256 `B930F777D73C2D452634A66719C7E2EA0A408F98CE11F3E47FFC728E0C5DFEF6`。
- 舊信箱136是delivery條件候選：135筆state/status=1/2、1筆0/1；原清冊未保留三欄原值，不能稱136個啟用投遞信箱。沒有新增任何實機寫入或第三次完整plan／inventory。

### 2026-11-26 14:03 Asia/Taipei (UTC+08:00) 整合與第二輪審查準備

- F1 LIFF精確分類已獨立完整守門7769/7769、ClaudeOnly無Critical／High，d82c7a72／474669dd合併推送且遠端SHA一致。FS原樹完整保留detached b6da17e2；50個一般檔逐位元組複製至目前cl/lane-a，3個共用紀錄保留雙方：決策全歷史、90只採F0／FS／F3來源列，線A資料保留F1並合併所有log。移轉manifest SHA-256 `7BC795E1F63E0C238CE56FABA1663F684A7A0C46BE7A4F627289211B6376A8FC`；沒有stash／reset或丟棄來源內容。
- Schema UI補正真17 RED→17 GREEN，相關定向101/101，log SHA-256 `6B7EED88A0A2725FDD2BAA9B42455E213970C023ACDEB17270C6AA4E019B3FA9`。既有需寫UI表先完整檢查；發布前基準比較精確涵蓋schema未改的UI-only表。新表不RetrieveEntity；同表合法schema新增只作初始完整檢查，後段沿原schema投影，沒有宣稱所有同表schema修改期間完整metadata漂移都受保護。此限制已明列第二輪審查，不能拿限制文字直接放行原High。
- 信箱ACT 0／1／2及incoming合法3的selector／寫入／回讀已一致；同一候選原像、nullable三欄與預期0／0／2先經主檔及SHA側檔flush／關閉才第一筆Update。缺owner、落檔故障、部分更新／回應遺失、取消、按保存ID對帳與來源可回收均有案例，相關189/189，log SHA-256 `266A9B85384B389D93130B8E4A7D5426200358E18C97DD73C4C8F055722DF3C4`。CapturedAtUtc另改既有ChurchClock，受影響1/1。沒有伺服器rowversion／整批交易／自動回復的宣稱，目標9.1選項仍未核。
- 最新完整Release建置exit0、65既有warning／0error；文件1961/0、Changed編碼74/0（以本包起點計入已合併F2／F1來源）、方案清單exit0、進度頁28/28。完整一般測試仍在跑，尚未取得最終exit；第二輪ClaudeOnly尚未通過，FS繼續進行中。

### 2026-11-26 14:20 Asia/Taipei (UTC+08:00) 正式守門失敗與續查

- 前輪正式一般全方案最終 exit1，24個目標回合、8134通過／1失敗；Deployment1687/1687、Hosting236/236均通過。唯一失敗是產品QR的 `Publication_CleanupFailure_DoesNotReplaceOriginalTimeout`，在原本注入交易逾時之前的 `Directory.Move` 先收到IOException。完整log SHA-256 `2525F972D3FBA048B948E74A4C0319DDF5654AD169E89D10E5E75161DED72AFF`。不能把它當環境限制或沿用先前綠燈。
- 未修改QR程式或原測試斷言，定向單案1/1與產品全137/137目前未重現；後者log SHA-256 `603B2DBFA6FBC64731D87E711FFF09ED3640A3C563A359AD45A64C8125CC50E6`。逐案GUID目錄彼此獨立，圖片FileStream於每次迴圈末端await Dispose，沒有查到本次FS變更觸及該路徑。實際失敗的handle／原因尚未確認，不能宣稱QR缺陷已修復；後續FS修改完成仍須正式完整閘門。
- 原生目錄鎖取證指令由自動核准檢查拒絕，只回覆 `blocked by policy`，沒有詳細原因；沒有執行成果，不以其他語法或工具繞過。這不是正式守門，也不更改任何驗收結果。
- 2026-11-26 14:30 Asia/Taipei (UTC+08:00) 更正：曾誤將Plan的未發布讀取需求套到Live Verify。新增合成測試的4 RED→10 GREEN只證明新假設，並非現有Live缺陷：真正Verify明確publishedOnly=true，不呼叫該未發布訊息。已精確撤回本輪新增能力、具體參數／可見性變更及新測試，Live原檔與原FS來源bytes SHA-256相同（`417E7462EC9D6F8B556822DBFFA9E419D683284D7E3D5D73A2DC1EE815D05820`）；未修改其他FS內容。上述RED/GREEN原始log留作調查歷史，不算本包修復或正式閘門。
- 線B的F6已合併推送fbd4fd77並開始F4；本線保留所有FS內容，完成離線補正後再依02整合，不能把尚未同步F6的守門當最終結果。
### 2026-11-26 14:41 Asia/Taipei (UTC+08:00) 同表新增期間的完整 metadata 護欄

- 已核對三檔差異與實際來源 SHA，原完整 baseline 只涵蓋 UI-only 表的缺口已擴至所有需寫 UI 的既有表；寫前 SDK 一般新欄候選先脫離純值，再綁本次正式回應 ID，發布前分別對兩來源核對完整原基準與精確新增。未重新信任寫後來源，也未略過舊或新子樹；新表仍不送完整 RetrieveEntity。
- 真 RED 為17通過／11失敗，log SHA-256 `0A025C0857DE2E02F13D2412925B2B55CA254444B98C160450079E6E7622BBDB`；最終離線定向286/286，log SHA-256 `AA817C4EE6FC2C878829E622B6925054981DC86C050953D976C72008FBD4E367`。涵蓋原欄及新欄 label、cascade、兩來源相同漂移、取消 token／原 Exception、before 關閉及合法一般新增控制。定向結果不取代同步 F6 後的正式完整閘門。
- 精確限制：CreateLookup／CreateKey／AddOptionValue 及伺服器額外預設尚無完整增量規則，仍會保守拒絕；不宣稱全部合法 schema 增量或目標9.1相容已驗收。Plan→Apply 沒有完整 metadata 版本契約，最後比對與 Publish 間仍須維護獨占；schema-only 表仍沿原邊界。這些範圍將明列第二輪 ClaudeOnly，不能只用限制文字結清 High。
- 已讀線 B 新增的 F4 架構協調事項；由線 A 在獨立乾淨工作樹只補精確 Scheduling 架構分類與正反測試，不替 B 實作排程。原 FS 與所有舊工作樹內容保留。來源綁定補正尚在完成回歸，FS 狀態維持進行中。

### 2026-11-26 14:49 Asia/Taipei (UTC+08:00) 來源綁定與本機檢查點

- quiesce policy 新增嚴格大寫64位 sourceFingerprint。公開 dry-run 可無政策產生版本化 canonical 管理來源指紋；apply 強制在同次完整候選重讀 step→handler→type→assembly 及 workflow→solution→publisher 管理純值，核對後才交 beforeWrite。缺／錯指紋、來源漂移、缺失及查詢失敗皆不發布 before 且零 Update。指紋只證明已投影來源穩定，不是 managed／Complete 可安全保留的證明，H1 現場分類仍未知、不 apply。
- 公開 CLI 與直接 Run 的原漏洞真 RED2/2：同 step ID 替換 handler 後，舊 CLI 仍 exit0並更新信箱。原始 log SHA-256 `C1AD92B5A5DC312AEBF874F74D0F4D45DB545986410D170C136FBDA490F353AF`。新增及既有相關定向245/245；該代理定向曾使用 TEMP restore config／NuGetAudit=false，只作定向調查歷史，不作02正式守門；repo套件設定未改。
- 主代理另以未加 restore／audit 調整的既定完整排除式，正式 Deployment 一般測試1750/1750、exit0，log SHA-256 `AC76813E094ECCB0537FE7FF2375A4D032407E0411442F85FCF476AD731C2F7D`；solution Release build exit0、0 warning／0 error（增量建置），log SHA-256 `D90801A8A36FD64392AC7CFB114453FB5D4203A6AB1B6AB514759B2ACDD9849C`。文件1962/0、Changed74/0；新增檔及最後文件在提交前再核對。這些不取代同步整合後的全方案一般測試與複審。
- 選擇將已可建置的 FS 草稿保存為本機檢查點，再正常 rebase 已合併 F6；只提交明列 FS 路徑，保存原始 bytes／manifest，避免在 dirty 樹 rebase、stash、reset 或反覆搬移。檢查點不代表 FS 完成，不合併、不推送，整包最終閘門與 ClaudeOnly 仍待完成。原 QR 失敗及所有實機限制保留。

### 2026-11-26 17:45 Asia/Taipei (UTC+08:00) 同步後完整離線守門與第二輪複審補正

- 依 02 §4 原命令完成本輪 Release 全方案建置：exit 0、0 warning／0 error；log SHA-256 `B57A98C73A5ADD63EF836C7FF4D9A879B14588941C1F3F105688339D9B047C29`。
- 指定排除式全方案一般測試完成 25 個測試回合、8,705/8,705 通過、0 失敗／0 略過（含 Deployment 1,847、Hosting 270）；log SHA-256 `7E0A878BB36D0D66B9D67A7A557DCA4F1804A6D34E944F061731617B0877A084`。測試排除 Live3P，結果全屬離線證據。
- 檔案說明 1,990/0（SHA-256 `69607C847A8DDC13A1705216E9F8ED5BEACE002AC0F0E9A3BAF8F7FFBA780B8E`）；Changed 編碼 101/0（SHA-256 `E0D3E80DA4365FE21DCBCFB21ACE79BA1167DFA5CE80D898DEF32E6A655EB212`）；方案清單通過（SHA-256 `845249C1806921C8C34F07D1E4683C4E7FE2CF91E80E4EA62A53F7EBA85A9E82`）；進度頁自動測試 28/28（SHA-256 `AD42168CECF67C5454F8D86BF5A48B5051BD12574F23824736E94CD6282DBA51`）。
- 第二輪單模型（使用者指定 ClaudeOnly）無 Critical、提出 1 High：schema-only 的既有表雖會納入定向 PublishXml，完整 metadata 檢查卻只涵蓋 UI 寫入表，因而可能連帶發布未審 label／cascade。後續候選修正將 full metadata baseline 擴至所有 schema／UI 發布範圍的既有表，並於 before 與首筆 SDK 寫入之前檢查；發布前仍與初始純值基準比對，只允許以正式 SDK 回應身分表示的明確增量。無 views 時亦保護 systemform／savedquery 原始範圍。新增／補強 `Apply_SchemaOnlyPendingFullMetadata_RefusesBeforeEvidenceAndEveryWrite`、`Apply_SchemaOnlyApprovedAttribute_PublishesExactDelta`、`Apply_SchemaOnlyMetadataDrift_RefusesBeforePublish` 等真引擎合成回歸，涵蓋 schema-only、標籤／cascade pending、單／雙來源漂移與合法欄位增量。修正尚待第三輪 ClaudeOnly 獨立複審，不先宣稱外部 High 已結清。
- H1 行為分類仍未知；未執行 quiesce apply、schema apply、UI import／publish 或其他 D365 寫入。三組織完整 plan 與 inventory 已各兩次失敗，依 02 §10 不做第三次相同操作；三組織實機及 UI export／import、Live3P 仍待補。進度頁目視待補且不以自動測試替代。
## 手機待驗

FS無手機步驟；手機畫面集中M1。目前進度頁目視亦待補：先前電腦操作被使用者Escape停止，本輪不再呼叫，不宣稱頁首無警告。


### 2026-11-26 15:47 Asia/Taipei (UTC+08:00) 同步 F1 與 H1 證據追查

- F1 Scheduling及QR必要補正已合併推送`347fa2636174d2bdf079b212711fdc2736517d67`，遠端與整合HEAD相同。F1正式完整一般7943/7943、ClaudeOnly無Critical／High；其真鎖修復不是原FS現場owner辨識，原FS8134/1失敗證據保留。
- 乾淨FS檢查點正常rebase到此整合，三份共用文件逐欄保留：決策全部不同歷史、90只採F0／FS／F3來源列且保留F1與線B、線A資料合併全部log。其餘51檔對原CRLF備份逐位元組不變；manifest SHA-256 `76D60FCF47C12D084CDD60191672AD20B999275FB7983ABC808A486499AEDEE8`。目前程式HEAD `ecd83b94eb55266d2d243c896e9a3d7ddfb77b55`，分支恢復cl/lane-a；舊樹與所有備份保留，不stash/reset。
- 純唯讀H1追查報告SHA-256 `01AF62361FDF0080A215C57DC337F8AEE4B440F28244B74F19EA7905DBB1EE7A`。完整正式ID來源能證明身分，不能證明7280 Plugin及146流程均可keep；EmailPlugins五筆不同type均維持unknown。缺目標版本觸發／相依及可信行為／安全停用契約，未讀組件content、workflow本文或設定；不能由managed／簽署／名稱或sourceFingerprint冒充行為證據。H1尚未結清，舊policy不apply，其他FS寫入也不放行。
- sourceFingerprint補正已完成：嚴格大寫64位，apply同一次候選核來源後才beforeWrite／首Update。正式Deployment1750/1750是前輪證據，不是這次完整方案結果。目標9.1三欄投遞選項實值仍待補；不把離線0／0／2當實機核對。
- 同步後02原命令Release建置及完整一般測試執行中；第二輪ClaudeOnly將補齊原FS34檔基礎提交與此次全部最終來源，不漏舊檔，不把實機待補或H1未知寫成已完成。


### 2026-11-26 19:48 Asia/Taipei (UTC+08:00) UI ZIP RootComponent 邊界補正與離線驗證

- 沿 UiSolutionDeployment.Import 確認整份 ZIP 在發布範圍檢查後直接送入 ImportSolution；先前只收集表單／檢視 ID 並不能限制匯入 ZIP 的其他根元件。未允許的 RootComponent type="62" 負向案例與 type 61 正向控制已保留。
- Microsoft Learn RootComponentBehavior 定義 0=IncludeSubcomponents、1=DoNotIncludeSubcomponents、2=IncludeAsShellOnly。依本包 UI-only 信任邊界，初次解析只接受 Entity、Saved Query、System Form、Web Resource 四種根類型與穩定身分；D26 移除共用 account/contact 表單後，最終送 SDK 候選的 Entity 根必須精確為 behavior=2。完整子元件、僅根元件及缺少 shell 行為皆在 ImportSolution 前拒絕；只有已移除表單的 account/contact 根才由篩選器轉成 shell-only。
- UiImport_EntityRootIncludesSubcomponents_RefusedBeforeImport 的預期 RED 已重現（未拋 InvalidDataException）；shell-only 正向控制通過。最小修正後 UiSolutionArchiveTests 28/28，Deployment 專案正式排除式測試 1852/1852；兩者均為合成離線 SDK 證據，不代表實機 ZIP 匯入。檔案說明 1990/0、Changed 編碼 101/0、進度頁測試 28/28 亦通過；整方案 §4 閘門與第三輪 ClaudeOnly 仍待執行。
- docs/file-purpose-companions.json 已把 organizations.json 說明由單一組織修正為目前四個 test 組織。線 A 的進度資料 JS 與 90 的 F3 待辦文字均為「等 FS 完成後開始」，並保留 F2 已於 b6da17e2 合併的證據。
- 未連線任何 D365、LINE Channel 或金流，沒有執行 plan/apply/import/publish；H1 行為分類仍 unknown，三組織完整 plan 與 inventory 各兩次失敗後依 02 §10 不重試第三次。FS 狀態維持進行中，所有實機驗收仍如實待補。
### 2026-11-26 20:26 Asia/Taipei (UTC+08:00) 第三輪 ClaudeOnly 發現與 Plugin 註冊修正

- 專案 CCG 自我修復入口以 ClaudeOnly 成功完成第三輪 FS 審查。首份輸出雖寫「無 Critical／High」，同時承認未讀兩個新增測試及多數未覆蓋路徑，不能作完整放行結論；補充覆蓋讀取主要未審生產程式及部分測試後發現 1 項 High：DeploymentEngine.IsExplicitlyDisabled 只把明確 false 視為不註冊，旗標缺漏時仍對 goodshepherd20、construction、association 規劃 CreateStep。
- 已以 Registration_NewTestOrganization_UnlistedStep_IsNotPlanned 做 RED：三個新測試組織均失敗，實際計畫包含 CreateStep；證據為該定向測試之真實失敗輸出。最小修正改用 ShouldCreateStep：非 legacy 組織只接受明確 true；缺漏或 false 均不建立步驟／映像。goodshepherdback 的舊缺漏旗標「建立後停用」相容語意保持不變，明確 false 仍不新增。
- GREEN 驗證：Registration_NewTestOrganization_UnlistedStep_IsNotPlanned 三組織、Registration_OrgFlag_OnlyEnabledStepsRegistered 及既有 Apply_NewStep_DefaultDisabledUnlessManifestEnables 正反控制合計 6/6 通過；Release Deployment 測試專案定向執行成功。全方案完整自動閘門尚未在此修正後重跑。
- 修正後複審仍待執行；覆蓋補充輸出也列有尚未逐檔讀完的測試與設定，故目前不宣稱 ClaudeOnly 全範圍審查完成，會在放行前補齊覆蓋並明確保留所有未讀清單。
- 未連線任何 D365、正式組織、LINE Channel 或金流，未做任何實機寫入。H1 行為分類仍 unknown；quiesce policy 不 apply；完整 plan 與 inventory 各兩次失敗，依 02 §10 不做第三次。F3 註記維持「等 FS 完成後開始；F2 已於 b6da17e2 合併」，JS pending 維持「等 FS 完成後開始」。
### 2026-11-26 20:49 Asia/Taipei (UTC+08:00) 修正後完整離線閘門與 High 複審

- Plugin 缺旗標修正已獨立提交 `386f1d74e2f40e1072eb87563915c5c25c726347`；受影響 6/6、完整 Release 建置 exit0（0 warning／0 error），SHA-256 `68E0E654CFCE9B75A7BE4BC5D1B7C6F59F92EBB81F23A7A2A7BC67F5B2C8F0A8`。
- 02 §4 原排除式全方案一般測試完成 25 回合、8,713/8,713、0失敗／0略過、exit0；Deployment1855、Hosting270、LineWebhook143。log SHA-256 `DA54116EFC74704A92B0B4F52A39421A3B8803F080CB7DA66C0B02F578ED9086`；全部是離線結果。
- 文件說明1990/0（SHA-256 69607C847A8DDC13A1705216E9F8ED5BEACE002AC0F0E9A3BAF8F7FFBA780B8E）、Changed編碼101/0（E0D3E80DA4365FE21DCBCFB21ACE79BA1167DFA5CE80D898DEF32E6A655EB212）、方案清單exit0（845249C1806921C8C34F07D1E4683C4E7FE2CF91E80E4EA62A53F7EBA85A9E82）、進度頁28/28（5E799A59A3718C26CD9081C73FBFBFAD71A5217527A25578C5200B4E12168944）。報告曾有7個LF已只正規化CRLF，文字未更動。
- 單模型（使用者指定 ClaudeOnly）修正複審確認最新 High 已結清，已讀生產修改區段無Critical／High；輸出SHA-256 `877C93DF67B264E800DD1D4515718D010ED0FA3612548266CE3A79D5D939E4D4`。但約6000行新增測試仍只模式掃描，已拆為兩組同一Claude模型的限定唯讀補查，未呼叫Gemini，不把模式掃描冒充全文審查。
- 最新安全修正已存本機提交 `0d5515fcd076b4b78dcf3760c16c23b6479defbc`；來源及未提交文件備份manifest SHA-256 `FE047C90551CC8553B4CC53686B3C720FA7BC15FC0037CD900422775756B2ADD`。這不是FS完成或放行，尚未合併／推送。最新整合HEAD2da59fac含線B的F4／F6，正常同步並重驗後才能合併。H1 unknown、不apply、零D365寫入、實機待補及兩次失敗限制不變。

### 2026-11-26 21:10 Asia/Taipei (UTC+08:00) 最終同步後閘門與完整覆蓋結論

- 正常 rebase 至整合 `2da59fac`；58個差異檔僅90依線別合併，其餘57檔bytes不變；同步前完整備份 manifest SHA-256 `8D84CA882C51751678E95B2942437352BF66A70CD4EA3D077EA17D3CC4042F87`。沒有 stash、reset 或丟棄其他工作樹內容。原歷史SHA保留為歷史，不冒充rebase後提交。
- Release 全方案建置 exit0，65個既有 warning／0 error；SHA-256 `28DA2EE5F834D57AEFF738F0F07B3B9C5FBBDEC03400C4AB6291EFAC96DE1ECE`。02§4原排除式完整一般測試 exit0，26回合、8,819/8,819、0失敗／0略過；Deployment1,855、Hosting270、LineWebhook143、Scheduling37、2.0主機175。測試 log SHA-256 `235D5807475401204DD396751B2D795FDFCA614F95A947DD8A904CD9E6EAB163`；全部為離線證據。
- 文件檢查2,014/0，SHA-256 `9F5D26B9D6004E835672CBD135E08B69B7591AA32B8FB58E0F147B2637C57871`；Changed編碼132/0，SHA-256 `6F7511F71BAB2EBEB1ABE65011E3231CEE68B555A261C13F8726E071C907F734`；方案清單exit0，SHA-256 `D52E9542EC15FFB4495879503C5EC8CEA01265867D0349608EAE34C942B37E0C`；進度頁28/28，SHA-256 `235374A08F79CFD72F6E6C9E2C34D72BA55C2C1DACE2915E80B08AD7BD19C417`。報告及進度最後更新後，文件／編碼／頁面另作交付前重驗。
- 單模型（使用者指定 ClaudeOnly）修正複審確認 Plugin 缺旗標 High 結清、已讀生產修改無Critical／High；SHA-256 `877C93DF67B264E800DD1D4515718D010ED0FA3612548266CE3A79D5D939E4D4`。原未逐行的測試另分 quiesce 4檔、UI 9檔全文補查，兩份均無Critical／High且沒有未讀範圍；SHA-256分別 `21F6A141298C570D6D2DA3B0FCBDA15E663D0443512C7E0BB3F556D3DB03C8F6`、`F758DD15E17D9C8D5B8DDAD37F3181ABDF441FDCB837C3C695E6DDC7C125904B`。低於High觀察已寫入 `wp-reports/3P-之後再說-線A.md`，不新增完成定義。
- 01 FS Step1 的24個指定方法全部存在並納入上述 Deployment 一般測試：MultiTestOrganizationTests 的 Catalog三項、Registration_OrgFlag、WriteLock_TwoRepositoryRoots、Quiesce兩項；SchemaLayerTests 的legacy hash、兩產品無教會表、平台多檔延伸、重複entity／attribute及ownership兩項；ViewDefinitionTests 的白名單／未知欄／第二預設／特殊檢視四項；UiSolutionLayerTests 的白名單、D26、未計畫發布、定向PublishXml、漂移、部分失敗六項。原RED及後續公開CLI／故障增補結果保留在前述歷史，不以 helper 單獨通過宣稱實機成功。
- 實機待補：目標 9.1 信箱投遞欄位實值、goodshepherd20 quiesce apply／verify、三組織 plan 摘要審查→apply→verify、檢視表發布、UI export／import 與 Live3P FS。H1 依 02A §2 的核定停用政策處理，成功 apply／verify 後結案，不再要求逐項行為分類。F0 inventory 與 FS plan 的原兩次失敗仍保留；依 02A §1 先做唯讀根因診斷，只有同型 RED→GREEN、受影響測試全綠、回復路徑備妥且持有 test-env.lock 才可修正後重試，每個操作最多兩次。零 D365 寫入，本輪未連 Channel、正式組織或金流。進度頁目視待補，尊重先前使用者 Escape 取消，不自行重啟電腦操作。

### 2026-11-28 01:02 Asia/Taipei (UTC+08:00) quiesce 狀態轉換修正與離線閘門

- Workflow 與 Plugin step 的狀態轉換改用 SetStateRequest；asyncoperation 與 mailbox 欄位更新維持 Update。RED 以 FaultException<OrganizationServiceFault>／0x80045002 注入舊 Workflow Update 路徑，舊基線確實失敗；RED SHA-256 86A9F011E9E4DE00B6FDBFF348B5CB51FC4C430DDB760A45A9412A08602F240C。修正後 quiesce 定向測試 255/255 通過，GREEN SHA-256 F4DDFAAD82D3F8000954CC5DF31B7A15E9FA3565E0360DD61068C3B4E1ECDB58。這是離線合成證據，不是目標 9.1 實機結果。
- 02 §4 離線閘門：Release 全方案建置 0 警告／0 錯誤，SHA-256 408ECC574B85C531488F94C8082A34ECC2046217079742A79C5DF5EB7F0E9701；一般測試 9,472/9,472、0 失敗／0 略過，SHA-256 F062547B5A5A060ACEC7491C7DA9FE2CD7561254D8A47B954AB2E0717A725B24；文件檢查 2,086/0，SHA-256 11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5；Changed 編碼 5 檔檢查、1 排除、0 問題，SHA-256 443125B65701E4B1E17F6B770F71CE6FA1B8DFBF78622BA226D986C98F232F15；方案清單 exit 0，SHA-256 91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D。
- 本次閘門後仍會更新本報告、90 與進度資料，因此交付前須再跑適用的文件、編碼及進度頁檢查。ClaudeOnly 審查與重基線後的正式守門尚未完成，不能據此宣稱 FS 完成或可合併。
- 截至 2026-11-28 01:02，沒有執行 D365、Channel、金流或手機實機操作。當時 test-env.lock 由線 B 持有（P0-2④）；2026-11-28 01:18 唯讀複查時該鎖已不存在，線 A 本輪仍未操作測試環境。H1 的行為不再依賴逐項推測：依 02A §2 已核定停用政策，待 goodshepherd20 quiesce apply／verify 後結案。

### 單模型（使用者指定 ClaudeOnly）審查與覆蓋補查

- 2026-11-28 01:04 run `20261128-010429-3p-fs-lane-a-reviewer`：runner `ok=true`、`reviewMode=claude-only`；審查輸出 SHA-256 `49576E12C43566BCEBA3F7B9B62CFD2A1FB38A5C945FDA1D18E89FD640A9BFF2`。初輪明確只讀生產 diff，未讀測試與報告；因此另做範圍補查，不把初輪單獨視為全差異審查。
- 2026-11-28 01:05 run `20261128-010544-3p-fs-lane-a-coverage-reviewer`：逐檔閱讀兩個測試及兩份報告差異，並交叉核對生產 diff；runner `ok=true`、`reviewMode=claude-only`，輸出 SHA-256 `650733AAE74BC9763527C1FDCD36C869CFC89896D837D360FD26B274DC9CC5A5`。結論：無未修 Critical／High。非阻擋 Info 僅指出目標 9.1 的實際 Workflow 狀態轉換及取消個案要由後續 apply／verify 確認；此項仍明確列為實機待補。

### 2026-11-28 01:19 Asia/Taipei (UTC+08:00) 續跑與 02A 實機順序確認

- 已核對使用者指定的整合分支本機與 `git ls-remote` 均為 `e2eac3c38587469c9a250362493b2ba3908e102c`；F3 離線修正／報告提交 `5b8c74b03` 是整合 HEAD 的祖先，故 F3 離線閘門已合併，不重做已通過的守門。線 A 的 FS 狀態轉換修正提交為 `2e6de8d0e14bc5a3d86423cc33104ef08db5519c`，其重基線及基線後 02 §4 守門尚待完成。
- 兩輪單模型（使用者指定 ClaudeOnly）審查與覆蓋補查已完成，無未修 Critical／High；本輪尚未執行 D365、Channel、正式組織、金流或手機操作。2026-11-28 01:18 唯讀檢查時 test-env.lock、integration-merge.lock 與三個 D365 寫入鎖均不存在。
- F3 的依賴備註按 02A §5 保持「等 FS 完成後開始」；具體 F3 Step 6 實機仍須在 FS 三組織 plan／apply／verify、檢視表／UI 與 Live3P 通過後才開始。離線通過不等於實機完成。
### 2026-11-28 01:43 Asia/Taipei (UTC+08:00) 最新整合基線後離線閘門

- 為保留原工作樹未提交的其他任務 `.ccg/tasks/line-token-config-separation/.turns.json`，在獨立 detached 暫存工作樹重基線；原檔 SHA-256 前後均為 `84EFB7338518A651C18115AA89C2507C5FF7AFA41821FE8AA3B13D7573173A42`。由整合 `e2eac3c38587469c9a250362493b2ba3908e102c` 重放本包兩個提交，程式提交為 `c4cf53a63`、文件提交為 `1bfe1a23e`；未 stash、reset 或覆寫其他修改。原 `cl/lane-a` 分支指標尚未移動。
- 02 §4 同步後閘門全部 exit 0：Release 全方案建置 65 個既有警告／0 錯誤，log SHA-256 `C0FE0D3AAD51130FAD3F894936A0F548479398F939556533328213907E933757`；完整一般測試 28 回合、9,472/9,472、0 失敗／0 略過，SHA-256 `555EC51DCB8D4EB1C8B989F80ED8D5BB21E2FA228247C85EC3C87870BE442A96`；檔案說明 2,086/0，SHA-256 `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5`；Changed 編碼 12 檔、0 問題／0 排除，SHA-256 `33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1`；方案清單 54 個專案、exit 0，SHA-256 `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`。以上全為離線結果。
- 本輪沒有連線或寫入 D365、Channel、正式組織、正式金流，也沒有手機實機驗收。F3 的離線修正已在整合歷史，不重跑已通過閘門；目前仍自動測試通過（實機待補）。
- 2026-11-28 01:55 Asia/Taipei (UTC+08:00) 進度頁離線檢查（最終重驗時間 2026-11-28 02:02 Asia/Taipei (UTC+08:00)；通用 log SHA-256 BAE864611016ABC3005A901BE2B45AA09BFC8387F998ED6AE1161E9079D1DE17；現行 1.3 log SHA-256 3C11FA9BFC7238BECA28CC9AE566CB641D7E9C3D6CAB612751BCF2BA65403C81）：AGENTS 指定的 node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs 是 28/28 歷史 3.5 資料契約檢查；現行 1.3 專用 Test-ThreeProductsProgress.cjs 4/4，含真實兩線快照無警告。依先前使用者 Escape 取消，本輪未重新開啟瀏覽器，故只報 renderer 結果、不宣稱頁面目視通過。
### 2026-11-28 02:04 Asia/Taipei (UTC+08:00) 最終文件與進度 renderer 複核

- 依 AGENTS 指定入口 `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28/28，log SHA-256 `BAE864611016ABC3005A901BE2B45AA09BFC8387F998ED6AE1161E9079D1DE17`；現行 1.3 `node --test tools/RepoQuality/Tests/Test-ThreeProductsProgress.cjs` 通過 4/4、真實兩線快照無資料警告，log SHA-256 `3C11FA9BFC7238BECA28CC9AE566CB641D7E9C3D6CAB612751BCF2BA65403C81`。這些是離線 renderer 測試，不代表瀏覽器目視或實機驗收。
- 最終文件說明檢查 2,086/0，log SHA-256 `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5`；Changed UTF-8／換行檢查 12 檔、0 問題／0 排除，log SHA-256 `33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1`；`git diff --check` exit 0。四個變更檔逐位元組確認 UTF-8 無 BOM、CRLF、末尾 CRLF。既有 Release 建置與 9,472/9,472 一般測試證據適用於相同程式 HEAD `c4cf53a63`；本次只改報告、90、線 A 進度與決策文件，故不重跑未受影響的程式閘門。
- 現行測試環境鎖由線 B 的 `P0-2-4` 唯讀診斷持有；線 A 沒有接觸或移除該鎖，待鎖釋放後再依 02A §5.1 取得自己的鎖。未進行瀏覽器目視、D365、Channel、正式環境、金流或手機操作。

### 2026-11-28 02:26 Asia/Taipei (UTC+08:00) 02A policyVersion 文件一致性修正與完整離線重驗

- 語意複核發現 `ClonedOrganizationQuiesce.cs` 檔首仍寫「policyVersion=1／缺版」，與核定 02A v2 及 `CurrentPolicyVersion=2`／apply guard 相矛盾。只把該檔首說明改為「policyVersion=2／缺版及舊版於 SDK 前拒絕」；canonical source fingerprint 的獨立內容版本仍為 1，未改任何可執行 token 或停用政策。
- 修正後 02 §4 五道離線閘門全通過：Release 全方案建置 exit 0、65 warnings／0 errors（SHA-256 `CD09758FCFBB463DE3EA9EDE237EB4C19CDC2A23D09D2E449FCBE9F2C4E9B3DB`）；一般測試 28 回合、9,472/9,472、0 fail／0 skip（SHA-256 `001AFA21FCD6C161824C817AF63054E472B5AF89D0C808E3026F7B0912DA198F`）；文件檢查 2,086/0（`11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5`）；Changed 編碼 12 檔、0 問題／0 排除（`33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1`）；方案清單 54 個專案（`91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`）。離線結果不代表 Live3P。
- 此次只修正過時檔案說明，未連線或寫入 D365、Channel、正式環境、金流或手機；線 B 仍持有 `test-env.lock`。瀏覽器目視仍待補，不以 renderer 代替目視。

### 2026-11-28 03:12 Asia/Taipei (UTC+08:00) 最終進度 renderer 與實機鎖狀態核對

- `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28/28、0 失敗／略過，log SHA-256 `D2225C67CDB91E0EB49AB71AFD3636BAC2FF60D2E729E83D8C6ADF71CD80A8F8`；`node --test tools/RepoQuality/Tests/Test-ThreeProductsProgress.cjs` 通過 4/4、真實兩線快照無資料警告，log SHA-256 `630F048E6F498300032179BDCA9AC1765B5C89AC5EC52E722E63A51426CFE590`。均為離線 renderer 測試，不是瀏覽器目視或Live3P。
- test-env.lock於更新時不存在；線A尚未取鎖（唯讀確認時間 2026-11-28 03:12 Asia/Taipei）；本輪沒有取得鎖，尚未連線或寫入 D365／Channel／金流。依 02A §5，待本包文件合併後才取鎖開始 quiesce。

### 2026-11-28 03:26 Asia/Taipei (UTC+08:00) 最終 02 §4 離線閘門重驗

- 更新進度／報告後再次依 02 §4 執行五道離線閘門：Release 建置 exit 0、65 warnings／0 errors，SHA-256 `16BC627ADF6D9F831E934BA870A8CAB9DB7C4EA51323D180CB4EEA94B64F896F`；一般測試 28 回合、9,472/9,472、0 失敗／略過，SHA-256 `9B7066377DC78B82846AC19CB197FE90F1A3445AE96609C34C147729A60A1841`。
- 文件說明 2,086/0，SHA-256 `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5`；Changed 編碼 12 檔、0 問題／0 排除，SHA-256 `33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1`；方案清單 54 個專案、每個路徑恰列一次，SHA-256 `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`。所有結果均為離線證據，不代表 Live3P。
- test-env.lock於此時間不存在；線A尚未取鎖（唯讀核對時間 2026-11-28 03:26 Asia/Taipei）；本輪尚未執行 quiesce 或任何 D365／Channel／金流操作。待FS文件提交並合併後才取得test-env.lock，按02A §5開始goodshepherd20 quiesce。

- 2026-11-28 03:35 Asia/Taipei (UTC+08:00) 最終報告／進度更新後文件說明檢查 2,086/0、Changed 編碼 12 檔／0 問題、git diff --check exit 0；四個變更檔逐位元組驗證 UTF-8 無 BOM、全 CRLF、末尾 CRLF。最終檢查 log SHA-256：文件 11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5、編碼 33E0E0BF65DE3B613072AB91633448C9358DFB60940D35DD33B255803BE132E1。

### 2026-11-28 08:47 Asia/Taipei (UTC+08:00) goodshepherd20 quiesce 讀回（02A §2.6）

- 依新版政策完成本步各項一次讀回；本次僅唯讀，沒有執行 D365 寫入。待處理流程執行個體 0、需停用 Workflow 候選 0、未分類 Plugin 0。7145 個啟用 Plugin step 中，7106 個屬 `Microsoft.*`，另 39 個符合 ActivityFeeds 保留條件；依 §2 保留規則無須停用，沒有把未知項目當成通過。
- 郵件設定仍有 211 個信箱未確認符合「不投遞」，狀態計數為 `0/0/0:75`、`1/1/0:135`、`2/2/0:1`。既存錯誤資料不足以逐信箱判定原因；依 §2.6 如實記錄個別未完成，不盲目重試，亦不阻擋 FS plan/apply。**不宣稱信箱已全部停用。**
- `goodshepherdback` 基線與本次讀回的候選狀態簽章及檔案 SHA 相同，SHA-256 `227FA949B78311F0A7A32019E65C5D36AED9C63A695A24F56C2513F074B7B91C`。
- 唯讀證據檔 `C:\ProgramData\SpeechMessage\evidence\lane-a-fs-quiesce-readback-20261128-0847.log`，SHA-256 `9D23E42C1807EE2BD8124C9F2D6C073802E9CDA48BF5168A143090832AC9FFA0`。依 §2.6，H1 以停用政策結案；未連正式組織、正式 Channel 或金流，未呼叫複製帶來的舊 Channel。
- 本次程式內容未變；按 02A §10.3 執行文件／進度層檢查：檔案說明 2,086/0（SHA-256 `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5`）、Changed 編碼 3 檔／0 問題（SHA-256 `43BE4F22D091EEFE443BFFCDAFF1D78AE23507A6FAEA572582FAECF81376AD14`）、進度頁測試 32/32（SHA-256 `612C8074AA2BE5FA8711FC8BE59282FD93BFA8B8320F3D258849CFA4BE8C1515`）、`git diff --check` exit 0（空輸出 SHA-256 `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855`）。首次 Changed 編碼檢查指出本報告缺末尾 CRLF，已修正並以後續通過結果為準；失敗證據 SHA-256 `8A5006570BB111F101BC431ADDC1B03B7CE7F18640F976B6C22EBC01F0965198`。
- 沿用最近一次全方案 Release 建置及一般測試基線（2026-11-28 03:26 Asia/Taipei：建置 0 error，SHA-256 `16BC627ADF6D9F831E934BA870A8CAB9DB7C4EA51323D180CB4EEA94B64F896F`；一般測試 9,472/9,472，SHA-256 `9B7066377DC78B82846AC19CB197FE90F1A3445AE96609C34C147729A60A1841`）。本輪無程式變更，未重跑建置與一般測試；合併前依 §10.3 核對程式內容是否需要重跑。

### 2026-11-28 09:49–10:15 Asia/Taipei (UTC+08:00) F0 inventory 與 FS plan 唯讀診斷

- F0 inventory 修正後重試 exit 0，13個aggregate逐表讀回；離線定向測試109/109通過。log及產物SHA-256見`3P-F0-基線矩陣.md`，沒有D365寫入。
- 正式分段診斷（只連三個測試組織）：goodshepherd20 identity／views讀回通過、`SchemaMetadata.Read` 570 entities、`SchemaPlanner.Create` 164 operations、`UiViewDeployment.Plan` 3 changes；log SHA-256 `86D63EE54AC0CD91E04B09F311F1F2566F992C6EB8C0E10EFC9E9DBBC65109FD`。construction及association各為identity／views通過、550 entities、216 operations、3 changes；log SHA-256 `44BB63482755039AC7CB794D4F55F70D7FE607360D5FA6163482687EC73BEFF0`。
- 另一次臨時隔離腳本以production未使用的逐實體`RetrieveEntityRequest`遇16個`FaultException`，並因反射引數錯誤令4個`ReadRows`呼叫出現`TargetParameterCountException`；此腳本未重現正式`SchemaMetadata.Read`路徑，不視為產品根因。正式實作使用`RetrieveAllEntitiesRequest`與已通過的讀取階段。
- 原始完整plan報告只保留例外類型與摘要hash，未找到呼叫位置／stack。依02A §1，不以同型名稱相同但操作不同的診斷代替根因；不重跑完整plan、不執行apply／verify／UI匯入發布。
### 2026-11-28 11:09 Asia/Taipei (UTC+08:00) 進度狀態白名單檢查

- 進度資料首次採用非白名單狀態時 renderer 按契約顯示警告；改為允許的`進行中`並保留pending細節後，進度頁測試32/32通過，未放寬任何檢查。失敗log SHA-256 `4261B9D6DE2A2F960BB6DF5C727292965D270E61506510CD0455530CE097BFAC`；通過log SHA-256 `2BD15F379FF5B5FD6D65A62176CCFB7163A485EA6BF6C66EC4B2771D78833D8B`。


### 2026-11-28 11:50 Asia/Taipei (UTC+08:00) F0修正守門與完整plan歷史追查

- inventory相容修正的完整離線守門通過：Release 65警告／0錯誤（SHA-256 `ABC063097C6CE81E2C7E3FA6203A98244122DF250C482E17134B15CBAEA24AB7`）；一般9,474/9,474、0失敗／略過（`88398C82F794642BCD601609EE5E136655A1C4E9F4139BB40589404E67E9662A`）。其後文件更動沿用2026-11-28 11:31–11:44同程式內容結果；文件／編碼／進度另驗，不放寬篩選。
- 離線合成 `Run_SchemaLifecycle_IsIndependentFromPluginAndReturnsEveryLease` 1/1，SHA-256 `5229D9598A05AE9130CA4780D4EF80D9319FB67544433132D995B95E20A25FA6`；它僅證明CLI生命週期，不是實機plan或歷史錯誤重現。
- 在舊public-contract執行目錄找到兩份真正CLI診斷：Release log SHA-256 `F93F4D91DA8D206196C4E8D9E5F66BB2967FED3BFCB753F89E64D91B4BD8D018`含2026-11-26 12:25–12:27三筆InvalidCastException，安全stack為SDK GetAttributeValue／nullable unbox；FsMetadataLive log SHA-256 `5967946A7A40ADE1F7FA2D13D8A242F33A31FA2012032B8570FEDB00C6A70758`含12:57–12:59三筆FaultException，但安全stack只到ServiceChannel，未保存Dataverse error code／訊息。前文「未找到stack」更正為「找到有界stack，但仍無法定位第二次根因」。第一型歷史對話指向systemform.formactivationstate的Picklist誤讀int?，現已使用OptionSetValue；第二型仍不得由重複排序假設直接判為已修。
- 已讀整合064122f56的00／02A全文及§10.4：後續實機診斷僅用方案內已測試命令／唯讀Live3P，不再用PowerShell臨時載SDK。未重試完整plan、未apply；D365鎖已釋放。

### 2026-11-28 12:18 Asia/Taipei (UTC+08:00) 方案內唯讀對照與第一次修正後完整plan重試前置

- 新增測試專屬最小Probe與`Category=Live3P, WP=FSQueryDiagnostics`；不走完整plan、不寫D365。離線輸出／型別／取消／ID／回應上限10案先紅後綠（RED SHA-256 `33CF56F7BB26EE60464582189D80601F48C02493B847F695CEF845BB75F3459E`，GREEN `4F1571292104802C602FFB1A990533F9F0B6049A5CE4844E174E866E2B5A6D8B`）。
- 首次診斷3案失敗，原因為Probe誤以為systemform只回一欄；真正SDK自動帶objecttypecode／type。失敗SHA-256 `0784406821F87691E80080281F99661B089C3B6976FB3D0133CC1A7E8C43295D`，最小形狀證據 `D43AB7D8F682956D5E79F997C71B89A57534E4BA4D666778B7A9150D7029CCFA`。先以同形狀離線案例重現1 fail／16 pass（`848E2D07225C23062C7FC825AD3CCCB821381E56C80EC096667EC1C5E1384D40`），再只接受三欄成對且精確account與OptionSetValue，正式ID仍必須一致；受影響89/89通過（`692EC473967B2D2B1C1DB5C5F4D0792C1C2AC8445514409B44CD59AAB21876C6`）。不是環境限制，未放寬正式reader或測試守門。
- 修正後三個測試組織對照3/3：兩種UI表的單排序全部成功，雙排序均FaultException，碼鏈80044150→80044150→80040216；SHA-256 `E592FAAAC3111C5A98541F109744E1C17E857F4F0C4970A5444CC12F6CDFEDC7`。只查account範圍UI主鍵一列；無XML／業務值／Channel讀取，D365鎖已立即釋放。
- 舊FsMetadataLive DLL的ReadRows確實無條件追加同一主鍵排序；離線合成SDK對同形狀拋FaultException，正式`ReadPublicationScope`單排序通過。現行排序／Picklist修正均已在`64679a87f`。這證明可重現的相容性缺陷，**不宣稱已還原缺少SDK碼的舊完整plan fault detail**。
- 依02A §1規劃第一次「修正後完整plan重試」：①同型FaultException已離線重現，且三組織小查詢差分一致；②既有修正下受影響89/89已綠；③完整plan只寫本機唯一artifact，D365零寫入，失敗保留證據、不清理舊檔，任何後續apply須另備before及審查；④執行前取得test-env-d365.lock。本次只plan，未授權直接apply；每個組織記為修正後重試1/2，不混入舊原樣兩次。

### 2026-11-28 12:42 Asia/Taipei (UTC+08:00) 完整 plan 修正後重試 1/2 結果

- 依 02A §1 四項前置、使用既有修正 `64679a87f`，三組織依序完整 plan 全部 exit 0。持鎖只執行 plan，沒有 D365 寫入；最後已由 owner finally 釋放 `test-env-d365.lock`。以下為真正 CLI 結果，不是分段診斷。

| 測試組織 | schema operations／UI changes | 完整 plan log SHA-256 | schema-plan.json bytes SHA-256 |
|---|---:|---|---|
| goodshepherd20 | 164／3 | `8AEAADEA88B7555912A4F4B8858312C62967FED61A09F7FDC66630DA215C55E5` | `A805365AC62E7D744AA1F5D9EB8EE5B32F9B655756B1B6EA0F651043A20D851B` |
| construction | 216／3 | `57856D117B69B0A4879E07A13E744FE958BE9E00EDD667ED58AD03C0954743A3` | `1EFDF4AF24B4BE82364710A4B9B464A3126DAE356607011E465A8034057B738C` |
| association | 216／3 | `57856D117B69B0A4879E07A13E744FE958BE9E00EDD667ED58AD03C0954743A3` | `4D170BF3262B47DACC25A31BBC71CD799B2FC31B333DBB5E99F5750902F586AE` |

- 產物均在本輪工作樹 `artifacts/d365/<org>/<唯一operation>/`，保留原始檔；兩份空白組織的固定輸出 log bytes 相同而 plan 組織身分／hash 不同，未共用計畫。
- 每組織尚有第二次「修正後重試」額度，但本次已成功，不能為了重跑而浪費；後續 apply 是另一個操作，須三份 plan 合併審查、回復證據及新取得 D365 資源鎖。
- 先匯出三組織 metadata 作附加 before 證據；metadata 不是資料庫備份，不宣稱可單憑它還原資料庫。正式 apply 引擎仍須核對計畫指紋、未發布變更、完整 publication scope，並在首寫前 flush 自己的 before-metadata／before-ui-plan；不跳過或放寬任何守門。

### 2026-11-28 12:55 Asia/Taipei (UTC+08:00) 本輪合併前完整守門與三份 plan 合併審查

- Release exit 0：65 個既有 warning／0 error，log SHA-256 `E7A68E0E891A05B8378015785D773D1BE43F4909779055A59875E74C2AE40BB6`；完整一般測試 **9,491/9,491、0 失敗／略過**，log SHA-256 `7D776DA2A5D718FA052EF8308380967E136E4E3E724886109E02DA89AFF82D48`，包含 Deployment 2,009 項。篩選依 02 §4 原文；Live3P 未混入一般測試。
- 文件 2,089／0，SHA-256 `7265A5B8C026710F67ED3FA3219C33848772EBAE387AA2C4C13B4BB1D6A432B6`；Changed 編碼 20 檔／0 問題（另 1 既有排除），SHA-256 `57457CE2AF2C7A50F8848B66F0733FDB8998A8E43D5326C773DB6976AA8A947B`；54 個方案專案且恰好各一次，清單 SHA-256 `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`；進度 32/32，SHA-256 `193D6D7690A4FECF95FD020CDBA968769DFEC40AF1EF2B1ECC8BA52CA79A9DD6`。三個新增 C# 檔另逐位元組驗 UTF-8 無 BOM、純 CRLF、末尾 CRLF；diff check 通過。
- **單模型（使用者指定 ClaudeOnly）**：新診斷及三份完整 plan 一起審查，無 Critical／High；產出 SHA-256 `B1028DA9F8CA39B644FAFA4AC7A2776D2CCABD98372EC8861474F53E56A9A6E1`，summary SHA-256 `E6712773A96628AA821B74B54AFF2ACAAF1E8792D7E80AF915885521F2548199`；reviewMode=claude-only、dualModelComplete=false、degradedFallback=false，不冒稱雙模型。
- 審查確認三份計畫各自組織身分／hash、不含 Delete／Update、UI 僅平台公用檢視；construction／association 無四張教會表。goodshepherd20 兩個 retained owner 僅在精確組織 ID 及正式 metadata ID 白名單沿用，其他新租戶表仍 UserOwned。此審查未宣稱已做 apply／發布；apply 路徑仍使用既有已測試的完整 guard，不放寬來源／指紋／未知變更拒絕。
- 同步前發現整合新增純規則 `01ea6a69f`（02A §11 事先核准保全自己的未提交檔），已讀增量。以本輪提交為檢查點後乾淨 rebase；因僅文件差異，依 02A §10.3 沿用本次相同程式內容的完整建置／一般測試，不重跑。
- 回復準備：以既有部署 User Secrets 的授權身分透過 WinRM 先確認 D365APP01 及三個精確測試資料庫，唯讀確認成功；本機未提高權限／未更改SQL權限。準備獨立 COPY_ONLY／CHECKSUM 備份與 VERIFYONLY；尚未完成前不宣稱已有資料庫回復證據。無正式組織／Channel／金流連線。

### 2026-11-28 13:16 Asia/Taipei (UTC+08:00) 三個測試資料庫 before 備份與 apply 前回復路徑

- 已用既有部署授權身分透過 WinRM 核對主機 D365APP01，並逐個以正式 OrganizationId 比對精確測試 DB 的 OrganizationBase，全部一致後才備份。只對三個指定測試 DB 執行 **COPY_ONLY／CHECKSUM 全備份及 RESTORE VERIFYONLY WITH CHECKSUM**，各 exit 0；未變更 SQL 執行個體設定、權限或服務，未執行 RESTORE DATABASE。D365 鎖已在 finally 放開；SQL／其他資料庫與正式組織未操作。備份日誌 SHA-256 `F7A7B9B6D0E1504CBE40CC4865E67A7EC221C843477445E2C78B93FA471255C0`。

| 測試組織 | D365APP01 上的完整備份路徑 | bytes | SHA-256 |
|---|---|---:|---|
| goodshepherd20 | `D:\SQLDir\Backups\3P-FS-goodshepherd20-20261128-125953.bak` | 4451401728 | `0216633009F4330261ECA18A9BDBCF71A47B83CAD1DCAAF9C167D0318AA67372` |
| construction | `D:\SQLDir\Backups\3P-FS-construction-20261128-125953.bak` | 2399318016 | `23BCD8728306C0029205BD541C0E5D2E704288D169E96D2F9BE99119DA7586F3` |
| association | `D:\SQLDir\Backups\3P-FS-association-20261128-125953.bak` | 2397220864 | `F1F039EF189DC8563760ADEDB16E1B8D233E4875C21CDC699CF9F62858EC9CB4` |

- `VERIFYONLY` 證明備份組可讀且 checksum 通過，**不是實際還原演練或資料／應用完整性驗收**。若後續故障：先停止該組織本次部署，不再原樣重試；保留原 plan、首寫前 before-metadata／before-ui-plan、目前差異及備份。新增結構不擅自刪除、既有資料不覆蓋。必要還原僅在同一個明確測試 DB 的停用維護範圍，以對應原備份還原後再經 D365 核身及 verify；不得把整台 VM 或別的 DB 回復到舊狀態，也不得自動發送 Channel／金流。
- 三組織另有唯讀完整 metadata 匯出：goodshepherd20 SHA-256 `4140427C63C805831967491962C427FE75123F5936EB771DC8A8E1C2F557F913`、construction `C9E8A7E3518B5780921934DD20F98FF5A9B2C49003819CC2BC12DE9438F13817`、association `11FF6135A124374C7E12F1269ABE163890CFB365E9B7E50992C10D1DB8B05A37`；只作結構證據，不當資料庫備份。
- goodshepherdback 真正唯讀 `plan --org goodshepherdback --schema speechmessagecore.schema.json` exit 0、operations=0、pendingKeys=0；log SHA-256 `4C3F299F9B7BD5872FA447AB9616D42EDE2453F5820D5201AB01C6ADD979C8D7`，plan bytes SHA-256 `99A85FD729294417747C8D9E3C7BB94DF4DC2DD31AD58B617D19D3BE354B52FB`。沒有寫入該組織。
- 本輪診斷及三份 plan 審查已快轉合併推送 `d8fc8c22ea6fb8cc23ee4f190e101fd446677608`，遠端 SHA 等於整合 HEAD；保留整合樹他人的 `.ccg` 修改。重基線只有規則文件變更，文件 2089/0、編碼 23/0、進度 32/32 重驗通過，沿用同程式內容的 9491/9491 建置／一般測試結果。
- 以上前置齊全；接著重新取得 `test-env-d365.lock`，按已審查檔案 SHA 精確綁定三份 plan，依序各 apply→verify。任何失敗立即停止本步並保留證據，不把 guard 失敗當作環境限制。

### 2026-11-28 13:26 Asia/Taipei (UTC+08:00) 首次 schema apply 由計畫外未發布 UI 守門拒絕

- goodshepherd20 第一次 apply exit 1：`InvalidDataException`；log SHA-256 `A06278CCCFAF9E5590D126EF6A3D9B6B0DEADE5D8AF34D221E48E14F1C25AC4E`，共用安全 Exception.log SHA-256 `B0CA12945C26952C84C8AC2F9CA3A388E879289F9FC1E3A361002D57B0AA7B7F`。stack 明確為 `UiPublishScope.Check:51 → UiViewDeployment.Validate:109 → SchemaDeploymentEngine.Apply:149`。
- 停止於首寫前計畫外 UI 差異檢查；本次唯一 operation 無 before-metadata／before-ui-plan／after 產物，而正式 before 寫入及首個 Create 在此檢查之後。因此本次沒有 schema/UI 寫入、沒有 Publish。construction／association apply 未開始；owner finally 已釋放 D365 鎖。這是 guard 真的拒絕，**不是環境限制，不放寬檢查，也不原樣重試**。
- 計畫指紋重算已過而 pending 未過，接著用方案內新 `WP=FSPendingDiagnostics` 唯讀測試觀察同一 schema 範圍的已／未發布正式元件。投影只輸出正式管理 ID、白名單型別／實體及固定差異欄位名稱，不貼名稱、XML 或業務值；結果非零仍只表示診斷成功，不是 FS 驗收。
- 診斷投影離線先 RED 6/6（SHA-256 `9DD4112970A4BE9B9ECD8E4BE5F7625B9A70A48CDAAAE4866D483D57857DCB70`）再 GREEN；受影響診斷／pending 回歸 55/55，SHA-256 `ABEDA3507F7F582BF9B39FC2953DDECC73EE5341C21F5631C085D1EF9F0952B4`。此新測試程式尚待下一次合併前全方案守門，不能沿用舊 9491/9491 冒充新程式已完整驗證。

## 下一步

先完成新發現的連線池追蹤守門修復、完整測試與補審，再整合推送。之後重新產生三份完整 plan、一起受審，持 D365 鎖進行修正後 apply；三組織 verify、平台已發布 SDK 讀回、UI export/import 與正式 FS Live3P 依序補齊，F3 等 FS 完成。

### 2026-11-28 14:17 Asia/Taipei (UTC+08:00) 原始表單來源修正（尚未重試 apply）

- 正式 formid `6ddf2ea1-0406-46ec-9030-ffff6cfbc3ab` 的唯讀 SQL 只見 ComponentState=0 一筆，沒有 unpublished row；一般兩來源卻因語系投影出現 52／56 節點差異。SQL 診斷 SHA-256 `5C922CDA89A6128AE1E0A08A4F37846496CD55FF0F4E2A2F58BF925A0BE27054`。
- 兩來源同一 FetchXML alias 的 XML 原文完全相同，UTF-16LE 3,710 bytes、SHA-256 `EC754FF58508C2997701773B2B6CD068E19B06922DA893EF3C6C30E6F515C660`，精確等於 SQL 原始欄。alias 證據 log SHA-256 `5FB2144DB2150669A23038773D1BC34E2ECA7B34314A8052A338F55D2C9D7995`。未忽略 label、未正規化 XML、未擴大核准元件清單。
- 先以兩個真 reader 重現 InvalidDataException，再改委派共用 UiFormXmlReader。初始 RED 10 fail／1 pass，SHA-256 `15DA0BE9150BF52EAD4BE8A19E573ACFEE3B8747C7FAC35E75425B33AD26E2D0`；第一輪 GREEN 11/11，SHA-256 `B3BA84C591A32DFB30ED9FB3CE7F230654AABA4726EB6EFEA550B191EFF65FB5`。
- 實機發現 QueryExpression 的 EntityName 字串不能直接當 FetchXML 的整數 objecttypecode：fault `0x80040203`，固定分類為 Int32／format／convert／type。失敗 log SHA-256 `32639257561ABEBD758778D87513D4F910B9FA5124FD599C18594A82A7896C9B`。改由同組織官方 QueryExpressionToFetchXml 唯讀轉換，已實機證實 numericScope=True（SHA-256 `C88DF3341B31889E1EB70C58840C3E36BE7A1E809BE81AEBCA0E88603743770E`）；沒有猜 ObjectTypeCode 或跨組織快取。
- 數字範圍 RED 2/2，SHA-256 `C8258CA5A100FE78A99C50A663AA9B75BBC58B1E8F945270C40D9C183B3DF170`；修正後 reader／安全診斷 44/44，SHA-256 `060FF6CD15AB01AE29E726E07ED0AC688B22A7C091CD681169488CB5E31382FD`。之後新增轉換故障與取消保護，最終閘門另列，不沿用這個中途數字冒稱最終通過。
- 正式 reader 的單表唯讀實機診斷：三個表單原文一致，pending=0，SHA-256 `ECA4A76C4ABE96795C304C3000BBE04E266CDDB67FA85DE8B1CE089016835652`。這是 WP=FSPendingDiagnostics，不是 WP=FS 驗收，也沒有 schema/UI 寫入或 Publish。
- 固定欄位、scope、唯一排序與 cookie 保真；每頁轉換 XML ≤64KiB、頁面≤256列、≤16頁、cookie≤16KiB、表單單欄≤1MiB／頁面≤16MiB，原跨頁／兩來源完整預算仍照舊。錯 alias／身份／編碼／缺欄一律拒絕整頁；選項與字典為本次候選獨立複本。SDK 及其釋放仍由外層 lease owner 負責。
- 三份 DB 備份與 VERIFYONLY 證據仍保留；未執行資料庫還原演練。合併新 reader 後須重新產生三份完整 plan、合併受審，取得 D365 鎖及最新整合基線後才進行 apply 的修正後重試；本輪尚未使用該重試額度。

### 2026-11-28 14:55 Asia/Taipei (UTC+08:00) 原始 reader 完整覆蓋與合併前新守門失敗

- 同步 `72b401258` 的程式版本 `60c6f5f96`：Release 建置 65 個既有警告／0 錯誤；一般測試 9,565/9,565、28 組件、0 失敗／0 略過。建置 log SHA-256 `EAB5F69615E4FBAC6998EACACFA0BA8F4DEB4E611FE281D18894C4B3077D72C5`；測試 log SHA-256 `3DB67AA02CE8E7D117BCDC44F4621B9ADF015B2049BDF45D16C24058AE4F7FF9`。
- 三個測試組織完整 schema 範圍，以正式原始 reader 做唯讀診斷，pending 均為 0、3/3 通過，log SHA-256 `8168F25B2A063DB87D51C462B51C62812AE56E6FA169150625607761592F9DAB`。這是 `WP=FSPendingDiagnostics`，不是正式 `WP=FS` 驗收。未重新 plan、未使用修正後 apply 重試額度、未做 schema/UI 寫入或 Publish。
- 單模型（使用者指定 ClaudeOnly）：第一輪完整 helper、兩個正式呼叫端、adapter 與 schema 契約無 Critical／High；審查輸出 SHA-256 `238F845CB9C5624E3D23A26BFDCA3B5356B9F242C569D0C0D79291963D3474FF`。第一輪明列未涵蓋部分，再送補充審查，剩餘 16 檔完整差異全部覆蓋，無 Critical／High；輸出 SHA-256 `8A6A4A6F9A0604F94663A520709871F9282D335A63A80228BC1974555CFC0ED5`。合計 21 檔已覆蓋，沒有將抽樣稱全包完成。
- 取得本線合併鎖並同步整合 `d4f576d10df81dc55d38589942246c83205051b0` 後，HEAD `431ca2e147ef555ec683159bdcc66d099d1513fc`；原 21 檔 bytes 全部未變。因同步帶入線 B 新程式，依 02A §10.3 重跑完整守門：建置 65 警告／0 錯誤（SHA-256 `26081A4D66B9748E46D10FF6C13A6DD2CD5BD47AF9EDD9197EB0A91A38B1E2CC`）；一般 9,564 通過／1 失敗、0 略過、28 組件（SHA-256 `5D3D0B74E93399715645162E5D35F51CF5732E8AD94C542F370DE9FF94F6F6BC`）。Hosting 347/347 正常完成，未中斷或放寬。
- 唯一失敗為 `DataverseTraceTests.End_to_end_trace_proves_pool_lease_isolation_and_fault_eviction`。`BoundedClientPool.Return` 在 `pool.return` 事件前就將健康 client 放回 idle queue；仍有名額的並行借用者可先讀到 client，讓追蹤順序出現兩段租期重疊。這是必修守門，不能當環境限制或刪除斷言。線 A 正補正歸還與重新發布順序，尚未放行整合或實機寫入。

### 2026-11-28 15:11 Asia/Taipei (UTC+08:00) 連線池必要修復與受影響驗證

- `BoundedClientPool.Return` 先清理身分並提交 `pool.return`，再以既有子池短鎖重新發布健康 client；Trace 不在鎖內，shutdown 不再把 client 放回無主 queue，finally 保留發布／淘汰及 permit 清理責任。無新公共 API、跨租戶共享或全域鎖。
- 原端對端租期不重疊斷言完全保留，補每 lease 唯一配對、二十次借用／十九次健康歸還／一次 fault、零 dropped，以及所有 client／子池排空。三十二輪有界壓力回歸在修前真 RED（87/115 → 112/127），log SHA-256 `7C2C3EBE8D96F4BCED356BDB70F143A8ABEED0C9D197029D4818289D2E1DD431`；修後受影響專案 80/80，TRX SHA-256 `ACC3D2364BE0F0E2A616D43DF8B9CF9FB0DDC4CA4721FB00BD1CE24073CF6D78`。壓力測試不是決定性排程證明。
- 主線僅採核定 ClaudeOnly，補審待完整守門後執行。受派代理自行誤觸 CCG 雙模型入口，Gemini 回遠端 503；該次不是完整雙模型，也不作核定閘門依據，後續不重試 Gemini。此流程偏差不影響上述本機測試證據，亦不允許省掉主線單模型審查。
- 新修復程式已凍結 SHA-256：BoundedClientPool `11CDAB701FD7539C960EA0988BFD2C98611019ADC7FDD57EC55C2CEDEFEE322D`，DataverseTraceTests `8D5360BEA4C33EC7A023B7650DA52BFF07255DD21F3DFDB1D5980BA7751D162F`。完整方案守門執行中，尚不宣稱全部通過。

### 2026-11-28 15:21 Asia/Taipei (UTC+08:00) 修後完整守門與審查可用性

- 修後 Release 全方案增量建置 0 警告／0 錯誤，SHA-256 `F9B6634C360F35C1DEE3B7D9EB7EB9F2CBF76CFB5DEBC94A78C9062E6F309643`；完整一般 9,566/9,566、28 組件、0 失敗／0 略過，SHA-256 `70242CB6ECC55C2C1602F550B1B8B5549C08F1684FB3E35C825B70D64B0530AC`，Hosting 347/347。這次才是 pool 新修正的完整通過結果；原 9,564/1 保留為故障歷史。
- 文件 2,099/0（SHA-256 `6B34DD6366A6A818D765CBFC00B2E0C91214FEC60BB751DCAC5EC66D280841EB`）、Changed 編碼 53/0／排除1（`C977B2AB1D86BFEE8ED90146551A6C2DB60AB09EDF59AE7E1C1F93509E401EEF`）、進度32/32（`E70A634C556CDEEED2B12DB3083AB17E470B32EEBAB9A1C04DEA2A77CFAB1DB1`）、方案54項且未增減。此後只有文件變更，依02A §10.3沿用本次程式相同的建置及一般測試，不重跑。
- 主線單模型（使用者指定 ClaudeOnly）補審入口 exit3，`quotaBlocked=true`，內部兩次均回 weekly limit，沒有可用輸出，**本次未取得外部審查**。runner log SHA-256 `AB47F7617D28BC120A28A1FE2CF787BAF3D649A742AB0F9B37533AA0F3C2139F`；不第三次、不切 Gemini。依02 §4入口失敗規則做永久隔離／資源護欄自審，未發現未修Critical／High；本地完整清單 SHA-256 `B012C5E394D1D5B6E39608777EF499B2C5597D5955182CB3E12C6DBA91E52419`。02指定的同名跨使用者審查指南在本樹不存在，沒有假稱已讀，而以AGENTS永久規則及00 §2.4逐項核對。終點整體審查仍須涵蓋新pool修復與F0補充文件。

### 2026-11-28 15:34 Asia/Taipei (UTC+08:00) 三份新 plan 共同核對與 apply 修正後重試前置

- `goodshepherd20` 新plan `artifacts/d365/goodshepherd20/20261128-072632-5028737-fabc0357ba2f470ba5b69c533f28e2c8/schema-plan.json`：schema operations=164、UI changes=3，檔案SHA-256 `540DBA9875777D7BE17A2B5E3396377A1B5DA5D5A88B55F5074C87BA00E47646`。
- `construction` 新plan `artifacts/d365/construction/20261128-072756-1972210-576202e5b9ab4bf0b83ad747da646d21/schema-plan.json`：schema operations=216、UI changes=3，檔案SHA-256 `756A4AF6D2495B2247F4C5DD73AA7632384E3821B637CAE396A0C9A3A239A9EB`。
- `association` 新plan `artifacts/d365/association/20261128-072908-8947917-ba6e1f90f5124288b05939dc65350b7c/schema-plan.json`：schema operations=216、UI changes=3，檔案SHA-256 `9158D7298B84E2C418C8869100185FD43DF37D710BABB3AACE33E6549E8AD17D`。
- 三份與前次已受審plan逐值完整差分，僅 `createdUtc`、`sha256`、`ui.fingerprint` 變動；所有schema operations、organizationId、schemaHash、retainedOwnership及UI定義／正式ID／目標不變。先前舊指紋不再使用。摘要SHA-256 `E1DAFCA67D5E46B9D2D9229333E0C2CB7B1DB055C4D89858B77884004F967A2E`。本機交叉檢查首次因漏列允許的CreatePublisher/CreateSolution而拒絕，查明這兩類與舊plan完全相同、均純新增後修正本機摘要清單；未更動產品守門或plan。
- 三份一起送單模型（使用者指定ClaudeOnly）入口，內部兩次仍quota無輸出，**新plan未取得外部審查**，不第三試；runner SHA-256 `89AE5937F6EB310021AE544A2029F13A7E82CB2A9EEF7C41ADCA1BFCDBD8337E`。依02 §4入口失敗規則共同本地補審（含全部新entity ownership、精確保留ID、產品隔離及UI定向發布），無未修Critical／High，證據SHA-256 `3C7DE55BD5D239544684630C55C88EDC3F98CA8ECD49DFCA4FE0B5B1F0BBD0BC`，終點需涵蓋；不是把quota稱審查成功。
- 已驗真遠端主機D365APP01，再次讀回三個12:59 before DB備份SHA全相同；唯讀回核log SHA-256 `9B7E6B35CB8DA442536ADB3AC29CB05FDD43B76ADB4DCE2B76BD99DDA05B6A94`，PSSession finally清理。原COPY_ONLY/CHECKSUM及VERIFYONLY通過，沒有還原演練。本輪不重做備份、不改SQL服務或正式資料庫。
- 回復路徑：失敗先停、保留同operation的before/after與完整差分；若真的需要DB還原，只能另核對同一測試DB/backup及目前組織身份，同持D365→SQL鎖停止相依寫入後規劃該單DB RESTORE，不自動還原整台VM或其他組織。未確認部分套用時不原樣重試。接著將以這三份新plan做goodshepherd20修正後apply重試1/2，construction／association為首次apply；尚未執行。

### 2026-11-28 15:50 Asia/Taipei (UTC+08:00) 修正後 apply 1/2 失敗與部分套用唯讀確認

- goodshepherd20 operation `20261128-073637-2986119-a59114a6100c407182ebe7775585225a`，apply exit1、`FaultException`1`／0x80040216；log SHA-256 `CAE82FAA240235862CD9F12A79B8E37EA355C110D6BC05E5D5DA5C6E0A8706A5`。共用安全Exception.log記下同事件真實型別與stack，SHA-256 `3FD42EB1116DBAD0550FC0540E0A86994A133E1BA2B601B282D74BBA7F6971C5`。原始stack截於OnPremiseClient.Create，不能直接假稱全部寫入失敗。
- owner finally已釋放D365鎖，後兩組織apply未開始。這次已使用goodshepherd20修正後apply1/2；不原樣重試、不分拆寫入繞過、不先做F3。
- `before-metadata.json` SHA-256 `4140427C63C805831967491962C427FE75123F5936EB771DC8A8E1C2F557F913`（與原metadata一致）、`before-ui-plan.json` SHA-256 `2B50FDE82D005CD7EC735A8948564ADB64D8826C7FEB55D9EFCC744C067D4606`已持久保存，沒有after自動完成證據。
- 失敗後用方案既有唯讀export-metadata及plan（診斷不算重試）成功：新snapshot `20261128-074535-0813683-7b427a0e08c3458d80c5f6b70be893d0` SHA-256 `DD245E69D6977209EDD1F89588D203B26146373628DDB0BAE3FB400465718B64`；實體570→577、欄位22837→23133，新增七張new_auditentry／channelslot／role／roleassignment／rolepermission／slotallocationlock／slotrequest。**已部分schema寫入，不能繼續寫零寫入。**
- 新唯讀診斷plan `20261128-074646-9228054-d7af682e894642879c48e5f9eab1e2dd` SHA-256 `EBC92294A7B20FB08875AAAA26F54C4D5C52622C0C9B8F7887D6E83131E59ECD`，schema operations0、pendingKeys0、UI changes2；UI方案已有正式ID，目標view ID仍空、needsWrite=true。與程式Create階段對照，疑似savedquery Create故障，仍須唯讀診斷確認根因，不冒稱已定位。export及plan log SHA-256分別`1BAF9E8CD3E0C5F825E4C84CB4E51731C3D6A618130CE4A66655DF318452F85E`／`4C3F299F9B7BD5872FA447AB9616D42EDE2453F5820D5201AB01C6ADD979C8D7`。
- VM原生Application事件只投影型別／錯碼／固定關鍵字，無任意message：SHA-256 `903B77E099E6C70AAE73607A3210DA8F5CBC9FC4AD2FFB03F86FC61F52A03DC7`；目前只見既有監控SQL例外，沒有本次savedquery的可歸因根因，不把它當修復方向。接續增加方案內只讀ValidateSavedQuery診斷，先離線測試再連測試組織。

### 2026-11-28 16:16 Asia/Taipei (UTC+08:00) 執行期版面根因與已核定退路

- 以 WinRM 再驗 D365APP01，唯讀複製已安裝供應商二進位至 repo 外 evidence；沒有載入／執行供應商 DLL，沒有啟用全機 tracing，PSSession finally 清理。Microsoft.Crm.ObjectModel.dll SHA-256 `5D5A884CF8854FD11020870DA59E1FE30A0148C60ADFD57A050A22CA0FBA94C4`；Microsoft.Crm.Core.dll `821EA346569A4CDD7017607033E3A2CA8ED9AE63EC4EF26F74F1BFFA00128665`。
- 已安裝 ildasm 的靜態輸出證實 SavedQueryService.Create 先呼叫 ValidateSavedQuery，再呼叫 LayoutXmlValidator.ValidateLayoutXml；後者內嵌 runtime XSD 明列 grid icon／jump 必填，目前產生器正好缺這兩項。callback 拋 CrmException(string)，其已安裝實作固定錯碼 0x80040216，與實際 apply 相同；不是根據一般匯出 XSD 的 optional 猜測。抽出原始 runtime XSD SHA-256 `9481B46BC20C12693911FAB607257A035FBD3092CA6EBD8A51CE3A1018ECF15A`。
- 真正取得 Microsoft Learn 官方 Create 範例（含 jump／icon）與匯出 XSD 作交叉參考；HTML SHA-256 分別 `F9F6BFF15DBBD4085B03E1EE56E65ACBF7C0C28432A1135447892B9FCC03BE8B`／`8DB5699F4311B695FF85D6E70851664279E26DBD0F253781C9AA79FDAD7D5896`。web 工具回空不能算取到頁面，以上是實際 HTTPS 200 保存的官方內容；runtime 與匯出契約不可混用。
- 獨立合成 runtime 子集先在真產生器重現同型 FaultException<OrganizationServiceFault>：1失敗／6通過，RED log SHA-256 `A5933953672A0EB2722D76A2A6930998BBFCF0C42130272F98E2DFDD27FC8997`；僅新增 icon=1 與 jump=第一個已核准顯示欄位後，受影響生成器／公開CLI／診斷116/116，GREEN SHA-256 `41C124498C6865ACA48E484336D3A68F5DDF6AF7398AEE7E7B405595DA0A4AE1`。合成 fault不是新的實機 Create 證據；沒有改Fetch、scope、pending守門或寫入額度。
- 新方案內唯讀診斷已實機驗證正式與最小 Fetch 皆成功；整案仍因額外版面讀取錯把「末頁仍帶 cookie」當續頁而失敗，不能稱整案通過。安全布林細分證實 page-cookie=True、page-more=False、page-overflow=False，log SHA-256 `35F19FEB0AAB0AC67E6FF8D46F345DD8F47DF7B571022E40A5F91F2746AAEEF3`。只會修正末頁cookie協定並維持16KiB UTF-8上限、單頁16列、身份／scope／重複拒絕，修前新測試已RED；不是把失敗當環境限制或略過診斷。
- 已立即從整合工作樹讀取使用者新核定02A §12。剩餘一次修正後apply若成功照原驗收；若只在畫面失敗且結構讀回一致，才重產無畫面新plan、持鎖備份做三組織結構plan/apply/verify及結構Live3P，以完成（縮減）並將畫面延G1第一週。現階段尚未觸發，不先刪除UI方案、不擅自標完成、不先F3。
- 子代理所交付唯讀診斷3檔已凍結及關閉；代理再次自行誤觸雙模型（Gemini403），不是原使用者指定ClaudeOnly核定閘門，也不把那次稱成功。後續主線遵守當下較高層作業要求並如實記錄實際模式與結果，外審尚待最終程式守門。

### 2026-11-28 16:21 Asia/Taipei (UTC+08:00) 唯讀診斷修正與實機排除對照

- 末頁cookie原協定誤判已同型RED→GREEN：保留MoreRecords=false、單頁16列、完整身份／scope／投影／重複拒絕。cookie先限字元再計UTF-8，最多16KiB、不重送、不輸出；另驗MoreRecords=true且小cookie仍拒絕。RED log SHA-256 `5DFD59120C40D1C12723B412ECB20CFECB53ABB357D70E6DDDBB394EBD3B1CE6`；最終相關119/119，SHA-256 `6D7447905A8FFF9762912AB5DB54FE2EC19280E75C34E52B66FD8ADC72A2A74A`。
- 方案內固定goodshepherd20唯讀診斷最終1/1，正式Fetch／含主鍵最小Fetch均Validate成功，既有同表兩個公用view版面都具icon／jump；log SHA-256 `45832E3DE90E17567D660ED0656F51573017D95B58D59DBBA7EBA1B43DE37005`。這不驗證Layout Create，不冒充已建立、已發布或正式FS通過。
- 新增runtime測試檔說明標題未符合既有機械契約，文件守門先報1失敗；只將資源段標明「資源所有權與隔離」後重驗，不更動檢查器或排除清單。上一輪一般9606/9606僅舊程式中途結果，不能沿用給後來新增的末頁cookie程式；最終凍結五檔後新全方案守門執行中。
- 主線外部分析入口本輪同時請求兩端，Claude有可用輸出、無Critical／High，但只讀生成器diff及Probe，不冒稱涵蓋測試／Live owner；Gemini兩次遠端503，未完成雙模型、不是quota降級成功。最終安全審查仍待完整守門後覆蓋全部五檔及新plan。

### 2026-11-28 16:26 Asia/Taipei (UTC+08:00) 最後修正後 apply 前的新三份計畫

- goodshepherd20 `20261128-082039-4841868-6878de7769e949e5a87bbe2052f1c09c`：schema0／UI2，plan檔SHA-256 `6498FF50CB20514D060ABEAE4A2CBBD0B0A9C6E16E45973B615D5275E720255E`。這是部分套用後的新plan，未重用原164操作舊plan。
- construction `20261128-082213-5347245-5a0b260208bd46edb587bd339e4c5ef8`：schema216／UI3，SHA-256 `BA7F5B2596808EE10EBDA0CD101CA4CD293E8D60B78361D94AAE3F658B89EFE9`。
- association `20261128-082349-1625462-05dc3bed43a14d6888c398e9847e2718`：schema216／UI3，SHA-256 `3791D139FFF2CA84F36FC52DF1A85AA3C092947FE01932808F85BCCE368DC241`。
- 三份皆唯讀成功，未使用額外apply額度。逐值核對與部分套用後／上次受審版的schema operations、organizationId、schemaHash、retainedOwnership欄位存在性及值、UI定義與正式ID完全相同；UI指紋是現況元件集合的ScopeHash；目標view尚未存在，plan不保存新XML本身，不能聲稱指紋已反映新XML。新XML另外以凍結生成器／測試manifest及實機唯讀摘要綁定。共同摘要SHA-256 `6642918251BAF8D62EE70C8AB08D84A910DF0946DBADCDF3CDBAEEA546C7AD70`。本機摘要最初假定所有組織都有retainedOwnership而KeyError，改為同時比較存在性和值；未改plan或產品驗證。
- 三份將與凍結程式修正一起送最後安全審查。完整守門尚未結束，不提前放行；備份3/3及VERIFYONLY仍保留。整合工作樹已有02A§12草稿，遠端當時仍dadcf8b19，尚未把草稿稱已推送；使用者本輪直接授權亦已保存。

### 2026-11-28 16:36 Asia/Taipei (UTC+08:00) 最終凍結程式完整守門

- 最終五檔與凍結manifest逐位元組SHA相符（manifest SHA-256 `C1F02118DDAB1484C71BFE44572D1150D54E242B95FE4600EE45C10A7DBF349D`）。Release build exit0，log SHA-256 `B8AC9839F1DA1E91601FE4DBAF5F15FDD617E2A41C438524266BFCEC0AEB39B7`；完整一般測試28組件、9609通過／0失敗／0略過，log SHA-256 `7F33DF55E8C224E075514AE78C641326F95F58060B5B855997D27B0A5943585F`。
- 文件說明2103／0，log SHA-256 `6A81E6F2B0AD5F31E654ACD3AF6CB8570C9E9F02BBC6EBDDBB8BC3FC3DDEDB34`；Changed編碼54檔、排除1、問題0，SHA-256 `E05714B875E76F992A8522D46F396345E9B7DEC149B9E5BB738C0EACB5A18F7B`；進度32／32，SHA-256 `C104CF7BCAF9184FF2E553777597205849369AD31166AA475E9D968C27C43433`；solution list exit0，SHA-256 `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`。本輪沒有新增csproj。
- 依使用者免雙模型及02§4指定ClaudeOnly入口，送五檔完整安全審查、三份新plan共同核對，並要求補審既有pool修正；審查尚未結束，尚未放行apply或稱FS完成。後續若只有文件類變更，依02A§10.3沿用本次build／一般測試，仍重驗文件、編碼與進度。

### 2026-11-28 16:37 Asia/Taipei (UTC+08:00) 最後安全審查與三計畫共同核對

- 單模型（使用者指定 ClaudeOnly）第一輪可用，Critical 0／High 0；summary SHA-256 `ED26EB1B4870B6D697D9D3CDFF2F52F18540B0A05428023139B469C3D79197B6`；完整審查輸出 SHA-256 `1CFB6745D5C286B47F9B42EB0E3EEAFB4C6297039082871D958957403AD74902`。不是雙模型成功。
- 審查明列五程式檔全部完整讀取且與凍結manifest相符；三份完整schema-plan逐份讀取且SHA相符；補審6558f5911的BoundedClientPool／DataverseTraceTests完整diff及Return／RemoveAndDispose周邊，未讀這兩檔整檔，不冒稱pool整體完整審查。另讀UiViewDeployment.Generate與SchemaPlanner ownership邊界。
- 排除：vendor巨型IL dump、schema JSON整檔（僅grep ownership）、plan.md與RED／GREEN／全守門log全文；沒有重跑測試或實機。測試結果由主線原始log及凍結manifest另核對，不能把外審引用數字當獨立執行。
- 新runtime測試是獨立子集不是完整vendor XSD；真XSD差分與正式Create仍各需自己的證據。診斷僅驗Fetch／結構觀察，不代表建立或發布。既有三份plan綁定現況、凍結generator另綁新XML，審查沒有把兩者混淆。
- 合併前再做僅文件變更守門；完整build／一般測試沿用16:32凍結程式結果。apply前仍須重新核對遠端與整合、精確plan SHA、D365鎖、測試身分及備份；沒有提前使用最後一次重試。

### 2026-11-28 16:49 Asia/Taipei (UTC+08:00) 整合分支先進入F12後安全重基線

- 本線安全修正先提交c2d5bd0b，取得合併鎖時線B已持鎖，未碰該鎖、未寫整合樹。線B完成F12合併後遠端為`9546a30864fea44131bece0ab04123f86c878ee0`；本線乾淨已追蹤內容直接rebase成功為`68fe3789027ef50c0405bb8f6ecf2a5325e62e59`，未stash／reset／丟棄或提交任何.ccg。既有未追蹤本線task保持原貌，git未要求搬移，未新增備份步驟冒稱必要。
- F12新增平台`new_testinvite`，所以舊三份plan全部作廢，未用來apply。重新唯讀plan：goodshepherd20 schema15／UI2（`20261128-084236-0466096-bdb4e365506449b8818265a0afb491cd`，SHA-256 `337EBA5A81AE2B014E88386FC3853FD19335B3EFFDB03EED15B511FC1FAEE997`）；construction schema231／UI3（`20261128-084349-6840141-919175b3b0d141258eea37de8ddd90ef`，`44349FC56D3F654E3EA71F52C4B21A3B9BCA18C465C02D4D676B801AEA88527E`）；association schema231／UI3（`20261128-084452-2125502-bf8bbcad6ffb4c4189593d1c141f3fe2`，`BBC40F7B051F1CAD9EF3490C160EA5ED8E301E0F0D76E6E5EE192592E50EC516`）。
- 逐值比對每份僅新增15個new_testinvite結構操作，原操作沒有移除、原組織ID／保留ownership／UI現況完整相同；新schemaHash依正式分層清單變動，不硬套舊hash。三份共同摘要SHA-256 `B204F4C9931F3D18A79560F456E461D787754A66F0D8773E83DE4EE2059D84EC`。新plan仍待共同複核，最後apply尚未使用。
- rebase含新程式，依02A§10.3完整守門重新執行，未沿用9609數字冒稱新樹通過。自己的五程式檔仍與受審凍結manifest逐位元組相符。
- WinRM重新核身D365APP01，三個原before DB備份逐檔SHA讀回均相同，log SHA-256 `0233F96DF480475F75BA123DEEED8D160E8B386F13C3BB89B3DC451B024C3D70`；PSSession finally關閉，原COPY_ONLY／CHECKSUM及VERIFYONLY結果保留，無RESTORE。
- 進度頁32項測試通過的證據與瀏覽器畫面讀回分開：本輪IAB連線不可用、原生瀏覽器URL安全核對中止，沒有繞過安全限制或宣稱畫面確認成功；不把畫面未取得稱一般測試通過的替代證據。

### 2026-11-28 16:50 Asia/Taipei (UTC+08:00) F12重基線後最終完整守門

- 六項指令全部exit0；Release build SHA-256 `8046D20BFFE9B64F005ADA418A52D75A1D422F87A77A0C562F9F3B6247F49533`；一般測試28組件、9953通過／0失敗／0略過，log SHA-256 `FC51EAE045B3EBBD18EC14401E5ECF73E756A537ABFCF4239E1BD772BDA5AB62`。這是新的完整樹結果，不沿用舊9609。
- 文件檢查exit0，SHA-256 `41BB66A7ECE8811E89BD6ED337D14FB7C40722F0D3B871717DD65CE48D33B3FB`；Changed編碼exit0，`9A8A437FA4A055EB4A825BD22155872E7C87683829A0BB527A33362B33C1B996`；進度32／32，`D1194CC9C9E5584B496ECCDE1EF6ED0051584907AB768831F0D9466FCF948D34`；solution list exit0，`91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`。
- 新三份plan及F12 schema／Program入口／SchemaDeploymentCli已送ClaudeOnly唯讀整合複核，等待可用結果；未提前套用。

### 2026-11-28 16:52 Asia/Taipei (UTC+08:00) F12整合後新三plan複核通過

- 單模型（使用者指定ClaudeOnly）可用，Critical0／High0；summary SHA-256 `02EAC74C06DDDCAAC54A40368F7211C1CD5B80EA40BC246524ADB81BF9C1760B`；輸出 `EE4824FADBD6E19AEE5E39D9CE7BEE105DE418AB0E4732FA0900C8DA9526EB62`。完整讀新三plan並逐項比對舊plan、完整讀F12 schema及入口分派；自己的五檔沿用先前完整審查，不冒稱此次重讀。主線另逐檔SHA證明相同。
- 無live呼叫、未重跑測試；Apply引擎及TestTenants服務內部不在這次窄範圍重審內。計畫UI現況指紋與新XML繼續分開。主線已確認三份精確SHA與9953/9953完整守門，最後apply尚未開始。
- 文件檢查2123／0、Changed81檔／排除1／問題0。後續僅文件差異依02A§10.3沿用16:50完整build／一般測試，再驗文件／編碼／進度後合併。

### 2026-11-28 17:05 Asia/Taipei (UTC+08:00) 最後修正後apply2/2失敗：不符合已證明UI-only，轉02A§12.3

- 修正與報告已快轉推送`837f2669299f3f84eeb27b63ee3e9b49dd4b910d`，ls-remote與本機整合HEAD逐值相同；合併前後保留整合工作樹三份既有未提交修改的SHA，未碰00／02A／他人.ccg。合併／push log SHA-256 `2B99272201F18EE9A47564EA5B2456E8ED54485A3B9B9D9C1A53028A3BDAAC2F`。
- 最後修正後goodshepherd20 apply2/2使用受審精確新plan，持test-env-d365鎖及已驗備份；operation `20261128-085402-9526822-1bdc5eceb0f747f1a52dbe1d3b913280`，exit1／InvalidDataException，log SHA-256 `A06278CCCFAF9E5590D126EF6A3D9B6B0DEADE5D8AF34D221E48E14F1C25AC4E`。兩次修正後額度已用完，沒有第三次寫入重試；construction／association仍未apply。
- icon／jump修正已通過真正savedquery Create邊界：平台view正式ID `07afd0c0-09eb-f111-8ccf-00155d007916`，XML hash `2AEE363D050B838CB12B721F8C581579D5AEDD3E2FA844E1E57A9FFD9D5DA287`，ledger已落檔。這不是整次apply成功。new_testinvite也已部分新增：before577表23133欄、after578表23168欄，不能稱零寫入。
- 真正最後故障stack：`UiMetadataPublicationGuard.Equal:393`（純值節點數不等）→`Check:72`（published metadata vs初始baseline加寫前schema增量）→`SchemaDeploymentEngine.Apply:355`→`SchemaDeploymentCli.Run:100`。安全Exception.log SHA-256 `25259B0F63658E4D3D439023F1F1F7740BF04A62446595739B47B6EF9D12FB88`。未呼叫後續PublishXml；這句不代表SDK新建項目一定未發布，發布狀態以下列真讀回為準。
- 另持D365一致性鎖做唯讀plan／export-metadata／verify，全部exit0，finally釋放鎖。新plan `20261128-085901-2207472-eafaa871730b4468b5c57a34b0eab3d4`，SHA-256 `7AE0B43ECD93082342E53D43A5D8FBE67216785BC1F7956FC78B23ACA0B86981`：schema0、pendingKeys0、UI0；這是候選現況。已發布verify exit0、所有alternate key Active，log SHA-256 `77E3F834A8472F89208BADA5844314D5BD9357DBB2699638B66C7A1A80B70DB5`。export snapshot `20261128-090010-2519519-6d3c20ab692b49ed8d5ce6b018ba8311` metadata SHA-256 `94A1B1FC0BBFC8C03E19C0055DCF9069DF822AE015C5A43723D22A886A239CAD`。
- **上述已發布投影／XML驗證不能取代失敗的完整wire metadata基準比較。** baseline+delta的節點差異尚未定位；savedquery不屬RetrieveEntity(All)結構投影，而且同一Check在structure-only apply也會執行，不能因類名Ui或當時準備發布就假稱只屬畫面。
- ClaudeOnly唯讀範圍分析結論「無法證明UI-only，§12不能啟動」，summary SHA-256 `FDBF89808C7E190FAAF54D19EC94D94E5BD7CF5A98F7BB7E13C264652FE9E324`，輸出 `7B15191F40CAF5685662C4C6A8919B8A00650657AD6217DB3C73B4240EE49430`。分析當時published verify尚未完成，其「結構從未發布／各項都無證據」不能沿用為最後事實；主線以後來exit0修正這部分。但完整baseline差異仍未知，UI-only結論仍不能成立；沒有已證實可修的Critical／High根因，不據猜測放寬guard。
- 按02A§12.3在需要你協助.md記「通知」，待計畫決策者確認下一步；不刪UI方案／元件，不將FS標完成（縮減），90維持自動測試通過（實機待補）。允許接續**僅F5離線一包**；F3實機不提前，決定一到優先回FS。仍保留所有before／after／DB備份，無DB或VM還原。

### 2026-11-28 19:10 Asia/Taipei (UTC+08:00) 18:55決策後唯讀節點診斷：不使用第三次apply

- F5先保全檢查點：34個已修改／未追蹤檔逐位元組備份並逐檔SHA相符，原工作樹完整保留。備份 `C:/ProgramData/SpeechMessage/backups/lane-A/f5-checkpoint-20261128-185102/`，manifest SHA-256 `9DD1D45F0E13D714311E0396715027116790BE671CD789DC83413044D26C8132`。本次FS診斷在be977cfd8的隔離工作樹實作，不混入F5未完成程式。
- 逐位元組核對原plan SHA `337EBA5A81AE2B014E88386FC3853FD19335B3EFFDB03EED15B511FC1FAEE997`、before SHA `DD245E69D6977209EDD1F89588D203B26146373628DDB0BAE3FB400465718B64`，並以原定義／before重新驗原plan。只讀goodshepherd20，沒有Create／Update／Delete／Publish。
- 關鍵證據缺口：原完整 `UiMetadataPublicationGuard.Snapshot` 僅在記憶體；失敗operation只有before-metadata、before-ui-plan、ui-components三檔。SchemaSnapshot沒有完整label、description、managed property、privilege、雙端relationship／cascade節點，無法回放「原完整baseline＋delta」，不得把當前published重新當原基準。
- 可精確重建的有限範圍是原寫前候選在既有account／new_role上的兩棵OneToMany關聯：`new_new_testinvite_new_tenant` 每來源28個差異，`new_new_testinvite_new_role` 每來源27個；published與unpublished共110個差異觀察。包含AssociatedMenuConfiguration由null擴為Contract及其子節點、IsCustomizable等server補值，另account關聯的 **CascadeConfiguration.Merge同型別值變更**。這些位於顯式lookup關聯的既有端點，不能直接當成「只有新表附帶的系統元件」。詳細節點逐一列在安全JSON，不輸出值、label、XML或秘密。
- 實機唯讀入口 `Category=Live3P&WP=FSNodeDiagnostics` 1/1通過；log SHA-256 `16C5FEF2076EEB79E9E28C8818F6DD7F4E335D1194C4D4BA5F81685B20119BC3`。報告 `C:/ProgramData/SpeechMessage/evidence/FS-node-readonly/766d49a80292427184cfa6a918e4d9c5/node-differences.json` SHA-256 `396C976BF0576B9F62C97AC31AE4CE19E242B50815F960A84F0B90E47ED1F88F`。三表當前完整兩來源guard相等，但報告固定 `FullOriginalBaselineAvailable=false`、`CanAuthorizeThirdApply=false`，不能冒充FS實機完成。
- 唯讀差異器先RED：5個行為失敗、建置成功，SHA `5D756E7D257B13709CAC3436BA3404516298C2BEEC26FC4AA155FE0812EDB8E2`；GREEN連既有metadata增量回歸75/75，SHA `6FFE0A8DDC4170363D67F4A066EA7179B3387C5E6CDC2863C1E30270D2169AD0`。中間CA1861建置失敗保留為失敗，不當RED或環境限制；修為不可變固定scope後通過。
- 依18:55決策③於需要你協助.md新增通知：沒有改guard預期增量，沒有使用特別授權第三次apply，沒有開只發布後門；不標完成（縮減），不提前F3。請Claude審查原baseline缺口與顯式cascade差異後再決策；同一時間只續F5離線，不開F7。
- 本次兩端並行分析皆已呼叫，Claude有可用輸出，Gemini兩次503無可用輸出；summary ok=false、dualModelComplete=false、非quota降級，不宣稱雙模型成功。Claude的server補值推測已由上述唯讀節點觀察部分證實，對published來源的先前推測則由實測兩來源皆有修正。

### 2026-11-28 19:22 Asia/Taipei (UTC+08:00) 唯讀診斷切片最終守門與安全審查

- 凍結3份C# manifest SHA `53B60D155FED46A0FD70D0767D416472AE5153F404068A7B2F1AA84C9502C533`，最終Release build exit0、0錯誤，SHA `B177A7FC3278F1AE4901DDF73EC4D6AB6F87E6182B62F41CCC7A1A53839C6442`。一般測試完整28組件、9958/9958、0失敗／略過，SHA `DCEFDDC083795E31DAC1F15D0C210C4A5F037AC421C8B7DFC70A5918492FCAB6`。先前文件檢查發現測試檔檔頭擁有權標題欠缺，已補齊並重跑最終完整守門；未把文件失敗當成可忽略。
- 文件2126/0，SHA `D67E53B5794A63B36C118B6BED33F16699DB8ADF93D5E7DFFF6789B7129F4F7E`；Changed編碼0問題，SHA `24DEC89271614CA25B19A830616C49290A9BEBAB6E1E60E1768140225B28B325`；另逐位元組驗7份交付文字均UTF8無BOM／CRLF／末尾CRLF。進度32/32，SHA `652895EBE89B48973C1413685C67C30C5825058CEF338A043884D83C47E9F551`；solution list exit0，SHA `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D`。沒有新增csproj。
- 單模型（使用者指定ClaudeOnly）Critical0／High0；summary SHA `EEB51BD9A9AF9EB227F8C02932A894CC49F76268CCF6197262D28F4E606C623E`，完整輸出SHA `BAF961B1BC7D09D788DCE15640CCED7A655A2DFEA8A6750256E87B759243B281`。三份C#完整讀取、逐SHA比對manifest；另讀原引擎lookup／Attribute與guard相關段落，確認寫前候選重建一致、唯讀與資源釋放、固定拒絕寫入旗標。
- 審查沒有執行測試或連線，沒有讀實機node JSON或四份文件diff，也沒有重審共用connector／lock／diagnostics實作；主線另核對報告SHA、原始測試log及全部文件／byte。不得把審查引用的9958／Live1當成審查者獨立執行。
- 本次交付只包含診斷，不交付FS完成；原guard與apply程式均未改動。02A§12.3／18:55決策③的通知仍待決策，第三次apply尚未使用。之後只有文件差異，依02A§10.3沿用以上完整build／一般測試，重驗文件、編碼及進度。

- 2026-11-28 19:24 Asia/Taipei (UTC+08:00)：診斷程式與證據提交 `637515befe8137e60422954ae1c6e114a034c171`；為保全cl/lane-a原有F5未完成內容，使用本線隔離分支codex/lane-a-fs-node-diagnostic快轉整合本次已守門診斷。F5全部34檔仍與檢查點SHA相同。此後只有文件提交SHA補記，沿用上列最終完整守門並重驗文件／byte／進度；未提前宣稱已推送。

### 2026-11-28 22:48 Asia/Taipei (UTC+08:00) 22:05決策執行中：F5已合併、FS先唯讀與RED→GREEN

- F5離線已快轉推送`8ad9cf3e2b619385d711c92d644f1a95650dff16`，本機整合與ls-remote相同；整合樹10份他人草稿SHA不變。沒有續開F5切片；F7／F9均由B，本線接FS→F3。
- 最新工作樹直接重跑歷史診斷先被原plan完整hash拒絕（F5新增schema導致定義不同），沒有放寬驗證：改用原`a1eebc7b3`診斷樹重跑，1/1通過且110節點JSON SHA仍`396C976BF0576B9F62C97AC31AE4CE19E242B50815F960A84F0B90E47ED1F88F`；log SHA `A854ABE1D032ACA00BFC1CF317F785568A0E1127FEB6E6AE6F99F472F622A979`。每個節點均在兩指定新lookup內，三表當前完整published=unpublished。
- 為訂定精確值白名單，新增方案內唯讀安全預設診斷（先RED SHA`CEE81755B63561CBF414F2FC4D128C7DE376B7DB6A3E3774ADFD80F71CBB1F49`，6 GREEN SHA`1787D61248C2D040CC48AF11B5C951E55484F88DEE46F9F0588030D04A325A90`）。用git物件凍結原schema供歷史plan完整重驗；它不替代正式新plan。實機唯讀1/1通過，report SHA`650D5CFE2EBC19B0A7306E1E75AC32D735E219DA342FC0E7700AB7857764FD52`、log SHA`B89F16525F893AD3A3515673D73C672E521C1116D0DF453C0F52FBB7A39E440F`。只輸出固定路徑／封閉安全預設，不含label／XML／secret。
- **原完整baseline仍無法回復，FullOriginalBaselineAvailable=false不變。** 依核定採「三表當前完整兩來源相等＋差異全限兩新關聯」替代，不能把新保存的baseline冒稱舊原件；診斷器CanAuthorizeThirdApply=false只表示工具無權自授權，真正額度來自18:55及22:05決策。
- 修正`9f50406c1`：各分層清單account/contact lookup明列Merge=Cascade；legacy null省略保留舊hash。正式三組織plan/apply缺明列值即拒絕。新CapturePlannedLookup只允許本輪無ID請求、正式命名、寫前Merge正確，後續仍綁SDK回應ID；舊關聯及任意未知／錯值照拒。固定預設由寫前名稱推導，沒有將寫後整棵樹改當基準。
- `before-ui-metadata-baseline.json`完整wire純值綁org／plan／schema hash，首SDK寫入前CreateNew→Flush(true)→關閉→讀回與寫前本文SHA比對，再寫SHA憑據；落檔／讀回／容量／取消任何失敗均零首寫。100MiB上限、stream using關閉，既有端點空時明記空值，不冒充新表已存在。
- 真110節點fixture及baseline故障先RED：9失敗／1未授權控制通過，SHA`33179FED36C4B30B192AF7BFA3D19A4A91FECC27B347A3BCA4B6FCE7FCCEAE5C`；Merge與SHA API RED4/4 SHA`2E22129BD53B1E9B20F7217C343E49A2A489CFAAB3F4BC642F96D409349709C5`；101 GREEN SHA`D470972E0405683909AE7770FF323F0DB8987E364617E5B2867689C91578FECC`。新增15強化案全過SHA`B3999896253F5783E83E99E5AC7F2F9F277696DCC9F547EC52EE2897B7C9F5FE`；Deployment2483/2483 SHA`3D63725B85BB735E8C9228A51715CD9EDA594D6899400B606FC04F68750DDD95`。中間CA1305及過早套在純解析的限制導致既有案例失敗均已修，不當環境限制；缺明列拒絕在真正plan/apply入口，歷史純解析仍能重建。
- 新三plan：goodshepherd20 43項（F5新sendrecord及其欄／鍵），construction／association各274項，後兩組織無教會專屬表。完整路徑／orgID／檔SHA／plan SHA寫在外部`fs-normalization-review-20261128/plans.json`，SHA`3CDDDCFAE6ACC89ADE5A8AB9A91EC3013117E7E943181CB7A5BBD50CB9DEB0B7`。將與程式修正一起ClaudeOnly審查；未提前使用第3次apply。
- WinRM先核D365APP01，三份原COPY_ONLY／CHECKSUM且VERIFYONLY通過的DB備份大小及SHA均重新相符，PSSession finally關閉；本輪讀回log SHA`1F1E4E844BF2E06DDCC4C6DF2CD879E329C2BE8FF15B17AD648B099832CF6883`，沒有RESTORE或DB設定變更。
- 本節是進行中證據；全方案守門、ClaudeOnly及真正第3次apply結果在後續追加，不將離線／唯讀當FS完成。

- 2026-11-28 22:49 Asia/Taipei (UTC+08:00)：本輪全方案守門exit0：Release66警告／0錯誤，build SHA`AB28CE87824E0682F9A38CF1C33CA8DBFBEED77408770B140AE78271B6DB4E8F`；28回合10218/10218、0失敗／0略過，tests SHA`FBD2A7C42390815D8502EE9DF2768ECE0E9E9E7E9834B9C071CBE771309E4079`；文件2166/0、Changed23/0、方案54項、Node32/32，docs SHA`535B934291D22A712AC819097B107DACF6B01B7A84F4A14C204C09FB32D34166`。單模型（使用者指定ClaudeOnly）審查已啟動，尚未取得結論，第三次apply未使用。

### 2026-11-28 22:58 Asia/Taipei (UTC+08:00) 新關聯正規化守門與三份 plan 審查完成，尚未 apply

- 程式樹固定為 `9f50406c182ecac1ea242c89bdc8cc0f67d1d8b7`。最終正式一般測試28回合、10218/10218、0失敗／0略過，build66警告／0錯誤；完整log SHA分別 `FBD2A7C42390815D8502EE9DF2768ECE0E9E9E7E9834B9C071CBE771309E4079`、`AB28CE87824E0682F9A38CF1C33CA8DBFBEED77408770B140AE78271B6DB4E8F`。文件2166/0、Changed23/0、方案54、進度32/32，log SHA `535B934291D22A712AC819097B107DACF6B01B7A84F4A14C204C09FB32D34166`。本節之後只有核定文件差異，依02A§10.3沿用此建置與一般測試。
- 單模型（使用者指定 ClaudeOnly）首審 Critical0／High0，summary SHA `9B781C9D9C5A99BF64C7B19FC451964E77DEB2B4EBC2A3AF0CC33BB72041906B`；補審 Critical0／High0，summary SHA `F52848A6F45CB118B8F635D1DE2DB1F90556C46E82957476FAE29A114C2CAEB5`。首審讀完整新固定補值與baseline檔、其他核心diff／周邊；補審逐項核三份原plan及operations、owner、lookup目標／Merge與全部四觀察fixture，另核Guard增量／完整比較及Engine首寫順序。補審沒有重讀baseline檔全文、Guard Project／Read內部；兩輪均未執行測試或連實機，不能把主線守門當審查者獨立實跑。
- 三plan檔SHA及operations已獨立核對：goodshepherd20 43項全屬F5新sendrecord，construction／association各274項、12新表、18 lookup、13 key，沒有四張教會專屬表。account／contact目標明列Merge=Cascade，其他NoCascade；owner與已核定政策一致，未重建舊表。plan manifest SHA `3CDDDCFAE6ACC89ADE5A8AB9A91EC3013117E7E943181CB7A5BBD50CB9DEB0B7`；逐項摘要 SHA `613F2A140101D932C6D848C495A1C8A2E7D2C41C17C1F5393BD6534630087132`。
- 110節點fixture的路徑、型別與固定值均逐項相符；差異僅本計畫兩新lookup。contact無既有真實fixture，後兩組織仍以完整guard拒絕未知值；缺省節點不自動要求出現，實際值錯誤或未知節點一律不吸收。新表端不作舊表baseline比較，是既有範圍，不冒稱已觀察全部新表wire。
- D365APP01唯讀驗身分與三備份大小／SHA讀回不變，log SHA `1F1E4E844BF2E06DDCC4C6DF2CD879E329C2BE8FF15B17AD648B099832CF6883`。本輪到本筆為止零D365寫入，特別第3次修正後apply仍未使用；合併推送後依核定順序持D365鎖先goodshepherd20，成功再construction／association。原完整baseline缺口仍false，只採22:05核定的現況相等與限定差異替代，未宣稱實機完成。

### 2026-11-28 23:32 Asia/Taipei (UTC+08:00) 特別第三次 goodshepherd20 成功；construction 完整護欄拒絕，仍未完成FS

- FS修正與三plan補審已快轉推送 `a41d838bc7c2c66627a3d2fbb42c7cc852988747`，當時ls-remote等於本機整合HEAD；整合當時3份未提交他人草稿逐SHA保全（其他草稿已由其owner收進提交，未由本線清除）。文件最後log SHA `E7C960CA94CF4D792B6BDD488EB7515FEF7BA390B3375860CE53CE81E56D1E37`。
- goodshepherd20特別第3次修正後apply已於23:00開始、23:07 exit0，之後獨立verify亦exit0，兩log SHA皆 `77E3F834A8472F89208BADA5844314D5BD9357DBB2699638B66C7A1A80B70DB5`（相同固定成功摘要，不是相同程序）。外部 `fs-special-third-apply-state-20261128.json` 已記開始／成功／verify狀態，禁止再次消耗同授權。
- 該次首寫前完整baseline位於operation `20261128-150044-2186590-b2a07d5470584c94922ffffa50b32fb8`，7,287,040 bytes／41,734節點，SHA `DF2BB8C29853961B98E3BC9A25C2FFF7947A10AB2F023D3E7AC07A65227716C5`，憑據與實際串流讀回相同。這是本輪新基準，不聲稱修復早前遺失baseline。
- 原Deployment程序排空後，97份runtime逐檔copy與SHA讀回一致，CLI SHA `3529255EE4B2DC93693B37EC6B08DF185B4365FAE1AB2B7BCC82BBCC51E03056`。後兩組織用相同凍結程式副本，沒有套用未審程式。runtime manifest SHA `79AD95A3846E29551FDE46471606187F5F92EA3B5CBCA6A5CA579402731BA50F`。
- construction於23:10開始apply，23:16 exit1，安全log SHA `A06278CCCFaf9E5590D126EF6A3D9B6B0DEADE5D8AF34D221E48E14F1C25AC4E`；固定安全診斷定位 `UiMetadataPublicationGuard.Equal:411 → Check:72 → Apply:362`，在按實體PublishXml之前完整baseline+delta比較拒絕，不直接解讀為UI-only。association尚未apply，資源鎖已反向釋放，未原樣重送。
- construction首寫前完整baseline已保存67,291節點（account／contact），11,478,714 bytes，SHA `B77BBB161BBD6A93E0EB53C3B9D9176A7140F01ADCC0F6B6F3AC02A2C43D863A`；原before SHA `C9E8A7E3518B5780921934DD20F98FF5A9B2C49003819CC2BC12DE9438F13817`；完整baseline憑據SHA `07CF4CF9DFC390B394D4622CE2827E0168544C63B2B0592CDBF3F5FA940D0681`。UI元件清冊存在SHA `EB56036BE95DA27212E93B6E804C9E9DEF118DB8DE36A2B0ECE42DFB93D62332`，保留未刪。
- 失敗後獨立唯讀construction verify exit0（log SHA `77E3F834A8472F89208BADA5844314D5BD9357DBB2699638B66C7A1A80B70DB5`），證明已發布規劃結構／鍵Active及UI清單投影一致；不證明完整wire舊節點無漂移，也不取代原apply成功。下一步唯讀重建完整原baseline＋計畫增量，列每個差異節點及元件歸屬；只有核定範圍才能依02A修正，其他差異停止寫入再通知。FS仍自動測試通過（實機待補），尚未提前F3或套縮減。

### 2026-11-28 23:45 Asia/Taipei (UTC+08:00) construction 完整原基準節點診斷：已通知待決策，零後續寫入

- 新診斷程式檢查點 `c9b032dfe`，只改3份測試／純值探針，不修改guard／schema或任何寫入程式。原plan檔SHA `19D6AF4D72203A3F0428FC074ECD573864796476AF8126C8AC8E5EB1F621B61C`、before SHA `C9E8A7E3518B5780921934DD20F98FF5A9B2C49003819CC2BC12DE9438F13817`、完整baseline SHA `B77BBB161BBD6A93E0EB53C3B9D9176A7140F01ADCC0F6B6F3AC02A2C43D863A`先驗證，再核正式organizationId／plan hash／schema hash與原67291節點account／contact範圍。
- JSON純值還原先4個行為RED（SHA `9F84EC3C26CBE9CF41DDF8DB4244F824A07C581DF791BA629705ABE0E57CE88B`）→4 GREEN（SHA `68E707FB4512E7E848631FE04A9F76E0A8FAF4CA7ADF2330EDE23A010F3F8C34`）；另補舊label不輸出正文、預取消不回部分結果、非法路徑拒絕，連原lookup契約最終18/18（SHA `EA6C76E1163FC48F2786052B3818DEEF0700255978A3CB728660A1FE50BA0028`）。先前JSON引號建置失敗與CA1307失敗保留，不算RED；檔頭標題檢查3失敗已補齊，重驗文件2170/0。
- 方案內固定唯讀入口 `Category=Live3P&WP=FSConstructionDiagnostics` 最終1/1通過，log SHA `1BE74B89790D7AC2CCF2BBAAA179B9226A1D0B6A4CA9151F134CE3EC0E805A95`。用正式純候選工廠與WithAdditions重建74個增量，SDK只准RetrieveEntity(All)，五分鐘CTS／兩分鐘傳輸、驗組織身分與獨占一致性鎖；所有租約／組態／diagnostics排空，沒有任何遠端寫入。
- 完整分類報告 `C:/ProgramData/SpeechMessage/evidence/FS-construction-node-readonly/662e1739ac154562896dd6d98d86bf8b/node-differences.json` SHA `DE6001A94B4AA211F22865BF87BF051F54E7C6148292D56267FF187F77AC663D`。Published／Unpublished每來源各891差異：8個本計畫顯式新欄位619節點、1個新account key21節點、3個自動name欄位250節點，以及account.Attributes集合計數1節點；來源彼此0差異。無其他原baseline節點差異，沒有把寫後新來源重新當原基準。
- 三個原baseline不存在且未在顯式CreateAttribute清單的欄位，其正式AttributeOf皆精確指向計畫新欄：`new_istenantname → new_istenant`、`new_istesttenantname → new_istesttenant`、`new_channelslotname → new_channelslot`。其餘8欄為account的new_channelslot／new_istenant／new_tenantcode／new_istesttenant／new_timezone／new_logourl／new_themecolor，以及contact.new_lineid。新key差異包括AsyncJob、label管理metadata與其他server補值；本診斷只列型別與路徑，不輸出原scalar正文，也不把不相等改成通過。
- 這些差異超出22:05只對兩新lookup關聯授權的白名單，故已在外部需要你協助.md新增23:42「通知」請Claude決策，未修guard、未原樣重送construction、未開始association、不直接套02A§12、不提前F3。報告固定FullOriginalBaselineAvailable=true（僅construction本輪）、CanAuthorizeApply=false。後續有何核定修正另依決策執行，不能用診斷成功代替寫入授權或FS完成。
- 最終交付守門正在進行：先建置成功，接著等另一線已開始的完整一般測試排空後才跑自己的原命令，避免合成案例搶真共享組織鎖。線B23:18協作請求已讀，正式CLI固定共享鎖不能放寬；本切片只交付唯讀診斷，待後續獨立最小隔離修正或既有寫入排空後原守門驗證。

### 2026-11-28 23:59 Asia/Taipei (UTC+08:00) construction唯讀診斷交付守門與審查

- 固定三檔程式c9b032dfe全方案守門全exit0：Release66警告／0錯誤，28回合10263/10263、0失敗／0略過；文件2170/0、Changed5/0、方案54項。build SHA `E284B8565ACC86795C1A76CAD8C7028691D9ED8C3F4AB0F646A0DDEC21EC82FA`；tests SHA `BC6C1874BB8B63FF6CD30073DCD17684FD40A41B4F2CC77CDE44CAA4402E40F6`；文件SHA `53EC217A6A4BEA31D82E8A87EDA2452DCD6BF85ACD93F13DDD5A781ED935C9E3`；編碼SHA `46F95853C3046504B2CC41E2B278CA37CE2E364A382D840C396BDFA1E1FF5CCB`。三檔逐SHA讀回與凍結清冊一致。
- 單模型（使用者指定 ClaudeOnly）Critical0／High0，summary SHA `0CCB6430C3239F6FD56B77A045F0921879043053C955352CC7D82081964722E4`。實讀三檔全文、guard Project／Scalar／Delta／WithAdditions／Equal、完整baseline檔入口、引擎235–330行候選及安全報告路徑／型別；未讀秘密／baseline正文、未連網、未自行執行測試。NewLookupServerDefaults、ProductionGuard、SchemaFiles.Json內部未讀，限制保留。
- 審查確認原工廠候選、正式ID、原before缺項與純值還原一致，沒有原67291舊節點的Changed／Removed。只證明唯讀分類可信，不代表construction原apply成功、不授權修改guard或再次apply；23:42待決策不變，非阻擋觀察記入之後再說。
- 整合分支隨後有線B F7／F10新程式，同步後須重跑完整守門；10263不冒充同步後結果。等待決策期間依02A§14處理B23:18的CLI合成鎖隔離協作，不代做其工作包。

### 2026-11-29 00:19 Asia/Taipei (UTC+08:00) 合成Shadow鎖隔離與同步後完整守門，準備合併

- 線B 23:18協作原因是合成connector及artifacts仍爭用真ProgramData組織鎖。正式Run／RunWithInput／RunWithCatalog固定鎖不變；新internal RunSyntheticShadow僅用於明確的shadow／switch合成案例，拒絕產品組件connector與Temp非真子樹，使用本案固定.synthetic-shared-locks。仍走同一ProductionGuard、parser、雙鎖、SDK歸還及原例外回報；沒有CLI／環境變數選項或static可變override。這是受信任測試接縫，不是遠端寫入授權。
- 程式檢查點 `5876349d9`；原49個Shadow案例保留，新增7案保護不同範圍獨立、同範圍跨artifacts互斥、逾時前零Connect、重試與立即再取鎖、相對／Temp自身／ProgramData拒絕、正式connector與argv拒絕。最初CA1068建置失敗SHA `0BB47E1EC119F254DC2E8F8B773E862BAE24427EE28C8C5EF525231DF1B516D1`不算RED；真缺實作RED3 SHA `62B6729ABCADBAC367EA63479D5E6B92AF4DF4FECC648D887D647CB470AF3C85`，相關121/121 GREEN SHA `9394B28101FC020E32D60222D1899F4C472ECEB4F210317BD0FB2EBC3B7E2DFD`。
- 原診斷c9b032dfe及文件c86299a3已安全重基線到線B ee0224ad5，分別為3a5856c50與cc78a89e9；三份診斷程式逐SHA未變。同步後新程式依02A§10.3完整重驗：Release66警告／0錯誤，29回合10381/10381、0失敗／0略過，文件2184/0、Changed11/0、方案56項，全exit0。build SHA `080C5D5E64F46F1334D8B9109A867E068AE102C4B0C66458DEA437A545AE8940`；tests SHA `7FFB6742704BA242997E91003B45550326000EFDF44AD7CE4253E04487801E71`；文件SHA `CCA69AE8C963347255AF4AFF21C2042F9D63E38B82542EAED0573840D19485D8`；編碼SHA `710BA4BBD08405821245F6AFFD423E76E0F912EB1E6381EB2191951385110690`；方案SHA `0B09C2F60CB364BF8E1B15CB32852B3371AB6F7BF29E50F2D43C9911309EC8AD`。之後只有核定文件差異，依§10.3沿用此建置與一般測試，合併前只重驗文件／編碼／進度。
- 單模型（使用者指定 ClaudeOnly）鎖隔離切片Critical0／High0，summary SHA `6F474D302A22D3F96577E8A7F84BB72429062AE3806A76E454F48FCFC0F3FDB9`。實讀兩份程式diff、核心路由／鎖取得、IsContainedPath、固定共用根、AcquireCore開頭及友元宣告；未逐句讀兩規格文件、未重讀diff外原49案例、未自行跑gate或核log。診斷另有前述獨立C0/H0，沒有以單一審查冒充兩切片全讀；非阻擋觀察記入之後再說。
- 無頭Edge以1400×1800截圖，已讀PNG確認頁首、FS／F3／F5及F7列，無資料紅警告；PNG SHA `EBA552147186C54216FDD672257165FD38E1EA10E9FDDB942859D0FC5A75F853`。這只是進度頁目視，不是FS或F5實機。
- construction23:42仍待Claude寫入決策；891差異原報告SHA `DE6001A94B4AA211F22865BF87BF051F54E7C6148292D56267FF187F77AC663D`不變，未修guard／未重送、association未apply，未提前F3。goodshepherd20特別第3次已成功並消耗，不重送。下一步保全整合他人草稿後快轉推送與核remote；FS維持自動測試通過（實機待補）。

### 2026-11-29 00:22 Asia/Taipei (UTC+08:00) 診斷及合成鎖隔離已快轉推送

- 整合分支已快轉至 `ffe4b75034b002991e1019023285287d1c72d7e0` 並推送；當時git ls-remote與本機整合HEAD完全相等。合併鎖已釋放，沒有D365／SQL／LINE資源鎖。
- 整合工作樹10份他人草稿與未追蹤檔先逐bytes／SHA備份，和本次合併檔無重疊，合併後10份SHA皆未變。備份清冊SHA `4637395AC4DEF18C8308D89AC46CB269F655F1FB1BA99310CCAF530EC80616F6`；合併log SHA `A8D3A62037D65F8E11804E45BF7A32E8B110CBDD1D37FD69D1FB7CFA91CD90AC`；未stash／reset／丟棄／提交他人草稿或本線.ccg。
- 本次最後文件型差異依02A§10.3重驗文件／Changed編碼／Node32/32全部exit0，log SHA `6FACE21EEAF4CC6CEC7DE18B9243F82A29C926387527FD7BF81028F208609858`；程式與10381守門及兩切片各自ClaudeOnly審查相同。這一段只補實際合併記錄，仍依同條沿用建置／一般測試。
- FS實機仍待23:42的Claude決策；原首寫前baseline及891差異證據完整保留，未擅自擴大白名單、未重送construction、association未apply。F3／F5實機與F0／F1收尾仍依02A§13順序等FS；不代線B F7／F9，不把階段交付當整體目標完成。

### 2026-11-29 00:58 Asia/Taipei (UTC+08:00) construction891逐值補證及條件式決策

- 專案Claude architect（單模型，使用者指定ClaudeOnly）只解釋18:55／22:05與02A§12.3既有授權，不新增重試或放寬護欄。summary SHA-256 `D6482740A7FA949553F1517B77E6274DB3176F6DCCC54821839DC8AE06C42E51`。construction apply修正後重試仍0/2，plan已使用的1/2分開計帳。
- 新唯讀補證維持原差異SHA `DE6001A94B4AA211F22865BF87BF051F54E7C6148292D56267FF187F77AC663D`；完整技術純值replay SHA `319A7900BAEEF7FDCE39E28E1478A92AB6FAC6EAC7A8AE409B21256C5B4711EE`。891筆全在8個新欄、1個正式新key及3個精確AttributeOf衍生欄內；原67291非集合節點無漂移。原完整baseline仍SHA `B77BBB161BBD6A93E0EB53C3B9D9176A7140F01ADCC0F6B6F3AC02A2C43D863A`，未覆寫。
- repo fixture只取6個舊基準哨兵／集合計數及這些新元件，不含完整原baseline，明標`containsFullOriginalBaseline=false`。真RED於正式Equal411重現同InvalidDataException：1失敗／14通過；還原器錯誤及CA1859建置失敗不算RED。三個衍生欄250節點獨立精確比對與來源不變已通過；完整修正與守門未完成。
- 逐值發現Active新key的AsyncJob是`Id=Guid.Empty`、固定asyncoperation的空參照占位，並非另一筆工作的正式ID。這與正式key／Label／OptionSet非空metadata ID不同；只可用固定占位規則驗證，不得把它當真job或用合成非空job冒充真fixture。新元件動態輔助收據也須兩來源一致，未知功能值／舊節點仍拒絕。
- 回復路徑沿用現存VM／資料庫備份及原before；本修正只新增期望規則，不刪除既有表／欄／資料。後續須完整FS守門與ClaudeOnly、重新plan／落檔新完整baseline、取得D365鎖才做construction修正後重試；新建元件如失敗保持現狀，不自動rollback。

### 2026-11-29 01:19 Asia/Taipei (UTC+08:00) 新增元件修正定向與完整原基準唯讀重播

- 新欄／鍵補值與三衍生欄完整整合後，定向130/130通過（SHA `4DE7FE050CDA75A600B6F5B9521325F17A2750B3010B6DFD04DE36C52B0C7B46`）；限定worker之後新增殘缺候選受控拒絕11案，父代理重建並驗Deployment完整2610/2610、0失敗／0略過。兩來源共同收據差異與已發布衍生root換ID均拒絕；只保留本次新鍵索引0..2轉換及已獨立按增量計算的集合差異。
- 以保存的完整67291節點baseline與原74項正式增量重新唯讀重播：Published差異0、Unpublished差異0、CurrentPublishedVsUnpublished差異0；新報告SHA `89D99F2828A17FE5F9BB3CACE784CA44FEFE389DD3726D5E509F7ADED6868DB6`。仍`CanAuthorizeApply=false`，沒有新SDK寫入，不以此取代FS apply／verify或UI export/import。
- 文件守門2189/0。同步線B新增F11整合後，仍須本程式樹完整02§4守門與ClaudeOnly，通過才合併／推送及重新plan，未冒稱整包完成。

### 2026-11-29 01:53 Asia/Taipei (UTC+08:00) 新元件預期增量完整守門與正式審查

- 原632c48bc1同步B文件8c061d22c後為d2bf78452；程式不變。同步B冷啟動後完整守門全exit0：Release成功；29回合10571/10571，0失敗／0略過。build SHA `A72905DCC08713862246428B2ED654CFE6F795FCFFCDDC76299B520A9CB77F88`；tests SHA `D2F54140A883EA0867C4C7C71DD0F23D23E1EB169694699F5D8E6B5F747A1958`。只有文件差異依02A§10.3沿用，重驗文件／Changed編碼／Node進度。
- 單模型（使用者指定 ClaudeOnly）首審與測試補審各Critical0／High0。summary SHA分別 `A924940562595FF98AC5042E244561F6643773DC5559F016B816BE454417D8DC`、`DD616537C0DC213A9ECEDC15274E26B91EF8F2B73B639B7651788CEFC2C99D87`。首審讀production完整；補審完整讀三測試、兩新production、fixture全部成員、guard diff及協助決策／architect，確認oracle獨立與負向真拒絕。未逐字讀計畫全部指定章的限制保留，主代理已核，審查不代替寫入授權。
- 凍結runtime `artifacts/runtime/fs-reviewed-632c48bc1-20261129/` 共98檔逐SHA零差異。CLI SHA `A104B9FC02A5D111F9554BC392F325D46EBDFF83D4B4EFBB4302376659291690`；manifest SHA `5F33587D75224D43FBCA01BA40E680412952624D5D195BA8C6D6AEE6E8BF2D85`。後續部署用這份，不使用舊runtime或會被build改寫的bin。
- 完整原baseline67291＋74增量唯讀三比較0（89D99F28…）不是apply成功。construction修正後apply重試仍0/2；association未apply；goodshepherd20特別第3次已成功消耗、不重送。合併後持D365鎖核備份、重產plan核owner／正式ID，依額度apply／verify、FS Live及UI export/import後才F3。

- 最終文件／Changed編碼／方案／進度32案全exit0，log SHA `552BB64E3639AD6EA6D09FD27894C7F77476CAF0100DD87893842C9650FFEE00`；無頭Edge程序完成後PNG已讀，頁首與FS／F3／F5表格無資料紅警告，PNG SHA `7D4943AC39398500D6B3FED606B909B438E21B8FFE1E52668BA8C31F605BF4CB`。只是進度目視，不是FS實機。

### 2026-11-29 11:54 Asia/Taipei (UTC+08:00) 補記結構結果、UI 匯出與實機驗證根因

- goodshepherd20 的特別第 3 次修正後結構 apply 先前已成功，本輪不重送。construction 重試 1/2：新零操作計畫 apply 0、verify 0，不改寫舊失敗。association 首次 apply 3（索引建立中），未重送；一次唯讀 verify 0 時索引已 Active。三組織結構均已讀回；含釋鎖狀態 SHA `3CA8C1146BEABBF2BCB355A4FF28BED07A8666CCF47573F0005B426BEA6A0E40`。association 首寫落檔 67291 節點／11478714 bytes，基準 SHA `6D70D796E2BBA15F9E08E91AF1B0C378B696FD3B9587C86F2AFB69BD0EEFEC0B`。
- 平台 UI 首次正式匯出 exit 1（`InvalidDataException`），未匯入。記錄 SHA `5CF455733724B563CFF8B29D78C8E2C8DA3062A478FE42636A301DC69A69CA7F`。後續唯讀診斷 1/1，原始私有 ZIP 3169 bytes、SHA `9F1C0ED1EFDDEE9BC6DE0B8A88DEBB9CCFFB9B1885B3FF6F30E6DF775171FF5B`；只有 `new_linechannel` type 1 根、behavior 1、巢狀一筆檢視，無表單、無欄位定義。原守門仍拒絕，診斷不能授權匯入，尚未觸發 02A §12。
- Microsoft SDK 說明指出 `IncludedComponentSettingsValues=null` 保留 metadata 設定，空陣列則不含設定。D365APP01 已保存的 9.1 供應商程式可唯讀核對：分段模式下，前者和 `DoNotIncludeSubcomponents=true` 得到 behavior 1，後者得到 2；既有 type 1 走更新根模式分支，不需要先移除。供應商 binary SHA `5D5A884CF8854FD11020870DA59E1FE30A0148C60ADFD57A050A22CA0FBA94C4`、離線觀測 SHA `EB97C79BDA572DF222393D4B731F055E3DE694BCF6293845C8A88996098DE72C`。本輪未向組織寫入，未調整功能旗標。
- 真封裝器離線 RED 與原實機相同例外，SHA `E47EC0E8A0245B0AA1E37EC84387CDC6ED1CFAB2E3DF664E01AB1EEA991A189B`。修正綁定平台 UI 方案與計畫檢視實體的正式實體、成員 ID 及模式，只補缺根或把明確模式 1 原位補成 2；未知、完整模式、非根、外部 ID、漂移及伺服器不更新均拒絕，未動 ZIP 守門。方案根只新增首寫結構基準與寫後對照，不新增發布表；檢視及方案成員的 ID 保留。
- FS 原實機篩選在 FS-LIVE-04 失敗，`InvalidOperationException`（非逾時，未通過），log SHA `E9A82F0997FA5E6C4FA3EABFFD4328A4FE304D5C7AB6C109013984C3C3073FEA`。唯讀測試包裝器精確允許同一組織已驗的單次 systemform 轉換與完全相符的 alias Fetch；寫入仍拒絕、不改驗收或期限。真 RED SHA `0E86364BA9AC2111F986F72DB2821654380557F0A99A2668941720A62A792B99`、單切片綠 81/81 SHA `3C67760162D64DD0CDF5AC03DEEC6A2FF2B791772DE7955C1C6FEF874A44D340`；兩切片定向 131/131 SHA `D44013F3B8070D18CDED9DDEF2161FE5863292DCEEACB99D6D0318BB4BC02E34`，均不是實機重跑結果。
- 來源及目標清冊的檢視正式 ID 不同；匯入前需另以唯讀資料確認巢狀檢視會依哪個 ID 處置，不以名稱代替正式身分。未執行匯入。重試仍須新計畫、完整守門、鎖、備份與讀回；不重送已成功的特別第 3 次結構 apply。

#### 2026-11-29 13:03 Asia/Taipei (UTC+08:00) 外殼實機、匯出與 FS Live 修正

- 程式 `5a970ee8` 與文件已快轉至 `b4ad97a0`，遠端 SHA 相符，整合工作樹 10 份既有草稿的 SHA 不變。新凍結 CLI SHA `3D730A8B777E4024EEDE4982A0B15CDB271BB88F782223F33764AF97828BF06B`，97 檔清冊 SHA `3295483958A2FDD499779DEDD5CD843DE80F8352C7FC7CE9D27EF8A8C4B67E39`。
- 三份新計畫均 zero schema operations、zero pending keys、one UI shell change。既有檢視皆已加入方案且無待寫。計畫清冊 SHA `D326BD8A31CB019C12F0061358AA558E6EDAB152D26C6F0EA37D92D766193904`，單模型 ClaudeOnly 審查 Critical 0／High 0，收據 SHA `5565E5C2F57A77AF320F67BC180087FF5D5560C7C670BCE9A92A1E1079256246`。三份備份大小與 SHA 讀回一致，清冊 SHA `68E747AC89B3E9F1AC7FC04937EC7695545824B2A6B7061F0876369890C1E2F7`。
- 三組織各一次外殼 apply 與獨立 verify 均 exit 0。首寫前基準依序 6110、5692、5692 節點，三份讀回 SHA 相符。好牧人正式 UI 匯出 exit 0，方案根為 behavior 2，含唯一巢狀檢視。執行結束釋放 D365 鎖，批次收據 SHA `EE1435F0FE845D6B0E10BDF4213E5027F518950C592268B4CEA2936103654D32`，外部匯出檔清冊 SHA `6CB2EE4EB1FBD740C511F7D92F3D7FFAF4404C982732D881E1494989FA58A73B`。
- 好管家唯讀控制匯出 exit 0。兩份 XML 的 4 個節點差異分別為巢狀檢視 `savedqueryid`、相依項的 `Dependent/@id`、以及來源額外列出的 1033／2052 語言。檢視 FetchXml、LayoutXml、LocalizedNames 及相依欄位內容一致。跨組織匯入待完成。依 12:00 協助檔決策，若 2026-11-30 00:00 Asia/Taipei 畫面仍待驗，縮減結案須另有通過的結構 Live3P。
- 原篩選完整 FS Live 的第一次修正後重試在 FS-LIVE-04 同型別失敗。log SHA `C9B1CC85CCDC79C5954725EDAB190DC03A07D18A3A66514C6D38180FF30BB8DF`，診斷 SHA `05A5D475ED6FDE6C54D4B52BF061B25AF70D46D8B2992E47CE954EB84AD539ED`，堆疊落在唯讀包裝器 ExpectedFetch 的根屬性驗證。獨立固定查詢探針讀回 9.1 轉換的 `useraworderby=false`，原件 SHA `DC0C0F4672C0FE7B1910B6F90F6B0EF7B14D2D772B10C729755D253CC1CBB8EA`。真 RED 1 失敗／3 通過，SHA `85896D795892CAF295CC747D2EB01E4910F4931760E71BF347DE993B7C9FE55D`。精確支援 false，true、0、False 均拒絕，定向 90/90，SHA `95F42AE67FF62A5C321FB120F03854B9FFCB4B5A6F9AA9B618B25879D0DD2A15`。完整守門及重試結果待補。

#### 2026-11-29 13:10 Asia/Taipei (UTC+08:00) 唯讀修正守門與匯入候選複核

- 全方案 Release 建置與五項守門 exit 0，29 回合 10678/10678，零失敗／略過。建置 SHA `53E18E2A82C66C134D4F2DCF9F29FAC336B60878D95B983D409A94622FD76055`，測試 SHA `1FCE6C1AAEE573D92A8D48019D3A2EF68489251A4FD16D75718584894FDCBCE0`。
- 單模型（使用者指定 ClaudeOnly）Critical 0／High 0，審查 SHA `D45C1DA612D94F79AC1C4E3C6390058335DA11045C0E3B141282C9466331C763`。審查覆蓋三個測試檔的精確差異、候選 ZIP 和兩份獨立匯出 XML。未重跑守門或實機，線 A 保存執行證據。
- 依 02 §10，來源封裝逐位元組保存，從來源產生唯一定向至 construction 的候選。僅映射正式檢視 ID 與相依參照，並依目標已啟用語言清單保留 1028。候選三個 ZIP 成員逐位元組等於目標控制匯出。候選 SHA `882D1E8B78315C9196DAAA827904757827AB36E586CA9CBF17408F53A90EC377`、比對收據 SHA `B9C21BDCCE011FCD3EBFD8C7F554DB960492872B8B82AEA15D32D8A8525198F7`。匯入須先持鎖重驗現況，並核原完整基準／備份及後續正式檢視 ID。

### 2026-11-29 13:45 Asia/Taipei (UTC+08:00) 匯入工作 ID 修正與第二次實機驗證

- construction 首次候選匯入在正式 SDK 回傳 FaultException，安全錯誤碼 `0x80040203`／`0x80040216`，匯入前 verify 0、匯入後獨立 verify 0，未新增來源檢視；收據 SHA `EF86B2D169D3B677E71B623B82CF60F45E6EBCA032061D88B9E45C0C0026BFDB`，匯入 log SHA `383171A53AB5C917D6AFA2E73EA521F5E6A8EA9887A9E755027E47056602CF67`。原因為 SDK 契約要求 `ImportJobId`，原請求缺少。
- 先真 RED 以同一 FaultException 型別與缺欄位重現，SHA `5A14566DA5C9DB2521EC721DAFECC8F8282B04289658CBB340154F961C318076`。修正後匯入、部署與 metadata 邊界定向 68/68，SHA `349512A23980337304B6145D5F8281A882B48A9EF938C07F1B7ED7E1713DBDB3`。每次匯入在所有前置 guard 及完整結構基準確認後配置新的非空 Guid，供伺服器工作追蹤；不改正式檢視身份。
- F9 同步後完整離線守門 30 回合 10829/10829；修正前版本的守門為 29 回合 10679/10679。F9 已由線 B 合併推送 `53b73d2d7`；本線未改 F9 功能。匯入工作 ID 修正尚未重新合併，待本輪守門及 ClaudeOnly。
- 匯入重試的前一輪 FS Live 在 FS-LIVE-04 因三分鐘內部取消失敗，log SHA `44FA5183784E8C84F66EA54CB0F1C27C4C75D6148AFF15FBB05460C2ABC4A850`，不是通過或成功。受限同步 SDK 在完整組織 metadata 讀取超過期限，保留取消與結構未完成狀態；不把 timeout 當環境限制，也不改寫成成功。

#### 2026-11-29 12:20 Asia/Taipei (UTC+08:00) 外殼與唯讀修正離線守門

- 最終程式樹 Release 全過，build SHA `B8D46237AEFCC09A85CE947BF3A6223F4B98FCE153466C2E71D7957E603694DD`；原篩選 29 回合 10674/10674、零失敗／略過，SHA `70D71692B577EAA19448CA9DC64C3C61216943DEBE9EA7E0DCB4CF417FD3FC44`。先前檔首規則失敗保留，補檔首後重跑全守門，文件 2219/0、Changed 69/0、方案清單 exit 0。
- 單模型（使用者指定 ClaudeOnly）Critical 0／High 0，summary SHA `5ED808E4800D01D878748975C3BE4F5B70364104F7B765016848467911853E96`。審查讀修正差異及關鍵上下文、新唯讀／唯讀封裝測試全文；未完整讀計畫指定段、原守門、F1 新測試內文或現場環境，主代理另核對必要條文與證據，不延伸成實機成功。
- 進度 32/32；Edge 產生 PNG（SHA `C24572F229A848B4315E2FAB08DF9F49D6D77E8C5A542899CD5B49E033908856`）。本次圖片工具不支援輸入，未聲稱目視；同頁 Edge 讀回 DOM，實際渲染 FS 列、頁首 warnings 空，SHA `9E5CB2FD4129FC0AB6AAF9D6AF3863774CBAF97C5F5A7B2FA45E22F31DC76C32`。

#### 2026-11-29 12:09 Asia/Taipei (UTC+08:00) 巢狀檢視匯入唯讀補證

- 正式盤點源檢視 ID 為 `07afd0c0-09eb-f111-8ccf-00155d007916`，construction 的既有檢視為 `40684fa5-3eeb-f111-8ccf-00155d007916`。本輪以既有 WinRM 授權唯讀認證 D365APP01，下載供應商匯入元件，遠端與本機位元組 SHA 一致 `245E5E80DA9916452625304EDED22C4C721119818BEDF10F93B9DFF317EA5074`，連線 finally 關閉。
- 離線程式觀測 SHA `3D05B47038F39A20A46BC90D7A84F3512A6657E573E8F0AD3DDA92FCF08EE6BA`：實際 `ImportSavedQueryHandler.ImportItem` 以封裝 `savedqueryid` 查目標；同實體同名的選用偵測只加 warning，查無 ID 仍可進 CreateSavedQuery。正式 SDK 目前不得直接送原樣跨組織匯入，否則可能建立第二個同名公用檢視，不能靠匯入後的 guard 修復已發生的寫入。沒有操作任何組織的寫入、沒有用診斷作驗收。

### 2026-11-29 07:36 Asia/Taipei (UTC+08:00) 新三plan擁有權複審與部署前核對

- 修正已合併推送261c19445，remote相等；整合10份他人草稿SHA不變，備份manifest SHA `1F83A7C2640745A81A1229C66DAEDC0A7B17675892F0E296EC6DA0D66FC2F8E1`，合併log SHA `5CE90A96B8D9C497A5C096672E82AF769CE4C0456C3BA7893694FBAE2C23DC66`。
- 真正重新plan三組織均exit0：goodshepherd20 operations0/UI0/key0，檔SHA `369EE752679984819823514DCB001CD3A1448163120E7D0C3AC3EC670042B068`；construction 0/0/0，SHA `1D5B94D97FB1BBE7FB74E830D7ACFD01FDE5C6D281178871423D4DA2943B7B4D`；association274/UI3，SHA `1874D44F3AA13C1663BC66720933DC9C0141DDD23956805C142DA61F9175F13E`。新state SHA `0752D5D3C1B621A8338CE3604330A623B6F38C79009454DA84E9DF46550F19AF`；不用舊plan。construction新plan0不把原失敗apply改寫成成功，新的apply預期零SDK寫入；原完整67291+74增量唯讀三比較0另保留。
- 首次plan審查High1/Critical0（summary SHA `4821EFD1E5B64AC37311A89E96C7292BCDEA234C91FB200C013A26FCA735F6D0`），源於主代理錯誤提示「所有新表UserOwned」；暫停寫入後核對01第33行，六個平台表本來就明列OrganizationOwned。未為過審改owner／清單／guard。正式ClaudeOnly複審撤回原High，C0/H0（summary SHA `C3456F74D66FD770C818E69017070B525F2314EDD2D7D74E4C4AC85955B43C6D`）；原High證據保留，並撤回主代理自訂前提，不是忽略High。
- 明確12新表owner：OrganizationOwned＝new_linechannel、new_outboundtask（兩核心沿用legacy引擎預設）、new_channelslot、new_slotallocationlock、new_slotrequest、new_sendrecord、new_auditentry、new_testinvite（後六依01第33行）；UserOwned＝new_localizedtext、new_role、new_rolepermission、new_roleassignment。goodshepherd20另有精確兩筆既有retained例外，不屬association新表。歷史報告「其他新租戶表仍UserOwned」措辭過度概括，以本清冊補正，原始審查不改寫。D17不豁免應用層A/B隔離，也不把OrgOwned本身當成已洩漏證據。
- 首審逐項讀274 operations、18 lookup及三plan；複審逐段核對01核心／FS／F8、00 D17與實際SSOT／legacy fallback，不重審已讀全部operations。兩審未連實機、未核鎖／備份／首寫baseline，由主代理實做。01第33行未逐表列核心三表是非阻擋文件清楚度觀察，記之後再說，不改owner。
- WinRM本次先確認D365APP01，再唯讀重算三份備份的大小與SHA，全同原已CHECKSUM／VERIFYONLY備份，session finally已釋放；log SHA `EA133D39BB2B113BF7743EFEC1336405247642216F5C9E056AD663A8D12DF817`。construction仍修正後apply0/2，association首次未送；持D365鎖後才執行，首寫完整baseline由受審引擎持久化，失敗不自動rollback、不重送。

### 2026-11-29 14:48 Asia/Taipei (UTC+08:00) 結構驗收與好管家未發布檢視

- 三份結構專用計畫由已審的 `abb27fc7` 分層清冊只移除 `views` 後重新產生，三個測試組織全為零結構操作、零待索引、無 UI。計畫收據 SHA-256 `43042BE18F0A1F71DEC69B9D33913A260C31C16311039ED6AAEEB504880DB2F1`。
- `Category=Live3P&WP=FSStructure` 的實機唯讀驗收 3/3，三個組織各在三分鐘內完成。驗收核對正式組織 ID、結構雜湊、零結構差異、Active 索引及兩個非教會組織的實體隔離。舊基線全程離線核對。紀錄 SHA-256 `C2F5B2939FF84394BD6CF8E8544815506F7F2596D017FC0290CC7D06EDFFD04F`。
- `1c8939ea` 已推送。好管家的修正後匯入第 1 次到達發布守門後遭拒，前後 verify 與控制匯出成功，D365 鎖已釋放。收據 SHA-256 `7BBBF3721A28344EBC602B6D215C09D2393308B020ECB4C348E67301D82CE190`。唯讀驗證只找到 `40684fa5-3eeb-f111-8ccf-00155d007916` 的 `layoutxml` 有待發布差異，FetchXML 相同。排版診斷 SHA-256 `56C9BD54CEB41D3EE3085770D5271C42D7E9449A7CEE36CB4CE69E5DD7CDFBAB`。
- 好管家控制匯出的 `solution.xml` 唯一根元件為 `new_linechannel` 外殼（behavior=2），正式檢視列於 `customizations.xml` 巢狀清單。發布前仍須確認未發布排版差異的性質及完整授權範圍。依 11 月 29 日 12:00 決策，11 月 30 日 00:00 前畫面仍未通過時，執行 02A §12 結構專用流程。

### 2026-11-29 15:51 Asia/Taipei (UTC+08:00) 排版診斷與測試端點讀回

- 唯讀結構驗收檢查點已快轉推送 `68b84a498`，本機整合 HEAD 與遠端一致，整合工作樹 10 份既有草稿逐份 SHA 不變。重基線後完整離線守門為 30 回合 10,877/10,877、零失敗或略過。測試 SHA `23E805907E028A4CE0EE68CD1233B52E7B96AA2E0631EF8B6557B99BB4B56840`；單模型（使用者指定 ClaudeOnly）審七檔，Critical 0／High 0，SHA `597D2770736F91435B8D715FCE265CCFA72DBB1B4EFED98AECABCC7AC6F6F585`。
- `layoutParsedEqual=False` 但舊診斷未分類。補屬性順序、父子位置、空元素、非元素節點與確實等值的五個案例，原診斷真 RED 五案。定向 GREEN 25/25。RED SHA `6F6215B815FA17165AE74435852C445755BDEE9860FE7548A67857858F3F2806`，GREEN SHA `1A23201A762E36E2CAE07CD06AF4E14CCB17602FAADAE1631B8BD6734AD7ADA0`。只改測試診斷，不改 UI 發布守門。
- 好管家定點唯讀測試於 connector 建立連線階段失敗，尚未讀到本次節點差異，不把失敗當端點或 UI 驗收。診斷日誌 SHA `B65C1B6CC0F5E03E2228E65997F8D12E7F419707058A62494E148DD7BDFF5403`；獨立唯讀 HTTPS 探針顯示 TCP／TLS 成功但無 HTTP 首位元組，SHA `C0AFB69FBEA73E4F34390C911CE421F085AFF992E7D677EAC0DA1B33538DCCBB`；D365APP01 管理連線逾時，SHA `9593E4004C31663137039282434118F550AFE6A1F66732F03023D121E777518B`。未重送匯入、未執行結構專用 apply，亦未碰正式組織、Channel 或金流。原結構 3/3 證據效力不延伸到這次讀回。

- 2026-11-29 15:58 Asia/Taipei (UTC+08:00)｜排版診斷本線完整離線守門 30 回合 10882/10882，零失敗／略過。測試 SHA 47F25409E8362CF0266216A220E586E935A019B5C478FF9F43239E31223C4A1F；單模型（使用者指定 ClaudeOnly）Critical 0／High 0，審查 SHA 643FCFDFBB2FCC1454C0F3020571E9F62C38449D6D87F166FF2BD2200B9B74C2；進度測試 32/32。無頭 Edge 已產生 PNG，圖像讀取工具不支援，未冒稱目視。線 B 已推 F8，合併前須同步其程式樹再守門。

### 2026-11-29 16:16 Asia/Taipei (UTC+08:00) 路徑恢復後定位排版第一個差異

- 不修改主機、路由或 DNS。D365APP01 經核定 WinRM 身分讀回 W3SVC／WAS 正常，管理紀錄 SHA `E2FF6DB4F13E5F54E759FC486CDB7EAB602694B0966A77DF17836F573C4EF210`；相同兩測試主機名稱經本機轉接與 VM 來源的 TLS 皆正常，SHA `F306747758684E56A71F4F8A0ABB0BF4625EC5188C91526A1A7AA706CD945C8B`。正常公開路徑再查均 HTTP 200，SHA `E412E7551E3CF26B51FC4B29BF7E149BB05F1ED1734BE1DF5AF35A8F0BC02F62`。未確定暫時性逾時的根因，不聲稱已修網路。
- 端點恢復後只重跑 construction 的既定唯讀診斷，1/1，SHA `DF1C77930E69AB85A3EAC57DBD934C12087A62AC083215856F3289A816F3B7E7`。唯一待發布項為既有 `new_linechannel` 檢視 `40684fa5-3eeb-f111-8ccf-00155d007916` 的 `layoutxml`；FetchXML 相同，LayoutXML 的第一處差異為根 `grid` 屬性順序。此分類不是所有 XML 節點已一致的證明，不准許發布或再次匯入；無任何 SDK 寫入。
- 同步 F8 後正式離線守門 30 回合 10,889/10,889、零失敗／略過，測試 SHA `63B9498DB1D8168441C0DDC7EA14C290E3EC4FB25A284059EE183255B3401977`。原 FS 實機篩選仍未通過，結構專用 apply／verify 尚未執行。

### 2026-11-29 16:26 Asia/Taipei (UTC+08:00) 完整排版比較（唯讀）

- 首差異不代表是唯一差異。四個新測試先驗真 RED（其中三個保留相同根次序變化但另注入子節點差異），SHA `E0044E63A380EFEFEB3AD5E1CF2F023B000B16D7AD9FA9BBC96613FCE1A7AF70`；修後定向 29/29，SHA `9941019DA0477509469680908EE5621DDA56C4C9AFE591D33A15CF6E8E764577`。
- 持 D365 鎖只對 construction 執行核定的唯讀診斷 1/1，SHA `91BFDC204EBACF2F0533BC0BE736BC3D531BE8AE8CF656DDDC1D1970D1B9B262`。依有界 XML 解析，唯一待發布的已知 SavedQueryId 的 FetchXML 解析相等；兩份 LayoutXML 的 `grid` 根屬性名稱和值相同、排列不同，解析後保留的根下子節點依原順序逐項相等。比較忽略純空白，範圍限於根及根下，未涵蓋 XML 宣告與文件層級節點，原字串仍有差異。
- 匯入守門仍逐字區分這個草稿，不將診斷等值用作正式流程放行。不重送匯入、不發布、不刪既有草稿或 UI 元件；重新核對任何後續發布都只能使用同等或更嚴格的計畫與正式 ID 證明。原 WP=FS 未通過。
- 本輪全方案守門 2026-11-29 16:37 Asia/Taipei (UTC+08:00) 六項全 exit 0，普通測試 30 回合、10,893/10,893、零失敗／略過，總收據 SHA `6AAC275DE3A716917754EB9AA6FBFA03FFB5BF4AAA85A58A1250B6688E0B8513`，試驗 SHA `59E3A502E89CD21DFF8CC395796486924F1779DA9F2701607EC5E3CF0E7A9F17`，進度測試 32/32。單模型（使用者指定 ClaudeOnly）審查無 Critical／High，輸出 SHA `BDE5DD7FD429DEE2762381084A93EDA7DA6A02D63EDB9E0983044572893BAC38`。審查建議據實標明 XML 比較範圍，未重跑測試或連線。依 02A §10.3，本次文字補記沿用上述同一程式內容的建置及一般測試，檔案說明、編碼與進度測試另驗。

### 2026-11-29 18:16 Asia/Taipei (UTC+08:00) 依 18:00 決策提前收尾結構，畫面延到 G1

- 好管家唯讀實機 1/1：唯一待發布為已建立的 `new_linechannel` 正式檢視 `40684fa5-3eeb-f111-8ccf-00155d007916`。D365 9.1 匯出省略 grid 的 object，匯入時按目標物件碼補在末位；已發布順序 `name,object,jump,select,preview,icon`，未發布順序 `name,jump,select,preview,icon,object`。診斷 SHA-256 `B5B1FECAE31980ED8CE5C22C878B76201ECAAF9B444E656896B7E5CC887D8069`，供應商程式檢查 SHA-256 `3D05B47038F39A20A46BC90D7A84F3512A6657E573E8F0AD3DDA92FCF08EE6BA`，已失敗的匯入收據 `7BBBF3721A28344EBC602B6D215C09D2393308B020ECB4C348E67301D82CE190`。發布守門保留原逐字比較。
- 依 2026-11-29 18:00 決策（取代 12:00 的午夜期限），停止所有 FS 畫面修正、套用、匯入和發布。未啟用的候選只保留離線 SHA `309A87CC44104D9140AF99FA0317A2C3E188F0AFE8CFE999F6CE1FB52E486BB4`，七個本線草稿逐份複製及讀回相符（清冊 SHA `3AE523334A09AD80FF8729114DC526AEB3ECE25DA7C33CB38951D5EA63B772CD`），三個 UI 測試草稿不納入本次合併。不刪除已建檢視、方案外殼、發布元件或草稿。
- 結構縮減保留各組織已核定擁有權、欄位、關聯、索引及原授權邊界；只由隔離副本去掉分層清冊的 views，不修改 repo 分層清冊。持 D365 鎖重產全新三份結構計畫；核備份與計畫後才執行 apply → verify 和 `Category=Live3P&WP=FSStructure`，舊結構唯讀 3/3 不代替這次結案。

### 2026-11-29 18:40 Asia/Taipei (UTC+08:00) 三組織結構專用實機驗收與結案

**結果：完成（縮減）。** 依 2026-11-29 18:00 決策及 02A §12，縮減僅限畫面，不延後結構，不拿唯讀診斷冒充匯入或發布驗收。

- 從獨立已核定清冊副本只拿掉 views，重新產生三份計畫，不重用任何舊計畫。三組織皆零結構操作、零待索引、無 UI；兩個非教會測試組織仍無教會專屬表，既有擁有權不變。計畫收據 SHA-256 `03C4F5B2A773EB4421A366F4C5A2716510CD8E96D40BAA55D7FDAE4FA7DADD0E`。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，審查 SHA-256 `61483A55979D4223B015FFE294493E03C5CFC660C785F982A876743C73CA1659`。
- 備份曾通過 CHECKSUM／VERIFYONLY。本輪 D365APP01 身分驗證後唯讀重算三份備份的大小與 SHA，皆與原證據相符，SHA-256 `DEA34DDA1FAA69166583280C485A8B380F2F2A7C5DE26A4D9AD169BE022946DD`。持 `test-env-d365.lock` 逐案執行 **goodshepherd20 0／0、construction 0／0、association 0／0**（apply／verify exit code），各組織都走既有讀回和正式計畫守門；零操作計畫未新增結構或發布任何 UI。三組織與鎖釋放之完整收據 SHA-256 `AD33E0C27287D04B7B1949EAB3DB2095C63BA17B08A5C8388226CFBCC5484270`。
- 重新執行全方案的 `Category=Live3P&WP=FSStructure`，**3/3 通過，零失敗／略過**，完成窗口 2026-11-29 18:39 Asia/Taipei (UTC+08:00)。第一窗口三組織 apply／verify 都完成後，發現線 B 的 F8 測試更新入整合，按守門停止於 Live3P 啟動前、釋鎖，未重送套用。重基線至 `d4119c499`，核對 FS 結構清冊、CLI 和驗收程式完全未變，再取得 D365 鎖跑唯讀驗收，續跑收據 SHA-256 `23B312CEB6723D857D5B29AD89841E60FE996AFB10662A4E65129658FF779CAF`。逐組織核對正式組織 ID、核定結構指紋、已發布結構零差異與索引 Active、兩非教會組織隔離；正式舊組織只對照離線清冊，沒有連線。實機 log SHA-256 `1DE9DB4B756EC90A06EA5ED90A345CFF5F215B39FE0108810D91C1AC309EAC89`。
- 畫面保留現況、不刪除任何已建 UI。既有平台檢視正式 ID：goodshepherd20 `07afd0c0-09eb-f111-8ccf-00155d007916`、construction `40684fa5-3eeb-f111-8ccf-00155d007916`、association `c6e2003c-86eb-f111-8ccf-00155d007916`（原 ledger SHA 分別 `EB50A5CEBB639CB6F4C8BD64E83F3F9BE42258A32782A2D2388EB871C43FC1D1`、`EB56036BE95DA27212E93B6E804C9E9DEF118DB8DE36A2B0ECE42DFB93D62332`、`726C1BFBA88310FF6751A6F7515B4C68159FAE5232D42A495D3D6596629EBC1F`）。本輪未做 UI apply、未重送匯入，保留 construction 原未發布差異。檢視、按實體發布、元件 ID／紀錄、UI export/import 和重複檢視辨識，延到 G1 第一週。原 WP=FS 畫面驗收不列為通過。
- 本線合併差異只有文件與進度資料，程式內容等於已整合 `d4119c499` 的程式內容。依 02A §10.3 沿用同程式內容的 11,003/11,003（30 回合零失敗／略過；建置 SHA-256 `895D53D220A085CCF1216A80D7BA3F57731ACEA5C6F105E8FBF755DDF948F21B`，一般測試 SHA-256 `F758822868D1C550E1D7481DE3A2298B34858E75710480A3702D593DF3E25AE9`）；另重跑最終文件、編碼及進度守門。手機驗收不屬 FS，依 M1 規劃；下一步 F3 實機。
