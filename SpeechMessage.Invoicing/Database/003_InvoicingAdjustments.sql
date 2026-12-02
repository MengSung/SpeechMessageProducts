/*
檔案整體說明
目的與定位：保存已核准註銷開立流程後的唯一重傳階段。
主要功能與流程：建立原賣方與原操作的複合外鍵和唯一主鍵。同一原操作只能保存一份重傳資料的關聯摘要。
使用邊界與維護：遷移在 InvoicingSchema 的資料庫鎖內執行，重跑不覆蓋資料；只存摘要和持久識別，不保存買方原文、憑證或資源。不一致時 SQL 拒絕。
*/
IF OBJECT_ID(N'einv.InvoiceReissue', N'U') IS NULL
BEGIN
    CREATE TABLE einv.InvoiceReissue (
        SellerId uniqueidentifier NOT NULL,
        OperationId uniqueidentifier NOT NULL,
        StageKey varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        CONSTRAINT PK_EiReissue PRIMARY KEY (SellerId, OperationId),
        CONSTRAINT FK_EiReissue_Operation FOREIGN KEY (SellerId, OperationId)
            REFERENCES einv.InvoiceOperation(SellerId, OperationId)
    );
END;
