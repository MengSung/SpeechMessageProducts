# F12 壓力彩排用途往返

STOP-002 對帳發現 goodshepherd20 的 `new_linechannel` 在指定時段有兩筆更新，故 D365 寫入與整合仍停止。此任務只修正線 C 工作樹中的離線 F12 持久化投影：不得依 `g050–g069` 代碼推斷壓力彩排授權，必須由持久化的明確用途值還原並驗證 `IsStressRound`。同步更新尚未部署的 F12 候選選項定義，加入壓力彩排專用值，並以合成 Entity 測試正常壓力用途往返及用途值被改成一般彩排時 fail closed。所有專案測試經 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行。外部模型審查因先前供應商額度不足維持未完成。
