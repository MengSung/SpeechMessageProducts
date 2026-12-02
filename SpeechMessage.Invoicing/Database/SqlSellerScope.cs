/*
檔案整體說明
目的與定位：集中 SQL 發票儲存的完整賣方範圍條件，避免持久賣方主鍵被錯當成授權證據。
主要功能與流程：以賣方 ID、精確產品、種類及租戶共同匹配可信賣方資料列。只綁定受限 ASCII 的產品，避免 SqlClient 參數的截斷或字碼轉換把錯誤識別變成合法識別。將尾端空白納入精確比較。
使用邊界與維護：本檔只提供固定 SQL 與單次命令的參數。命令、交易、連線由儲存層釋放，沒有會話、快取、金鑰或狀態跨越呼叫。LocalDB 測試用相同 SellerId 混入他租戶或產品，證明觀察不到發票和原操作。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>供發票 SQL 讀取及寫入驗證同一個完整賣方範圍。</summary>
internal static class SqlSellerScope
{
    /// <summary>由常數拼接到固定 SQL。呼叫端須另外用 SellerId 定位自己的資料列。</summary>
    internal const string Exists = """
        EXISTS (
            SELECT 1 FROM einv.SellerProfile s
            WHERE s.SellerId = @seller AND s.Product = @scopeProduct AND DATALENGTH(s.Product) = DATALENGTH(@scopeProduct)
                AND s.SellerKind = @scopeKind AND (s.TenantId = @scopeTenant OR (s.TenantId IS NULL AND @scopeTenant IS NULL))
        )
        """;

    /// <summary>將產品與身分參數綁到借入命令。無效產品綁 SQL NULL，WHERE 條件一律無法匹配。</summary>
    /// <param name="command">由當次 SQL 路徑唯一擁有的命令；可已經帶有與 scope 相同的賣方 ID。</param>
    /// <param name="scope">主機確認的完整賣方範圍，資料庫仍重新核對。</param>
    internal static void Bind(SqlCommand command, SellerScope scope)
    {
        if (!command.Parameters.Contains("@seller"))
        {
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = scope.SellerId;
        }

        var product = scope.Product;
        command.Parameters.Add("@scopeProduct", SqlDbType.VarChar, 32).Value =
            product is { Length: > 0 and <= 32 } && product.All(char.IsAscii) ? product : DBNull.Value;
        command.Parameters.Add("@scopeKind", SqlDbType.TinyInt).Value = (byte)scope.Kind;
        command.Parameters.Add("@scopeTenant", SqlDbType.UniqueIdentifier).Value = (object?)scope.TenantId ?? DBNull.Value;
    }
}
