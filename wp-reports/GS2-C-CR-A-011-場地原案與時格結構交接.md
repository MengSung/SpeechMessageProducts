# GS2 CR-A-011 場地原案與時格結構交接

2026-12-06 19:00 Asia/Taipei (UTC+08:00)｜回 GS2-A-R1-G32-CR-A011-001。比較 goodshepherd20 16:50 組織匯出、phase 11 清單及線 A 候選 869cc2727。原匯出 SHA-256 B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36。new_venue、new_venuebooking、new_venueslotlock 均在新增候選，原匯出沒有同名表。

| 欄位或約束 | 已有或缺少 | 暫定接法 |
|---|---|---|
| 教會、場地、申請人、時段 | 候選有 new_tenantid、new_venueid、new_requestercontactid、new_starton、new_endon。場地鍵為 new_tenantid＋new_code。 | 保留原欄。建立時在同一交易驗有效申請人、場地教會及政策列版本。歷史申請人未知時保留未知，讀取不代造身份。 |
| 原申請重送 | 場地借用表沒有可用原操作鍵。A 的候選以已驗教會、申請人及 Guid RequestKey 保存重送；讀回 Core 原案時也必須還原原始 Guid，單靠不可逆雜湊無法投影該識別。 | 【暫定】在 `new_venuebooking` 新增選填文字欄 `new_originalrequestid`，長度 36，保存標準 `D` 格式原操作 Guid；新建交易必填，歷史列可空且不得代造。另保留選填 64 字元 `new_requestkey` 作教會＋已驗 Contact 範圍內的伺服器雜湊冪等鍵，對該欄建立適用新資料的 Active 唯一鍵。線 C 須核對欄位型別、長度、可空性及唯一鍵讀回後才可啟用 adapter。 |
| F9 簽核世代 | new_approvalid 具正式 Lookup；已發布 new_approval 的 new_ak_approval_event 只覆蓋原教會、類型及原 subject，沒有借用列所需的 ApprovalVersion 或已退場 F9 Lookup。 | 暫定在借用列保存原 F9 識別、現行回合及正式 F9 RowVersion。正式 RowVersion 採不透明值，世代採有限正整數。以同案 CAS 保存已離場原單與新案，再授權新事件。 |
| 週期、人數、數量 | 資源含精確容量及單一緩衝分鐘；借用列還沒有週次或本次申請人數、數量。A 週次上限 12，舊單筆視為一次。 | 新定義準備週次 1–12、申請人數、借用數量及 A 確認的資源上限。開新案才寫；實際政策來源、預設與上下限以 A 對接為準。 |
| 時格歸屬 | 候選 new_venueslotlock 已有 new_bookingid 正式 Lookup。索引按 new_venueid＋台北半小時 new_slotkey。 | 保留原鍵與 Lookup；建全系列與固定意圖同一交易，任何一格碰撞整批回滾。跨教會不得只以資源 GUID 地址做查改。 |

## 實機待補

- Phase 11 尚未發布。取得真正前後匯出、每把鍵 Active、競爭碰撞拒重、首格／末格碰撞均零部分提交、同一原 ID 查回、F9 過期與角色撤銷、全系列回收。SDK 故障與結果未知先查原案，保留交易回執。
- 以最多 768 格加原案、原事件與意圖實測整批請求上限及延遲。若平台達不到合約，維持拒絕建立多週異動並保留原單。
- 05 第一輪暫按上列形狀做離線規劃。保留全批只新增及 SDK 完整中繼資料守門。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 15:05 Asia/Taipei (UTC+08:00) 已發布結構複核及只新增差異

13:54 的 goodshepherd20 9.1.49.13 SDK 唯讀匯出回 0。原 snapshot SHA-256 A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568；逐表／欄／鍵基準見 [published-baseline.json](<C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-published-baseline-20261210/published-baseline.json>)，SHA-256 D58F53074DC093316A1E988623F767DFC7D919EF5957C48491E35157D5FE0642。

- 場地、預約與行事曆表為 UserOwned，時鎖表為 OrganizationOwned。四表 Audit 與 optimistic concurrency 均為 true。場地鍵 new_ak_venue(new_code, new_tenantid) 及時鎖鍵 new_ak_venueslotlock(new_slotkey, new_venueid) 均 Active。預約表沒有替代鍵，意圖表尚未發布。CR-A-011 指定的六個場地政策欄與七個預約欄均尚未發布。
- 時鎖 new_bookingid 為指向 new_venuebooking 的選填 Lookup。該欄提升為必填會改既有結構。【暫定】保留原 Lookup，為新寫入路徑設必須包含父單的交易條件；如資料端必須從 metadata 讀回必填契約，增設獨立必填 Lookup 並讓線 A 的新資料端同交易驗證兩欄所指同一正式父單。
- 新欄型與鍵名須對齊線 A 已整合的 D365VenueBookingStore。其現行必要契約使用 new_ak_venuebooking(new_requestkey)、new_ak_venueintent(new_operationkey)，並檢查 GUID 與 BigInt。原 CR 書面候選的型別與鍵名有差異。原 phase 11 路徑拒絕向已存在的 G3 表新增項目，BigInt 建構則只在 CR-A-015 唯讀範圍；目前工具沒有此 CR 的受限只新增執行入口。此輪僅完成寫前讀回和差異，尚未產出 plan 或套用。
- 外部雙模型審查因供應商額度不足未完成。
2026-12-10 19:56 Asia/Taipei (UTC+08:00)｜CR-A-011 G3-2 fresh export／plan／apply 後讀回

19:39:48 至 19:44:38 持有 `test-env-d365.lock`，用途為 `CrA011VenueBooking`，45 分鐘上限，結束已釋放。Fresh export 的 metadata.json SHA-256 為 `7EAA1092E5DDB1A6FCEF81048773BEFC5F2EEF84FA353C92066CC38C5FEA6C1B`。受限 `cr-a-011` plan 為 goodshepherd20、組織 ID `ec4d281b-bbe7-f111-8cce-00155d007916`，schema hash `82A7C2136D74186F9B40CF95DF6D8C497D09E46C621E90AADB966FB268CB6C73`，metadata fingerprint `253DCEB9CB6D8DB84B5E43AC05846825A37C147EA365A1ED0FE4ACCB4B1148A3`。計畫有 47 項，0 pending key，操作集合與逐項核對的離線候選一致，plan SHA-256 `C0045FC729F2D5022F7B094CC0781BEE88D341E3F38D24F708A23AA65464C607`。

Apply exit 1，診斷為 `System.IO.FileNotFoundException`，安全事件位置 `SafeFileHandle.CreateFile`，IncidentId `13e2288999274dd58c857bf0b333584e`。未重試 apply。其後 CR-A-011 verify exit 1，表示定義仍有差異；只讀 after export 的完整 `metadata.json` SHA-256 與 before 完全相同。前後均為 625 實體、25,226 個投影欄位，實體名稱集合相同，`new_venueintent` 不存在，`new_venue`、`new_venuebooking`、`new_venueslotlock` 的欄位數及 Active 鍵維持原值。鎖外另做 CR-A-011 只讀 plan，仍為 47 項、0 pending keys、相同操作集合，postfailure plan SHA-256 `AD948B3EEABD49A24CA25EBE60E4E5DED66BD3DE5D194B45F8E223F5E2763D70`。這些讀回顯示本次沒有結構變更；FileNotFoundException 的檔案路徑尚未能從安全診斷確認，部署工具根因仍待查，沒有重用失敗 plan。

證據目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-rollout-20261210-193947/`，含鎖 owner、起訖時間、before／after metadata、plan、apply／verify／export logs、incident 及 Release TRX。before／after metadata SHA-256 相同。部署專案完整串行 Release 回歸 4,246／4,246 通過、0 失敗、0 略過，TRX SHA-256 `32EEB09C8E02BC000AACC9C212A7AE5C3F88782465DC90DD01DBDA805D03A47F`。CR-A-011 專項 11／11 通過，檔案說明 3,329／3,329 通過。外部雙模型審查因供應商額度不足未完成。
2026-12-11 00:02 Asia/Taipei (UTC+08:00)｜CR-A-011 G2 前置範圍修正與新鮮唯讀計畫

- 23:41 當輪 plan 由嚴格基線拒絕。實際 published 快照有 G2 原四表及其 Active 鍵，但沒有 G2-2 尚未部署的 `new_gs2weeklysnapshot`。`G3ProductPhase.RequireBaseline` 在 `9b0581a18` 後將週快照列為所有 G3 入口必要前置，造成 CR-A-011 獨立只新增計畫被錯誤綁定到後續 G2-2 結構。
- 已修正基線分工：CR-A-011 僅要求既有 G2 四表及原 Active 鍵；完整 G3 phase 11 仍要求五表與週快照 Active key。新增合成回歸案例，Release 定向 8／8 通過，TRX SHA-256 `E0B7D5F8A062AA5CEF5EFB4E49D5742289761D4B8C448A05B9B2A2A4B6661BF0`。
- 持 `test-env-d365.lock` 重做唯讀 fresh export／plan，metadata SHA-256 `B3B676CD13B708A69C8567E4382668320B6E8152905470880208CE7C8AA187BC`，625 實體；plan SHA-256 `3439BAF250873B454A40341DD8A236C236A69F17858DBDFFEA0800BDFB4A160D`，47 項全為 Create／Include，0 pending keys。完整回執 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-baseline-rerun-20261210-2353/`。
- Deployment.Tests Release/net10.0 為 4,160 通過、42 略過、0 失敗；42 略過不計通過，TRX SHA-256 `36526ACAF0B7E1A140CA607BD1347E5CB76C5CEDAD9A92F95B3702E1B01A498E`。檔案說明 3,329／0，三個修改 C# 檔 UTF-8 無 BOM、純 CRLF，`git diff --check` 通過。
- 本輪沒有 apply、verify 或 D365 結構寫入。12/10 19:42 舊 apply 的 `FileNotFoundException` 根因仍無法由安全化原件確認，故不重用舊 plan，也不重試 apply；另案診斷後依 02 §7.2 再處理。外部雙模型審查因供應商額度不足未完成，未標為通過。
## 2026-12-11 03:12 Asia/Taipei (UTC+08:00) CR-A-011 apply FileNotFound 離線診斷

- 原始安全事件顯示 FileNotFoundException 的最內層位置為 SafeFileHandle.CreateFile，IncidentId 13e2288999274dd58c857bf0b333584e。唯讀查詢本機 Application log 的 2026-12-10 19:41:30–19:43:00，沒有對應 .NET Runtime 或 Application Error 事件，沒有取得額外路徑或 caller 證據。
- 對照本機部署操作目錄，plan 操作目錄含 schema-plan.json／schema-plan.md；apply 時段 19:42:20 建立的專屬目錄目前為空。ApplyCore 程式順序是在所有讀取與 plan 重驗後，先寫 before-metadata.json 及完整 UI metadata baseline，之後才送第一個 D365 結構寫入。現存證據只把故障範圍收斂到首寫前的本機證據保存／讀回區段；空目錄無法區分首檔建立、後續基線寫入或 SHA 讀回，也不能證明實際缺失路徑或確切失敗語句。
- before／after metadata SHA-256 相同及 625 實體讀回仍證明本次沒有 D365 結構變更。未重試 apply，未重用舊 plan；CR-A-011 仍需取得檔案系統呼叫來源或可重現的失敗階段，並完成回復路徑驗證後才可續辦。
- 外部雙模型審查因供應商額度不足未完成，維持未完成狀態。

## 2026-12-12 07:58 Asia/Taipei (UTC+08:00)｜既有兩表 Published 讀回

前次既有表 apply 回 InvalidDataException。後續快照已包含 13 欄及預約替代鍵。舊投影省略 CR-A-011 九個 Integer 欄位的上下限，使部署工具將已建立的欄位誤判為結構差異。補齊投影並回歸後，2026-12-12 07:54:32–07:58:22 持 test-env-d365.lock 執行 goodshepherd20 唯讀 export、fresh plan、SDK verify，三步皆 exit 0，0 操作、0 pending keys，結束自動釋放鎖。本輪未重新送出 apply，也未寫業務資料。

- 兩表皆 UserOwned、Audit=true、optimistic concurrency=true。new_venue 六欄及 new_venuebooking 七欄逐欄 metadata ID、型別、RequiredLevel、字串長度與數值範圍收錄於 published-readback.json。new_needsapproval 讀回 Boolean。new_originalrequestid 與 new_approvalversion 分別為必填 String(36) 與 String(19)。
- new_ak_venue(new_code,new_tenantid) 與 new_ak_venuebooking(new_requestkey) 均 Active。new_venueintent 在 fresh Published 匯出中仍不存在，CR-A-011 保留已排入 phase 11，等待新實體的只新增 plan／發布及讀回。G3-2 writer 仍需原 F8／F9 同交易與實機證據。
- 已發布 metadata SHA-256 6BBD7D537927A4EBC293CF7761DD1CBCCDDD287705F6AFF3DE96B0A84B1C7341，計畫檔 SHA-256 04ECE3ECB8385C211DE305E8DABB9E96B5063F873CD82B9F9FD7827D868D06C1，具名回執 SHA-256 01B130BA0ACC777DF011877A02B91272A3E7518B1397137D7F235E308AEE3768。原件目錄 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-verify-20261212-075432/。
- Deployment.Tests Release 4,230 通過、42 略過、0 失敗，TRX SHA-256 22F420B9EA43AD15848F6D321619B846B11D0D606A1E7D08127BFFD9B9862189。外部雙模型審查因供應商額度不足未完成。
