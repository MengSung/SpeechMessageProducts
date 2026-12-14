# 離線審查與外部審查狀態

## 本機檢查

- `F12MinimalRoleGrant` 定向測試 17／17 通過。
- `SpeechMessage.Dynamics.Deployment.Tests` 完整串行 Release 4,468 通過、52 略過、0 失敗。52 個略過不列為通過。
- 文件說明守門 3,434 檔、0 失敗；修改檔案 UTF-8 無 BOM、CRLF、檔尾 CRLF；`git diff --check` 通過。
- Fault injection 驗證 privilege replacement fault 保持原始型別並附 operation/request context，受限投影最多八節點、訊息 4,096 字元、trace 8,192 字元，補償後新角色、權限及指派均回到基線，拒絕者零權限。

## 外部模型審查

外部雙模型審查因供應商額度不足未完成。不得標記為已通過的雙模型審查。依使用者指示，等待額度恢復或另行通知前只做本機檢查。

## 尚未驗證

本次是離線程式與合成 SDK 測試，沒有執行 D365 角色授權、父 Action 註冊或正式 runtime authority 驗收。
