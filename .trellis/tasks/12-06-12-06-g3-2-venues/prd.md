# G3-2 場地與資源借用

## Goal

規劃書10.16。30分鐘SlotKey，多slot鎖在同一D365 transaction，F9審核、取消釋放、24/48小時升級、hold到期及建議時段。必過Venue_ConcurrentSameSlot_OneBooking、Venue_RejectOrCancel_ReleasesHold、Venue_StaleFlexButton_Safe、Venue_Escalation24h48h、Venue_HoldExpired_LocksReleased、Venue_Conflict_SuggestsAlternatives。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.16。30分鐘SlotKey，多slot鎖在同一D365 transaction，F9審核、取消釋放、24/48小時升級、hold到期及建議時段。必過Venue_ConcurrentSameSlot_OneBooking、Venue_RejectOrCancel_ReleasesHold、Venue_StaleFlexButton_Safe、Venue_Escalation24h48h、Venue_HoldExpired_LocksReleased、Venue_Conflict_SuggestsAlternatives。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
