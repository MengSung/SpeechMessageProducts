# 線 C F12 受控角色故障證據補強

## Goal

在再次開啟 goodshepherd20 F12 寫入窗口前，使受限回執能定位角色授權失敗步驟、SDK request 類型及有界的巢狀 Dataverse fault，同時維持失敗自動回滾與拒絕者零權限。

## Requirements

- 僅修改線 C 工作樹中的 F12 最小角色授權 helper、部署 CLI、對應測試與任務／工作回執。
- 角色授權 helper 記錄本次 SDK 作業階段與 request 類型，例外保持原始型別與內層例外供既有補償流程使用。
- 受限回執保存有界巢狀例外型別、HResult、平台錯誤碼、訊息及 trace，並保存作業階段和 request 類型。一般終端與一般例外日誌不輸出原始平台 fault 本文。
- 合成 fault 測試證明 helper 自動精確回滾，且診斷欄位可定位故障階段與 request 類型。額外測試證明診斷有界且不洩漏超過界限的本文。
- 只透過共用安全測試入口執行專案測試，外部雙模型分析／審查依使用者指示維持暫停。
- 本工作不註冊或啟用 F12 Action，也不在未公告寫入窗口時連線或寫入 D365。

## Acceptance Criteria

- [ ] Fault injection 產生可辨認的 Dataverse fault chain，回執投影含正確 operation、request type、error code 和有界訊息。
- [ ] 角色建立／權限／關聯失敗後，角色、權限及主體關聯回到測試基線，拒絕者維持零權限。
- [ ] F12 專項與部署專案完整串行 Release 測試通過，所有測試均經共用安全入口。
- [ ] UTF-8 無 BOM、CRLF、檔尾 CRLF、檔案說明守門與 git diff --check 通過。
- [ ] 工作回執說明離線結果與後續 D365 寫入窗口的精確步驟，且不把離線測試記為實機驗收。
