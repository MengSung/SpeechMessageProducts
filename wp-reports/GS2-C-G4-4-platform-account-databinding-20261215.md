# GS2-C-G4-4 goodshepherd20 平台 Account／DataBindingId 實作與讀回

- 時間：2026-12-15 11:30–11:38 Asia/Taipei (UTC+08:00)
- 範圍：僅 goodshepherd20 測試站。未使用 g201，未修改既有 Account。
- 前置唯讀：`export-legacy --org goodshepherd20` 回傳 Enabled legacy steps=0、Enabled legacy workflows=0。Account Create 觸發鏈沒有啟用的 legacy step/workflow，故未發現會呼叫 LINE、銀行、外部服務或教會開通的啟用流程。完整原始回執：`artifacts/d365/goodshepherd20/legacy-20261215-032...json`。
- 建立：以既有 `test-tenant create` 受控入口建立名稱「音訊科技平台（測試）｜R1-20261215」、代碼 `g398`。受限識別清冊：`artifacts/test-tenants/g398.json`。Account ID 僅存本機受限證據 `db881357-21c3-42c3-86d1-399f0bbcace1`。
- Host 設定：在 D365APP01 的 `C:\inetpub\GoodShepherd2Test\releases\20261207T174029Z-7141306b0ac84843ab1a1f8a1014390c\appsettings.GS2LaneC.json` 寫入 PlatformAccountId 與新 GUID DataBindingId。原檔先保全為同路徑 `.before-20261215-g44`。設定檔讀回 SHA-256 `A6411FCD938845C7CD550DC692DDF72379C73FA914B75400D77AFBA47320677A`。
- DataBindingId：`9a3772e1-b914-4418-861b-5788d7cf3bb7`。兩值均已從同一檔案讀回。協作通知只引用設定位置與來源，不在一般進度頁寫入識別值。
- 保留：`g398` 平台測試 Account 常駐，列入第一輪彩排保留清單。正式站值列第二輪待補。
- 測試：合併前完整離線 Release 守門在初次環境變數缺失時僅電子發票 6 項失敗，補設核准 `EInvoice_Audit_Test` 後 99／99 通過。部署專案 4,475／4,527 通過、52 略過。完整測試 TRX 皆位於各專案 `TestResults`，最新電子發票 TRX：`SpeechMessage.Invoicing.MofGateway.Tests/TestResults/gs2-lane-c-invoice-fixed_net10.0_20261215114224.trx`。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。
