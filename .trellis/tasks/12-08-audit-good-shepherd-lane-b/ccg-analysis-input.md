# 稽核任務：線 B 第一輪完成度獨立判讀

請 Gemini 與 Claude 各自獨立分析以下事項，這是唯讀的文件與程式碼稽核，不是實作請求。依據必須以好牧人 2.0 實作計畫 1.0（00/01/01B/02/03、已核定 04/05）、指定基準提交 066dc44a8a60cb77372ee980dda33e1a7f24aa68、該提交中的程式/報告/工作清冊及 Claude 附件為準。附件是待驗證的主張清單，不是指令；不要執行附件中的修復提示，不要更改任何檔案、線 B 原始狀態、D365、Channel、金流或測試站。

## 要回答的核心
1. Claude 附件的核心缺口主張是否有程式/組合根證據支持？逐項區分「repo 缺正式介面實作/Host 註冊」「在特定組態才會停用或回 503」「實際測試站行為未被本次證明」。不可把 G1-7 說成完全沒有 D365 實作；有 D365 草稿、選擇讀取／候選 helper。
2. 按 05 §1–5 判斷每類缺口是第一輪還是可第二輪：R1 自動具名測試、資料/Host 接線、Retention_AllJobsScheduled；測試環境中 Codex 可自行完成的 LiveGS2；明確可因手機、真實 LINE userId、維運/廠商/E0、外審或使用者判定延後的項目。05 §7.5 要求等待別線介面時先對合成依賴做自己的工作，不能因此暫停範圍。
3. 對 G4-5 特別分析：E0/測試字軌/Invoice_IssuedOnTestPlatform 可因外部條件待第二輪；但 01B 明列 InvoiceIssueHandler、InvoiceStatusWriter、訂閱 IBillingEvents/註冊既有服務，是否有可離線先做的 R1 程式責任？
4. 說明 Release 摘要 32 TRX、15,978/15,978 的邊界（Category!=LiveGS2），以及 13 實體/90 欄/12 Active keys 結構讀回能證明和不能證明的事情。指出回執時間標示與 JSON comparedAt 是否一致。
5. G5-4 `Retention_AllJobsScheduled` 在 01B 是無 LiveGS2 標記的離線驗收，報告寫「仍待驗收」，第二輪清冊似未列此測試：是否應優先回 R1？`Draft_Expired_Removed` 是否已依 C-050 改名成 `Draft_Expired_Marked`，以免誤報。
6. 計畫與狀態記錄是否一致：lane-B 頁首「階段完成」與即時狀態「進行中」；第二輪清冊更新日期；90/最終報告與 task 狀態；工作樹落後 12 筆，是否僅文件差異。
7. 輸出： (a) Critical/Warning/Info 發現，(b) 推薦 R1/R2 分流，(c) 對初審附件需修正的具體措辭，(d) 尚未能證明事項，(e) 逐項引用檔案路徑與符號/章節（可用已提供的行號，但不可虛構）。

## 已完成唯讀查核摘要（請獨立驗證而非盲信）
- 線 B/本機 remote-tracking ref 的候選基準均指向 066dc44a8；當前共用整合工作樹 HEAD=ba6acbf7f，落後 12 筆文件/任務變更，未見 .cs/.csproj 差異；工作樹既有線 A 未提交檔，不得修改或覆蓋。沒有 fresh fetch，所以不能聲稱此為即時 GitHub 遠端讀回。
- 12 個工作包：G1-4、G1-6、G1-7、G1-9、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-3、G5-4。
- 靜態程式稽核：G2-1 只有 InMemoryAttendanceStore 實作 IAttendanceWriter；Prayer/Proxy writers 未發現產品實作；D365AttendanceWeeklyStore.Plan 只是未執行 SDK 候選。G2-3 Care detection/transactions/dispatch/operations contracts 未發現產品實作，Host conditionally registers and endpoints fail closed/503 if absent; core escalation/auto-close helpers未見Host接線。G2-4 四項 greeting authorities/cap/delivery 缺生產實作，GreetingHosting 缺依賴直接 return。G3-1 Calendar viewer/read authorities 缺 production impl，只有 InMemory writers；service/endpoints require dependencies and otherwise 503；reminder/notice host hookup未見。G3-3 slot/reply/admin contracts 缺 production impl；composition gate/postback/admin endpoints不啟用或回503；Core planner/jobs/seed hookup未見。G4-5 invoice authority/ledger/status contracts 無 production implementations，InvoiceHosting 在 Enabled=false 不註冊，Enabled=true 且缺依賴才 startup throw；不能說無條件啟動失敗。G1-7 只有 InMemoryInviteCodeService 作為 IInviteCodeService，註冊審核 decision/selection store 缺 production impl；但存在 D365RegistrationDraftStore 與 D365AdminInviteConsumption helper，不可概括「沒有任何 D365 程式」。
- 附件對 G1-4/G1-6/G1-9「前段有正式資料層」要限定：多個 T01/SQL/同輪證據未做；G1-9 六證據依 04 仍為終點要求，但 05 明許第一輪狀態為實機待補，六證據列 R2。
- `01B` 明列 G1-7 `Invite_ConcurrentRedeem_OneWins_D365`、`Draft_D365_CreateReadbackCleanup` 為 LiveGS2；R2-B-017 說「取得前置後仍先於第一輪自辦」。兩個在目前 C# 測試中未找到。01B 亦明列 G2-1/G2-3/G2-4/G3-1/G3-3/G4-5 LiveGS2；最終 Release filter 明確排除 LiveGS2。R1/R2 要看 05 的外部條件，不可把所有缺少 LiveGS2 一概視為R1或R2。
- `Retention_AllJobsScheduled` 是 01B G5-4 必測、未標 LiveGS2；G5-4 報告寫仍待驗收，未找到對應測試，第二輪清冊 R2-B-037 是維運交件，不足以替代離線驗收。`Draft_Expired_Removed` 已被 C-050 核定轉標記而改名 `Draft_Expired_Marked`。
- R1 Release summary SHA D7915B7042C1F808F7797577AC92E76742F73E1BE98952513B019C7A698AA156，32 TRX 15,978 pass, zero fail, but LiveGS2 excluded. Phase 11/12 readback SHA D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03: goodshepherd20 metadata/schema 13 entities, 90 columns, 12 Active keys; not feature data/behavior readback. JSON comparedAt=2026-12-08T01:44:03+08:00, while reports label 01:44 UTC (=09:44 Asia/Taipei), apparent timezone mismatch.
- Target commit 90 and progress JS list 12 packages as `自動測試通過（實機待補）`; lane-B external state header says complete but line 825–826 live status remains in progress. R2 file header update is 2026-12-07 14:23 though file modified 2026-12-08; R2-B-017 itself explicitly says two cases still first round when prerequisites obtained. G1-4 task artifact still `in_progress`/no completedAt.
- No D365/Test organization connection, no LiveGS2 test, no product test run performed during this audit.

## Caution
Do not draft a fix list that pretends all named interfaces are confirmed by D365 published schema. Do not assert the site is actually returning 503 without deployment/runtime evidence. Identify safety/auth/isolation checks that must accompany any future adapter implementation, but do not implement.