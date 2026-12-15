# 離線審查與外部審查狀態

## 本機檢查

- `F12MinimalRoleGrant` 定向測試 21／21 通過，新增 Guid／EntityReference Lookup 雙形狀及四個固定失敗角色清理案例。
- `SpeechMessage.Dynamics.Deployment.Tests` 完整串行 Release 4,468 通過、52 略過、0 失敗。52 個略過不列為通過。
- 文件說明守門 3,434 檔、0 失敗；修改檔案 UTF-8 無 BOM、CRLF、檔尾 CRLF；`git diff --check` 通過。
- Fault injection 驗證 privilege replacement fault 保持原始型別並附 operation/request context，受限投影最多八節點、訊息 4,096 字元、trace 8,192 字元，補償後新角色、權限及指派均回到基線，拒絕者零權限。

## 外部模型審查

外部雙模型審查因供應商額度不足未完成。不得標記為已通過的雙模型審查。依使用者指示，等待額度恢復或另行通知前只做本機檢查。

## 尚未驗證

本次是離線程式與合成 SDK 測試。05:35 的角色殘留已於 05:56 精確回收並獨立讀回為零殘留。05:57 grant 嘗試也因讀回條件不符完成補償，06:00 清冊確認三主體直接角色與有效 F12 權限為零。尚未完成 D365 角色授權、父 Action 註冊或正式 runtime authority 驗收。
## 2026-12-15 14:18 Asia/Taipei (UTC+08:00) 續驗

- F12Parent 定向 Release：95 通過、14 略過、0 失敗。Deployment.Tests 完整 Release：4,475 通過、52 略過、0 失敗。Live／D365 evidence gate 的略過項目不列為通過。完整 TRX 路徑與 SHA 見 `wp-reports/GS2-C-G42-profile與整合F12進度-20261215.md`。
- 遠端分支對帳定向 Release：Connection 36、TestTenant 317、Gs2Seed 25、SchemaChangeOrderBatch 51 通過；Schema 1,187 通過、47 略過、0 失敗。TRX 及雜湊見 `wp-reports/GS2-C-R1-整合對帳與定向測試-20261215.md`。目前只驗證整合候選上的定向範圍，不代表 41 個 patch 唯一項目全數已等效。
- G4-2 設定路徑重驗：D365APP01 WinRM fault 2150859046 且 TCP 5985 不通；遠端 profile 未讀寫、未產生 GUID，未呼叫銀行。F12 父 Action 未註冊／啟用，六項實機證據及回滾讀回未完成。
- 外部雙模型審查因供應商額度不足未完成，未標記為已通過。
## 2026-12-15 14:25 Asia/Taipei (UTC+08:00) 簽署產物離線驗證

- F12 外掛 Release 封裝使用既有 `SPEECHMESSAGE_PLUGIN_KEYFILE` 金鑰，建置 0 警告、0 錯誤；`sn.exe -vf` 驗證最終 net462 DLL 簽章有效，token `eb830e9196ec76d5`，成品 SHA-256 `0FB1B3165A9743B9B4EF8317C2919C591DB74D29AC27CB3F4CB3AF74B0218024`。金鑰 SHA-256 與完整成品路徑見主工作回執。
- 不將簽章建置當成 D365 註冊證據。受控父 Action CLI 尚未完成，未註冊、未啟用；六項首次註冊實機證據及回滾讀回未完成。
- 外部雙模型審查因供應商額度不足未完成，未標記通過。

## 2026-12-15 14:55 Asia/Taipei (UTC+08:00)｜D365 重開機後與 profile 查核

- WinRM 已恢復，並確認遠端身分為 D365APP01；唯讀查詢結束後已移除遠端工作階段。
- CRM Async、Monitoring、Sandbox 仍停止，Unzip 已運作。Organization.svc WSDL 與測試站就緒端點均逾時。
- 測試站設定仍缺 PaymentProfileId。設定更新命令在執行前遭執行政策拒絕，因此未產生 GUID、未修改設定；本輪沒有銀行或 SQL 操作。
- F12 狀態不變。已簽署外掛僅完成離線驗證，父 Action 仍未註冊、未啟用。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 15:07:56 Asia/Taipei (UTC+08:00)｜整合命令政策拒絕

- 線 C 狀態回執提交 $commit 已保全在本機分支。共享整合工作樹當時乾淨，HEAD $head，且該提交是快轉後代。
- 建鎖、快轉合併與推送的整體命令遭執行政策拒絕，命令未開始。共享樹與遠端均未改變，沒有鎖建立，也未改用其他途徑。
- 舊線 C 分支的 41 筆唯一 patch 與 18 個衝突仍未處理。後續先做 F12 離線工作；外部雙模型審查仍未完成。

## 2026-12-15 15:11:03 Asia/Taipei (UTC+08:00)｜F12 離線定向測試

- 透過 Invoke-Gs2ProjectTest.ps1 執行 Platform Plugins 的 F12DataverseRuntimeAuthority，Release 7／7 通過，0 略過；TRX SHA-256 C34B0587C54386E4A1A6B4BF0E156518F23572D84306DC3B98FB5AE81EED3123。
- 同入口執行 Deployment.Tests F12Parent，95 通過、14 略過、0 失敗；TRX SHA-256 51F7602D1C04B6A7640E6D3CA20EACDFCDBE91E2DBC65D2D3CC08DF8D8A8A0EC。略過不算通過，未連 D365。
- ToolUtility/Channels/ChannelCredentialExecutor.cs(30,78) 出現 CS8632 警告，該檔未修改。
- 父 Action 仍未註冊／未啟用。Deployment CLI 尚未具可信證據收集及受控註冊路由；六項實機證據與回滾讀回仍未完成。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 21:48 Asia/Taipei (UTC+08:00)｜可信來源缺口複核

- 線 C 最新 Published export 確認 `new_f12clockauthority` 欄位與 Active key 已發布，但 schema 和 plugin 讀回程式不足以證明錨點寫入者及高水位服務是獨立、受控且本輪新鮮的權威。
- `DeploymentCli` 沒有 F12 父 Action 專用 register/apply/verify/rollback 路由。現有 `F12ParentRegistration` 只接受 typed evidence，不能由任意 CLI JSON 組裝。
- 既有 F12 五動詞核心、角色證據和合成回滾測試仍有價值，但不能替代本輪 D365 的五動詞讀回與零殘留證據。父 Action 保持未註冊／未啟用。
- 完整來源差異及條件式估計見 `wp-reports/GS2-C-F12-runtime-authority-source-gaps-20261215.md`。外部雙模型審查因額度不足未完成。未宣告安全審查或第一輪結案通過。

## 2026-12-15 22:00 Asia/Taipei (UTC+08:00)｜D365APP01 維護來源查核

- 唯讀 WinRM 核實主機為 D365APP01，已辨識的兩個服務健康排程使用相同 `ensure_d365app01_services.ps1`，SHA-256 為 `FDE5992BC219731CF5CC12C7EDCCF32FDE211C67A5857A8C44D4F1ABD2E0131F`。腳本未含 `new_f12clockauthority`、`F12Clock` 或 `ClockAnchor` 寫入路徑。
- Windows Time 與 Hyper-V Time Synchronization 服務運作，不能證明獨立 D365 錨點／高水位來源已受控或同輪更新。
- 遠端工作階段已釋放，未登入 SQL，未改排程、服務或 D365。詳細回執為 `wp-reports/GS2-C-F12-runtime-authority-source-gaps-20261215.md`。apply 仍關閉，外部雙模型審查因額度不足未完成。
