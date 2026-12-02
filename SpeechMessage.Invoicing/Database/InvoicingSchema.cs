/*
檔案整體說明
目的與定位：應用程式或測試夾具選定 SQL 資料庫後，套用電子發票核心的內嵌核心、告警及調整結構。
主要功能與流程：依次完整讀取版本化資源，由呼叫端提供已開啟的 SQL 連線；在本方法擁有的交易內取得資料庫範圍的結構鎖，再執行固定腳本。成功才提交，重套時由腳本檢查既有結構。
使用邊界與維護：擁有連線的呼叫端負責選擇授權資料庫、建立、停止及釋放連線，並保證本方法執行中未並用。本方法只在當次持有交易、命令與資源串流，取消或逾時結束時先釋放命令、再由未提交交易的 Dispose 回滾並解鎖。沒有 Session、賣方資料查詢、供應商傳輸或跨操作快取。LocalDB 測試核對重套、同時套用與失敗時無部分結構。
*/
using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Invoicing.Database;

/// <summary>
/// 在呼叫端明確指定的 SQL 資料庫套用核心結構，重套與併行初始化以資料庫鎖同步。
/// 遷移管理應在應用程式開始接收送件工作前執行。
/// </summary>
public static class InvoicingSchema
{
    /// <summary>受建置管理的核心結構資源，不接受使用者輸入 SQL 或資源路徑。</summary>
    private const string CoreScript = "SpeechMessage.Invoicing.Database.001_InvoicingCore.sql";

    /// <summary>後續的索引及通知欄位升級，在同一結構交易內套用。</summary>
    private const string AlertScript = "SpeechMessage.Invoicing.Database.002_InvoicingAlerts.sql";

    /// <summary>調整單的重傳階段保留，在同一資料庫結構交易中部署。</summary>
    private const string ReversalScript = "SpeechMessage.Invoicing.Database.003_InvoicingAdjustments.sql";

    /// <summary>
    /// 套用固定內嵌批次，不接受 GO 或互動指令。只在當次擁有串流、交易與命令，
    /// 呼叫端擁有的連線於回傳後可再使用。若收到未確認的提交結果，由部署端重新檢查結構。
    /// </summary>
    /// <param name="connection">已開啟且由受信任的組合根選定、在當次專用的 SQL 連線。</param>
    /// <param name="cancellationToken">通知串流、鎖定及命令的取消權杖；交易釋放不依賴呼叫端成功。</param>
    public static async Task ApplyAsync(SqlConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("Invoicing schema requires an opened database connection.");
        }

        var core = await ReadScriptAsync(CoreScript, cancellationToken).ConfigureAwait(false);
        var alerts = await ReadScriptAsync(AlertScript, cancellationToken).ConfigureAwait(false);
        var adjustments = await ReadScriptAsync(ReversalScript, cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 30;
        command.CommandText =
            """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = N'SpeechMessage.Invoicing.Schema',
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = 20000;
            IF @result < 0
                THROW 51000, 'Could not acquire the invoicing schema lock.', 1;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        command.CommandText = core;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = alerts;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = adjustments;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>以嚴格 UTF-8 讀入建置資源，失敗時先關閉輸入再讓例外傳到部署入口。</summary>
    /// <param name="resource">編譯時指定的穩定資源名稱。</param>
    /// <param name="cancellationToken">當次部署作業的取消權杖。</param>
    /// <returns>可直接執行的版本化 SQL 批次，不含連線或部署設定。</returns>
    private static async Task<string> ReadScriptAsync(string resource, CancellationToken cancellationToken)
    {
        await using var stream = typeof(InvoicingSchema).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("The embedded invoicing schema is missing.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
}
