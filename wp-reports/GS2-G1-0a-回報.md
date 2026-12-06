# GS2 G1-0a 回報：接線盤點與骨架

- 狀態：完成（測試環境實機）
- 開始／完成：2026-12-03 19:09 Asia/Taipei (UTC+08:00)／2026-12-04 00:34 Asia/Taipei (UTC+08:00)
- 本包起點 → 原報告前 HEAD：`25aa562383fec1905d50cb86094c66ecf8cc5874` → `599449ec997fc3c74375ebf8219abfd0c20aa9a7`
- 時間盒：2 個工作天。原回合未獨立記錄實際投入的工作天數。

## 01A 驗收對照

2026-12-06 02:25 Asia/Taipei (UTC+08:00) 在隔離整合候選 `cfb89aaa66e662ac40dda28e09a2e3476e59d564` 複驗，Web Release 通過 12／12，零失敗及略過。

| 測試 | 預期 | 結果 |
|---|---|---|
| `Composition_AllLaneExtensionsRegistered` | 三條線的 Add 與 Map 各呼叫一次 | 讀 Program 原始碼核對六個入口，各一次。 |
| `Composition_ProgramCsHasOnlyLaneEntryPoints` | 使用固定接線入口及線別設定 | 核對六個接線呼叫與三份必載設定。原始碼以既有設定判斷是否補預設值。 |
| `Dispatcher_TwoHandlersSamePrefix_FailsAtStartup` | 重疊前綴使啟動失敗 | 三個重疊及巢狀前綴案例均拒絕。另驗 hosted work 尚未啟動。 |
| `Dispatcher_NoHandler_NoReply` | 無 handler 時不回覆、不推播 | 交給分派器的訊息無匹配前綴，候選 handler 呼叫次數為零。 |
| `Routes_Unauthenticated_401Or403` | 匿名白名單外 API 回 401 或 403 | 列舉目前端點及 middleware 路由，核對白名單無孤立路徑及方法。C-001 的設定路徑限 GET，回 200 且只含公開設定。C-045 另核定付款回跳限 POST，驗簽、查單額度與啟用依 G1-3。 |
| `Routes_Unimplemented_404` | 未實作 API 回 404 | 合成 Host 回 404。 |
| `Build_Net462AndNet10_Green` | Core 兩個目標框架建置通過 | 沿用下列原回合 Core Release 與全方案建置回執。 |
| `Deploy_Skeleton_ReadyOk` | 測試站 HTTPS ready 與 LIFF 首頁可達 | 原部署 `d0b86159174ee8c5f0301321c2252902a9651fda` 已驗兩條 HTTPS 路徑皆 200。後續具名測試已探索，沿用原實機回執。 |

資源檢查確認動態埠可重新綁定、背景工作停止、SDK 租約及暫存目錄歸零。本輪證據為 `G1-0a/01a-criterion-reconciliation-20261206-022355/summary.json`，SHA-256 `3A919C7CADB9109D781130E8E4EEE59A9216CE8A90A84BFE58655C34B1BE0027`，含 TRX 與原部署及建置回執雜湊。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:25 Asia/Taipei (UTC+08:00)｜接線驗收及線 A 文件候選 c1bcde450e4a9bbbe89baaef68dfe0d38d4a95e9 已從遠端 88e109a23 重建。Release 全方案串行 32 組 13,198 項通過，零失敗、零略過，建置 0 錯誤及 67 則警告。Web 離線 1,094／1,094，具名部署案例只探索，進度頁 28／28，兩個頁面已實際渲染；65 個方案專案唯一、檔案說明及異動編碼通過。回執 G1-0a/integration-candidate-c1bcde450，建置 SHA-256 4B6639E08AD49A1C6C4C59B0940D47DF06B61DF26D08F189A55FCC608751689A、測試 SHA-256 AC28FF30001CA5B8307BE637A1F0F29A405F704FC1CD04EF792EF3025F3FF672。整合工作樹仍待原修改者清理及線 C 通知。

- 2026-12-05 23:04 Asia/Taipei (UTC+08:00)｜補齊 01A 的具名 `Deploy_Skeleton_ReadyOk`。借用線 A 的 G1-0a D365 鎖，只讀固定測試站就緒與 LIFF 首頁。Web Release 離線 1,161／1,161，`LiveGS2&WP=G1-0a` 探索列出此案。本輪只建置、跑離線及探索具名入口。部署及 HTTPS 200 實機沿用原回執 `d0b861591`，已知該輪工作站直連逾時，當時於 D365APP01 以固定 SNI 完成讀回。新回執 G1-0a/readiness-discovery-20261205-230419，Web SHA-256 9F99F430BB6DC7B8DAA9DD6F0498B0F78BAE3202CB3527D22D5D4C2C6C9334DE，探索 SHA-256 C5A282E6D67911C48932487E623AC74DA2E8FC3C89878EB85A49FC0EBF556E2A。

更新：2026-12-04 00:52 Asia/Taipei (UTC+08:00)
工作包：G1-0a
線：A
分支：`gs2/lane-a`
狀態：完成（測試環境實機）。整合分支 SHA `d0b86159174ee8c5f0301321c2252902a9651fda` 已部署且已推送，遠端 SHA 一致。

## 交付

- 新增三線組合入口、教會訊息 dispatcher、線 B／C 空入口及三份空線別設定。`ap=` 是 F9 固定保留前綴，啟動驗證與事件分派均阻止 lane handler 攔截。
- Program 只增加三組 `AddLane*`／`MapLane*` 固定入口，從發佈程式目錄載入三份必要的無秘密設定。
- Web 專案參照 `GoodShepherd.Core` 與 `GoodShepherd.Hosting`，依 01A G1-0a 的 csproj Modify 項目；未註冊 1.5 Host 工作流程。
- 新增 17 個固定 LIFF index 路由。目標由固定路由鍵導出；導頁前以無憑證同源 HEAD 確認 HTML，缺頁顯示「尚未開放」。
- 新增使用 `Program.BuildApplication` 真實管線與 `127.0.0.1:0` loopback Kestrel 的 `GoodShepherd2TestHost`，每案使用獨立設定與 DI、合成 LIFF verifier、假時鐘、假推播與 A／B 教會資料，並驗證停止後 listener、租約及暫存目錄釋放。
- 接線盤點見 `GS2-G1-0a-接線矩陣.md`。

## 核定例外

- 計畫 01A 的匿名 API 通用敘述按使用者決定修正解讀（Claude 補登 C-001）。G1-0a 原核定只將唯讀 GET `/api/liff/config` 列為匿名例外；集中白名單與 EndpointDataSource 路由列舉會拒絕白名單外的匿名 API，並確認公開回應只有非秘密 LIFF 設定。既有匿名 200 契約保留。此決定已記入 `GS2-決策紀錄-線A.md`，依 01 §1 第 7 條與 F6。
- 計畫 01 §4 的 `WebApplicationFactory` 依使用者決定改採同等隔離的 Kestrel／`Program.BuildApplication` 測試 Host（Claude 補登 C-002），不新增測試套件或修改測試專案依賴。此用語修正及限制已記入 `GS2-決策紀錄-線A.md`。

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
| 合併 HEAD 全方案 Release 建置與測試 | 建置 0 error、68 warnings；一般測試 32 組件、11,846／11,846。建置 log SHA-256 `9374BAFA6AB589E182DD265C0DD3ABC154042229E2259371E8E2443EBB4DE573`；測試 log SHA-256 `3B7C1157C3CD573E9F512A162A397317C1EBD5C364C494FC500C8FD6F3CE64D4` |
| 90／進度頁資料驗證 | `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28／28；線 A JS `node --check` 通過。嘗試以瀏覽器打開工作樹 HTML 時，瀏覽器安全策略拒絕 `file:` URL，故未完成頁面目視確認；不以自動測試替代視覺驗收 |
| GoodShepherd.Core `net462`／`net10.0` 建置 | 通過，兩目標 0 warning、0 error |
| Core.Tests | `net48` 與 `net10.0` 各通過 413／413 |
| Dynamics Plugins.Tests | `net48` 通過 621／621 |
| 既有測試站部署、`/health/ready`、LIFF 首頁 | 通過。整合分支部署與 D365APP01 內固定 HTTPS／SNI 讀回見下節。後續具名 LiveGS2 案例只探索。 |
| 外部雙模型審查 | Claude 單模型審查未發現 Critical；重複組合、匿名 verbs、路由列舉、Host 失敗清理與設定測試缺口已修，並新增 F9 `ap=` 專用分派保護。最終雙模型重試時 Gemini 受 403／503 阻擋，Claude 達月度支出上限；`dualModelComplete=false`，不得登記為雙模型審查通過。逐項結果見 `.ccg/tasks/gs2-lane-a-g1/review.md` |

## 測試站部署與讀回

- 2026-12-04 00:34 Asia/Taipei (UTC+08:00)，從已推送整合分支 `d0b86159174ee8c5f0301321c2252902a9651fda` 部署專用 `GoodShepherd2Test`，測試站腳本嚴格 TLS liveness 通過；部署 Run ID `20261203T163447Z-93ff70c39558463e9ba05f47052a6850`，部署 log SHA-256 `9EAAE8E925CC0F9D107AD6D4A2B5B1D48FB921FBB4D734CCA7440306F578A956`。
- 2026-12-04 00:39 Asia/Taipei (UTC+08:00)，以 WinRM 再核對 D365APP01 身分及系統管理員權限，從該主機對固定 SNI `gs2-test.speechmessage.com.tw:9443` 做唯讀 HTTPS GET：`/health/ready` 回 200、空本文；`/liff/` 回 200、`text/html`、1258 bytes。未略過憑證驗證、未轉址、未呼叫 LINE、D365 寫入或金流。
- 部署收據已寫入 `C:\ProgramData\SpeechMessage\lanes\gs2\deployed.txt`。開發工作站直連該網域曾逾時；由已核實的 VM 本機 loopback resolve 加固定 SNI 完成測試站 HTTPS 讀回。

## 範圍與後續

本包未修改 `Approvals/` 或 `Liff/` 產品行為，未新增任何 D365 結構，亦未連正式環境。整合分支的自動化守門、測試站部署與固定 SNI HTTPS 讀回均已完成；進度頁因瀏覽器拒絕 `file:` URL 而未目視驗收，不以自動測試替代。G1-1 可先進行離線實作；`new_tenantapplication` 結構讀回與 U1 Channel 資料尚未具備時，相關實機項目依計畫標為待補。

## CX-032 合併前複驗

2026-12-06 09:15 Asia/Taipei (UTC+08:00)｜CX-032 線 A 單線守門。線 C 依 GS2-C-CX032-CLEAN-BASE-001 複驗 0b1f3f09f。線 A 在該基底的候選 92e27d52f，Git 樹 c8c98903d31805fee2b598d20d833e9ee13bbe48，Release 建置 0 錯誤、68 警告。完整離線測試 32 組 13,361 項通過，零失敗及略過。檔案說明、異動編碼、方案清冊及進度測試通過。

保留既有部署及嚴格 HTTPS 讀回，沿用其原回執。本輪驗證新增的部署具名入口可建置。 外部雙模型審查因供應商額度不足未完成。

回執 `G1-5/cx032-lane-a-gate-20261206-085847/verification.json`，SHA-256 `E7730C2694C812FD0B1EBDA3EB6ABB33AA3014DB0B31EAAA9A895B0A9928772C`。
