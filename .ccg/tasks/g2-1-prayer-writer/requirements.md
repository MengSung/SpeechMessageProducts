# G2-1 Prayer writer 需求

在線 B 隔離工作樹補齊 G2-1 `IPrayerSubmissionWriter` 的可驗離線資料端實作。沿用已提交的 `D365G2WriterTransactionCandidates`、固定 goodshepherd20 範圍、原 OperationId、String(36) 標準 D 格式、Window String(19) 固定 D19 與 RowVersion CAS。

Prayer 提交、窗口查重、authority fence 與未知結果讀回均須沿原 operation／教會／Contact／Channel。缺少 CR-B-014 已發布欄鍵或真實提交時 fence reader 時 fail closed，不註冊可寫入 Host，不連 D365、不發布結構、不清理歷史資料。測試必須通過線 C 安全入口。

外部 Gemini／Claude 審查依使用者先前指示維持暫停，必須記錄未完成，不得聲稱通過。
