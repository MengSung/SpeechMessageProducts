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

## 全方案回執

2026-12-06 17:33 Asia/Taipei (UTC+08:00) ｜ `14559cd0ce41451c62fabd2c2edb1e89a82612c6` 全方案 Release 32 組 14,184 通過，零失敗與略過。確認兩個 LocalDB 合計零殘留。C:/ProgramData/SpeechMessage/evidence/gs2/G2-5/gate-14559cd0c。候選後續已重基至含 F12 的新遠端，合併前仍需本版守門。M2 目前只到準備及合成回執，未標第一輪模擬完成。

2026-12-06 18:29 Asia/Taipei (UTC+08:00)｜候選 aa42d823a：全方案 14,360 通過，零失敗，三個匯出類別條件略過後用雜湊相符的歷史匯出重跑四案例全過，LocalDB 零殘留。M2 報告等線 C 交接。
## 最新離線驗證

2026-12-06 18:46 Asia/Taipei (UTC+08:00)｜候選 aa42d823a。

- 結果：Release 建置零錯誤；全方案 32 組 14,360 項通過，三個 history-export case 在一般 suite 條件略過後，以核對過的三份線 C 匯出補跑 4/4 通過，零失敗。測試前後核准 LocalDB 零殘留。
- 外部雙模型審查因供應商額度不足未完成。付款、權限、跨教會與資源安全的外部審查及最終交付驗收待第二輪。
- 待補：CR-A-009 原 Lookup、Active 鍵與課程教會只由指定 Lookup 決定已在報告。05 §4 完整 M2 報告尚待線 C。

2026-12-06 20:53 Asia/Taipei (UTC+08:00)｜M2 第一輪模擬報告 e3682419fa3f9e9aac0ec16740bf9601f47e8178 已核對，無未修阻擋缺陷，彩排結果待判定。程式候選 f7e8ea78811524e314bd5799f008f61e416a2248，整合起點 f6c9ce433e0a7e01e4ef6d9ed287ffcd6eabcf29。Release 全方案 32 組 14941 項通過，零失敗、零略過，LocalDB 前後零殘留。測試日誌 SHA-256 D0653DE805C5CC9F76BFE0C78FACDC787515C3D73CCDAA2A8645C33898E69CDE。本次報告、任務紀錄及進度欄位變更沿用此程式結果。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G2-5/gate-f7e8ea788。 外部雙模型審查因供應商額度不足未完成。
