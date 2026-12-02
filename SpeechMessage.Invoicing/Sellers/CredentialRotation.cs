/*
檔案整體說明
目的與定位：輪替電子發票單一測試賣方的秘密參照；讓設定版次與待派工作在同一筆 SQL 交易更新。
主要功能與流程：依已驗證賣方與預期版次取得每賣方的交易型獨占鎖。活躍工作仍存在時拒絕；其餘工作更新版次與過期租約，原操作鍵、查詢標記及嘗試時程保留。
使用邊界與維護：部署管理端先驗證賣方及新參照可用性，傳入的值只允許受控參照名稱。SQL 不接觸金鑰值，也不從 API 請求取得授權。
每次輪替擁有連線、命令與交易，提交或回滾後依序釋放。秘密借用端在整次傳輸持有相同資源的共享鎖；不同賣方相互獨立。LocalDB 測試應驗證衝突、取消、更新原子性及資源回到基線。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>只為已授權的測試賣方輪替秘密參照與持久化派送版次。</summary>
/// <param name="connectionString">組合根提供的電子發票資料庫，與派送工作及秘密提供者使用同一權威庫。</param>
/// <param name="timeProvider">主機的時間來源，用於租約及新秘密到期核對。</param>
public sealed class CredentialRotation(string connectionString, TimeProvider timeProvider)
{
    /// <summary>輪替成功時回傳新版本。仍有送件、版次不符或賣方已變時回傳空值，可由呼叫端重讀後重試。</summary>
    /// <param name="scope">已由管理端驗證的完整賣方範圍，限平台測試賣方。</param>
    /// <param name="expectedEpoch">當次修改前檢視到的秘密版次。</param>
    /// <param name="newReference">準備完成的新秘密參照，須與現有參照不同。</param>
    /// <param name="expiresAtUtc">新秘密的 UTC 到期時間，無提供時為空。</param>
    /// <param name="cancellationToken">取消當次 SQL；若提交結果不確定，先重讀版次再決定是否重試。</param>
    /// <returns>由已提交資料所確定的新版本，或不存在／衝突時的空值。</returns>
    public async Task<long?> RotateAsync(SellerScope scope, long expectedEpoch, string newReference,
        DateTimeOffset? expiresAtUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredentialScope.IsPlatform(scope) || expectedEpoch < 0 || expectedEpoch == long.MaxValue
            || !CredentialScope.IsSafeReference(newReference))
        {
            return null;
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await CredentialScope.TryLockAsync(connection, transaction, scope.SellerId, exclusive: true,
                cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        if (expiresAtUtc is not null && expiresAtUtc <= now)
        {
            return null;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 10;
        command.CommandText = """
            SET XACT_ABORT ON;

            IF NOT EXISTS (
                SELECT 1 FROM einv.SellerProfile
                WHERE SellerId = @seller AND Product = @product AND SellerKind = 0
                    AND TenantId IS NULL AND Environment = 0 AND CredentialEpoch = @epoch
            ) OR EXISTS (
                SELECT 1 FROM einv.Outbox WITH (UPDLOCK, HOLDLOCK)
                WHERE SellerId = @seller AND LeaseUntilUtc > @now
            )
            BEGIN
                SELECT CAST(NULL AS bigint);
                RETURN;
            END;

            UPDATE einv.SellerProfile SET CredentialEpoch = @nextEpoch,
                CredentialRef = @reference, CredentialExpiresAtUtc = @expires
            WHERE SellerId = @seller AND Product = @product AND SellerKind = 0 AND TenantId IS NULL
                AND Environment = 0 AND CredentialEpoch = @epoch
                AND (CredentialRef IS NULL OR CredentialRef COLLATE Latin1_General_100_BIN2 <> @reference);

            IF @@ROWCOUNT <> 1
            BEGIN
                SELECT CAST(NULL AS bigint);
                RETURN;
            END;

            UPDATE einv.Outbox SET CredentialEpoch = @nextEpoch, LeaseOwner = NULL, LeaseUntilUtc = NULL
            WHERE SellerId = @seller AND CredentialEpoch <= @epoch;

            SELECT @nextEpoch;
            """;
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = scope.SellerId;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = scope.Product;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = expectedEpoch;
        command.Parameters.Add("@nextEpoch", SqlDbType.BigInt).Value = expectedEpoch + 1;
        command.Parameters.Add("@reference", SqlDbType.NVarChar, 160).Value = newReference;
        command.Parameters.Add("@expires", SqlDbType.DateTimeOffset).Value = (object?)expiresAtUtc?.ToUniversalTime() ?? DBNull.Value;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long epoch)
        {
            return null;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return epoch;
    }
}

/// <summary>輪替與單次憑證借用共同使用的賣方隔離及資料庫鎖。</summary>
internal static class CredentialScope
{
    /// <summary>只接納伺服器提供且型態相符的測試平台賣方識別，環境在 SQL 另行核對。</summary>
    internal static bool IsPlatform(SellerScope scope) =>
        scope.SellerId != Guid.Empty && scope.Kind == SellerKind.Platform
        && SellerResolver.IsValid(new InvoicingCaller(scope.Product, scope.Kind, scope.TenantId));

    /// <summary>只接受不可替換設定路徑或創造空白歧義的秘密參照名稱。</summary>
    internal static bool IsSafeReference(string? reference) =>
        reference is { Length: > 0 and <= 160 }
        && reference.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    /// <summary>向本次已開啟的交易借用單一賣方的應用鎖。逾時回負值，連線與交易仍由呼叫端釋放。</summary>
    internal static async Task<bool> TryLockAsync(SqlConnection connection, SqlTransaction transaction,
        Guid sellerId, bool exclusive, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 6;
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode=@mode,
                @LockOwner=N'Transaction', @LockTimeout=2500;
            SELECT @result;
            """;
        command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = "einv.Credential." + sellerId.ToString("N");
        command.Parameters.Add("@mode", SqlDbType.NVarChar, 32).Value = exclusive ? "Exclusive" : "Shared";
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is int result && result >= 0;
    }
}
