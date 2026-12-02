/*
檔案整體說明
目的與定位：升級電子發票紅燈稽核，讓既有資料庫也能維持每張發票一個紅燈事件。
主要功能與流程：冪等加入診斷接受時間及依賣方與發票的條件式唯一索引。既有列保持原狀，沒有接受時間的事件可於後續掃描補通知。
使用邊界與維護：由 InvoicingSchema 的資料庫結構鎖和交易保護。衝突會停止遷移並回滾，而不是刪除既有事件；本腳本不接觸個資、秘密、通知通道或其他資料庫。
*/
IF COL_LENGTH(N'einv.AuditEvent', N'NotificationAcceptedAtUtc') IS NULL
    ALTER TABLE einv.AuditEvent ADD NotificationAcceptedAtUtc datetimeoffset(3) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'einv.AuditEvent')
    AND name = N'UX_EiAudit_DepositRed')
    CREATE UNIQUE INDEX UX_EiAudit_DepositRed ON einv.AuditEvent(SellerId, InvoiceId)
        WHERE EventKind = 'DepositDeadlineRed';
