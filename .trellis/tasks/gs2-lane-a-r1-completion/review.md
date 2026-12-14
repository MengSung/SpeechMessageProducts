# 本地檢查與外部審查狀態

更新時間：2026-12-08 17:48 Asia/Taipei (UTC+08:00)

## 外部審查

外部雙模型審查因供應商額度不足未完成。此任務依使用者指示暫停 Gemini、Claude 及外部模型審查流程；不得標記為雙模型通過或最終交付驗收完成。

## 2026-12-08 21:20 本機付款分類複核

G2-5 的 §8.4 查詢結果契約沒有幣別欄位。`CourseOriginalPaymentQuery` 曾在 `Verified=true` 且狀態為 `1C400` 時自行輸出 `Currency="TWD"`，使回應型別沒有提供的證據被升級為成功。已修正為保留已驗證狀態但回傳 `Currency=null` 與 `Outcome=Unknown`。`CourseOriginalPaymentQueryTests` Release 定向 3／3 通過，`git diff --check` 通過。未連銀行、未查未知原單、未建立沙箱單，未執行外部審查。外部雙模型審查因供應商額度不足未完成。

## 2026-12-08 21:44 G2-6 本機檢查

新增只讀 `D365OfferingCategories`，限 goodshepherd20／已核驗測試教會 Contact，按既有 `new_offeringcategory.new_accountid` Lookup 查詢。SDK 合成測試驗同名異 ID 保留、重複 ID 拒絕整頁、跨教會 Contact 不發類別查詢及 lease 確定釋放。真實 `Program.BuildApplication` Host 的 DI 解析通過，匿名類別路由回 F6 401／403。G2-6 定向／組合 5／5、完整 Web.Tests Release 2,337／2,337、文件守門 3,254 檔零失敗、C# 位元組格式與 `git diff --check` 通過。沒有連 D365、LINE、銀行或執行付款／核銷。CR-A-010 的原單寫入及 F8 同交易依賴仍缺線 C 已發布讀回。外部雙模型審查因供應商額度不足未完成。

## 2026-12-08 21:51 G1-5／G3-2 離線複驗

G1-5 的 `D365AdminBindingStoreTests` 精確類別 Release 8／8 通過。另一次較寬的 filter 意外包含 LiveGS2 `AdminBinding_D365Readback`，該案例因缺少 coordinated round 輸入於連線前失敗，未取 lease、未連 D365；改用明確離線類別後通過。G3-2 `D365VenueBookingStoreTests` Release 3／3 通過，仍只證候選 request shape。沒有執行外部模型審查，外部雙模型審查因供應商額度不足未完成。

## G2-5 本地檢查

- 整合分支遠端已查核至 `3c38d05ad`，線 A 工作樹為 `gs2/lane-a`，G2-5 尚在進行中。
- 課程 Release 定向測試 37／37 通過，含報名交易組裝、付款狀態向量、缺幣別成功拒絕、已知拒絕分類、未知結果保留、D365 service DI、真實 Program/Kestrel callback、D365 SDK 原單讀回、同鍵重播、六列建立交易、兩個併發建案的一勝一衝突、付款 CAS 提交與 RowVersion 衝突。
- 完整 Web.Tests Release 2,301／2,301 通過，零失敗、零略過。此前發現的半成品 Host 缺 F3 authority DI 啟動失敗已修正，adapter 改在各 lane 完成註冊後，依 goodshepherd20／Dataverse manager／F3 authority 條件加入。
- Kestrel callback 的隔離查詢容量測試回 429，strict 查單 gateway 未被呼叫，未落入 503 fallback。
- SDK 模擬讀回以原 fee Active Key 取得原商戶單，再以 fee 主鍵反查 enrollment；同教會、會員、Channel、課程與收費 Lookup 全數吻合，兩個短期 lease 各釋放一次。重複 enrollment 關聯在讀取會員與付款詳細資料前 fail closed，外層 lease 已 fault 並確定釋放。
- SDK 付款 CAS 成功案例驗證 enrollment 與 fee 同一交易更新並讀回新 RowVersion。明確 enrollment 版本衝突回 null，資料列保持原狀且兩個 lease 正常釋放。
- SDK 模擬報名建立案例驗證 authority RowVersion seat CAS 與五列 CreateRequest 同處一筆 ExecuteTransactionRequest；既有 dedupe key 重播只回原列不再建立；authority CAS 衝突回 null且無部分提交。
- 兩個並行 SDK 建案同時持有 authority RowVersion 77 進入交易，僅一個提交；另一個收到預期的 request index 0 RowVersion 衝突，席次從 3 只增加到 4，四個短期 lease 均各 Dispose 一次且未 fault。
- 並行讀回測試發現 Dataverse 建立列使用的 deterministic namespace 與 Core 的 `CourseEnrollment.Id` 不一致，已修正為沿用 Core 主鍵。修正後成功建立讀回與競爭測試皆通過。
- `python tools/RepoQuality/check_file_documentation.py` 檢查 3,242 個檔案，零失敗。
- `git diff --check` 通過；四個修改的 C# 檔均驗證為 UTF-8 無 BOM、CRLF 且以 CRLF 結尾。
- 原單讀回改用已發布的 `new_fee.new_merchantorderno` Active Key，再按 fee 主鍵反查報名，避免依賴未確認唯一性的 `new_orderno` 欄位。
- 新增 `Composition_ProgramBuildApplication_CourseServicesResolveAndAnonymousRouteDoesNotReturn503`。完整 `Program.BuildApplication` 使用獨立合成組態建置，課程目錄、管理、報名及付款 adapter 均可由 Host scope 解析，課程列表 endpoint 委派在匿名輸入下回 401／403。此案例不啟動第二個 Kestrel listener，亦不連線任何外部服務。定向測試 1／1 通過，完整 Web.Tests 最終回歸 2,301／2,301 通過。
- 依 02 §5.2 重基至整合遠端 `b9b14090e` 後，課程候選提交改為 `9663073c4`。Release Web.Tests 重跑 2,301／2,301，Core `net10.0`／`net48` 各 11／11，文件說明檢查 3,244 檔零失敗。

## 2026-12-08 補做候選本地檢查

2026-12-08 20:52 Asia/Taipei (UTC+08:00)

- G1-5 `D365AdminBindingStore` 已依固定 goodshepherd20 條件接入 AddLaneA。其 F3 同值 RowVersion CAS、Contact、角色、邀請耗用與稽核同一交易的實機更新管線尚未由 LiveGS2 驗證。Program.BuildApplication 組合測試可解析 IAdminBindingStore，匿名邀請路由回 401／403。
- G2-5 使用已重基候選 `9663073c4`。課程 Release 回歸證據沿既有報告，未重新連 D365；CR-A-013 發布讀回與 F12 最後席次競爭及精確清理仍缺。
- G2-6 新增 callback handler 的未驗簽與缺可信 ChurchId 案例，Release 定向 9／9 通過。既有 F10 callback 只提供 ShopNo／PayToken，不能安全定位奉獻原單；未新增回跳 route、銀行查詢、入帳或新沙箱單，G2-6 未結案。
- G3-2 `D365VenueBookingStore` 父預約、完整時段鎖及意圖交易候選 Release 定向 3／3 通過，CR-A-011【暫定】補列 `new_originalrequestid`。場地表／鍵讀回、F9／F8 同交易權限、AddLaneA 註冊、Program.BuildApplication 組合測試及 LiveGS2 尚未完成。
- G4-1 帳務聯絡人唯讀投影 Release 定向 9／9 通過。CR-A-014【暫定】列出本人 GET F8、帳期時區、付款 outbox、F4 durable job／transport fence、事件收據及 F5 綁定世代 fence 缺口；不得將本子範圍標為整包完成。
- G4-2 F4 九值相容修正沿 `c501df710`，未在本輪另行修改。
- 完整 Web.Tests Release 2,334／2,334 通過。`check_file_documentation.py` 檢查 3,252 檔、零失敗；受影響 C# 檔 UTF-8 無 BOM、CRLF、檔尾 CRLF；`git diff --check` 通過。
- 外部雙模型審查因供應商額度不足未完成。依使用者指示未啟動外部模型或其執行器；不得標記為外審通過或最終交付驗收完成。

## 仍未完成

截至 2026-12-09 12:07 Asia/Taipei (UTC+08:00)，G2-6、G1-5、G3-2、G4-1、G4-2 與 G3-4 的正式權威資料端／F8-F9-F4 fence 或適用 LiveGS2 驗收仍未完成。共享整合遠端已查至 `84ec2cfd1a6ee12bd7423ec1f67225e4ded932f1`，整合工作樹有線 B 未提交差異，未宣告乾淨，沒有合併或推送。線 A 本機與遠端仍在 `b52e9c279856f18e91d78bfb9b27288f38b25523`，本輪候選未提交。`lane-A.md` 維持進行中，第一輪不可結案。

## 2026-12-09 11:53 G3-4 組合測試

新增的 `Leave_CompositionWithHostLocalAuthorities_ResolvesServicesAndServesOptions` 使用完整 `Program.BuildApplication` 與每案獨立 Kestrel Host，合成註冊 `ILeaveAuthority`、`ILeaveTypeDefaultAuthority`、附件 grant／retention／private store／upload、選項來源及 F8 policy。斷言所列介面與 Host 建立的差勤／附件服務可解析，匿名 `/api/leave/options` 為 401，合成登入的同路由為 200 並帶 `no-store`。`LeaveEndpointTests` Release 3／3 通過。

此為 Host-local 合成組合證據，不證明 D365 authority 實作或註冊。GS-D8 v1 假別範本已由線 C 交付並內嵌，parser 已通過，但範本仍待教會確認。CR-A-012 欄鍵／Active key 發布讀回與差勤權威交易仍缺，G3-4 未完成。外部雙模型審查因供應商額度不足未完成，沒有呼叫外部模型。

## 2026-12-09 12:07 奉獻、帳務與生命週期回歸

完整 Web.Tests Release 2,361／2,361 通過。G4-1 `D365BillingAuthorityTests`、G4-2 `LifecyclePersistenceContractAdapterTests` 與完整 composition 定向 48／48 通過；G2-6 `D365OfferingAuthorityStoreTests` 與 `OfferingCallbackHandlerTests` 15／15 通過。文件守門檢查 3,258 檔零失敗，`git diff --check` 通過。測試確認付款／生命週期契約缺失時仍 fail closed，匿名及組合根行為受保護。

線 C 11:54 回覆 CR-A-014 表示 12/07 metadata 是歷史快照而非新鮮讀回，且三把帳務 Active key 欄序與版控 schema 不同；12/09 匯出在建立 client 時失敗。phase 12 工具不支援 CR-A-014 所需既有表增欄及新表。新結構、F8 feature／角色、F4 durable source 與 F3 綁定世代仍未讀回。此事實阻止將暫定 schema 用於正式 D365 writer，G4-1 不能結案。G2-6 付款／代登／核銷及 G4-2 四個 lifecycle authority 同樣沒有完整已發布冪等與同交易資料契約，維持 fail closed。未連 D365、SQL、銀行或 LINE，未部署、未執行 LiveGS2，也未操作未知付款原單。外部雙模型審查因供應商額度不足未完成。

## 尚待驗證

- 尚缺 CR-A-013 發布讀回後在 LiveGS2 F12 測試教會實際建立、最後席次競爭、讀回及精確清理。離線 SDK 競爭與交易形狀已驗證，不代表 D365 實機。
- 新增的啟動中 Kestrel Host 測試已驗課程、管理員邀請、奉獻、場地、帳務及試用生命週期六個匿名入口回 401／403，Host 停止後埠與租約歸零。這只驗匿名授權邊界，尚未驗證已登入請求的 D365 adapter 課程讀寫；回跳的 429 容量測試仍使用 Host-local fake store 與 fake query capacity。
- CR-A-013 旁表、Choice、Active Key 尚未取得線 C 發布讀回。本地候選不得對 D365 實際寫入或宣稱實機驗收。
- LiveGS2 F12 測試教會建立、讀回、併發與精確清理尚未執行。

## 2026-12-09 00:41 Kestrel 路由與生命週期驗證

新增 `LaneAProtectedRoutes_AnonymousRequestsAreRejectedBeforeUnavailableServices`，使用既有 xUnit `IClassFixture<GoodShepherd2TestHost>`。六個匿名線 A API 請求均回 401／403，沒有觸發 SDK lease 或推播。G1-5 `D365AdminBindingStoreTests` 8／8、CompositionTests Release 31／31、完整 Web.Tests Release 2,347／2,347 均通過，零失敗、零略過。全套測試中的 `TestHostLifecycleTests` 驗證 Host 停止、loopback 埠釋放、租約收還相符及暫存目錄刪除。文件守門 3,258 檔、零失敗；變更 C# 檔 UTF-8 無 BOM、CRLF、檔尾 CRLF；`git diff --check` 通過。離線 Kestrel 驗證不代表 LiveGS2 或各工作包交易完成。

外部雙模型審查因供應商額度不足未完成。未連 D365、LINE、銀行或 SQL，沒有部署、資料寫入、付款處置或 LiveGS2 操作。G1-5 交易、F12 清理與線 A 其餘資料端仍未驗收。

## 2026-12-09 01:21 G1-5 原事件與 F3 CAS 離線複驗

G1-5 兌換現在沿驗簽入口傳遞伺服器 OperationId 與原 WebhookEventId。缺 OperationId 的 Core 呼叫在資料端前拒絕；D365 adapter 僅接受邀請上的兩個耗用欄位都為空或皆精確吻合原 OperationId／主體摘要的狀態，首次耗用透過原邀請 RowVersion CAS 與 Contact、角色、唯一稽核一起提交。合成邀請服務也要求相同 OperationId 同時吻合原來源事件，原事件重送才會回同一回執。

新增完整 `D365AdminBindingStore.EnsureBindingAsync` 交易路徑故障測試，模擬 F3 在另一筆已提交操作中先將相同 account 配發改派並推進 RowVersion，再讓兌換交易首項 account 同值 CAS 收到版本衝突。斷言五項交易未部分提交、外部 F3 改派保持可見、交易租約標記 fault，三次短期租約全部 Dispose。此測試證明離線 SDK request／故障邊界，不證明 goodshepherd20 的實際外掛、副作用或跨程序競態。

修改後 Release Web.Tests 2,348／2,348；Core Tests net10.0／net48 各 1,083／1,083；文件守門 3,258 檔零失敗；變更 C# 檔 UTF-8 無 BOM、純 CRLF、末尾 CRLF；`git diff --check` 通過。未連 D365、LINE、銀行、SQL 或測試站，未部署、未寫入資料、未執行 LiveGS2。外部雙模型審查因供應商額度不足未完成。F12 父 Action V2、正式交易／權限讀回及精確清理仍缺，G1-5 不得標示實機通過。

## 2026-12-09 01:46 G4-1 F8 聯絡人唯讀複驗

依 05 第一輪待決規則暫採 `billing.contacts` Tenant Read。`D365BillingContactAdministration` 每次建立同教會 Tenant DataScope 並即時呼叫 `IAccessPolicy`，缺 policy、錯產品／身分、拒絕或 Self／Group scope 時在 D365 lease 前停止。Tenant Read 允許後透過固定 JesusTest Host scope 讀取已發布 `new_billingcontact`，最多三筆，核對 Contact ID、同教會 `parentcustomerid`、啟用狀態與 bounded fullname，返回不可變 request-owned 投影。F8 編輯、D365 writer、付款、F4／F5 fence 均未啟用。

G4-1 `D365BillingAuthorityTests` Release 定向 14／14 通過，涵蓋缺 F8 policy、Self scope 零 lease、Tenant Read 同教會投影與 lease 釋放、跨教會／超量拒絕及既有付款 fail-closed 契約。完整 Web.Tests Release 2,350／2,350；Core Tests net10.0／net48 各 1,083／1,083；文件守門 3,258 檔零失敗；C# UTF-8／CRLF 位元組檢查及 `git diff --check` 通過。此 feature code 及 scope 尚待線 C 核對和 goodshepherd20 F8 種子讀回。CR-A-014 的付款 outbox、帳期時區、F4 durable jobs、transport fence、事件收據與 F5 綁定世代 fence 仍未補。未連外部系統或執行 LiveGS2。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 02:49 G2-6 回跳 body 上限本機複核

覆核奉獻專用匿名 QPay callback 時發現，原始 `IHttpMaxRequestBodySizeFeature` 缺席或唯讀且沒有有效上限時，handler 仍會讀未知長度表單。已加 4 KiB request-size gate，未能從伺服器 feature 或固定 Content-Length 證明上限時，在讀取表單及取得全站銀行查詢 permit 前回 403。新增兩個 feature 故障注入測試，確認 body 位置與 permit 次數皆為零。

明確離線 filter 的 G2-6 authority／callback／composition Release 測試 46／46；完整 Web.Tests Release 2,353／2,353；文件說明 3,258 檔零失敗；兩個 C# 檔 UTF-8 無 BOM／純 CRLF／末尾 CRLF；`git diff --check` 通過。較寬 filter 曾選中 `DeploymentReadinessLiveTests`，該案例因 `test-env-d365.lock` 缺失在連線前失敗；沒有取得鎖或連線 D365，之後以明確排除 Live 類別的 filter 成功重跑。

`shop_no` 與 `pay_type` 欄位在本地實作由 Sinopac `BuildQueryProviderData` 建立。`QueryPaymentAsync` 於 provider 執行回應簽章驗證，惟付款回應與訂單原單的完整持久關聯仍必須由已發布 CR-A-010 merchant-key readback 確認。由於 §8.4／§8.5 不提供幣別，路由只保留 Unknown、不寫入；此項測試不代表銀行或 D365 實機驗收。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。

## 2026-12-08 23:40 本機續行

- G3-2 的 `D365VenueBookingStore` 已在固定 goodshepherd20 測試組態下依 Dataverse manager 與 `SchedulingOptions` 條件註冊；`IVenueBookingStore` 與 `IVenueAvailabilityReader` 同 scope 共用實例。`Program.BuildApplication` 組合測試確認解析成功，匿名場地資源端點回 401／403。這不代表 CR-A-011 欄鍵與 F8／F9 授權已發布。
- G2-6 新增 `D365OfferingAuthorityStore`，CR-A-010 intent 表或 Active key 缺席時在任何資料列 I/O 前 fail closed，定向 1／1 通過。付款、現金代登及核銷仍全部拒絕。沒有新增奉獻 callback 路由，因目前 F10 callback 缺可信 ChurchId，Core 原單查詢介面需要教會識別且未有可安全來源，另缺 CR-A-010 發布讀回及 F8 同交易 fence。
- G4-2 Core cleanup/menu swap 契約增加 generation、OperationId、fence、UTC lease expiry 及 typed entity logical name，無效計畫在外部資源操作前拒絕。Release Core Lifecycle `net10.0`／`net48` 各 36／36 通過。`TrialMaintenanceClaim` 銀行送出前的完整 fence 驗證尚未完成。
- Release Web.Tests 全套 2,346／2,346 通過；`LeaveTypeDefaultsTests` 與 `TrialLifecycleTests` 合併定向 `net10.0`／`net48` 各 28／28；`check_file_documentation.py` 檢查 3,258 檔、零失敗；`git diff --check` 通過。外部雙模型審查因供應商額度不足未完成。未連 D365、LINE 或銀行，未部署或執行 LiveGS2。
- 線 A 仍在進行中。G2-6、G1-5、G3-2、G4-1、G4-2、G3-4 的權威接線、已發布 schema 讀回與適用 LiveGS2 未完成；整合分支仍未合併或推送。

## 2026-12-09 02:11 G4-2 本機複驗

Release Web.Tests composition 與 LifecyclePersistenceContractAdapterTests 定向 34／34 通過；Core TrialLifecycleTests net10.0 24／24 通過。組合測試驗證四個 G4-2 權威介面在固定測試組態可解析及匿名端點拒絕，Core 案例驗證原單維護、保留、清理與換版服務仍遵守 claim／世代／Fence 契約。CR-A-015 未發布，現行部署工具不支援 BigInt 與三旁表，因此未建立正式 D365 adapter；受權操作仍封閉。沒有執行 D365、銀行、LINE、部署或 LiveGS2。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 03:05 G1-5 持久交易冪等本機複核

新增 `D365AdminBindingStoreTests` 合成資料端狀態 fixture，模擬 D365 交易套用同值 account CAS、Contact 建立、邀請耗用、admin role assignment 與原事件 audit 後再回傳結果；另故意在同一五項交易提交後丟失呼叫回覆。兩種路徑都核對同一邀請、Contact、目前有效角色及唯一 audit；回覆遺失時以原 OperationId 恢復，重送不得再次提交。`D365AdminBindingStoreTests` Release 11／11，G1-5 分派／用途／Composition 定向 Release 58／58，完整 Web.Tests Release 2,355／2,355。

文件守門 3,258 檔零失敗；變更 C# 測試檔 UTF-8 無 BOM／純 CRLF／末尾 CRLF；`git diff --check` 通過。合成替身共釋放六個短期 lease，交易回覆不確定的 lease 標記 fault。這是本機合成 SDK 結果，不是 D365 同交易、F3 競態或 LiveGS2 證據。F12 父 Action V2 與精確清理交接仍待補，未連線外部系統。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。

## 2026-12-09 12:35 線 C 交接與 G2-6 回歸

線 C 12:16 G4-1 authority／D1 notification／composition 合成 Release 定向 67／67，TRX SHA-256 `15DB0B5B56502672185E1B4B20FA5B3C3C9DC1273DA79CC60D7D8037B01018B7`。回執指出 D1 recipient authority 仍固定 `Unavailable`，故不作持久資料層、實機 fence 或 LINE 傳送證據。重新核對 phase 11／12 readback，SHA-256 `D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03`，13 個實體不含差勤請假實體，CR-A-012 仍缺發布讀回。

本線重新建置並執行 `D365OfferingAuthorityStoreTests`、`OfferingCallbackHandlerTests`、`CompositionTests` 定向 Release，46／46 通過。測試涵蓋奉獻 callback endpoint 的 Program composition 與 fail-closed 路由。完整 Web.Tests Release 2,361／2,361 通過，文件守門檢查 3,258 檔零失敗，`git diff --check` 通過。此等本機測試不呼叫銀行或 D365，也不證明 CR-A-010 資料端可寫或銀行幣別。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 13:03 G4-2 與 G3-4 離線續驗

G4-2 LifecyclePersistenceContractAdapterTests 與 CompositionTests 定向 Release 34／34 通過；Core TrialLifecycleTests Release net10.0、net48 各 24／24 通過。這確認四個 authority 在測試 Host 的解析與缺少已發布持久契約時 fail closed，也確認 claim、版本及 fence 核心行為。G3-4 Core Leave 定向 Release net10.0、net48 各 39／39，Web LeaveEndpointTests 與 FileSystemPrivateAttachmentStoreTests 合併 9／9。這些仍是本機測試，不代表 D365 讀回、教會確認或 LiveGS2。CR-A-015、CR-A-012 前置持續缺少。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 13:12 G1-3 沙箱分類離線複驗

Core ActivationServiceTests Release net10.0／net48 各 48／48 通過；Web ActivationTrialSubmissionTests、ActivationRegularGatewayTests、ActivationCardReturnTests 合計 24／24 通過。這些測試使用合成 gateway，覆蓋試用建單／查詢／回跳與成功、拒絕、取消、逾時及未知結果的分類，不代表 Sinopac 沙箱實機。此輪未建立任何銀行訂單，未查詢、重建或操作未知原單。CX-004 銀行 §8.4／§8.5 書面幣別證明仍待，成功與逾時保持 Unknown。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 11:22 G4-1 F4／F5 組合接線追蹤

Release 定向帳務／D1／完整 Program composition 17／17 通過，完整 Web.Tests 2,360／2,360 通過。測試先重現 `BillingD1NotificationDispatcher` 未註冊，再補 AddLaneA 的固定 goodshepherd20／Dataverse manager／SchedulingOptions 條件註冊，並確認完整 `Program.BuildApplication` 可解析帳務 ports、D1 dispatcher 與 recipient authority；匿名 `/api/billing/current` 回 401／403。缺正式持久授權時 dispatcher 依現有 fail-closed authority 不呼叫 F5。

這是本機組合與合成驗證，不代表 CR-A-014 欄鍵已發布、F4 工作可恢復、付款事件可入帳或 LINE 已發送。正式 IBillingTransaction 欄鍵、F4 durable job、付款 outbox、transport fence、incident receipt、F5 Channel／綁定版本仍未完成。CR-A-014 欄位／key 提案已送線 C 核對。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。

## 2026-12-09 10:20 G3-2 場地資料端複驗

修正 `D365VenueBookingStore.ReadPolicy` 對 `new_needsapproval` 的 SDK 型別讀取，確認選項值以 `OptionSetValue` 解析並拒絕未知值。新增 SDK mock 成功交易讀回、交易提交後回覆遺失的原請求鍵恢復，以及時段唯一鍵競爭零部分提交案例。

Release 定向 `D365VenueBookingStoreTests` 8／8 通過；`FullyQualifiedName~Venue|FullyQualifiedName~CompositionTests` 46／46 通過；完整 Web.Tests 2,360／2,360 通過，含完整 `Program.BuildApplication` 組合與匿名場地端點 401／403。文件守門檢查 3,258 檔零失敗，變更 C# 檔 UTF-8 無 BOM／純 CRLF／檔尾 CRLF，`git diff --check` 通過。沒有 D365 連線或 LiveGS2 操作。CR-A-011 已發布欄鍵／Active key、F8/F9 同交易授權及 F12 精確清理仍待交接。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 10:29 G4-2 F4 九值相容複驗

產品 `ScheduledJobScopeValidatorTests` Release 47／47 通過，共用 `SpeechMessage.Scheduling.Tests` Release 離線 69／69 通過，排除需 LiveSQL 鎖的 `F4PlatformSqlLiveTests`。七值與九值 metadata 均被明確識別；一般工作拒絕保留、結束、欠費、暫停與未知狀態，僅符合測試教會、固定 handler 及相同原試用 GUID 本文／業務鍵的清理工作可進 handler。CX-039 通知列已確認，變更仍屬【暫定】，未改 D365 結構。CR-A-015 資料端與發布讀回、F12 清理與名額再配發仍待補。沒有外部連線或 LiveSQL 實機，外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 03:05 G1-5 持久交易冪等本機複核

新增 `D365AdminBindingStoreTests` 合成資料端狀態 fixture，模擬 D365 交易套用同值 account CAS、Contact 建立、邀請耗用、admin role assignment 與原事件 audit 後再回傳結果；另故意在同一五項交易提交後丟失呼叫回覆。兩種路徑都核對同一邀請、Contact、目前有效角色及唯一 audit；回覆遺失時以原 OperationId 恢復，重送不得再次提交。`D365AdminBindingStoreTests` Release 11／11，G1-5 分派／用途／Composition 定向 Release 58／58，完整 Web.Tests Release 2,355／2,355。

文件守門 3,258 檔零失敗；變更 C# 測試檔 UTF-8 無 BOM／純 CRLF／末尾 CRLF；`git diff --check` 通過。合成替身共釋放六個短期 lease，交易回覆不確定的 lease 標記 fault。這是本機合成 SDK 結果，不是 D365 同交易、F3 競態或 LiveGS2 證據。F12 父 Action V2 與精確清理交接仍待補，未連線外部系統。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。
## 2026-12-09 19:21 Asia/Taipei (UTC+08:00) 線 A G2-6／G1-5 離線複驗

G2-6／G1-5 具名定向 25／25、46／46；完整 Web.Tests 2,376／2,376，Core OfferingPayments net10.0／net48 各 17／17。進度頁 28／28、文件說明 3,260 檔零失敗、差異檢查通過。G2-6 CR-A-010 仍暫定且尚無 D365 發布讀回，F8 同交易財務寫入保持 fail closed；G1-5 F12 V2／精確清理交接未到，LiveGS2 未執行。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。

## 2026-12-09 21:22 Asia/Taipei (UTC+08:00) 本機複核

G4-2 定向 35／35、G3-4 Web 定向 9／9、Core Leave／TrialLifecycle net10.0 與 net48 各 63／63，文件守門 3,261 檔零失敗。資料端審查確認 CR-A-015／012 的正式 schema 與同交易權威入口未交，故不得把 Host-local 測試或舊 metadata 摘要當正式 adapter 證據。外部雙模型審查因供應商額度不足未完成，未標示為通過。

進度頁視覺檢查：此工作階段的本機瀏覽器工具回覆 "Local browser access is unavailable for this chat"，因此未能直接開啟總覽與線 A 頁面；Test-ProgressPage.cjs 28／28 通過，JavaScript 語法檢查通過。

## 2026-12-09 22:14 Asia/Taipei (UTC+08:00) G3-4 表單選項唯讀 adapter 本機複核

`D365LeaveEntryOptionsTests` Release 5／5 通過。完整 Program.BuildApplication 下的 `CompositionTests`、`LeaveEndpointTests` 與上述 adapter 測試合計 39／39 通過，零失敗、零略過。Published metadata shape 依 goodshepherd20 新鮮匯出實際欄型建構，包括 Contact `parentcustomerid` 的 Account／Contact 多目標 Lookup。測試證明同教會明確代理人投影、假別清單空白、跨教會本人及代理拒絕、重複 StaffProfile 拒絕、Pending Active key 在業務讀取前拒絕，並確認完整路由組合可解析 adapter，匿名 options 回 401／403。

仍屬 G3-4 唯讀表單選項子功能。沒有驗證完整差勤交易、F9／F4／F5 耐久 outbox、附件正式授權／保留、教會假別確認或 LiveGS2。外部雙模型審查因供應商額度不足未完成，未標示為通過。

## 2026-12-09 22:42 Asia/Taipei (UTC+08:00) G4-1／G4-2 新鮮 metadata 交叉核對

線 C 在 `test-env-d365.lock` 持有期間取得 goodshepherd20 metadata，SHA-256 `7F381956AE3E80CCA38266F1041EA2ECE0708A3165A24D49C34837132237B987`。線 A 已讀取該檔，確認四張帳務表實際 Active key 欄序及 `new_dueon`／`new_paidon` UserLocal 行為；原帳期時區快照、業務版次與 D1 開帳欄位缺席，所以本人帳單仍 fail closed。G4-2 確認世代欄及五旁表不存在；線 C CR-A-015 候選定向 21／21 通過，但 plan／verify 因 SDK TimeoutException 結束，沒有新 plan，未 apply／未寫入。這些是只讀 metadata／合成候選證據，不代表資料端已完成、LiveGS2 或 F12 實機。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 23:06 Asia/Taipei (UTC+08:00) G4-1 帳務聯絡人 Published metadata gate

新增 Published metadata gate 後，`D365BillingAuthorityTests`、`BillingEndpointsTests` 與 `CompositionTests` Release 定向 49／49 通過。紅燈測試先驗證 Pending Active key 與欄序漂移會在資料列查詢前拒絕；綠燈結果包含同教會 Contact 投影、跨教會拒絕、超量拒絕、metadata gate、DI 組合與匿名帳單路由授權邊界。gate 使用新鮮 metadata 回執確認的實際 key 順序 `(new_contactid,new_tenantid)`，並在每次讀取前核對 Primary ID／Name、UserOwned、Audit、樂觀並行、必要 Lookup 與欄位型別。

這只防止帳務聯絡人唯讀路徑在 schema/key 不符時查詢資料列，未完成 F8 持久權限讀回、帳務聯絡人更新、本人帳單時區投影、付款、F4 或 F5 權威資料端。測試使用合成 metadata／SDK，不是 D365 實機或 LiveGS2 證據。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 23:13 Asia/Taipei (UTC+08:00) G4-1 Web.Tests 全套回歸

相同 Release 候選的 Web.Tests 全套依 02 §4 明確排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 後執行，EInvoice 使用核准測試資料庫 `EInvoice_Audit_Test`。結果 2,384／2,384 通過，零失敗、零略過。文件守門 3,263 檔零失敗、進度頁 28／28、JS 語法及 `git diff --check` 通過。外部實機類別未執行，外部雙模型審查仍未完成。

## 2026-12-09 23:13 Asia/Taipei (UTC+08:00) Web.Tests 全套回歸

G4-1 Published metadata gate 納入同版完整 Web.Tests Release，依 02 §4 排除 `P7Live`、`P8Live`、`PaymentsLive`、`SqlIntegration`、`Live3P`、`LiveEI` 及 `LiveGS2`，設定核准測試資料庫 `EInvoice_Audit_Test`；結果 2,384／2,384 通過，零失敗、零略過。`check_file_documentation.py` 檢查 3,263 檔零失敗，ProgressPage 28／28，JS 語法及 `git diff --check` 通過。Live／外部整合類別未執行。這是本機 Release 回歸，不代表 D365／LINE／銀行資料端或 LiveGS2 通過；外部雙模型審查未完成。

## 2026-12-09 21:47 Asia/Taipei (UTC+08:00) G3-4 新鮮結構讀回更正

唯讀 goodshepherd20 metadata 匯出共 625 個實體，D365 9.1.49.13，組織 ID ec4d281b-bbe7-f111-8cce-00155d007916，SHA-256 為 A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568。差勤七個業務實體均已發布；八個差勤／停班日期實體均為 UserOwned、已啟用稽核及樂觀並行。七把業務 Active key 與既有清冊相符。new_blockeddate 沒有 Active key。此項更正先前稱七個實體未發布的舊紀錄。

G3-4 完整 adapter 仍缺獨立 Int64 業務版本、F9／F4／F5 同交易耐久 outbox、正式附件主體及 claim／保留權威，以及已發布的假別確認狀態。GS-D8 v1 仍待教會確認。account.new_timezone 為 String(64)，實際值仍需驗證為有效 IANA 識別字。本輪沒有 D365 寫入或 LiveGS2。外部雙模型審查因供應商額度不足未完成。
## 2026-12-09 23:49 Asia/Taipei (UTC+08:00) G3-4 Host 驗證續記

- 真實 Program.BuildApplication／Kestrel 授權 options HTTP 案例通過，200／no-store；匿名 401。
- 精確合成 SDK 路徑成功與停止清理已驗，兩個 lease Dispose、埠及暫存目錄均歸還。
- G3-4 SDK／Endpoint／Composition 定向 40／40；Web.Tests Release 2,385／2,385，零失敗／略過；檔案說明 3,263 檔零失敗；進度頁 28／28；C# 位元組檢查及 git diff --check 通過。
- Host 案例明確停用測試複本中的 F3 Channel 組態並注入真實唯讀 adapter。正式註冊由獨立 CompositionTests 覆蓋，該 Host 結果不宣稱 D365／LiveGS2。
- 差勤交易 authority、附件正式主檔／claim／保留、假別教會確認及線 C F9／F4／F5 交接仍未完成。外部雙模型審查因供應商額度不足未完成。
## 2026-12-10 00:00 Asia/Taipei (UTC+08:00) CR-A-012 暫定候選紀錄

已基於 fresh metadata 修訂 CR-A-012 欄位候選並通知線 C。此為提案文件，未改 D365 結構；正式寫入與 LiveGS2 等待已發布 schema 及可驗證同交易入口。外部雙模型審查因供應商額度不足未完成，沒有標記通過。
## 2026-12-10 00:32 Asia/Taipei (UTC+08:00) G3-2 Published metadata gate

- 場地、預約、時段鎖與 intent 四表 gate 均讀 fresh metadata，驗主鍵／名稱、Owner、Audit、Concurrency、欄型、Lookup 與 Active key 順序。
- 原 request ID／approval version／intent version 改 Guid／Int64；交易只在送出後才允許未知結果同鍵恢復。
- 負向案例覆蓋必填欄缺失、key 順序漂移、intent entity 缺席，斷言零業務列讀取／零交易及 lease 歸還。
- Store 定向 12／12、Venue／Composition 49／49、完整 Web.Tests 2,388／2,388；文件 3,263／0、進度 28／28、C# bytes 與 diff check 通過。
- CR-A-011 仍是【暫定】候選。沒有 D365 連線、寫入、部署或 LiveGS2。外部雙模型審查未完成。
## 2026-12-10 00:44 Asia/Taipei (UTC+08:00) CR-A-014 暫定候選

已將暫定帳務持久欄位候選加入 D365 變更紀錄並通知線 C，候選保留五把已發布鍵欄序。沒有寫入 D365 結構或業務資料，沒有連銀行或呼叫 LINE；此候選不是核准或發布讀回。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 00:50 Asia/Taipei (UTC+08:00) G4-2 離線複驗

TrialLifecycleTests Release net10.0 與 net48 各 24／24 通過。Lifecycle persistence adapter 與 Program composition 測試合計 35／35 通過。CR-A-015 已發布結構及受支援交易入口仍未交付，因此四個權威介面保持 fail closed。沒有連 D365、銀行或 LINE。外部雙模型審查仍未完成。
## 2026-12-10 01:05 Asia/Taipei (UTC+08:00) G1-3 沙箱終態離線複驗

Core ActivationServiceTests Release net10.0／net48 各 48／48 通過；Web ActivationTrialSubmissionTests、ActivationRegularGatewayTests 與 ActivationCardReturnTests 合計 24／24 通過。案例只使用合成 payment gateway／query，未建立永豐沙箱訂單。明確拒絕及取消符合同一原單分類；沒有已驗 TWD 證據時，成功仍為 Unknown。CX-004 原未知付款單未查詢、未重建、未重扣、未入帳或配發。成功實機待使用者提供永豐書面幣別證明，拒絕／取消新沙箱單實機回執仍待。外部雙模型審查未完成。

## 2026-12-10 13:30 G3-4 F9 typed dispatch 與 G4-1 paid-event 投遞

G3-4：共用 F9 dispatcher 已支援平台與一般教會 typed 事件。教會 Actor 由固定組織 SDK 依原 account、Channel slot、Channel 及唯一 Contact 重建；在已釋放初始 F9 lease 後執行 F8 Tenant Update 與產品預檢，再以 F9 RowVersion CAS 提交。F9 已提交而 handler 中斷時，同一 F9 卡只會再次交付原 typed event，供產品 CAS／收據冪等恢復。Core ApprovalServiceTests 80／80、Webhook ApprovalPostbackHandlerTests 34／34 通過。測試含同 Channel 兩教會隔離及 handler fault 後重播。

G4-1：新增 BillingPaidEventPublisher，讀回既存 CR-A-014 outbox，使用已發布 paymentattempt merchant-order Active key 與原 billing period 逐項核對教會、期別、金額、幣別、成功狀態及付款時間；G4-5 只有回 HandedOff 才 ack，Deferred／故障保留 Pending。組合根僅在 outbox 與 G4-5 consumer 同時可解析時註冊 IBillingEvents。付款 CAS 與 outbox Create 同交易仍 fail closed，CR-A-014 尚未 apply/readback，因此沒有 D365 paid-event writer 或 LiveGS2。

驗證：定向 Web Release 137／137、完整 Web.Tests Release 2,657／2,657，零失敗／略過；完整方案 Release build 0 errors、67 warnings；串行全方案 Release 測試 exit 0、0 failures、Deployment.Tests 42 skipped。全方案測試總數／彙總 TRX 本次未保存，不宣稱全方案零略過。文件說明檢查 3,323 檔零失敗，13 個變更 C# 檔為 UTF-8 無 BOM、CRLF、檔尾 CRLF，ProgressPage 28／28，git diff --check 通過。

未連 D365、LINE、銀行或 SQL，未執行 LiveGS2 或付款操作。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。整合遠端仍為 9794d7ee5791961576c3803276a6495aed85633f；gs2-merge.lock 此刻空閒，但整合工作樹仍有非線 A 未追蹤封存任務，依 02 §8 不作刪除／移動或整合寫入。lane-A 維持進行中。

## 2026-12-10 22:01 Asia/Taipei (UTC+08:00) G3-2 CR-A-011 Boolean 欄位型別複核

CR-A-011 對帳確認 `new_needsapproval` 是 Published Boolean。新增紅燈案例驗證舊 adapter 對 Boolean 回讀拒絕、對錯誤 Choice metadata 卻放行；修正後 Published gate 僅接受 Boolean metadata，SDK 欄值只接受 `bool`。Web `D365VenueBookingStoreTests` 13／13、Venue／Composition Release 79／79，Core `VenueBookingTests` net10.0 與 net48 各 18／18 通過。文件守門 3,323 檔零失敗，修改 C# UTF-8 無 BOM、純 CRLF、末尾 CRLF，`git diff --check` 通過。

修正已以 `G3-2 fix: 對齊場地核准布林欄位型別` 提交 `42b616809609304f9efacf8b345d9420ba44d724` 推送至 `origin/gs2/lane-a-r1-integration`。這些是合成 SDK／Host 證據。沒有新鮮 CR-A-011 Published schema／Active key 回執，F12 V2 尚未發布，未連 D365 或執行 LiveGS2；G3-2 仍進行中。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型。

## 2026-12-10 23:22 本機 G4-1 F4 檢查

F4 worker 已補限量 claim、owner／RowVersion fence、過期租約接手、八次上限轉人工核對、同原 job GUID 派送及 stale claim 拒絕。程式檢查發現共用帳務租戶驗證曾放寬欠費／暫停狀態，已縮至從持久列重建的 D12 工作；ack／retry 也先比對持久原 intent，阻擋跨教會偽造 claim。新增相應故障與隔離測試。

Release：Web.Tests 2,684／2,684；Core BillingTimelineTests net10.0／net48 各 16／16；文件說明 3,326 檔零失敗；`git diff --check` 通過。CR-A-014 schema 名稱、欄位及 Active key 與 adapter 候選不一致，已通知線 C，須在 Published readback 前對齊。G4-1 仍未結案。外部雙模型審查因供應商額度不足未完成，未呼叫 Gemini、Claude 或其執行器，未標記為外審通過。
## 2026-12-10 23:43 本機 G4-1 異常收據檢查

新增的異常收據候選依 deterministic `BillingIncident.Id` 寫唯一 EventId，先驗 Published metadata／Active key，Create 後按原鍵讀回；重播要求全部欄位一致，避免相同鍵覆蓋或合併不同診斷。新增合成 SDK 案例驗一次 Create、重播零重複列、內容衝突 fail closed 與 lease Dispose。G4-1 F4 consumer／job 欄鍵及 incident 欄鍵仍和 CR-A-014 主單有差異，已分別通知線 C，Published readback 前不啟用。

Release：帳務 authority／composition 與 F4 store／scope 115／115；完整 Web.Tests 2,685／2,685；文件說明 3,326 檔零失敗；`git diff --check` 通過。未連 D365、銀行、LINE 或執行 LiveGS2。外部雙模型審查因供應商額度不足未完成，未呼叫外部模型，未標記為通過。

## 2026-12-11 00:06 CR-A-014 F4 schema alignment review

Updated the G4-1 adapter and synthetic metadata to match the existing CR-A-014 job entity, organization ownership, Contact target, 128-character JobKey, four existing status values, claim operation, lease expiry, retry count, and single-field active JobKey key. Retry exhaustion reuses Failed and adds a proposed failure code instead of inventing a fifth status. D1 Channel and BindingVersion remain proposed fields, and dispatch stays unavailable without their published readback and F3 authority.

The aligned F4/accounting composition targeted Release set passed 115/115, full Web.Tests passed 2,685/2,685, Core BillingTimelineTests passed 16/16 on net10.0 and net48, documentation check passed for 3,326 files, and `git diff --check` passed. No D365, bank, LINE, or LiveGS2 call occurred. CR-A-014 Published readback remains missing. External dual-model review remains incomplete due to provider quota limits.


## 2026-12-11 00:06 CR-A-014 F4 schema alignment review

Updated the G4-1 adapter and synthetic metadata to match the existing CR-A-014 job entity, organization ownership, Contact target, 128-character JobKey, four existing status values, claim operation, lease expiry, retry count, and single-field active JobKey key. Retry exhaustion reuses Failed and adds a proposed failure code instead of inventing a fifth status. D1 Channel and BindingVersion remain proposed fields, and dispatch stays unavailable without their published readback and F3 authority.

The aligned F4/accounting composition targeted Release set passed 115/115, full Web.Tests passed 2,685/2,685, Core BillingTimelineTests passed 16/16 on net10.0 and net48, documentation check passed for 3,326 files, and `git diff --check` passed. No D365, bank, LINE, or LiveGS2 call occurred. CR-A-014 Published readback remains missing. External dual-model review remains incomplete due to provider quota limits.

## 2026-12-11 07:19 Asia/Taipei (UTC+08:00) G1-3 幣別證據邊界複核

- 根因：永豐 §8.4 原單 query result 曾用 ExpectedAmount.Currency 作為回覆幣別，讓 1C400 在沒有銀行幣別欄時進入成功分類。§8.5 PaymentStatusResult 同樣曾將金額預設包成 TWD Money。
- 修正：查詢關聯驗證與幣別驗證分離，VerifiedCurrency 缺省 null。永豐 §8.4 adapter 忽略未列於規格的額外 CurrencyID，不推定 TWD；§8.5 不回 PaidAmount。成功要求已驗幣別、金額與原單相符。明確拒絕只接受同原單且有拒絕代碼的證據。取消只接受同原單權威 query 的取消狀態。
- 本地檢查：Payments Release 229／229；Core ActivationServiceTests net10.0／net48 各 51／51；Web 指定付款與回跳 82／82；PaymentCallbackHost 6／6。檔案說明 3,326／0，C# 位元組及 diff check 通過。
- 外部雙模型審查因供應商額度不足未完成。依使用者指示未呼叫 Gemini、Claude、codeagent-wrapper 或 dual-model runner；不得標為外審通過。
- 未做 D365／銀行連線或沙箱交易。成功／逾時 LiveGS2 仍待 §8.4／§8.5 幣別書面證明及 F12 profile；拒絕／取消沙箱新單亦待本機核定 JesusTest profile 與 F12 fixture。

## 2026-12-12 12:46 Asia/Taipei (UTC+08:00) G2-6 本地安全與隔離複核

本地複核檢視 CR-A-010 未發布時所有新資料列操作都由 RetrieveAsIfPublished=false metadata gate 前置拒絕；信用卡只接受 Core 已驗簽且明示 TWD 的 evidence，永豐 §8.4／§8.5 缺幣別仍為 Unknown。信用卡 intent RowVersion CAS、三個原單鍵 Create 同一 ExecuteTransactionRequest，回覆遺失先釋放不確定 lease，再使用全新 lease 沿原商戶鍵和固定主鍵只讀驗證。現金與核銷必須有當次教會級權限、已讀回 F8 指派／角色／權限 RowVersion、教會、Contact、類別、草稿及來源資料列版本 CAS；每筆收費及核銷稽核同一交易，版本衝突整筆回滾。年度收據依正式 fee ID 檢查 Contact、Account、Category、Booking 關聯、TWD 與核銷時間完整性，重複主鍵或跨教會資料拒絕整頁。所有 SDK lease 仍由既有 helper 確定歸還；測試假資料只在測試案例內持有。

驗證為 Web Offering Release 44／44，D365 authority 定向 19／19，Program.BuildApplication 組合／匿名路由 60／60，Core OfferingPayments net10.0／net48 各 17／17；正式 Web Release build 零警告／錯誤，文件說明 3,344 檔通過，差異編碼 5 檔通過，git diff --check 通過。專案級測試均由線 C 提供的安全入口選取，未執行整套專案測試或 LiveGS2。

尚存條件：CR-A-010 intent／cashdraft、F8 touch 欄及支票選項尚無 Published readback，故本候選未提交、未註冊 D365 writer 或執行 LiveGS2。F8 touch 欄與支票選項候選已記入 G2-6 報告及介面補充，按 12/12 指示留待下次線 C 預檢合併送出。成功付款實機尚需永豐書面幣別證明。外部雙模型審查因供應商額度不足未完成，沒有呼叫外部模型，也沒有標記審查通過。

## 2026-12-12 14:10 G4-1 本人帳單唯讀資料端本機複核

本機檢視確認 `ReadMineAsync` 先後重驗 F8 Tenant Read，固定 goodshepherd20 組織與教會 scope，核對 Published metadata、唯一啟用 billing-contact 指派、Contact 主鍵與帳期 Lookup。付款嘗試以教會及原帳期為條件，只讀投影必要欄位，拒絕重複 row ID、attempt sequence 或商戶單號；未知付款維持 `Unknown`，不載入虛擬帳號。lease 由既有同步 helper 歸還，沒有跨請求快取或背景工作。`ReconcileOriginalAsync` 尚未接銀行權威，仍 fail closed。

線 C 安全測試入口的 Release 定向測試為 `D365BillingAuthorityTests` 52／52 與 `D365AdminBindingStoreTests` 12／12，零失敗、零略過。Web 與測試專案成功建置，只有既有 ToolUtility CS8632 警告。這是本地檢查，不是外部審查。CR-A-014 Published readback、F10、F4／F5 權威與 LiveGS2 未完成，沒有連 D365、銀行或 LINE。外部雙模型審查因供應商額度不足未完成，未呼叫 Gemini、Claude 或其執行器，未標為通過。

2026-12-13 08:03 Asia/Taipei (UTC+08:00)｜G4-1 c4416e7ad 在 goodshepherd20 的 F12 g201 通過 LiveGS2 唯讀 1／1，八項產品結構檢查及未知扣款檢視均相符。帳務權威 52／52、排程 7／7。開帳寫入、並行重送、清理、F10、已知拒絕與 F4／F5 端到端仍待驗。外部雙模型審查因供應商額度不足未完成。

07:58 初測在帳期到期欄位失敗。已對齊選填 UserLocal 到期欄，新開帳與業務讀回仍要求有效日期。排程依 Failed、次數與租約核對耗盡。異常收據依 50／50／400 欄長與三態驗證，缺已知拒絕選項。08:03 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213080331.trx，SHA-256 C9AE2D757D9864B6F6926829B0CE11D225C8B1ABC6911D8684D1B259BD423512。只讀取教會旗標、結構與系統檢視定義。

2026-12-13 08:28 Asia/Taipei (UTC+08:00)｜G4-1 20ff7f872 在 goodshepherd20 的 g201 通過 LiveGS2 2／2，帳期建立 1、重送 1、清理 1、殘留 0、銀行請求 0，八表與檢視通過。F10 原單、拒絕與組合離線通過，銀行與 F4／F5 端到端待驗。
原帳期 82e9e994-2941-375b-90ce-1cea0d50a0ff。改變人數重送保留首次快照，依原教會、主鍵、隨機方案、初始版次與狀態核對後以 RowVersion 條件清理。TRX C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213082818.trx，SHA-256 62A05D6DE7D1E201626C0B6836A1CCA5F26D1F2239C5B3A930AD37141312F291。
離線 BillingCallbackGateTests 雙目標各 10／10、BillingTimelineTests 各 18／18、原付款列拒絕 2／2、原單查詢 4／4、組合 1／1。明確拒絕仍須驗簽、原單、已知拒絕碼與金額相符。成功缺幣別維持未知。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:45 Asia/Taipei (UTC+08:00)｜G4-1 620cb410c、21230fb11、695ce74f6 補上原虛擬帳號與補繳傳輸起訖核對。帳務權威 58／58、組合 1／1、拒絕 2／2、缺開始時間 1／1 分次通過。08:41 goodshepherd20 LiveGS2 唯讀 1／1，D5 意圖與銀行端到端待驗。 08:34 唯讀 TRX SHA-256 7496B2DBBFCC0AF988DE8BBDF2F8617139EA75BCBC13CC28233721DA4B76C2A2。新增 new_attemptedon 核對後，08:41 唯讀 TRX SHA-256 2CC3FB8BFFA051CE51FFD4FCA4DF5F44A6BE90D6E84718F41EA2306B04271295。開帳重送及精確清理沿用 08:28 回執。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:54 Asia/Taipei (UTC+08:00)｜G4-1 082a7da9c 新增 D5 帳期 CAS 與首次意圖同交易。未開帳拒絕、提交失聯重播與原鍵讀回合成案例通過。帳務權威 61／61，時間軸 net10.0、net48 各 18／18。D5 實機、D8／D11 重試與 D12 欠費仍待驗。 舊資料只有第二次序號時不猜 D8 或 D11，保留查單並禁止再次扣款。回執 G4-1/a-20261213/offline 下 tests_net10.0_20261213085230.trx、tests_net10.0_20261213085249.trx、tests_net48_20261213085252.trx。文件 3,385 檔通過。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:16 Asia/Taipei (UTC+08:00)｜G4-1 bf01d0a37、b7df494c0、14d69e411。g201 欠費唯讀 1／1，D5 已開帳測試快照首次意圖 1、重播 1、清理 2、殘留 0、銀行請求 0。D12 三列版本核對與部分清償離線驗證，帳務權威 73／73、時間軸雙目標各 18／18。D8／D11、D12 寫入與銀行驗收仍待驗。

goodshepherd20 的 F12 g201 使用 2098-10 測試快照，帳期 c2a6d397-38ea-8458-a45a-5466d32a97cb，首次意圖 bd7ba7c8-f069-2653-a60b-d22f6b65ad7e。09:15 LiveGS2 1／1，兩列均按 RowVersion 同交易回收。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213091517.trx，SHA-256 3222C13C20B958E426E3316FCB0FC929078876CEE39D05B9DAF4CDA81F70C835。08:59 同目錄 tests_net10.0_20261213085936.trx，SHA-256 FBC24A7246E14FEB9329AED603AA905AFA60FEA6F7DFC307D90824F8FAA42EF2。

D12 的合成故障涵蓋傳輸未結束、試用升格、帳戶及帳期讀回漂移。部分清償仍用帳戶版本控制，欠費與暫停僅可查證及清償原單。offline 回執尾碼 091018、090845、090847。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:31 Asia/Taipei (UTC+08:00)｜G4-1 22006aa01、5c139e740。D8／D11 同原單再試時槽與拒絕歷史、差異收據及雙列版本核對離線 87／87。CR-A-019 併下次預檢，D8／D11、D12 寫入與銀行驗收待驗。

安全入口回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/offline/tests_net10.0_20261213093056.trx，SHA-256 711AC53CEF58F985E0B68A15A92ED6CB7712A0D8E38F4877468B2BC295B0781E。先前 09:26 合成重播把舊拒絕帶到新意圖，已按 Core 更正為未知。測試涵蓋跨案歷史、傳輸未關、缺欄、回覆遺失、異教會收據及查詢錯誤。兩列以同次 SDK 交易的 RowVersion 核對，歷史上限兩筆，SDK 物件限於原租約。未呼叫銀行。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:37 Asia/Taipei (UTC+08:00)｜G4-1 7b75ab8d1，goodshepherd20 g201 同帳期競爭 LiveGS2 1／1。兩個寫入者、建立 1、重複鍵 1、重播 1、清理 1、殘留 0、銀行請求 0。

2098-09 測試帳期 fc05c89b-6344-1557-80ed-8454185e104b。兩個租約讀空後同時提交，僅接受明確重複鍵，租約結束後查回原快照並核對隨機標記及版本。C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/a-20261213/tests_net10.0_20261213093720.trx，SHA-256 658BBF9EA695627142FB83DF8306DA5AD306C90B20B5BC2496C8FCF110BBCD3B。D1 收件人授權、D8／D11、D12、銀行及 F4／F5 端到端仍待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:44 Asia/Taipei (UTC+08:00)｜G4-4 1b31c2dc2，單次來源動作核對共同世代、名額與逐教會額度，離線 14／14。待 CR-A-017 快照表、來源動作、F8 與 LiveGS2，進行中。

【暫定】CR-A-017 共同來源，併下次預檢。goodshepherd20 唯讀 new_GS2ReadDashboardSources 接受 PlatformId、DataBindingId 標準小寫 D 字串，執行端須驗平台權限、組織與現行綁定，在同一一致性邊界核對已預扣額度及可用名額。回傳 OrganizationId、PlatformId、DataBindingId 同格式，Generation 正數 D19，CapturedAtUtc UTC DateTime，Complete Boolean，SlotCount、QuotaCount Int32，Slots、Quotas 為完整未分頁 EntityCollection，分別限 1000 個可用 new_channelslot 原主鍵、20000 個 account 原主鍵含 Remaining 非負 D19。缺任一組或有重複主鍵即拒絕。

安全入口 D365DashboardDataAuthorityTests，取消與錯誤均歸還租約，未連線。C:/ProgramData/SpeechMessage/evidence/gs2/G4-4/a-20261213/offline/tests_net10.0_20261213094354.trx，SHA-256 BC1A09CF08B2FC796B2D8BA84C913B1D6D4C9FA4DE2F17EB31814A7BA88C0816。外部雙模型審查因供應商額度不足未完成。

2026-12-13 09:51 Asia/Taipei (UTC+08:00)｜G1-3 86a528240，沙箱三情境的 D365 讀回案例各列出一項，離線 9／9。缺當輪 F12 清冊與 JesusTest 設定，新單拒絕與取消待驗，成功待幣別證明。

ActivationSandboxReadbackTests.cs 的 Activation_SandboxSuccess、Activation_SandboxFailure、Activation_SandboxCancel 依序用安全入口 -Live -ReadbackOnly -Organization goodshepherd20 及單一 -WorkPackage G1-3-Success、G1-3-Failure 或 G1-3-Cancel。本輪只用 -ListTests。這三案負責新單完成後的持久列核對，另須同輪銀行驗簽、頁面訊息與清理回執。未操作銀行或 D365。原未知單保持未知。

持 G1-3 測試鎖，依當輪清冊設定 GS2_G1_3_SANDBOX_{SUCCESS、FAILURE 或 CANCEL}_ 加 CODE、ACCOUNT、INTENT、AMOUNT、STARTED_UTC（UTC 秒精度，末尾 Z），拒絕另帶 STATUS、DECLINE。僅限本輪直接付款。讀回兩個替代鍵與主鍵的版本、查單時間及診斷。現有 §8.4 原單查詢僅映射已確認取消及有明示幣別的成功。拒絕須另有已驗簽的明確拒絕碼與關聯依據，不能自行推定。

安全入口 ActivationSandboxReceiptTests，C:/ProgramData/SpeechMessage/evidence/gs2/G1-3/a-20261213/offline/tests_net10.0_20261213095041.trx，SHA-256 67413EC6ACA8385B35225D8DEBF0BFAE78DBD705041B3DC806558E7DF8D2755F。外部雙模型審查因供應商額度不足未完成。

## 2026-12-13 10:40 Asia/Taipei (UTC+08:00) G4-4 dashboard source contract review

Local verification strengthened the dashboard source receipt to require an equal before/after fence, canonical UTC timestamp text, test-tenant eligibility, exact owner and Channel lookup-to-joined-primary-key matches, and active GoodShepherd2 Channel state. The directed Release runs passed D365DashboardDataAuthorityTests 30/30, fixed-host Composition 1/1, and DashboardEndpointTests 15/15. Valid synthetic source returned HTTP 200. Incomplete source remained fail-closed with HTTP 503. The file-documentation check passed for 3,386 files. No D365, bank, LINE, or LiveGS2 connection occurred.

External dual-model review remains incomplete due to provider quota limits. This local verification is not an external review approval.

## 2026-12-14 本機 G4-3 驗證

新增 `QuotaLedgerLiveTests` 正式 adapter LiveGS2 案例並提交 `92694c0be0b32ee4d2b122da59882f885fa38da2`。安全入口 Release `D365QuotaLedgerTests` 8／8 通過，TRX SHA-256 `6EC87E83B38B6C6F5A67277EFAC263D17D712ABBA269F7119A2AB21C8FE0D8D4`。LiveGS2 只完成 goodshepherd20、g201 及有效 Channel 唯讀前置，因 2026-12 月額度列缺席，在 adapter 寫入前停止，零 D365 寫入。外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-14 09:50 Asia/Taipei (UTC+08:00)｜本輪本地檢查
- G4-3 LiveGS2 自建本月額度、正式預扣重播讀回及兩表精確清理通過 1／1；D365 9.1 拒絕 TopCount 20001 後 adapter 已改主鍵分頁並增加 5,001 筆離線回歸測試。
- G3-4 同表 ExecuteTransaction 1,000 成功且清理零殘留，1,001 與 1,116 遭拒且零殘留。跨表終關仍待核定方案，未把容量測試宣稱為完整流程通過。
- G1-2 正式申請核驗欄位 LiveGS2 1／1，舊 RowVersion 重送拒絕及清理回零。
- G4-2 Published gate LiveGS2 1／1 fail closed。G4-4 唯讀 LiveGS2 1／1 回傳探測 scope 無快照；未核定平台範圍，故不計自有資料閉環。
- 文件整體說明檢查及 git diff --check 無報告錯誤。外部雙模型審查因供應商額度不足未完成，依使用者指示未呼叫外部模型，未標記審查通過。

2026-12-14 12:02 Asia/Taipei (UTC+08:00)｜依線 C 最新 Published export 對照 G1-3 `new_paymentintent` UserOwned/Audit/Concurrency、應用程式必填欄位、Account Lookup 及兩把 Active key。g201 正式 `D365ActivationIntentStore` LiveGS2 1／1，建立／讀回／舊 RowVersion 拒絕／精確清理零殘留；完整 TRX `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g1-3-refresh-20261214/tests_net10.0_20261214115948.trx`。另將 CR-A-016 交易守門限為 900 requests，定向離線 8／8，完整 TRX `D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/cr-a016-application-limit-final/tests_net10.0_20261214120101.trx`。文件守門 3,396／0。R2-A-021 已補明 RecordCashAsync 正式寫入未實機驗證，G2-6 狀態不變。依線 C 2026-12-14 10:40／11:37 回執更正 07:51 的 38 個 Lookup 歸屬；A-010 九個及 A-017 三個均 Published，沒有把 38 歸於 A-010。外部雙模型審查因供應商額度不足未完成。兩提交均已逐筆推送並讀回相同 SHA。
