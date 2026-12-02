/*
 * 檔案整體說明
 * 目的與定位：依 API 1.8 壹之八為每個測試應用帳號提供跨程序、跨重啟的原子序號。
 * 主要功能與流程：以 AppID 的 SHA-256 位元組索引，並在資料庫交易鎖定同一應用的配置序列，
 * 讀取現值、建立或遞增紀錄，確認提交成功後才把固定十位數值交給單次呼叫。
 * 使用邊界與維護：此表不承載任何賣方、金鑰或請求資料，應用資料庫因此必須是該 AppID 的唯一配置權威。
 * SQL、鎖、指令及交易均有界且由本次呼叫釋放；取消或失敗丟棄結果，取消提交造成缺號亦不可重新使用舊號。
 * 在 LocalDB 做並行、重啟、分區與達上限案例，部署須先安裝 010 腳本。
 */
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>一次性租用持久化序號；不快取或回收任何已配置的值。</summary>
internal interface IPlatformApiSerialStore
{
    /// <summary>依應用程式身分提交並取得下一個序號；失敗不向呼叫端交付數值。</summary>
    Task<string> NextAsync(string appId, CancellationToken cancellationToken);
}

/// <summary>在部署指定的單一 SQL 權威庫配置序號；每次使用短租約，跨應用鎖互相隔離。</summary>
internal sealed class SqlPlatformApiSerialStore : IPlatformApiSerialStore
{
    private readonly string _connectionString;

    /// <summary>在固定部署設定解析配置權威庫，停用透明連線重試並限制建立連線所需時間。</summary>
    internal SqlPlatformApiSerialStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            ConnectRetryCount = 0,
            Enlist = false,
        };
        if (builder.ConnectTimeout == 0 || builder.ConnectTimeout > 10)
        {
            builder.ConnectTimeout = 10;
        }

        _connectionString = builder.ConnectionString;
    }

    /// <summary>每個 AppID 的交易鎖從讀取序號維持至提交或回滾；取消不把未確認的序號交回呼叫端。</summary>
    public async Task<string> NextAsync(string appId, CancellationToken cancellationToken)
    {
        try
        {
            return await AllocateAsync(appId, cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException error) when (cancellationToken.IsCancellationRequested)
        {
            // SqlClient 在 SQL 指令取消時也可能回傳 SqlException；外層仍須用原呼叫端 token 分類。
            throw new OperationCanceledException("財政部查詢序號配置已取消。", error, cancellationToken);
        }
    }

    /// <summary>此方法擁有連線和交易；任何失敗先完成釋放，再交給上層判定取消或查詢未知。</summary>
    private async Task<string> AllocateAsync(string appId, CancellationToken cancellationToken)
    {
        var identity = SHA256.HashData(Encoding.UTF8.GetBytes(appId));
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 10;
        command.CommandText = """
            SET XACT_ABORT ON;
            DECLARE @lockStatus int;
            EXEC @lockStatus = sys.sp_getapplock
                @Resource = @resource, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @lockStatus < 0
                THROW 51000, 'Platform serial lock unavailable.', 1;

            DECLARE @last bigint;
            SELECT @last = LastSerial FROM einv.PlatformApiSerial WHERE AppIdHash = @appIdHash;
            IF @last IS NULL
            BEGIN
                INSERT einv.PlatformApiSerial (AppIdHash, LastSerial) VALUES (@appIdHash, 1);
                SET @last = 1;
            END
            ELSE
            BEGIN
                IF @last >= 9999999999
                    THROW 51001, 'Platform serial range exhausted.', 1;
                SET @last += 1;
                UPDATE einv.PlatformApiSerial SET LastSerial = @last WHERE AppIdHash = @appIdHash;
            END
            SELECT @last;
            """;
        command.Parameters.Add("@appIdHash", SqlDbType.Binary, 32).Value = identity;
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 96).Value =
            "einv.PlatformApiSerial." + Convert.ToHexString(identity);
        var value = (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new DataException("財政部查詢序號配置未回傳。"));
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return value.ToString("D10", CultureInfo.InvariantCulture);
    }
}
