/*
檔案整體說明
目的與定位：電子發票共通核心的第一版 SQL 結構，提供賣方、開立意圖、明細、操作、租約、折讓、字軌、偏好、中獎及稽核的持久化基礎。
主要功能與流程：由 InvoicingSchema 在呼叫端指定資料庫的交易中取得資料庫內的結構鎖，再載入本內嵌腳本。依父表至子表的順序建立 einv 結構，重複執行時不重建既有表。業務來源、通道訂單與發票號碼有獨立唯一索引，子表以賣方加穩定識別的外鍵拒絕跨賣方關聯。
使用邊界與維護：這些限制保證資料關聯及唯一性，讀寫仍須綁定伺服器驗證的賣方。密鑰只保存參照，買方欄位限隔離後業務資料，不可複製到發布內容或診斷。同一操作的狀態和佇列由服務負責在一筆交易提交；腳本本身不啟動背景工作、設定連線或連財政部。交易及取消由執行器擁有，例外回滾並釋放鎖；LocalDB 驗證重套、唯一性、複合外鍵及清理。結構演進用後續腳本，避免改寫既有表造成新舊部署分歧。
*/

IF SCHEMA_ID(N'einv') IS NULL
    EXEC(N'CREATE SCHEMA einv AUTHORIZATION dbo');

IF OBJECT_ID(N'einv.SellerProfile', N'U') IS NULL
BEGIN
    CREATE TABLE einv.SellerProfile (
        SellerId uniqueidentifier NOT NULL CONSTRAINT PK_EiSeller PRIMARY KEY,
        Product varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
        SellerKind tinyint NOT NULL,
        TenantId uniqueidentifier NULL,
        TaxId char(8) NOT NULL,
        DisplayName nvarchar(120) NOT NULL,
        Address nvarchar(100) NULL,
        ChannelName varchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL,
        IssueMode tinyint NOT NULL,
        Environment tinyint NOT NULL,
        CredentialRef nvarchar(160) NULL,
        CredentialEpoch bigint NOT NULL CONSTRAINT DF_EiSeller_Epoch DEFAULT 0,
        CredentialExpiresAtUtc datetimeoffset(3) NULL,
        TransmissionEnabled bit NOT NULL CONSTRAINT DF_EiSeller_Transmission DEFAULT 0,
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_EiSeller_Profile UNIQUE (Product, SellerKind, TenantId),
        CONSTRAINT CK_EiSeller_Kind CHECK (
            (SellerKind = 0 AND TenantId IS NULL) OR
            (SellerKind = 1 AND TenantId IS NOT NULL AND TransmissionEnabled = 0)),
        CONSTRAINT CK_EiSeller_Mode CHECK (IssueMode BETWEEN 0 AND 3),
        CONSTRAINT CK_EiSeller_Environment CHECK (Environment IN (0, 1)),
        CONSTRAINT CK_EiSeller_Epoch CHECK (CredentialEpoch >= 0),
        CONSTRAINT CK_EiSeller_Product CHECK (
            DATALENGTH(Product) BETWEEN 1 AND 32 AND Product NOT LIKE '%[^A-Za-z0-9]%')
    );
END;

-- MIG 4.1 表 15-3 要求 F0401 讀取賣方地址；舊版列保留空值，待受控的賣方設定填入。
IF COL_LENGTH(N'einv.SellerProfile', N'Address') IS NULL
    ALTER TABLE einv.SellerProfile ADD Address nvarchar(100) NULL;

IF OBJECT_ID(N'einv.Invoice', N'U') IS NULL
BEGIN
    CREATE TABLE einv.Invoice (
        InvoiceId uniqueidentifier NOT NULL CONSTRAINT PK_EiInvoice PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        SourceKind nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        SourceId nvarchar(180) COLLATE Latin1_General_100_BIN2 NOT NULL,
        -- SQL 的字串比較會補右側空白；額外納入位元組長度才保留精確來源鍵。
        SourceKindByteLength AS DATALENGTH(SourceKind) PERSISTED,
        SourceIdByteLength AS DATALENGTH(SourceId) PERSISTED,
        ChannelOrderNo varchar(50) COLLATE Latin1_General_100_BIN2 NOT NULL,
        InvoiceNumber varchar(10) COLLATE Latin1_General_100_BIN2 NULL,
        RandomCode char(4) NULL,
        State tinyint NOT NULL,
        BuyerKind tinyint NOT NULL CONSTRAINT DF_EiInvoice_BuyerKind DEFAULT 0,
        BuyerName nvarchar(120) NULL,
        BuyerTaxId char(8) NULL,
        BuyerEmail nvarchar(254) NULL,
        CarrierChoice tinyint NOT NULL CONSTRAINT DF_EiInvoice_CarrierChoice DEFAULT 0,
        CarrierCode nvarchar(400) NULL,
        DonateCode varchar(7) NULL,
        PrintRequested bit NOT NULL CONSTRAINT DF_EiInvoice_Print DEFAULT 0,
        SalesAmount decimal(20,0) NOT NULL CONSTRAINT DF_EiInvoice_Sales DEFAULT 0,
        FreeTaxSalesAmount decimal(20,0) NOT NULL CONSTRAINT DF_EiInvoice_FreeTax DEFAULT 0,
        ZeroTaxSalesAmount decimal(20,0) NOT NULL CONSTRAINT DF_EiInvoice_ZeroTax DEFAULT 0,
        TaxAmount decimal(20,0) NOT NULL CONSTRAINT DF_EiInvoice_Tax DEFAULT 0,
        DiscountAmount decimal(20,0) NOT NULL CONSTRAINT DF_EiInvoice_Discount DEFAULT 0,
        TotalAmount decimal(20,0) NOT NULL,
        TaxType tinyint NOT NULL CONSTRAINT DF_EiInvoice_TaxType DEFAULT 1,
        TaxRate decimal(6,5) NOT NULL CONSTRAINT DF_EiInvoice_TaxRate DEFAULT 0,
        CreatedAtUtc datetimeoffset(3) NOT NULL,
        IssuedAtUtc datetimeoffset(3) NULL,
        DepositedAtUtc datetimeoffset(3) NULL,
        DepositDueAtUtc datetimeoffset(3) NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_EiInvoice_Seller FOREIGN KEY (SellerId) REFERENCES einv.SellerProfile(SellerId),
        CONSTRAINT UQ_EiInvoice_SellerId UNIQUE (SellerId, InvoiceId),
        CONSTRAINT UQ_EiInvoice_Source UNIQUE (
            SellerId, SourceKind, SourceId, SourceKindByteLength, SourceIdByteLength),
        CONSTRAINT UQ_EiInvoice_ChannelOrderNo UNIQUE (ChannelOrderNo),
        CONSTRAINT CK_EiInvoice_Source CHECK (DATALENGTH(SourceKind) > 0 AND DATALENGTH(SourceId) > 0),
        CONSTRAINT CK_EiInvoice_OrderNo CHECK (
            DATALENGTH(ChannelOrderNo) = LEN(ChannelOrderNo) AND LEN(ChannelOrderNo) BETWEEN 1 AND 50
            AND ChannelOrderNo NOT LIKE '%[^A-Za-z0-9]%'),
        CONSTRAINT CK_EiInvoice_State CHECK (State BETWEEN 0 AND 10),
        CONSTRAINT CK_EiInvoice_Nonnegative CHECK (SalesAmount >= 0 AND FreeTaxSalesAmount >= 0
            AND ZeroTaxSalesAmount >= 0 AND TaxAmount >= 0 AND DiscountAmount >= 0 AND TotalAmount >= 0)
    );
    CREATE UNIQUE INDEX UX_EiInvoice_SellerNumber ON einv.Invoice(SellerId, InvoiceNumber)
        WHERE InvoiceNumber IS NOT NULL;
    CREATE INDEX IX_EiInvoice_SellerCreated ON einv.Invoice(SellerId, CreatedAtUtc DESC, InvoiceId);
    CREATE INDEX IX_EiInvoice_SellerStateDue ON einv.Invoice(SellerId, State, DepositDueAtUtc);
END;

IF OBJECT_ID(N'einv.InvoiceLine', N'U') IS NULL
BEGIN
    CREATE TABLE einv.InvoiceLine (
        InvoiceId uniqueidentifier NOT NULL,
        Seq smallint NOT NULL,
        SellerId uniqueidentifier NOT NULL,
        Description nvarchar(500) NOT NULL,
        Quantity decimal(20,7) NOT NULL,
        Unit nvarchar(20) NULL,
        UnitPrice decimal(20,7) NOT NULL,
        Amount decimal(20,0) NOT NULL,
        TaxType tinyint NULL,
        CONSTRAINT PK_EiInvoiceLine PRIMARY KEY (InvoiceId, Seq),
        CONSTRAINT UQ_EiInvoiceLine_Seller UNIQUE (SellerId, InvoiceId, Seq),
        CONSTRAINT FK_EiInvoiceLine_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT CK_EiInvoiceLine_Seq CHECK (Seq BETWEEN 1 AND 9999)
    );
END;

IF OBJECT_ID(N'einv.Allowance', N'U') IS NULL
BEGIN
    CREATE TABLE einv.Allowance (
        AllowanceId uniqueidentifier NOT NULL CONSTRAINT PK_EiAllowance PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        InvoiceId uniqueidentifier NOT NULL,
        AllowanceNumber varchar(16) COLLATE Latin1_General_100_BIN2 NOT NULL,
        AllowanceType tinyint NOT NULL CONSTRAINT DF_EiAllowance_Type DEFAULT 2,
        State tinyint NOT NULL,
        TotalAmount decimal(20,0) NOT NULL,
        TaxAmount decimal(20,0) NOT NULL,
        ConsentAtUtc datetimeoffset(3) NOT NULL,
        ConsentChannel nvarchar(40) NOT NULL,
        ConsentReference nvarchar(160) NOT NULL,
        CreatedAtUtc datetimeoffset(3) NOT NULL,
        VoidedAtUtc datetimeoffset(3) NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_EiAllowance_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT UQ_EiAllowance_Seller UNIQUE (SellerId, AllowanceId),
        CONSTRAINT UQ_EiAllowance_SellerInvoice UNIQUE (SellerId, InvoiceId, AllowanceId),
        CONSTRAINT UQ_EiAllowance_Number UNIQUE (SellerId, AllowanceNumber),
        CONSTRAINT CK_EiAllowance_Type CHECK (AllowanceType = 2),
        CONSTRAINT CK_EiAllowance_Nonnegative CHECK (TotalAmount >= 0 AND TaxAmount >= 0)
    );
END;

IF OBJECT_ID(N'einv.InvoiceOperation', N'U') IS NULL
BEGIN
    CREATE TABLE einv.InvoiceOperation (
        OperationId uniqueidentifier NOT NULL CONSTRAINT PK_EiOperation PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        InvoiceId uniqueidentifier NOT NULL,
        AllowanceId uniqueidentifier NULL,
        Kind tinyint NOT NULL,
        KindSeq int NOT NULL,
        IdempotencyKey varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        CreatedAtUtc datetimeoffset(3) NOT NULL,
        LastOutcome tinyint NULL,
        CompletedAtUtc datetimeoffset(3) NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_EiOperation_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT FK_EiOperation_Allowance FOREIGN KEY (SellerId, InvoiceId, AllowanceId)
            REFERENCES einv.Allowance(SellerId, InvoiceId, AllowanceId),
        CONSTRAINT UQ_EiOperation_Seller UNIQUE (SellerId, OperationId),
        CONSTRAINT UQ_EiOperation_Kind UNIQUE (InvoiceId, Kind, KindSeq),
        CONSTRAINT UQ_EiOperation_Idempotency UNIQUE (IdempotencyKey),
        CONSTRAINT CK_EiOperation_Kind CHECK (Kind BETWEEN 0 AND 4 AND KindSeq >= 1)
    );
END;

IF OBJECT_ID(N'einv.InvoiceAttempt', N'U') IS NULL
BEGIN
    CREATE TABLE einv.InvoiceAttempt (
        AttemptId uniqueidentifier NOT NULL CONSTRAINT PK_EiAttempt PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        OperationId uniqueidentifier NOT NULL,
        AttemptNo int NOT NULL,
        Outcome tinyint NOT NULL,
        WasQuery bit NOT NULL,
        StatusText nvarchar(80) NULL,
        ResultCode nvarchar(40) NULL,
        SafeMessage nvarchar(512) NULL,
        EvidenceReference varchar(64) NULL,
        RecordedAtUtc datetimeoffset(3) NOT NULL,
        CONSTRAINT FK_EiAttempt_Operation FOREIGN KEY (SellerId, OperationId)
            REFERENCES einv.InvoiceOperation(SellerId, OperationId),
        CONSTRAINT UQ_EiAttempt_Number UNIQUE (SellerId, OperationId, AttemptNo),
        CONSTRAINT CK_EiAttempt_Outcome CHECK (Outcome BETWEEN 0 AND 3 AND AttemptNo >= 1)
    );
END;

IF OBJECT_ID(N'einv.Outbox', N'U') IS NULL
BEGIN
    CREATE TABLE einv.Outbox (
        OperationId uniqueidentifier NOT NULL CONSTRAINT PK_EiOutbox PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        CredentialEpoch bigint NOT NULL,
        NextAttemptAtUtc datetimeoffset(3) NOT NULL,
        LeaseOwner uniqueidentifier NULL,
        LeaseUntilUtc datetimeoffset(3) NULL,
        AttemptCount int NOT NULL CONSTRAINT DF_EiOutbox_Attempts DEFAULT 0,
        QueryRequired bit NOT NULL CONSTRAINT DF_EiOutbox_QueryRequired DEFAULT 0,
        CONSTRAINT FK_EiOutbox_Operation FOREIGN KEY (SellerId, OperationId)
            REFERENCES einv.InvoiceOperation(SellerId, OperationId),
        CONSTRAINT CK_EiOutbox_Lease CHECK ((LeaseOwner IS NULL AND LeaseUntilUtc IS NULL)
            OR (LeaseOwner IS NOT NULL AND LeaseUntilUtc IS NOT NULL)),
        CONSTRAINT CK_EiOutbox_Counters CHECK (AttemptCount >= 0 AND CredentialEpoch >= 0)
    );
    CREATE INDEX IX_EiOutbox_SellerDue ON einv.Outbox(SellerId, NextAttemptAtUtc, OperationId)
        INCLUDE (CredentialEpoch, LeaseUntilUtc);
END;

IF OBJECT_ID(N'einv.AllowanceLine', N'U') IS NULL
BEGIN
    CREATE TABLE einv.AllowanceLine (
        AllowanceId uniqueidentifier NOT NULL,
        Seq smallint NOT NULL,
        SellerId uniqueidentifier NOT NULL,
        InvoiceId uniqueidentifier NOT NULL,
        OriginalLineSeq smallint NOT NULL,
        Quantity decimal(20,7) NOT NULL,
        UnitPrice decimal(20,7) NOT NULL,
        Amount decimal(20,0) NOT NULL,
        TaxAmount decimal(20,0) NOT NULL,
        CONSTRAINT PK_EiAllowanceLine PRIMARY KEY (AllowanceId, Seq),
        CONSTRAINT FK_EiAllowanceLine_Allowance FOREIGN KEY (SellerId, InvoiceId, AllowanceId)
            REFERENCES einv.Allowance(SellerId, InvoiceId, AllowanceId),
        CONSTRAINT FK_EiAllowanceLine_Original FOREIGN KEY (SellerId, InvoiceId, OriginalLineSeq)
            REFERENCES einv.InvoiceLine(SellerId, InvoiceId, Seq),
        CONSTRAINT CK_EiAllowanceLine_Nonnegative CHECK (Seq BETWEEN 1 AND 9999
            AND Amount >= 0 AND TaxAmount >= 0)
    );
END;

IF OBJECT_ID(N'einv.TrackRange', N'U') IS NULL
BEGIN
    CREATE TABLE einv.TrackRange (
        TrackRangeId uniqueidentifier NOT NULL CONSTRAINT PK_EiTrack PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        YearMonth char(5) COLLATE Latin1_General_100_BIN2 NOT NULL,
        TrackPrefix char(2) COLLATE Latin1_General_100_BIN2 NOT NULL,
        BeginNo int NOT NULL,
        EndNo int NOT NULL,
        NextNo int NOT NULL,
        Environment tinyint NOT NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_EiTrack_Seller FOREIGN KEY (SellerId) REFERENCES einv.SellerProfile(SellerId),
        CONSTRAINT UQ_EiTrack_Seller UNIQUE (SellerId, TrackRangeId),
        CONSTRAINT UQ_EiTrack_Start UNIQUE (SellerId, YearMonth, TrackPrefix, BeginNo),
        CONSTRAINT CK_EiTrack_Numbers CHECK (BeginNo >= 0 AND EndNo BETWEEN BeginNo AND 99999999
            AND NextNo BETWEEN BeginNo AND EndNo + 1),
        CONSTRAINT CK_EiTrack_Environment CHECK (Environment IN (0, 1))
    );
END;

IF OBJECT_ID(N'einv.SkippedNumber', N'U') IS NULL
BEGIN
    CREATE TABLE einv.SkippedNumber (
        SellerId uniqueidentifier NOT NULL,
        TrackRangeId uniqueidentifier NOT NULL,
        Number int NOT NULL,
        InvoiceId uniqueidentifier NULL,
        RecordedAtUtc datetimeoffset(3) NOT NULL,
        CONSTRAINT PK_EiSkipped PRIMARY KEY (SellerId, TrackRangeId, Number),
        CONSTRAINT FK_EiSkipped_Range FOREIGN KEY (SellerId, TrackRangeId)
            REFERENCES einv.TrackRange(SellerId, TrackRangeId),
        CONSTRAINT FK_EiSkipped_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT CK_EiSkipped_Number CHECK (Number BETWEEN 0 AND 99999999)
    );
END;

IF OBJECT_ID(N'einv.ReconItem', N'U') IS NULL
BEGIN
    CREATE TABLE einv.ReconItem (
        ReconItemId uniqueidentifier NOT NULL CONSTRAINT PK_EiRecon PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        InvoiceId uniqueidentifier NULL,
        BusinessDate date NOT NULL,
        DifferenceKind tinyint NOT NULL,
        SourceReference varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
        ExpectedAmount decimal(20,0) NULL,
        ObservedAmount decimal(20,0) NULL,
        RecordedAtUtc datetimeoffset(3) NOT NULL,
        CONSTRAINT FK_EiRecon_Seller FOREIGN KEY (SellerId) REFERENCES einv.SellerProfile(SellerId),
        CONSTRAINT FK_EiRecon_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT UQ_EiRecon_Item UNIQUE (SellerId, BusinessDate, DifferenceKind, SourceReference)
    );
END;

IF OBJECT_ID(N'einv.AuditEvent', N'U') IS NULL
BEGIN
    CREATE TABLE einv.AuditEvent (
        EventId uniqueidentifier NOT NULL CONSTRAINT PK_EiAudit PRIMARY KEY,
        SellerId uniqueidentifier NOT NULL,
        InvoiceId uniqueidentifier NULL,
        EventKind varchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL,
        EvidenceReference varchar(64) NULL,
        OccurredAtUtc datetimeoffset(3) NOT NULL,
        CONSTRAINT FK_EiAudit_Seller FOREIGN KEY (SellerId) REFERENCES einv.SellerProfile(SellerId),
        CONSTRAINT FK_EiAudit_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId)
    );
    CREATE INDEX IX_EiAudit_Timeline ON einv.AuditEvent(SellerId, InvoiceId, OccurredAtUtc, EventId);
END;

IF OBJECT_ID(N'einv.BuyerPreference', N'U') IS NULL
BEGIN
    CREATE TABLE einv.BuyerPreference (
        SellerId uniqueidentifier NOT NULL,
        BuyerKey binary(32) NOT NULL,
        CarrierChoice tinyint NOT NULL,
        CarrierCode nvarchar(400) NULL,
        TaxId char(8) NULL,
        Email nvarchar(254) NULL,
        VerificationState tinyint NOT NULL,
        UpdatedAtUtc datetimeoffset(3) NOT NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT PK_EiBuyerPreference PRIMARY KEY (SellerId, BuyerKey),
        CONSTRAINT FK_EiBuyerPreference_Seller FOREIGN KEY (SellerId) REFERENCES einv.SellerProfile(SellerId)
    );
END;

IF OBJECT_ID(N'einv.AwardRecord', N'U') IS NULL
BEGIN
    CREATE TABLE einv.AwardRecord (
        SellerId uniqueidentifier NOT NULL,
        YearMonth char(5) COLLATE Latin1_General_100_BIN2 NOT NULL,
        InvoiceNumber varchar(10) COLLATE Latin1_General_100_BIN2 NOT NULL,
        InvoiceId uniqueidentifier NOT NULL,
        AwardListType char(1) COLLATE Latin1_General_100_BIN2 NOT NULL,
        CreatedAtUtc datetimeoffset(3) NOT NULL,
        CONSTRAINT PK_EiAward PRIMARY KEY (SellerId, YearMonth, InvoiceNumber),
        CONSTRAINT FK_EiAward_Invoice FOREIGN KEY (SellerId, InvoiceId)
            REFERENCES einv.Invoice(SellerId, InvoiceId),
        CONSTRAINT CK_EiAward_ListType CHECK (AwardListType IN ('A','Y','Z','X'))
    );
END;
