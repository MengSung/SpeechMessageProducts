# G4-1 月結出帳與扣款 本地檢查

2026-12-06 18:37 Asia/Taipei (UTC+08:00)｜候選 c6573432f，合併與推送仍待本包整合次序及 05 §4 門檻。

- 本地證據：兩個入場守門先紅後綠。D12 先查原單再評估欠費，缺明示幣別零寫入。Release Core 雙目標各 701，Web A/B 與匿名守門 3、Node 2。G4-5 已按原事件鍵交接。
- 第二輪待補：R2-A-026、027、029、030；G4-0、銀行、受權 F4/F5、發票及換宮格實機。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終交付驗收續列待補。
## 最新離線驗證

2026-12-06 18:46 Asia/Taipei (UTC+08:00)｜候選 7451aa5af。

- 結果：Core Release net10.0 與 net48 各 701，帳務具名回歸 17；Web Kestrel 3/3、D1/Flex/F5 權限替身 25/25、LIFF 2/2。零銀行、LINE 或 D365 呼叫。
- 外部雙模型審查因供應商額度不足未完成。付款、權限、跨教會與資源安全的外部審查及最終交付驗收待第二輪。
- 待補：明示付款幣別、原單、F4/F5 實際權威、G4-0 狀態、G4-5 發票持久送出與 M5 尚待。

2026-12-06 20:30 Asia/Taipei (UTC+08:00)｜GS2-M5-001／GS2-C-R1-M5-UNKNOWN-D12-001。重現前版把未確認、幣別錯配及傳輸仍在途的原單列為欠費。現改為核對當次金流觀察與欠費更新同一權威交易；只有確認原嘗試已停傳且當次原單明確拒絕才能新增欠費。未知或人工核對時保留既有權限、欠費期、版次；已入帳依權威原單處理。已驗同月續查、跨兩期、重送、補繳、遲到工作及零新扣款意圖。Release Core net48 與 net10.0 各 857 項通過，日誌 SHA-256 46538556EA4409082C0DDDAD520115E450F99C06BF112C49565349B755C4684A。線 C 可依此候選重跑 M5 步驟 3，正式驗收仍依 05。 外部雙模型審查因供應商額度不足未完成。

2026-12-07 14:36 Asia/Taipei (UTC+08:00)｜整合 a74d034fe 上含 CX-037 守門及 G2-5 QR 測試修正的候選 0f63989f5，Release 全方案 32 組 15,348 項通過，零失敗及略過，LocalDB 前後零殘留。第一輪整合仍待 M4 完整模擬回執與乾淨共享基底。 G4-1 結案仍待 phase 12 已發布帳務及生命週期欄鍵。 外部雙模型審查因供應商額度不足未完成。

回執 C:/ProgramData/SpeechMessage/evidence/gs2/G4-1/gate-0f63989f5/test-summary.json，SHA-256 7C31784CE50218D0077824B84D42A9D0F22018A42B7C1102C4834E3B6349F8A1。

## 2026-12-10 17:20 Asia/Taipei (UTC+08:00)｜原子付款事件候選本地檢查

提交 `44e230eebf05b6644845b9f1aa13f09ddb8ef2d9` 將已付款帳期與付款嘗試的 RowVersion CAS、唯一 Pending outbox Create 放入同一 ExecuteTransactionRequest。合成 SDK 測試覆蓋成功讀回及交易拒絕時不變更案例資料，兩情境通過。完整 Web.Tests Release 2,663／2,663；CompositionTests 59／59；檔案說明檢查 3,323 檔零失敗；C# UTF-8 無 BOM、CRLF、末尾 CRLF。

審核範圍限本地實作與合成依賴。CR-A-014 未取得新鮮 Published metadata／Active key 讀回，未執行 LiveGS2 或任何 D365／銀行／LINE 操作。帳期時區、F4 durable dispatch、incident 收據、transport fence、F8 完整本人帳單與 F5 recipient fence 尚未完成，G4-1 維持進行中。外部雙模型審查因供應商額度不足未完成，不標記為已通過。
## 2026-12-10 19:39 Asia/Taipei (UTC+08:00)｜帳期持久候選檢查

- 程式提交 `1292bbf89d2bf3519963ef6321294fc9ed785ecd` 提供 CR-A-014 帳期 Create／原主鍵讀回候選，並註冊 G4-1 Cycle、Charge、Attempt、Timeline 與 Callback scoped services。
- 驗證結果為 D365 authority／publisher／帳期 Create 與組合定向 108／108，完整 Web.Tests 2,668／2,668；Core BillingTimelineTests 在 net10.0 與 net48 各 16／16；進度頁 28／28，檔案說明 3,323 檔零失敗。
- 帳期 adapter 僅在 metadata gate 通過後讀寫。G4-1 仍不完整，`TryMarkTimelineOpened`、`StageJob`、D1/F4 durable dispatch、incident、transport fence、完整 F8/F5 權威仍拒絕或未接。CR-A-014 沒有新鮮 Published readback，未執行 D365、銀行、LINE 或 LiveGS2。
- 外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 21:40 Asia/Taipei (UTC+08:00)｜D1／F4 durable producer 本地檢查

- 通過：新帳期的 D1 marker、五個固定日期階段及 5–7 筆收件／排程工作在單一 `ExecuteTransactionRequest`；既有帳期 marker 以原 RowVersion CAS，交易後讀回 marker 與每筆工作原鍵。
- 通過：D1 contact 限同教會 `new_billingcontact` 主鍵，其他日期不接受 contact；JobKey 與主鍵由 Core deterministic GUID 重算，所有 UTC 到期日必須符合帳期原存 IANA timezone。
- 通過：已開帳重送逐項核對五階段工作與 1–3 個 D1 收件工作；缺工作、重複、錯 scope 或形狀漂移均拒絕。Published metadata 缺 `new_billingjob` 時，交易不送出。
- 驗證：G4-1 authority＋Composition Release 104／104；Core BillingTimelineTests net10.0／net48 各 16／16；file documentation 3,323 檔零失敗；ProgressPage 28／28；C# UTF-8／CRLF 位元組檢查通過。
- 限制：只完成 durable 工作 producer；F4 consumer／lease／ack、F5 Channel／binding generation fence、CR-A-014 新鮮 Published readback 與 LiveGS2 尚未完成。外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-11 04:37 Asia/Taipei (UTC+08:00)｜D1 綁定世代與 F4 owner fence 本地複核

- 本地檢查確認 D1 開帳快照包含原 Channel GUID 與 Account／Contact RowVersion；F4 消費重新比對當次 claim owner、原帳期、帳務聯絡人、目前 Channel 及綁定世代，並在 D365 lease 釋放後才呼叫 F5。授權上限為一分鐘且不超過 F4 lease。
- Release 驗證為 D1 authority 3／3、完整 Web.Tests 2,696／2,696、Core Tests net10.0／net48 各 1,092／1,092、檔案說明 3,326 檔零失敗。這些均為離線 SDK／Host 合成案例。
- CR-A-014 尚無本輪新鮮 Published readback，未連 D365、LINE 或銀行，未執行 LiveGS2。外部雙模型審查因供應商額度不足未完成，不標記為已通過。

## 2026-12-11 D1 收件人綁定快照輸入檢查

2026-12-11 07:57 Asia/Taipei (UTC+08:00)｜重基到最新線 A 候選後，保留遠端已具備的 D1 原 Channel／Contact 綁定世代快照及 F4 owner fence。補上拒絕含控制字元世代值的條件與整筆回復案例。

- BillingTimelineTests Release net10.0、net48 各 18／18 通過。
- CR-A-014 Published readback 與 LiveGS2 未完成，G4-1 保持進行中。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。
