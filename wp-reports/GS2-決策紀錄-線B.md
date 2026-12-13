# 好牧人 2.0 決策紀錄（線 B）

| 時間 | 工作包 | 問題與決定 | 理由與驗證 |
|---|---|---|---|
| 2026-12-04 06:30 Asia/Taipei (UTC+08:00) | G1-4 | C-003：使用 019 設計一 01–07 與設計二 M0；010 外層六張＋兩個 Logo。 | 01B 外內層重複計數為用語修正；複製後逐件比對 SHA-256，保留來源。 |
| 2026-12-04 06:40 Asia/Taipei (UTC+08:00) | G1-4 | C-004／GS2-F4-001：不新增 TryAcquireAsync 多載；Host 按產品與操作設定 1–100，缺省各 100。 | F4 LocalDB 證明低額度、UTC 重置、錯誤啟動、既有預設與產品／Channel 分區；合併後通知 A、C rebase。 |
| 2026-12-04 07:35 Asia/Taipei (UTC+08:00) | G1-4 | C-011／GS2-B-MENU-001：11.2 熱區優先，M0 重新合成四格；行政改管理中心；S-A 採 012、S-M 採同樣式但限會友三格。 | 保留原稿雜湊，合成另存；報告附縮圖，M2 手機確認。 |
| 2026-12-04 07:35 Asia/Taipei (UTC+08:00) | G1-4 | C-012／GS2-B-F4-002：張數用資料庫原子預留；僅需序列保護時加入 opt-in 分散 Channel gate。 | 執行鍵重驗，取得與操作有界、取消後排空，不調整既有 handler 或介面。 |
| 2026-12-04 13:05 Asia/Taipei (UTC+08:00) | G1-4 | C-020／CR-B-001：替代鍵納入教會、Channel、角色與模板版本。線 B 更新 Upsert 與讀取驗證。 | 狀態重送保留供應商識別及圖片雜湊。合成 SDK 驗證同教會跨 Channel 鍵隔離與同範圍重複拒絕。線 C 負責建立索引與實機讀回。 |
| 2026-12-04 19:14 Asia/Taipei (UTC+08:00) | G1-6 | C-036／GS2-B-F7-001：以美術素材的產品、教會、伺服器作業 ID 在平台 SQL 登記後才發布，同作業可恢復。維持既有 F7 入口，依 02 §5.4 取鎖修改共用擴充。 | 未明結果保留。同教會權威讀回確認無引用後，才可在組態的寬限期（預設 24 小時）後有界回收。合併後通知 A、C rebase。外部雙模型審查因供應商額度不足未完成。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-7 | C-048：以教會代碼與同 Channel 的正式配發決定註冊教會。 | QR 可預填，所有輸入都重新查核。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-7 | C-049：F8 教會級 Update 使用 memberregistration_review。 | 同教會同 Channel 收件人逐一重驗，遺失卡片走待審清單續辦，不重發憑證。種子交線 C。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-7 | C-050：到期只標記已過期並排除編輯。 | 依 GS-D15，01B 的刪除用語列入計畫 1.1 修正，驗收案例為 Draft_Expired_Marked。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-6 | C-051：曾進入設定或發送流程的 Logo 全部保留。 | 僅回收證實從未進入設定或發送的同教會素材。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-4 | C-052：缺 Logo 仍建立首次中性品牌宮格。 | 教會名稱及預設色，後續 Logo 或色彩異動沿用原作業與 C-012 換版。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-4 | C-053：只解除本教會經 C-012 及 D365 確認的指定舊宮格。 | 持久化作業及 LINE request ID，確認 succeeded 才能刪除。 |
| 2026-12-05 08:00 Asia/Taipei (UTC+08:00) | G1-4 | C-054：以 F3 不透明憑證開啟短期 LINE SDK。 | 共用擴充依 02 §5.4，驗證 Channel 隔離、無 Cookie 或轉址、取消排空與停止釋放。 |
| 2026-12-05 12:29 Asia/Taipei (UTC+08:00) | G1-4 | 使用者採用 Codex CX-007。只在已部署 GoodShepherd2Test 程序內使用該站原身分與組態執行 goodshepherd20／g201／T01 單張探測。 | 現行程式沒有入口，既有部署會產生新秘密設定檔。續做沿用原設定檔的部署及單用途站內執行。寫入權限尚未實測。 |
| 2026-12-05 12:29 Asia/Taipei (UTC+08:00) | G1-7 | 使用者採用 Codex CX-008。指定已由 F12 建立的 g201 與同一 T01，和 G1-4 分時作業。 | F12 管理員代碼為 admin。線 C 已取得受限清冊位置，待逐筆核對該教會有效 admin、權限鍵與同頻道綁定。 |

2026-12-05 22:16 Asia/Taipei (UTC+08:00)｜CX-013／GS2-B-CX007-F4-001 經使用者採用，Claude 提案審查有條件同意。專用 F4 只註冊既有 SQL 計數，兩種模式互斥，保留既有分區與 Host 限額，停用 SQL 結構準備、自動偵測及一般排程。最新定向 Release 21/21，含缺結構 SQL 208、鎖逾時無半寫、UTC 整點與建立／刪除分區，LocalDB 資源排空已驗。全方案複驗與實作複審另行記錄。 CX-014／GS2-B-G1-7-F9-MANUAL-001 經使用者採用，Claude 首審兩項 Critical。固定用途只接受已由伺服器驗證的操作者和權威草稿，卡片及人工走同一私有決定核心。列版本須涵蓋原單、草稿關聯、有效會友、教會配發和 F8 授權。D365 已有 ExecuteTransactionRequest，現行 F8 AuthorizeAsync 只提供讀回結果，原單 CAS 無法保護其他列。把讀取要求放進交易也無法檢查其回傳值後再決定後續要求。沿用已核定權限下，仍待可同交易驗證的權威接點與人工來源稽核，維持本地設計及未通過狀態。 CX-017／GS2-C-CR-A007-CRB003-PLAN-001 已收到線 C 的只新增計畫及摘要 F1595499C20428B2F8E2487397B23BD45EDB9B66D70F1CA2A63657CC8FF1B6DF。套用、新鍵 Active 與正式 SDK 讀回待交接。CX-018／GS2-C-C047-F6-DEPLOY-001 仍待核定登錄入口、手機操作者與時段。CX-008 已證明 g201／T01 的 admin 角色與教會級審核權限，當次有效管理員會友指派為零。

2026-12-05 22:41 Asia/Taipei (UTC+08:00)｜GS2-B-CX017-REDEEM-VECTORS-001 回 GS2-C-CX017-VECTORS-ACK-001。已交六組 CR-B-003 向量，含錯 Channel、原事件重送、兩執行範圍並行與舊列拒絕。Core Release net10.0／net48 各 7/7，Web 12/12，均為既有離線契約測試。正式 D365 交易與稽核讀回待新欄位及 Active 鍵交接。向量 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx017-redeem-contract-20261205/redeem-vectors.md，SHA-256 FC278FEF1DC606F2B825F6B9E7E2242A40E4C00A37C3984FB953B5E61A1A72B5。

2026-12-06 08:29 Asia/Taipei (UTC+08:00)｜CX-024（GS2-B-CX017-ADMIN-TXN-CR-001）採共用交易提案，依 01 §3 登錄待審 GS2-B-CX024-REVIEW-001，審查回執及審後核定待補。CX-025（GS2-B-G1-6-ADMIN-RECOVERY-001）採方案 B，已提出專用營運權限、本次三項復核與受限回執。權限種子、發碼及找回待審查、授權和 CX-024 交易證明。CX-028／029 沿用線 C 採用紀錄，週曆補核定提示，祝福待 CR-B-004 三態及權限讀回。外部雙模型審查因供應商額度不足未完成。

2026-12-06 08:36 Asia/Taipei (UTC+08:00)｜CX-028 已補第二張卡的核定提示。簽章案例修正前重現舊文案，修正後驗證合成公告仍回原事件一次、事件重送不重複 Reply、零推播且佇列排空。完整離線篩選 Web Release 1,247／1,247。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx028-calendar-copy-20261206/cx028-verified-offline.trx，SHA-256 58F95B2DF88CACC6FC150682C51FD0DBBB180D96CAFE3328B6568402441C3932。站內權威 Reply 註冊仍須具備完整來源；正式週曆待 G3-0／G3-1，其他三類通知來源與 M2 步驟 9 實機仍待補。

2026-12-06 08:36 Asia/Taipei (UTC+08:00)｜第一次 Web 篩選漏排 Live3P，誤執行六項測試站案例。實際 HTTP 限測試站唯讀 GET。T01 webhook 更改案例在鎖或交接檔檢查因 FileNotFoundException 停止，未到 LINE 呼叫。該次另有健康四探針未全通及 LIFF 公開設定三欄與舊測試期待二欄不符，均未列入離線回歸。已用完整離線篩選重跑，保留前次日誌 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx028-calendar-copy-20261206/web-offline.log。

2026-12-06 08:46 Asia/Taipei (UTC+08:00)｜GS2-B-G1-9-REPLY-SOURCES-002 登記 G1-9 第三張來源決策。已核定週曆提示，正常 Reply 的 Host 仍依賴四類本人通知。缺正式來源時是否可用明示缺項的過渡畫面，待 00 §2 第 13 條核定。

2026-12-06 08:47 Asia/Taipei (UTC+08:00)｜使用者指定線 B 的待決事項交「回答線A、線B、線C提出的問題」對話統整。原提問保留在需要你協助.md，彙整對話回寫 Codex答覆.md 與 CX 編號，通知線 B 查閱段落與核定狀態。線 B 讀回後依各條核定範圍處理。涉及 00 §2 第 13 條、權限或實機放行時，先取得該項要求的核定或回執。已送出 GS2-B-G1-9-REPLY-SOURCES-002，等待答覆檔回執。

2026-12-06 08:53 Asia/Taipei (UTC+08:00)｜讀回 CX-031，建議 A 待 00 §2 第 13 條補充及使用者核定，原單 GS2-B-G1-9-REPLY-SOURCES-002 仍待處理。CX-028 第二張已核定。F9 通知投影缺原 Channel 證據，已用 GS2-B-CX031-F9-CHANNEL-001 請線 A、C 核對。第三張尚未變更。 外部雙模型審查因供應商額度不足未完成。

2026-12-06 09:11 Asia/Taipei (UTC+08:00)｜使用者採用 CX-031 A，原單 GS2-B-G1-9-REPLY-SOURCES-002 已處理。G1 過渡第三張只列可驗原案的本人 F9 註冊審核結果，另顯示「報名繳費、服事回覆、請假簽核資料尚未提供」。第一張公告走原 Reply，第二張沿 CX-028。已啟用的來源確實查得零筆時才顯示「目前沒有通知」。異常照原拒絕，其他三類分別依 G2-5、G3-3、G3-4 接入。完成定義須依 00 §2 第 13 條由 Claude 起草並經使用者核定。本輪以 GS2-B-CX031-SUPPLEMENT-001 送草擬需求，補充核可與正式驗收仍待。

2026-12-06 09:11 Asia/Taipei (UTC+08:00)｜沿用線 A 08:55 GS2-A-CX031-F9-SCOPE-ACK-001、線 C 09:01 GS2-C-CX031-F9-CHANNEL-ACK-001，已重算 C 回執 SHA-256 594336B6A7A5FBEE71F84E0A98DA06A29392F4E483225FE9DF402E4BDBF48C94。平台 T00 授權無法提供會友草稿來源；候選版本 1 有原 Channel 與原作業，舊版 Git 樹缺該寫入端。待 A、C 交部署來源、實際寫入者與同一原草稿／原 F9／原 Channel 的受限讀回。保持同人同教會改派、原資料缺失及歧義三種拒絕向量。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx031-original-channel-20261206-085555/verification.json。

2026-12-06 09:30 Asia/Taipei (UTC+08:00)｜Claude 已在好牧人 2.0 專案對話起草並提出核定，以 09:20 正文、09:23 四節修訂及 09:27 重送條文照錄待核定草案 C:/ProgramData/SpeechMessage/lanes/gs2/04_補充-2026-12-06.md，SHA-256 5FC783F233CD0CF8BF6A6D00A7CAF96EDB6D115C8B7FC78162785F9F3769F240。核定前維持原完成定義。原 Channel 的實際寫入者及原案受限證據仍待。

2026-12-06 09:30 Asia/Taipei (UTC+08:00)｜線 C GS2-C-CX007-CONFIG-READBACK-001 已證實站台公開 Lane A 檔與候選 SHA-256 不同，PreserveConfiguration 套用須停止。已核對回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-public-config-20261206-0912/preserve-guard-verification.json。線 A／C 正式整合已推進至 12f9f50bb，G1-4 單包無衝突重基為 2ed06369f，正在重跑全方案守門。既有原設定與三鎖依舊適用。

2026-12-06 09:43 Asia/Taipei (UTC+08:00)｜GS2-B-G14-INTEGRATION-001。G1-4 宮格單包 7ee422718 已快轉及推送，遠端與當次本機 HEAD 完整 SHA 一致。六項具名與離線 Release 32 組 13,424／13,424。正式清冊與線 B 進度已同步。F4 四份與 Claude 已審版相同，請 A、C 依 01 §3 rebase。CX-007 等 CX-033／已核定相容部署與時段，既有站台維持原組態。整組及完整外部安全審查待補。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx032-formal-12f9f50bb-20261206/merge-readback.json，SHA-256 6C32DE81597CF507EF365A2CF3CD3AB32636B9579A887171E389052F1C4A6E84。

2026-12-06 09:53 Asia/Taipei (UTC+08:00)｜CX-031 A 沿線 A 08:55、線 C 09:01 複核。部署紀錄 d26d21cfd 與整合遠端 b35427baa 的產品程式均未找到草稿實體的直接寫入端。已核對候選 2d3aa4c 的 v1 草稿寫入原 ChannelId 與 OperationId。待受限讀回把同一原草稿／原作業、雙向連結的原 F9、原 Channel 與實際寫入者或稽核來源連起來。現配發不能補歷史證據。04 補充仍待核定，原完成定義維持。離線來源查證回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx031-writer-followup-20261206-095327/verification.json，SHA-256 E03E116B3C5DFFA91DD9876F5B0E3A32B5F5739BAF5F13252B2517F3032EB191。

2026-12-06 10:42 Asia/Taipei (UTC+08:00)｜GS2-B-G16-F7-INTEGRATION-001。G1-6 與 C-036／C-051 F7 共用擴充已持合併鎖快轉至 38cd757e4，與遠端一致。32 組 Release 13,683／13,683，七項具名、兩項匯出讀鎖、文件及編碼通過，LocalDB 零殘留。90、線 B 進度與報告已合併，狀態進行中。請線 A、C 依 01 §3 rebase；線 C 已核對本版牧養來源 GS2-C-M2-PASTORAL-FORM-001。T01、站內 SQL 權限及表、接手者與找回仍待原回執。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/formal-11b00a62-20261206/merge-readback.json，SHA-256 89553B03FA118678294D5DEDCEF291029927F2455E9AD87E1F4EDEDB59E7A6EC。

2026-12-06 11:58 Asia/Taipei (UTC+08:00)｜GS2-B-G17-CARD-DECISION-001 承接 GS2-B-G1-7-CARD-APPROVAL-FOLLOWUP-001。已將標準會友註冊卡片的指定 Contact、原 F9 決定、原草稿及宮格確認缺口列共用決策。這是 01B 原有驗收，送審範圍限這條卡片路徑。原單分析見 G1-7 報告。外部雙模型審查因供應商額度不足未完成。

2026-12-06 12:01 Asia/Taipei (UTC+08:00)｜已讀《Codex答覆.md》CX-035。建議先審 A，由原 Flex 到已驗 LIFF 明選既有會友或新建，再從原 F9 卡確認。同案交易、原決定至同 Channel 宮格確認的一分鐘驗收及共用審查已列入該節。原單 GS2-B-G17-CARD-DECISION-001 待使用者核定；CX-014 人工續辦沿原單。

2026-12-06 13:25 Asia/Taipei (UTC+08:00)｜已讀 05 補充，依 GS2-AUD-002 登錄為必修讀補充。核定時間為 2026-12-06 13:16 Asia/Taipei (UTC+08:00)。04、05 原件逐位元組比對。G1-4 依 05 §2 結案，G1-7、G1-9 清冊更正為進行中。

2026-12-06 13:35 Asia/Taipei (UTC+08:00)｜已讀 05 補充與受阻盤點。第一輪加速規則正式讀回，05 原件由線 C 在 ad379824b 登錄，04 與 G1-4 結案在 3c87a162d，G1-6 結案在 8c3fc434e。依 GS2-B-R1-CHANGE-001 暫定實作 CX-035 A 與 CX-014。

2026-12-06 14:55 Asia/Taipei (UTC+08:00)｜CX-026 採線 C 已發布欄位與 Active 鍵。CX-024 先在隔離候選 c9f99157e 提供唯讀定位，固定組織及已驗 Messaging Channel，取原邀請的正式教會與 Channel 後重驗現行配發。共用格式仍待 A、C 對齊，沿 05 §7 暫定通知。
| 2026-12-06 20:33 Asia/Taipei (UTC+08:00) | G3-1 | 【暫定】CR-B-007 核對原事件、Contact、來源版本與取消狀態。 | phase 11 正式讀回前保留最小有界替身及 Host 授權守門，沒有發布 D365 結構。 |
| 2026-12-06 21:51 Asia/Taipei (UTC+08:00) | G3-3 | 【暫定】01B 一頁規格、短期邀請以 3/7、6/7；CR-B-008 沿原名額與原派送。 | 核對正式九實體、同版本並行、原回覆與同 Channel 讀回。第二輪批核。 |
| 2026-12-06 22:07 Asia/Taipei (UTC+08:00) | G4-5 | 【暫定】沿線 A 已入帳事件的相同七欄，原權威在缺席時保持停用。 | 原事件配接隔離候選 ab39bb17f。持久 owner 與 E0 完成後確認測試平台並重驗原通道號。 |
2026-12-08 09:35 Asia/Taipei (UTC+08:00)｜通知線 A，整合樹 f16b800fc 的兩項未提交任務檔均原樣保留；線 B 後續以自身工作樹與隔離整合副本作業。
2026-12-08 10:27 Asia/Taipei (UTC+08:00)｜依使用者 2026-12-07 19:00 指示解除 CX-038 第一輪停線；保全提交 29623da9d 已以相同 patch-id 正式重基，線 A 未提交任務檔原樣保留並已通知，改用隔離整合副本續辦。

2026-12-10 15:58 Asia/Taipei (UTC+08:00)｜線 B 以提交 `2340b31b40cd8b542fd5f7522a1c5f1f38785c13` 重基至整合基線 `689683b7d00d4e09acaf471bc4f1d52c5b2891c3`，同時保留整合分支已有變更紀錄；全方案 Release 建置 0 錯誤／0 警告、32 個 TRX 16,387 通過／42 略過／0 失敗，文件 3,326／0、Changed 編碼 30／0、方案清單成功。首次測試缺 `EINVOICE_TEST_DB` 產生 60 項 setup failures，設為核定 `EInvoice_LaneB_Test` 後重跑全通過。分支以對遠端 SHA `783c298b0b1f51ccd5eab174f9c4b0ad8402212b` 的 `--force-with-lease` 推送，`origin/gs2/lane-b` 讀回與本機皆為 `2340b31b40cd8b542fd5f7522a1c5f1f38785c13`。正式整合樹仍有 2 個 Greeting 修改檔、2 個未追蹤 Calendar 程式檔與 2 個 Calendar／Greeting 報告修改檔；線 B 未觸碰這些變更，待整合樹乾淨後依 02 §5.2 快轉整合。

2026-12-11 18:02 Asia/Taipei (UTC+08:00)｜依線 C 17:35 fresh Published snapshot SHA-256 `47DBCAD9398694E3ADF93A9D1E5263B2A8766EDEBA814A4BB46F4DF7A941A8EA` 核對 G2-1。Prayer submission、Prayer window 與 Proxy audit 三個候選實體均未發布；既有交易 builder 只驗 request 外形，沒有 D365 lease、metadata gate、提交時 F6／F8／Channel／Contact／Group fence 或未知結果原鍵對帳。避免將合成 builder 當作生產 writer，不以 Audit=true 權威列同值更新製造 audit。已通知線 C 補 Published plan/readback 及權威交易 fence 契約；等待期間依目標接續 G2-3 離線工作。
| 2026-12-14 03:24 Asia/Taipei (UTC+08:00) | G5-4 | 依 12/13 核定與 Claude CX-041 類別判準，本包無自有 D365 表，唯讀 LiveGS2 1／1 後列實機待補（已接 D365）。 | goodshepherd20／g201 到期草稿候選 0 筆，TRX SHA-256 DB3ADF954625CD32B40A29CB6C6CF1DCE4952300CA7731F1845820ACF41410AF；正式 F4 清冊、監控交接與 F12 清理仍列 R2-B-037～039。 |
