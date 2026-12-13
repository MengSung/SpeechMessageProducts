# G3-1／G2-3 自有 Published LiveGS2 交叉讀回

更新時間：2026-12-14 05:19 Asia/Taipei (UTC+08:00)

## 執行範圍

- 讀回來源為線 B 遠端分支 origin/gs2/lane-b SHA 7dab3e1ea，在一次性唯讀工作樹執行。兩包都透過該提交內的 tools/RepoQuality/Invoke-Gs2ProjectTest.ps1，明確選擇 goodshepherd20、LiveGS2 及 D365Readback。
- 測試只查 Published metadata。五個案例沒有建立業務列，因此沒有清理操作需要執行。線 B 遠端提交目前未提供 G3-1／G2-3 自有表的 LiveGS2 寫入與精確清理案例。
- 部署工具以原 CR-B-007／CR-B-015 計畫重新執行只讀 Published batch verify，27／27、missing=0、pending=0。Plan SHA-256 FC7E2B89B0E792AB51E6F711EFCF9BDF5569B70130C67432757DEEA4AF34D8A3；Published after metadata 與原批次相同，SHA-256 171C7D4F5F2D148B98F2676F66B7DB9014B0442BA5AC37255FDB0F0705EC9A41。獨立 verify 回執 SHA-256 E6877317C19CA0EBE4B28301D3D9C187454E390185BD72405CECF8421922D7D7。

## G3-1 結果

- CalendarProjection 通過，CalendarSources 失敗，合計 2 個案例，1 通過、1 失敗、0 略過。TRX SHA-256 EC6741C85E1A57F8848CD26780635105109950498CA4DCA5E26F800F32D19655。
- CalendarSources 的 adapter gate 要求 new_eventreminder.new_dispatchkey、new_dispatchpayload、new_dispatchstatus。Published metadata 目前沒有這三欄，CR-B-007 已提交 schema 來源新增的是獨立 new_reminderdispatch 表，沒有把三欄列入既有 eventreminder。此項先視為線 B gate 與已核定來源契約不一致，沒有套用額外結構。

## G2-3 結果

- CareLogOperation 與 OriginalGroup 通過，CareDeliveryOutboxSchema 失敗，合計 3 個案例，2 通過、1 失敗、0 略過。TRX SHA-256 1F73BB76F7D5CF8F7F87D61DE965F032CA20E3FA106AD8107A10732E424C2BB5。
- CR-B-015 Published 欄位與鍵符合來源。new_tenantid、new_caretaskid、new_recipientcontactid 是 Audit=true 的必填 Lookup，new_ak_caredeliveryoutbox 為 Active。new_channelkey 是 String(20)、new_liffid 是 String(128)、new_level 是 Choice。
- 線 B PublishedContractLiveTests 將上述六欄全部放進 Lookup 清單，並對每欄執行 LookupAttributeMetadata 精確型別斷言。前面三欄已讀回，失敗由第四個純量欄 new_channelkey 觸發。需要修正測試清單與每欄型別斷言，不需要再補 D365 結構。

## 判定與後續

- 本次沒有 D365 結構或資料寫入，沒有 LINE／F4 呼叫。CR-B-015 F4 權威及同交易 owner 仍待，產品 writer 維持 fail closed。
- 線 C 已把欄位與測試差異通知線 B。線 B 對齊 G3-1 gate 與 CR-B-007 契約、修正 G2-3 型別斷言後，再經同一安全入口重跑 Published readback。通過後才安排本包自有資料列的 LiveGS2 寫入／讀回／精確清理案例。
- 外部雙模型審查因供應商額度不足未完成，本回執不是外部審查結果。

## 證據路徑

- 線 B 定向 LiveGS2 TRX：C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-published-readbacks-20261214-0500/G3-1/tests_net10.0_20261214050619.trx。
- 線 B 定向 LiveGS2 TRX：C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-published-readbacks-20261214-0500/G2-3/tests_net10.0_20261214050627.trx。
- 線 C Published verify：artifacts/d365/goodshepherd20/20261213-211300-5206859-927f288686a842c0a35628d25fa027b9/schema-change-order-batch-readback.json 與同目錄 after-metadata.json。
- 線 C fresh metadata export：d365/snapshots/goodshepherd20/20261213-210825-7242185-9c02b9786a974ad9910675d38937060b/metadata.json。
