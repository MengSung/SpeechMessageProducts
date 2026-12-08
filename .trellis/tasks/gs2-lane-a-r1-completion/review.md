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

線 A 尚有 G2-6、G1-5、G3-2、G4-1 的整包資料端／回跳／權限 fence、組合測試與適用 LiveGS2 驗收未完成。整合工作樹仍有線 B 未提交檔案及稽核任務修改，未宣告乾淨，因此沒有執行合併或推送。共享整合遠端仍為 `b9b14090e`，線 A 分支已推送且本機／遠端同為 `b39e53f38`。`lane-A.md` 維持進行中，第一輪不可結案。

## 尚待驗證

- 尚缺 CR-A-013 發布讀回後在 LiveGS2 F12 測試教會實際建立、最後席次競爭、讀回及精確清理。離線 SDK 競爭與交易形狀已驗證，不代表 D365 實機。
- 尚未以啟動中的 Kestrel Host 驗證 D365 adapter 課程讀寫請求；已用完整 `Program.BuildApplication` 註冊與 endpoint 委派測得授權拒絕，不回 503。回跳的 429 容量測試仍使用 Host-local fake store 與 fake query capacity。
- CR-A-013 旁表、Choice、Active Key 尚未取得線 C 發布讀回。本地候選不得對 D365 實際寫入或宣稱實機驗收。
- LiveGS2 F12 測試教會建立、讀回、併發與精確清理尚未執行。
