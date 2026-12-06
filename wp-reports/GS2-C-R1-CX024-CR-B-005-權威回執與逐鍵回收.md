# CX-024／CR-B-005 權威回執與逐鍵回收候選

2026-12-06 14:36 Asia/Taipei (UTC+08:00)｜線 C 離線交接，對應 GS2-A-R1-CX024-001、GS2-B-R1-CRB005-TXN-003、GS2-C-CR-B005-READBACK-001。隔離候選以整合提交 `ef1f2650cecb49f300ab21a9f714e0a9ce4df88f` 為基底。工作依 05 §3–9、02 §7 和 CX-024／035 已採用內容，具名情境限 `goodshepherd20/g201/T01`。本次只讀歷史匯出、本機 TRX 和 Git 候選。實際 D365、SQL、LINE 呼叫、部署與資料寫入均為零。

## 已發布結構讀回

從歷史原始匯出重新計算 SHA-256，核對組織名稱與正式組織 ID，逐表確認恰一個同名索引、正式 metadata ID、完整欄集合及 Active 狀態。

| 表與替代鍵 | 確認的完整鍵欄 | 可供接線的用途 |
|---|---|---|
| `new_approval.new_ak_approval_event` | `new_subjectentity`、`new_subjectid`、`new_tenantid`、`new_type` | 按原草稿、正式教會及 `memberregistration` 定位唯一 F9；另驗反向草稿 Lookup 與 RowVersion |
| `new_memberdraft.new_ak_memberdraft` | `new_lineuserid`、`new_tenantid` | 按本人及教會定位草稿；讀回仍要核對原 Channel、作業與正式主鍵 |
| `new_auditentry.new_ak_auditevent` | `new_eventid`、`new_tenantid` | 唯一業務稽核；需從本交易核對原案、來源、操作者及回執 |
| `new_menuset.new_ak_menuset` | `new_channelid`、`new_menurole`、`new_templateversion`、`new_tenantid` | 讀相同正式宮格版本；原 F9 決定與續作的因果關聯須由原提交讀回 |

原匯出也確定 CX-024 的 `new_memberinvite.new_ak_memberinvite_codehash`、`new_role.new_ak_role` 及 `new_roleassignment.new_ak_roleassignment` 為 Active。邀請有已稽核的耗用時間、耗用 Contact 與教會欄。角色指派的鍵只有 Contact 與角色，讀回須另查角色所屬教會及當時有效的授權。CX-026 的四欄一鍵由原工作包另驗。本候選沒有檢查其新一輪發布狀態或變更任何結構。

`new_memberdraft.new_payload` 是已稽核的 4,000 字元 memo。B 的 `D365RegistrationDraftStore` 現有 v1 保存原 Channel、OperationId、姓名、電話、候選 GUID 與保留旗標，序列化超限會拒絕。已發布的 `new_auditentry` 提供 `new_correlationid`（128）及 `new_after`（memo 4,000），也有決定主體和操作者的既有結構。這些是明選或續作相關識別可評估的既有位置。B 需交確切寫入投影，證明由已授權的 writer 在同一交易保存且可按原作業唯一查回。新 codec 需驗極限序列化、舊 v1 相容、原值不可改寫，以及飽和草稿無法保存明選時整案拒絕。現有 v1 的候選 GUID 陣列可能先達 4,000 字元上限，不能假定任何合法舊稿都有擴充空間。現有證據沒有確認不可用既有欄位的功能缺口，因此不排 CR-B-005 新欄或替代鍵，不改 CX-026 計畫。

## 已驗候選與仍缺接點

| 範圍 | 候選實際行為 | 具名 owner 與需交的驗收 |
|---|---|---|
| CX-024 原事件及首次教會歸屬 | B 疊合候選 `18ba2aae3653acb33af966b7b771737a9032d64d` 中，`InviteRedeemTextHandler.HandleAsync` 先用 Channel 與 LINE 主體找範圍，解析出的邀請碼未交給 `IInviteWebhookScopeResolver.ResolveAsync`。目前產品樹只有 `InMemoryInviteCodeService` 實作者，且現有用途 handler 是在兌換後才被呼叫。A 的原回執消費與同 Channel 兩教會測試保持安全拒絕。 | 線 B 交固定用途 D365 兌換與讀回接點，從已驗 LINE 原事件、正式邀請及其教會推導第一次歸屬。不以現行 Channel 配發或任意 Contact 候選決定教會。線 C 與 D365 資料 owner 核對執行身分、CAS、有效管理員指派與唯一稽核。依原事件查回邀請用掉、同教會 Contact 綁定、有效角色指派、唯一稽核的同一提交。線 A 在四項齊備才接原宮格。 |
| CR-B-005 選擇與決定 | `d17bde99d813d24b82139afc2535f9176e62ce74` 與疊合候選已有固定用途明選及人工續辦，缺 `IRegistrationReviewSelectionStore`／`IRegistrationManualDecisionStore` 正式實作者時拒絕。通用 F9 排除會友註冊替代決定。現有草稿/F9 錨定、單列 CAS、宮格版本及到期更新是不同執行路徑。 | 線 B 交兩個介面的具名實作者和標準 F9 已驗卡片共用的 D365 權威決定入口。由 D365 資料 owner 驗當下 F8 教會級 Update、審核人撤權、原 Channel 改派、Contact 換綁及明選版次競爭均能阻止提交。核准同時寫原 F9 決定與 UTC、Contact 綁定、草稿終態、唯一稽核、原宮格續作；駁回驗原決定且零綁定。回覆未知只按原 F9、原作業、教會、原 Channel、來源、決定及版次查回同一意圖。平台 SQL 意圖由線 B 在確認 D365 已提交且意圖相符後才投影。 |
| 原寫入者權限 | 疊合候選的 `D365BulletinRegistrationOriginAuthority.Read` 查精確原 F9、草稿、Channel 及唯一建立 `audit`，執行 `RetrieveAuditDetailsRequest`，重驗讀前後三列版本。要求設定好的實際建立者且無代理。此讀取能力只由合成 SDK 及候選碼證明。 | 線 C 與維運以站內實際唯讀執行身分驗精確 `audit` 查詢與 `RetrieveAuditDetails`，比對同輪受信草稿 writer 和正式部署版本。由有效執行身分分別驗准讀與錯範圍／無權拒絕，再交 B/G1-9。讀取失敗或 writer 無從驗證維持原拒絕。 |
| 逐鍵回收 | 已有的 `F9ApprovalLiveCleanup` 以本回合清冊及 RowVersion 建原子清理請求，但固定用途為 c122／`f9_live`。F12 清理未納入此原草稿與 F9 雙向關聯；C-050 到期只標記。 | 線 B 交各新增列的資料 owner 與建立摘要。線 C 在核定入口內先停本案續作並讀回，案內以 RowVersion 驗原雙向關聯，循引用順序分離、回收、重查各正式主鍵和原作業，外部效果與審核稽核須各有保留政策。只有本輪自有新列可刪；既存 Contact 或角色需用已核定的復原，其他基線保持原值。核定入口前保持清理待補。 |

具名實機驗收須保留每一步人工故障（包括四項或五項最後一步中斷、回覆遺失和權限競爭）的前後高水位與逐主鍵讀回。控制結果為同一 Channel 兩教會首次無 Contact、同邀請兩個合法競爭作業只有一個勝者、原事件重播只恢復原據、跨範圍零寫入。草稿測試另驗零收件人仍可留原草稿/F9、重送沿用兩個主鍵及查完整讀回。回收後以同輪清冊清點原事件、任務、宮格續作、外部效果及資源基線；缺一項不可把合成或歷史快照當成實機完成。

## 離線投影與清冊驗證

`tools/GoodShepherd2Test/verify_gs2_invite_readback.py <清冊.json> <讀回.json>` 使用既有 M2 的有界唯讀 JSON 讀取。定向 fixture 位於 `test_verify_gs2_invite_readback.py`，包含 `Invite_ConcurrentRedeem_OneWins_D365`、`Draft_D365_CreateReadbackCleanup`、`Registration_OriginalDecision_Readback`。最後一個投影只涵蓋核准路線的五項結果。全部 Python 工具測試 28 項通過，其中本候選 10 項，使用合成輸入及本機暫存檔。

清冊與讀回應分別由受限責任者保存。清冊固定組織、教會、正式 Channel、回合、候選版本、讀回責任身分、每份作業 GUID 和原事件指紋、精確主鍵、處置及每列來源證據雜湊。讀回記原始證據雜湊，逐列提供作用前、提交後、重播以及清理後結果。允許留存的稽核必須逐鍵按原版本與同一狀態查回，意圖鍵與宮格版本鍵分開。確認查無才可填 null，沒有讀回的欄位不可省略或填 null。保留正式主鍵／純值的受限清冊須排除 LINE 主體、邀請碼、付款資料、原草稿及完整 SDK 訊息。CLI 結果只含案例、已核對鍵數及兩個輸入 SHA-256。

離線驗證檢查投影是否一致。實際權威來源、單一提交指紋、寫入者、角色權限、獨立的核定回收及殘留查詢由具名執行者交原始證據後驗收。平台 SQL、LINE 實際宮格、供應商回執與後續時間窗仍循原工作包。外部雙模型審查因供應商額度不足未完成。

## 證據

| 本機受限資料夾內的檔案（根目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/`） | SHA-256 |
|---|---|
| `G1-7/cx017-additions-20261205-220541/metadata.json` | `DBE85FA7BB01A9197FF4B02869F1163C8A46FD0A01190529036132BDA3C298A5` |
| `G1-7/cx035-f9-line-c-preflight-20261206-120332/verification.json` | `D9B6549B4EC7F5B1D3C6D38FFE506AA75A914BD9C486B052E3AB48B3A981DC12` |
| `G1-7/cx017-transaction-preflight-20261205-234830/metadata-review.json` | `AEB379E5EE74D574FB75287914FAFF0B46D56670081412FC9A3E9B1657589BCF` |
| `G1-7/named-live-readiness-20261206-121210/verification.json` | `4C2A0E5C3B9B339F7901D535BF58FA1A23B992F21E80FE40BE6F3DBE01E80877` |
| `G1-7/r1-selection-endpoint-20261206/manual-endpoint.trx` · 36／36 | `72E02365D6A797BF1B66AFC8473E35C06E169EA8A17111D0677F70D8A3B33D17` |
| `G1-9/r1-origin-version-20261206/combined-web.trx` · 1,789／1,789 | `B440BB19524CA73FD4CFC02E75430D099D9A338B382BC108DEA518EA83371FE2` |
