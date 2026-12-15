# G4-4 平台快照 LiveGS2 閉環

## 目標

依線 C 2026-12-15 平台測試 Account／DataBindingId 交接，使用正式 `D365DashboardDataAuthority` 在 goodshepherd20 對 G4-4 自有 `new_gs2operationssnapshot` 完成建立、原鍵讀回與精確清理。

## 範圍與限制

- 僅限 goodshepherd20 測試組織及線 C 核定的平台測試 Account／DataBindingId。
- 不呼叫 F4、LINE、銀行或其他外部服務，不修改既有 Account，不覆寫既有快照。
- LiveGS2 前以線 C 最新 fresh Published export 離線對照正式 adapter 的表、欄位、Lookup、Audit、Concurrency 及 Active key。
- 使用共用安全測試入口及寫入窗口。成功提交後必須按同一平台唯一鍵讀回，清理只可刪本案例建立且全部值吻合的列，並以 RowVersion 條件刪除。
- G4-4 只有自有快照表閉環全通過後才可標示「實機待補（已接 D365）」。跨包 F8、共同來源世代與截止時間仍列 R2。

## 驗收標準

1. 最新 Published 匯出與正式 adapter gate 完整相符，否則不連線 LiveGS2。
2. 正式 adapter 在核定平台綁定下讀回初始空狀態。
3. 建立一筆合成快照，依 Active key 讀回所有值完全相符。
4. 依唯一鍵、核對本案例完整識別與 RowVersion 精確清理，確認殘留為零。
5. 故障或回覆未知時不建立第二列、不刪除非本案例資料，保留診斷證據。
6. 執行單一定向 LiveGS2 測例，記錄完整 TRX、摘要與受限回執路徑。
7. 程式、報告及狀態依既定線 A 整合流程提交；進度資料單檔另提交並立即整合。