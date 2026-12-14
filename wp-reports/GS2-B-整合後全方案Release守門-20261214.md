# 線 B 整合後全方案 Release 守門

2026-12-14 19:38 Asia/Taipei (UTC+08:00)

## 執行範圍

線 B 第一輪分支內容已併入整合候選並推送。整合遠端 `origin/1.0.2.0.ImpletementGoodShepherd2.0.worktree` 與本機 SHA 均為 `8450fdadce481d6d460a5cc201e673c93d332864`。Release 測試透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 逐專案串行執行，總計 29 個測試專案。電子發票 LocalDB 使用核准的 `EInvoice_LaneB_Test`。

## 結果

| 結果 | 數量 |
|---|---:|
| 通過 | 17,300 |
| 失敗 | 1 |
| 略過 | 42 |
| 總數 | 17,343 |

42 個略過項目是 Deployment.Tests 中原有的明確 Skip 測試。

唯一失敗案例為 `SpeechMessage.Dynamics.Deployment.Tests.SwitchExecutorTests.Rollback_ClearsSecureConfigOfSteps_BackToShadow`。例外為 `UnauthorizedAccessException`，發生於 `SwitchLog.Persist` 使用 `File.Move` 原子替換暫存檔時。依規則只定向重跑該失敗案例，1／1 通過。原全套結果仍保留並記錄，不以重跑結果替換。

全套失敗 TRX 完整路徑為 `D:\Codex工作副本\gs2-lane-b-integration-20261214\SpeechMessageProducts\TestResults\gs2-integration-release-20261214-postmerge\SpeechMessage.Dynamics.Deployment.Tests\tests_net10.0_20261214185513.trx`，SHA-256 `10F872567E410FEDBF00B732556834B0F7A48C95B90A75774B3742487177C1F5`。

失敗項重跑 TRX 完整路徑為 `D:\Codex工作副本\gs2-lane-b-integration-20261214\SpeechMessageProducts\TestResults\gs2-integration-release-20261214-postmerge\failure-recheck\tests_net10.0_20261214191837.trx`，SHA-256 `422BF5A8B9FC6A07164F78054131E808A1237EE522543FF453CE7BF55ED100DE`。

全部測試輸出根目錄為 `D:\Codex工作副本\gs2-lane-b-integration-20261214\SpeechMessageProducts\TestResults\gs2-integration-release-20261214-postmerge`，其中保存各專案 TRX。

## 其他守門

- `python tools/RepoQuality/check_file_documentation.py`，checked 3,449、failures 0。
- `node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs`，28／28 通過。
- `dotnet sln .\SpeechMessageProducts.sln list`，exit 0。
- `git diff --check` 通過。
- Release 建置 0 錯誤、6 個 NU1903 警告，記錄 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-8450fdadc\build.log`。
- 外部雙模型審查因供應商額度不足未完成。

更正 19:22 統計，補入 SpeechMessage.Hosting.Tests 458／458。方案內 27 個專案共 17,098 項，17,055 通過、1 失敗、42 略過。另兩個工具專案 245／245。合計 34 份主回合 TRX，17,300 通過、1 失敗、42 略過。唯一失敗的 SwitchExecutorTests.Rollback_ClearsSecureConfigOfSteps_BackToShadow 單獨重跑 1／1 通過，檔案存取遭拒的原因尚未確認。 完整索引 `C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-8450fdadc\release-trx-index.json`，SHA-256 `3B22B4E9D426450CDCFB0B8EC7DB8DAA0AA06BAFD55035143BD5E4C1650305FC`。

## 各包交接

依 12 月 13 日第一輪自有表標準與 12 月 14 日補強要求，沿用 goodshepherd20 原回執。整合版本相對 b6ac655e0 的線 B 資料端無變更，清冊修正 3e456d20b 僅動 90。本次整合沒有重跑 LiveGS2，既有回執只涵蓋當次資料。跨包授權及派送仍需第二輪驗證。Host 行號指 SpeechMessageProducts.GoodShepherd2.Web/LaneB/LaneBComposition.cs 的 AddLaneB 及下層註冊入口。列出的測試數只計指定 Web 案例。

| 包 | 資料端與入口 | 定向案例 | 第二輪前置 |
|---|---|---|---|
| G1-4 | D365MenuSetStore.cs，MenuJobChannelAuthority.cs，330–331 | 宮格版本重送 1 項實機 | CX-007 站內 SQL、三鎖、T01 |
| G1-6 | D365PastoralTreeReader.cs、D365PastoralTreeStore.cs、D365TenantSettingsStore.cs，96 | Handover 2 | 管理員手機、營運找回複核 |
| G1-7 | D365InviteCodeService.cs、D365RegistrationReviewDecisionStore.cs、D365RegistrationReviewSelectionStore.cs，358、393–404 | RegistrationDecisionCompositionTests 4 | 原 F9、同 Channel、手機與一分鐘換版 |
| G1-9 | D365BulletinReplyReader.cs，442 | 公告正向讀回 1 項實機 | T01 原簽章、三卡單次 Reply、額度 |
| G2-1 | D365AttendanceWeeklyStore.cs、D365PrayerSubmissionWriter.cs、D365ProxyAttendanceWriter.cs，132–141、186–187 | DailyProxyAttendanceCompositionTests 8 | F6、簽章事件與本人授權 |
| G2-2 | D365WeeklyReportStore.cs、D365WeeklySnapshotStore.cs、D365WeeklyReportIdentityReader.cs，487 | D365WeeklyCompositionTests 1 | F8 群組及 F4 派送 |
| G2-3 | D365CareDetectionSource.cs、D365CareOperations.cs、D365CareDispatchAuthority.cs，106–109、119–120 | CareHostCompositionTests 16 | 週一事件、F4、F8、F5 |
| G2-4 | D365GreetingCapStore.cs、D365GreetingAdapterCandidate.cs，121–123 | GreetingCompositionTests 9 | 本人同意、角色、F4、F5 與手機 |
| G3-1 | D365CalendarAuthority.cs、D365CalendarWriters.cs、D365ReminderDeliveryStore.cs，116–117 | CalendarCompositionTests 4 | 提醒及取消通知的派送 |
| G3-3 | D365ServiceSlotStore.cs、D365ServiceDefaultsStore.cs、D365ServiceAdministrationAuthority.cs，110–115 | ServiceHostCompositionTests 5 | 真實收件人、邀請回覆與排程 |
| G4-5 | D365BillingInvoiceStatusStore.cs、BillingInvoiceAdapters.cs，124–125 | InvoiceHostingTests 11 | 線 A 原付款事件、E0 與測試字軌 |
| G5-3 | 手冊，無 D365 表或 Host | 文件回執 1 份 | 操作演練 |
| G5-4 | DraftPurgeJob.cs，365 | Retention_AllJobsScheduled 1 | CX-034 父 Action、站內權限與監控 |

G2-4 已驗年意圖與每日額度。候選的 IGreetingAuthority.ReadAsync、IGreetingDelivery.SendAuthorizedAsync 與 ReconcileAsync 固定拒絕，第二輪須接入本人授權與 F5 正式供應者後再驗 F4 派送。G2-2 的 09:43 TRX 包含主案例通過及舊意圖對帳失敗各一項。09:52 對帳單獨重跑通過，原報告及關聯零殘留。

## 各包原始回執

- G1-4 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G1-4-Rows\tests_net10.0_20261214091542.trx`，SHA-256 `686146C0C3A1CB03676D94C157F9A4839CEF7E36A037D68826912CBE1DED6E99`。
- G1-6 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-6\pastoral-live-878aa0ff2fea42ddb68e68c2a04e6461\readback.json`，SHA-256 `CED128644E0B10DACF1D02015AAAE3ACFB2D66EE5B84EE44B332F68ED04F82CD`。
- G1-7 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\invite-live-a7bb45ca0428424aa3e9d4450b083a17\readback.json`，SHA-256 `251FFED3D43C7388EA36F78E11FD752EBA7C489774050D846E3CC4EEF730A98A`。
- G1-7 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\draft-live-b8fd84225dbd4d51a496d36db1c2ffc4\readback.json`，SHA-256 `79FEDB7628CD635860A5C33A6390FB84C07B7902C7DFA757578D19668CF88788`。
- G1-9 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G1-9-Positive\tests_net10.0_20261214085316.trx`，SHA-256 `8A704A15D8E5DF621133779B5376A0D4EEAC04561A5B6C2A6912C127215A48E8`。
- G2-1 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G2-1-Rows\tests_net10.0_20261214085953.trx`，SHA-256 `563A96DF3ED229D1E2EB78EC82424BF10F3C3B5A5EFC2D2EF8A848B9FCEBC37E`。
- G2-2 通過 1、失敗 1，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G2-2\tests_net10.0_20261214094354.trx`，SHA-256 `BED1E0EF1FF7F0FEDF7161A0012E0E5DDCEFE1A5ECAA1C7D22721083559D58F4`。
- G2-2 `C:\ProgramData\SpeechMessage\evidence\gs2\G2-2\weekly-writer-live-a589e964e45948039133d848fecd9b4b\receipt.json`，SHA-256 `F40007838750692F5ABAAA29A27EBDA9AD560C7EC42D67DAA4C7D8862AFFF021`。
- G2-2 通過 1、失敗 0，`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-b\artifacts\gs2\weekly-reconcile-live-20261214\tests_net10.0_20261214095255.trx`，SHA-256 `58FD6F3C309474C2A246DDFDB54AA67903A1DC8EA85E264B261776EACDE0C752`。
- G2-3 通過 4、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G2-3\tests_net10.0_20261214090158.trx`，SHA-256 `7C1977643CA62DE37A5D8A27641FF6B0CE36C82ADAEBE27C39D43DF27B00472F`。
- G2-4 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-2214-20261213\g24-live-datefix\tests_net10.0_20261213233551.trx`，SHA-256 `7030667E62A964E2785FA9AE5B6B672CEE41021E173B3C1B737A52638B828DE0`。
- G3-1 通過 3、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-1214-pm\g31\tests_net10.0_20261214140205.trx`，SHA-256 `85694257275B7AA2B0D7D5E2811600C5CA7C6F9A141EC75C5A5EF80C2AAFB23F`。
- G3-3 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\G3-3\service-defaults-live-20261214-1223\tests_net10.0_20261214122416.trx`，SHA-256 `3E96E5CAAD9B80A8BA1A299C6CB7BCF7339BBA5180F2E1F4108E279B77448E10`。
- G3-3 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-1214-pm\g33\tests_net10.0_20261214141253.trx`，SHA-256 `1A4189E32962126A6992690D01A26FCFBF68D2C66C1B99C1C80FEE5F627D01DE`。
- G4-5 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\G4-5\lane-b-live-20261214-continue\tests_net10.0_20261214020838.trx`，SHA-256 `1281E28D5AB4B2203CBA003C5CE6EA7D16C58241C56E7842E32F49F8D723BB11`。
- G5-3 `C:\ProgramData\SpeechMessage\evidence\gs2\G5-3\manual-readback-20261213-214917.json`，SHA-256 `5DD7EEEABF50B4E042D8AF9BA9B88A2B866DF4DB3E013927446C1EBDC0D76C66`。
- G5-4 通過 1、失敗 0，`C:\ProgramData\SpeechMessage\evidence\gs2\first-round\b-positive-20261214\G5-4-Positive\tests_net10.0_20261214085556.trx`，SHA-256 `FAED3FEADD859495412B4B2723A0978B2F9BB7070B9C48AD8F492E35B89D27C6`。
