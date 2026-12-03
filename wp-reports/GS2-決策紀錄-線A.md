# GS2 線 A 決策紀錄

| 補記 2026-12-03 19:45 Asia/Taipei (UTC+08:00)（原事件時間未記錄） | G1-0a | 01 §4 要求 `WebApplicationFactory`，但目前 Web.Tests 沒有 MVC.Testing／TestHost 依賴，01A 未列測試專案或中央套件檔為 Modify。 | 依使用者核定，`GoodShepherd2TestHost` 使用真實 Kestrel 與 `Program.BuildApplication`，不新增套件、不修改測試 csproj。每個 Host 使用獨立組態／DI 容器，只綁 `127.0.0.1:0`，不讀機器環境或 User Secrets；假 LIFF 身分、假時鐘、假推播及 A/B 測試資料以服務覆寫注入；`IAsyncLifetime` 確定 Stop／Dispose 並斷言埠與背景工作釋放。報告註明此為 01 §4 測試 Host 用語修正。 | 使用者 2026-12-03 核定「選 1」；01 §4、01A G1-0a 與既有 Host 測試慣例。 | 測試 Host 僅為測試支援程式；若不符合已核定隔離條件，停止實機／合併並修正測試 Host，不改產品依賴。 |
| 2026-12-03 20:00 Asia/Taipei (UTC+08:00) | G1-0a | 新 dispatcher 與新 LIFF index 路由需要更新既有 `ApprovalHostingRegistrationTests.cs` 和 `liff-router.test.cjs` 的契約斷言，兩檔未列在 G1-0a Modify。 | 依 01 §1 第 7 條作最小測試調整：F9 測試仍斷言單一 queue handler，並改驗 wrapper 確實委派既有審核 handler；router 測試只新增固定 index 路由、同源缺頁顯示與資源排空案例。產品 `Approvals\`、`Liff\` 不改，所有其他測試與原契約保留。 | 01 §1 第 7 條、01A G1-0a dispatcher／router 驗收與指定改動落點。 | 若測試結果要求改產品 F9 或 F6 行為，停止並依 02 §8 記錄，不以測試放寬取代安全契約。 |

| 時間（Asia/Taipei） | 工作包 | 遇到的選擇 | 決定 | 依據 | 回復方式 |
|---|---|---|---|---|---|
| 補記 2026-12-03 19:38 Asia/Taipei (UTC+08:00)（原事件時間未記錄） | G1-0a | 01A 的匿名路由驗收要求所有 `/api/` 都回 401/403，與既有 F6 `/api/liff/config` 公開唯讀端點及匿名 200 測試衝突。 | 依使用者核定，`/api/liff/config` 是唯一匿名例外。以單一集中白名單列出該端點；測試由 `EndpointDataSource` 列舉全部 `/api/` 路由，斷言白名單外匿名回 401/403、白名單沒有未列端點、白名單只接受唯讀 GET，且匿名回應只含非秘密 LIFF 設定欄位。保留原匿名 200 測試，不改計畫原文。 | 使用者 2026-12-03 核定「G1-0a 決定」；01 §1 第 7 條與 F6 既有契約。 | 路由清冊與實際端點不符或測試失敗時不合併；修正線 A 測試與集中白名單即可回復。 |
