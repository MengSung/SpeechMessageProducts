# M3／M4 第一輪模擬執行進度

2026-12-15 20:15–20:20 Asia/Taipei (UTC+08:00)｜依整合遠端 SHA `652c92a6197d18744427fb124a5988781e829604` 執行安全入口定向 Release 離線測試。

## 離線測試結果

共 14 項通過、0 失敗、0 略過。M3 為 5 項（Web 3 項、Core net10.0/net48 2 項）；M4 為 9 項（Web 1 項、Core net10.0/net48 8 項）。所有 Live 類別由安全入口排除，沒有連 D365、LINE、銀行或測試站。

| 範圍 | TRX | 通過 | 失敗 | 略過 | SHA-256 | 完整路徑 |
|---|---|---:|---:|---:|---|---|
| M3AttendanceWeeklyRehearsalTests | tests_net10.0_20261215201539.trx | 1 | 0 | 0 | `8C5CBB0CA2DB449072D548969572F808D80A45D632B11D80728235B953A5FFDD` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M3AttendanceWeeklyRehearsalTests\tests_net10.0_20261215201539.trx` |
| M3CareGreetingRehearsalTests | tests_net10.0_20261215201548.trx | 1 | 0 | 0 | `662BFB9FE2BCFBC39B5D2C7BEED311462BFCFD9F875215ED70DA821FB6687153` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M3CareGreetingRehearsalTests\tests_net10.0_20261215201548.trx` |
| M3CourseRehearsalTests | tests_net10.0_20261215201557.trx | 1 | 0 | 0 | `FD3D675952C6E4C6E42D6CBB87052399161566F52E699530D2881A103011FA26` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M3CourseRehearsalTests\tests_net10.0_20261215201557.trx` |
| M3Offering | tests_net10.0_20261215201947.trx | 1 | 0 | 0 | `8B4215433E76A15910CE786982E609E3E7F559FEAC2B1E5CDF830673D5B9A3B4` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M3Offering\tests_net10.0_20261215201947.trx` |
| M3Offering | tests_net48_20261215201949.trx | 1 | 0 | 0 | `5A5088936A1A89A5091B1CDE5E52149E5B8BA9BA054919BA936D620AC7E9CC28` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M3Offering\tests_net48_20261215201949.trx` |
| M4Calendar | tests_net10.0_20261215201956.trx | 1 | 0 | 0 | `F044B5C0329E018203BB4A636EA85BA77B5F0D001B0ACAB2B425841C7CDD312C` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4Calendar\tests_net10.0_20261215201956.trx` |
| M4Calendar | tests_net48_20261215201959.trx | 1 | 0 | 0 | `FC874B3202813C18BBBFFE3951C7C6181EE2F85106F39359024B98746E5B0EF5` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4Calendar\tests_net48_20261215201959.trx` |
| M4LeaveProjection | tests_net10.0_20261215202026.trx | 1 | 0 | 0 | `2FF13ECE0ED34550E45D366744CE0C779C48EAB4952855CF1E78999F12210872` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4LeaveProjection\tests_net10.0_20261215202026.trx` |
| M4LeaveProjection | tests_net48_20261215202029.trx | 1 | 0 | 0 | `3BE335C6572021043EED7B92D1F2B21CCB496300F8A2670EB844302F4D4B8CB5` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4LeaveProjection\tests_net48_20261215202029.trx` |
| M4ServiceRosterRehearsalTests | tests_net10.0_20261215201606.trx | 1 | 0 | 0 | `2814A8AC429522F547D29BAB9D6F6AB4512188B94E0BDB848761C3EE01B42462` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4ServiceRosterRehearsalTests\tests_net10.0_20261215201606.trx` |
| M4VenueAlternatives | tests_net10.0_20261215202016.trx | 1 | 0 | 0 | `24E87FF6E8E567D7F0627F01046E78634C02E33C686C4C0B2F7F6E2B65508001` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4VenueAlternatives\tests_net10.0_20261215202016.trx` |
| M4VenueAlternatives | tests_net48_20261215202018.trx | 1 | 0 | 0 | `2286719AF526489F9A0E053BEEE2D8E299B0DCCA43217F6C4DFC9A4A3510CEB5` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4VenueAlternatives\tests_net48_20261215202018.trx` |
| M4VenueConcurrency | tests_net10.0_20261215202006.trx | 1 | 0 | 0 | `34909406EBDCB06057334C42771DB8BF88528D44EEC4EDB9237D53FFFE482BEA` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4VenueConcurrency\tests_net10.0_20261215202006.trx` |
| M4VenueConcurrency | tests_net48_20261215202008.trx | 1 | 0 | 0 | `3B87877D7F1EF98C6BEBAE1364872695EC2E1B41BE5474378F7DE84E1F048C5F` | `C:\ProgramData\SpeechMessage\evidence\gs2\M3-M4\offline-20261215\M4VenueConcurrency\tests_net48_20261215202008.trx` |

## 已涵蓋步驟

- M3 第 1、3–8 步的離線合成案例通過，包含簽到／週報、關懷／祝福、課程名額與原意圖、奉獻原單回放。第 2 步及其他手機操作列第二輪。
- M4 第 1、2、5–7、9 步的離線合成案例通過，包含同月行事曆與受眾、場地並行與替代時段、催覆遞補、請假投影。第 3、4、8 步列第二輪。第 10 步尚無同一原請假案串接 F4／F9 的正式 Host 路徑，既有 fail-closed 缺口仍在。
- 本回合只驗現有離線案例，不把各案例結果記為 D365 實機、測試站同版部署或全流程通過。

## 前置與未完成項

- 起始與結束程式 SHA 為 `652c92a6197d18744427fb124a5988781e829604`；本次沒有修改產品程式。最新整合版依線 C 通知尚未部署 GoodShepherd2Test。
- 線 C 2026-12-15 20:36 更正並公告 M3 使用 `g280–g289`、M4 使用 `g290–g299`，取代 20:05／20:09 的 `g050–g061`；本線未使用舊代碼。使用前仍須逐碼核對 F12 清冊與 Published 未占用狀態。線 C 20:46 最新狀態顯示 F12 父 Action 尚未註冊／啟用，且目前沒有 D365 寫入窗口，因此尚未建戶或寫入。
- 因沒有建戶或業務資料寫入，D365 測試教會資料列、佇列、Hangfire、Channel 宮格／alias、名額、連線數的首末資源基線均未讀取。不能將其記為零。沒有開啟本線 D365 寫入窗口，沒有 LiveGS2 回執。
- 建置輸出另有既存警告 `ToolUtility/Channels/ChannelCredentialExecutor.cs(30,78): CS8632`；本次未修改該檔。

## 下一步

請線 C 提供針對已分配 `g280–g289`／`g290–g299` 的 F12 受控建戶與清理入口，並開啟本線 D365 寫入窗口。窗口開啟後，B 逐碼核對未使用清冊，再按本輪教會前綴完成可自辦 LiveGS2 及精確清理。M3／M4 報告與 90 仍維持待完成／待判定，直到資源基線、可執行實機步驟及缺陷清單齊備。

外部雙模型審查因供應商額度不足未完成，未執行外部模型。

## Execution-stage confirmation and scope correction

2026-12-15 20:43 Asia/Taipei (UTC+08:00)｜依使用者確認，持續執行 M3／M4 第一輪正式模擬。整合本機 HEAD 與遠端 origin/1.0.2.0.ImpletementGoodShepherd2.0.worktree 仍同為 652c92a6197d18744427fb124a5988781e829604。已逐一確認本任務登錄的 14 份 TRX 都存在且 SHA-256 相符；只讀驗證，沒有重跑已通過測試。

線 C 20:36 更正測試教會代碼分段，M3 使用 g280–g289，M4 使用 g290–g299，M5 使用 g190–g199。更正取代先前 20:05／20:09 的錯誤分段，本線未使用舊代碼。線 C 表示 F12 寫入窗口尚未開啟，待離線候選完成後再通知開窗；因此本輪尚未建戶、寫 D365 或量測 D365 資源基線。

M4 步驟 10 的 Host 查核更正：LeaveApprovalHandler 已在 GoodShepherd2LaneComposition 註冊，F9 IApprovalTypedEventDispatcher 與 ApprovalPostbackHandler 也已接通。舊報告稱 handler 尚未接入 dispatcher 的描述不適用於目前整合 SHA。此接線仍未證明同一請假原案具有 F4 24／48／72 小時排程、權威提醒／知會／上移的完整時間軸。LeaveHosting.Add 未登記差勤簽核逾時的 F4 工作；此缺口依 G3-4 歸線 A，已列缺陷並通知線 A，只在修復後重跑 M4 步驟 10。

本階段仍處於執行中。14 項離線測試通過不代表本輪實機完成。F12 建戶窗口、測試教會及範本、資源首末基線、可自辦 LiveGS2、逐鍵清理、正式報告與整合待完成。外部雙模型審查因供應商額度不足未完成。

下一步：完成不依賴 D365 寫入的 M3／M4 離線 Host／案例盤點與本輪清冊候選，通知線 C 開啟 F12 寫入窗口後，以新代碼建戶及自有前綴完成可執行的實機步驟。不得使用 g201 或其他線資料。

## 2026-12-15 20:56 Asia/Taipei (UTC+08:00)｜進入執行階段

依使用者確認，M3／M4 第一輪正式模擬進入執行階段。既有 14 項離線測試只讀核對通過，沒有重跑。已將腳本、報告與三份任務目錄的未提交修改複製至線 B 專屬工作樹 D:\Codex工作副本\gs2-m3-m4\SpeechMessageProducts，逐檔與逐目錄 SHA-256 一致。現行測試教會代碼為 M3 g280–g289、M4 g290–g299。依線 C 20:46 狀態，F12 父 Action 尚未註冊／啟用，D365 寫入窗口未開；本輪未建戶、未寫入，繼續進行離線準備並通知線 C 補齊受控入口及窗口。

## 2026-12-15 20:56 Asia/Taipei (UTC+08:00)｜離線前置快照

線 C 最新可用 goodshepherd20 Published 匯出已確認存在，SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`，完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261215-073544-3926560-df6cd26991de4f349bb77956c66204d8\metadata.json`。尚未完成 M3／M4 各正式 adapter gate 與 Published 欄位、Lookup、Active 鍵的逐項離線比對；該比對列為任何 LiveGS2 前置。沒有連線或寫入 D365。