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
