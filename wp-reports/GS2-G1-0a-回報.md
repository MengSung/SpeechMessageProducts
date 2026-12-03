# GS2 G1-0a 回報：接線盤點與骨架

更新：2026-12-04 00:16 Asia/Taipei (UTC+08:00)
工作包：G1-0a
線：A
分支：`gs2/lane-a`
狀態：自動測試通過；待整合分支部署與測試站驗收。

## 交付

- 新增三線組合入口、教會訊息 dispatcher、線 B／C 空入口及三份空線別設定。`ap=` 是 F9 固定保留前綴，啟動驗證與事件分派均阻止 lane handler 攔截。
- Program 只增加三組 `AddLane*`／`MapLane*` 固定入口，從發佈程式目錄載入三份必要的無秘密設定。
- Web 專案參照 `GoodShepherd.Core` 與 `GoodShepherd.Hosting`，依 01A G1-0a 的 csproj Modify 項目；未註冊 1.5 Host 工作流程。
- 新增 17 個固定 LIFF index 路由。目標由固定路由鍵導出；導頁前以無憑證同源 HEAD 確認 HTML，缺頁顯示「尚未開放」。
- 新增使用 `Program.BuildApplication` 真實管線與 `127.0.0.1:0` loopback Kestrel 的 `GoodShepherd2TestHost`，每案使用獨立設定與 DI、合成 LIFF verifier、假時鐘、假推播與 A／B 教會資料，並驗證停止後 listener、租約及暫存目錄釋放。
- 接線盤點見 `GS2-G1-0a-接線矩陣.md`。

## 核定例外

- 計畫 01A 的匿名 API 通用敘述按使用者決定修正解讀。唯讀 GET `/api/liff/config` 是唯一匿名例外；集中白名單與 EndpointDataSource 路由列舉會拒絕白名單外的匿名 API，並確認公開回應只有非秘密 LIFF 設定。既有匿名 200 契約保留。此決定已記入 `GS2-決策紀錄-線A.md`，依 01 §1 第 7 條與 F6。
- 計畫 01 §4 的 `WebApplicationFactory` 依使用者決定改採同等隔離的 Kestrel／`Program.BuildApplication` 測試 Host，不新增測試套件或修改測試專案依賴。此用語修正及限制已記入 `GS2-決策紀錄-線A.md`。

## 驗證

| 驗證 | 結果 |
|---|---|
| Web.Tests Release，含匿名 API 路由與方法驗收、lane 組態解析、dispatcher、啟動衝突、Host lifecycle 與 F9 相容測試 | 通過 428／428 |
| TestHostLifecycleTests Release | 通過 2／2；Host Stopped、動態埠可重綁、SDK 租約回到零、temp root 清除、衝突 handler 在 hosted work 啟動前遭拒 |
| 全部 LIFF Node tests | 通過 122／122；whoami 預設路由不載入 routes.js，產品路由只在初始化後載入固定表 |
| Web Release 建置 | 通過，0 warning、0 error |
| 全方案 Release 建置 | 通過，0 error；Build 全方案摘要 67 warnings，完整紀錄與雜湊保存在 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-0a\solution-build-release.log`，SHA-256 `672CC67017F04A243514AD699455A618B2745A0C34AD8154399A129EB4FC87AB` |
| 全方案 Release 一般測試 | 通過 32 個測試組件、11,846／11,846；排除項完全依 02 §4，電子發票使用 `EInvoice_Audit_Test` 本機合成 LocalDB。完整紀錄 SHA-256 `AB92AE1F7C4702CF38BF38B3B08578ABB260CD31D4774D9B12D7C4C9A3D8923E` |
| rebase 後全方案 Release 建置與測試 | 建置 0 error、68 warnings；一般測試 32 組件、11,846／11,846。建置 log SHA-256 `9374BAFA6AB589E182DD265C0DD3ABC154042229E2259371E8E2443EBB4DE573`；測試 log SHA-256 `3B7C1157C3CD573E9F512A162A397317C1EBD5C364C494FC500C8FD6F3CE64D4` |
| 90／進度頁資料驗證 | `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28／28；線 A JS `node --check` 通過。嘗試以瀏覽器打開工作樹 HTML 時，瀏覽器安全策略拒絕 `file:` URL，故未完成頁面目視確認；不以自動測試替代視覺驗收 |
| GoodShepherd.Core `net462`／`net10.0` 建置 | 通過，兩目標 0 warning、0 error |
| Core.Tests | `net48` 與 `net10.0` 各通過 413／413 |
| Dynamics Plugins.Tests | `net48` 通過 621／621 |
| LiveGS2 部署、`/health/ready`、LIFF 首頁 | 尚未執行；須先合併至整合分支，依 02 §6 持鎖部署 |
| 外部雙模型審查 | Claude 單模型審查未發現 Critical；重複組合、匿名 verbs、路由列舉、Host 失敗清理與設定測試缺口已修，並新增 F9 `ap=` 專用分派保護。最終雙模型重試時 Gemini 受 403／503 阻擋，Claude 達月度支出上限；`dualModelComplete=false`，不得登記為雙模型審查通過。逐項結果見 `.ccg/tasks/gs2-lane-a-g1/review.md` |

## 範圍與後續

本包未修改 `Approvals/` 或 `Liff/` 產品行為，未新增任何 D365 結構，亦未連正式環境。自動化結果不代表測試站或手機實機完成。待完整守門、審查與整合分支部署驗收通過後，再更新 90 與線 A 進度資料並合併，之後才開始 G1-1。
