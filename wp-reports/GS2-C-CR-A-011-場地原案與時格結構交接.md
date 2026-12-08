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
