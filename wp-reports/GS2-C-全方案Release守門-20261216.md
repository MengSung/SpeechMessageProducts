# 線 C 全方案 Release 守門回執

2026-12-16 07:19 Asia/Taipei (UTC+08:00)

## 執行版本與範圍

- 測試 HEAD：`d3c05e1740a7a4726a13069d839c7d79e6977b2c`。
- 以 `dotnet sln .\SpeechMessageProducts.sln list` 列出方案專案，辨識並串行執行 27 個 `IsTestProject=true` 專案。
- 每個專案都透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` Release 執行。入口輸出的有效篩選固定排除 `P7Live`、`P8Live`、`PaymentsLive`、`SqlIntegration`、`Live3P`、`LiveEI`、`LiveGS2`、`Live`。沒有啟動實機測試，沒有連 D365、LINE、銀行或發票平台。
- Release solution build 成功，0 警告、0 錯誤。完整記錄 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\full-solution-current-20261216-064921\release-build.log`，SHA-256 `1A21E55483BA4B09BC5EAC2FA4D72D64A4C01674033DD438857C43B5EF9E168C`。

## 測試結果

- 最終納入 32 份 TRX，共 17,776 個測項：17,738 通過、0 失敗、38 略過。使用已核對的 CX-034 歷史能力及註冊證據重跑 Deployment.Tests，14 個 F12 證據重播測試由略過改為實際執行且通過。剩下 38 項仍略過且不計為通過，因此本回合不是零略過全綠結果。
- 第一次執行兩個發票測試專案時，本機 shell 未設定 `EINVOICE_TEST_DB`，MofGateway 與 Invoicing 專案因此分別有 6、54 項設定錯誤。初次 TRX 完整保留於結果資料夾，不納入最終彙總。依專案既有白名單只在本次重跑程序指定本機 `EInvoice_Audit_Test`，兩專案重跑分別 99／99、118／118 通過。沒有更改系統或持久環境設定。
- 最終彙總索引 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\full-solution-current-20261216-064921\final-summary.json`，SHA-256 `940FCF10D2377546D987218A77DFAD6321C120B39292D45DFBFC7D1D80B27E9`。索引列出每份 TRX 絕對路徑、SHA-256、測項數與結果，並另列初次發票設定錯誤回合。

## 略過項目對帳

38 項均為缺少精確封存輸入的條件式重播，不是通過：G3 封存／原始匯出／候選計畫與 wire evidence 32 項；G4 wire／既有匯出證據 5 項；Venue audit 原始封存 1 項。F12 的 14 個歷史重播案例已以原件實際執行。Deployment rerun TRX `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\full-solution-current-20261216-064921\Deployment-F12-archive-rerun\tests_net10.0_20261216071853.trx`，SHA-256 `F8E734CD075AB0F348B749C6BB378E440C3081E97B7D2DC05E65BC0199149348`。使用的 CX-034 原件路徑及 SHA 為 `C:\ProgramData\SpeechMessage\evidence\gs2\M2\r1-cx034-options-20261206\capability.json` (`EBEEB2E48A843402B7D6BAB201B517D7A3063434EDDAE8FE01754F72D7B1BBBE`) 及 `C:\ProgramData\SpeechMessage\evidence\gs2\M2\r1-cx034-20261206\cx034-registration-full.json` (`B5E6FE94EB645A8DFB4F4322BAC60E3BC115C5D3CBF03748094A9F2E93DD3301`)。完整測項名稱和雜湊見最終 summary index。未以空檔或合成假證據填補缺件。

## 結論與限制

此回執證明目前線 C HEAD 的 Release build 成功，且已執行的離線測項無失敗；52 個封存重播案例仍未執行，不宣稱完整守門通過。外部雙模型審查因供應商額度不足未完成。整合鎖 `C:\ProgramData\SpeechMessage\locks\gs2-merge.lock` 移除命令仍遭執行政策在啟動前拒絕，未合併、未推送；F12 父 Action 首註冊與六項實機證據仍未完成，apply 維持關閉。第一輪未結案。