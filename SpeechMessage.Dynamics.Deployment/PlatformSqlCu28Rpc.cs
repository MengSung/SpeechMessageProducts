/*
檔案整體說明
目的與定位：D365 維護後的方案內唯讀 SQL 診斷，只在部署 CLI 已證明核定測試資料庫與 AppPool 原始／有效登入後，確認執行中的 CU28 可使用真正的參數化 RPC。
主要功能與流程：借用同一條已驗身分且使用 Strict、公鑰釘選與 TCP 的連線，先以固定旗標確認 D365APP01 預設執行個體、GoodShepherd2Platform 和精確版本，再以 SqlParameter 傳送單次 Unicode 挑戰。從伺服器同時讀回原值、SQL 型別與宣告最大位元組數，三者都正確才算通過。
使用邊界與維護：不接受 SQL、版本、主機、資料庫、路徑、身分或查詢值的外部輸入；不讀使用者資料、不寫入、不重試。連線由 CLI 唯一擁有，本檔只借到返回為止；兩個命令逐次非同步釋放，各五秒且共同受外層取消期限約束。不保留租戶、查詢文字值、例外內容或背景工作。
驗證方式：離線測試檢查固定實例／版本旗標和正確的 SqlParameter 形狀，灌入錯值、錯旗標與取消，禁止未通過即發布；真正 TLS/RPC 結果須在核定主機安排行程另行驗證。
*/
using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>只供固定 CU28 維護驗收，不能取代排程讀回、資料庫遷移或一般 SQL 主機探測。</summary>
internal static class PlatformSqlCu28Rpc
{
    /// <summary>只從部署 CLI 的核定測試組織與同一 AppPool 路徑進入，沒有可選版本或連線名稱。</summary>
    internal const string CommandName = "platform-sql-verify-cu28-rpc";

    /// <summary>比對同連線上執行中的引擎版本；安裝檔或登錄版本不能代替此查詢。</summary>
    internal const string EngineVersion = "16.0.4325.4";

    /// <summary>既有身分三旗標加上本命令的同實例版本及 RPC 證明，單獨任一部分不能發布成功。</summary>
    internal const int CompleteProof = 15;

    /// <summary>固定檢查 DB、預設執行個體及實際版本；只回布林整數而不輸出未核定的主機或版本。</summary>
    internal const string TargetQuery = "SELECT CASE WHEN DB_NAME() = N'GoodShepherd2Platform'" +
        " AND CONVERT(nvarchar(128), SERVERPROPERTY('MachineName')) = N'D365APP01'" +
        " AND SERVERPROPERTY('InstanceName') IS NULL" +
        " AND CONVERT(nvarchar(64), SERVERPROPERTY('ProductVersion')) = N'" + EngineVersion + "' THEN 1 ELSE 0 END;";

    /// <summary>
    /// 在呼叫者持有的同一連線上驗證引擎與參數；兩次故障都保留原始例外，不嘗試其他協定或伺服器。
    /// 呼叫者須先核對身分三旗標並維持租約與連線，直到本方法已完整 await。
    /// </summary>
    /// <param name="connection">已驗 AppPool 與平台資料庫的 Strict TCP 連線；本檔不接管 Dispose。</param>
    /// <param name="cancellationToken">外層命令的有界取消 token；不建立背景工作或第二管理連線。</param>
    internal static async Task<int> ReadAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using (var target = connection.CreateCommand())
        {
            target.CommandTimeout = 5;
            target.CommandText = TargetQuery;
            if (await target.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
                throw new InvalidOperationException("Platform SQL CU28 target proof was incomplete.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var challenge = "strict-rpc-驗證-" + Guid.NewGuid().ToString("N");
        await using var command = CreateChallengeCommand(challenge);
        command.Connection = connection;
        await using var proof = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, cancellationToken).ConfigureAwait(false);
        if (proof.FieldCount != 3 ||
            !await proof.ReadAsync(cancellationToken).ConfigureAwait(false) ||
            !MatchesChallenge(proof.GetValue(0), proof.GetValue(1), proof.GetValue(2), challenge) ||
            await proof.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Platform SQL CU28 parameter proof did not match.");
        cancellationToken.ThrowIfCancellationRequested();
        return CompleteProof;
    }

    /// <summary>
    /// 建立固定文字命令，在已驗連線上使用 SqlClient 的 NVARCHAR RPC，
    /// 不用 DECLARE 或字串內插在伺服器批次內模擬參數。回傳命令由呼叫端唯一擁有及 Dispose。
    /// </summary>
    /// <param name="challenge">同一次診斷產生的短期合成文字，不來自命令列、組態或租戶資料。</param>
    internal static SqlCommand CreateChallengeCommand(string challenge)
    {
        var command = new SqlCommand("""
            SELECT @proof,
              CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY(CONVERT(sql_variant, @proof), 'BaseType')),
              CONVERT(int, SQL_VARIANT_PROPERTY(CONVERT(sql_variant, @proof), 'MaxLength'));
            """) { CommandTimeout = 5 };
        command.Parameters.Add(new SqlParameter("@proof", SqlDbType.NVarChar, 128) { Value = challenge });
        return command;
    }

    /// <summary>固定比對 SQL 宣告型別、128 個 UTF-16 碼元的 256 位元組容量及 Unicode 原值；不容許寬鬆轉型或記錄錯誤值。</summary>
    internal static bool MatchesChallenge(object? result, object? sqlType, object? maxBytes, string challenge) =>
        sqlType is "nvarchar" && maxBytes is 256 &&
        result is string value && string.Equals(value, challenge, StringComparison.Ordinal);
}
