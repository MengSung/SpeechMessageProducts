# CR-B-006｜出席與代禱結構讀回

2026-12-06 17:11 Asia/Taipei (UTC+08:00)｜測試複本 goodshepherd20，結構證據取自 16:48 SDK 唯讀匯出。線 B 已合併程式基底 294fe5611。

| 項目 | 讀回與接線契約 |
|---|---|
| 同人同週一列 | `new_present_record` 啟用樂觀並行，`new_ak_presentrecord_dedupe` 以 `new_dedupekey` 單欄 Active。舊列可能是 `legacy:<正式主鍵>`，不能只查新鍵。用正式 Contact 與台北所屬週先核對舊列；存在唯一合法列時沿原 ID 及 RowVersion 寫入本次聚會的欄位。零筆才用伺服器穩定週列鍵競爭新建。多筆、來源欄衝突或跨教會時拒絕。主日、小組、禱告會沿同一週列更新各自欄位，不用每聚會事件 GUID 當週列鍵。|
| 小組權威對照 | `new_contact_new_present_record` 指向 Contact，`new_list_new_present_record` 指向 list。查 Contact `parentcustomerid` 時必須驗 Lookup 為 account，並核對該 account 的產品。小組的原 `list` 經 `new_pastoralnodeid` 查到正式節點，再由節點 `new_tenantid` 確認同 account。G2-2 讀歷史出席時使用出席當下的原 list 與歷史小組對照，現行會友調組不改原出席歸屬。缺參照或多重映射不回已核對出席。|
| 日期與投影 | `new_sunday_date` 是 UserLocal 且顯示 DateOnly。保留實際台北週六 00:00 換週及週日作鍵，優先讀 `new_weekkey`，缺鍵的舊列用經驗證的 `new_sunday_date` 還原本地日期。主日 `new_sunday_signing_time`、小組 `new_small_group_signing_time`、禱告會 `new_prayer_meeting_on_time` 有對應欄；比較時間、出席值及清冊。G2-2 可獨立過濾小組聚會，唯一 ID 用原週列正式主鍵。若讀取端發布三種聚會，使用各具權威的事件列 ID，或由讀取契約明訂原週列主鍵與聚會種類的複合識別，避免一筆週列產生重複 UI 鍵。|
| 代禱原操作 | `new_explanation` 為 2,000 字 memo，不能保存每次原事件與獨立 UTC。已發布 `new_auditentry` 具教會、正式 actor、原事件與 `(new_eventid,new_tenantid)` Active 鍵，可評估只保存原操作、對應主鍵和時間的最小回執。不同事件相同正文的滑動去重仍需跨程序且跨換週的同人並行守門。原結果未知先以原事件和教會查回；查詢失敗不得寫第二次。|

【暫定】先採原週列 CAS 與現有稽核原事件回執。代禱的並行守門需在同一提交內驗證，不用固定十分鐘時間桶，也不把正文或可猜測的無金鑰摘要寫入稽核。合成測試應覆蓋跨十分鐘刻度、跨台北週六、兩工作程序以不同操作同時送交、異教會、受權取消、原操作回覆遺失及 memo 容量不足。若已證實現有受權資料列不能負責跨週互斥，另比對只新增的教會／會友範圍旁表與唯一鍵方案。這一步維持離線評估。

提交守門須重新核對同一原配發、驗證過的 Channel、教會／Contact 綁定與小組，並用同交易條件或證明等價的互斥，避免核對後、提交前的撤權。現有應用先行查詢及 schema 讀回均不足以證明該條件。線 B 擁有正式 D365 writer，線 C 接續盤點只新增需要，G2-2 沿已驗週讀投影開發。

證據原件 `C:/ProgramData/SpeechMessage/evidence/gs2/G3-0/gate-bdd035b42/metadata-before-preflight.json`，SHA-256 `B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36`。這次只讀結構與版控來源，尚無資料列、提交、發布或清理實機驗收。
