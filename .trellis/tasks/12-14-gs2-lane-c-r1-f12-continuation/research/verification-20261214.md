# 2026-12-14 線 C 無自有表狀態核對與 F12 定向重驗

2026-12-14 01:14 Asia/Taipei (UTC+08:00)

## 無自有 D365 表的狀態判定

- 線 C 自有 G5-1 已在 `實作進度資料-線C.js` 標為「完成（自動測試通過）」，完成時間 2026-12-13 21:47 Asia/Taipei。其壓力基線離線測試 5／5 通過，文件守門 3,393 檔零失敗。TRX SHA-256 `896C95A62578064CAB180122C79AB3051CEB52D0407ADC9921E3707730B64556`。L2／L3、監控實測與同輪清場仍列 R2-C-028，符合使用者 2026-12-13 15:57 核定。
- `需要你協助.md` 中 G5-1 原通知已記為「已核定」，同列保留 G5-1 狀態與證據摘要。
- G1-9、G5-3、G5-4 是線 B 的工作包。線 C 已在 2026-12-14 00:10 協助單通知線 B 依核定執行狀態判定，沒有代改線 B 的進度資料。

## F12 現況核對

- 專屬外掛專案目前含 `F12AccountCreateGuardPlugin` 與 `F12AccountBaselineUpdateGuardPlugin`，沒有 `F12ParentV2Plugin` 生產型別。
- 既有 F12 parent 部署候選、唯讀預檢與註冊器存在。正式父入口仍缺可信 runtime／approval／clock／transaction witness 組合，正式資料列執行者及回滾證據未證實。六個正式環境證據閘門沒有因此改成通過。
- 本次沒有新增 CLI、沒有連線或寫入 D365，也沒有把合成替身當成實機證據。外部雙模型審查維持未完成。

## 當輪離線定向重驗

所有測試均經 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1`，使用篩選 `FullyQualifiedName~F12Parent` 並排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2、Live。

- `SpeechMessage.Dynamics.Platform.Plugins.Tests` Release net48：121／121 通過，0 失敗、0 略過。TRX `artifacts/test-results/f12-continuation-20261214/tests_net48_20261214011254.trx`，SHA-256 `841CEC73F18F544BF56C3B18297ED8BB2798236C75E0B37167D597CC293AFF89`。
- `SpeechMessage.Dynamics.Deployment.Tests` Release net10.0：95 通過、13 略過、0 失敗。略過項不計入通過。TRX `artifacts/test-results/f12-continuation-20261214/tests_net10.0_20261214011301.trx`，SHA-256 `07684FC684056592F4569E777D7413F1CB05825ED7E731D5C5250376AA199291`。

此輪是本機候選的定向重驗，未通過六個正式環境證據閘門，未產生新 Published readback。下一步仍是離線查明 F12 父入口所需權威來源及受控註冊接點，缺少的實機證據不可用本輪測試替代。
## CR-A-012 基線與合批續驗

2026-12-14 02:00 Asia/Taipei (UTC+08:00)

- 由當輪完整 D365 metadata 發現，已發布 `new_leaveoutbox.new_payload` 是 Memo(4000)、RequiredLevel None、Audit=true；其 Metadata ID 為 `fdbaea7b-8cf6-f111-8cd5-00155d007916`。原 `cr-a-012-leave-transaction.schema.json` 與 `G3LeaveChangeOrder` 欄位清冊未納入該欄，因此舊專用 plan 在 `RequireBaseline` 被拒絕。此為本機清冊漂移，非 D365 fault。
- 專用 schema 已納入選填 Memo(4000) 欄，Published 基線守門也精確要求型別、長度、RequiredLevel None 與 Audit=true。合批來源 `lookup-next-20261213/cr-a-012.schema.json` 已擴為五實體完整清冊，並在 `SchemaChangeOrderBatch` 增加專用 planner 等值核對，防止合批縮小或擴張 CR-A-012 白名單。
- Fresh export 位於 `d365/snapshots/goodshepherd20/20261213-173752-3810250-b453f5f9e3614b70b04f6d695a5dfefb/metadata.json`，SHA-256 `AAB98DCE65A0FEABA0269C4DDF26DD474C6D06BF22C5CEB491193678D255D1EF`。9 份變更單合批 online plan 位於 `artifacts/d365/goodshepherd20/20261213-175448-5546865-f28c969dfdcd4d87adddeaf13ed3e250/schema-change-order-batch-plan.json`，plan SHA-256 `7532E1B3E8CE1E10F8A31433678B1542070F5F20DFE08F7C27C0F377C4ACCE42`，24 個操作均帶 CR-A-012 來源編號，另 8 份零操作來源仍保留於同批清單；Pending keys 為 0。尚未 apply。
- 離線驗證使用 `Invoke-Gs2ProjectTest.ps1`：CR-A-012 定向 24／24 通過；全 Deployment.Tests Release 4,412 通過、50 略過、0 失敗。文件說明守門 3,402 檔零失敗。`git diff --check` 通過。所有已修改 C# 均 UTF-8 無 BOM、CRLF、末尾 CRLF。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。
## 2026-12-14 03:44 F12 最新定向複核

- 平台外掛 F12Parent Release 121／121 通過，TRX SHA-256 `6722C6E1EBDFCDF1879C78AACC1B2C6EDC1AA296CA1845CB8D3A35A1098D095A`。
- 部署 F12Parent 在沒有環境證據變數時 95 通過、13 略過、0 失敗。13 項仍是未取得證據閘門，沒有視為通過。TRX SHA-256 `3FC32FB84E40F17428312AC00D44BDB3A79C9DA0E092B41C54108379C641AD38`。
- 同一部署定向以單次程序載入既有註冊及選項封存原件後，108／108 通過、0 略過。封存原件雜湊與固定摘要相符，TRX SHA-256 `2F55F4852D2308E498B91894CB1935F2B710572A5E3CE85808CD0201BC90EF02`。此為離線重播，不是新的 D365 實機讀回。
- 原始碼仍無 `F12ParentV2Plugin` 與產品端 `IF12RoundEvidence` 實作。未連線、註冊或寫入 D365，正式閘門仍未完成。外部雙模型審查因供應商額度不足未完成。
- 無自有表狀態核定已反映於 G5-1「完成（自動測試通過）」；R2-C-028 保留 L2／L3、監控與同輪清場。G1-9、G5-3、G5-4 屬線 B 工作包，不由線 C 改其進度資料。
