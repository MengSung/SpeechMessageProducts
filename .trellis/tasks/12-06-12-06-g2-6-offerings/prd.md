# G2-6 奉獻

## Goal

規劃書10.14。信用卡奉獻、現金代登、財務角色單人核銷及軌跡、年度收據資料。必過 Offering_CallbackReplay_NoDoubleEntry、Offering_NonFinance_CannotReconcile、Offering_ReportEqualsFees、Offering_UnknownResult_NoRetryPrompt、Offering_DetailOnlyForFinance。定期定額和PDF套印不做。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.14。信用卡奉獻、現金代登、財務角色單人核銷及軌跡、年度收據資料。必過 Offering_CallbackReplay_NoDoubleEntry、Offering_NonFinance_CannotReconcile、Offering_ReportEqualsFees、Offering_UnknownResult_NoRetryPrompt、Offering_DetailOnlyForFinance。定期定額和PDF套印不做。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
