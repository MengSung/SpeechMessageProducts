# CR-A-011 部署路徑需求

線 C 依使用者 2026-12-10 第一輪補完指示，在 goodshepherd20 核對並套用 CR-A-011 的【暫定】G3-2 結構候選。通用 phase 11 僅允許在本輪建立的新表新增元件，不能承接場地、預約既有 G3 表增欄；需要固定 CR-A-011 受限路由。

驗收要求如下

- 只允許 goodshepherd20、SpeechMessageCore、固定 13 個既有欄與 new_venueintent 新實體。
- 保留 new_venue／new_venuebooking／new_venueslotlock 的 Published identities、Owner、Audit、RowVersion、既有欄及兩把 Active key。
- new_venueslotlock.new_bookingid 保持選填，既有 new_requestkey／KeyAttributes 欄序不得改。
- plan/apply 在操作前後重新核對 complete metadata fingerprint、published/unpublished wire baseline、既有正式 ID、必要 G3 基線及每筆操作白名單。
- 套用只使用 CreateAttribute、CreateLookup、CreateKey、CreateEntity、IncludeEntity／Attribute／Key；不更新、刪除、回填、修改既有選項或擴大發布實體。
- 新 Boolean／BigInt／UniqueIdentifier 型別只可由此固定 scope 解析及建構。BigInt 不可降格為 Integer。原始請求 GUID 欄依變更單採真正 UniqueIdentifier 欄，線 A adapter 已使用 Guid CLR 值。
- apply 依現有流程先保存 before metadata，使用正式 SDK IDs，針對受影響實體 PublishXml，讀回 Published metadata 與 Active keys，保存 after metadata。
- 發布後若 CR-A-011 metadata 或 active key 不符，回報失敗；不刪除或 rollback 新增元件。
- 離線正向／負向測試保護組織、實體、欄位、型別、鍵序、操作種類、已有欄位 collision、unpublished drift、發布範圍及 apply 重算。
- LiveGS2 在 goodshepherd20 用正式 D365 adapter 才可作功能讀回。線 A adapter 與 schema 欄位映射不一致時明確通知 A。

## 2026-12-10 18:14 計畫核對

透過正式 schema CLI 對 goodshepherd20 新鮮 metadata 重算 47 個 Create／Include 操作，pending key 為 0。SHA-256 與 metadata fingerprint 已寫入 plan.md。本次未 apply。`new_originalrequestid` 已依變更單改回 UniqueIdentifier，與線 A Guid CLR 值相符；場地政策 `new_needsapproval` adapter 讀 OptionSetValue，但 schema 候選定義 Dataverse BooleanAttributeMetadata，這項 mapping 需線 A 核對並調整為 Boolean 值。此通知不代表 adapter 已接通。

本次只處理 D365 structure path。D365 資料交易、F8／F9 授權同交易入口及 F12 父 Action 證據不由 schema apply 代替。外部雙模型審查因使用者指示暫停，不能記為通過。
