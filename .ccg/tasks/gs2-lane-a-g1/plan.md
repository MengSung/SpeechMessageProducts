# 執行順序

1. G1-0a 依 01A 建立三線組合入口、Webhook 訊息分派器、LIFF 固定路由表、測試主機與接線矩陣，完成該包指定測試、雙目標建置、測試站驗證與報告。
2. G1-1 依 01A 建立音訊科技 OA 申請與資格核驗流程。沒有 U1 時保留離線進度並如實標實機待補。
3. G1-2 依 01A 建立營運審核 Flex、核驗清單、核准／駁回處理與測試。
4. G1-3 依 01A 建立啟用、綁卡與生命週期流程，嚴格遵守未知付款結果查詢原單及冪等契約。只呼叫永豐沙箱。
5. G1-5 依 01A 建立管理員邀請與 Channel 綁定流程，使用線 B 交付的邀請碼介面；手機驗收依 03 §5 記錄。
6. 每包依 02 §2 執行規格、測試、報告、90、進度資料與合併流程。最後核對整合分支證據與線 A 階段狀態。

## G1-0a 已知設計議題

- 雙模型分析執行器目前只取得 Claude 輸出，Gemini 端點回報 403／503；此次分析未達雙模型完成。需在審查時再次執行規定入口並如實記錄結果。
- G1-0a 需要核實並記錄現有 F9 handler、LIFF `index.html` 目標格式、未實作頁面顯示與公開 `/api/liff/config` 路由的既有契約。匿名公開路由例外已由使用者依 01 §1 第 7 條核定，詳見 `wp-reports/GS2-決策紀錄-線A.md`；不改計畫原文。
- `GoodShepherd2TestHost` 使用真實 Kestrel／`Program.BuildApplication`，由使用者核定為 01 §4 的同等隔離測試 Host；不增加套件或修改 Web.Tests csproj，完整條件見 `wp-reports/GS2-決策紀錄-線A.md`。
- LIFF 路由不得從網址或回應本文接受新目標。F9 行為與既有 Host 生命週期必須保留。

## G1-1 執行分解

- Core：在 `GoodShepherd.Core/Onboarding/` 建立不可變申請模型、狀態、資料存取契約、申請服務、未結案防重複與核驗清單純值；Core.Tests 覆蓋並行、同一 correlation 重送、拒絕無效輸入及租戶／申請人隔離。
- Web：在 `GoodShepherd2.Web/Onboarding/` 建立 D365 adapter 與 `/api/onboarding/apply` endpoints；在 `Webhooks/AudioTech/` 建立原始本文驗簽、共用 bounded queue handoff 與 idempotent follow handler；提供 LIFF apply 頁面及 Web.Tests 合成 Kestrel 管線測試。
- 接線：Program.cs 已凍結；在 A 擁有的 `Composition/GoodShepherd2LaneComposition.cs` 現有 `AddLaneA`／`MapLaneA` 擴充點註冊服務與路由。這是 01A「Modify：無」清單漏列的必要接線，依 01 §3 歸屬及 02 §10 採最小範圍處理並寫入決策紀錄。
- 前置與實機：以 fake store 完成離線部分；CR-A-001 等待線 C 完成 `new_tenantapplication` G1 結構讀回，U1 Channel 尚待使用者。未具備時不連 LINE／D365，報告及 90 標示實機待補。
- 外部分析：依 CCG 復原入口重試兩次，Gemini 與 Claude 均未產生可用輸出；Claude 明確回報月額度限制。此包先做本地分析及測試，報告不得寫成雙模型分析通過，審查階段再依規定入口重試。
