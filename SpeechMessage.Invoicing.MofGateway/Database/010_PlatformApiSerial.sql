/*
 * 檔案整體說明
 * 目的與定位：建立 API 1.8 專用的 SQL 序號權威表，讓同一應用重啟後仍延續已用序號。
 * 主要功能與流程：若尚未部署則建立 einv schema 與序號表；以應用身分雜湊作主鍵，
 * 檢查已配置值必須在一至十位數最大值之間。配置與提交由 SqlPlatformApiSerialStore 負責。
 * 使用邊界與維護：依已核定的測試應用配置於唯一權威庫部署；無明文帳號、金鑰、賣方或查詢輸入。
 * 由資料庫部署者擁有連線及遷移流程，腳本重複執行不覆蓋現有進度。用 LocalDB 證明並行與重啟不重用。
 */
IF SCHEMA_ID(N'einv') IS NULL
    EXEC (N'CREATE SCHEMA einv');
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'PlatformApiSerial' AND schema_id = SCHEMA_ID(N'einv'))
BEGIN
    CREATE TABLE einv.PlatformApiSerial
    (
        AppIdHash binary(32) NOT NULL,
        LastSerial bigint NOT NULL,
        CONSTRAINT PK_PlatformApiSerial PRIMARY KEY (AppIdHash),
        CONSTRAINT CK_PlatformApiSerial_Range CHECK (LastSerial BETWEEN 1 AND 9999999999)
    );
END;
