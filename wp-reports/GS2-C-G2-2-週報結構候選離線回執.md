# GS2-C G2-2 週報結構候選離線回執

2026-12-10 22:14 Asia/Taipei (UTC+08:00)

## 候選內容

依既有 G2-2 資料流設計，在 phase 10 候選加入週報內容與提交時路徑欄位，以及 UserOwned、Audit=true 的 `new_gs2weeklysnapshot`。快照以教會與週鍵組成 Active key，以 BigInt 版本支援 CAS，完整 payload 欄位限制為精確 1,000,000 字元。一般 Memo 仍受原 4,000 字元上限約束，大型欄位只由實體與欄位雙重白名單允許。每個 G2-2 歷史欄的 Audit 必須明列，遺漏或對其他欄啟用均由 parser 拒絕。

使用 2026-12-10 16:15 goodshepherd20 metadata 匯出 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-fresh-export-20261210-1615/metadata.json` 作只讀 planner 輸入。該匯出顯示六個既有鍵欄已發布，因此測試按當次既有基線計畫新增，而不模擬不存在的缺欄。候選計畫與 schema 仍未經正式 plan 命令核驗，未套用或寫入 D365。

## 離線驗證

`G2ProductCandidateTests` Release 13／13 通過，零失敗、零略過。TRX 為 `wp-reports/evidence/g2-2-schema-candidate-20261210/g2-2-candidate.trx`，SHA-256 `E55BE9B93449056BD34BC604F12C88CA9F61FE9E4A10BF5C5080165E42ED34C3`。測試涵蓋欄位、Audit、UserOwned、鍵、Active key、新實體清冊、正常大型 payload 上限及一般週報 Memo 被放大時拒絕。

## CR-A-011 失敗狀態

2026-12-10 19:44:38 的 apply 回 `FileNotFoundException`，IncidentId `13e2288999274dd58c857bf0b333584e`，安全事件僅指出 `SafeFileHandle.CreateFile`，未留下檔名或引擎操作階段。before／after metadata SHA-256 都是 `7EAA1092E5DDB1A6FCEF81048773BEFC5F2EEF84FA353C92066CC38C5FEA6C1B`，沒有 D365 結構變動；部署工具離線資料目前不足以辨識缺失的檔案或失敗階段。尚未重試 apply，也未重用失敗 plan。下一步只做受控離線診斷與錯誤階段測試，待根因與回復證據成立後，再重新 fresh export／plan。

外部雙模型審查因供應商額度不足未完成，未記為通過。

## 2026-12-10 22:52 Asia/Taipei (UTC+08:00) 階段相容性與完整部署測試

加入快照表後，完整部署測試首次出現 81 項失敗。失敗集中於 G3 前置守門仍硬編碼四張 G2 新表，未接受第五張週快照；另有既有 G2 回讀測試仍預期十把索引，合成 metadata helper 沒有投影新欄位明列的 Audit=true。已修正 G3 守門要求五張表及 `new_ak_gs2weeklysnapshot_tenant_week` Active key，回讀 fixture 增為十一把鍵並涵蓋教會＋週鍵碰撞清理，合成 metadata 依 `RequiresAudit` 保留欄位稽核狀態。

定向 `G2ReadbackOfflineTests`／`G3ProductCandidateTests` Release 45／45 通過，TRX SHA-256 `F04C4887B0D2CA12A89E9A1FFF0CAFF4D5D872E3B041854D001476E0EFB7282C`。G3／G4／G5 相容回歸 Release 133／133 通過，TRX SHA-256 `6907DA3DAE9A238FEA518CAEAAC8E297F9C0D7569AB3C6B7736E3A4393B4B583`。完整 Deployment.Tests Release/net10.0 4,159 通過、42 略過、0 失敗，TRX SHA-256 `DDA601471BA90F10667DF8CB2D9570CBA08E17F13DA38D510044C1722B0467D1`。略過項為未啟用的 LiveGS2／證據閘門，不列通過。

以上全部為離線部署工具測試。未執行 G2 phase 10 的正式 plan、apply 或 D365 寫入；G2-2 七個正式資料端、AddLaneC 註冊與 LiveGS2 尚未完成。CR-A-011 apply 的原始 `FileNotFoundException` 仍未保留檔案路徑與內部階段，故工具根因未證實，apply 未重試。外部雙模型審查因供應商額度不足未完成。

2026-12-10 23:05 Asia/Taipei (UTC+08:00) 補記：增加欄位 Audit 遺漏與非核定欄位誤標的 parser 負向案例後，G2ProductCandidateTests Release 13／13 通過，TRX SHA-256 `F84718D30EAD142640DD479E3B80FF69C2056CB6FC84C2139EFE2095EFF8CC53`。同一候選完整 Deployment.Tests 重跑為 4,159 通過、42 略過、0 失敗，TRX SHA-256 `7926E47F1FAB9BCCCC5887AE086E82789231CE25D009351AF7337D17F0D0F0E3`。略過仍未計通過。
