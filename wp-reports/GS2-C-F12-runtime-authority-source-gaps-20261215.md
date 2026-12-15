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

## 2026-12-15 23:37 Asia/Taipei (UTC+08:00)｜F12 簽署包及最新 SHA 離線驗證

以既有 SPEECHMESSAGE_PLUGIN_KEYFILE 完成 F12 專案 Release 簽署與 ILRepack。金鑰檔 SHA-256 $keyHash，未讀取或記錄私鑰內容。合併成品絕對路徑 $dll，SHA-256 $dllHash，PublicKeyToken EB830E9196EC76D5。Windows Strong Name 工具 sn.exe -vf 回報有效；PluginPackaging 離線 PE 檢查 ok=true，strongName、	argetFramework、llowedReferences、
oNetStandardFacade、
oDrawing、ssemblyIdentity、12Plugin、size 均 true。此只證明簽署包形狀與簽章有效，不證明 D365 已註冊。

同 SHA 260bf04b7e9d9b8181d7828bb95110bd71591365 以共用安全入口執行 Deployment F12Parent 定向測試 95 通過、0 失敗、14 略過；TRX $deployTrx，SHA-256 $deployHash。14 略過保持未執行，不計通過。Platform F12 定向測試 301／301 通過、0 失敗／略過；TRX $platTrx，SHA-256 $platHash。兩組均為 Release 離線合成測試。

尚缺父 Action 可信 runtime evidence collector、獨立時鐘錨點 writer／高水位權威來源及受控 register／verify／rollback CLI；六項首次註冊實機證據與回滾零殘留讀回未完成。apply 維持關閉，沒有 D365 寫入。12/16 21:00 檢查點仍有風險，條件式預估 12/17 18:00，需先取得維運錨點服務權責與同輪讀回。
