# 需求

把部署工具中逐變更單增加的 CLI 路由，收斂為可共用的只新增範圍，含新實體、欄位、查閱關聯及替代鍵。變更單 schema 檔案提供實體、欄位、鍵、型別及選項白名單，部署工具依當輪 Published metadata 與 plan 驗證實際操作。

套用失敗時，證據須保存失敗 SDK request 類型及不含秘密的 fault detail。未知或可能含秘密的本文不得原樣落盤。既有 CR-A-014 apply 已部分成功，禁止重送原 plan，需以 after export 及 SDK verify 對帳。

新 schema 欄位不得使用自訂 BigInt 或 UniqueIdentifier。業務版本以 19 位數字字串左補零，GUID 以 36 字元字串保存。

## 驗收條件

- 共用 scope 接受清冊明列的 CreateEntity、CreateAttribute、CreateLookup、CreateKey 及各自納入方案操作。新表主欄隨表建立；拒絕更新、刪除、重複、錯序、越界及組織不符。完成須有 goodshepherd20 Published 回執與 Active 鍵。
- 白名單由變更單 schema 定義，不新增每單專用 CLI 分支。
- 故障回執記錄 SDK request 類型與有界、經秘密遮罩的 fault detail，原始例外仍交既有錯誤回報 owner。
- CR-A-014 失敗後已讀回的結構由證據確認，不重送舊 plan。
- A、B 收到欄型及 adapter 對齊通知。
- 外部雙模型審查保持未完成，不宣告通過。
