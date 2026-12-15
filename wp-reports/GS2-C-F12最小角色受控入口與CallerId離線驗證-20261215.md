# F12 最小角色受控入口與 CallerId 離線驗證

更新：2026-12-15 03:30 Asia/Taipei (UTC+08:00)

## 實作範圍

新增 `grant-f12-minimal-role` 部署命令，只允許 goodshepherd20、固定窗口確認值與 ACL 封閉的受限證據目錄。命令以 CreateNew 先保存 pending 回執，再由既有 F12 helper 唯讀確認執行者、操作者、拒絕者、單一 `prvReadnew_f12execute` 權限與根業務單位。只建立一個 F12 單權限角色，僅指派給執行者與操作者，拒絕者不指派。

建立後完整讀回角色權限、三方有效權限及關聯。另以 `OnPremiseClient.CallerId` 執行 `new_f12execute` 唯讀探測，執行者與操作者必須成功，拒絕者只接受 Dataverse access-denied fault `0x80040220`，每次探測 finally 將 CallerId 清空。正式組織於 ProductionGuard 首寫前拒絕此命令。

操作回覆不確定、CallerId 結果不符、取消或證據回執無法完成時，helper／CLI 只回收本次預先產生的 RoleId、權限與關聯，並讀回本次資源零殘留。遇到同名角色競爭時，只清理本次角色，不接管或刪除外部角色。

## 驗證結果

- `F12MinimalRoleGrantTests` Release 13／13 通過，涵蓋同名角色拒絕、角色競爭回滾、關聯回覆遺失、取消補償、CallerId 允許／拒絕及未知 fault 清除身份。完整 TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-minimal-role-grant-owned-rollback-20261215\tests_net10.0_20261215032459.trx`。
- `OrganizationsTests` Release 57／57 通過，確認正式組織在讀取確認輸入前拒絕 F12 角色指派命令。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-role-prod-guard-20261215\tests_net10.0_20261215032633.trx`。
- 部署測試專案全套 Release 4,465 通過、52 略過、0 失敗，略過不計通過。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-role-grant-final-full-release-20261215\tests_net10.0_20261215032812.trx`。
- `python tools/RepoQuality/check_file_documentation.py` 檢查 3,434 檔，0 失敗。C# 檔案為 UTF-8 無 BOM、CRLF、末尾 CRLF；`git diff --check` 通過。

## D365 狀態

本次程式、測試與文件工作沒有連線或寫入 D365，也沒有為三個測試主體指派角色、註冊 Custom API 或啟用 F12。部署命令尚未執行。下一步先在《需要你協助.md》通知線 A、B 寫入窗口開始，於窗口內執行單次角色指派並保存受限前後讀回回執。正式 runtime authority、F12 父 Action 註冊及六項首次註冊證據仍未完成，所有 F12 業務操作維持 fail closed。

外部雙模型審查因供應商額度不足未完成，不得標記為已通過。

## 2026-12-15 03:46 Asia/Taipei (UTC+08:00)｜首次最小角色窗口故障與修正

03:36:32 呼叫受控命令，受限回執先以 CreateNew 建立。D365 建立本次專用角色後，角色完整權限讀回不符合單一 F12 Read，於 `F12MinimalRoleGrant.Apply` 權限形狀檢查停止。原始部署例外日誌位於 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\SpeechMessage.Dynamics.Deployment\bin\Release\net10.0\Logs\Exception.log`，SHA-256 `0B778287938FD66A79EFBCFE750874839E2B7938A5F8DB5B179A22F28EEA15D4`，該筆 IncidentId `2c470bdbe1194221b255484c5b325cf7`，型別 `InvalidDataException`。helper 進入補償回滾，窗口於 03:37 結束。

03:38:09 唯讀 `inspect-f12-principals` 後驗證，執行者、操作者、拒絕者均為零直接角色、零有效 F12 權限，匹配 F12 權限的角色清單沒有本次角色。受限回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-033800.json`，SHA-256 `4CB15D48E085DED79A56E9F48F646D72B2AA629F218128D6452E1373ACEEB60E`。原始 grant receipt 保持 pending，不覆寫，位於 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-033536.json`。

離線修正為只對本次預先產生並成功建立的 RoleId 使用 `ReplacePrivilegesRoleRequest`，將平台帶出的初始 privilege 集合精確設為核准的單一 Global Read；讀回不精確仍走原子範圍內的精確補償，不接管既有角色。新增平台預設 privilege 注入測試。F12 定向 Release 14／14，OrganizationsTests 57／57；部署測試專案完整 Release 4,466 通過、52 略過、0 失敗。TRX `artifacts/test-results/f12-role-default-privilege-fix-20261215/tests_net10.0_20261215034146.trx`、`artifacts/test-results/f12-role-prod-guard-fix-20261215/tests_net10.0_20261215034204.trx`、`artifacts/test-results/f12-role-grant-release-final-20261215/tests_net10.0_20261215034439.trx`。此修正尚未對 D365 重試，需在新的通知窗口執行一次並驗收。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 04:15 Asia/Taipei (UTC+08:00)｜F12 第二次窗口未完成及精確補救

03:48 窗口使用 ReplacePrivilegesRoleRequest 後仍以 AggregateException 結束，受限回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-034800.json` SHA-256 `5DF2D9197CBFA93132D656EB350F4887B2A0B822A85BE1A904E75C46AA3806F3`。窗口於 03:49 關閉。04:15 的原始部署錯誤日誌 SHA-256 `EBBDD16F2A737A89C24A7D807E1C875B4DA26988C60B32A99BCD093E7F8802E4`，IncidentId `88701818e2ef41a1ad5aa9dc3d297c78`（system log 原文已另核對，ID 為 `88701818e2ef41a1ad5aa9dc3d297c78`），型別 AggregateException。

03:59 的唯讀 inventory，完整檔 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-035900.json` SHA-256 `334E865E6D48371C82011B8555F630A2BCBFA724C3A0C00286FCDFDA1350E2E1`。讀回確認三筆本次角色複本：root BU `299f2612-72a7-49c1-8a94-17cd14eceb52`、BU `b74e970c-4f34-e711-80d6-00155d00640b` 的 `65801270-590a-400d-bba3-625460c4b7be`、BU `45c65cc2-b361-ea11-8113-00155d006601` 的 `1b88d1f6-4a21-41a7-a801-e0bee094e87f`。每筆角色均有五項 privilege，其中含 F12 Read。只有執行者 systemuserid `189ac788-bcf7-f111-8cd5-00155d007916` 被指派 root BU 角色；操作者及拒絕者無該三角色，拒絕者有效 F12 為零。不得將此狀態視為授權成功。

為依核定的「任一項不過即回滾、讀回零殘留」完成補償，新增受限 `rollback-f12-failed-role` CLI，只接受 goodshepherd20 和專用窗口確認，預先核對三個固定 RoleId／BU、所有關聯只屬執行者，先移除唯一關聯，再按非根 BU 至根 BU 刪除本次角色，最後查角色及所有直接關聯均為零。沒有以角色名稱作廣泛刪除。F12 回收 helper Release 15／15， TRX `artifacts/test-results/f12-role-cleanup-helper-20261215/tests_net10.0_20261215041408.trx`；正式組織護欄 57／57，TRX `artifacts/test-results/f12-role-cleanup-prod-guard-20261215/tests_net10.0_20261215041425.trx`。目前回收 CLI 尚未執行，下一步另開通知窗口清理並讀回零殘留。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 04:25 Asia/Taipei (UTC+08:00)｜回收中斷後唯讀對帳

04:17 的 `rollback-f12-failed-role` 在取消唯一執行者關聯後，刪除角色時收到 `FaultException` 並停止；因此 04:18 關閉窗口。04:22 fresh 唯讀清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-042200.json` SHA-256 `451ADB337181BC6B3973C98F5FD233F86233AEFB767B9A1A12CBE04BAE5694F4` 顯示三個固定角色仍存在，但三個測試主體已無這些角色關聯且有效 F12 權限皆零。這是尚未完成的資料殘留，不是零殘留結案。

為釐清角色刪除 FaultException，CLI 現在在 ACL 封閉的受限回執中保存平台錯誤碼、原始訊息及 traceText（各有長度界限），一般終端及 Exception.log 不輸出原始 fault 文字。`F12MinimalRoleGrantTests` 15／15，`OrganizationsTests` 57／57 通過。下一次窗口僅重試固定角色的精確回收，先讀回角色及關聯，再以詳細 fault receipt 診斷；不得指派或註冊 F12。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 04:31 Asia/Taipei (UTC+08:00)｜角色刪除順序修正

04:27 受限 fault receipt `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-042700.json` 記錄 errorCode `-2147216372`，平台訊息原文 `Cannot delete a role that is inherited from a parent business.`。04:30 唯讀清冊確認三筆角色及 BU 複本仍在，指派維持零。故障原因是先刪除從根 BU 繼承的子 BU 角色；工具已修正為先刪 root role，再逐一讀回並跳過平台連帶移除的子複本。F12 回收 helper Release 15／15，TRX `artifacts/test-results/f12-role-parent-cleanup-order-20261215/tests_net10.0_20261215043019.trx`。此改動尚未再次對 D365 操作，下一步新通知窗口照根角色先行流程完成精確回收。外部雙模型審查因供應商額度不足未完成。


## 2026-12-15 04:34 Asia/Taipei (UTC+08:00)｜根角色優先回收順序複驗

在共用安全測試入口以 Release 串行重跑 F12MinimalRoleGrant，16／16 通過、零失敗、零略過。TRX 完整路徑為 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-role-parent-cleanup-final-20261215\tests_net10.0_20261215043359.trx。入口列印的有效篩選排除 02 §4 七類。此為離線回歸，尚未執行 D365 回收。


## 2026-12-15 04:40 Asia/Taipei (UTC+08:00)｜F12 失敗角色複本回收與唯讀零殘留讀回

04:38 首次啟動命令因重複 --org 在組織白名單入口拒絕，未建立 SDK 連線且未寫 D365，先前誤列的回執已更正。04:40 以受限 CLI 的正確參數於 goodshepherd20 窗口執行 rollback-f12-failed-role，exit=0，精確回收三筆已核對的角色複本並讀回零殘留。回收回執 C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-044000.json，SHA-256 B3414A2EC57D013F5AA7176943D1316C9B93EC06DA5E8CA5D8E3B0212E761080，狀態 verified-zero-residual，removedRoleIds=3，roleAndAssignmentReadbackZero=true。獨立唯讀清冊 C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-044100.json，SHA-256 24ECDAEC253F2ED151268C9E12459EE39AD7FD000787D450A26C426C3E7AD68A，確認三個指定帳號直接角色與有效 F12 權限皆為零、失敗 RoleId 不存在。共用鎖已釋放並公告窗口結束；沒有重新授權、註冊 Action 或啟用 F12.

外部雙模型審查因供應商額度不足未完成，未標為通過。

## 2026-12-15 04:53 Asia/Taipei (UTC+08:00)｜F12 V2 簽署套件與離線回歸

使用既有 `SPEECHMESSAGE_PLUGIN_KEYFILE`，金鑰檔 SHA-256 `F51F76B1F8987673CF756A1A470E477CD36242D1E14F76A7B7BC2DCCC3D361F8`。`dotnet build SpeechMessage.Dynamics.F12.Plugins/SpeechMessage.Dynamics.F12.Plugins.csproj -c Release -p:SpeechMessagePackagePlugin=true --no-restore` 成功，零警告／錯誤；`sn.exe -vf` 回報有效，PublicKeyToken `eb830e9196ec76d5`。簽署套件完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\plugins\f12\Release\net462\SpeechMessage.Dynamics.F12.Plugins.dll`，SHA-256 `8DF415F0F4792369107AEA542519D4274F4C2C961EF6DC359F908192C9F6CA67`。

經 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 串行定向離線重跑：F12ParentV2PluginTests 5／5，TRX `artifacts/test-results/f12-v2-package-recheck-20261215/F12ParentV2PluginTests/tests_net48_20261215045246.trx` SHA-256 `0A163A4369CD067D6C222059B55D5CA97547190D5045475E8664EEB5E3F266BA`；F12RuntimeEvidenceTests 20／20，TRX `artifacts/test-results/f12-v2-package-recheck-20261215/F12RuntimeEvidenceTests/tests_net48_20261215045253.trx` SHA-256 `D8550BB6103C05C8DC2D3EE2FEC3B973B24A62624289F40E92D569874D4D777B`；F12WindowsClockTests 10／10，TRX `artifacts/test-results/f12-v2-package-recheck-20261215/F12WindowsClockTests/tests_net48_20261215045301.trx` SHA-256 `07FB7A647AD704D26419E0B0952D7B2F82E5FDDB5D4264916EAF571C6E095CC9`。三案皆套用七類 02 §4 排除，零失敗、零略過。

以上為離線簽署與測試回執，沒有註冊／發布父 Action 或執行 D365 寫入。`F12ParentV2Plugin` 仍建立沒有 `IF12RuntimeAuthority` 的 `F12RuntimeEvidence`，故正式執行保持 fail closed。仍須實作可由伺服器權威資料證明的 runtime provider 與受控註冊／回滾入口，並取得六項首次註冊證據。外部雙模型審查因供應商額度不足未完成。
## 2026-12-15 05:33 Asia/Taipei (UTC+08:00)｜F12 角色失敗診斷補強

之前兩次角色寫入均已按既有流程回滾或精確清理，04:41 唯讀 inventory 確認三主體直接角色與有效 F12 權限均為零。本次離線修正讓 `F12MinimalRoleGrant.Apply` 在每次角色建立、權限操作、主體指派、CallerId 探測、回讀與回滾前保存固定的作業階段和 SDK request 類型；失敗時附在原始例外，不替換型別。

受限 grant receipt 現可保存最多八個巢狀例外節點，每筆訊息最多 4,096 字元、trace 最多 8,192 字元，並含 error code、HResult、作業階段和 request 類型。一般終端仍只顯示固定型別摘要，共用 Exception.log 只記外層型別／HResult／堆疊符號。新增合成 ReplacePrivilegesRoleRequest Dataverse fault，證明原 fault 可定位、本文有界、角色／權限／關聯完全回滾且拒絕者零權限。

驗證：部署專案完整串行 Release 4,468 通過、52 略過、0 失敗，略過未列通過。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-fault-diagnostic-final-20261215\tests_net10.0_20261215053244.trx`，SHA-256 `F264C50B6C18FD0C0E0C8645253CBC8AC2823EBD2516321BCEBD2FEA74A94FE4`。`tools/RepoQuality/check_file_documentation.py` 檢查 3,434 檔、0 失敗；三個修改 C# 檔為 UTF-8 無 BOM、CRLF、末尾 CRLF；`git diff --check` 通過。

未連線或寫入 D365，未註冊或啟用父 Action。下一步先以受限 grant CLI 在新公告的 goodshepherd20 寫入窗口重試一次角色指派，依 receipt 的 operation/request/fault 診斷結果決定後續；每次失敗先唯讀對帳，不盲目重送。F12 父 Action 正式 runtime authority、註冊／回滾 CLI 與六項首次註冊證據仍未完成，功能維持 fail closed。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 05:41 Asia/Taipei (UTC+08:00)｜第三次 F12 角色窗口故障與收尾

05:35 寫入窗口的 grant 回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-053500.json`，SHA-256 `9D11C14569B8E54FB1D3B604A006DB3C562A3E9AE9E34FDCB1D3D7DE5E86ECE7`，狀態為 `reconciliation-required`。失敗階段為 `assign-executor-readback`，request 為 `RetrieveMultiple`。執行期把 SDK `Guid` Lookup 值轉成 `EntityReference` 時發生 `InvalidCastException`，補償回滾也在同一讀取路徑失敗。

05:38 唯讀清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-053800.json`，SHA-256 `01803135143933074613C0C1B1D9628DBA803512A52BD9F66D19CD98E543F419`，確認新角色 `3df8cf1c-dcf9-4bdf-9af4-6d161a701d8f`（`GS2 F12 最小測試讀取`）僅指派予執行者 `189ac788-bcf7-f111-8cd5-00155d007916`。操作者及拒絕者未取得該角色，拒絕者有效 F12 權限為零。角色殘留尚未回收，不得重試授權、執行 CallerId 驗證或註冊 Action。05:41 已公告窗口結束，F12 角色／帳號相關寫入保持暫停。

下一步只做離線修正：`ReadUserRoleIds` 同時驗證並接受 Lookup 的 `Guid` 與 `EntityReference` 表示，為兩種形狀各加測試；再補只針對已確認 RoleId、名稱、BU 與唯一執行者關聯的精確回收及零殘留讀回。測試與安全入口通過後另公告清理窗口。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 05:47 Asia/Taipei (UTC+08:00)｜Lookup 型別修正與精確回收路徑驗證

`ReadUserRoleIds` 現在對 `systemuserroles` 的 `systemuserid`／`roleid` 欄位接受有效 Guid 或符合預期 logical name 的 EntityReference，並保留主體相符、非空 ID、結果有界及無重複角色等拒絕條件。固定失敗角色清冊新增本次讀回的 RoleId `3df8cf1c-dcf9-4bdf-9af4-6d161a701d8f` 與根 BU `f49a8529-c541-e611-babc-00155d006408`；回收仍要求精確名稱、業務單位及執行者唯一指派核對，不以名稱廣泛搜尋刪除。

共用安全測試入口 Release 定向執行 `F12MinimalRoleGrantTests` 18／18 通過、0 失敗、0 略過，TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-guid-lookup-cleanup-20261215\tests_net10.0_20261215054538.trx`，SHA-256 `9AC95CA40CBEA9A8802574BC568E4A71A6CA8B7770A8853C6BD0310235B4F694`。文件說明守門檢查 3,434 檔、0 失敗。這些結果為離線／合成 SDK 驗證；真實角色尚待新的 goodshepherd20 通知窗口精確回收與 Published 無殘留讀回。外部雙模型審查因供應商額度不足未完成。

## 2026-12-15 05:56 Asia/Taipei (UTC+08:00)｜失敗角色精確回收及獨立零殘留讀回

已公告並持有 `C:\ProgramData\SpeechMessage\lanes\gs2\test-env-d365.lock` 的 goodshepherd20 窗口中，`rollback-f12-failed-role` 僅按清冊核對固定 RoleId `3df8cf1c-dcf9-4bdf-9af4-6d161a701d8f`、角色名稱與根 BU，並確認唯一既有關聯屬執行者後執行精確回收。命令 exit=0，受限回收回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-055314.json`，SHA-256 `07DD39E5D556A0DF2E25D8082AE0E376DD7F61D5B5817B72E2EA3424833D8F98`，狀態 `verified-zero-residual`。

隨後執行獨立唯讀 `inspect-f12-principals`，exit=0。清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-055500.json`，SHA-256 `900A38E46E7EA8518406620901DCDE5D62D9F56222B44425BB6050501FCE7548`。指定執行者、操作者、拒絕者的直接角色數均為零，三者有效 F12 privilege 數均為零，失敗 RoleId 不存在。窗口於 05:56 結束，鎖已移除並通知 A、B。此回收不等於首次角色授權或父 Action 註冊通過。
## 2026-12-15 06:00 Asia/Taipei (UTC+08:00)｜第二次最小角色嘗試已回滾及診斷細分

05:57 在獨立公告窗口重試最小角色授權與 CallerId 驗證，grant receipt `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-055700.json` SHA-256 `B35DA1D6ABD38E245CEE32C3206DDFD090B5A50BB778630733AB39727B4F8886`。失敗階段 `readback-denied-role`，CLI 補償成功，receipt 為 `failed-rolled-back-or-readonly`。06:00 獨立唯讀清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-060000.json` SHA-256 `57CD184A14E806BD84FC687D8447B606EC64D0C7C88B603D2682204BCA1BA0C3` 確認三主體直接角色與有效 F12 權限皆為零，該次角色不存在。窗口已結束並釋放鎖。

因原 receipt 的最終驗證條件共用相同錯誤訊息，本地修正把 role privilege、三方 effective privilege 與三方 role assignment 最終檢查拆成具名拒絕原因；遇未知 Lookup 型別時只記錄屬性名與有界型別名稱，不記錄識別值。新增拒絕者有效權限漂移及未知 SDK Lookup 故障注入，驗證診斷及完整補償。共用安全入口定向 Release 20／20 通過、0 失敗、0 略過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-lookup-shape-final-20261215\tests_net10.0_20261215060517.trx`，SHA-256 `B0699423C54E0416A3E00B80C2F90A5BF8C9F6A632A804313CED6B340E19D7C3`。外部雙模型審查因供應商額度不足未完成。
## 2026-12-15 06:10 Asia/Taipei (UTC+08:00)｜第三次最小角色嘗試的具體失敗類別

06:08 的 grant receipt `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-060900.json` SHA-256 `229D40AE640322B204F4374A809A0EFE93AAB076C875C7B31E785602ECE4FD3D`，記錄失敗原因 `final-role-privilege-set-mismatch`。CLI 成功完成補償。唯讀清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-061200.json` SHA-256 `70C63ACA02E940CC313CBD505A7BF9D56448AF9E978812207141C189436FA182` 確認三個主體直接角色與有效 F12 權限皆為零，該 RoleId 不存在。窗口於 06:10 結束並釋放鎖。

為避免再把「替換請求成功回覆但 Published 權限未變」與深度／權限數不符混為一談，離線修正現會記錄受限的角色權限總數、目標 privilege 相符數及其深度，不輸出識別值；failure operation 改標示為替換後權限讀回。新增「請求成功回覆但讀回維持原集合」故障注入，驗證拒絕與回滾。共用安全測試入口 Release 21／21 通過、0 失敗、0 略過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-role-privilege-readback-final-20261215\tests_net10.0_20261215061155.trx`，SHA-256 `58B80AB8C4C9B80857CFE79AEAAE668E6AD29EFA3D1047C7DD1765B436F71FE0`。

Microsoft Learn 將 `ReplacePrivilegesRoleRequest` 說明為以 `Privileges` 內的 ID 與 depth 取代既有角色權限；目前官方頁面描述的是 Dataverse SDK 最新版，不能替代現場 D365 9.1 讀回。下一步在新的受控窗口只再驗一次具名數量／深度診斷；若仍不符，依實際數量判斷是否為平台新增預設權限或 depth／BU 契約差異，再決定工具修正，不盲目重送。
## 2026-12-15 06:24 Asia/Taipei (UTC+08:00)｜角色權限 ID／深度投影已受限測試驗證

受限失敗回執現在會保留角色權限總數及最多 16 筆 privilege ID／depth，不保存帳號識別或其他角色資料；超過 16 筆標記截斷。合成測試確認「替換呼叫成功但 Published 權限仍未變」會附上可核對的原權限 ID／深度，並在不符合契約時完整回滾。共用安全入口 Release 21／21 通過、0 失敗、0 略過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-role-privilege-id-diagnostic-verified-20261215\tests_net10.0_20261215062401.trx`，SHA-256 `A29066FE574A24F1DCCF32174DBA19B00F2C8C86418F7AA054B0772086220D0E`。文件守門 3,434 檔、0 失敗。下一窗口僅用於取得五筆實機 privilege ID／depth 清單，查明四筆額外權限來源後再更改授權流程。
## 2026-12-15 06:36 Asia/Taipei (UTC+08:00)｜確認平台預設 SharePoint 權限並加入逐項收斂候選

06:26 受限 grant 回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-062635.json` SHA-256 `81918815DD091126DFE09CDD462477033FDD95C1768375948A00E281FFE0D5B8` 顯示 D365 最終角色五筆權限均為 Global；目標 F12 Read 為 `de083f59-bd89-4d8f-ac7e-c29ebf3a694a`，另外四個 ID 為 `d71fc8d0-99bc-430e-abd7-d95c64f11e9c`、`fecbd29c-df64-4ede-a611-47226b402c22`、`cfdd12cf-090b-4599-8302-771962d2350a`、`5eb85025-363b-46ea-a77e-ce24159cd231`。Microsoft Learn 文件中這四個 GUID 對應 SharePoint Document／Data 的 Read、Write、Create 權限。現場回執仍為本機權威；本次無使用者指派，CLI 已回滾新角色，06:27 唯讀盤點 SHA-256 `A5ED8A08A7BE39AFA8FEDB886C33F773C189B79276CBD9EFE2893CB3EFDADF30` 確認三主體角色及有效 F12 權限皆為零。

離線候選現於新建角色上先送 ReplacePrivilegesRoleRequest，再按實際讀回逐項 RemovePrivilegeRoleRequest 移除所有非 F12 Global Read 權限；若目標權限缺少或深度錯誤則補正，最後在尚未指派任何主體前精確讀回單一 F12 Read。新增測試模擬四項 SharePoint 預設權限在替換後仍存在，證明四項均被移除；另注入平台拒絕移除，證明流程回滾新角色且拒絕授權。共用安全入口定向 Release 21／21 通過、0 失敗、0 略過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-sharepoint-default-privileges-final-20261215\tests_net10.0_20261215063629.trx`。

此為待實機驗證的離線候選，未重試 D365 權限修改；下一窗口只驗逐項移除後的 Published 權限是否精確為一項，失敗即回滾並讀回零殘留。外部雙模型審查因供應商額度不足未完成。
## 2026-12-15 06:50 Asia/Taipei (UTC+08:00)｜F12 最小角色實機讀回及 D365 拒絕 fault 對齊

06:42 取得的 fresh goodshepherd20 唯讀清冊 SHA-256 `D4D8A52567BD2AFD6076548F9138CEA034F10EB2F3286E4B1FD74BC1510D8E85` 確認 gs2f12exec、gs2f12op、gs2f12deny 均無直接角色。第一次新程式 grant 在拒絕者 CallerId 預期拒絕處收到 D365 明確 fault `-2147209463`（主體沒有任何角色，且缺少 `prvReadnew_f12execute`），原辨識只接受通用 access-denied code，故 fail closed 並補償回滾；獨立讀回確認三個主體直接角色與有效 F12 權限均為零。回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-064639.json` SHA-256 `1A091FD0F421A7CD82C397CEF990DB81D71E139CFB2ABD4124669E62AA5A7C57`，零殘留清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-064702.json` SHA-256 `D970BC135670B545E0DB1A1F8B198B6BA355161E134716FEA716FB5A8084DF40`。

離線修正只將上述精確 D365 fault code 納入拒絕判斷，其他 fault 仍傳出並回滾；新增 CallerId 清理測試。共用安全入口 Release 定向 22／22 通過、零略過，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-denied-caller-d365-fault-20261215\tests_net10.0_20261215064926.trx` SHA-256 `6054B4300E3B65F50699CB9F41DB186A3C8CCDA2E815514CAD5CC57E16C503D5`。文件守門 3,434 檔、零失敗；兩個 C# 檔 UTF-8 無 BOM、CRLF、末尾 CRLF，`git diff --check` 通過。

06:50 新公告窗口中重新執行一次受控最小角色 grant。CLI 回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\f12-role-grant-20261215-065001.json` SHA-256 `97773B5238CE590C5FA9DAFFDB6139B61B873688C6FDFE373D64B266FCD59337`，status=`verified`；角色 `90841dc2-95f8-4b4c-9fcb-ed02ad38eee8` 只有一項 `prvReadnew_f12execute` Global privilege，執行者及操作者 CallerId 讀取允許、拒絕者拒絕、每次探測後 CallerId 歸零。獨立盤點 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261215-065022.json` SHA-256 `3BE51FD176F133FF81DAF6DCC4AD795FA47B0106489913DA901D518B5967BCF9`，確認執行者／操作者各僅有該角色且有效 F12 權限為 1，拒絕者直接角色與有效權限皆為 0。寫入窗口已結束並通知線 A；未註冊或啟用父 Action。

鎖建立受本機執行政策拒絕，依 12/12 18:15 核定改用協作通知窗口；窗口前後通知均已寫入 `C:\ProgramData\SpeechMessage\lanes\gs2\需要你協助.md`。CR-A-016 `new_leavescopefence` 與 G3-0 46／46 依既有 Published／LiveGS2 回執跳過。G4-4 仍缺設定 owner 核定的測試站 Platform Account／DataBindingId 配對，現有拒絕及交接列維持不變。F12 runtime authority、受控父 Action 註冊／回滾與六項首次註冊證據仍未完成，功能維持關閉。外部雙模型審查因供應商額度不足未完成。


最終文件註解同步後，共用安全入口 Release 定向再次 22／22 通過、零失敗、零略過；TRX D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-denied-caller-d365-fault-final-20261215\tests_net10.0_20261215065412.trx SHA-256 966D7A95C74AA55DFB243BCEE4CCC278E9C6859BFA5907BEA0022AE66D7AF5F0.

## 2026-12-16 00:44 Asia/Taipei (UTC+08:00)｜既有 F12 測試帳號與最小角色唯讀複核

使用部署工具 `inspect-f12-principals --org goodshepherd20` 唯讀核對本次三個測試主體。完整受限清冊 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\principals-20261216-004100.json`，SHA-256 `59C5639CBA7D4ECC2330A509B1E9632609A3E237D46CF85E134528D812B994B0`。三個帳號均已啟用、非目前連線主體且 accessmode 為 User；`gs2f12exec` 與 `gs2f12op` 各僅有單一角色 `GS2 F12 最小測試讀取`，該角色只有一項 Global `prvReadnew_f12execute`；兩者有效 F12 權限各 1。`gs2f12deny` 無角色、有效 F12 權限 0。這符合既有單一讀取角色與拒絕者零權限狀態，因此本次沒有重複指派或調整角色。

此結果只驗證身分與權限，沒有呼叫父 Action、沒有 CallerId 父子交易測試，也沒有 D365 寫入。父 Action 尚未註冊／啟用，六項首次註冊證據、可信 runtime evidence collector、獨立時鐘錨點 writer／高水位來源及受控 register／verify／rollback CLI 仍未齊，apply 維持關閉。
