# G2-5 本地檢查

時間：2026-12-06 16:41 Asia/Taipei (UTC+08:00)

## 結果

- G2-5 Release Core 定向測試：net10.0 15/15，net48 15/15。
- G2-5 Release Web 課程定向測試：9/9。
- `tools/RepoQuality/check_file_documentation.py`：2,853 檔，0 失敗。
- Kestrel Host-local 付款送出測試：匿名請求 401；核身後 timeout 維持 Unknown、付款頁不回傳、F10 只呼叫一次；Host 依 `IAsyncLifetime` 停止及 Dispose。
- 缺少幣別的已驗簽回跳合成向量未推進付款、不入帳、未釋出名額。

## 外部審查

外部雙模型審查因供應商額度不足未完成。依使用者指示，沒有呼叫 Gemini、Claude、`codeagent-wrapper` 或 `Start-CcgDualModelRun.ps1`，也沒有標示為已通過雙模型審查。付款及跨教會授權的外審列第二輪待補。

## 未驗證項目

- G2-0 一般結構已讀回；CR-A-009 的教會 Lookup、收費關聯及原子占席仍待權威資料端交接。
- 尚未建立新的 JesusTest 沙箱訂單或執行銀行端到端測試。
- 本包自動測試只證明合成依賴與真實 Web/Kestrel 管線，不代表 LiveGS2 或銀行實機結果。

- 永豐 §8.5 的金額物件可能帶 TWD 預設值。候選已撤掉以該值推進課程付款的回跳接線。實際回跳仍走既有付款流程。
