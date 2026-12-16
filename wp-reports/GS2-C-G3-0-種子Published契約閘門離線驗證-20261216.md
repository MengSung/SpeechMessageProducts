# G3-0 種子 Published 契約閘門離線驗證

時間：2026-12-16 11:22 Asia/Taipei (UTC+08:00)

## 範圍與結果

本次只補強部署工具的 G3-0 種子入口。原入口已檢查 goodshepherd20 身分、測試教會旗標、四張表的 UserOwned／Audit=true／Concurrency=true 與四把 Active key，但沒有在種子資料讀取及 Create 交易前逐欄核對欄位形狀。現在以當次 `RetrieveAsIfPublished=false` metadata 核對所有種子 Create 欄位，任何欄位缺漏或型別、長度、RequiredLevel、Lookup target、Choice 值、DateOnly 行為、Audit=false 漂移均在列盤點及交易之前拒絕。

已補完整合成 SDK 負例，涵蓋 String 長度、Lookup 目標、欄位型別、Choice 值、欄位稽核、RequiredLevel、DateOnly 與缺欄。每個負例均斷言交易數為零、沒有任何種子列、亦沒有寫出 in-flight 交易回執。成功合成路徑仍驗只 Create、單一 ExecuteTransaction、95 列逐鍵讀回及重跑零增量。

## Published 結構證據

來源為 goodshepherd20 D365 9.1.49.13 最新可用唯讀快照。完整檔案路徑：

`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261216-024204-8229956-d9907a8d270743adbc010805fb9d1215\metadata.json`

SHA-256：`0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。

| 實體 | Owner／Audit／Concurrency | Active key | 已核對的種子欄位形狀 |
|---|---|---|---|
| `new_servicerole` | UserOwned／true／true | `new_ak_servicerole(new_tenantid,new_code)` | Name String(100) 必填；tenant Lookup(account) 必填；code String(50) 必填；category Choice 8 值；aliases String(200)；requiredcount Integer；isactive Choice 2 值；qualification String(200) |
| `new_conflictgroup` | UserOwned／true／true | `new_ak_conflictgroup(new_tenantid,new_code)` | Name String(100) 必填；tenant Lookup(account) 必填；code String(50) 必填；level Choice 2 值 |
| `new_conflictmember` | UserOwned／true／true | `new_ak_conflictmember(new_conflictgroupid,new_serviceroleid)` | Name String(100) 必填；tenant Lookup(account) 必填；conflictgroup Lookup(new_conflictgroup) 必填；servicerole Lookup(new_servicerole) 必填 |
| `new_leavetype` | UserOwned／true／true | `new_ak_leavetype(new_tenantid,new_code,new_version)` | Name String(100) 必填；tenant Lookup(account) 必填；code String(30) 必填；version Integer 必填；rules Memo(2000)；effectivefrom DateOnly |

所有本次種子寫入欄位皆 Published Audit=true。相同 schema 的測試固定四張表全套欄位、Choice 值與 Lookup target，不從產品程式常數自動生成 fixture。

## 測試證據

以共用安全入口執行 Release 定向測試，完整結果為 33 passed、0 failed、0 skipped：

`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\g3-seed-all-20261216\tests_net10.0_20261216111828.trx`

TRX SHA-256：`862111C264849DBA28D898BF3A5BD167B1B89C4C85191CB3B803F9767A88A390`。

部署與測試 C# 檔案已保留 UTF-8 無 BOM、CRLF 與檔尾 CRLF。此次沒有連線或寫入 D365；本報告只證明程式對合成 metadata 的守門與目前唯讀快照比對，不代表 G3-0 LiveGS2 種子已執行。

## RequiredLevel 診斷更正

線 B 先前提醒週報的 `new_gs2expiresweek` 與 `new_gs2retentionstatus` Published RequiredLevel 是 None，而其測試有一個「漂移拒絕」案例。核對完整測試後確認，fixture 的預設 Published 合成欄位為 None，案例刻意把它改成 ApplicationRequired 再驗 writer 在交易前拒絕。這是保護不升級 Published RequiredLevel 的正確測試，不表示現場契約要求 ApplicationRequired，亦不需要修改現有 Published 欄位或放寬 gate。
