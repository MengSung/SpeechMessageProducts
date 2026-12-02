# E6 分層實作計畫

基線 `34be2997235add032f6016b0d7d8892cf70f6eae`；只在 `ei/lane-a` 工作。依 01 E6 的契約實作，不改線 B 擁有檔案，不動凍結契約除非由線 A 本包確有必要且同步擴測。

1. **分析與設計**：雙模型平行讀取 E6 規格、現有模型／SQL／服務／端點慣例與永久隔離、資料列發布、例外通知、資源生命週期要求。把可用介面和待補契約明列，不猜平台格式或 HTTP 身分來源。
2. **核心查詢與投影**：先寫測試再實作查詢、分頁與穩定排序、重複 ID fail-closed、同名異 ID 保留；加入時間軸、健康燈號、待處理摘要所需的賣方範圍查詢。所有結果以操作本地候選建立並完整驗證後一次發布。
3. **買受人偏好**：加入可測試的雜湊買方鍵及隔離持久層；只保存計畫允許欄位，明確不存在拒絕，平台 Unknown 或例外安全轉為待確認；重驗沿用伺服器提供的原始輸入，不回應或記錄完整值。
4. **中獎及對帳**：先建 LocalDB 測試，依賣方／期別／穩定發票識別做 E0504 關聯與 Y 標記；以交易與現有唯一鍵冪等建立對帳差異，讀取 source／award async stream 時只在列舉 owner 範圍消費並釋放，取消與例外不發布部分結果。
5. **ASP.NET Core API**：加入最小 `/invoicing` 路由與 DTO，主機 scope → `ISellerResolver` → scoped service；缺範圍 401，安全投影、穩定 ID 驗證後才回傳；端點不持有靜態／跨請求可變狀態。
6. **驗收及審查**：逐項執行 E6 11 項契約測試、目標 LocalDB 故障／併發／隔離測試及 02 §4 全方案閘門；跑文件、文字編碼與進度頁檢查；ClaudeOnly 按 CCG runner 複審，Critical／High 修復後重跑；完成報告與狀態，按 02 §5.2 快轉推送。

## 驗證與風險

- 賣方、租戶、呼叫者身分只接受 host-resolved scope；任何資料讀取均帶 seller scope。
- 買方載具／統編／信箱不寫入例外、一般日誌、回應或提示檔；偏好鍵必須使用有界 server-side keyed derivation，避免可逆／低熵純雜湊可枚舉。
- 重複資料列身分於實際 consumer collection 驗證；不同穩定 ID 的同名資料保留。
- SQL 以交易和唯一索引支援競爭寫入；不以應用程式鎖替代資料庫唯一性。
- DI 註冊遵循現有 hosting/scheduling owner；所有連線、命令、reader 與 async stream 有界且確定釋放。

## 離線設計決策

- **雙模型分析狀態**：已按 `AGENTS.md` 指定入口重試兩次；Claude 可用、Gemini 每次皆回 503，`dualModelComplete=false`，不得標成雙模型完成。採 Claude 分析作為單一外部意見並以本地原始契約交叉核對；待 Gemini 可用時補跑，實作不因外部服務狀態停擺。
- **平台彙總**：核心新增最小的 E6 `IPlatformSummarySource`，但不修改線 B 的 MofGateway，也不猜 E0501／SummaryResult wire 格式。無來源注入時，對帳只完成計畫已明確驗收的帳冊與發票 Missing／Extra；報告標明平台彙總第三腿待官方／線 B 契約。
- **買方偏好識別**：E6 不以未驗證請求欄位授權。服務要求呼叫端提供 server-derived opaque buyer reference，只用於定位；BuyerKey 以必填、可注入的 HMAC-SHA256 key provider 對 SellerId + reference 建立，缺 key/provider 時 fail closed。現有 `IInvoicingCallerScope` 沒有使用者身分，故本包不聲稱端到端使用者隔離已接通，並將產品提供穩定參照與秘密輪替列為整合待補。
- **偏好驗證**：只有 `PlatformVerification.DoesNotExist` 拒絕；`InvalidInput`、`Unknown`、通道失敗均寫入 Pending。呼叫端取消仍傳播；真正平台失敗將原始 `Exception` 傳至共用 diagnostics（該 owner 不輸出 Message），操作名稱固定且不含買方資料。
- **健康門檻**：閾值由不可變、必填的 `InvoicingHealthThresholds` 提供，不在 E6 偷加未核定預設。健康 DTO 保留可供主機配置／顯示的量測，不使用產品 Session／全域快取。
- **時間軸**：只投影已有的 audit／operation／attempt 可追溯事件；驗證、通知等沒有持久證據者以明確「無證據」狀態表示，不虛構事件或證據參照。
- **對帳**：來源記錄以 server-held scope 呼叫；SourceReference 使用 `SHA256(length-prefixed SourceKind, SourceId)` 固定 64 位 hex，不保存明文 SourceId。執行時區換算先遵循 `.trellis/spec/backend/church-clock-contract.md`；差異候選完整取得並驗證後以一個 SQL 交易寫入，串流在交易外讀取，取消／失敗零發布。
- **端點測試**：不引入新套件；用 `DefaultHttpContext` 直接測真實 route handler 與每條路由的 fail-closed 行為，零資料層呼叫。
