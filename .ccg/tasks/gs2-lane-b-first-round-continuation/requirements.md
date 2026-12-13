# 好牧人 2.0 線 B 第一輪補完

## 目標

依 `C:\ProgramData\SpeechMessage\lanes\gs2\線B-第一輪補完-目標提示詞.md` 完成 G1-7、G1-6、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-4 的產品資料層、Host／F4 接線、AddLaneB 組合測試、可自辦 LiveGS2 與結案更新。每次先讀最新 lane-B 歷程、協助單與 Git 狀態，從首個未完成項續作。

## 限制

- 僅使用線 B 工作樹或隔離副本，不碰共用整合樹中其他線的未提交檔案。
- D365 只連核定測試組織 goodshepherd20，持鎖操作且遵守當前寫入窗口通知。
- 缺少 Published 欄鍵或正式權威時維持 fail closed，不以合成依賴冒充實機完成。
- 不呼叫 Gemini、Claude、`codeagent-wrapper` 或雙模型 runner。外部雙模型審查記為額度不足未完成。
- 只在有新程式提交或新讀回時更新進度資料與 lane-B。

## 驗收

- 所有目標包均有符合定義的提交與自動／LiveGS2 回執，或以正式移交記錄處理。
- Release 守門、檔案說明、編碼及方案清單檢查通過。
- lane-B、90、進度資料及協作原列與可驗證證據同步，外部審查狀態不誤標為通過。
