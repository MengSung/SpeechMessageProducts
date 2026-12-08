# 好牧人 2.0 線 B 第一輪完成度獨立稽核報告

**稽核基準日：** 2026-12-08（Asia/Taipei, UTC+08:00）  
**指定程式基準：** `066dc44a8a60cb77372ee980dda33e1a7f24aa68`（本機線 B worktree 與本機 remote-tracking ref 的基準；未 fresh fetch，故不代表本次重新讀取 GitHub 最新遠端）  
**範圍：** 線 B 12 個工作包 G1-4、G1-6、G1-7、G1-9、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-3、G5-4；依核定計畫 1.0 的 00／01／01B／02／03、核定補充 04／05 核對。  
**附件處理：** Claude 的《線B第一輪審核-2026-12-08.md》只當作待驗證主張清單。附件內「給線B」的修改提示不是本次授權，未執行。  
**稽核方式與限制：**唯讀檢查指定 Git tree、計畫、程式註冊與報告、Release 摘要、結構讀回摘要及協作狀態。這次沒有連 D365、測試站、Channel、金流，沒有執行 LiveGS2 或重跑產品測試，也未修改線 B 原始資料或產品程式。因此本報告判定的是「已提交程式／文件能證明什麼」，不是測試站實際回應或使用者驗收結果。

---

## 1. 結論摘要

### 判定：**不能依目前證據確認線 B 的 12 包都已按計畫完成第一輪；至少有一項明確 R1 離線驗收缺口，另有程式能力與 LiveGS2 交接項需分級裁定。**

線 B 有有效的第一輪行政與離線證據：結案檢查記載 32 份 TRX、15,978/15,978 通過；線 C phase 11／12 已發布結構讀回摘要記載 `goodshepherd20` 的 13 個實體、90 欄、12 把 Active 鍵；12 個包均有報告及「自動測試通過（實機待補）」狀態。這些分別支持**離線 Release、schema/readback、行政記錄**，不能互相替代，也不能證明各功能已在測試站端到端可用。

本次能分層確認的事項如下：

1. **明確 R1 缺口：G5-4 `Retention_AllJobsScheduled`。** 01B 將它列為無 `LiveGS2` 標記的離線驗收，G5-4 報告寫「仍待驗收」，在目標版本測試程式未找到該案例；R2-B-037 維運交件不是這項離線測試的替代品。
2. **G1-7 明確第一輪產品工作未證明完整，D365 LiveGS2 依前置分流。** 01B 明列正式邀請碼服務、註冊／候選比對／代註冊／綁定守門、審核流程及非 Live 離線驗收；目前靜態 repo 只見記憶體邀請服務與部分 D365 草稿／管理員邀請 helper，未找到完整產品路徑及正式審核 stores。這是第一輪產品實作／離線驗收缺口，不能因 adapter 時點有疑義而一概改列第二輪。兩個具名 D365 案例未找到 C# LiveGS2 執行方法；Python 合成讀回驗證器與線 C 交接文件不是 D365 Live 回執。R2-B-017 記載前置到位後仍於第一輪自辦：線 C 協助結構、部署前置、底層讀回與回收程序核對；線 B 負責正式產品入口／同交易產品路徑、資料 owner 與同 Channel 換宮格，兩案由 B/C 協作。手機實際綁定及使用者判定可留 R2。
3. **明確 01B 落點且需與外部 E0 分開：G4-5。** `InvoiceIssueHandler`／`InvoiceStatusWriter` 的 Core 流程存在；但目前靜態 repo 未找到正式 authority／ledger／status adapters 或 `IBillingEvents.PublishPaidAsync` 至 handler 的 Web Host publish adapter。01B 明列 `AddLaneB` 承接已付款事件並註冊既有服務，這些可先以合成事件驗證，屬 R1 程式工作；E0、測試字軌及財政部測試平台實發可依具名前置列 R2。正式平台端點無論 `Enabled` 如何都會 fail closed。
4. **G2-1、G2-3、G2-4、G3-1、G3-3 須按 01B 列明工作逐項稽核。** 01B 明列各包的 Core／Web 功能、Host 註冊與離線驗收；05 §2 只允許帶 `LiveGS2` 標記的實機項目寫「實機待補」，並不免除明列的程式工作或非 Live 驗收。repo 缺正式 adapter、依賴缺席時不註冊或特定 endpoint fail closed，支持「程式能力尚未證實接通」，但不等於測試站已停用／回 503，也不能僅憑 adapter 缺席把整包移至 R2。逐包對照 01B Create／驗收列及 05 §5 自辦條件；只有具名外部前置阻擋的特定實機步驟才列 R2。
5. **可留 R2 的明確項目：** 手機、需真實 LINE userId、使用者判定／批核、外審、維運／廠商交件及 E0；G1-9 六項 T01 最終證據也依 04 §4／05 §2 可先以「自動測試通過（實機待補）」結案。測試環境中 Codex 自己做得到的 LiveGS2，依 05 §5 應逐項先做；有具名外部前置才延期。

### 建議給使用者

**建議繼續補齊線 B 第一輪，不要把整線或所有可自辦項目先移入第二輪。** 優先補明確 R1 的 G5-4 `Retention_AllJobsScheduled` 離線驗收、G1-7 01B 明列的邀請／註冊審核產品路徑與離線驗收，以及 G4-5 `AddLaneB`／`IBillingEvents` Host 接線；並依 05 §5 盤點、完成負責線可在測試環境自行做的 LiveGS2。G2-1／G2-3／G2-4／G3-1／G3-3 應逐包核對 01B 列明的程式與離線驗收，不能把它們因缺 adapter 全面延期，也不能未經計畫對照便把每一個正式 adapter 都判為獨立 R1 項目。僅將有具名手機、使用者、真實 LINE 主體、維運／廠商或 E0 前置的特定實機步驟留在 R2，逐項寫清前置及完成條件。Claude 複核可與第一輪補齊規劃並行，不必等第二輪才處理已明確的 R1。

這個建議不等於現在立刻執行程式修改或連線環境；本報告沒有做任何外部操作。後續操作先確認乾淨的線 B 隔離工作樹與共用鎖，不要在有線 A 既存修改的整合工作樹上快轉或覆寫。
## 2. 判讀規則：核定 05 的第一輪與第二輪界線

05 §1–2 沒有縮減 34 包的產品範圍或替換各包驗收條件。第一輪仍須通過離線驗收、必要 D365 結構讀回、A/B 隔離與 02 §4 守門；LiveGS2 可在「已通過」或「寫明實機待補」兩者擇一。05 §5 同時列出可在測試環境中由 Codex 自辦的動作，包括依程序部署測試站、只新增結構並讀回、F12 測試教會建立與精確清理、測試 Channel 測試帳號操作；這些不能只因標為實機就自動轉 R2。05 §7.5 也明定等待別線介面時應先使用假實作完成本線工作，不能停住。

因此本報告用以下判準，並把「程式能力缺口」與「核定上是否必須在第一輪交付」分開：

- **明確 R1 必補：** 01B 明列的離線測試缺失（例如 G5-4 retention）；01B 明列為本包必做且不依賴外部條件的程式落點（例如 G4-5 AddLaneB 事件接線）。
- **可列 R2：** 05 明許的手機、需真實 LINE userId、需使用者回覆／批核、外部審查、維運／廠商前置或 E0 等項目，且報告寫清缺少什麼、取得後的完成條件。
- **待裁定：** 某些包的 01B 先要求介面與記憶體假實作，05 §2 又容許 LiveGS2 待補；若該功能缺正式 adapter，須由 Claude／使用者對照 01B「做什麼」判斷它是 R1 未完成，還是依 05 延後的實機能力，不能預先用任一模型的看法取代核定者。
- **不能混為一談：**「schema/metadata 已發布」不等於「feature data adapter 已寫」；「Core 有 class」不等於「Host 已註冊」；「離線測試通過」不等於「LiveGS2 成功」；但「正式 adapter 未寫」是否屬 R1 必補須看 01B 對該包的明列落點與 05 完成定義，不能只憑這四者區分。

---

## 3. 證據總覽及其限制

### 3.1 離線 Release

`wp-reports/GS2-B-R1-第一輪結案檢查.md` 記載 2026-12-08 09:58 的 Release 結果為 32 份 TRX、15,978/15,978 通過、0 失敗／錯誤／略過，摘要 SHA-256：`D7915B7042C1F808F7797577AC92E76742F73E1BE98952513B019C7A698AA156`。原始 `filter.txt` 排除 `P7Live`、`P8Live`、`PaymentsLive`、`SqlIntegration`、`Live3P`、`LiveEI`、`LiveGS2`；因此這是核定範圍下的離線 Release 證據，不是包含所有 Live／SQL integration 類別的全測試結果，也**不證明任何列為 LiveGS2 的功能已在 D365／測試 Channel 上成功**。目標 C# 測試中的 WP trait 掃描只找到 G1-4／G1-7 類別；G1-7 的兩個具名 Live 案例雖出現在 Python 合成讀回驗證器（`test_verify_gs2_invite_readback.py`），不代表已經連 D365 實跑。

### 3.2 D365 已發布結構讀回

結案檢查引用線 C phase 11／12 的讀回摘要，SHA-256：`D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03`。摘要範圍為 `goodshepherd20` 中 G3-1 三表、G3-3 九表、G4-5 一表，合計 13 個實體、90 欄與 12 把 Active 鍵。這能支持「指定 metadata／schema 已發布並依原清冊對帳」，**不能證明行事曆事件、排班、發票等功能資料寫入、權限、外掛行為、跨教會隔離或端到端流程已通過**。本次未連 D365 重做讀回。

另有時間欄位疑義：JSON `lane-ab-phase11-12-named-readback.json` 的 `comparedAt` 為 `2026-12-08T01:44:03.450824+08:00`；`wp-reports/GS2-G3-1-教會行事曆.md` 與 `wp-reports/GS2-G3-3-服事排班.md` 的 12/08 結案記錄卻寫「01:44 UTC（09:44 Asia/Taipei）」。兩者相差 8 小時。需由原始回執 owner 核對究竟是 JSON offset 或報告時區標示錯誤；這是文件時間勘誤，不推翻結構內容與 hash，但修正前不可把報告換算時間當作已驗證的事件時間。

### 3.3 工作包／第二輪行政紀錄

指定版本的結案檢查、90 清冊與進度資料把 12 包列為 `自動測試通過（實機待補）`；這符合 05 的狀態字面，但若包內仍缺第一輪必做的正式 adapter、Host 接線或離線測試，狀態就不能單獨證明其內容完整。R2 清冊 39 筆包含手機、外審、暫定批核、維運／廠商交件等合理延後項，也混有至少幾個尚未做完的 R1 工作。`R2-B-017` 對 G1-7 兩項測試更明寫「取得前置後仍先於第一輪自辦」。

### 3.4 工作樹與來源版本

目前共用整合工作樹 HEAD 為 `ba6acbf7f213487d5ad514089b3a0f4f563de7d5`，比本機 `origin/1.0.2.0.ImpletementGoodShepherd2.0.worktree` 的指定基準 `066dc44a8a60cb77372ee980dda33e1a7f24aa68` 落後 12 筆。這 12 筆的 `.cs`／`.csproj` 差異為空，差異主要在報告、任務及進度紀錄；**沒有 fresh fetch，不能宣稱它就是當下 GitHub 遠端的最新 SHA**。共用工作樹有線 A 未提交檔案，稽核未碰觸。進入後續修復前須先確認實際工作分支、同步基準及共用鎖；不要在這個有既存修改的整合工作樹直接快轉、reset、stash 或清理。另須區分「指定 SHA 的計畫清冊狀態」與「當前工作樹磁碟快照」：Claude 複核時若檢查 90 清冊，應先核對指定 SHA，勿把另一工作樹中 G3-1/G3-3/G4-5 的進行中狀態套用到指定版；指定 SHA 之線 B 12 包記載均為 `自動測試通過（實機待補）`，仍不替代逐包內容驗證。

---

## 4. 逐工作包稽核

| 工作包 | 已證明／做出的部分 | 仍未證明或可見缺口 | 第一輪／第二輪判定 |
|---|---|---|---|
| **G1-4 租戶宮格與 QR** | 已有 D365／LINE 宮格相關資料流程與多輪離線 Release 證據。 | 01B 要求 T01 容量探測與單教會整組建立、讀回及清理。結案文件仍列 T01、手機、站內 SQL 權限／維運交件待補；LiveGS2 在 Release 中被排除，沒有本次獨立實機證據。 | 程式部分可視為完成度較高；如原站 SQL 權限或必要鎖確未交付，該具名 LiveGS2 可依外部維運前置留 R2。必須保留明確缺件與回執要求，不能說 T01 已通過。 |
| **G1-6 教會設定與權限** | 有 D365 設定、牧養、角色及多項合成／隔離測試的交付紀錄。 | 結案紀錄仍列 T01 設定／牧養／Logo／角色、平台 SQL 權限、部分接手者交易讀回與找回核定待補。 | 本次未發現與 G2/G3 同等的整包缺 adapter 反證；實際未完成的 T01／維運權限可列 R2，但需逐項對 01B 留證，不得以 Release 取代。 |
| **G1-7 會友註冊與綁定** | 有 `D365RegistrationDraftStore` 草稿資料層與 `D365AdminInviteConsumption` 管理員邀請 helper，另有部分離線實作／測試。 | 01B 明列 `InviteCodeService`、`InviteLockout`、註冊／候選比對／代註冊／綁定守門、`DraftPurgeJob`、唯一兌換入口、註冊審核流程及非 Live 離線驗收；指定程式基準未證明整體路徑完整，`IInviteCodeService` 僅找到記憶體實作，正式審核 stores 未找到。兩個 D365 LiveGS2 方法亦未找到執行證據。`Draft_Expired_Marked` 覆蓋 C-050「標記而不刪除」，但 01B 仍列 `Draft_Expired_Removed`；05 §1.2 又要求驗收名稱不變，應列為核定決策與原計畫驗收文字不一致，待計畫 owner 同步，不能只以改名視為已符合原測試契約。 | **R1：補 01B 明列產品路徑與非 Live 驗收。LiveGS2：前置可用時由線 B／C 第一輪協作執行，只有具名外部前置未到才列 R2。** 手機 A/B 綁定與使用者回覆列 R2。 |
| **G1-9 佈告欄與通知** | 已有相當多的 D365 讀取／公告草稿與交易流程、離線測試及對象範圍檢查紀錄。 | 04 §4 的六項 T01 證據仍是完成該包最終驗收條件；結案文件將其保留第二輪，且 05 §2 明確允許 G1-9 首輪以「自動測試通過（實機待補）」結案，未完成前不得標成「完成」。 | **R2 延後合理，狀態需保留未完成實機。** 外審也可列 R2。不可把其六項證據說成已通過，也不應因此要求本次立即手機驗收。 |
| **G2-1 主日與小組出席** | Core 有週鍵、去重、Reply、代登／代禱業務邏輯與合成測試；有 `D365AttendanceWeeklyStore` 的查詢／SDK 候選工作。 | 目前只找到介面先行假實作 `InMemoryAttendanceStore`，未找到正式 D365 writer／Host 註冊；`IPrayerSubmissionWriter` 與 `IDailyProxyAttendance` 未找到正式產品實作。`D365AttendanceWeeklyStore.Plan` 只建立未提交的 SDK request candidate，不是 writer。組合根依賴條件註冊；指定 repo 的缺依賴分支可使特定路徑回 503，但未證明當前測試站如此。種子與 LiveGS2 10 筆（含 2 筆重複）沒有實機回執。 | **R1：01B 明列的服務、端點及非 Live 離線驗收須完成／通過；缺正式資料路徑使目前端到端能力未證實。LiveGS2：依 05 §5 先做測試環境自辦部分，只有具名且未到的前置才逐項列 R2。** 不得把離線工作整包延後，也不得把缺 writer 說成測試站已停用。 |
| **G2-3 關懷預警** | Core 有關懷規則與部分離線測試；報告列有週回報、同交易投遞等正式路徑待補。 | `ICareDetectionSource`、`ICareTaskTransactions`、`ICareDispatchAuthority`、`ICareOperations` 未找到正式實作；組合根依賴條件註冊偵測／派送，特定依賴缺席時不啟用或 endpoint 回 503，但未證明部署站設定。`CareEscalationJob`／`CareAutoCloseHandler` 未見 Web Host 接線。 | **R1：完成 01B 明列的 Core／Web 工作與非 Live 驗收；目前正式資料路徑未證實接通。LiveGS2：依 05 §5 先做測試環境可自辦部分（含假時鐘／測試教會），只有具名外部前置未到才留 R2。** 手機驗收可另列 R2。 |
| **G2-4 生日與紀念日祝福** | Core 有排程、年度內容及額度等離線邏輯。 | 正式 `IGreetingPlanAuthority`、`IGreetingAuthority`、`IGreetingCapStore`、`IGreetingDelivery` 實作未找到；`GreetingHosting.Add` 在依賴缺席時不註冊工作。實際角色／同意、同 Channel 發送、正式額度及讀回未有證據。 | **R1：完成 01B 明列的 Planner／Job／Hosting 與非 Live 離線驗收；正式 authority／delivery 未接通使 LiveGS2 未證實。LiveGS2：測試帳號可自辦部分依 05 §5 先做；僅真實 LINE userId／手機或具名外部前置不足的步驟留 R2。** |
| **G3-1 教會行事曆** | Core 有月／週彙整、提醒與取消通知等部分邏輯；phase 11／12 結構讀回已補齊 3 表。 | 正式 `ICalendarViewerAuthority`／`ICalendarReadAuthority` 實作未找到；目前只找到介面先行假實作 `InMemoryCalendarStore`，未找到正式 writer／Host 註冊。Calendar Service 依 viewer/read authority 註冊，缺依賴時特定讀取路徑 fail closed；提醒／停課通知未見 Host 排程接線。結構讀回不等於事件寫入及提醒讀回。 | **R1：完成 01B 明列的 CalendarService、endpoint、提醒／通知工作及非 Live 驗收；正式 reader/writer 尚未證實。LiveGS2：依 05 §5 先盤點並做測試教會、假時鐘及讀回等自辦部分；只有具名外部前置未到才留 R2。** 不得把 schema readback 當功能實機通過。 |
| **G3-3 服事排班** | 有三順位、候選、衝突、催覆與摘要等 Core 離線邏輯；phase 11／12 結構讀回已補齊 9 表。 | 正式 `IServiceSlotStore`、`IServiceInvitationReplyAuthority`、`IServiceInvitationReplySender`、`IServiceAdministrationAuthority` 未找到產品實作。組合根依賴缺席時不註冊 invitation postback；管理端點在 authority 缺席時回 503。Core seed／reminder／summary helpers 未見 Host 對接。 | **R1：完成 01B 明列的種子／Planner／Invitation／Reminder／Summary／Host 工作與非 Live 驗收；正式資料路徑尚未證實接通。LiveGS2：測試教會班表與模擬流程依 05 §5 先做可自辦部分，只有具名外部前置未到才留 R2。** 手機接受另列 R2。 |
| **G4-5 電子發票** | `InvoiceIssueHandler`／`InvoiceStatusWriter` Core 流程存在；`InvoiceHosting` 對配置端點及依賴有條件註冊，正式財政部 URI fail closed。 | 未找到正式 `IBillingInvoiceAuthority`、`IBillingInvoiceLedger`、`IBillingInvoiceStatusStore` adapters，也未找到 Web Host 對 `IBillingEvents.PublishPaidAsync` 的正式 publish adapter。這不等於 Core handler/writer 不存在。端點檢查早於 `Enabled`：正式 URI 無論開關都啟動拒絕；安全測試 URI 下 `Enabled=false` 不註冊，`Enabled=true` 且缺設定／權威依賴時啟動拒絕。`Invoice_IssuedOnTestPlatform` 無可用回執。 | **R1/R2 分拆。** 01B 明列 `AddLaneB` 承接線 A `IBillingEvents` 已付款事件並註冊既有發票服務；缺少事件到 handler 的 Host 接線屬 R1，可先用假扣款事件和合成依賴驗證。Core retry／未知結果先查／正式端點拒絕等離線驗收亦屬 R1。E0、測試字軌及財政部測試平台實發在具名前置不足時可列 R2；不能因此延期可離線完成項目。 |
| **G5-3 手冊** | `wp-reports/GS2-G5-3-手冊.md` 記載三份 Markdown／DOCX 共 14 頁已匯出並逐頁核對，文件／方案／進度守門通過。 | 使用者核可與 M6 實際操作確認尚未取得。 | **R2 延後合理。** 依 05 第二輪統一取得使用者判定；未核可前不可標成最終完成。 |
| **G5-4 Pilot 營運準備** | Ready 來源過濾與 Busy 重試有自動／腳本測試；營運監控文件已盤點部分項目。 | `Retention_AllJobsScheduled` 是 01B 未標 `LiveGS2` 的離線驗收，報告仍記「待驗收」，指定 tree 搜尋亦未找到同名測試；這證明驗收尚未證成，不代表所有 retention 排程均不存在。R2-B-037 維運交件不能取代此驗收。`Ops_DisableAndCleanup_Within1Hour_NoImpactOthers` 明標 `LiveGS2`，未找到執行回執；05 §5.4 列 F12 測試教會建立、保留、確認、精確清理與測試 Channel 操作為可自辦動作。 | **明確 R1 acceptance gap：**補 `Retention_AllJobsScheduled` 測試與結果。另依 05 §5.4 先確認並執行可自辦的測試環境停用／清理；只有具名且確實未到的站點、權限或測試主體前置才能逐項留 R2。正式監控系統設定依 01B 排除；維運交件可按實際外部需求列 R2。 |

---

## 5. Claude 初審主張逐項修正

| 初審主張 | 本次判斷 | 修正後應採用的精確說法 |
|---|---|---|
| G2-1、G2-3、G2-4、G3-1、G3-3、G4-5 與 G1-7 兩條路徑缺正式資料層 | **核心成立**，但要區分各介面及部分已有的低階 helper／Core 流程。 | 「指定版本 repo 靜態掃描未找到若干正式 adapter／Host 接線；有些服務因此在應用程式組合根中不會註冊。這證明程式庫內的功能資料路徑未完成，不證明當前外部部署一定回 503；該缺口的 R1/R2 時點依 01B 與 05 逐包裁定。」 |
| 測試站這些功能「一定都不能用，端點都回 503」 | **過度推論**。靜態程式分支可證缺依賴時部分 endpoints 回 503／jobs 不註冊；本次沒有部署組態或站點執行證據。邀請 handler 未註冊不必然等於該 URL 回 503。 | 「repo 中可見缺依賴時回 503 或不註冊的條件式路徑；是否實際發生於當前測試站，須以部署組態及 LiveGS2 回執確認。」 |
| G1-7 完全沒有 D365 實作 | **不成立／需限縮**。存在 `D365RegistrationDraftStore` 與管理員邀請消耗 helper。 | 「G1-7 已有草稿／管理邀請的 D365 helper，但缺邀請兌換正式 service 及註冊審核 decision/selection authorities。」 |
| G4-5 一開就無條件啟動失敗 | **不成立**。 | 「端點檢查早於 `Enabled`：正式財政部 URI 無論開關都啟動拒絕；安全測試 URI 下 `Enabled=false` 不註冊，`Enabled=true` 且欠 E0／測試字軌／權威依賴才額外拒絕。」 |
| 32 TRX／15,978 全過就是全線實機可用 | **不成立**。Release filter 排除 `LiveGS2`。 | 「完整離線 Release 通過；不包含任何 LiveGS2 通過結論。」 |
| 13 表／90 欄／12 鍵讀回表示功能資料已完成 | **不成立**。 | 「只證明指定 schema／metadata 已發布並對帳，不證明 feature data adapter、資料寫入、排程或權限流程。」 |
| G1-4/G1-6/G1-9 完全沒有問題 | **需限縮**。有相對成熟的程式／離線證據，但各自仍有 T01、SQL／維運、G1-9 六項最終證據等明列項目。 | 「不見本文所述那一組整包 adapter 缺口，但不能說實機驗收完成；按 04／05 保留清楚的第二輪缺項。」 |
| 所有 R2-B-017、019、020、023、026、029、031、034 都是錯列，必須全部移回 R1 | **一概而論不成立**。每列混有可離線先做的程式工作與合法外部實機／手機／E0 證據。 | 「明確離線缺測與 01B 明列且可自辦的工作按 R1 補；adapter／Host 接線是否 R1 需先依核定文字逐包裁定；真正需手機、真實主體、維運、外部或 E0 的驗收可留 R2。G1-7 R2-B-017 自承取得前置後仍先於第一輪自辦，但需線 C／線 B 共同交付。」 |
| 缺少 LiveGS2 就能全部等第二輪 | **不符合 05 §5**。 | 「逐項查是否為測試環境內 Codex 可自辦；可做者先做，只有具名外部條件可延後。」 |
| `Draft_Expired_Removed` 是漏測 | **不能僅憑名稱差異下結論**。 | 指定 01B 仍列 `Draft_Expired_Removed`，現有測試為 `Draft_Expired_Marked`，且報告稱 C-050 核定為「標記過期、不刪除」；05 §1.2 要求測試名稱不變。請核對 C-050 是否正式改變驗收契約，並由計畫 owner 同步；確認前應記錄為契約差異，不應直接說已漏測或已完全符合。 |

---

## 6. 第一輪待補與可留第二輪清單

### 6.1 第一輪優先補齊（建議按依賴分批）

1. **完成明列 R1 產品與離線驗收：** G5-4 `Retention_AllJobsScheduled`、G1-7 01B 明列的邀請／註冊審核路徑及非 Live 測試、G4-5 的 Core／Host 事件接線與非 Live 測試，以及其餘各包 01B 明列程式和非 Live 驗收，均不能因「實機待補」而整包搬至 R2。先確認報告列出的缺項是否已在指定 SHA 有等價實作／測試；未證明者列為 R1 未完成。
2. **逐項執行負責線可自辦的 LiveGS2：** 05 §5 列出測試站、F12 測試教會、測試 Channel 與已綁定測試帳號等可自辦項。G1-7 兩項具名案例依 R2-B-017 在前置到位後仍需第一輪完成；線 C 協助結構／部署前置、底層讀回與回收程序核對，線 B 負責產品入口、同交易路徑、資料 owner 與同 Channel 換宮格，兩案 B/C 共管。G5-4 F12 停用清理亦先盤點並執行可自辦部分。僅具名且確實未到的站點、權限或測試主體前置可拆列 R2。
3. **區分正式 adapter 缺口與整包時程：** repo 缺正式 adapter 證明程式能力未接通，但不自動代表每個 adapter 都是獨立 R1 測試項；按 01B Create／驗收與實際可否完成該包 LiveGS2 判斷。不能把缺正式資料路徑寫成已完成，也不能把 01B 明列的離線工作延後。新 adapter 須遵守伺服器端授權、同交易冪等、競爭控制、未知結果不重送、精確清理與跨教會隔離契約。
4. **重跑適用守門與更新記錄：** 程式有變更時按 02 §4 重跑相應守門及全方案 Release；LiveGS2 必須另有明確結果，不能由 Release 離線數量推算。同步更新 90、進度檔、lane-B 即時狀態、第二輪清冊及各包報告；保留「已做／待補」及每項日期時間與時區。
5. **版本安全：** 先確認目前 `gs2/lane-b` 隔離工作樹、整合分支最新遠端與共用鎖；此整合工作樹現有線 A 未提交內容不得覆蓋。未 fresh fetch 前，不應把 `066dc44a8` 稱為遠端目前最新。

### 6.2 可合理保留第二輪

- G1-4/G1-6 明確依賴的原站 SQL 權限、T01／運維鎖或維護窗口（取得後按清冊完成讀回）。
- G1-9 依 04 §4 尚待的六項 T01 最終證據，以及手機、外審。05 明許第一輪先以 `自動測試通過（實機待補）` 結案。
- G1-7 手機 A/B 綁定及使用者回覆列 R2。兩項 D365 LiveGS2 由線 C 協助結構／部署前置、底層讀回與回收程序核對；線 B 負責正式產品入口、同交易產品路徑、資料 owner 與同 Channel 換宮格。依 R2-B-017，前置可用時仍須第一輪 B/C 協作完成，只有具名外部前置未到才逐項列 R2。
- 任何明確需要真實 LINE userId、手機操作、使用者判定、外部安全審查、維運／廠商交件或 E0 的步驟；逐列保留原缺件、完成條件與來源。
- G4-5 的 E0、測試字軌與 `Invoice_IssuedOnTestPlatform` 財政部測試平台回執；正式平台、正式字軌一律禁止。
- G5-3 使用者核可及 M6 實際操作確認；G5-4 正式維運／監控交付。兩者不能取代 G5-4 的 R1 離線保留測試。
- 外部雙模型審查：05 §2 允許未取得時記一次「第二輪補」，不可寫成已通過。

---

## 7. 狀態、報告及程式庫一致性問題

1. **lane-B 即時狀態矛盾：** 協作檔頁首（2026-12-08 10:57）寫「階段完成（第一輪）」，第 825–826 行供即時讀取區仍寫「進行中」。本次讀取時 `live-B.js` 的 mtime 與 `generatedAt` 約為 2026-12-08 12:07；頂層 `status` 仍含 `2026-12-07 13:55` 的「進行中」狀態，檔案其他歷程訊息亦含「階段完成（第一輪）」。因此可確定協作檔內有衝突與 live snapshot 未同步；在未解析頁面實際消費欄位前，不宣稱瀏覽器最後呈現值。由於本稽核認為有 R1 缺口，不能只把即時狀態改成 complete；應待第一輪缺口處理後統一狀態與歷程。
2. **R2 清冊標頭日期落後：** `第二輪待補-線B.md` 檔案 2026-12-08 有更新，但頁首仍寫「更新 2026-12-07 14:23 Asia/Taipei」。後續改動時依永久日期規則修正摘要時間，保留每筆原始事件時間。
3. **任務狀態過期：** G1-4 Trellis task `task.json` 仍是 `in_progress`、`completedAt` 為空，與結案清冊的狀態不一致。這是工作追蹤問題，不單獨證明功能缺失。
4. **WIP 提交格式：** 指定歷史中可查到多個工作包 `wip:` 提交。Claude 附件記 35 筆，本次本機 ref 掃描約 37 筆（範圍／起點定義可能造成計數差異）。這是流程與提交紀律警訊，不是本次判斷功能是否運作的決定性證據；不建議為此改寫已推送歷史，後續新提交依既定中文提交格式使用適當類型。
5. **C-050 與原計畫測試契約不一致：** 01B 第 70 行仍列 `Draft_Expired_Removed`；目前報告／測試使用 `Draft_Expired_Marked`，並稱依 C-050 採「標記過期、不刪除」。應由 Claude 核對 C-050 的核定效力及 05 §1.2「測試名稱不變」規則，列為待計畫 owner 同步的契約差異；在同步前不可只以新名稱測試宣稱原計畫驗收已完全符合，也不可反向宣稱一定漏測。

---

## 8. 雙模型分析及信心

本次依專案規定經 `docs/scripts/Start-CcgDualModelRun.ps1` 呼叫 CCG 自癒入口。Analyzer run `20261208-115209-line-b-first-round-audit-analysis-analyzer` 僅 Claude 有可用輸出；Gemini 兩次遇到 provider 403／503、無可用輸出。Reviewer run `20261208-120043-line-b-first-round-audit-report-review-reviewer` 也未完成雙模型（Gemini 兩次 503；Claude 有審查輸出）。兩個 `summary.json` 均不是 `dualModelComplete=true`；現有 reviewer 結果只作單一模型的補充挑錯，不宣稱雙模型審查完成。Analyzer summary 為 `degradedFallback=false`、`quotaBlocked=false`，因此**不是雙模型成功，也不是已核准的 quota 單模型降級結果**。事實判斷仍以指定版本程式、計畫、報告與已核對的外部證據為主。

| 判斷 | 信心 | 理由／限制 |
|---|---|---|
| Release 測試集合排除 LiveGS2；已發布讀回是 schema evidence | 高 | 有結案檢查與摘要／JSON 的 hash 及欄位可交叉核對；本次不重跑測試或 D365。 |
| G2-1/G2-3/G2-4/G3-1/G3-3 正式 adapter/Host 接線缺口 | 高（靜態 repo 範圍）；目前 LiveGS2 未證實 | 組合根、依賴介面、記憶體實作與 endpoint/job gate 相互印證；非 Live 的 01B 工作仍是 R1，LiveGS2 依 05 先做可自辦部分，僅具名阻擋可延期；不等於已驗證站點行為。 |
| G1-7 邀請/審核缺正式路徑但已有部分 D365 helper | 高 | 介面實作與註冊掃描、草稿 store／管理邀請 helper 可並列確認。 |
| G4-5 有 Core handler/writer 但缺正式依賴 adapter／事件 publish adapter | 高（靜態 repo 範圍） | `InvoiceHosting` 與契約／實作搜尋；E0／測試字軌則是外部待辦。 |
| G5-4 `Retention_AllJobsScheduled` 驗收未證成 | 中高 | 01B 將其列為非 LiveGS2 驗收，報告明列待驗收，指定 tree 搜尋未找到同名測試；仍需複核是否存在等價測試，不能擴大成宣稱 retention 排程不存在。 |
| 當前測試站是否真的回 503、資料庫是否存在未納入 repo 的外掛／服務、當前 GitHub 最新 SHA | 未證明 | 本次不連環境、不 fresh fetch；需正式回執或部署證據。 |

---

## 9. 送交 Claude 複核前的要點

請 Claude 依下一份獨立提示詞逐項反證本報告，尤其核對：

1. 05 §2／§5／§7.5 下，各包缺少 adapter 與自辦 LiveGS2 的 R1/R2 分界。
2. G4-5 的 Core `InvoiceIssueHandler`／`InvoiceStatusWriter`、`IBillingEvents.PublishPaidAsync` Host publish adapter 缺口與三個正式 adapter 的差異。
3. G5-4 retention 驗收未證成、C-050 行為／測試契約差異、G1-9 04 §4 特例是否理解正確。
4. 503 僅為程式在特定缺依賴組態下的行為，不能宣稱當前測試站已重現。
5. 讀回 JSON 時區、工作樹落後與狀態頁不一致等文件證據。

若 Claude 找到反證，請要求其提供精確檔案、提交、行號或原始回執；不得直接採用附件舊提示詞開始修程式。第一輪修復、測試站寫入及外部環境操作須另按現行核定流程和當次工作邊界執行。

---

**稽核交付限制：** 本文件是唯讀審核報告，不是程式修改指令、D365 變更授權或第二輪核定。所有缺口須先由使用者／負責線依正式流程確認，再拆成可驗收工作包。
---

## 10. 可追溯來源索引（指定提交 066dc44a8）

**第一輪時點解釋提醒：** `01_共同規格.md:126` 原文是「結構到位前先用清單常數與記憶體假資料層寫程式與測試，結構讀回通過後再跑 L3」；05 §1–2 保留工作包範圍與驗收條件，但將 LiveGS2 改為可「實機待補」。該組文字沒有逐字定義「正式 D365 adapter 的實作本身必須在哪一輪完成」。因此本報告把 adapter 缺席如實列為產品能力缺口，並將未明確屬於 01B 明列落點的 R1/R2 分類列為 Claude／使用者裁定項，而不把推論冒充核定結論。


### 10.1 核定計畫的功能範圍

下列 01B 段落的 Create／Modify 清單是本報告判斷缺少 adapter／接線屬產品範圍、而非只憑 05 §7.5 推論的依據：

| 工作包 | 01B 段落（本機計畫檔行範圍） |
|---|---|
| G1-4 | `01B_線B工作包.md:9–29` |
| G1-6 | `01B_線B工作包.md:31–52` |
| G1-7 | `01B_線B工作包.md:53–75` |
| G1-9 | `01B_線B工作包.md:76–95` |
| G2-1 | `01B_線B工作包.md:96–115` |
| G2-3 | `01B_線B工作包.md:117–136` |
| G2-4 | `01B_線B工作包.md:138–157` |
| G3-1 | `01B_線B工作包.md:159–177` |
| G3-3 | `01B_線B工作包.md:179–205` |
| G4-5 | `01B_線B工作包.md:207–224`（明列 `InvoiceIssueHandler`、`InvoiceStatusWriter` 及 `AddLaneB` 承接 `IBillingEvents` 的計畫用語「訂閱」；程式契約應按 `PublishPaidAsync` publish adapter 核對） |
| G5-3 | `01B_線B工作包.md:226–233` |
| G5-4 | `01B_線B工作包.md:235–251`；`Retention_AllJobsScheduled` 為第 248 行離線驗收，`Ops_DisableAndCleanup_Within1Hour_NoImpactOthers` 為第 249 行 LiveGS2 |

### 10.2 關鍵靜態程式證據

| 範圍 | 指定提交程式錨點 | 可支持的有限結論 |
|---|---|---|
| G1-7 邀請／審核 | `SpeechMessageProducts.GoodShepherd.Core/Invites/InMemoryInviteCodeService.cs:20`；`SpeechMessageProducts.GoodShepherd2.Web/LaneB/LaneBComposition.cs:231–233`；`SpeechMessageProducts.GoodShepherd2.Web/Members/RegisterEndpoints.cs:64–75,125–135,166–175,392,416` | 正式 service／decision／selection 缺席時有條件不註冊或 endpoint fail closed；不得據此宣稱當前測試站已實際回 503。另有 `D365RegistrationDraftStore.cs` 與 `D365AdminInviteConsumption.cs` helper。 |
| G1-7 線 C／B 分工 | `wp-reports/GS2-G1-7-會友註冊與綁定.md`「01B 具名實機案例交接」（約 2026-12-06 12:05 記錄）；`wp-reports/GS2-C-20261206-G17-G19-權威讀回交接.md:38,44`；`tools/GoodShepherd2Test/test_verify_gs2_invite_readback.py` 的 `fixture`／讀回測試 | Python 工具使用合成 manifest/receipt 驗證讀回投影，不是 D365 LiveGS2 執行。G1-7 報告明載線 C 負責 D365 具名落點、前置及底層讀回，線 B 負責產品入口與同 Channel 換宮格證據。 |
| G2-1 出席／代登 | `SpeechMessageProducts.GoodShepherd2.Core/CheckIn/IAttendanceQuery.cs:61`；`.../CheckIn/InMemoryAttendanceStore.cs:19`；`SpeechMessageProducts.GoodShepherd2.Web/Daily/D365AttendanceWeeklyStore.cs:64,85,94`；`.../LaneB/LaneBComposition.cs:109–135`；`.../Daily/DailyEndpoints.cs:140–175` | 目前正式 writer 只有記憶體實作；D365 `Plan` 產候選 request，不是執行 writer；組合根依依賴選擇註冊，代理服務缺席時特定路徑回 503。 |
| G2-3 關懷 | `SpeechMessageProducts.GoodShepherd2.Web/Care/CareDetectionHandler.cs:22`；`CareDispatchJob.cs:20`；`CareEndpoints.cs:24,102–113,148–157`；`SpeechMessageProducts.GoodShepherd.Core/CareTasks/CareTaskService.cs:228`；`.../LaneB/LaneBComposition.cs:460–500` | 註冊與 endpoint 對依賴有條件；僅證明 repo composition 路徑，不證明部署站行為。Core escalation/auto-close helpers 有邏輯，但 repo Host 未接線。 |
| G2-4 祝福 | `SpeechMessageProducts.GoodShepherd2.Web/Greeting/GreetingHosting.cs:36–51` | 權威／額度／派送依賴不齊時 hosting 提前 return；不是「程式必然啟動失敗」。 |
| G3-1 行事曆 | `SpeechMessageProducts.GoodShepherd2.Web/Calendar/CalendarEndpoints.cs:19,29–61`；`SpeechMessageProducts.GoodShepherd.Core/Calendar/InMemoryCalendarStore.cs:22` | 服務要求正式 viewer/read authority；已知 writer 實作為 memory store；缺依賴時特定讀取路徑 503。 |
| G3-3 服事 | `SpeechMessageProducts.GoodShepherd2.Web/LaneB/LaneBComposition.cs:504–512`；`.../Service/ServiceAdminEndpoints.cs:95–120` | Postback／管理路徑依賴 authority／store；缺席時不註冊或特定 endpoint 回 503。 |
| G4-5 發票 | `SpeechMessageProducts.GoodShepherd2.Web/Invoice/InvoiceHosting.cs:25–45`；`SpeechMessageProducts.GoodShepherd.Core/InvoiceBridge/InvoiceBridgeContracts.cs:87,143`；`.../InvoiceStatusWriter.cs:32,44`；`.../Billing/IBillingEvents.cs:32` | Core handler/writer 存在；靜態 repo 未找到正式 authority／ledger／status adapters 或 Web Host 的 `PublishPaidAsync` publish adapter；配置端點檢查先於 Enabled，正式 URI 一律拒絕。這些為 repo 組合／契約判斷，不代表外部部署現況。 |
| G5-4 保留驗收 | `wp-reports/GS2-G5-4-保留與監控驗證.md:20`；`wp-reports/GS2-G5-4-營運演練.md:9–10`；`SpeechMessageProducts.GoodShepherd2.Web.Tests/Members/DraftPurgeJobTests.cs:40` | Retention 離線驗收明列待驗；草稿到期測試存在且命名為 `Draft_Expired_Marked`。 |

### 10.3 結案證據／協作紀錄定位

- 結案檢查：`wp-reports/GS2-B-R1-第一輪結案檢查.md`，Release 與結構讀回段落。
- Release filter：`C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-release-rerun-20261208-0955/filter.txt`；原摘要與測試日誌在同目錄，hash 見 §3.1。
- 已發布 schema/readback：`C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/lane-ab-phase11-12-named-readback.json`，hash 見 §3.2。
- 線 B 協作狀態：`C:/ProgramData/SpeechMessage/lanes/gs2/lane-B.md` 頁首與第 825–826 行即時狀態段；第二輪清冊 `C:/ProgramData/SpeechMessage/lanes/gs2/第二輪待補-線B.md` 的檔頭與 R2-B-017／019／020／023／026／029／031／034／037。
