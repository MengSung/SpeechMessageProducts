# G2-5 課程管理與報名

## Goal

規劃書10.13。實作管理員上架課程、宮格與Flex共用報名、Contact＋課程去重、最後一席原子保留、單一收費單、原單回呼及F4逾期回補。必過 Course_NPlusOne_RejectedWithReason、Course_TwoEntrances_SameResult、Course_UnpaidExpired_CancelledAndSeatReturned、Course_ConcurrentLastSeat_OneWins、Course_CallbackReplay_NoDoubleAdvance、Course_UnknownPayment_NoNewOrder。只用 JesusTest 新沙箱單，未知原單不碰。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.13。實作管理員上架課程、宮格與Flex共用報名、Contact＋課程去重、最後一席原子保留、單一收費單、原單回呼及F4逾期回補。必過 Course_NPlusOne_RejectedWithReason、Course_TwoEntrances_SameResult、Course_UnpaidExpired_CancelledAndSeatReturned、Course_ConcurrentLastSeat_OneWins、Course_CallbackReplay_NoDoubleAdvance、Course_UnknownPayment_NoNewOrder。只用 JesusTest 新沙箱單，未知原單不碰。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
