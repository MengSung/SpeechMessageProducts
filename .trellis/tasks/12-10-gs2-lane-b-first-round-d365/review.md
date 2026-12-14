# 審查紀錄

2026-12-11 18:42 Asia/Taipei (UTC+08:00)｜本機覆核 G2-4 D365 adapter candidate。四個 Greeting 介面共用 scoped adapter；固定 goodshepherd20 才註冊，正式 owner 不存在時 `GreetingHosting.Add` 先行關閉 F4，candidate 僅通過 schema gate 後以固定 blockers 拒絕。Greeting Web Release 27／27 通過；TRX SHA-256 `9FFF246905839E30F467361897F7FAF62D27593C28C5E375D28E8B225795B594`。無業務列 I/O 或 LINE 傳輸。此為離線候選，不代表資料端接通；外部雙模型審查因供應商額度不足未完成。

2026-12-11 18:18 Asia/Taipei (UTC+08:00)｜本機覆核 G2-3 AddLaneB Care adapters。固定 goodshepherd20 下新增的三個 D365 adapter 均可解析；錯誤 Channels 組織時資料端不註冊。相關 Care Web Release 152／152 通過，文件說明 3,360／0，git diff --check 通過。D365 adapters 保留 Published metadata／權威缺件 fail closed。升級／自動結案 Core services 尚無耐久 F4 work source，故不宣稱已登記；沒有 D365／LINE 呼叫或 LiveGS2。外部雙模型審查因供應商額度不足未完成。

2026-12-10 14:55 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。依使用者既有指示，未呼叫 Gemini、Claude 或外部模型執行器，也未將本地檢查標記成雙模型通過。

本輪 G2-4 Host 組合變更由本機 Release 定向測試覆核 10／10 通過。全方案重基後守門及後續整合版本仍待完成，本紀錄不代表最終審查或交付驗收。

2026-12-10 19:52 Asia/Taipei (UTC+08:00)｜本地 G1-7 續核為 42／42 通過，TRX SHA-256 `FAB46D501BA7632D79C0B7D5F2107C63CDE01E8E3E3223F3753357CD67E65065`。審閱目前 AddLaneB 條件及 purpose handler 清冊後，確認生產端只有 Administrator handler；MemberBinding／ProxyRegistration 的持久交易 owner 尚缺，故正式邀請文字入口仍未註冊。這是本地查核紀錄，不是外部審查、D365 讀回或 LiveGS2 證據。外部雙模型審查因供應商額度不足未完成，未標為通過。

2026-12-10 20:13 Asia/Taipei (UTC+08:00)｜G1-6 LiveGS2 單案重驗在 F8 `new_pastoralnode` 教會級 Read 回 `NoPermission`；測試在讀牧養設定／節點 baseline 與牧養資料列寫入前停止。建立節點 0、資料列寫入 0，`test-env-d365.lock` 已釋放。受限意圖 SHA-256 `EF5DE3B9B07BB4DD96F7906FFB45AFCEF9B7836B8B222147A57D9F21CA4C00AD`，TRX SHA-256 `11BA6F914315212B3EE6E2FE62F0A5453F69122C1EF42C2F254F88B8FE8D9F29`。這是失敗前置的 LiveGS2 結果，不標記功能通過。外部雙模型審查因供應商額度不足未完成。

2026-12-11 Asia/Taipei (UTC+08:00)｜本機審查 G1-7 管理員邀請交易候選。定向 Release 75／75 通過，包含 owner 首次失敗後同原事件重送、失敗窗口同交易 CAS 清除及 Published metadata 缺表時零寫入拒絕。文件守門 3,327／0、六個變更 C# 檔 UTF-8 無 BOM／CRLF／檔尾 CRLF、`git diff --check` 通過。手動確認正式邀請 handler 仍未註冊，MemberBinding／ProxyRegistration owner 未完成，故本候選不構成 G1-7 結案。外部雙模型審查因供應商額度不足未完成，未標示通過。
2026-12-11 01:31 Asia/Taipei (UTC+08:00)｜追加本地 G1-7 service 級重送驗收。76／76 通過，確認管理員候選重播不耗用邀請，generic Administrator 分離耗用已 fail closed。TRX SHA-256 `F85EEF4216BA986778B7E1BBC3CC006C3512F7B54E475CCEDE0E194E341581C8`。文件守門 3,329／0、C# 位元組檢查及差異格式檢查通過。外部雙模型審查因供應商額度不足未完成。
2026-12-11 04:41 Asia/Taipei (UTC+08:00)｜本機 Web.Tests Release 全套 2,725／2,725 通過，零失敗、零略過；TRX SHA-256 BEAE0AF755C43D07C09C572C9B3B9D7FFBCC18ABE125B2EE9CB3C38976B0D074。此結果只覆核本機離線測試。外部雙模型審查因供應商額度不足未完成，未標示通過。
2026-12-11 06:04 Asia/Taipei (UTC+08:00)｜本機覆核 G1-7 ProxyRegistration 候選。定向 Release 61／61、完整 Web.Tests Release 2,735／2,735、LIFF Node 4／4 通過；文件說明 3,336 檔零失敗，13 個變更 C# 檔 UTF-8 無 BOM／CRLF／檔尾 CRLF，git diff --check 通過。候選只以原事件 Reply 傳送短效主體綁定票證，資料寫入包含邀請 CAS、草稿與 audit Create 於同一交易，結果未知沿原業務鍵讀回。未取得新鮮 Published schema 或 LiveGS2，故不宣告資料端已接或包結案。外部雙模型審查因供應商額度不足未完成。
2026-12-11 07:12 Asia/Taipei (UTC+08:00)｜本機覆核新增 G2-3 與 G3-1 fail-closed D365 adapters。G2-3 focused Release 10／10；G3-1 Web Release 建置通過、focused 6／6（no-build）。文件守門 3,342／0，git diff --check 通過。G2-3 adapters 受 CareTask／CareLog CAS、F6 角色、原小組、durable outbox/F4/F5 owner 缺件阻擋；Calendar adapters 受來源版本、受眾／撤權同交易 authority、Published source/dispatch 欄位缺件阻擋。兩者未註冊 Host/F4，未讀寫業務列。外部雙模型審查因供應商額度不足未完成。
2026-12-11 07:18 Asia/Taipei (UTC+08:00)｜重新執行完整 Web.Tests Release，G2-3／G3-1 候選及既有 Web 案例合計 2,748／2,748 通過，零失敗／略過；TRX SHA-256 B30B828F6EB827D9D5DC3F260DF4C75876321B5DC128C58578ECD3F03247CA8D。文件守門 3,342／0，新增 C# 位元組檢查與 git diff --check 通過。外部雙模型審查因供應商額度不足未完成。

## 2026-12-11 12:35 Asia/Taipei (UTC+08:00)｜G2-2 線 B 本機品質覆核

G2-2 七個 D365 ports 已在 AddLaneB 固定 goodshepherd20 組態解析；報表寫入使用原子 transaction，快照只允許 Published metadata 與 RowVersion CAS gate 通過後存取。F8 `weekly_report` 仍是暫定碼，缺 Published 權限時 fail closed。週報 Memo 上限 400 及路徑快照欄位已對齊線 C 10:16 readback。離線測試包括 Web Weekly 105／105、Core Weekly net10.0／net48 各 74／74、完整方案 32 TRX 16,642／16,642；建置 0 錯誤、67 項既有警告。文件說明 3,359／0，14 個 C# 檔 UTF-8／CRLF 位元組檢查及 `git diff --check` 通過。MSSQLLocalDB 已停止。

LiveGS2 未完成。執行前發現線 C 正持 `test-env-d365.lock` 套用 CR-A-013，沒有覆寫或釋放該鎖；G2-2 weekly snapshot 欄鍵及 F8 `weekly_report` 權限亦沒有 Published readback。資料端仍 fail closed，狀態沒有改為已接 D365。離線 QueryExpression 測試不代表 D365 LiveGS2。外部雙模型審查因供應商額度不足未完成，沒有標示為通過；本筆只記本地覆核，不是最終審查或交付驗收。

2026-12-11 17:41 Asia/Taipei (UTC+08:00)｜本機 G1-7 Release 重驗 60／60 通過，零失敗／略過，TRX SHA-256 `A9421BD85B9CD3BDA42C20BBD6B37FB3BCCECE3F41C06F94947AF9BF51AFB9C0`。範圍僅限邀請 service、registration decision／selection、member binding、proxy handler 與 AddLaneB 組合測試。這不是外部審查。外部雙模型審查因供應商額度不足未完成，未標記通過。
2026-12-11 17:47 Asia/Taipei (UTC+08:00)｜G1-6 fresh Published metadata 指向 Active `new_ak_tenantsetting`，但同一輪 goodshepherd20 LiveGS2 執行期 SDK 仍回 missing。測試在查詢牧養業務列前停止，牧養節點及稽核寫入均為 0；只建立後精確清理本輪暫時 admin role assignment，readback 確認不存在。外部差異交線 C 對帳，未把 LiveGS2 記為通過；外部雙模型審查因供應商額度不足未完成。

2026-12-11 22:46 Asia/Taipei (UTC+08:00)｜Care 候選觸發啟動回歸已用具名測試重現並修正，綠燈 Care／Greeting 178／178。F4 檢查不採用稍後註冊的候選。外部雙模型審查因供應商額度不足未完成。

2026-12-12 08:22 Asia/Taipei (UTC+08:00)｜F4 關懷升級／自動結案接入 AddLaneB。只有固定 goodshepherd20、正式原事件來源及交易齊備時才啟用。原事件與各教會、工作種類分鍵；版本競爭重讀原事件，原層級重播不可觸發下一層。Care／Greeting Release 187／187，TRX SHA-256 712CF28B15E5E60930D0CB07C6203203A31A64FBCF98B0044489DA2691F6DAEA。正式 D365 原事件來源及同交易 outbox 尚未接，未做 LiveGS2。外部雙模型審查因供應商額度不足未完成。

2026-12-12 08:54 Asia/Taipei (UTC+08:00)｜R1 補完第 1 項／第 10 項 G1-7 草稿與原 F9。提交 1020156ed0ac252a3c62f50f69d288a42c95b249，會友定向 Release 332／332（TRX SHA-256 ED51C91336AC5861C88AC46D1D1AD41FD809C25B6A627ACE6B7430222EC7657B）；Draft_D365_CreateReadbackCleanup 1／1（TRX SHA-256 28C92408C4AA90504686F5A4A0BDB5E0D463BD3181870C0D49D9ED6E7E0EDC26）。在 goodshepherd20／g201 走正式草稿存儲及 F9 建案，讀回同一正式 ID、雙向關聯，重送後兩列版次未變，以列版本條件交易清理並確認原鍵歸零。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/draft-live-b8fd84225dbd4d51a496d36db1c2ffc4/readback.json，SHA-256 79FEDB7628CD635860A5C33A6390FB84C07B7902C7DFA757578D19668CF88788。07:54 線 C Published 快照 SHA-256 6BBD7D537927A4EBC293CF7761DD1CBCCDDD287705F6AFF3DE96B0A84B1C7341 已核對草稿與 F9 的 Active 鍵與並行能力；CR-B-009 的失敗視窗表及 CR-B-010 的保護碼欄仍未發布，邀請並行兌換、原 F9 決定與同 Channel 宮格實機仍未完成。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:01 Asia/Taipei (UTC+08:00)｜R1 補完第 10 項 G1-7｜19a7e1c51ddb66a166560631b7d1122b5f1075de｜邀請服務 21／21、清理邊界 10／10、goodshepherd20 g201 Invite_ConcurrentRedeem_OneWins_D365 1／1。兩事件一勝，敗方摘要一筆，重送版次相同，兩列精確清理歸零。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/invite-live-a7bb45ca0428424aa3e9d4450b083a17/readback.json，SHA-256 251FFED3D43C7388EA36F78E11FD752EBA7C489774050D846E3CC4EEF730A98A。

CR-B-009／010 的 Published 快照 SHA-256 FAA4EBB5C45AD06BCF6FA09CA478C7116611FE4B8DDBA3237E858683B9296662，new_memberinvite(new_codehash)、new_inviteredeemfailure(new_channelid,new_subjectdigest) 皆 Active。以代註冊用途及合成主體驗證一般兌換存儲。前兩輪分別發生 SDK fault 與失敗摘要讀回異常，均已讀回清理成功。產品修正版次衝突碼及整秒日期投影，以原始事件精度判定十五分鐘鎖定。安全入口 WP=G1-7-Invite，TRX C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/invite-boundary-20261213/corrected/tests_net10.0_20261213080148.trx，SHA-256 7249C1CD6ED2A6F44B771E7FB6B917F0A0F6FB5EC2DA6A8A01DB88EAF577E6A7。兩把鎖已釋放。原 F9 決定與同 Channel 宮格、手機流程仍待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:11 Asia/Taipei (UTC+08:00)｜G2-1 3e33086d5。CR-B-014 代禱 17／17、代登 35／35。goodshepherd20 已發布結構唯讀 1／1，SDK 確認視窗 Active 鍵 new_contactid,new_tenantid。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-1/cr014-verified-0810/tests_net10.0_20261213081003.trx，SHA-256 7F754BE378A9D2138A2A3F8BA0CEE6D766A5448E5B039319CD7014DDD31A45E0。業務交易、共用 Channel 同值更新影響與撤權回滾待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:20 Asia/Taipei (UTC+08:00)｜線 B a0a3356e3。安全入口離線 93／93，goodshepherd20 唯讀 CR-B-012 關懷鍵序 new_operationid,new_tenantid、013 帳期通過。004 偏好欄 Audit=false、007 缺 new_reminderdispatch，兩案拒絕。業務交易待驗。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-primary-20261213。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:30 Asia/Taipei (UTC+08:00)｜G3-1 263e7774a 事件與封鎖日投影欄鍵離線 33／33，goodshepherd20 已發布結構唯讀 1／1。提醒派送另缺 new_reminderdispatch，來源授權與業務交易待驗。G2-3 70cf3ddaf 原操作必填 String(36) 與 Active 鍵原序共用驗證，離線 165／165。原小組及派送仍待 CR-B-015，同交易授權待接。外部雙模型審查因供應商額度不足未完成。

2026-12-13 08:38 Asia/Taipei (UTC+08:00)｜R1 補完第 1 項 G1-7｜f597d72c6｜原 F9 與草稿校正至 SDK 已發布欄序，稽核鍵相符。選人離線 56／56、goodshepherd20 原決定結構唯讀 1／1。原決定交易與同 Channel 宮格仍待驗。外部雙模型審查因供應商額度不足未完成。

2026-12-13 11:14 Asia/Taipei (UTC+08:00)｜本機審查紀錄。G2-3 AddLaneB/F4 派送組合提交 08de6ac96 已有安全入口 Release 212／212 通過，TRX SHA-256 A1E77028C0FAC34A3E913E857F5E0B5EAF30372968561B51AB8D72A3AEC431BC。固定 goodshepherd20 組態驗證不代表已發布 outbox Lookup／Active key、派送 lifecycle authority 或 LiveGS2。外部雙模型審查因供應商額度不足未完成，未標示為通過。

2026-12-13 11:24 Asia/Taipei (UTC+08:00)｜G2-1 實機回執檢核。安全入口 WP=G2-1 執行 2／2；AttendanceLiveTests 確認 8 次首寫、2 次原 envelope 重送、8 列讀回及 8 列／8 Contact 精確清理，`OperationPassed=true`、`CleanupPassed=true`。VerseSeedImporterLiveTests 讀回 500／500，`CreatedCount=0`。專用非平行 xUnit 集合使同工作包兩個持相同 D365 鎖的案例依序執行。TRX 0614DE867B6B36B1169BCD38C439C4E9D325AA1D71388EA319C1210F82C9772B；D365 lock 回讀不存在。這些回執不證明 Prayer／Proxy F6 權威或整包完成。外部雙模型審查因供應商額度不足未完成。

2026-12-13 11:24 Asia/Taipei (UTC+08:00)｜提交 dc74f00c1。先前序列化集合類型名稱觸發 CA1711，已改名為 `LiveGs2D365TestSuite` 並由安全入口複驗；離線定向 4／4、WP=G2-1 LiveGS2 2／2。測試回執核對簽到 8 首寫／2 原事件重送、8 列讀回、8 列與 Contact 清理完成；經文目錄 500／500 既存。原始碼三檔 UTF-8 無 BOM／CRLF／檔尾 CRLF，文件守門 3,412／0。外部雙模型審查因供應商額度不足未完成。

2026-12-14 03:24 Asia/Taipei (UTC+08:00)｜本機覆核 G5-4 依 12/13 狀態判準使用 goodshepherd20／g201 唯讀 LiveGS2 1／1 回執，TRX SHA-256 DB3ADF954625CD32B40A29CB6C6CF1DCE4952300CA7731F1845820ACF41410AF；到期草稿候選 0 筆。90 與線 B 進度資料已同步「實機待補（已接 D365）」。F4 清冊、監控交接與 F12 清理仍是第二輪待補。外部雙模型審查因供應商額度不足未完成，未標記通過。

2026-12-14 03:47 Asia/Taipei (UTC+08:00)｜本機審查 G3-3 metadata 閘門。已核對正式 adapter 只轉換 RetrieveEntity 的純 metadata 摘要，並在資料列 I/O 前檢查實體 ID／Name／Owner／Audit、欄位型別／長度／必填／Lookup／日期／Choice／整數範圍、RowVersion 及原序 Active key。具名測試注入各種漂移及重複鍵，並確認交易權威缺席時仍 fail closed。27／27 安全入口 Release 通過。未取得新鮮 D365 讀回，本次不宣稱 schema 當前仍相同或 G3-3 已接通。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。

2026-12-14 06:27 Asia/Taipei (UTC+08:00)｜本機 Release 全方案守門回執核對：27 個測試專案、32 份 TRX、16,877 通過、42 略過、0 失敗；Release build 0 錯誤、71 警告。彙總 JSON SHA-256 243E13326B497431EE147AF0C9A9D4F1F992A79A5DA5057AD6FD5A42020D8CF1。文件說明 3,420／0、方案 65 個專案／27 個測試專案／無重複。外部雙模型審查因供應商額度不足未完成，不得視為審查通過。第一輪包級工作與整合尚未完成。

## 2026-12-14 07:03 Asia/Taipei (UTC+08:00) 本地複核

- G2-3／G3-1 Published ReadbackOnly 在最新線 B 程式上分別 3／3、2／2 通過，TRX 與 SHA-256 已記於工作包報告。
- G2-3／G3-1 capability、交易、Host／F4 組合定向測試共 93／93 通過。G3-3 預設資料、交易 capability、Host 組合定向測試 32／32 通過。
- 本次 LiveGS2 僅查 Published metadata，未建立、更新或清理任何業務列。G2-3、G3-1、G3-3 自有資料列 LiveGS2 尚未證明，包狀態不變。
- G2-3 F4 原事件／claim／ack owner、G3-1 原來源與受眾同交易 owner、G3-3 原名額／Channel 同交易 owner 仍須核實。缺權威時產品路徑保持 fail closed。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-14 07:46 Asia/Taipei (UTC+08:00) G3-1 離線 schema gate 複核

- 變更只擴充離線 candidate gate 的固定字串長度檢查，提醒鍵 String(150)、派送鍵 String(128)、發送紀錄鍵 String(100)；沒有連接 D365 或執行業務資料列 I/O。
- 合成測試逐欄注入長度漂移並確認缺項回報，安全入口 Release 37／37 通過。TRX SHA-256 `A9CD442874D8CEAEC05A4020598B080749B1D52AC19924DC9779B82D4EC27AE1`。
- 本次本地檢查未發現阻擋；這不是外部雙模型審查，外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 07:59 Asia/Taipei (UTC+08:00) G2-3 F4 排程失敗契約

- `CareDetectionSchedule` 合成測試注入 F4 儲存 `IOException`，確認原例外物件傳遞、失敗不被轉成排程成功，恢復後的重試沿用同一教會／週鍵及本文。
- 安全入口 Release 3／3 通過，TRX SHA-256 `362C115F98FEFC4EB9CA7EA55452F0E57D8663F3855287051BF5E4B996780865`。沒有連 D365 或 F4 SQL。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。

2026-12-14 08:13 Asia/Taipei (UTC+08:00)｜G2-3 CR-B-015 離線比對線 C 20261213-224725 Published export 171C7D4F5F2D148B98F2676F66B7DB9014B0442BA5AC37255FDB0F0705EC9A41 與 gs2-20261213-fifth/cr-b-015.schema.json。new_level 小組、區域、牧者依序為 100000000、100000001、100000002。寫入、同案比對及派送讀取共用映射，原任務 new_escalationlevel 使用整數。安全入口 Care Release 227／227，含錯碼與三層往返。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-3/level-contract-20261214/tests_net10.0_20261214081159.trx，SHA-256 90E7C14172BA096DBD293AA01F0CD7CFF0BBD83B585CC3B8988D688554859173。文件守門 3420／0。線 C 窗口結束後驗正式 adapter 自有列寫入、讀回、精確清理。F4 權威列第二輪，產品缺權威時拒絕。外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 09:55 Asia/Taipei (UTC+08:00)｜G2-2 正式資料列閉環與本地檢查

- G2-2 修正提交 `7ebbfe73ad48d9863928c5c0ffa6fae9e6c4ec3f`。Weekly 安全入口 Release 113／113 通過；LiveGS2 主案例正式週報讀回 1 筆、並行兩次同結果、快照與本輪 pastoralnode／List fixtures 精確清理零殘留；失敗意圖冪等對帳 ReadbackOnly 1／1 通過。
- TRX 與 receipt 完整路徑及 SHA-256 已記於 `wp-reports/GS2-G2-2-週報統計.md` 和 `實作進度資料-線B.js`。
- 本地覆核確認日期只依 UTC 值轉台北曆日、拒絕 Local Kind、前置 fixtures 以同一 ExecuteTransaction 產生並按本輪主鍵／RowVersion 清理。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。

## 2026-12-14 12:02 Asia/Taipei (UTC+08:00) G3-1 F4 離線故障測試本地審查

- 新增測試只使用嚴格 Moq 與固定 goodshepherd20 產品 scope，不建立 D365 lease，也不呼叫 SQL、LINE 或 F4 持久 scheduler。
- 無效原工作本文在 source lookup 前拒絕；來源 `IOException` 以同一例外物件傳回呼叫端。兩案均確認 reminder store 與 gateway 零呼叫，未將未知來源結果轉為空集合。
- 安全入口 Release 7／7 通過，TRX `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/calendar-f4-fault-20261214-1209/tests_net10.0_20261214121015.trx`，SHA-256 `69881381123D022E087DEE2B63E64EF99E65258AA6C18960303F548615D05B81`。`check_file_documentation.py` 3,423／0，`git diff --check` 通過，C# 位元組契約通過。
- 未發現本次 diff 的本地阻擋項。外部雙模型審查因供應商額度不足未完成，維持未完成狀態。

## 2026-12-14 12:26 Asia/Taipei (UTC+08:00) G3-3 LiveGS2 驗收覆核

- 最新 Published 匯出 SHA-256 `9E9D91023C6C77D85B0607942CE92A0F561CDEC10488A42277F0D5A90C32BC55` 中，`new_servicerole`、`new_conflictgroup`、`new_conflictmember` 的三把 Active key、欄型、RequiredLevel、Lookup target、Audit=true 及 RowVersion 與目前 seed adapter gate 相符。
- 首次失敗出自測試的 `new_isactive` 斷言與正式 seed 不同。失敗後 intent 保留；後續安全重跑沿 g201／同一隨機前綴及 RowVersion 精確清理 61／5／20 列，讀回 0 殘留，再執行新一輪 1／1 通過。
- 成功 TRX `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-20261214-1223/tests_net10.0_20261214122416.trx` SHA-256 `3E96E5CAAD9B80A8BA1A299C6CB7BCF7339BBA5180F2E1F4108E279B77448E10`。成功 run 的 cleanup JSON `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-61e89f9d18fe4df4947da25908966552/cleanup-readback.json` SHA-256 `D2C01E1C88C243DB0EC990544CACD114FCCE5DBDD81193255ABF9DACC670DE73`。
- 目前僅三張種子表完成自有列閉環，其他 G3-3 表及交易／排程 Host 路徑仍須續作；未變更整包狀態。外部雙模型審查因供應商額度不足未完成。
