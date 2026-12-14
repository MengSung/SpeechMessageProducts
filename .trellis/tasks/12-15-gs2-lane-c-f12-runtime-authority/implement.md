# 實作與驗證順序

1. 調整 `F12MinimalRoleGrant.Attempt`，加入有限 operation stage/request type，逐個 SDK 讀寫點在呼叫前設定。
2. 在 helper 的補償 catch 將診斷 stage/request type 附加至原始例外；回滾失敗時保留 primary 與 cleanup 例外樹。
3. 在 F12 grant CLI 加入有界巢狀 fault 投影，只寫到已通過 ACL 路徑驗證的回執，終端維持固定訊息。
4. 為 ReplacePrivilegesRoleRequest／Associate fault、回滾及診斷界限新增合成測試，確認零殘留與拒絕者零權限。
5. 以 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 串行執行 F12 定向測試及部署測試專案 Release 全套；略過不得記為通過。
6. 執行文件守門、位元組檢查、`git diff --check`，保存 TRX 和 SHA-256。
7. 在 lane-C.md 更新此次提交與下一個可驗證步驟。外部雙模型審查維持未完成。
