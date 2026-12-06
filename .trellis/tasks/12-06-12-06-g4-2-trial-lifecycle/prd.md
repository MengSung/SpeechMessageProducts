# G4-2 試用轉正、取消與名額釋放

## Goal

規劃書10.1、8.6、8.7、11.6。期限轉正或停止、30日保留與同名額恢復、僅該教會清理宮格/alias/排程/名額，失敗隔離不影響其他教會。必過Retention_RestoreWithinPeriod_SameSlot、Cleanup_OnlyThisChurchMenus、Cleanup_Failure_GoesToAnomaly_NoImpactOthers、Trial_Expiry_ChargesOnceOrStops、Trial_Conversion_MenuSwappedNoGap。

## Constraints

- 第一輪依核定05，不等待T00、手機、永豐、QR、維運或外審。
- 測試環境限定，線A不改D365結構。未知付款不重建或入帳。不可逆動作依05 §6單步停止。
- 未交接依01 §4 fake先做。第一輪報告標明實機待補與暫定，外部雙模型審查因額度不足未完成。

## Acceptance

規劃書10.1、8.6、8.7、11.6。期限轉正或停止、30日保留與同名額恢復、僅該教會清理宮格/alias/排程/名額，失敗隔離不影響其他教會。必過Retention_RestoreWithinPeriod_SameSlot、Cleanup_OnlyThisChurchMenus、Cleanup_Failure_GoesToAnomaly_NoImpactOthers、Trial_Expiry_ChargesOnceOrStops、Trial_Conversion_MenuSwappedNoGap。
具名案例逐項有測試結果，報告、90、進度JS及第二輪清冊完成，02 §5.2推送且遠端SHA讀回一致。
