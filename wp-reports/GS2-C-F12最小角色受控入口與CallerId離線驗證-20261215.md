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
