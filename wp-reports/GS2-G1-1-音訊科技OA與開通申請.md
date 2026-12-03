# GS2-G1-1　音訊科技 OA 與開通申請（線 A）

- 狀態：進行中
- 開始：補記 2026-12-04 06:43 Asia/Taipei (UTC+08:00)（原開包時間未記錄）；完成時間待整合。
- 本包起點：`89eb8c9870c5315c03e36ce6ac8feb8425f2df2a`。報告前程式 SHA 於合併階段補登。
- 時間盒：3 個工作天。

## 驗收條件

| 測試 | 預期 | 證據等級 |
|---|---|---|
| `ApplyForm_DuplicateTaxId_ShowsExistingCase` | 同統編只保留一筆，衝突僅回案件末四碼 | L0，Core 假資料層 |
| `ApplyForm_ConcurrentSameTaxId_OneOpenCase` | A／B 同時送件只成立一筆；另一位只取得末四碼 | L2，Kestrel 與原子假資料層；D365 讀回待補 |
| `ApplyForm_WithoutConsent_Rejected` | 回 400，資料層零寫入 | L2，Kestrel |
| `ApplyForm_UserIdFromIdTokenNotBody` | 儲存的申請人只取自驗證後 ID Token | L2，Kestrel |
| `ApplyForm_Resubmit_SameCorrelation_Idempotent` | 同一簽發識別重送回原案件，只建立一筆 | L2，Kestrel |
| `ApplyForm_TwoApplicants_CannotSeeEachOther` | 另一帳號查無案件資訊與原識別 | L2，Kestrel |
| `AudioTechWebhook_BadSignature_Rejected`、`AudioTechWebhook_Replay_ProcessedOnce` | 錯誤簽章回 401；有效事件重送只處理一次 | L2，Kestrel、共用驗簽與有界背景佇列，使用合成 LINE 資料 |

## 閘門與審查

- 外部審查未取得。02 §4 指定 Claude 單模型，復原入口執行兩次均回報月額度用盡，未提供 Critical／High 內容。執行紀錄代碼 `20261204-055815-gs2-g1-1-lane-a-reviewer`。
- 本地審查發現跨登入沿用表單識別及資料層錯誤被誤判為輸入錯誤。已分別以 24 小時帳號／Channel 綁定的表單識別，以及獨立輸入驗證例外修正；受影響測試含不同帳號直接送件、無效表單識別、重送、一般 500 與零資料列洩漏。
- 最新離線結果：Web 466/466，Core `net48`、`net10.0` 各 427/427，LIFF Node 127/127，檔案說明 2,531 份且 0 失敗，編碼 31 份且 0 失敗。
- 完整證據放在 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-1\`。`web-tests-identity-and-menu-scope.log` SHA-256 `2FBFA21D1014CF00034FB85F918DC4A269382B2F591BBC51C455E726B8189C45`；`core-tests-identity-and-menu-scope.log` SHA-256 `2926005E80D00BB20846E9F2AFB5E780C38BA16EBD137655D6D2CBF35C7305B3`；`liff-tests-identity-and-menu-scope.log` SHA-256 `1A6F7C0415668EC770E83166CBD0A4DB52FBA30D167A09E185FA20C708CA303B`。
- 全方案建置與測試曾於前一份內容通過。合併前須以同步後的版本重驗。整合工作樹由線 C 保全舊草稿並清理，收到協作表通知後才合併。

## 實機待補

- 線 C 先核定並讀回 `new_tenantapplication`、兩個既有替代索引鍵及 CR-A-001。讀回後核對映射，再用獨立合成申請做 D365 建立、並行去重、讀回與精確清理。線 A 已提交變更單，驗證階段使用假資料層。
- U1 還缺測試 T00 Messaging API Channel 與 AudioTech Login Channel。準備後取得 `test-env-line.lock`，核對測試 T00 頻道身分與 LIFF App，執行 Webhook verify，再由手機按 M2 驗收申請頁。
- A0 佈建使用共用工作流程。於核對測試 Channel 且持鎖的維護程序，借用該測試 Host 的 scoped 服務並執行 `await scope.ServiceProvider.GetRequiredService<ILineRichMenuProvisioningWorkflow>().SyncAsync(cancellationToken)`。核對回報的 A0 項目、預設選單讀回與固定五個入口後保存時間、計數及證據雜湊。A0 catalog 與圖稿已在離線測試驗證，T00 遠端尚未佈建。

## 決策與資源基線

- 地址與預估會友數依規劃書納入新送件。兩個 D365 欄位維持選填的變更提案，歷史記錄可留空。A0 包含原規劃五個入口。詳細決策見線 A 決策紀錄。
- Kestrel 停止後測試埠可重綁；T00 測試在銷毀 Host 前確認佇列保留槽、在途 handoff 與 scope 回到零，停止後 worker 為零。A0 使用者狀態限單一背景事件範圍。
