# 好牧人 2.0 線 B 第一輪完成度獨立稽核報告

**稽核基準日：** 2026-12-08（Asia/Taipei, UTC+08:00）  
**指定程式基準：** `066dc44a8a60cb77372ee980dda33e1a7f24aa68`（本報告所有靜態程式與計畫比對固定使用此 SHA；不代表當前 GitHub 遠端最新）<br>
**範圍：** 線 B 12 個工作包 G1-4、G1-6、G1-7、G1-9、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-3、G5-4；依核定計畫 1.0 的 00／01／01B／02／03、核定補充 04／05 核對。  
**附件處理：** Claude 的《線B第一輪審核-2026-12-08.md》只當作待驗證主張清單。附件內「給線B」的修改提示不是本次授權，未執行。  
**稽核方式與限制：**唯讀檢查指定 Git tree、計畫、程式註冊與報告、Release 摘要、結構讀回摘要及協作狀態。這次沒有連 D365、測試站、Channel、金流，沒有執行 LiveGS2 或重跑產品測試，也未修改線 B 原始資料或產品程式。因此本報告判定的是「已提交程式／文件能證明什麼」，不是測試站實際回應或使用者驗收結果。

**附件交接限制：** 2026-12-08 最後交付檢查時，指定的 OneDrive 桌面路徑無法重新開啟初審原檔；本報告對附件主張的整理沿用本次稽核先前已建立的逐項核對紀錄。Claude 複核時仍應直接讀取原附件；若其工作階段也無法存取，請使用者重新附上，不可依檔名猜測或宣稱已核對原文。

---

## 1. 結論摘要

### 判定：**不能依目前證據確認線 B 的 12 包都已按計畫完成第一輪；至少有一項明確 R1 離線驗收缺口，另有程式能力與 LiveGS2 交接項需分級裁定。**

線 B 有有效的第一輪行政與離線證據：結案檢查記載 32 份 TRX、15,978/15,978 通過；線 C phase 11／12 已發布結構讀回摘要記載 `goodshepherd20` 的 13 個實體、90 欄、12 把 Active 鍵；12 個包均有報告及「自動測試通過（實機待補）」狀態。這些分別支持**離線 Release、schema/readback、行政記錄**，不能互相替代，也不能證明各功能已在測試站端到端可用。

本次能分層確認的事項如下：

1. **明確 R1 缺口：G5-4 `Retention_AllJobsScheduled`。** 01B 將它列為無 `LiveGS2` 標記的離線驗收，G5-4 報告寫「仍待驗收」，在目標版本測試程式未找到該案例；R2-B-037 維運交件不是這項離線測試的替代品。
2. **G1-7 有明列產品類別缺口；具名離線測試多已存在但只證明 fake 路徑。** 01B 明列 `InviteCodeService`、`InviteLockout`、`ProxyRegistrationService`、`BoundMemberGuard` 等產品落點；目標程式基準未找到這些列名類別，正式邀請兌換／審核路徑也未證實接通。包報告另記 `IInviteWebhookScopeResolver` 未正式註冊，故產品 Host 的 `InviteRedeemTextHandler` 未接通。除 `Draft_Expired_Removed`／`Draft_Expired_Marked` 契約名稱差異外，01B 大多數離線具名測試在 C# 測試專案有同名方法，但它們使用記憶體假實作，不能替代缺少的 01B 產品落點。兩個具名 D365 LiveGS2 案例未找到 C# 執行方法；Python 合成讀回驗證器與線 C 交接文件不是 D365 Live 回執。R2-B-017 記載取得前置後仍先於第一輪自辦；目前交接明示正式兌換、同交易、真實主鍵、精確回收入口／原交易等前置未齊：線 C 協助結構、部署前置、底層讀回與回收程序核對，線 B 負責正式產品入口／同交易產品路徑、資料 owner 與同 Channel 換宮格，兩案由 B/C 共管。手機實際綁定與使用者判定可留 R2。
3. **G4-5 的 Host 事件整合缺口，預設屬 01B 落點，但有整包移 Pilot 例外。** `InvoiceIssueHandler`／`InvoiceStatusWriter` 的 Core 流程存在；靜態 repo 未找到正式 authority／ledger／status adapters，也未找到 `IBillingEvents.PublishPaidAsync` 的實作端或呼叫端。目標 SHA 的 `ChargeService` 只見 `transaction.StagePaidEvent(...)`；未見由 outbox 呼叫 `PublishPaidAsync` 的程式，也沒有證據可判定事件實際如何投遞或保留。01B 明列 `InvoiceHosting` 在 `AddLaneB` 承接 `IBillingEvents` 並註冊既有服務，但此處只能判斷產品整合路徑未證實，不能推論線 A outbox 的行為。預設應在第一輪以合成事件驗證；若 E0 未完成，只有依 00 §2 時間盒條件（第 5 條觸發可延後清單）及 01B 可延後清單第 1 項正式記錄決策時，才可將 G4-5 整包移至 Pilot；E0 未到本身不能默認已整包延期。未見該決策紀錄前，Host 整合與非 Live 驗收仍列 R1。E0、測試字軌及財政部測試平台實發可依具名前置分列 R2。此處不把 `IBillingEvents` 稱為 pub/sub subscriber。正式平台 URI 的設定守門見 §4 限定。
4. **G2-1 有一項具體的明列產品路徑接線缺口；其餘 G2-3/G2-4/G3-1/G3-3 的 adapter 缺席須和計畫要求分開。** 01B 的這五包具名非 Live 測試在目標 C# 測試專案均有同名方法，Release 摘要記載的離線集合通過；本報告沒有逐條重讀 assertion，也沒有重跑測試。G2-1 的 `/proxy-directory`／`/proxy` Web 路由以 `IDailyProxyAttendance` 解析服務，但目標 repo 未找到該介面的產品實作或 DI 註冊；Core `ProxyAttendanceService` 使用另一個 `IProxyAttendanceWriter`，未見二者接線。01B 把 `ProxyAttendanceEndpoints.cs` 列為預期落點，但目標 repo 的路由實際寫在 `DailyEndpoints.cs`；檔名差異本身不是缺口，未接上的 HTTP-to-Core 路徑才是具體 R1 缺口。G2-3／G2-4／G3-1／G3-3 未找到部分正式 adapter、條件式註冊或 authority，支持「repo 產品資料路徑／LiveGS2 尚未證實」；但 01B 沒有逐名列出這些 D365 adapter，不能只憑缺席判為明確 R1 違規。LiveGS2 須依 05 §5 先做負責線可自辦部分，只有具名且實際未到的前置才逐項留 R2；條件式 DI／503 分支不證明目前測試站實際停用或回 503。
5. **可留 R2 的明確項目：** 手機、需真實 LINE userId、使用者判定／批核、外審、維運／廠商交件及 E0；G1-9 僅 04 §4 列明的六項 T01 最終實機證據，依 05 §2 特例可先以「自動測試通過（實機待補）」結案，該包 01B 離線驗收仍須完成。G1-4/G1-6、G1-7、G2、G3 及 G5-4 的測試環境自辦 LiveGS2 不因標記本身自動轉 R2；先做可自辦部分，僅具名實際外部前置未到才逐項延期。

### 建議給使用者

**建議繼續補明確的第一輪缺口，並在同一輪先做負責線可自辦的實機步驟；不要把整線或所有可自辦項目移到第二輪。** 明確 R1 缺口至少有 G5-4 `Retention_AllJobsScheduled` 未驗收、G1-7 01B 明列產品類別／邀請 Host 路徑未證明，以及 G2-1 代理出席 Web 路由與 Core 服務未接線。G5-4 可用逐列表格核對每列「已排程」或「待清理」，排程由其擁有線提供；GS-D15 未核定不是延後理由。G1-7 多數具名離線測試已存在但只證明 fake 實作，C-050 的「到期標記、不刪除」行為已核定，仍需計畫 owner 將 01B 舊測試名稱同步；兩項 D365 LiveGS2 前置可用後由 B/C 按分工第一輪協作自辦，手機可留 R2。G4-5 `InvoiceHosting`／`IBillingEvents` 整合預設屬 R1，但 00 §2 時間盒觸發且按 01B 第 1 項寫下正式決策時可整包移 Pilot；`IBillingEvents.PublishPaidAsync` 的呼叫端與實作都未在指定 SHA 找到，不能推論線 A outbox 的實際送達或保留行為。G1-4/G1-6 T01、G2／G3 LiveGS2、G5-4 F12 停用清理都先依 05 §5 做負責線可自辦部分，具名未到的 SQL 權限／鎖／正式 Host／測試主體等前置才逐項列 R2。G2-3／G2-4／G3-1／G3-3 的具名非 Live 測試在目標測試專案均有同名方法、Release 摘要列離線測試通過，但本報告未逐項重審 assertions；正式 adapter 缺席是產品資料路徑／LiveGS2 未證實，不單獨作為違反明列 R1 的判定。Claude 複核可與第一輪缺口規劃並行。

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

`wp-reports/GS2-B-R1-第一輪結案檢查.md` 記載 2026-12-08 09:58 的 Release 結果為 32 份 TRX、15,978/15,978 通過、0 失敗／錯誤／略過，摘要 SHA-256：`D7915B7042C1F808F7797577AC92E76742F73E1BE98952513B019C7A698AA156`。證據 `summary.json` 的 `sourceCommit` 是 `0a39cbf5b376c9c4e0ae0e0dd4d7bca6e2d73e3b`，不是指定稽核基準 `066dc44a8a60cb77372ee980dda33e1a7f24aa68`；兩提交間 `.cs`／`.csproj` 差異為空，因此可支持相同 C# 程式的離線 Release，但不可寫成「在 066dc44a8 原提交直接執行」。原始 `filter.txt` 排除 `P7Live`、`P8Live`、`PaymentsLive`、`SqlIntegration`、`Live3P`、`LiveEI`、`LiveGS2`；故這是限定 filter 的離線 Release 證據，不是全測試結果，也**不證明任何 LiveGS2 功能已在 D365／測試 Channel 上成功**。G1-7 兩個具名 Live 案例的名稱出現在 Python 合成讀回驗證器與線 C 交接文件，但不代表 D365 Live 實跑。靜態 review 比對指出多數 01B 非 Live 測試名有同名方法；名稱存在不等於本報告重新驗證了所有斷言。

### 3.2 已發布結構讀回摘要（離線對帳）

結案檢查引用線 C phase 11／12 的 JSON 摘要，SHA-256：`D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03`。JSON `mode` 為 `OfflineReconciliationOfPublishedSdkReadbacks`：底層 phase 11／12 SDK verify 原始讀回分別為 2026-12-07 19:48 與 21:13（Asia/Taipei，UTC+08:00）；2026-12-08 01:44（+08:00）的 `comparedAt` 是離線對帳時間，不是當日重新連線 D365。對帳範圍為 `goodshepherd20` 中 G3-1 三表、G3-3 九表、G4-5 一表，合計 13 個實體、90 欄與 12 把 Active 鍵。這能支持「既有已發布 metadata／schema 回執經離線對帳與原清冊相符」，**不能證明行事曆事件、排班、發票等功能資料寫入、權限、外掛行為、跨教會隔離或端到端流程已通過**。本次未連 D365 重做讀回。

另有時間標示錯誤：JSON `comparedAt` 為 `2026-12-08T01:44:03.450824+08:00`，檔案修改時間亦約為同一台北時間；但 G3-1／G3-3 結案記錄把「01:44」標成 UTC 並換算成「09:44 Asia/Taipei」。現有證據較支持報告把台北時間誤標為 UTC；`comparedAt` 是離線對帳時間，不是新的 D365 連線時間。建議原始回執 owner 更正報告時區標示；此文件勘誤不推翻已發布結構摘要與 hash，也不可把離線對帳時間冒充底層 SDK 讀回時間。

### 3.3 工作包／第二輪行政紀錄

指定版本的結案檢查、90 清冊與進度資料把 12 包列為 `自動測試通過（實機待補）`；這符合 05 的狀態字面，但若包內仍缺第一輪必做的正式 adapter、Host 接線或離線測試，狀態就不能單獨證明其內容完整。R2 清冊 39 筆包含手機、外審、暫定批核、維運／廠商交件等合理延後項，也混有至少幾個尚未做完的 R1 工作。`R2-B-017` 對 G1-7 兩項測試更明寫「取得前置後仍先於第一輪自辦」。

### 3.4 工作樹與來源版本

本稽核指定的產品程式基準固定為 `066dc44a8a60cb77372ee980dda33e1a7f24aa68`。較早稽核快照曾記整合 HEAD `ba6acbf7f213487d5ad514089b3a0f4f563de7d5` 落後該基準 12 筆（**已過期快照，不代表最後核對狀態**）；至本報告最後核對時，本機 HEAD 與本機 remote-tracking ref 已為 `3c38d05ad094f2d980a116c1aeebf901b10c74fb`，比指定基準前進兩個提交，新增內容為稽核／文件任務記錄，`.cs`／`.csproj` 無差異。這些僅是本機既有 ref 的比較；本次未 fresh fetch，故不宣稱當下 GitHub 遠端最新。指定 SHA 的 90 清冊內線 B 12 包狀態皆為 `自動測試通過（實機待補）`；它是行政狀態，不替代逐包內容驗證。後續修復仍須確認實際分支、同步基準與共用鎖，不要在有線 A 未提交內容的整合工作樹直接快轉、reset、stash 或清理。

---

## 4. 逐工作包稽核

| 工作包 | 已證明／做出的部分 | 仍未證明或可見缺口 | 第一輪／第二輪判定 |
|---|---|---|---|
| **G1-4 租戶宮格與 QR** | 離線容量、宮格產製與版本等具名測試及 Release 證據在包報告／結案紀錄中有記載。 | 01B 的 `MenuLimit_Probe_T01` 與 `MenuBuild_OneTestChurch_T01_Readback` 為具名 LiveGS2；目前尚無兩項實機回執。結案／包報告具名原站有效 SQL 寫權限、正式 Host、停寫放行及同輪 D365／SQL／LINE 三鎖未到。 | 不因 LiveGS2 標記本身自動延後：`R2-B-001` 所列權限／三鎖／正式 Host／停寫前置未到時，兩項 T01 才可逐項留 R2；前置到位後依 05 §5 第一輪自辦。R2-B-002 的 T01 依賴前項解除；手機／外審可依核定分流。不能說 T01 已通過。 |
| **G1-6 教會設定與權限** | 離線設定、牧養、角色及 Logo 等功能與具名測試有包報告及 Release 證據。 | 01B 的 T01 設定／牧養／Logo／角色換版 LiveGS2 尚未有實機回執；R2-B-005／015 記載素材 SQL 身分／權限／鎖，以及營運找回權限、有效接手者等具名前置未到。 | T01 不因 LiveGS2 標記自動延後；具名維運／營運前置未到才逐項留 R2，前置到位後依 05 §5 第一輪自辦。手機及外審可按核定列 R2。不能以離線 Release 代替 T01。 |
| **G1-7 會友註冊與綁定** | 有 `D365RegistrationDraftStore` 草稿資料層與 `D365AdminInviteConsumption` 管理員邀請 helper，另有多數具名離線測試。 | 01B 明列 `InviteCodeService`、`InviteLockout`、註冊／候選比對／代註冊／綁定守門、`DraftPurgeJob`、唯一兌換入口、註冊審核流程及非 Live 離線驗收；指定程式基準未找到 4 個列名產品類別，`IInviteCodeService` 只有記憶體實作，`IInviteWebhookScopeResolver` 未正式註冊，正式審核 stores 未找到。多數測試名存在但以 fake 路徑驗證，兩個 D365 LiveGS2 方法未找到 C# 執行回執。C-050 已核定「到期標記、不刪除」，但測試改名 `Draft_Expired_Marked`，01B 仍列 `Draft_Expired_Removed`，05 §1.2 又要求名稱不變；屬核定行為與計畫測試名稱待同步，不可直接稱已漏測或完全符合原計畫。 | **R1：補 01B 明列但缺少的產品類別／邀請 Host 路徑；測試名稱存在不等於正式產品路徑驗收已完成。LiveGS2：前置可用時由線 B／C 第一輪協作執行，只有具名外部前置未到才逐項列 R2。** 手機 A/B 綁定及使用者回覆可列 R2。 |
| **G1-9 佈告欄與通知** | 已有 D365 讀取／公告草稿與交易流程、離線測試及對象範圍檢查紀錄。 | 04 §4 的六項 T01 證據仍未完成；05 §2 明確允許該六項第一輪以「自動測試通過（實機待補）」結案。 | **只有 04 §4 六項 T01 實機證據及外審可列 R2；01B 離線功能／驗收仍屬第一輪，未完成六項證據前不可標「完成」。** 此特例不代表立即要求手機驗收，也不表示六項已通過。 |
| **G2-1 主日與小組出席** | 01B 列明的 Core／Web 功能和六項非 Live 具名測試均可找到同名程式／測試證據；Release 摘要列的離線集合通過。 | `DailyEndpoints` 的 `/proxy-directory`、`/proxy` 依賴 `IDailyProxyAttendance`，目標 repo 找不到其產品實作或 DI 註冊；Core `ProxyAttendanceService` 使用不同的 `IProxyAttendanceWriter`，未見 Web 與 Core 接線。01B 明列 `ProxyAttendanceService`／`ProxyAttendanceEndpoints`，故此代理登記產品路徑是具體 R1 接線缺口。另未找到產品 D365 writer，`D365AttendanceWeeklyStore.Plan` 僅建立候選 SDK request，非執行 writer；此 adapter 本身未在 01B 明列。沒有逐項重審六測 assertions，也無 LiveGS2 10 筆讀回回執。 | **R1：補齊 01B 明列的代理出席 HTTP/Core 接線。** 其他未具名 D365 adapter 缺席記為產品資料路徑／LiveGS2 未證實，不單獨判違規。依 05 §5 先盤點並做可自辦實機步驟；有具名且實際未到的外部前置才逐項留 R2。`/proxy` 缺依賴時的 503 是程式條件，不是測試站現況證據。 |
| **G2-3 關懷預警** | 01B 明列 Core jobs／service、Web endpoints／builders 與六項非 Live 具名測試均有同名程式／測試證據；Release 摘要列的離線測試集合通過。 | repo 未找到正式資料 adapter；特定組合分支在依賴缺席時不註冊偵測／派送或 fail closed。`CareEscalationJob`、`CareAutoCloseHandler` 的 Core 邏輯存在，但未見 Web Host hookup；01B 將兩者列為 Core Create，沒有單獨明列 Host 註冊，故不能僅以 Host 未接線判作 R1 違規。沒有逐項重審各測試 assertions，也無 LiveGS2 回執。 | **R1 離線工作／具名測試有同名及 Release 證據，但未獨立驗證 assertion；正式 adapter／Host 路徑缺席僅可記為產品整合能力與 LiveGS2 未證實，不自動視為計畫明列 R1 違規。依 05 §5 先做可自辦測試環境部分；具名外部阻擋才列 R2。** 不宣稱當前站點實際停用或回 503。 |
| **G2-4 生日與紀念日祝福** | 01B 明列的 Planner／Job／Card／Cap／Hosting 程式及六項非 Live 測試有同名證據；Release 摘要列的離線測試集合通過。 | 未找到正式 `IGreetingPlanAuthority`、`IGreetingAuthority`、`IGreetingCapStore`、`IGreetingDelivery` adapters；`GreetingHosting.Add` 在相依項缺席時提前 return。這只證明 repo 的正式資料／派送路徑未接通或未配置，01B 未逐名要求這些 adapters；LiveGS2 實發與 D365 讀回尚無回執。 | **R1 離線名目有測試與 Release 證據、斷言尚未逐項獨立複核；adapter 缺席不單獨判 R1 違規。依 05 §5 先試做測試教會／測試帳號可自辦的假時鐘流程；只有真實 LINE userId、手機或具名外部前置未到才逐項列 R2。** |
| **G3-1 教會行事曆** | 01B 明列 Core writer interfaces／fake implementations、CalendarService、Reminder Planner／Dispatch Job、CancellationNotice、Endpoint 與五項非 Live 測試；同名測試有證據，G3-1 結構摘要另有 3 表讀回紀錄。 | repo 未找到正式 reader／writer adapter／Host 排程接線；這限制產品資料寫入與 LiveGS2 的證明，但 01B 對首輪明列的資料介面要求包含假實作，沒有把正式 D365 adapter 明列成單獨 R1 落點。結構摘要為 schema evidence，不是事件寫入／提醒／權限的端到端證明。測試斷言未逐項重審，亦無 LiveGS2 功能回執。 | **R1 具名離線測試有同名及 Release 證據，需另核其 assertions；正式 adapter 缺席本身不夠判 01B 違規。依 05 §5 先盤點並做測試教會／假時鐘／讀回等可自辦 LiveGS2；具名外部阻擋才拆列 R2。不可用 schema readback 代表功能實機通過。** |
| **G3-3 服事排班** | 01B 明列的 Defaults／Planner／Conflict／Invitation／Reminder／Summary／Concurrency／Web 路徑與 12 項非 Live 測試有同名證據；結構摘要另有 9 表讀回紀錄。 | 未找到正式 slot store、reply authority/sender、admin authority adapters；組合根／端點的缺依賴分支可能不註冊或 fail closed，但這是靜態 repo 行為，不證明測試站狀態。Core helpers 的 Host 接線未全證實；01B 是否要求每個正式 adapter／排程接線須逐項依其落點核對，不可只由缺 adapter 推成 R1 違規。尚無 LiveGS2 的班表與 D365 功能資料回執。 | **R1 列名離線測試有同名及 Release 證據，斷言尚未獨立複核；正式 adapter／Host 接線缺口列為產品資料路徑與 LiveGS2 未證實，不自動定性違反明列 R1。依 05 §5 先做測試教會可自辦的班表／模擬流程；只有具名外部前置未到才留 R2。** 手機接受另列 R2。 |
| **G4-5 電子發票** | `InvoiceIssueHandler`／`InvoiceStatusWriter` Core 流程存在；`InvoiceHosting` 對配置端點及依賴有條件註冊，正式財政部 URI fail closed。 | 未找到正式 `IBillingInvoiceAuthority`、`IBillingInvoiceLedger`、`IBillingInvoiceStatusStore` adapters，也未找到 `IBillingEvents.PublishPaidAsync` 的實作端或呼叫端。指定 SHA 的 `IBillingEvents.cs` 僅有契約，`ChargeService` 只呼叫 `StagePaidEvent`；outbox 後續投遞方式／事件是否保留不能由此 repo 證實。端點檢查早於 `Enabled`：正式 URI 無論開關都拒絕啟動；安全測試 URI 下 `Enabled=false` 不註冊發票工作，`Enabled=true` 時若缺 E0／測試字軌／必要設定或權威依賴則啟動拒絕。`Invoice_IssuedOnTestPlatform` 無可用回執。 | **R1/R2 分拆。** 01B 明列 `AddLaneB` 承接已付款事件並接入既有服務；目前 SHA 未找到 `IBillingEvents` 的產品整合實作或呼叫端，應先用假扣款事件和合成依賴驗證。Core retry／未知結果先查／正式端點拒絕等離線驗收亦屬 R1。E0、測試字軌及財政部測試平台實發在具名前置不足時可列 R2；若整包移 Pilot，另須符合 00 §2 時間盒觸發條件並有決策紀錄。不能推論 outbox 的實際投遞或保留行為，也不能因此默認延期可離線完成項目。 |
| **G5-3 手冊** | `wp-reports/GS2-G5-3-手冊.md` 記載三份 Markdown／DOCX 共 14 頁已匯出並逐頁核對，文件／方案／進度守門通過。 | 使用者核可與 M6 實際操作確認尚未取得。 | **R2 延後合理。** 依 05 第二輪統一取得使用者判定；未核可前不可標成最終完成。 |
| **G5-4 Pilot 營運準備** | Ready 來源過濾與 Busy 重試有自動／腳本測試；營運監控文件已盤點部分項目。 | `Retention_AllJobsScheduled` 是 01B 未標 `LiveGS2` 的離線驗收，報告仍記「待驗收」，指定 tree 搜尋亦未找到同名測試；這證明驗收尚未證成，不代表所有 retention 排程均不存在。R2-B-037 維運交件不能取代此驗收。15.6 清冊多數排程由線 A／C 等擁有線提供；G5-4 驗收可用逐列表格盤點，已核定／未核定列分別確認排程或標「待清理」，不要求線 B 代別線建立排程。`Ops_DisableAndCleanup_Within1Hour_NoImpactOthers` 明標 `LiveGS2`，未找到執行回執；05 §5.4 列 F12 測試教會建立、保留、確認、精確清理與測試 Channel 操作為可自辦動作。 | **明確 R1 acceptance gap：**補 `Retention_AllJobsScheduled` 逐列盤點測試與結果，各排程由其擁有線提供；GS-D15 未核定不是延後理由。另依 05 §5.4 先確認並執行可自辦的測試環境停用／清理；只有具名且確實未到的站點、權限或測試主體前置才能逐項留 R2。正式監控系統設定依 01B 排除；維運交件可按實際外部需求列 R2。 |

---

## 5. Claude 初審主張逐項修正

| 初審主張 | 本次判斷 | 修正後應採用的精確說法 |
|---|---|---|
| G2-1、G2-3、G2-4、G3-1、G3-3、G4-5 與 G1-7 正式資料／Host 路徑缺口 | **逐包限縮成立**，不能把所有未具名 adapters 一概當成明列 R1 違規。G2-1 proxy route、G1-7 明列產品類別／Host 路徑、G4-5 `IBillingEvents` 產品整合均有明確計畫落點；其餘 adapter 需分開判斷。 | 「指定 SHA 靜態掃描可確認本報告逐項列出的 repo 整合缺口；其中只有能對應 01B 明列產品落點者判作 R1 未完成。條件式 DI／fail-closed 只證明程式分支，不證明當前部署一定回 503；其餘未具名 adapter 記為 LiveGS2／正式資料路徑未證實。」 |
| 測試站這些功能「一定都不能用，端點都回 503」 | **過度推論**。靜態程式分支可證缺依賴時部分 endpoints 回 503／jobs 不註冊；本次沒有部署組態或站點執行證據。邀請 handler 未註冊不必然等於該 URL 回 503。 | 「repo 中可見缺依賴時回 503 或不註冊的條件式路徑；是否實際發生於當前測試站，須以部署組態及 LiveGS2 回執確認。」 |
| G1-7 完全沒有 D365 實作 | **不成立／需限縮**。存在 `D365RegistrationDraftStore` 與管理員邀請消耗 helper。 | 「G1-7 已有草稿／管理邀請的 D365 helper，但缺邀請兌換正式 service 及註冊審核 decision/selection authorities。」 |
| G4-5 一開就無條件啟動失敗 | **不成立**。 | 「端點檢查早於 `Enabled`：正式財政部 URI 無論開關都啟動拒絕；安全測試 URI 下 `Enabled=false` 不註冊，`Enabled=true` 且欠 E0／測試字軌／權威依賴才額外拒絕。」 |
| 32 TRX／15,978 全過就是全線實機可用 | **不成立**。Release filter 排除 `LiveGS2`。 | 「完整離線 Release 通過；不包含任何 LiveGS2 通過結論。」 |
| 13 表／90 欄／12 鍵讀回表示功能資料已完成 | **不成立**。 | 「只證明指定 schema／metadata 已發布並對帳，不證明 feature data adapter、資料寫入、排程或權限流程。」 |
| G1-4/G1-6/G1-9 完全沒有問題 | **需限縮**。離線證據不等於 T01 通過；G1-4／G1-6 的 T01 先解具名外部權限／鎖等前置，前置到位後第一輪自辦；G1-9 只有 04 §4 六項 T01 證據可依 05 §2 留 R2，01B 離線工作仍第一輪。 | 「按項目拆分：G1-4／G1-6 T01 有具名阻擋時可逐項留 R2，取得前置後回第一輪自辦；G1-9 04 §4 六項 T01 可用 05 §2 特例留 R2，但不得把 01B 離線測試或整包延後。」 |
| 所有 R2-B-017、019、020、023、026、029、031、034 都是錯列，必須全部移回 R1 | **一概而論不成立**。每列混有明確 R1 路徑／離線工作與具名外部實機、手機或 E0 前置。 | 「明確離線缺口與 01B 明列產品路徑按 R1 補；未明列的正式 adapter 不只憑缺席判違規。測試環境內可自辦的 LiveGS2 先做；真正需手機、真實主體、維運權限、外部或 E0 的特定驗收可留 R2。G1-7 R2-B-017 明載前置到位後仍先於第一輪自辦，但需線 C／線 B 共同交付。」 |
| 缺少 LiveGS2 就能全部等第二輪 | **不符合 05 §5**。 | 「逐項查是否為測試環境內 Codex 可自辦；可做者先做，只有具名外部條件可延後。」 |
| `Draft_Expired_Removed` 是漏測 | **不能只憑名稱差異說功能漏測；但計畫文字確有待同步差異。** | 「C-050 已核定到期資料只標記、不刪除，測試已改名 `Draft_Expired_Marked`；然而目標 01B 仍列舊名 `Draft_Expired_Removed`，且 05 §1.2 要求測試名稱不變。將其記為核定行為已變、計畫／測試名稱尚待 owner 依核定決定同步的契約文件差異，不要因此宣稱行為漏測或原計畫文字完全符合。」 |

---

## 6. 第一輪待補與可留第二輪清單

### 6.1 第一輪優先補齊（建議按依賴分批）

1. **完成已明確的 R1 產品路徑與離線驗收：** G5-4 `Retention_AllJobsScheduled`、G1-7 01B 明列的邀請／註冊審核產品類別與 Host 路徑、G2-1 `/proxy`／`/proxy-directory` 到 Core `ProxyAttendanceService` 的 HTTP/Core 接線；G4-5 預設須完成 `InvoiceHosting`／`IBillingEvents` 計畫整合及非 Live 測試，但若 00 §2 時間盒條件已觸發且依 01B 第 1 項正式記錄決策，才可整包移 Pilot。這些明列程式或驗收不能只因「實機待補」而整包搬至 R2。其餘各包須依 01B 逐項核對已列產品符號與離線具名測試；只對能指出具體未實作的明列落點判 R1，不能以未具名 adapter 不存在代替計畫依據。
2. **逐項執行負責線可自辦的 LiveGS2：** 05 §5 列出測試站部署、F12 測試教會建立／保留／精確清理、測試 Channel 與測試帳號等可自辦項。G1-4／G1-6 的 T01、G1-7 兩項具名案例、G2／G3 測試教會流程及 G5-4 F12 停用清理均不得只因標 LiveGS2 自動列 R2；按現有清冊先解具名 SQL 身分／寫權限／三鎖／正式 Host／測試主體等阻擋，前置到位後仍由負責線第一輪自辦。G1-7 線 C 協助結構／部署前置、底層讀回及回收程序核對，線 B 負責正式產品入口、同交易路徑、資料 owner 與同 Channel 換宮格，兩項 B/C 共管。只有逐項證實的外部前置未到才拆列 R2。
3. **區分正式 adapter 缺口與整包時程：** repo 缺正式 adapter 可證明產品資料路徑／整合能力未證實，不能寫成已完成；但不自動代表每個未具名 adapter 都是違反 01B 的獨立 R1 項。按 01B Create／Modify、驗收表及 Host 落點逐項裁定。G2-1 proxy Web 路徑找不到 `IDailyProxyAttendance` 的產品實作／註冊，並未連到 Core `ProxyAttendanceService`，屬 01B 明列產品路徑缺口；G2-3／G2-4／G3-1／G3-3 的 adapter／條件式 DI 缺席則按具體 plan 要求與 LiveGS2 前置另判。任何缺依賴回 503 的程式路徑都不是當前站點實際回應證據。
4. **重跑適用守門與更新記錄：** 程式有變更時按 02 §4 重跑相應守門及全方案 Release；LiveGS2 必須另有明確結果，不能由 Release 離線數量推算。同步更新 90、進度檔、lane-B 即時狀態、第二輪清冊及各包報告；保留「已做／待補」及每項日期時間與時區。
5. **版本安全：** 先確認目前 `gs2/lane-b` 隔離工作樹、整合分支最新遠端與共用鎖；此整合工作樹現有線 A 未提交內容不得覆蓋。未 fresh fetch 前，不應把 `066dc44a8` 稱為遠端目前最新。

### 6.2 可合理保留第二輪

- G1-4／G1-6 具名原站 SQL 寫權限／素材 SQL 身分、同輪 D365／SQL／LINE 三鎖、正式 Host／停寫放行、維運找回權限與有效接手者等前置尚未到時，其依賴的 T01 實機步驟可逐項列 R2；前置到位後依 05 §5 第一輪由負責線自辦，不能把 T01 操作永久列為第二輪。
- G1-9 僅 04 §4 六項 T01 最終證據可依 05 §2 特例列第二輪；01B 離線功能與測試仍須第一輪完成，六項未完成前不得標成「完成」。手機與外審亦可依核定列 R2。
- G1-7 手機 A/B 綁定及使用者回覆列 R2。兩項 D365 LiveGS2 由線 C 協助結構／部署前置、底層讀回與回收程序核對；線 B 負責正式產品入口、同交易產品路徑、資料 owner 與同 Channel 換宮格。依 R2-B-017，前置可用時仍須第一輪 B/C 協作完成，只有具名外部前置未到才逐項列 R2。
- 任何明確需要真實 LINE userId、手機操作、使用者判定、外部安全審查、維運／廠商交件或 E0 的步驟；逐列保留原缺件、完成條件與來源。
- G4-5 的 E0、測試字軌與 `Invoice_IssuedOnTestPlatform` 財政部測試平台回執；正式平台、正式字軌一律禁止。整包移 Pilot 不是 E0 缺席即自動發生，須依 00 §2 時間盒觸發並留下決策紀錄。
- G5-3 使用者核可及 M6 實際操作確認；G5-4 正式維運／監控交付。兩者不能取代 G5-4 的 R1 離線保留測試。
- 外部雙模型審查：05 §2 允許未取得時記一次「第二輪補」，不可寫成已通過。

---

## 7. 狀態、報告及程式庫一致性問題

1. **lane-B 即時狀態矛盾：** 協作檔頁首（2026-12-08 10:57）寫「階段完成（第一輪）」，第 825–826 行供即時讀取區仍寫「進行中」。本次讀取到的 `live-B.js` `generatedAt` 為 `2026-12-08 12:50`；頂層 status 仍含 `2026-12-07 13:55` 的「進行中」，而資料欄位／歷程另記第一輪完成。可確認協作文件與該快照內狀態衝突；未解析瀏覽器實際取用欄位前，不宣稱頁面最後顯示值。因本稽核仍發現 R1 缺口，不能只把狀態字串改成 complete；應待缺口處理後依正式證據同步狀態及歷程。
2. **R2 清冊標頭日期落後：** `第二輪待補-線B.md` 檔案 2026-12-08 有更新，但頁首仍寫「更新 2026-12-07 14:23 Asia/Taipei」。後續改動時依永久日期規則修正摘要時間，保留每筆原始事件時間。
3. **任務狀態過期：** G1-4 Trellis task `task.json` 仍是 `in_progress`、`completedAt` 為空，與結案清冊的狀態不一致。這是工作追蹤問題，不單獨證明功能缺失。
4. **WIP 提交格式：** 可見工作包 `wip:` 提交，附件與本機不同 ref／歷史範圍的檢索計數不一致；本報告不保留無法在同一明確提交範圍重現的精確總數，也不把它作為功能完成度證據。不建議改寫已推送歷史，後續新提交遵循繁體中文提交訊息規則。
5. **C-050 與原計畫測試契約不一致：** G1-7 包報告的 2026-12-05 決策紀錄與 05 §7 保留決策清單支持 C-050 已核定到期只標記、不刪除，故行為本身不是待裁定；現有測試名為 `Draft_Expired_Marked`。但 01B 第 70 行仍列 `Draft_Expired_Removed`，05 §1.2 又要求驗收測試名稱不變。這是已核定行為與計畫測試名稱未同步的契約文件差異，應由計畫 owner 依正式決策同步 01B／計畫 1.1；同步前不可宣稱舊計畫文字已逐字符合，也不可把名稱不同直接說成行為漏測。

---

## 8. 雙模型分析及信心

本次依專案規定經 `docs/scripts/Start-CcgDualModelRun.ps1` 呼叫 CCG 自癒入口。Analyzer run `20261208-115209-line-b-first-round-audit-analysis-analyzer` 僅 Claude 有可用輸出；Gemini 兩次遇到 provider 403／503、無可用輸出。較早 reviewer run `20261208-120043-line-b-first-round-audit-report-review-reviewer` 也未完成雙模型。最後一次 reviewer run `20261208-130726-line-b-final-audit-2026-12-08-reviewer` 仍為 `dualModelComplete=false`：Claude 有輸出、Gemini 失敗，且 `degradedFallback=false`、`quotaBlocked=false`。Claude 判定部分同意，沒有找到改變總結的反證；本報告已吸收其 G4-5 證據措辭、G2-1 檔名落差、信心分級與版本快照等修正。這些末次文字修正尚未由 Claude 再讀一次，交接提示詞要求對目前檔案做新一輪複核。因此目前可引用的是單一 Claude 的補充審查，不宣稱雙模型審查完成或 quota 單模型降級已核准。事實判斷仍以指定版本程式、計畫、報告與已核對的外部證據為主。

| 判斷 | 信心 | 理由／限制 |
|---|---|---|
| Release 測試集合排除 LiveGS2；已發布讀回是 schema evidence | 高 | 有結案檢查與摘要／JSON 的 hash 及欄位可交叉核對；本次不重跑測試或 D365。 |
| G2-1 proxy HTTP/Core 接線缺口 | 高（靜態 repo 範圍） | `DailyEndpoints` 依賴的 `IDailyProxyAttendance` 在指定 SHA 未見產品實作／註冊，Core `ProxyAttendanceService` 使用另一介面；01B 明列 proxy service/endpoints。未做 LiveGS2，不能宣稱站點已 503。 |
| G2-3/G2-4/G3-1/G3-3 的測試方法名稱存在 | 中（名稱層級；未重審 assertions）；靜態 adapter／Host 缺席事實為高 | 01B 具名非 Live 測試方法均存在；本報告未重讀 assertions。正式 adapter 缺席本身不自動構成 01B R1 違規；依 05 §5 先做可自辦 LiveGS2，外部阻擋逐項列出。 |
| G1-7 邀請/審核缺正式路徑但已有部分 D365 helper | 高 | 介面實作與註冊掃描、草稿 store／管理邀請 helper 可並列確認。 |
| G4-5 有 Core handler/writer、但發布契約尚無可見產品接線 | 高（靜態 repo 範圍） | 指定 SHA 可見介面契約與 `ChargeService.StagePaidEvent`，未見 `PublishPaidAsync` 呼叫端／實作端；不據此推論 outbox 投遞／保留行為。E0／測試字軌為具名外部待辦，整包移 Pilot 需符合計畫條件並有決策紀錄。 |
| G5-4 `Retention_AllJobsScheduled` 驗收未證成 | 中高 | 01B 將其列為非 LiveGS2 驗收，報告明列待驗收，指定 tree 搜尋未找到同名測試；仍需複核是否存在等價測試，不能擴大成宣稱 retention 排程不存在。 |
| 當前測試站是否真的回 503、資料庫是否存在未納入 repo 的外掛／服務、當前 GitHub 最新 SHA | 未證明 | 本次不連環境、不 fresh fetch；需正式回執或部署證據。 |

---

## 9. 送交 Claude 複核前的要點

請 Claude 依下一份獨立提示詞逐項反證本報告，尤其核對：

1. 05 §2／§5／§7.5 下，各包具名離線驗收、明列產品落點、可自辦 LiveGS2 與具名外部阻擋的 R1/R2 分界；特別反證 G2-1 proxy HTTP/Core 接線是否屬明列 R1。
2. G1-7 四個產品類別、`IInviteWebhookScopeResolver`／`InviteRedeemTextHandler` Host 連接、D365 helpers、具名 LiveGS2 的 B/C 前置分工及 C-050 已核定行為／計畫測試名同步。
3. G4-5 的 Core `InvoiceIssueHandler`／`InvoiceStatusWriter`、`IBillingEvents.PublishPaidAsync` 呼叫端與實作端、三個正式 adapter；核對 E0 未完成時整包移 Pilot 的必要決策條件。
4. G5-4 retention 一般離線驗收及跨線排程 owner；G1-9 04 §4 的六項 T01 實機證據特例。
5. 條件式 DI／503 僅證明 repo 分支，不得宣稱當前測試站已重現；核對 Release filter、readback JSON 離線對帳時間、工作樹版本與 lane-B 狀態快照。

若 Claude 找到反證，請要求其提供精確檔案、提交、行號或原始回執；不得直接採用附件舊提示詞開始修程式。第一輪修復、測試站寫入及外部環境操作須另按現行核定流程和當次工作邊界執行。

---

**稽核交付限制：** 本文件是唯讀審核報告，不是程式修改指令、D365 變更授權或第二輪核定。所有缺口須先由使用者／負責線依正式流程確認，再拆成可驗收工作包。
---

## 10. 可追溯來源索引（指定提交 066dc44a8）

**第一輪時點解釋提醒：** `01_共同規格.md:126` 原文是「結構到位前先用清單常數與記憶體假資料層寫程式與測試，結構讀回通過後再跑 L3」；05 §1–2 保留工作包範圍與驗收條件，但將 LiveGS2 改為可「實機待補」。該組文字沒有逐字定義「正式 D365 adapter 的實作本身必須在哪一輪完成」。因此本報告把 adapter 缺席如實列為產品能力缺口，並將未明確屬於 01B 明列落點的 R1/R2 分類列為 Claude／使用者裁定項，而不把推論冒充核定結論。


### 10.1 核定計畫的功能範圍

下列 01B 段落定位 Create／Modify、非 Live 驗收與 LiveGS2 具名步驟。本報告只將能對應到明列程式落點或驗收的缺項判為明確 R1；未列名 adapter 的缺席另記為產品整合／LiveGS2 未證實，不憑空擴大計畫範圍。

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
| G4-5 | `01B_線B工作包.md:207–224`（明列 `InvoiceIssueHandler`、`InvoiceStatusWriter` 與 `InvoiceHosting` 在 `AddLaneB` 承接 `IBillingEvents`；計畫原文用「訂閱」，實際介面為 `PublishPaidAsync`，須分別核對介面呼叫端與實作端，不可由名稱推論 pub/sub subscriber） |
| G5-3 | `01B_線B工作包.md:226–233` |
| G5-4 | `01B_線B工作包.md:235–251`；`Retention_AllJobsScheduled` 為第 248 行離線驗收，`Ops_DisableAndCleanup_Within1Hour_NoImpactOthers` 為第 249 行 LiveGS2 |

### 10.2 關鍵靜態程式證據

| 範圍 | 指定提交程式錨點 | 可支持的有限結論 |
|---|---|---|
| G1-7 邀請／審核 | `SpeechMessageProducts.GoodShepherd.Core/Invites/InMemoryInviteCodeService.cs:20`；`SpeechMessageProducts.GoodShepherd2.Web/LaneB/LaneBComposition.cs:231–233`；`SpeechMessageProducts.GoodShepherd2.Web/Members/RegisterEndpoints.cs:64–75,125–135,166–175,392,416`；G1-7 包報告的 Host 註冊紀錄 | 01B 列名的四個正式類別未找到；`IInviteWebhookScopeResolver` 未註冊，故 `InviteRedeemTextHandler` 未進該 Host 組合。另有 `D365RegistrationDraftStore` 與 `D365AdminInviteConsumption` helper；條件式 fail closed 不等於當前站點實際回 503。 |
| G1-7 線 C／B 分工 | `wp-reports/GS2-G1-7-會友註冊與綁定.md`「01B 具名實機案例交接」（約 2026-12-06 12:05 記錄）；`wp-reports/GS2-C-20261206-G17-G19-權威讀回交接.md:38,44`；`tools/GoodShepherd2Test/test_verify_gs2_invite_readback.py` 的 `fixture`／讀回測試 | Python 工具使用合成 manifest/receipt 驗證讀回投影，不是 D365 LiveGS2 執行。G1-7 報告明載線 C 負責 D365 具名落點、前置及底層讀回，線 B 負責產品入口與同 Channel 換宮格證據。 |
| G2-1 出席／代登 | `SpeechMessageProducts.GoodShepherd.Core/CheckIn/IAttendanceQuery.cs:61`；`.../CheckIn/InMemoryAttendanceStore.cs:19`；`.../CheckIn/ProxyAttendanceService.cs:17,24,30`；`SpeechMessageProducts.GoodShepherd2.Web/Daily/DailyEndpoints.cs:25,80–84,140,169`；`.../LaneB/LaneBComposition.cs:109–135`；`D365AttendanceWeeklyStore.cs:64,85,94` | `/proxy-directory`、`/proxy` 依賴的 `IDailyProxyAttendance` 無產品實作／註冊，Core service 依賴另一個 `IProxyAttendanceWriter`；這是 01B 明列 proxy path 未接線的靜態 repo 證據。D365 `Plan` 只產候選 request，不是執行 writer；條件式 503 不代表部署站已實際回應。 |
| G2-3 關懷 | `SpeechMessageProducts.GoodShepherd2.Web/Care/CareDetectionHandler.cs:22`；`CareDispatchJob.cs:20`；`CareEndpoints.cs:24,94–157`；`SpeechMessageProducts.GoodShepherd.Core/CareTasks/CareTaskService.cs:228`；`.../LaneB/LaneBComposition.cs:460–500` | 依賴條件式註冊／fail-closed 為 repo composition 事實，不是部署站證據。Core escalation/auto-close helpers 存在但未見 Host 排程接線；01B 列 Core 類別但未明列這一 Host 接線，故不單獨以此判 R1 違規。 |
| G2-4 祝福 | `SpeechMessageProducts.GoodShepherd2.Web/Greeting/GreetingHosting.cs:36–51` | 權威／額度／派送依賴不齊時 hosting 提前 return；不是「程式必然啟動失敗」。 |
| G3-1 行事曆 | `SpeechMessageProducts.GoodShepherd2.Web/Calendar/CalendarEndpoints.cs:19,29–61`；`SpeechMessageProducts.GoodShepherd.Core/Calendar/InMemoryCalendarStore.cs:22` | 服務要求正式 viewer/read authority；已知 writer 實作為 memory store；缺依賴時特定讀取路徑 503。 |
| G3-3 服事 | `SpeechMessageProducts.GoodShepherd2.Web/LaneB/LaneBComposition.cs:504–512`；`.../Service/ServiceAdminEndpoints.cs:95–120` | Postback／管理路徑依賴 authority／store；缺席時不註冊或特定 endpoint 回 503。 |
| G4-5 發票 | `SpeechMessageProducts.GoodShepherd2.Web/Invoice/InvoiceHosting.cs:25–45`；`SpeechMessageProducts.GoodShepherd.Core/InvoiceBridge/InvoiceBridgeContracts.cs:87,143`；`.../InvoiceStatusWriter.cs:32,44`；`.../Billing/IBillingEvents.cs:32–37` | Core handler/writer 存在；靜態 repo 未找到正式 authority／ledger／status adapters 或 `PublishPaidAsync` 的產品實作／呼叫端；`ChargeService` 只呼叫 `StagePaidEvent`，無法據此判斷 outbox 投遞／保留行為。配置端點檢查先於 Enabled，正式 URI 一律拒絕。這些是 repo 組合／契約事實，不代表部署站現況。 |
| G5-4 保留驗收 | `wp-reports/GS2-G5-4-保留與監控驗證.md:20`；`wp-reports/GS2-G5-4-營運演練.md:9–10`；`SpeechMessageProducts.GoodShepherd2.Web.Tests/Members/DraftPurgeJobTests.cs:40`；01B G5-4 §列 248–249 | `Retention_AllJobsScheduled` 一般離線驗收未證成；草稿到期標記測試存在。完整排程清單跨線擁有，驗收可逐列盤點，不表示 G5-4 owner 代別線實作排程。 |

### 10.3 結案證據／協作紀錄定位

- 結案檢查：`wp-reports/GS2-B-R1-第一輪結案檢查.md`，Release 與結構讀回段落。
- Release filter：`C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-release-rerun-20261208-0955/filter.txt`；原摘要與測試日誌在同目錄，hash 見 §3.1。
- 已發布 schema/readback：`C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/lane-ab-phase11-12-named-readback.json`，hash 見 §3.2。
- 線 B 協作狀態：`C:/ProgramData/SpeechMessage/lanes/gs2/lane-B.md` 頁首與第 825–826 行即時狀態段；第二輪清冊 `C:/ProgramData/SpeechMessage/lanes/gs2/第二輪待補-線B.md` 的檔頭與 R2-B-017／019／020／023／026／029／031／034／037。
