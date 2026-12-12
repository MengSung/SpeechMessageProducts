# 設計

保留 SchemaDefinition 與 SchemaDeploymentEngine 的既有 plan/apply/verify 流程，在 SchemaDeploymentCli 新增一個共用 phase scope。scope 由載入的變更單 schema 完整定義目標實體與新增欄鍵，執行前驗證所有目標都是當輪 snapshot 已存在的實體，plan 僅含 CreateAttribute、CreateLookup、CreateKey 及其必要 Include 操作。任何 CreateEntity、UI、其他寫入或未知操作均拒絕。

schema parser 另加跨變更單的儲存型別規則，拒絕自訂 BigInt/UniqueIdentifier 欄型，並以既有 string 欄位長度與欄值 validator 約束版次 String(19)、GUID String(36)。不改變已發布欄位的 metadata 投影或歷史讀回相容性。

Apply SDK fault 證據由命令層一次建立，包含實際送出的 OrganizationRequest 類型、fault 數字碼與安全投影的 detail。文字欄位先對密碼、token、連線字串、Authorization、憑證樣式及常見敏感鍵做遮罩，再限制總位元組數與行數。無法確認安全的 detail 不保存，明確標記已省略。不能改變原例外、exit code、lease/lock 清理順序。

CR-A-014 已有 3 個新實體、欄位及 Active keys 的 after export，現況 SDK verify 已回 0。應把此部分成功當成新的起點，重新產生 fresh plan；不得重播舊 plan。

## 2026-12-12 共用新實體範圍

共用清冊同時支援新、舊表。Apply 先驗身份及操作白名單，再以同 SDK 租約的即時 metadata 重算原有序計畫。首寫之前保存原始基準，新增表只採本輪 CreateEntity 的正式表／主欄回應和立即擷取的原生結構及 UI，查閱雙端納入 Published 前後完整等值比較。Verify 同時驗零缺項、明列替代鍵的 Active 狀態與雙端關聯，不用尚未發布的來源偽裝已讀回。共用路由禁止 Update 與 Delete；若伺服器忽略新 Lookup 的 audit 旗標，讀回立即停止後續寫入及 PublishXml，保留已新增項供對帳。CR-A-011／CR-B-014 使用相同 CLI 路由。外部雙模型審查因供應商額度不足未完成。
