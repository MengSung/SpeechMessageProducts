# G4-1 月結出帳與扣款

## Goal

規劃書10.19。先合併IBillingEvents及假實作；處理帳期、應收、付款嘗試、有限retry、未知查原單、欠費暫停與補繳。入場閘門Callback_PaidButOrderMissing_AlertedAndTraceable及Callback_AmountOrCurrencyMismatch_Rejected先紅後綠。綁定卡背景扣款不實作。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.19。先合併IBillingEvents及假實作；處理帳期、應收、付款嘗試、有限retry、未知查原單、欠費暫停與補繳。入場閘門Callback_PaidButOrderMissing_AlertedAndTraceable及Callback_AmountOrCurrencyMismatch_Rejected先紅後綠。綁定卡背景扣款不實作。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
