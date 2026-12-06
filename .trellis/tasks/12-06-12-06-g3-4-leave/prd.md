# G3-4 同工差勤

## Goal

規劃書10.18。三層工作日曆、請假與代理/F9、逐筆假別餘額、人工颱風日、私密附件與結案30天回收。必過Leave_AcrossWeekend_NotDeducted、Leave_TyphoonDay_HoursReturnedAndNotified、Leave_OnLeave_NotScheduledForService、Leave_MutualDeputies_Blocked、Leave_LedgerIsSumOfEntries、Leave_MedicalAttachment_OnlyApprovers、Leave_SameRequestKey_OneRequest、Leave_AttachmentDeleted30DaysAfterClose。颱風自動偵測、薪資、打卡不做。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.18。三層工作日曆、請假與代理/F9、逐筆假別餘額、人工颱風日、私密附件與結案30天回收。必過Leave_AcrossWeekend_NotDeducted、Leave_TyphoonDay_HoursReturnedAndNotified、Leave_OnLeave_NotScheduledForService、Leave_MutualDeputies_Blocked、Leave_LedgerIsSumOfEntries、Leave_MedicalAttachment_OnlyApprovers、Leave_SameRequestKey_OneRequest、Leave_AttachmentDeleted30DaysAfterClose。颱風自動偵測、薪資、打卡不做。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
