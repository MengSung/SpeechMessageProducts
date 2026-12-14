# 審查狀態

外部雙模型審查因供應商額度不足未完成。依使用者指示，目前不呼叫 Gemini、Claude、Start-CcgDualModelRun.ps1 或 codeagent-wrapper。每批變更以本地 Release 測試、文件／編碼檢查、差異檢查及必要的 LiveGS2 受限回執驗證。此任務仍進行中，未作最終審查或交付驗收宣告。

2026-12-10 17:53 Asia/Taipei (UTC+08:00) G2-1 代登 Channel fencing 離線定向測試通過，Core net10／net48 各 6／6，AddLaneB 組合 5／5。TRX 位於 `C:\ProgramData\SpeechMessage\evidence\gs2\G2-1\proxy-channel-contract-20261210-1753\`。其他工作包仍待續驗。
2026-12-10 18:13 Asia/Taipei (UTC+08:00) G1-7 F4 timeout / unknown outcome regression Release 8/8, TRX SHA-256 `AE9868611147B10BDB793F893509E3D8055BDB1C9A9D402ECA33731BBC13FF18`. The synthetic case verifies the original F9 decision is written once, timeout remains unknown, and reconciliation uses the original Channel and OperationId.

2026-12-10 18:13 Asia/Taipei (UTC+08:00) Reviewed lane C's fresh goodshepherd20 metadata export from 13:54, SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`. `new_memberinvite.new_codeprotected` is absent and `new_inviteredeemfailure` is absent. `new_memberdraft` Active key order is `(new_lineuserid,new_tenantid)`; `new_auditentry` Active key order is `(new_eventid,new_tenantid)`. This readback is captured as a precise blocker, not permission to write D365. The G1-7 redemption entry stays unregistered until its published fields and purpose transaction owners are complete. External dual-model review remains incomplete because provider quota was unavailable.
2026-12-10 18:14 Asia/Taipei (UTC+08:00) G1-7 F4 timeout / unknown outcome regression rerun Release 8/8, TRX `C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\f4-timeout-reconcile-20261210-1814\g17-f4-timeout-reconciliation.trx`, SHA-256 `526A7671FBD57744F7CF1DA158628D5D999D4E4C34AC7848994DA6F884A0EF58`. No D365 or LINE access.
2026-12-10 18:34 Asia/Taipei (UTC+08:00) G2-1 LiveGS2 passed 1/1 on goodshepherd20 / g201. Eight synthetic contacts produced eight successful first Create responses, two original event replays returned AlreadyRecorded, all eight weekly rows read back, and the exact-prefix cleanup removed eight rows and eight contacts. Receipt SHA-256 `45FF820620D0EAADC91424F4EED3132E5F3EC33F503300950E043CC4D58FFBD7`, TRX SHA-256 `5C7DA496AA7BD4FD057330DB405370E61EC2CE3FC8EF8669CF6325BFF6B83AA6`. The test used synthetic channel/envelope/reply dependencies. The same fresh metadata snapshot confirms CR-B-014 prayer tables are absent, so prayer and proxy transactional writers remain gated. G1-7 remains the first incomplete package.

2026-12-14 00:27 Asia/Taipei (UTC+08:00) G2-1 LiveGS2 self-owned data persistence passed 1/1. The test used the Prayer writer's shared persistence transaction and `D365AttendanceWeeklyStore.Commit`, confirmed replay/readback, and deleted six current-run records in exact child-to-parent order. Before creating the current run, it reconciled and removed five records left by the failed 00:08 attempt using saved intent identifiers; all seven intents now have cleanup markers. TRX SHA-256 `1AD6EEB4FDE8F8A9B6200850C433518C5B6D28621B233A2CCB73D9E73CD07195`. This does not verify F6 or Proxy authority, proxy audit persistence, or F4/F5 business transaction ownership. G2-1 remains incomplete. External dual-model review remains incomplete because provider quota was unavailable, as instructed.


2026-12-11 16:36 Asia/Taipei (UTC+08:00) 欄型統一定向 Release 7 類測試 58／58 通過，含行事曆來源 String(36)/String(19) gate、Care D19 fence candidate、G4-5 GUID/D19 與 metadata gate、週快照 Published key／主鍵型別 gate、週報欄位讀回測試。python tools/RepoQuality/check_file_documentation.py 檢查 3,360 檔、0 失敗；Changed UTF-8／CRLF 守門檢查 17 檔、0 問題；git diff --check 通過。外部雙模型審查因供應商額度不足未完成，未標記通過，未呼叫外部模型。G2-2 LiveGS2 只通過快照建立、CAS 換版、讀回及精確清理；週報因 g201 歷史 List mapping 為 0 在寫入前拒絕，整包仍未完成。


2026-12-11 16:50 Asia/Taipei (UTC+08:00) 共用整合工作樹 B 產物已與線 B 追蹤版本核對，已保全於線 B 提交並移除整合樹重複副本；A 的 Greeting／Members 變更與 C 的進度／報告檔保留原樣，協助單已通知 A 清理其 owner 檔並通知 C 整合前置尚未全乾淨。


2026-12-11 16:55 Asia/Taipei (UTC+08:00) G2-2 已依線 B 接手更新進度 JS 與 90，狀態明確維持「實機待補（資料端未接）」。完整 Web.Tests Release 2,850／2,850 通過，零失敗／略過；ProgressPage 28／28、JS syntax、文件說明 3,360／0、Changed encoding 17／0 與差異格式檢查通過。G2-2 LiveGS2 只有週快照生命週期通過，週報因牧養節點與歷史 List mapping 為零在寫入前拒絕，未完成整包實機驗收。
2026-12-12 19:12 Asia/Taipei (UTC+08:00) G2-4 CR-B-016 結構候選 gate 的安全入口定向 Release 12／12 通過。TRX SHA-256 `0D5A1C20E93A1839E9D866393EBCF58A65746B9B61EC7A79BEC5318CACFC73A7`。文件說明 3,401／0、`git diff --check` 與兩個 C# 檔位元組檢查通過。第一次建置失敗於本次新增 gate 缺少 Active key helper，補正後重跑通過。這是本地驗證，不是外部審查、D365 Published 讀回或完整交付驗收。外部雙模型審查因供應商額度不足未完成，依使用者指示維持暫停。

2026-12-12 19:22 Asia/Taipei (UTC+08:00) G2-4 CR-B-016 欄位 RequiredLevel 與 DateOnly 行為負向案例由安全入口定向 Release 15／15 通過，TRX SHA-256 `D3621C4FCC71AA5A102051448DC6A0FD49BC66A1E99138AC64759F196373EE1B`。文件說明 3,401／0，`git diff --check` 通過。此為本機候選測試，不代表 D365 Published 讀回、外部審查或交付驗收。外部雙模型審查因供應商額度不足未完成，依使用者指示維持暫停。

2026-12-12 19:55 Asia/Taipei (UTC+08:00) G2-4 原子日額度 store／AddLaneB readiness 接線與合成交易測試經安全入口 Release 23／23 通過，TRX SHA-256 `2FEFC536382AC38A83AB4E3AD890D2D7F4E9FCA16ED389380D8E45C8BB6DF834`。測試只驗合成 SDK 的單一交易命令形狀、CAS、full skip 與 accepted 結算，不是 D365 Published 或實機回執。CR-B-016 尚未讀回前 store fail closed，F4 authority／F5 owner 仍未就緒。外部雙模型審查因供應商額度不足未完成，依使用者指示維持暫停。

2026-12-12 20:02 Asia/Taipei (UTC+08:00)｜G2-4 原子日額度資料層離線續驗。新增 D365GreetingCapStore 並由 AddLaneB 僅在固定 goodshepherd20 註冊。年意圖／日額度 Create 與 RowVersion CAS 同一 ExecuteTransactionRequest；逾時沿原年鍵另借租約唯讀對帳；Unknown 不改帳；重送回原 claim，重複年鍵 fail closed。年意圖讀回欄位集合漏列 new_result 的缺陷已修正。定向 D365GreetingCapStoreTests Release 6／6，TRX SHA-256 90B3E6BB5EC89F6597D46AB0660C78E05004F2168092D8DBA8034D70CAD0B161；Greeting 定向 Release 40／40，TRX SHA-256 65E74101E241549823D849B57A9C28AFD518C11A626EC44FEC35863D73991C85。均經線 C 安全入口，零失敗／略過。文件說明 3,403／0，git diff --check 通過，新增 C# 檔 UTF-8 無 BOM／CRLF／檔尾 CRLF 通過。這仍是合成 SDK 候選，未連 D365／F4／F5／LINE；CR-B-016 Published 讀回、授權來源與 F5 同鍵 owner 未齊，store 保持每次資料操作前 fail closed，F4 handlers 未啟用。外部雙模型審查因供應商額度不足未完成。

2026-12-12 20:23 Asia/Taipei (UTC+08:00)｜G2-4 年意圖與日額度 Active 狀態隔離補強。Published key 只涵蓋 statecode=Active；讀回投影現明確要求 statecode=0 並納入 ColumnSet，建立候選明確送 Active。合成測試驗停用年列與停用日槽皆在交易前拒絕、零 ExecuteTransaction。安全入口定向 Release 8／8，TRX SHA-256 ED92A0EA14E1FB1586E55634B9B024FB780965305D2FCB4B08AD96EAB6A53DB5；首次執行發現候選建立未明確設 Active，已修正建立投影後全數通過。文件守門 3,403／0，git diff --check 與兩個 C# 位元組檢查通過。未連 D365／F4／F5／LINE。

2026-12-12 20:31 Asia/Taipei (UTC+08:00)｜G2-4 Unknown 結果不得觸碰帳本驗收。新增 `CompleteAsync_WhenOutcomeIsUnknownLeavesDataUnchangedAndDoesNotReadSchema`，以嚴格 Dataverse manager 替身證明 Unknown 在輸入驗證後直接返回，不讀 Published schema、不借 SDK lease、不寫年列或日額度。安全入口 Release 9／9，TRX SHA-256 `07603486A80B0159A3FAA318ACC63758B01C1AE5E75389F5A6CE22988E001BDF`。文件守門 3,403／0、diff check 及測試檔 UTF-8 無 BOM／CRLF／檔尾 CRLF 通過。純離線合成證據，不代表 D365／LiveGS2。
2026-12-13 17:31 Asia/Taipei (UTC+08:00) 本地差異核查：G1-7 真實 Program 組合根新增解析斷言涵蓋邀請 D365 store、三種用途 handler、InviteRedeemTextHandler 及 menu-build F4 登記，僅使用 unopened Dataverse manager。既有安全入口 Release 1／1 TRX SHA-256 0AF8FA002956B9EF79C304B1F6A834ADCB4594711B7D3A0A4EE3F5F35B46C697 已讀取確認，未重跑。C# 位元組檢查為 UTF-8 無 BOM、CRLF 1003 行、裸 LF 0、末尾 CRLF；git diff --check 通過，文件說明檢查 3412 檔／0 失敗。首次編譯因 using 遺漏失敗，修正後的既有回執為通過。外部雙模型審查因供應商額度不足未完成，未標記通過。

2026-12-13 21:57 Asia/Taipei (UTC+08:00)｜G1-9 與 G5-4 正式唯讀查詢各 1／1，公告 23／23、到期工作 12／12，文件 3413 檔零失敗。外部雙模型審查因供應商額度不足未完成。


2026-12-13 22:29 Asia/Taipei (UTC+08:00)｜本地驗證：Prayer writer 11／11、Proxy writer 6／6、Care source 3／3、Greeting adapter 10／10、Greeting composition 9／9、Care Host 14／14、Proxy composition 8／8、Greeting schema 17／17 通過。Prayer／Proxy LiveGS2 1／1，8 筆自有資料列精確清理歸零。初次 fixture 因缺牧養節點受拒，5 筆均清理歸零，補節點後重跑通過。正式 authority fencing transaction 未執行，G2-1 不標已接。外部雙模型審查因供應商額度不足未完成。


## 本機複核紀錄（2026-12-14 01:03 Asia/Taipei）

G2-3 新增來源在沒有正式 `ICareFollowUpEventAuthority` 時不會註冊 `ICareFollowUpWorkSource` 或兩個後續 F4 handler。新增拒絕斷言後，安全入口 Release `D365CareFollowUpWorkSourceTests` 3/3、`CareHostCompositionTests` 14/14 通過；TRX SHA-256 分別為 `E1059267A6F56C4A068A047AE20EC6F2563E3533B3A95D8F4450D7D70835D599`、`9568227062C0B2FBDB5F9CAD8917A6CA5CA1A7D17F3BC820A41157DD1AE8C4BD`。文件守門 checked=3417、failures=0，`git diff --check` 通過。

剩餘風險為正式原事件 owner 與 CR-B-015 outbox Lookup／Active key Published 讀回缺席。產品資料層仍 fail closed，G2-3 狀態未改為已接 D365。外部雙模型審查因供應商額度不足未完成，沒有標記為通過的雙模型審查。
2026-12-14 01:46 Asia/Taipei (UTC+08:00)｜G3-3 Host 組合測試新增的核定／非核定組織案例經安全入口 Release 2／2 通過；TRX SHA-256 `DCE0591E929F0BDE128C1893927B6D545431B0D8F3ECEE8E15D2A354B005CF8E`。G3-3 仍缺正式名額交易 adapter 與 CR-B-008 同交易原事件／Channel／outbox 權威，因此不啟用產品寫入或 LiveGS2。外部雙模型審查因供應商額度不足未完成，沒有標記通過，也沒有呼叫外部模型。

## 整合後全方案 Release 複核

2026-12-14 19:38 Asia/Taipei (UTC+08:00) 更正 19:22 統計，補入 SpeechMessage.Hosting.Tests 458／458。方案內 27 個專案共 17,098 項，17,055 通過、1 失敗、42 略過。另兩個工具專案 245／245。合計 34 份主回合 TRX，17,300 通過、1 失敗、42 略過。唯一失敗的 SwitchExecutorTests.Rollback_ClearsSecureConfigOfSteps_BackToShadow 單獨重跑 1／1 通過，檔案存取遭拒的原因尚未確認。 完整索引 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-8450fdadc\release-trx-index.json`，SHA-256 `3B22B4E9D426450CDCFB0B8EC7DB8DAA0AA06BAFD55035143BD5E4C1650305FC`。

詳見 `D:\Codex工作副本\gs2-lane-b-integration-20261214\SpeechMessageProducts\wp-reports\GS2-B-整合後全方案Release守門-20261214.md`。12 包自有資料及手冊證據已核對，跨包授權與派送依第二輪清冊續驗。外部雙模型審查因供應商額度不足未完成。
