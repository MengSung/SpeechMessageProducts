# 線 B 第一輪結案檢查

2026-12-08 10:04 Asia/Taipei (UTC+08:00)｜依 05 §2、§5、§8 核對第一輪 12 個線 B 工作包、守門、必要已發布結構讀回與第二輪待補。核對版本為線 B `0a39cbf5b376c9c4e0ae0e0dd4d7bca6e2d73e3b`，重基於最新整合 `ba6acbf7f213487d5ad514089b3a0f4f563de7d5`。線 A 在共用整合樹的兩項未提交任務檔維持原狀，已依 02 §8 寫通知。 保全提交 `29623da9d5dcb68b2d1457a23eb1b57c897ce0ca` 已隨正式重基套用為 `57fc91f4bf11f82cddcdce3384f1c9527a0a7993`，兩者 patch-id 均為 `7e38321cac2e2ccd2277c6414ed1c0d18033ecce`。12 個包在 90 記載的工作包提交均已驗證為本版祖先。

## 完整 Release 守門

2026-12-08 09:58 Asia/Taipei (UTC+08:00)｜在 `EInvoice_LaneB_Test` 與 13 份已核對雜湊的本機唯讀證據下，以 05 §2 核定篩選執行方案 Release。32 份 TRX 共 15,978／15,978 通過，失敗、錯誤、中止、略過及未執行均為 0，結束碼 0。兩個 Windows 匯出讀鎖回歸案例均通過；另檢視 981 個名稱涉及隔離、生命週期、排空與資源的測試結果，全部通過。LocalDB 執行完成後為 Stopped。完整結果位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-release-rerun-20261208-0955/`，摘要 SHA-256 `D7915B7042C1F808F7797577AC92E76742F73E1BE98952513B019C7A698AA156`，測試日誌 SHA-256 `3DAA465ADD9B372713C45CCC10C5CF5B78DABA92CD1812B7517FB5D8CBE7D368`。13 份離線輸入清冊 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/lane-c-recovery-set-20261208/m2-occupancy-gate-b18d4ad04/offline-inputs.json` SHA-256 `F162118C5C9C89CB2BC5804BD538A83D9401476ED310FB7972E02CF9EAECD8F0`。

## 必要已發布結構讀回

2026-12-08 10:04 Asia/Taipei (UTC+08:00)｜線 C phase 11／12 原始 SDK 讀回已依線 B 原清冊逐包交叉核對。G3-1 行事曆 3 表、G3-3 服事 9 表及 G4-5 帳期 1 表，共 13 個實體、90 個欄位及 12 把 Active 鍵一致。回執 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/lane-ab-phase11-12-named-readback.json` SHA-256 `D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03`。線 B 未執行 D365 寫入或發布。

## 工作包與第二輪待補

| 工作包 | 第一輪狀態 | 保留的第二輪缺項 |
|---|---|---|
| G1-4 | 自動測試通過（實機待補） | T01 容量、宮格及手機驗收、站內資料庫權限交件、外部審查 |
| G1-6 | 自動測試通過（實機待補） | T01 設定／牧養／Logo／角色及交接、平台 SQL 權限、手機與外部審查 |
| G1-7 | 自動測試通過（實機待補） | 原 F9 同交易、兩個具名實機、手機及外部審查 |
| G1-9 | 自動測試通過（實機待補） | 依 04 §4 完成同輪 T01 六項證據、站內稽核來源及外部審查；不得標完成 |
| G2-1 | 自動測試通過（實機待補） | T01 簽到、手機及正式教會讀回、外部審查 |
| G2-3 | 自動測試通過（實機待補） | F12 週回報／出席讀回、手機、暫定批核與外部審查 |
| G2-4 | 自動測試通過（實機待補） | 正式角色／同意、日額度與跨日讀回、手機、暫定批核及外部審查 |
| G3-1 | 自動測試通過（實機待補） | M4／F4、F5 原事件實機、手機與外部審查 |
| G3-3 | 自動測試通過（實機待補） | F12 職分種子、正式 CAS／派送、M4、暫定一頁規格批核與外部審查 |
| G4-5 | 自動測試通過（實機待補） | E0、測試字軌與測試平台讀回、正式帳期與原事件權威及外部審查 |
| G5-3 | 自動測試通過（實機待補） | 使用者手冊核可及 M6 實際操作確認 |
| G5-4 | 自動測試通過（實機待補） | 監控／排程維運交件、F12 清理實機與外部審查 |

外部雙模型審查因供應商額度不足未完成，按使用者指示及 05 §2 列第二輪待補，不記為已通過。所有工作包原報告存在於 `wp-reports/`，線 B 進度資料、90 及第二輪清冊須與此核對同步。

## 隔離工作樹與整合

線 A 整合工作樹的 `.trellis/tasks/12-06-12-06-good-shepherd-lane-a-first-round/task.json` 與 `.trellis/tasks/12-08-audit-good-shepherd-lane-a/` 是線 A 未提交產物，未修改、移動或提交。線 B 後續依 02 §5.2 使用隔離整合副本完成快轉。推送與遠端 SHA 讀回仍待共用鎖取得後完成。

2026-12-10 02:29 Asia/Taipei (UTC+08:00)｜線 B AddLaneB／資料 gate 定向複驗 Release 62／62 通過。TRX C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-final-local-recheck-20261210-0229/lane-b-focused-reverify.trx，SHA-256 FCF3D257F70BB19010139B55504FBC3BF98697E93ACA972008C2B13B8F19369C。文件說明守門 3,249 檔零失敗。這是離線／合成驗收，不能代替缺失的原子資料 owner、F4 durable outbox 或 LiveGS2 驗收。
