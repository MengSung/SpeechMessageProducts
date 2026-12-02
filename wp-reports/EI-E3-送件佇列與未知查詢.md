# E3 送件佇列、未知結果查詢與存證時限

2026-12-02 14:32 Asia/Taipei (UTC+08:00)｜離線驗收。基準 b66395d69b67a29b41974d20c2b6fa4a67dc3871；程式提交 34d7a4b838a4d4f2a9c62c892eb92a10d507b029。

| 指定驗收測試 | 觀察結果 |
|---|---|
| Outbox_TwoWorkersConcurrent_EachOperationSentOnce | LocalDB 兩個工作者競爭 200 筆，每個原操作的假通道送出數均為 1。 |
| Outbox_LeaseExpired_OtherWorkerTakesOver | 到期前不可接手，到期後才發出新租約，舊持有者與其他賣方不可交回新租約。 |
| Unknown_AuthoritativeQueryFinds_BackfillsWithoutSecondSend | 首送遺失回覆後查到原操作，狀態補登為已開立，送出總數為 1。 |
| Unknown_AuthoritativeQueryNotFound_ResendsWithSameOrderNo | 驗證查無後再送一次，原票、操作 ID、訂單號與冪等鍵相同。 |
| Unknown_QueryFails_StaysUnknownWithBackoff | 仍為 Unknown，兩分鐘退避前無法領取下一個查詢。 |
| Unknown_NonAuthoritativeChannel_NeverAutoResends | 無權威查詢時，送出總數為 1，查詢呼叫為 0，達上限轉人工。 |
| Backoff_Schedule_Is_1_2_4_8_16_30Minutes | 依指定六段退避；次數、總時間及存證界線的相等與超限另外驗證。 |
| Retry_ExceedsLimit_ManualReviewAndAlertOnce | 重放已轉人工的租約，保留終態且共用例外日誌僅有一筆此警報。 |
| Deadline_Yellow24h_Red6h_AlertOnce | 黃燈不發出；同一紅燈事件有 SQL 唯一鍵；模擬落檔失敗後用同事件重試，兩個交付者只成功一次。臺灣日界與假日不展延。 |
| CallerCancellation_AfterSend_IsUnknownNotFailed | 合成出站後取消仍記 Unknown，下一輪保留需查。 |
| Shutdown_Drain_ReturnsToBaseline | 由真正背景服務停止入口等待在途工作；計時器、註冊及租約清零，LocalDB 夾具核對無剩餘連線。 |

## 守門

- Release 建置通過。完整輸出 SHA-256 316A2C59DE8AA820C615A7CC63EB9E29A6F098B0BBBC9B75D3DDD876328B8DAF。
- 全方案指定篩選含 EiSql，11736 項通過，0 失敗。核心結果 57 項。完整輸出 SHA-256 8D1BC2139BDF57B7889AF1651CD7D6EF3B1388B922A67D37FF4C1B16640227B2。
- 檔案整體說明、變更編碼與方案清單通過。
- 單模型（使用者指定 ClaudeOnly）無未處理的 Critical／High。摘要 SHA-256 804C1EF51208931CC5462B84ECB37AB12957AB97F39F73AE341CCC1DF2353C57。

## 已知限制

紅燈以 SQL 穩定事件識別去重。若程序在共用診斷接受之後、SQL 記下接受時間之前中斷，可能以相同事件識別補報。共用診斷接受代表依主機設定完成落檔或入列。

## 實機待補

本包驗收使用合成通道、LocalDB 與共用排程及告警入口。財政部測試平台連線與實機驗收由 E9、E10 依前置條件執行。
