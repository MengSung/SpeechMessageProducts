# 執行順序

1. 對照 F12 現有 plugin、runtime evidence、round-grant／clock authority、registration／rollback capture、測試與 Published readback。將各權威輸入、SDK owner、同交易證據及零殘留條件逐一記錄，未找到可信來源的條件維持拒絕。
2. 先新增正式 provider 與組合根接線，再新增受控 registration/apply/readback/rollback CLI；所有固定目標、名稱、型別、pipeline、參數／回應和原元件占名限制都在任何寫入前重驗。
3. 以合成 SDK 故障注入覆蓋零筆／重複／分頁、錯 caller／權限／組織、metadata 未發布、clock 漂移、同交易失敗、部分建立、回覆遺失、回滾 fault 及獨立基線差異。
4. 使用 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 串行跑 F12 三個測試專案定向案例及其全套 Release。全方案篩選使用同一安全入口。略過不計通過，保留完整 TRX 與 SHA-256。
5. 執行 `python tools/RepoQuality/check_file_documentation.py`、各修改 C# 位元組檢查與 `git diff --check`，確認只含核定檔案。
6. 完成離線證據後，在協作目錄需要你協助.md 登記 goodshepherd20 寫入窗口開始。窗口內依固定計畫執行首次註冊及六項驗收，逐案成功讀回後做故障回滾驗證。任一項失敗即停本輪註冊，精確回收本輪建立物件並用獨立租約核實七類範圍零殘留，隨即登記窗口結束。
7. 成功時更新 lane-C.md、F12 回執及協作通知，通知線 A、B；遠端提交 SHA 與 Published readback 一致後才推進進度狀態。

## 本機審查限制

外部雙模型分析與審查因供應商額度不足暫停。以本機檢查與測試留下審查記錄，明確標示外部審查未完成，不宣告雙模型通過或第一輪結案。
