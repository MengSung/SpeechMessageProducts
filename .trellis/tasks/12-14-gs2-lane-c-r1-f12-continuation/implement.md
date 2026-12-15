# 實作計畫

1. 核對工作樹乾淨、既有提交與最新 F12 報告、核准文件及 artifacts。
2. 驗證 Custom API 主操作的受支援部署模型及現有註冊程式，不建立無根據的 plugin step。
3. 檢查是否有已核准、同輪、可被受控 CLI 載入的 F12 runtime／approval／clock／transaction witness。
4. 若齊備，設計只限 goodshepherd20 的安全 CLI 並以合成 SDK fault injection 驗證；若缺件，保持寫入關閉並完成可重現的缺件回執。
5. 核對 D365 佇列新鮮 plan 的前置要求，避免重用過期的 12/13 零操作快照作當輪 apply。
6. 跑新增的定向測試、必要全方案守門、文件／進度／位元組檢查，更新線 C 報告及進度。
7. 依使用者要求，外部雙模型審查保留未完成，不呼叫供應商。


## 2026-12-15 CR-A-023 結構前置與鎖路徑

- [x] 核對舊 Published 權限來源缺少 `new_f12execute`，以 goodshepherd20 fresh export 重新產生 CR-A-023 三操作 plan。
- [x] 加入 CR-A-023 schema 精確形狀回歸測試，並將單張 change-order-add-only 環境鎖路徑對齊 lanes/gs2 共用位置。
- [x] 透過共用安全入口執行三組定向 Release 測試及文件說明檢查。
- [ ] 提交／推送候選與部署路由修正。
- [ ] 開通知窗口後 apply、verify、Published readback、after export，並通知線 A。
- [ ] 回覆 G4-4 核定 Account／DataBindingId 交接；缺件維持明確阻擋。

## 2026-12-15 18:14｜本輪追加

- [x] 重啟後唯讀 WinRM／WSDL／metadata export，保留 SHA 與完整路徑。
- [x] G5-1 離線壓力定向 4／4。
- [x] F12 離線 ParentActionDeployment 回歸 41／42 通過、1 略過；Preflight 1／13 通過、12 略過。
- [x] F12 角色窗口與新鮮唯讀身分盤點；拒絕者無權，執行者／操作者既有單權限角色。
- [ ] G1-7 唯讀 F12 能力讀回在 opt-in 回 ReadbackFailure；待可信 runtime evidence 完整後再做首次註冊。

