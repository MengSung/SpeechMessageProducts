# F12 時鐘錨點資料列唯讀讀回

查核時間為 2026-12-16 01:45 Asia/Taipei (UTC+08:00)。

## 實機讀回

使用 Deployment Release 命令 `inspect-f12-clock-authority --org goodshepherd20`，固定核對複本並只查 `new_f12clockauthority.new_name = D365APP01`。結果為 `exists=false`、`rows=[]`。Published metadata 雖已有錨點表與 Active key，本次 goodshepherd20 目前沒有對應資料列，因此無法讀回 createdby、modifiedby、modifiedonbehalfby、版本或高水位。

受限原始回執完整路徑為 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\clock-authority-20261216-014500.json`，SHA-256 `F38EF713C7A2E4B323D4085B1FD28B6A9F00B624DAA9856DC48106AC020026A4`。工具摘要明確標示 `ReadbackOnly_IndependentWriterNotVerified`。本次只讀 SDK，沒有 D365 寫入、SQL 登入或 VM／服務變更。

## 唯讀盤點入口與測試

新增固定 goodshepherd20 的 `inspect-f12-clock-authority` 唯讀入口，受限證據只輸出至 ACL 封閉資料夾。查詢有固定實體、節點名稱、欄位清單及最多兩列上限。欄位形狀不符、重複列、非 UTC 時間或錯誤複本均拒絕完整回執。資料列作者只可辨識 Dataverse 身分，不能證明獨立 writer 或維運權威，命令輸出與此回執均不作此推論。

共用安全啟動器 F12 定向 Release 結果為 168 通過、14 略過、0 失敗。TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-all-deployment-20261216-0148\tests_net10.0_20261216014304.trx`，SHA-256 `5FEA8539C1ED0BE3DE19F5BAAA46401ABB62CDA4593A569A9313C4066B4C8ED2`。14 個現場證據閘門略過，不計通過。`python tools/RepoQuality/check_file_documentation.py` 結果 3,587 檔、0 失敗；`git diff --check` 通過。Release 建置有既存 `ChannelCredentialExecutor.cs(30,78)` CS8632 警告，與本次變更無關。

## 結案影響與下一步

F12 父 Action 未註冊、未啟用，apply 維持關閉。需維運提供並安裝核准的獨立錨點 writer／高水位來源，成功建立資料列後，才能核對作者、版本、新鮮度及獨立權威，繼續可信 runtime collector、受控 register／verify／rollback 與六項首次註冊證據。不存在錨點資料列是已證實缺口，不能以本機時鐘或手填 JSON 替代。

整合遠端仍為 `facfc4dde29e0f351f09a905fd48398182c8e828`。線 C 待整合 7 個提交，遠端另有 1 個提交，`git merge-tree --write-tree` 預演零衝突；實際整合受線 C 自有逾時 `gs2-merge.lock` 刪除權限政策拒絕而未執行，請依需要你協助.md 待處理列解除後按 02 §5.2 整合，不強推。

M3／M4（線 B）及 M5（線 A）分段與 CR-A-012 基準已通知。A 的候選報告有 `facfc4` 同 SHA M5 118／118 離線旁證，但 LiveGS2 前置仍未齊。B 的 owner 報告仍無 `facfc4` 同 SHA M3／M4 回執。測試站沒有 `facfc4` 部署讀回，A、B 暫以本機全 Host。M3／M4／M5 owner 報告補齊後，線 C 再按序重跑同 SHA M6；現有 M6 5／5 回執不提前作為指定次序的最終結案結果。

外部雙模型審查因供應商額度不足未完成，沒有標示為通過。第一輪尚未結案。

## 補充驗證

2026-12-16 01:49 Asia/Taipei (UTC+08:00)｜Deployment.Tests 全部離線安全篩選 Release 測試完成。4,483 通過、52 略過、0 失敗；略過項不計通過。TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\deployment-tests-f12-clock-20261216-0150\tests_net10.0_20261216014936.trx`，SHA-256 `0725A71F6F15955E855A92C1E94CE14FAC2541855B889A3A84B304F4B548E5BB`。這是 Deployment 專案全套離線測試，不是全方案守門。

文件說明守門 3,587 檔、0 失敗，`git diff --check` 通過；本次 C# 檔案均為 UTF-8 無 BOM、CRLF、檔尾 CRLF。建置僅見既存 ChannelCredentialExecutor CS8632 警告。

## 全套部署測試最終複驗（取代先前初跑結果）

2026-12-16 01:56 Asia/Taipei (UTC+08:00)｜修正測試中系統 createdon/modifiedon 可保留 Local Kind 的斷言後，Deployment.Tests 全部離線安全篩選 Release 為 4,484 通過、52 略過、0 失敗。先前初跑因錯把稽核時間種類當成錨點 UTC 條件而有 1 項測試失敗，不作最終結果；最新全套複驗取代該初跑數字。TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\deployment-tests-f12-clock-final-20261216-0205\tests_net10.0_20261216015628.trx`，SHA-256 `E78B8BBE02E286EC63FC3739593809C2224B5DC440D154075EAEAB01E916B522`。

## F12 首註冊證據閘門略過明細

2026-12-16 02:19 Asia/Taipei (UTC+08:00)｜重新解析 Deployment.Tests 最終 TRX。全套共有 52 項 NotExecuted；其中 F12Parent 相關 14 項均為明確證據缺少而略過，沒有列為通過：13 項因未提供 `GS2_CX034_OPTIONS_EVIDENCE` 的精確 V2 能力證據，另 1 項因未提供 CX-034 歷史 D365 9.1 能力證據。執行環境這兩個變數均未設定。TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\deployment-tests-f12-clock-final-20261216-0205\tests_net10.0_20261216015628.trx`，SHA-256 `E78B8BBE02E286EC63FC3739593809C2224B5DC440D154075EAEAB01E916B522`。

此項解析只證實測試被證據閘門略過，不能證明父 Action 部署、交易回滾、權限或六項首次註冊實機證據通過。本次未連線或寫入 D365，沒有嘗試以新設變數或離線替身填補證據。
## 以已封存 CX-034 證據重跑 F12 與部署專案全套測試

2026-12-16 02:21 Asia/Taipei (UTC+08:00)｜找到並核對兩份歷史原件雜湊後，透過共同安全入口設定本次子程序環境，重跑 F12Parent 定向測試 109／109 通過、0 失敗、0 略過。證據原件為 `C:\ProgramData\SpeechMessage\evidence\gs2\M2\r1-cx034-options-20261206\capability.json`，SHA-256 `EBEEB2E48A843402B7D6BAB201B517D7A3063434EDDAE8FE01754F72D7B1BBBE`；及 `C:\ProgramData\SpeechMessage\evidence\gs2\M2\r1-cx034-20261206\cx034-registration-full.json`，SHA-256 `B5E6FE94EB645A8DFB4F4322BAC60E3BC115C5D3CBF03748094A9F2E93DD3301`。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-evidence-replay-20261216\tests_net10.0_20261216021949.trx`。

其後使用同一歷史證據再跑完整 Deployment.Tests Release：4,498 通過、38 略過、0 失敗，TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\deployment-full-with-f12-evidence-20261216\tests_net10.0_20261216022127.trx`，SHA-256 `DAA8274B325E136B98626DA79F011CDB71F8A42FA1FE770E254CC2FF7EFEB218`。與 01:56 全套結果相比，歷史 F12 證據回放的 14 個測試由略過改為執行且通過；剩餘 38 項仍因 G3/G4 封存來源未提供而略過，沒有計為通過。此為歷史能力原件解析與離線合成測試，不證明本輪 F12 父 Action 已註冊、啟用或完成六項實機驗收；本次沒有 D365 連線或寫入。外部雙模型審查仍未完成。
## 2026-12-16 02:44 Asia/Taipei (UTC+08:00)｜最新 F12 時鐘錨點唯讀重查
透過既有 Deployment CLI 對 goodshepherd20 再執行 inspect-f12-clock-authority，回覆 exists=false。受限原始回執 C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\clock-authority-20261216-024406.json，SHA-256 91876DCAD212A0ED259428BCA74727AAACA353754E972B7A1C17F1607DA0E702。CLI 摘要為 ReadbackOnly_IndependentWriterNotVerified，沒有錨點列可供核對作者、版本或高水位。這是本次唯讀 SDK 觀察，未建立、更新或刪除資料列，未套用結構。建置有既有 ChannelCredentialExecutor.cs(30,78) CS8632 警告。本回執不足以放行父 Action 首次註冊，需待獨立 writer 建立列並提供可驗證的高水位來源。

## 2026-12-16 03:19 Asia/Taipei (UTC+08:00)｜目前線 C HEAD F12Parent 離線複驗

使用共用安全入口 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1`，有效篩選為 `FullyQualifiedName~F12Parent` 並排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2、Live。Release 結果 95 通過、0 失敗、14 略過；略過不計通過。完整 TRX：`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-continuation-20261216\tests_net10.0_20261216031926.trx`，SHA-256 `BDF53B44DB226273DC4BA893031E0D49060F3B04BC66A016C3E618F489A8EE41`。這是離線測試，未連線或寫入 D365，且不取代缺少獨立時鐘錨點、可信 runtime evidence、受控 register／verify／rollback CLI 及六項實機證據的狀態。

## 2026-12-16 03:32 Asia/Taipei (UTC+08:00)｜F12 時鐘錨點最新只讀複查

使用目前線 C Deployment CLI 對 goodshepherd20 再執行 `inspect-f12-clock-authority`。結果仍為 `exists=false`、`rows=[]`。受限 SDK 回執 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\clock-authority-20261216-033148.json`，SHA-256 `E80414A6D6A630D13E020C59178E50E4B8D5DA3AE3629EDDA5A0BE9C67A34B5C`，觀察時間 2026-12-15T19:32:02.8006557Z。沒有資料列可核對獨立 writer、建立／修改身分、版本或高水位；輸出結論為 `ReadbackOnly_IndependentWriterNotVerified`。本次唯讀，未寫 D365。F12 父 Action 首次註冊與 apply 維持關閉。

## 2026-12-16 03:36 Asia/Taipei (UTC+08:00)｜補齊歷史原件變數後重跑 F12Parent

首次重跑只提供 V2 options 原件，結果 108 通過、1 略過、0 失敗；略過項明確指出缺少 `GS2_CX034_REGISTRATION_EVIDENCE`，沒有將它計為通過。補設該變數指向已核對 SHA 的歷史 registration 原件後，透過共同安全入口在目前線 C HEAD 重跑，結果 109／109 通過、0 略過、0 失敗。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-current-archive-replay-complete-20261216\tests_net10.0_20261216033633.trx`，SHA-256 `618A21687A52031BB13BC2D6C41166C6C3FC02EAE26478318A500CF7459C2F82`。使用的兩份歷史原件及 SHA 已列於本報告 02:21 記錄。這是離線重播，不代表本輪 D365 已註冊或完成六項實機驗收，未連線或寫入 D365。

## 2026-12-16 04:14 Asia/Taipei (UTC+08:00)｜HEAD 18d12f722 F12 離線定向複驗

在線 C HEAD `18d12f722290e8327762632d1921c456fac02e25` 使用 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 串行執行，啟動器有效篩選均排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 與 Live。Deployment.Tests 的 F12Parent 結果為 95 通過、14 略過、0 失敗；14 個略過保留為未完成證據，未計通過。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-current-18d12f722-20261216\tests_net10.0_20261216041443.trx`，SHA-256 `0C37E94C08681396977F1566482B02624C24703BF0021D56407673E337A6566A`。

Platform.Plugins.Tests 的 F12 結果 301／301 通過、0 略過、0 失敗。TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-platform-current-18d12f722-20261216\tests_net48_20261216041520.trx`，SHA-256 `6D9D26095739DCEB4F016DB111C8A2022ACE9C493C98A92E5B00DB88BDB8C56F`。同專案 F12WindowsClock 10／10 通過、0 略過、0 失敗；TRX 絕對路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-clock-current-18d12f722-20261216\tests_net48_20261216041527.trx`，SHA-256 `D8E1BE45711DCA4C687BCA8198324BC76A0A23B2A90734F86D2B19640E8BB370`。

本輪只有離線測試，未連線或寫入 D365。測試沒有補足獨立時鐘錨點 writer／高水位服務、可信 runtime evidence collector、父 Action register／verify／rollback CLI 與六項首次註冊證據；父 Action 未註冊／啟用，apply 維持關閉。Release 建置有既有 `ChannelCredentialExecutor.cs(30,78)` CS8632 警告，非本輪修改。外部雙模型審查因供應商額度不足未完成。
## 2026-12-16 06:18 Asia/Taipei (UTC+08:00)｜最新唯讀時鐘錨點重驗

部署工具 `inspect-f12-clock-authority --org goodshepherd20` 已成功取得 SDK 唯讀回執。結果 `exists=false`、`rows=[]`，完整回執為 `C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214\clock-authority-20261216-061800.json`，SHA-256 `AD68044CE97C4675E378582BA8D0F7BDB80EB8E6DFE8E87DE309CD389A4CA8BE`。此結果證明目前沒有可讀回的 `new_f12clockauthority` 資料列，不能建立獨立時鐘權威或高水位來源證據；沒有 D365 寫入，F12 首次註冊／apply 維持關閉。
## 2026-12-16 06:19 Asia/Taipei (UTC+08:00)｜目前 HEAD F12Parent 歷史原件離線定向複驗

使用共同安全入口 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1`，以已核對的兩份 CX-034 歷史原件設定 `GS2_CX034_OPTIONS_EVIDENCE` 與 `GS2_CX034_REGISTRATION_EVIDENCE`，有效篩選排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2、Live。Deployment.Tests Release 結果為 109／109 通過、0 失敗、0 略過。

TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\f12-parent-current-0619\tests_net10.0_20261216060522.trx`，SHA-256 `7B2AD6440029A2EE8678E255673CB8FDEF7F741EBD7759269267FE71B8E916F6`。這是已核對歷史證據的離線能力重播，不代表目前 goodshepherd20 已註冊或啟用 F12 父 Action，也不補足獨立時鐘 writer／高水位資料列、runtime evidence collector 或六項實機證據；F12 apply 維持關閉。
## 2026-12-16 06:22 Asia/Taipei (UTC+08:00)｜D365APP01 唯讀權威來源盤點

以 WinRM 唯讀查核 D365APP01（192.168.50.20）目前執行中的服務、排程及受控資料目錄。主機回報 `COMPUTERNAME=D365APP01`、UTC `2026-12-15T22:12:25.2548526Z`；Windows Time `W32Time` 為 Running／Auto。符合 F12／Clock／Authority／HighWater／SpeechMessage 名稱的服務與排程均為空，未找到可核驗的獨立 F12 clock writer 或高水位工作。完整回執 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-F12-D365APP01-runtime-authority-inventory-20261216.txt`，SHA-256 `E45E4F4D088442C3BDC5473429248D4A9A1146CC2FD0B726F51E3D4AB8129EA7`。本次只讀 WinRM，未登入 SQL、未修改服務或資料。

此盤點不把 Windows Time 或 Hyper-V time sync 當成獨立 F12 業務權威。F12 首註冊／apply 維持關閉，仍需核准的獨立 writer／高水位來源及 goodshepherd20 資料列。
## 2026-12-16 07:10 Asia/Taipei (UTC+08:00) 離線 F12 定向複驗

- 以完整 GS2 離線排除篩選及 `FullyQualifiedName~F12` 執行 Deployment.Tests。
- 結果為 169 通過、14 略過、0 失敗，略過項目仍不計為通過。
- TRX 絕對路徑：`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\SpeechMessage.Dynamics.Deployment.Tests\TestResults\f12-current-0710.trx`
- TRX SHA-256：`57E858487343C4320699DF7C7882F2702E2776FB64DD8ACDAFAD0722DCA047C0`
- 本回合為離線能力驗證，沒有 D365 寫入。goodshepherd20 的獨立時鐘錨點仍為 `exists=false`，父 Action 首次註冊、runtime evidence provider、受控 register/verify/rollback CLI 及六項實機證據仍未完成，apply 維持關閉。
- 外部雙模型審查因供應商額度不足未完成。
