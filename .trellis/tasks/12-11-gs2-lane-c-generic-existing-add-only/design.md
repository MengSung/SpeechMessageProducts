# 設計

保留 SchemaDefinition 與 SchemaDeploymentEngine 的既有 plan/apply/verify 流程，在 SchemaDeploymentCli 新增一個共用 phase scope。scope 由載入的變更單 schema 完整定義目標實體與新增欄鍵，執行前驗證所有目標都是當輪 snapshot 已存在的實體，plan 僅含 CreateAttribute、CreateLookup、CreateKey 及其必要 Include 操作。任何 CreateEntity、UI、其他寫入或未知操作均拒絕。

schema parser 另加跨變更單的儲存型別規則，拒絕自訂 BigInt/UniqueIdentifier 欄型，並以既有 string 欄位長度與欄值 validator 約束版次 String(19)、GUID String(36)。不改變已發布欄位的 metadata 投影或歷史讀回相容性。

Apply SDK fault 證據由命令層一次建立，包含實際送出的 OrganizationRequest 類型、fault 數字碼與安全投影的 detail。文字欄位先對密碼、token、連線字串、Authorization、憑證樣式及常見敏感鍵做遮罩，再限制總位元組數與行數。無法確認安全的 detail 不保存，明確標記已省略。不能改變原例外、exit code、lease/lock 清理順序。

CR-A-014 已有 3 個新實體、欄位及 Active keys 的 after export，現況 SDK verify 已回 0。應把此部分成功當成新的起點，重新產生 fresh plan；不得重播舊 plan。
