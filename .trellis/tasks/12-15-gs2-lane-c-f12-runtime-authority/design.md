# 技術設計

## 邊界

本次先補強 `F12MinimalRoleGrant.Apply` 失敗時的診斷資料，避免 AggregateException 只留下外層型別。角色指派和 CallerId 驗證仍由部署 CLI 在單次 goodshepherd20 SDK lease 內完成；helper 仍負責補償回滾，CLI 只在 ACL 封閉的回執保存 fault 明細。

## 診斷流程

每次 Apply 的 operation-local attempt 在進入 SDK 操作前更新 stage 與預期 request type。失敗時將固定名稱的診斷欄位附加至同一例外的 `Data`，不替換例外、不攜帶帳號名稱或呼叫者提供的內容。CLI 將例外樹以固定最大節點數投影到受限 JSON，對訊息與 trace 分別設上限，遞迴處理 AggregateException 與 OrganizationServiceFault.InnerFault。一般標準輸出維持固定拒絕摘要。

## 安全與生命週期

`Attempt` 只活於單次同步 Apply 呼叫，不放入 static、快取或背景工作。補償使用既有不可取消 token 並先確認本次 RoleId 和關聯。回執只能寫入既有 ACL 驗證路徑，FileStream 由 CLI 獨占並 Dispose。診斷只在受限回執保存平台原文，大小有固定上限；無法保存時維持原失敗，禁止盲目重試。

## 相容性

成功角色必須仍只含一個 Global Read 權限，拒絕者不得指派。未知 SDK fault 仍使流程失敗並回滾。現有命令參數與 CallerId finally 清空行為不變。
