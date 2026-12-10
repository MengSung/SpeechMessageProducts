# G2-4 已發布年度鍵離線契約

2026-12-11 Asia/Taipei（UTC+08:00）依線 B 完整 G2-4 報告與 2026-12-10 13:54 的新鮮 goodshepherd20 Published metadata 回執續作。該回執記錄快照 `d365/snapshots/goodshepherd20/20261210-055330-4476235-61e4f2589a634bc0825d6de6172596da/metadata.json`，SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`。其中 `new_greetinglog` 的 `new_ak_greetinglog` Active key 欄序為 `(new_contactid,new_eventtype,new_tenantid,new_year)`。

## 離線變更

`D365GreetingSchemaCapability` 的年度 key gate 已依該已發布欄序更新。合成 SDK fixture 現在使用相同的 Active key 欄序，並增加仍 Active 但欄序錯誤的負向案例。正向案例只證明 schema capability 能辨識目前記錄的欄鍵，不代表本輪重新讀取 D365，也不宣稱祝福功能可操作。

Release 定向 `D365GreetingSchemaCapabilityTests` 通過 8／8，零失敗、零略過。測試使用合成 WhoAmI、metadata、SDK lease，斷言只讀 metadata、零資料寫入及租約 Dispose。舊順序負向案例確保欄序不符仍拒絕年度 schema readiness。

## 尚未滿足的接線前置

同一份 2026-12-10 回執記錄 Contact 未發布 `new_gs2blessingenabled`。此外，G2-4 報告仍列出缺少有效偏好 ACL／同事件稽核、教會政策、適用同意、有效角色與同 Channel 綁定、正式卡片清冊及前一年已接受卡權威、跨程序每日原子額度、F5 原 claim 與未知結果對帳。這些 owner／契約未提供前，不新增或註冊 D365 plan authority、Greeting writer、dispatch delivery 或 F4 handler，也不使用空 handler 取代實作。

沒有連線 D365、SQL 或 LINE，沒有部署或資料寫入。此工作僅修正離線 Published-key contract 與拒絕路徑測試。
