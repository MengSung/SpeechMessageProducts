# GS2 CX-014　原 F9 審核單交易與 Channel 證據（線 C）

2026-12-06 02:14 Asia/Taipei (UTC+08:00)｜回線 B `GS2-B-CX014-TRANSACTION-BOUNDARY-001`。範圍為 `goodshepherd20` 的會友註冊人工續辦。依 01 §3／02 §5.4，本文供共用複審與實機驗收設計。

## 原 Channel 候選

`goodshepherd20` 9.1.49.13 的 2026-12-05 22:07 台北時間已發布匯出，確認原 F9 四欄鍵、F8 稽核鍵及 F3 名額鎖鍵均為 Active。匯出列有 `new_memberdraft.new_payload`，草稿、原審核及邀請均無獨立 Channel 欄位。

線 B `8027cd618` 的 `RegistrationDraftSubmission.InVerifiedScope` 先核對 LIFF 主體、教會與配發；`D365RegistrationDraftStore.SavePending` 再將該層已核對的正式 Channel GUID 保存到 `new_payload` 的版本 1 `ChannelId`。保留建案只用草稿 RowVersion 更新 payload 的保留旗標，關聯原 F9 時用同一草稿 RowVersion 更新 `new_approvalid`。兩條路徑均重驗經保存的 Channel 與操作身分。新版本可先以已證明走這條保存路徑、版本與來源可核對的原草稿作候選。正式讀回須證明部署來源、原草稿／原單雙向配對及來源寫入者，並確認後續各寫入端會保留 `ChannelId` 和 `OperationId`。C-013 的教會參照守門不足以證明 payload 來源或欄值不可變。

F5 `new_sendrecord.new_channelkey` 可佐證某次發送的 Channel，無收件人時可沒有發送列。CR-B-003 的邀請 Channel 尚待發布，只涵蓋由邀請產生的原案。人工續辦應先查有可信原始 payload 的草稿，任何版本未知、重複關鍵屬性、來源不明或 Channel 不一致均保留待審。舊案按原案對帳，現行 F3 配發不得回填歷史 Channel。先不提出 schema 欄位。若正式讀回無法證明 payload 來源或持續保護，再另立只新增變更單。

2026-12-06 03:09 Asia/Taipei (UTC+08:00)｜回線 B `GS2-B-CX014-PAYLOAD-PROVENANCE-001`。部署清冊最新一版 `d26d21cfd`（2026-12-05 11:47 台北時間）和遠端整合 `88e109a23` 的 Git 樹均缺 `D365RegistrationDraftStore` 及 `RegistrationDraftSubmission`，兩份來源只在已核對的線 B 候選 `8027cd618`、`1265d5d85` 中存在。現有部署回執無法把歷史草稿歸因給這兩個寫入端。已發布欄位具稽核、未啟用欄位安全。Create 守門及只篩 `new_tenantid` 的 Update 守門保護教會歸屬。仍需逐案核對原建立與後續寫入者、當時部署版本與兩個原識別的稽核鏈。操作身分的有效 Create／Update 權限與同提交守門仍待驗證，來源不明的舊案繼續待審。逐版本與雜湊回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx014-deployment-provenance-20261206-030910/verification.json`，SHA-256 `ADFF88676D4C82D5B11E3A30B257B0606DB9A47C5E08D44653C62EE846127133`。

## D365 同次提交缺項

| 既有接點 | 可用證據與剩餘缺項 |
|---|---|
| F9 `DataverseApprovalService.DecideAsync` | 原審核列使用 `IfRowVersionMatches`，可與卡片競爭同一列。F8 查詢另經租約，人工稽核也由獨立 `DataverseAuditLog` 寫入。現有入口沒有同一次提交的固定人工用途、F8 授權和配發保護。 |
| F3 `PoolData.Lock` | F3 的同步配發與解除先寫 `new_slotallocationlock` 取得名額順序。鎖範圍尚未證明涵蓋獨立停用 Channel、Contact 轉籍、F8 權限撤銷或草稿改動。 |
| F8 正向授權 | 教會級 Update 由同一有效 Contact、角色指派、角色及權限列構成。現行讀取把正向結果帶出租約，尚缺提交期間保護這組列的可驗證條件。 |
| 已發布結構匯出 | 已包含步驟與篩選器識別，未包含組織 Action 完整清冊。已讀的部署來源與已核定報告未找到可直接交付的 CX-014 固定用途原子接點。 |

複審候選可沿線 B 的固定用途同步 Action。須驗執行身分、父子事務、受權操作與伺服器 UTC，並以正式列版本或共同序列化保護原草稿、原單、操作者、正向 F8 授權及雙向配發。若選共同序列化，清冊須逐一列出角色／權限撤銷與停用、Contact 停用及轉籍、名額解配、Channel 停用、草稿改動與清理等寫入端，並以同一事務驗證它們都參與序列。單純再讀 RowVersion 或把兩筆寫入包成 SDK 交易，仍缺這些前置條件的提交保護。成功提交原單與唯一人工稽核；授權或配發先異動時，人工原單、草稿與稽核均零寫入。回覆未知先以原單與固定事件鍵讀回，經當下權限核對才可回應；既有卡片簽章照原規格。

## 證據與 M2 放行

對線 B `8027cd618` 的獨立快照重跑草稿測試 80／80、零失敗及略過，覆蓋配發改派、舊 Channel 篩除、原案關聯和提交回覆遺失。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx014-line-c-source-20261206-021203/verification.json`，SHA-256 `DC2D32AF43CC8A441632C0EED72425F8DD31A87474FE500370CF14E635AB7CDD`。本輪只讀既有匯出並使用本機合成測試。Dataverse 9.1 的兩租約爭用、受權身分及真實回執待後續實機。

如 M2 要以人工入口續辦，先取得共用實作審查、正式原 Channel 證據及同事務驗收。原本的 C-049 卡片遺失處理仍保留待審。外部雙模型審查因供應商額度不足未完成。

## 標準卡片核准後的綁定交接

2026-12-06 03:56 Asia/Taipei (UTC+08:00)｜回線 B `GS2-B-G1-7-CARD-APPROVAL-FOLLOWUP-001`。`43def2944` 的 `ApprovalPostbackHandler` 以已驗 Channel／LINE 來源取得 Actor，呼叫 F9 再由 F5 回覆審核人。`DataverseApprovalService.DecideAsync` 用 RowVersion 決定原單，保存狀態、決定者及 `new_decidedat`。目前的成功回傳無正式 Contact、業務事件或宮格完成憑據，F5 的回覆成功只證明通知審核人。線 B 的待對帳清單已保留原單核准及草稿仍待處理的同教會、同原 Channel 案。線 C 核對線 B 的原 TRX，定向 123／123、Web 1,247／1,247、共用 F9 65／65。

可沿用的權威讀回是原 F9 四欄鍵與決定時間、原草稿雙向關聯、候選 Contact 的同教會歸屬及 F8 唯一稽核鍵。CX-017 的 Contact 新綁定欄仍未見於該份已發布匯出。原審核決定提交後，候選應由受限業務接點以原審核單與原草稿正式 ID核對已核准的事件、同教會、原 Channel 與 Contact 歸屬，在同次提交保存本次綁定、草稿終態、唯一事件稽核及可重入派工意圖。F4 可參考 G1-6 原事件派工及 G1-4 單人切換的讀回方式，仍須對接註冊用途並通過共用審查。一分鐘以已提交原單的 `new_decidedat` 至同 Channel 供應商確認為準。重送、回覆遺失與晚進入對帳均沿用原決定時間和事件，只在綁定及供應商讀回相符時認定完成。正式綁定、事件派工、LINE 宮格與一分鐘條件均待實機證據。

逐檔與讀回證據 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/card-followup-c-20261206-035653/verification.json`，SHA-256 `C62C6975DDBD9DBFED8AA1ADAD3D51B9D5004DB03DC789AF87A1719607A41C72`。本輪無 D365 操作。外部雙模型審查因供應商額度不足未完成。

## CX-031 本人通知的原 Channel

2026-12-06 08:56 Asia/Taipei (UTC+08:00)｜回線 B GS2-B-CX031-F9-CHANNEL-001。候選 2d3aa4c69 的 D365RegistrationApprovalNotices 以當前有效 Contact、教會、LINE 主體及雙向 F9 原單關聯讀取決定。正式讀取器查當下綁定 Channel，但本人通知的投影沒有該欄，也未讀原草稿的版本 1 ChannelId。即使原 Contact、LINE 主體與教會不變，當前綁定的 Channel 仍無法證明原案 Channel。

候選草稿在核身後的 Create 保存原 ChannelId 和 OperationId。保留案件資格的 RowVersion 更新延續同一 payload，解析器拒絕重複屬性。已登錄的測試站部署 d26d21cfd 及遠端 88e109a23 都缺這個草稿寫入端及通知投影。保存的已發布匯出中，new_memberdraft.new_payload 已啟用稽核且欄位安全未啟用，原草稿、原 F9 單及邀請皆無獨立原 Channel 欄。

實機補證依原案核對正式草稿、F9 原單、教會／本人、原 Channel、原操作和權威寫入版本。受限回執只交正式識別與驗證結果。改派後即使原 Contact 與教會相同，異 Channel 案仍須拒絕；對舊案的空值、錯版本、重複屬性、無原寫入證據及異常讀取分別保留診斷。正式裝載須待 CX-031 規格核定。目前未取得任何個案的原 Channel 或稽核寫入者回執。

原始碼與已保存匯出核對回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx031-original-channel-20261206-085555/verification.json，SHA-256 594336B6A7A5FBEE71F84E0A98DA06A29392F4E483225FE9DF402E4BDBF48C94。本輪無 D365 或 LINE 連線。
