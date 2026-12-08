# CR-B-012 G2-3 關懷紀錄原操作鍵候選審查

2026-12-08 22:36 Asia/Taipei (UTC+08:00)

審查線 B 2026-12-08 20:00 提出的 goodshepherd20 暫定變更單。範圍是既有 `new_carelog` 新增原操作識別欄及 Active Alternate Key。依 G2-0／G5-0 已發布基線，未建議修改既有欄位、Owner、稽核或歷史列。這是文件候選核對，未產生 schema plan、未連線或寫入 D365，亦非正式欄鍵讀回。

## 結構核對

| 項目 | 核對結果 |
|---|---|
| 實體與既有契約 | `new_carelog` 是 G2-0 新增的 UserOwned 教會關懷紀錄表，既有必填 `new_tenantid` Account Lookup、必填 `new_caretaskid` Lookup(`new_caretask`)、`new_actorcontactid`、`new_loggedon` UserLocal／DateAndTime、`new_resultcode` Choice 及 `new_name` String(100) 不變。沿 01 §6 維持 UserOwned、Audit=true。 |
| 新欄位 | `new_operationid` String(36)、ApplicationRequired 適合作為新寫入的 canonical OperationId，同時讓歷史資料保持 null、不回填。待 metadata gate 精確驗證 String 長度、ApplicationRequired required level，且所有新 CareLog 建立流程都供應值。 |
| 替代鍵 | `new_ak_carelog_operation(new_tenantid,new_operationid)` 的欄序符合教會內原操作唯一性。`new_tenantid` 沿用既有必填欄，key 應 Active 且可供 SDK 查詢／Upsert；不得更改既有 caretask key。 |
| 權限與隔離 | UserOwned 不代表租戶授權。每次讀寫仍由服務端驗證 tenant、CareTask、Contact 及現任角色／授權關係，所有鍵查詢明列 `new_tenantid`，禁止採用呼叫端 tenant 或 operation 值授權。 |

## 待明確化契約

- OperationId 必須由服務端原事件或 CareTask 操作穩定產生，重試與回覆遺失時不變。請定義 canonical GUID 的精確來源及映射，並確認每個不同的 CareLog 記錄操作使用獨立鍵；同一操作只因重送重用鍵，不能讓結案、升級或後續聯絡等不同操作意外共用同一鍵。
- 明列新建 CareLog 的 operation owner 與完整 request shape。若 CareLog 建立與 `new_caretask` 狀態／結果變更構成同一業務操作，需由同一原子提交保護，或證明其中一側可安全重試及補償；提供 RowVersion／IfRowVersionMatches 使用位置及未知提交後的查回流程。Active key 衝突時需讀回並驗證原 tenant、task、actor、時間與結果內容，不覆寫既有紀錄或以新鍵重試。
- 保持 `new_carelog` 原 Lookup 關聯與保留行為，說明 Account、CareTask、Contact 被停用、合併或刪除時的 cascade 設定，避免意外刪除稽核用途的關懷紀錄。
- 合成 SDK 測試需覆蓋相同 OperationId 併發只建立一筆、不同 tenant 相同 OperationId 可隔離、不同操作鍵各自保留、CAS／交易失敗完整回滾、回覆遺失後讀回原列及舊列 null 不受影響。測試證據應包括命令、TRX／摘要與雜湊。

## 結論

欄位型別／長度、ApplicationRequired 的相容方向、既有必填 tenant lookup、UserOwned／Audit=true 與 Active key 欄序符合只新增候選，可繼續離線 SDK metadata gate 及合成矩陣。這不是結構核准、部署授權或已發布讀回。線 B 目前通知列只摘要 8／8 合成 gate，程式及測試不在本工作樹，未能獨立核驗。goodshepherd20 新鮮已發布 metadata 讀回與部署仍依 02 §7 流程辦理；正式 Care writer／F4 在權威交易及發布讀回前維持關閉。

GS-D15 的 CareLog 保存依計畫沿教會資料生命週期；本 CR 不新增清理或歷史刪除授權。外部雙模型審查因供應商額度不足未完成，維持未完成。
