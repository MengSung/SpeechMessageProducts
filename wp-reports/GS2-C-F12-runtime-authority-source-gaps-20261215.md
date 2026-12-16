# F12 父 Action 首次註冊權威來源與執行缺口

查核時間為 2026-12-15 21:48 Asia/Taipei (UTC+08:00)。外部雙模型分析與審查依供應商額度不足的既有指示維持未完成，本文件為本機來源盤點。

## 已具備

- 線 C 整合 SHA `8dbba57a30093bdb207d9d4613922d611b0b09b2` 已包含 F12 父 Action 部署候選、typed preflight、交易註冊核心、回滾捕捉／讀回、V2 wire 重播、runtime authority 與 Windows 時鐘測試。
- `F12ParentRegistration.Apply` 已能在給定可信 typed evidence 時建立固定父 API 圖、讀回正式識別，並在失敗時依本輪建立 ID 補償。此核心尚未由正式 CLI 組合根呼叫。
- `DeploymentCli` 已有 F12 測試主體盤點、最小角色授權及失敗角色回收命令。父 Action 專用 plan/apply/verify/rollback 路由不存在；一般 schema CLI 不可替代該受控流程。
- 2026-12-15 的已簽署外掛及線 C M2–M6 離線回執可提供候選形狀與測試基線，不能作為本輪 D365 權威註冊讀回。

## 已發布時鐘錨點結構

使用 2026-12-15 唯讀 Published export `d365/snapshots/goodshepherd20/20261215-104959-0080109-6b06a24e341a4d1ba772455bef751ea1/metadata.json`，SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。快照內 `new_f12clockauthority` 為 OrganizationOwned、Audit=true、Concurrency=true，Active alternate key `new_ak_f12clockauthority(new_name)`。錨點欄位已發布，包括節點、boot GUID、epoch、anchor UTC、ticks、frequency、committed high-water UTC、valid-through UTC 與最大 wall skew。

現有 `F12ClockAuthority.ReadCommittedAnchor` 可從該表做固定節點的有界唯讀讀取。Published schema 和讀取程式只能證明欄位形狀及讀取契約，不能證明該列由何種獨立服務寫入、服務身分是否受控、同輪觀察是否新鮮，或錨點是否於同步健康時提交。此來源及其操作證據尚未具名核實，因此目前不得把該列當成已驗證的獨立時鐘權威。

## 權威來源缺口

1. CLI 尚無可信的即時證據收集器，把固定 goodshepherd20 的 WhoAmI、伺服器版本、七類名稱占用完整分頁、Published metadata、plugin/API 關聯、有效角色／權限及本輪觀察 ID 組成不可由呼叫者 JSON 偽造的證據。
2. `new_f12clockauthority` 的獨立寫入者、錨點新鮮度、高水位更新者和授權邊界未取得可核驗回執。只讀快照未提供資料列作者或服務來源；不能以本機 UTC、舊回執或測試輸入補值。
3. 尚無正式 CLI 將可信收集結果、核准的固定 manifest／已簽署 DLL、一次性寫入窗口及重算後 digest 綁成同一輪 `F12ParentRegistration.Apply` 輸入，也無獨立 verify／rollback 命令與 ACL 受限的完整原始回執。
4. 尚未在本輪 goodshepherd20 以執行者、操作者、拒絕者完成父 API 五個動詞的允許／拒絕、父子交易與故障回滾。測試帳號最小角色的先前讀回不等於 Action 首次註冊證據。
5. 因上述入口及權威來源未齊，六項首次註冊實機證據與零殘留回讀未完成。父 Action 保持未註冊、未啟用。此回合沒有 D365 寫入。

## 後續執行次序與估計

先在隔離工作樹完成 evidence collector 的輸入不可偽造、分頁完整性、錯組織及錯主體測試，再完成父 Action 專用 CLI 與回滾 fault injection。需要維運提供的最小前置是 `new_f12clockauthority` 錨點服務／執行身分、寫入與高水位更新權威、同輪錨點來源和可驗的服務讀回。該來源尚未證實前，apply 路由必須拒絕。

12/16 21:00 檢查點有風險。條件式預估為最早 2026-12-17 18:00 Asia/Taipei，前提是維運先交付上述獨立錨點來源與服務讀回，且離線 CLI 故障測試通過。若前置未交付，完成時間無法可靠預估；不以猜測時間促成註冊。

## 已知回執

- F12 來源地圖 `.trellis/tasks/12-15-gs2-lane-c-f12-runtime-authority/research/f12-parent-registration-cli-source-map.md`。
- F12 最小角色與 CallerId 實機／離線證據 `wp-reports/GS2-C-F12最小角色受控入口與CallerId離線驗證-20261215.md`。
- M2–M5 同 SHA 離線彩排 `wp-reports/GS2-C-M2-M5同SHA離線彩排複驗-20261215.md`。
- M6 同 SHA 模擬與複驗 `wp-reports/GS2-M6-彩排報告.md`。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-15 22:00 Asia/Taipei (UTC+08:00)｜D365APP01 時鐘錨點維護來源唯讀核對

以已驗 WinRM 連線檢查遠端主機名稱為 `D365APP01`。排程／服務名稱未發現 F12 或 clock-anchor 維護者。找到的 `D365-9.1 Service Health Startup` 與 `D365-9.1 Service Health Watchdog` 都執行 `ensure_d365app01_services.ps1`，檔案 SHA-256 `FDE5992BC219731CF5CC12C7EDCCF32FDE211C67A5857A8C44D4F1ABD2E0131F`，未包含 `new_f12clockauthority`、`F12Clock` 或 `ClockAnchor` 維護路徑。Windows Time 與 Hyper-V Time Synchronization 服務為 Running，但本機時間同步狀態不構成已提交到 D365 的獨立 F12 錨點或高水位來源。遠端工作階段於 `finally` 移除；未登入 SQL，未改服務、排程、檔案或 D365。此查核進一步確認獨立錨點 writer／權責與同輪讀回仍缺，F12 apply 保持關閉。

## 2026-12-15 23:37 Asia/Taipei (UTC+08:00)｜F12 簽署包及整合 SHA 離線驗證

使用既有環境變數 SPEECHMESSAGE_PLUGIN_KEYFILE 指向的既有簽署金鑰完成 F12 Release 套件建置及 ILRepack。金鑰檔 SHA-256 為 F51F76B1F8987673CF756A1A470E477CD36242D1E14F76A7B7BC2DCCC3D361F8，沒有讀取、輸出或保存私鑰內容。簽署成品絕對路徑為 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/plugins/f12/Release/net462/SpeechMessage.Dynamics.F12.Plugins.dll，檔案長度 896,000 bytes、SHA-256 B6CE71F881497C72BF44847FCE6B4C37F723C0385F8A6E87D9A7766C09BD54FF；既有 PublicKeyToken 為 EB830E9196EC76D5。此為離線封裝與簽署檢查，不代表 D365 已註冊。

同一整合 SHA 260bf04b7e9d9b8181d7828bb95110bd71591365 的 Release 定向測試結果如下。略過項不計通過。

| 測試範圍 | 結果 | 完整 TRX 路徑 | SHA-256 |
| --- | ---: | --- | --- |
| Deployment F12Parent | 95 通過、14 略過、0 失敗（109 項） | D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/f12-parent-deployment-260bf04-20261215/tests_net10.0_20261215233311.trx | F6274516B2D1690ACB6FB393A4573D3B25262A8CB761821669EA216E03086F0F |
| Platform F12 | 301／301 通過，0 失敗、0 略過 | D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/f12-platform-260bf04-20261215/tests_net48_20261215233320.trx | 041F373464509F600B8AF6D8619E8693D16B2B636169553F2D4345521C5EA89B |
| Clock F12 | 10／10 通過，0 失敗、0 略過 | D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/f12-clock-260bf04-20261215/tests_net48_20261215233847.trx | F6A94294930ADAB42214CD3AC40D2373F5342AB76B4B0F68BB9ED18BBD1D7035 |

Deployment 原始測試摘要與「已跳過」清單同存 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/test-results/f12-parent-deployment-260bf04-20261215.log；最終 14 項確為環境閘門跳過，沒有記為通過。以上是 Release 離線合成測試及簽署成品檢查，未連線或寫入 D365。

F12 父 Action 仍未註冊或啟用。可信 runtime evidence collector、獨立時鐘錨點 writer／高水位權威來源及受控 register／verify／rollback CLI 尚未完成，六項首次註冊實機證據與回滾零殘留讀回未完成，apply 維持關閉。12/16 21:00 檢查點仍有風險；條件式最早預估為 12/17 18:00，前提是先取得獨立錨點服務權責與同輪權威讀回。外部雙模型審查因供應商額度不足未完成。

## 2026-12-16 00:28 Asia/Taipei (UTC+08:00)｜線 C HEAD F12Parent 離線複驗

在線 C HEAD `7332f3de884e6445e50143bf82909d4b43938301` 使用共同安全啟動器執行 Deployment.Tests 的 `F12Parent` 定向 Release 測試。結果 95 通過、0 失敗，14 個明確略過，合計 109；略過項不計通過，包含首次註冊時鐘／零授權、發佈儲存讀回、外掛守門、父子圖讀回及回滾等證據閘門。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-lane-c-7332f3de-20261216\tests_net10.0_20261216002741.trx`，SHA-256 `FF10915D67D3638C860F0F0D400F1B5594BF8F71AD84AC51DC66296C09E6FC6C`。啟動器有效篩選排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 及 Live；本次沒有 SDK 實機連線或 D365 寫入。

建置期間另有既有 `ToolUtility/Channels/ChannelCredentialExecutor.cs(30,78)` CS8632 可空參考註記警告；F12 測試仍以 95／0／14 完成，警告不在本次改動範圍。F12 父 Action 仍未註冊或啟用，可信 runtime evidence collector、獨立時鐘錨點 writer／高水位來源及專用 register／verify／rollback CLI 未完成。六項首次註冊證據及回滾零殘留讀回仍缺，apply 維持關閉。外部雙模型審查因供應商額度不足未完成。
## 2026-12-16 00:33 Asia/Taipei (UTC+08:00)｜線 C HEAD Platform 與 Clock 離線複驗

在線 C HEAD `7332f3de884e6445e50143bf82909d4b43938301` 以共同安全啟動器串行完成 Platform Plugins 的 `F12` 定向 Release 301／301 通過、0 失敗、0 略過；TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-platform-lane-c-7332f3de-20261216\tests_net48_20261216003220.trx`，SHA-256 `B0824B1B7BCC197C0C52926F08AC82969C9968CB6ED452312E9E81B3F772B01B`。同專案 `F12WindowsClock` 定向 10／10 通過、0 失敗、0 略過；TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-clock-lane-c-7332f3de-20261216\tests_net48_20261216003151.trx`，SHA-256 `EE54B4D479264179FCFF68E0A5533762156AF57FE0C390E6B1091EAA9101F112`。10 個時鐘測試屬於 301 個 Platform 測試的子集合，不把執行次數相加宣稱為獨立測項。

這兩組都是離線合成測試，未連 D365。它們驗證程式及本機時鐘觀察行為，不證明 goodshepherd20 的獨立時鐘錨點 writer／高水位服務已提交權威資料。父 Action 未註冊／啟用，六項首註冊證據與回滾零殘留讀回未完成，apply 維持關閉。

## 2026-12-16 01:15 Asia/Taipei (UTC+08:00)｜主機恢復後的獨立錨點唯讀核查
以唯讀 WinRM 確認遠端主機為 D365APP01。MSCRMAsyncService、maintenance、Monitoring、Sandbox、Unzip、W32Time、Hyper-V Time Synchronization 均為 Running。三個相關 D365 服務維護排程只執行 `ensure_crm_service_watchdog.ps1` 或 `ensure_d365app01_services.ps1`，沒有 F12／clock-anchor writer 任務。未登入 SQL，未變更主機服務、排程、檔案或 D365。
同時以核准部署工具 `export-metadata --org goodshepherd20` 完成唯讀 Published metadata export，16,290,276 bytes，SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`；快照路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261215-171116-5643869-7ed1802a6afd42bab054090f53a10713\metadata.json`。`new_f12clockauthority` 已發布且為 OrganizationOwned、Audit=true、Concurrency=true，Active key `(new_name)`。匯出 SHA 與 12/15 成功快照相同，沒有 metadata 變更。詳細受限回執 `C:\ProgramData\SpeechMessage\evidence\gs2\F12\runtime-source-check-20261216-0115.json`，SHA-256 `174807DC6ED4C298D74CB688A71F491F462069398C368271E8EAD561941AC653`。
這證明 D365 SDK 及主機服務可用，不證明錨點列有本輪新鮮高水位、獨立 writer 已部署，或時鐘 authority 已成功讀回；目前未發現 writer 任務，F12 register/apply 仍不得執行。
## 2026-12-16 01:16 Asia/Taipei (UTC+08:00)｜F12 錨點 writer 檔案來源有限範圍搜尋
以唯讀 WinRM 在 D365APP01 搜尋 `C:\D365IFD` 與 `C:\ProgramData\SpeechMessage`。檢查名稱含 F12／Clock／Anchor 的檔案，以及最多 2 MiB 的 `.ps1`、`.config`、`.json` 內容是否含 `new_f12clockauthority`、`F12ClockAnchor`、`clock-anchor` 或 `CommittedHighWaterUtc`。結果為零筆；原始查詢摘要 `C:\ProgramData\SpeechMessage\evidence\gs2\F12\clock-writer-file-search-20261216-0116.json`，SHA-256 `38EA3B6FC10D33C7C44BE1432747EDE7DCA87E652FE06DD2F969EFDAC1FD187E`。
此結果範圍限兩個目錄、指定檔案副檔名與大小上限，不推論其他安裝目錄、服務內嵌程式或遠端維運系統不存在 writer。結合排程／服務盤點，目前沒有可核實的獨立錨點 writer 與高水位來源；需取得該來源及正式讀回後才能完成可信 collector 與首註冊。未登入 SQL，未變更主機或 D365。
## 2026-12-16 01:19 Asia/Taipei (UTC+08:00)｜目前 HEAD 的 F12Parent 離線定向複驗
目前線 C HEAD `f1a06e27e` 使用共用啟動器 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行 Deployment.Tests `F12Parent`，有效篩選為 `FullyQualifiedName~F12Parent` 並排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2、Live。結果 95 通過、0 失敗、14 略過，略過均不計通過；TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-lane-c-f1a06e27-20261216\tests_net10.0_20261216011849.trx`，197,437 bytes，SHA-256 `D2C8951EFD763C88CC3CA7C7073387D78A4B94F542D3C2F10A47137641202D02`。建置有既有 `ChannelCredentialExecutor.cs(30,78)` CS8632 警告，該檔未修改。本次只有離線測試，沒有 SDK 實機連線或 D365 寫入；首次註冊、時鐘權威、14 個略過閘門及六項實機證據仍未完成。
## 2026-12-16 08:05 Asia/Taipei (UTC+08:00)｜線 C HEAD F12Parent 離線複驗
線 C HEAD `f67344028e076bb47b8f807caef14c5be8472893` 透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行 `SpeechMessage.Dynamics.Deployment.Tests` 的 `F12Parent` Release 定向測試，結果 95 通過、14 略過、0 失敗。有效篩選為 `FullyQualifiedName~F12Parent` 並排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 與 Live；略過不計通過。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12parent-f67344028-20261216-0800\tests_net10.0_20261216080340.trx`，SHA-256 `76260F9F8BF53D9532DAA4FAD0112DC24623B3ED81AAFFAF76CFC4CA55F42B83`。既有 `ChannelCredentialExecutor.cs(30,78)` CS8632 警告仍出現，非本次修改。
本次只執行離線測試，沒有 D365 連線或寫入。F12 父 Action 尚未註冊／啟用；獨立時鐘錨點 writer 與本輪高水位來源不存在可核實回執，可信 runtime collector 及受控 register／verify／rollback CLI、六項首次註冊與 rollback 零殘留證據未完成，故 apply 維持關閉。外部雙模型審查因供應商額度不足未完成。


## 2026-12-16 09:45 Asia/Taipei (UTC+08:00)｜責任與條件式工時細分

| 缺項 | 可負責者 | 條件式估時 | 邊界／前置 |
| --- | --- | ---: | --- |
| 獨立時鐘錨點 writer、受控服務身分與高水位來源 | 維運提供既有可信時間源／服務身分；線 C 可接線及實作測試 VM writer | 若來源、協定與服務身分已提供，C 約 4–6 小時；VM 安裝及驗證另需 2–4 小時 | 可以在使用者核准安裝後由 C 建立測試 VM writer，但前提是有獨立於該 VM 本機時鐘的可信來源、專用服務身分與寫入 ACL。只安裝 Windows 時間或由本機 UTC 自寫 D365 都不能構成獨立權威。現場查核未找到既有來源，所以目前不執行安裝，也不能對全新權威來源可靠估時。 |
| 可信 runtime evidence collector | 線 C | 4–6 小時 | 固定 goodshepherd20 SDK lease；即時收集 WhoAmI／伺服器版本、七類完整占名、Published metadata、plugin/API、有效權限及獨立錨點觀察；呼叫者 JSON 不可作權威。可先離線完成與合成故障測試。 |
| register／verify／rollback 專用 CLI | 線 C | collector、writer 與服務 ACL 齊備後 6–8 小時 | 固定簽署 DLL／manifest、新建立 ID、一輪寫入不確定時禁止重送；獨立核讀與按本輪 ID 精確回滾。離線核心可先做，沒有可信現場資料時 apply 預設拒絕。 |
| 六項現場閘門、五動詞 caller allow／deny、交易 rollback 及零殘留 | 線 C 執行，維運提供 writer／服務觀察；測試帳號由使用者已建立 | 前置全齊後 4–8 小時 | 歷史 9.1 capability、V2 wire replay、五父 API 精確圖、Published response shape、identity／metadata、pipeline／privilege／transaction 逐項留實機證據；任一失敗即回滾且獨立讀回零殘留。這些證據目前未完成，不以離線測試或 skipped 閘門替代。 |

這些工時是依賴明確的條件式估算，未把維運尚未找到的獨立權威來源當作已到位。F12 父 Action 仍未註冊／未啟用，apply 保持關閉。外部雙模型審查因供應商額度不足未完成。


## 2026-12-16 09:58 Asia/Taipei (UTC+08:00)｜整合 SHA F12 離線定向複驗

在線 C／整合 SHA `c25a056af17e4d36d5b3aea2d7720ce567c52330` 使用共同安全啟動器 `Invoke-Gs2ProjectTest.ps1` 串行執行 F12 定向 Release 測試；有效篩選排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 及 Live，沒有 SDK 實機連線或 D365 寫入。

| 測試範圍 | 結果 | TRX 完整路徑 | SHA-256 |
| --- | ---: | --- | --- |
| Deployment F12Parent | 95 通過、14 略過、0 失敗（109） | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12parent-c25a056-20261216\tests_net10.0_20261216095649.trx` | `29633B85AA023E5C7B7AA0B0ACF4D7369B212E0DB53426A10A8FA8A2656AB8E1` |
| Platform F12 | 301／301 通過 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-platform-c25a056-20261216\tests_net48_20261216095700.trx` | `9C081CC7A8FC8553A42BE16EB0F5632FA0CE6A0272B0E178D20FBB6721DF6063` |
| Windows clock F12 | 10／10 通過；為 Platform 301 測試中的子集合，不另加總 | `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-clock-c25a056-20261216\tests_net48_20261216095707.trx` | `A612BCAAEE2EA6DB7CE6BE20038555CA209136D43928192319ED995AC8484F11` |

Deployment F12Parent 的 14 個環境證據閘門維持略過，不計通過；它們需要可信獨立時鐘來源、伺服器現場身份／metadata／權限與交易證據。最初 Windows PowerShell 5.1 invocation 在 `#requires PowerShell 7` 檢查前置被拒，未啟動測試；改由 `pwsh.exe` 呼叫同一安全入口後完成以上回合。這輪測試不能證明獨立 clock writer、高水位、runtime collector、受控 register／verify／rollback CLI 或六項首次註冊實機證據已完成。父 Action 仍未註冊／未啟用，apply 維持關閉；外部雙模型審查因供應商額度不足未完成。
