/*
檔案整體說明
目的與定位：在共通電子發票 SQL schema 的 einv.BuyerPreference 表中保存買受人偏好，實作核心 IBuyerPreferenceStore。
主要功能與流程：每次呼叫均新建一條可信組態提供的 SQL 連線，在賣方與 32-byte HMAC BuyerKey 上開短交易，以 UPDLOCK/HOLDLOCK 的原子更新或插入保存欄位，再提交；使用參數化命令，絕不把值拼入 SQL 或診斷字串。
使用邊界與維護：賣方及 HMAC 鍵由服務基於伺服器授權與秘密 key provider 提供；本檔不把 reference 當授權、不持有任何跨請求資料或連線。輸入之載具、統編、信箱只在單次操作和 SQL 執行期間存在，不寫日誌；取消、逾時或 SQL 失敗時 await using 依序釋放命令、交易與連線，未提交交易由 Dispose 回滾。LocalDB 測試驗證實際欄位、原子覆寫及連線排空。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>以每次短生命週期 SQL 連線原子儲存同賣方買受人偏好。</summary>
/// <param name="connectionString">由可信組合根設定的目標資料庫連線字串。</param>
public sealed class SqlBuyerPreferenceStore(string connectionString) : IBuyerPreferenceStore
{
    /// <summary>以賣方及 32-byte HMAC 鍵精確讀取一筆快照；讀取器、命令與連線皆由本次呼叫釋放。</summary>
    /// <param name="sellerId">服務傳入的伺服器已驗證賣方 ID。</param>
    /// <param name="buyerKey">服務導出的 opaque 買受人定位鍵。</param>
    /// <param name="cancellationToken">取消單次 SQL 查詢，並確定性釋放所有借用資源。</param>
    /// <returns>同賣方的完整持久快照；沒有相符列時回傳空值。</returns>
    public async Task<BuyerPreference?> FindAsync(Guid sellerId, ReadOnlyMemory<byte> buyerKey,
        CancellationToken cancellationToken)
    {
        if (sellerId == Guid.Empty || buyerKey.Length != 32)
        {
            throw new ArgumentException("Buyer preference lookup requires a seller and a 32-byte key.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var buyerKeyBytes = buyerKey.ToArray();
        try
        {
            await using var command = new SqlCommand(
            """
            SELECT SellerId, BuyerKey, CarrierChoice, CarrierCode, TaxId, Email, VerificationState, UpdatedAtUtc
            FROM einv.BuyerPreference
            WHERE SellerId = @seller AND BuyerKey = @buyerKey;
            """, connection) { CommandTimeout = 8 };
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = sellerId;
            command.Parameters.Add("@buyerKey", SqlDbType.Binary, 32).Value = buyerKeyBytes;
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new BuyerPreference(reader.GetGuid(0),
                System.Collections.Immutable.ImmutableArray.CreateRange((byte[])reader.GetValue(1)),
                (CarrierChoice)reader.GetByte(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                (BuyerPreferenceVerificationState)reader.GetByte(6), reader.GetDateTimeOffset(7));
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(buyerKeyBytes);
        }
    }

    /// <summary>
    /// 原子建立或覆寫同一賣方 HMAC 鍵的偏好。序列化鎖只在短交易內取得，不跨平台 HTTP 呼叫持有。
    /// </summary>
    /// <param name="sellerId">由服務傳入的伺服器已驗證賣方 ID。</param>
    /// <param name="preference">與 sellerId 相符且含完整欄位的持久候選。</param>
    /// <param name="cancellationToken">取消連線、交易或命令；所有本方法擁有的資源仍會釋放。</param>
    public async Task SaveAsync(Guid sellerId, BuyerPreference preference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preference);
        if (sellerId == Guid.Empty || preference.SellerId != sellerId || preference.BuyerKey.IsDefaultOrEmpty ||
            preference.BuyerKey.Length != 32)
        {
            throw new ArgumentException("Buyer preference persistence requires a matching seller and a 32-byte key.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
        var buyerKeyBytes = preference.BuyerKey.ToArray();
        try
        {
            await using var command = new SqlCommand(
            """
            SET XACT_ABORT ON;
            IF EXISTS (SELECT 1 FROM einv.BuyerPreference WITH (UPDLOCK, HOLDLOCK)
                       WHERE SellerId = @seller AND BuyerKey = @buyerKey)
            BEGIN
                UPDATE einv.BuyerPreference
                SET CarrierChoice = @choice, CarrierCode = @carrierCode, TaxId = @taxId,
                    Email = @email, VerificationState = @verification, UpdatedAtUtc = @updated
                WHERE SellerId = @seller AND BuyerKey = @buyerKey;
            END
            ELSE
            BEGIN
                INSERT einv.BuyerPreference
                    (SellerId, BuyerKey, CarrierChoice, CarrierCode, TaxId, Email, VerificationState, UpdatedAtUtc)
                VALUES
                    (@seller, @buyerKey, @choice, @carrierCode, @taxId, @email, @verification, @updated);
            END;
            """, connection, transaction) { CommandTimeout = 8 };
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = sellerId;
            command.Parameters.Add("@buyerKey", SqlDbType.Binary, 32).Value = buyerKeyBytes;
            command.Parameters.Add("@choice", SqlDbType.TinyInt).Value = (byte)preference.Choice;
            command.Parameters.Add("@carrierCode", SqlDbType.NVarChar, 400).Value =
                (object?)preference.CarrierCode ?? DBNull.Value;
            command.Parameters.Add("@taxId", SqlDbType.Char, 8).Value = (object?)preference.TaxId ?? DBNull.Value;
            command.Parameters.Add("@email", SqlDbType.NVarChar, 254).Value = (object?)preference.Email ?? DBNull.Value;
            command.Parameters.Add("@verification", SqlDbType.TinyInt).Value = (byte)preference.VerificationState;
            command.Parameters.Add("@updated", SqlDbType.DateTimeOffset).Value = preference.UpdatedAtUtc;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(buyerKeyBytes);
        }
    }
}
