# G3-3 預設種子持久欄位盤點

2026-12-09 03:01 Asia/Taipei (UTC+08:00)

## 範圍與來源

本次唯讀對照 G3-3 `IServiceDefaultsStore` 輸入契約、線 C 內嵌的 61 職分與 5 互斥群組 seed、已發布 phase 11／12 欄鍵回執及 `D365變更單.md`。沒有修改線 B 工作樹、建立 schema plan、連線或寫入 D365。seed SHA-256 分別為 `service-roles-61.json`：`B236817542951E06D7EEF771358A0BA4A566555A3D99FADFB9305FB2DC0E216C`，`conflict-groups-5.json`：`FAEBFA84DFFBEA9AD1C7E7741CA1AB348DE6E86CD2E5AEFE9374888D7BF43AFA`。

phase 11 已發布讀回離線對帳記載 G3-3 九實體與 Active keys 必要讀回相符。`new_servicerole` 現有欄位包含 `new_code`、`new_name`、`new_category`、`new_aliases`、`new_requiredcount`、`new_isactive` 等，`new_ak_servicerole` 欄序為 `(new_tenantid,new_code)`。`new_conflictgroup` 有 `new_code`、`new_name`、`new_level`，`new_ak_conflictgroup` 欄序為 `(new_tenantid,new_code)`。`new_conflictmember` 以 `new_conflictgroupid`、`new_serviceroleid` 關聯兩者，Active key 欄序為 `(new_conflictgroupid,new_serviceroleid)`。三表皆為 UserOwned、Audit=true。

## 持久化缺口

seed 的 `minimumCount` 與 `defaultEnabled` 可分別對應現有最低數量及啟用欄位；`aliases` JSON 在 61 筆資料中的最大序列化長度為 27，落在 `new_aliases` String(200) 內，但序列化格式仍需由 adapter 契約固定。現有 schema 沒有 `maximumCount` 對應欄。`new_monthlycap` 與 `new_intervalweeks` 表示其他排班限制，不能視為最大名額。`description` 雖可放入字串欄位上限，`new_qualification` 的名稱與用途是資格條件，不能默認以它代替說明。互斥 seed 的 `roleCodes` 可透過 `new_conflictmember` 關聯保存，`reason` 則沒有同義欄位。

線 B 的 `ServiceDefaultsSnapshot` 將 MaximumCount、Description、Reason 一併傳入 `IServiceDefaultsStore`，但尚無正式 store owner／D365 adapter，現有 `CR-B-008` 是名額與原事件／派送交易邊界，未核定這些初始化欄位的持久化政策；未找到對應的新結構變更單。因此不能假定資料庫可完整保存整份 seed，也不新增欄位或改用語意不同欄位。

已在《需要你協助.md》通知線 B，請明確定義 MaximumCount、Description、Reason 是否只由帶版本內嵌 seed 提供，D365 每教會資料是否只保存執行所需投影；若要求持久保存，請先提交正式只新增變更單，列出精確欄型、Owner／Audit、Active key 與初始化／重播契約。收到交接前，G3-3 預設資料的正式 D365 adapter 保持未接入，現有測試只代表合成假 store。

phase 11／12 來源回執：`wp-reports/GS2-C-Phase11-12-已發布讀回離線對帳.md`，記載 2026-12-07 19:48 phase 11 verify=0 及 13 實體、90 欄位、12 把 Active key 離線具名對帳；該對帳不是本次重新連線的讀回。外部雙模型審查因供應商額度不足未完成。
