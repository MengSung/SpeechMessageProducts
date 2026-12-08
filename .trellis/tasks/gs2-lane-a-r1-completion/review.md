# 本地檢查與外部審查狀態

更新時間：2026-12-08 17:48 Asia/Taipei (UTC+08:00)

## 外部審查

外部雙模型審查因供應商額度不足未完成。此任務依使用者指示暫停 Gemini、Claude 及外部模型審查流程；不得標記為雙模型通過或最終交付驗收完成。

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

## 尚待驗證

- 尚缺 CR-A-013 發布讀回後在 LiveGS2 F12 測試教會實際建立、最後席次競爭、讀回及精確清理。離線 SDK 競爭與交易形狀已驗證，不代表 D365 實機。
- 尚未以啟動中的 Kestrel Host 驗證 D365 adapter 課程讀寫請求；已用完整 `Program.BuildApplication` 註冊與 endpoint 委派測得授權拒絕，不回 503。回跳的 429 容量測試仍使用 Host-local fake store 與 fake query capacity。
- CR-A-013 旁表、Choice、Active Key 尚未取得線 C 發布讀回。本地候選不得對 D365 實際寫入或宣稱實機驗收。
- LiveGS2 F12 測試教會建立、讀回、併發與精確清理尚未執行。
