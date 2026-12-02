/*
檔案整體說明
目的與定位：依 SQL 權威賣方設定解析呼叫方與傳輸時的賣方邊界，供發票意圖及工作者使用。
主要功能與流程：以固定 SQL 參數限制產品、賣方類型、租戶及可用時的賣方 ID；只有恰好一筆且設定完整時回傳不可變快照。
使用邊界與維護：連線只由可信組合根設定。資料庫保存秘密參照，這個儲存不解密、記錄或長期保留賣方資料，查詢亦不視原始輸入為身分。
每次查詢唯一擁有自己的連線、命令和讀取器，全部依序釋放。傳遞呼叫端取消並限制命令時間；資料庫 I/O 失敗由呼叫端共用告警處理。
LocalDB 測試須證明產品、類型、租戶與賣方 GUID 任一不同時都無法讀取其他賣方。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>從電子發票核心的隔離資料庫讀取每次操作所需的賣方設定。</summary>
/// <param name="connectionString">由可信部署配置的 SQL 連線；不可來自呼叫請求或 Session。</param>
public sealed class SqlSellerProfileStore(string connectionString) : ISellerProfileStore
{
    private const string SelectProfile = """
        SELECT TOP (2) SellerId, TaxId, DisplayName, ChannelName, IssueMode, Environment,
            CredentialEpoch, TransmissionEnabled, CredentialRef, CredentialExpiresAtUtc, Address
        FROM einv.SellerProfile
        WHERE Product = @product AND SellerKind = @kind
            AND (TenantId = @tenantId OR (TenantId IS NULL AND @tenantId IS NULL))
        """;

    /// <summary>從已驗證產品、賣方類型及租戶查詢唯一設定，欠缺身分時不執行 SQL。</summary>
    /// <param name="caller">主機驗證過的產品及租戶身分。</param>
    /// <param name="cancellationToken">取消本次連線及讀取。</param>
    /// <returns>經隔離核對的設定，或空值。</returns>
    public Task<SellerProfile?> FindAsync(InvoicingCaller caller, CancellationToken cancellationToken) =>
        ReadAsync(caller, null, cancellationToken);

    /// <summary>依已解析範圍重新確認設定，包含賣方 ID 時絕不退回呼叫端範圍搜尋。</summary>
    /// <param name="scope">伺服器先前解析的完整賣方範圍。</param>
    /// <param name="cancellationToken">取消本次連線及讀取。</param>
    /// <returns>符合完整範圍的最新設定，或空值。</returns>
    public Task<SellerProfile?> FindByScopeAsync(SellerScope scope, CancellationToken cancellationToken) =>
        ReadAsync(new InvoicingCaller(scope.Product, scope.Kind, scope.TenantId), scope.SellerId, cancellationToken);

    /// <summary>將查詢、驗證及釋放限制在一次操作，避免跨賣方重用結果或讀取器。</summary>
    /// <param name="caller">已驗證的產品、賣方類型及租戶。</param>
    /// <param name="sellerId">重讀時需要比對的完整賣方 ID。</param>
    /// <param name="cancellationToken">控制開啟連線、查詢與讀取。</param>
    /// <returns>資料與隔離完整時回傳，否則空值。</returns>
    private async Task<SellerProfile?> ReadAsync(InvoicingCaller caller, Guid? sellerId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SellerResolver.IsValid(caller) || sellerId == Guid.Empty)
        {
            return null;
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sellerId.HasValue ? SelectProfile + " AND SellerId = @sellerId;" : SelectProfile + ";";
        command.CommandTimeout = 10;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = caller.Product;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)caller.Kind;
        command.Parameters.Add("@tenantId", SqlDbType.UniqueIdentifier).Value = (object?)caller.TenantId ?? DBNull.Value;
        if (sellerId.HasValue)
        {
            command.Parameters.Add("@sellerId", SqlDbType.UniqueIdentifier).Value = sellerId.Value;
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var scope = new SellerScope(reader.GetGuid(0), caller.Product, caller.Kind, caller.TenantId);
        var mode = (IssueMode)reader.GetByte(4);
        var environment = (InvoicingEnvironment)reader.GetByte(5);
        var epoch = reader.GetInt64(6);
        var transmissionEnabled = reader.GetBoolean(7);
        if (scope.SellerId == Guid.Empty || !Enum.IsDefined(mode) || !Enum.IsDefined(environment)
            || epoch < 0 || (scope.Kind == SellerKind.Tenant && transmissionEnabled))
        {
            return null;
        }

        var profile = new SellerProfile(
            scope, reader.GetString(1), reader.GetString(2), reader.GetString(3), mode, environment, epoch,
            transmissionEnabled, reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9))
        {
            Address = reader.IsDBNull(10) ? null : reader.GetString(10)
        };
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? null : profile;
    }
}
