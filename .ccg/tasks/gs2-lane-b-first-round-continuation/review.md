# 線 B 第一輪補完本地驗證紀錄

時間：2026-12-14 05:32 Asia/Taipei (UTC+08:00)

## G2-3

- 將 Published 合約中的 Lookup 斷言限於 `new_tenantid`（Account）、`new_caretaskid`（`new_caretask`）、`new_recipientcontactid`（Contact），並分別驗證 `new_channelkey` String(20)、`new_liffid` String(128)、`new_level` Choice、`new_eventid` String(36)。
- Care 定向 Release 222／222 通過，TRX SHA-256 `B80E9893E13C9260A3612F5476D94204D9A69DDA14934E4F5AB1B0685178CA82`。
- CR-B-015 的 `new_ak_caredeliveryoutbox` Active key 欄序已由 after metadata SHA-256 `171C7D4F5F2D148B98F2676F66B7DB9014B0442BA5AC37255FDB0F0705EC9A41` 確認為 `(new_eventid,new_tenantid)`。
- goodshepherd20 Published 唯讀 3／3 通過，TRX SHA-256 `BAA34B3A49D8FF8775412EC7B6C6F60D0998634DC95EB1B4E857E4F59C4C27D3`。沒有業務列 I/O。
- F4 原事件／claim／ack 權威與 durable 同交易 owner 未驗證，Care 寫入及 F4 工作仍 fail closed，狀態維持「實機待補（資料端未接）」。

## G3-1

- 按 CR-B-007 已發布範圍移除將 reminderdispatch 欄位錯加到 `new_eventreminder` 的斷言，保留來源三表與 ReminderDispatch 獨立 gate。
- Calendar 定向 Release 48／48 通過，TRX SHA-256 `38A633EF550D3733A71BB902B54BFA792DB2F6DE96A70F1C371CD0B6A3C1C663`。
- goodshepherd20 Published 唯讀 2／2 通過，TRX SHA-256 `4320EAE8D2CDAF193252AEDE2DB6A29590A6D1F45F2B4CE70E9B7648C06121DD`。沒有業務列 I/O。
- G3-1 原來源同交易與 F4/F5 權威未驗證，正式 writer／派送依賴維持 fail closed，狀態維持「實機待補（資料端未接）」。

## 審查狀態

外部雙模型審查因供應商額度不足未完成。不得標示為通過。上述證據為本地定向 Release 與測試環境 Published 唯讀驗證，不代表本包自有資料表 LiveGS2 閉環。

## 2026-12-14 09:55 Asia/Taipei (UTC+08:00)｜G2-2 正式資料列閉環與本地檢查

- G2-2 修正提交 `7ebbfe73ad48d9863928c5c0ffa6fae9e6c4ec3f`。Weekly 安全入口 Release 113／113 通過；LiveGS2 主案例正式週報讀回 1 筆、並行兩次同結果、快照與本輪 pastoralnode／List fixtures 精確清理零殘留；失敗意圖冪等對帳 ReadbackOnly 1／1 通過。
- TRX 與 receipt 完整路徑及 SHA-256 已記於 `wp-reports/GS2-G2-2-週報統計.md` 和 `實作進度資料-線B.js`。
- 本地覆核確認日期只依 UTC 值轉台北曆日、拒絕 Local Kind、前置 fixtures 以同一 ExecuteTransaction 產生並按本輪主鍵／RowVersion 清理。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。