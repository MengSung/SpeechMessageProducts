# G2-0／G4-0 唯讀 verify InvalidDataException 診斷

更新時間：2026-12-14 12:28 Asia/Taipei (UTC+08:00)。本報告依 2026-12-14 09:00–09:02 goodshepherd20 唯讀 verify、完整 Published metadata、部署工具 Exception.log 與目前 source gate 交叉核對。沒有重跑 apply、匯入、schema 或 D365 寫入。

## G2-0 phase 10

- 原 verify 回執 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\gs2-deep-20261214-0853\verify-10.json`，SHA-256 `485BEF6D1F79F2972A2792E7820EF29D82F9E60436E93F811C632D1435C6F2A8`，9:00:05–9:01:31 回 exit 1。部署工具唯讀診斷 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\SpeechMessage.Dynamics.Deployment\bin\Release\net10.0\Logs\Exception.log` 的 `2026-12-14T01:01:31.2212377+00:00` 記錄指出 `SchemaPlanner.Conflict → SchemaPlanner.CreateCore:288 → SchemaDeploymentEngine.Verify:247`。當時完整 Published 快照 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261214-005318-2192782-aa2c9c3b33544450902f49e19de424c5\metadata.json` SHA-256 `3610ED5451D08A18C99AD86E182ECC7792A57C1F229E87E6B22FEAE41EA9BDAF` 顯示 75 欄、11 鍵均可對應；逐欄依目前定義重算後，唯一不符為 `new_carelog.new_operationid`。
- 最新合批 after export `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-041059-1525989-6672a945c6724adba360de4a8b9954af\after-metadata.json` SHA-256 `9E9D91023C6C77D85B0607942CE92A0F561CDEC10488A42277F0D5A90C32BC55` 再次確認：`new_carelog` 為 UserOwned、實體 Audit=true，含必填 String(36) `new_operationid`，該欄 Published Audit=false。欄型、長度及 RequiredLevel 相符。`SchemaPlanner.Matches` 對 `IsNew && Audit` 實體的每欄要求 `actual.Audit=true`，因此在欄位比對處拒絕。
- 目前核准的 Audit-only 更新範圍限新建 Lookup 欄，並不涵蓋此既有 String 欄；schema add-only 也不允許修改既有欄。沒有放寬 gate 或改動 D365。G2-0 維持進行中，等待決定是核准此欄單欄 Audit-only 更新，或將驗收契約改為查實體 Audit=true 與明列的欄位 Audit 規則。詳細選項已列入《需要你協助.md》。

## G4-0 phase 12-platform

- 原 verify 回執 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\gs2-deep-20261214-0853\verify-12-platform.json`，SHA-256 `210C542DD28EAB8BCDA556579E9FEC03DE60844DB73E50032FBF6F9E06FE29B6`，9:01:31–9:02:58 回 exit 1。Exception.log 的 `2026-12-14T01:02:58.7447842+00:00` 記錄定位至 `UiViewDeployment.ReadScope:512 → UiViewDeployment.Plan:100 → SchemaDeploymentEngine.CreatePlan:263 → Verify:247`。該行因 solution root 不在核准保留清單，或其 `rootcomponentbehavior` 不是 2 而拒絕。
- 同一完整快照包含 `SpeechMessageCore` 方案的 371 個元件，其中 11 個實體根元件全為 `rootcomponentbehavior=1`：`new_dedication_booking`、`new_group_present_weekly_report`、`new_registration_form`、`new_present_record`、`new_dedication`、`new_stor_lessons`、`contact`、`account`、`list`、`new_disciple_lessons`、`new_fee`。目前 G4 UI 保留政策只容許指定 G1／G2／G3 根且要求 behavior=2；`new_fee` 名稱雖在 G2 保留範圍，behavior=1 仍會觸發拒絕，其餘根目前不在此範圍。最新 after export 沒有 D365 schema 寫入，仍未有本次根來源的獨立 owner／歷史方案讀回證據。
- 這是根元件政策或已發布方案根現況不相符，不是 52 欄／8 鍵差異。保持 fail closed，不自行把根納入白名單、不改 solution component。下一步以歷史核准方案及其 Published 根讀回比對 11 個根的來源與所屬階段，再決定是否為程式白名單缺漏或應維持拒絕。

## 狀態與限制

- G2-0、G4-0 均維持「進行中」，沒有把本地診斷視為 verify 通過。
- G2-0 下一步受限於上述單欄稽核契約決定；G4-0 下一步為核對 root component 權威來源，再以唯讀 verify 驗證修正。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。
- 證據檔 SHA-256：Exception.log `C1B1D50A1E8F3409C480C6EC016FB96878055E07F15FB2E4262109DE5A907A0B`；現行 Published after export `9E9D91023C6C77D85B0607942CE92A0F561CDEC10488A42277F0D5A90C32BC55`。

## 2026-12-14 14:01 Asia/Taipei (UTC+08:00)｜更正與驗收

12:28 以 SpeechMessageCore 的 11 個根推論 UI 拒絕原因有誤。ReadScope 實際查 SpeechMessagePlatformUi。G2-0 補稽核後於 13:42 亦抵達此處。依 G4 五檢視、G5 三檢視核定清冊，goodshepherd20 唯讀驗證 G2 時保留 G4、G5 根，驗 G4 時保留 G5 根，逐一要求實體 ID 和 behavior=2。驗證仍比對本期完整檢視。G2 phase 10 13:56、G4 12-platform 13:58 各回 0，全鍵 Active。離線引擎 28/28。

使用者核定通則限 goodshepherd20 的 2.0 變更單新欄。以原始 plan、before、歷史與當前 Published 身分交集篩查，排除 1.0／1.5 舊欄。UpdateAttributeRequest 僅設 IsAuditEnabled=true，定向發布後比對各表投影。原合批 26/26 Published，三份後續快照 SHA-256 一致。

| 來源 | 欄位 | 型別與長度 | 必填 | Metadata ID | Audit |
|---|---|---|---|---|---|
| CR-B-004 | contact.new_gs2blessingenabled | choice  | None | 0b066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-013 | new_billingperiod.new_invoiceledgerid | string 36 | None | 0f066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-013 | new_billingperiod.new_invoicerevision | string 19 | None | 10066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-013 | new_billingperiod.new_invoicesellerid | string 36 | None | 11066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_blockeddate.new_sourceid | string 36 | None | 12066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_blockeddate.new_sourcekind | choice  | None | 13066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_blockeddate.new_sourceversion | string 19 | None | 16066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_calendarevent.new_sourceid | string 36 | None | 17066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_calendarevent.new_sourcekind | choice  | None | 18066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-007 | new_calendarevent.new_sourceversion | string 19 | None | 1b066085-88f6-f111-8cd5-00155d007916 | false → true |
| CR-B-012 | new_carelog.new_operationid | string 36 | ApplicationRequired | 1c066085-88f6-f111-8cd5-00155d007916 | false → true |

- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-053552-6002820-56715540cf4641f2ac00db65aaf20682\audit-completion-plan.json SHA-256 80355BAFD9107C48E0258A1519A793D1623B8A0AE2452C4474B751B408AA727E
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-053552-6002820-56715540cf4641f2ac00db65aaf20682\after-audit-completion.json SHA-256 CAF8314672C3C342D13D15581D1B028B0E04941A2EFFD7182D44C91174CCFA56
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-053949-8517353-2ddff237291a43f79c51746d82f47268\schema-change-order-batch-readback.json SHA-256 BA021F57BC6DB5E94E64FCF18327080FD8D90DC04310E83A8BE22EE796945CD8
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261214-054227-2297413-bc290d7ae5e9498ea525f946af663806\metadata.json SHA-256 CAF8314672C3C342D13D15581D1B028B0E04941A2EFFD7182D44C91174CCFA56
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\gs2-audit-1214\verify-10.json SHA-256 689CAC55283475BF537C0950C53133DCFD863F54DE365FF695C2A31BF7FEB90E
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\gs2-audit-1214\verify-12-platform.json SHA-256 7137F97C3FD0E0E130641FDB5750BFB2CCEA90173B8F13CC958D882BCBD30902
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\gs2-audit-1214\tests_net10.0_20261214135444.trx SHA-256 9F5E11413E59B7F1CF31E909C8F33D7F02276A1615364760F08FB1A9A8D38FE8

2026-12-14 14:08 Asia/Taipei (UTC+08:00)｜部署專案 Release 4,417 通過、50 略過、0 失敗。D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\test-results\gs2-audit-full-1214\tests_net10.0_20261214140746.trx SHA-256 160E6AEC78DDF03ED9568D9150CB2FD22E1240889E68E4511D1F64BCCF73FDBD。文件守門 3,409/3,409、進度頁 28/28。
