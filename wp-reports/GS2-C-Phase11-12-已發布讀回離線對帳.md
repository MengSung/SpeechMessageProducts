# GS2-C Phase 11／12 已發布讀回離線對帳

2026-12-08 07:42 Asia/Taipei (UTC+08:00)｜線 C 依線 B 必要清冊，對 goodshepherd20 已封存 SDK 讀回與匯出做離線逐項比對。比較時間為 2026-12-08 01:44:03 +08:00。此報告記錄的是既有 D365 讀回證據的離線核對，不代表 12 月 8 日重新連線或重新讀回 D365。

phase 11 SDK verify 於 2026-12-07 19:48:24 +08:00 回 0；phase 12 SDK verify 於 2026-12-07 21:13:48 +08:00 回 0。核對範圍為 G3-1 的 new_calendarevent、new_eventreminder、new_blockeddate；G3-3 的 new_servicerole、new_conflictgroup、new_conflictmember、new_serviceteam、new_serviceteammember、new_serviceschedule、new_serviceslot、new_slotcandidate、new_servicehistory；以及 G4-5 的 new_billingperiod。共 13 個實體、90 個具名欄位、12 把 Active 替代鍵，與線 B 必要清冊一致。12 把 Active 鍵為 new_ak_calendarevent、new_ak_eventreminder、new_ak_servicerole、new_ak_conflictgroup、new_ak_conflictmember、new_ak_serviceteam、new_ak_serviceteammember、new_ak_serviceschedule、new_ak_serviceslot、new_ak_slotcandidate、new_ak_servicehistory、new_ak_billingperiod。逐實體比較的必要項未匹配數與重複數均為零。

| 來源 | SHA-256 |
|---|---|
| 線 B 必要讀回清冊 `C:/ProgramData/SpeechMessage/evidence/gs2/G5-4/r1-final-4eb897078-20261206/lane-b-required-readbacks.json` | `4F9B44BC4C379B4A6B511B8AC5D3C4908B3983605097FA80259E5A8DFE7540E2` |
| phase 11 SDK 讀回 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g3-calendar-continuation/apply/lane-ab-published-readback.json` | `8033E70E52C3B245FBD90588F2D0EB0B83F071C9F54B629B8885D0408D4F42C3` |
| phase 12 SDK 讀回 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g4-platform-first-live/lane-ab-platform-readback.json` | `D5DD2E92212944EE2209E7504D8683984B74F371D9173599B5ACDF9F56DE083A` |
| phase 12 寫後 metadata 匯出 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/g54-serialization-20261207/g4-platform-first-live/after-metadata.json` | `BD78F42385F93CAE875DA848C15BFDBEF2D3A3EA24E055D1953B820D3BE921A7` |
| 本次離線比對索引 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-continuation-20261208/lane-ab-phase11-12-named-readback.json` | `D1F6992EC17AE4EF12115D0E343B9F1C74852FB7ABBE4169A4B8944CAAF1EC03` |

此項提供線 A、線 B 接續 G3-1、G3-3、G4-5 已發布欄鍵讀回所需的離線比對證據。它不替代各線的程式驗收或其他尚缺的權威資料。沒有執行 D365 寫入、D365 SQL、goodshepherdback 連線或外部平台重播。外部雙模型審查因使用者指示暫停，未完成。

下一步是以完整七項排除守門執行 G5-1 定向離線測試，保存同版 TRX；通過後依 02 §5.2 以整合最新 HEAD 重基、合併前全方案守門、快轉合併與遠端 SHA 核對。M4 同一原 F4／F9 時間軸與 M5 同帳期 D1–D12 回放的離線可驗範圍續做，缺少正式來源或實機條件者列第二輪待補。
## G5-1 定向離線測試

2026-12-08 08:13 Asia/Taipei (UTC+08:00)｜先執行 solution test-filter 守門測試 3／3，確認七項排除條件缺漏、額外 OR 及 runsettings 覆寫均在測試啟動前拒絕；再執行 G5-1 `Gs2StressOffline` 專案定向測試 4／4，零失敗、零略過。四個案例涵蓋輸入拒絕、二十教會隔離、每小時宮格限制及資源回到基線。TRX：`TestResults/G5-1-resume-20261208/Administrator_LENOVO-LEGION_2026-12-08_08_13_39_net10.0.trx`，SHA-256 `EFA1D035464D9A3A20082B1AD7D41A9232FA5E0624172911F841441FB3B918FF`。Release 建置有既存 CS8632 警告，位於 ToolUtility/Channels/ChannelCredentialExecutor.cs:30；測試通過。此回合未連 D365、外部 Channel、付款平台或正式組織。

## 2026-12-16 06:24 Asia/Taipei (UTC+08:00)｜goodshepherd20 最新只讀結構驗證

部署工具以目前 HEAD 對 goodshepherd20 執行唯讀 `verify --phase 11`、`verify --phase 12-platform` 與 `verify --phase 12-lifecycle`，三者均回 `Schema metadata matches the definition and all alternate keys are Active.`，exit code 0。另完成 `export-metadata --org goodshepherd20`，產生最新快照 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261215-222308-9843686-177a029d17ff40e7834a58e1d140829b\metadata.json`，大小 16,290,276 bytes，SHA-256 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。本輪僅 SDK 唯讀，沒有 apply、Publish、SQL 或資料列寫入。

這份結構讀回不能替代 F12 獨立時鐘 writer、高水位資料列、runtime evidence collector、受控註冊／回滾 CLI 或六項實機證據。F12 apply 維持關閉。