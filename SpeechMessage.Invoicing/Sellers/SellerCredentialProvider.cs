/*
檔案整體說明
目的與定位：從部署給定的秘密來源借用單次送件金鑰，防止舊快照或其他賣方取得同次材料。
主要功能與流程：以完整賣方、環境、期望版次、參照及有效期限重新核對 SQL。在相同權威庫持有共享輪替鎖才讀取專屬秘密，成功時以一個租約交付材料。
使用邊界與維護：秘密來源由組合根提供，必須按賣方隔離，僅回傳當次讀取的專屬位元組。呼叫端不能將參照當作授權或自行延長租約。
當次租約唯一擁有金鑰緩衝、交易與連線。用完後先清零緩衝，再處置交易與連線；失敗或取消未交付時由提供者清理。借用時段應由通道的逾時與排空約束。LocalDB 驗證輪替、不同賣方、舊版次、取消及釋放邊界。
*/
using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>從部署專用 User Secrets 依完整權威鍵提供一次性的機密緩衝。</summary>
public interface ISellerSecretSource
{
    /// <summary>只允許指定賣方、版次及參照的秘密。成功取得的新位元組緩衝所有權移交給呼叫端。</summary>
    /// <param name="scope">鎖定期間從權威庫驗證的完整測試賣方。</param>
    /// <param name="epoch">目前權威設定的版次。</param>
    /// <param name="reference">新舊版次各自的受控秘密參照。</param>
    /// <returns>該次應用識別及可由呼叫端清零的獨占緩衝，或缺失時的空值。</returns>
    (string AppId, byte[] ApiKey)? Read(SellerScope scope, long epoch, string reference);
}

/// <summary>在平台賣方實際送件的有界時段持有共享輪替鎖，避免舊版材料在新版生效後送出。</summary>
/// <param name="connectionString">與輪替管理端及電子發票工作共用的權威庫。</param>
/// <param name="secrets">部署專用秘密來源，並非請求、快取或任意組態字典。</param>
/// <param name="timeProvider">主機時間來源，用於驗證目前秘密的有效期。</param>
public sealed class SellerCredentialProvider(string connectionString, ISellerSecretSource secrets, TimeProvider timeProvider)
    : ISellerCredentialProvider
{
    /// <summary>在共享鎖內重新驗證身分及金鑰版次，僅借出正在使用的有效材料。</summary>
    /// <param name="profile">當次送件從已驗證賣方取得的設定快照。</param>
    /// <param name="expectedEpoch">原派送工作持久化的金鑰版次。</param>
    /// <param name="cancellationToken">取消開啟或 SQL 檢查；未交付時提供者保證清理本次資源。</param>
    /// <returns>當次操作必須處置的租約，或空值。</returns>
    public async ValueTask<ISellerCredentialLease?> OpenAsync(SellerProfile profile, long expectedEpoch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredentialScope.IsPlatform(profile.Scope) || IssueModeHandler.TransmissionBlockReason(profile) is not null
            || profile.ChannelName is not { Length: > 0 and <= 40 }
            || expectedEpoch < 0 || profile.CredentialEpoch != expectedEpoch
            || !CredentialScope.IsSafeReference(profile.CredentialReference))
        {
            return null;
        }

        var connection = new SqlConnection(connectionString);
        SqlTransaction? transaction = null;
        byte[]? buffer = null;
        var transferred = false;
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (!await CredentialScope.TryLockAsync(connection, transaction, profile.Scope.SellerId,
                    exclusive: false, cancellationToken).ConfigureAwait(false)
                || !await MatchesAsync(connection, transaction, profile, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var material = secrets.Read(profile.Scope, expectedEpoch, profile.CredentialReference!);
            buffer = material?.ApiKey;
            cancellationToken.ThrowIfCancellationRequested();
            if (material is not { } valid || string.IsNullOrWhiteSpace(valid.AppId) || valid.AppId.Length > 256
                || buffer is not { Length: > 0 and <= 1024 })
            {
                return null;
            }

            var lease = new OwnedLease(valid.AppId, buffer, transaction, connection);
            transferred = true;
            return lease;
        }
        finally
        {
            if (!transferred)
            {
                if (buffer is not null)
                {
                    CryptographicOperations.ZeroMemory(buffer);
                }

                try
                {
                    if (transaction is not null)
                    {
                        await transaction.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>在共享鎖內比對原賣方設定、傳輸授權及到期，不從已過期的呼叫端快照取得權限。</summary>
    private async Task<bool> MatchesAsync(SqlConnection connection, SqlTransaction transaction, SellerProfile profile,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 10;
        command.CommandText = """
            SELECT 1 FROM einv.SellerProfile
            WHERE SellerId = @seller AND Product = @product AND SellerKind = 0 AND TenantId IS NULL
                AND Environment = 0 AND IssueMode = 0 AND TransmissionEnabled = 1
                AND CredentialEpoch = @epoch AND ChannelName = @channel
                AND DATALENGTH(ChannelName) = DATALENGTH(@channel)
                AND CredentialRef COLLATE Latin1_General_100_BIN2 = @reference
                AND DATALENGTH(CredentialRef) = DATALENGTH(@reference)
                AND (CredentialExpiresAtUtc IS NULL OR CredentialExpiresAtUtc > @now);
            """;
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = profile.Scope.SellerId;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = profile.Scope.Product;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = profile.CredentialEpoch;
        command.Parameters.Add("@channel", SqlDbType.VarChar, 40).Value = profile.ChannelName;
        command.Parameters.Add("@reference", SqlDbType.NVarChar, 160).Value = profile.CredentialReference;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = timeProvider.GetUtcNow();
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }

    /// <summary>唯一擁有可清除的位元組、輪替鎖及連線，呼叫端須先結束傳輸才可釋放。</summary>
    private sealed class OwnedLease(string appId, byte[] key, SqlTransaction transaction, SqlConnection connection)
        : ISellerCredentialLease
    {
        private string? _appId = appId;
        private byte[]? _key = key;

        /// <summary>供本次送件借用的應用識別，釋放後無值。</summary>
        public string? AppId => _appId;

        /// <summary>供本次送件借用的密鑰，不可在租約外保留。釋放時同一緩衝會清零。</summary>
        public ReadOnlyMemory<byte> ApiKey => _key;

        /// <summary>只由首次呼叫者清除材料，依序釋放持鎖交易與連線。</summary>
        public void Dispose()
        {
            var buffer = Interlocked.Exchange(ref _key, null);
            if (buffer is null)
            {
                return;
            }

            CryptographicOperations.ZeroMemory(buffer);
            _appId = null;
            try
            {
                transaction.Dispose();
            }
            finally
            {
                connection.Dispose();
            }
        }
    }
}
