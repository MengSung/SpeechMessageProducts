/*
檔案整體說明
目的與定位：F11 測試站每日 Channel 健康排程的固定 SQL 讀回，由平台唯讀命令在同一個已驗雙 SID 及資料庫的連線中呼叫，核對實際寫入 Hangfire 1.8.25 的週期定義。
主要功能與流程：只用固定產品工作鍵推導 Hash 與 Set 索引鍵，三個內部常值以 Unicode SQL literal 宣告在固定 batch 內，不傳送用戶端 SQL 參數，以避開目前觀察到的 Strict TDS 8.0 RPC 失敗路徑。以 SQL UTC 時鐘核對下一個精確台北 03:00、Cron、時區、有效主 ledger、Hangfire 排程成員及分數；週期工作只接受固定 dispatcher 方法、工作鍵、空 payload，執行參數中的 scope 與 generation 必須和持久化 ledger 一致。輸出只有證明位元。上游相容序列化可能是 ISO UTC 或 Unix 毫秒，兩種都以同一預期時刻做精確位元組比對。
使用邊界與維護：只讀測試平台固定 schema 的鍵，不投影工作 payload、組織 GUID、狀態例外或帳號。SQL batch 只宣告三個程式固定值並執行一個 SELECT 讀取兩個索引，讀鎖只存續到查詢結束；查詢五秒，外層命令總限十五秒，取消或故障皆交外層診斷。借用外層已驗連線與 token，本檔只建立單次 awaited SqlCommand 並交 ReadAsync 唯一釋放，完成或失敗立即 Dispose。無背景工作、重試、快取或額外連線。
驗證方式：命令的合成測試驗完整位元才發布、拒絕不符身分與測試範圍；固定 SQL 可用隔離合成表驗缺項與壞資料，VM 讀回才是部署註冊證據。此讀回驗註冊及下次觸發時刻，實際執行和停機排空由其他驗收負責。
*/
using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>唯讀證明固定測試站排程的持久化定義，與 Hangfire 寫入器及工作執行器分開。</summary>
internal static class PlatformSqlDailySchedule
{
    internal const string CommandName = "platform-sql-verify-daily-schedule";
    internal const string JobKey = "GoodShepherd2:channel-health:daily";
    internal const int CompleteProof = 63;

    /// <summary>
    /// 以呼叫端借入的 SQL 連線建立本次唯讀排程命令。只把由固定 JobKey 衍生的 ASCII 常值安全嵌入 SQL batch，
    /// 避免建立 TDS RPC；呼叫端取得命令後即成為唯一 Dispose 擁有者。
    /// </summary>
    /// <param name="connection">已開啟且由外層驗證測試組織、SID、資料庫與憑證釘選的連線；本方法不擁有或關閉它。</param>
    /// <returns>固定文字命令，包含五秒逾時且不含任何用戶端 SqlParameter。</returns>
    internal static SqlCommand CreateCommand(SqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var ledger = "schedule:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JobKey)));
        var recurring = "recurring-job:" + ledger;
        var commandText =
            "DECLARE @jobKey nvarchar(100) = " + ToSqlUnicodeLiteral(JobKey) + ";" + Environment.NewLine +
            "DECLARE @ledger nvarchar(100) = " + ToSqlUnicodeLiteral(ledger) + ";" + Environment.NewLine +
            "DECLARE @recurring nvarchar(100) = " + ToSqlUnicodeLiteral(recurring) + ";" + Environment.NewLine +
            Query;

        var command = connection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = commandText;
        return command;
    }

    /// <summary>只接受固定 ASCII key 字元後加 N 前綴，確保 SQL batch 常值不會被轉成任意語法或丟失 Unicode 型別。</summary>
    private static string ToSqlUnicodeLiteral(string value)
    {
        if (value.Length is 0 or > 100)
            throw new InvalidOperationException("Platform SQL key literal was outside its fixed length boundary.");

        foreach (var character in value)
        {
            var allowed = (character >= 'A' && character <= 'Z') ||
                (character >= 'a' && character <= 'z') ||
                (character >= '0' && character <= '9') ||
                character is ':' or '-' or '_';
            if (!allowed)
                throw new InvalidOperationException("Platform SQL key literal contained an unsupported character.");
        }

        return "N'" + value + "'";
    }

    /// <summary>借用已證明身分與資料庫的連線。附加 8 為應用 ledger、16 為週期 Hash、32 為可執行 Set；原低三位為同連線身分證明。</summary>
    internal static async Task<int> ReadAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection);
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is int flags ? flags : throw new InvalidOperationException("Platform SQL daily schedule proof returned an invalid scalar.");
    }

    // Equals 的原欄位條件可用索引，額外的位元組檢查讓忽略大小寫或尾端空白的 DB 定序不能接受錯鍵。
    // Hangfire 1.8 支援長欄名及短欄名兩種持久化格式。無效 JSON 在進入 JSON 函式前轉成 NULL。
    // 候選參數和發布後 ledger 必須一致，避免工作已寫入但中途失敗沒有發布的候選被判成功。
    private const string Query = """
        DECLARE @utcNow datetime2(7) = SYSUTCDATETIME();
        DECLARE @nextUtc datetime2(7) = DATEADD(hour, 19, CONVERT(datetime2(7), CONVERT(date, @utcNow)));
        IF @nextUtc <= @utcNow SET @nextUtc = DATEADD(day, 1, @nextUtc);
        DECLARE @dispatcher nvarchar(120) =
            N'SpeechMessage.Scheduling.Hangfire.ScheduledJobDispatcher, SpeechMessage.Scheduling';
        DECLARE @epoch datetime2(7) = '1970-01-01T00:00:00';
        DECLARE @iso nvarchar(28) = CONVERT(nvarchar(10), @nextUtc, 126) + N'T19:00:00.0000000Z';
        DECLARE @unixMs nvarchar(20) = CONVERT(nvarchar(20), DATEDIFF_BIG(millisecond, @epoch, @nextUtc));

        SELECT 7
            + CASE WHEN (
                SELECT COUNT(*) FROM [scheduler_goodshepherd2].[Hash] WITH (HOLDLOCK)
                WHERE [Key] = @ledger AND CONVERT(varbinary(200), [Key]) = CONVERT(varbinary(200), @ledger)
                  AND [ExpireAt] IS NULL
                  AND [Field] IN (N'key', N'kind', N'state')
                  AND CASE CONVERT(varbinary(80), [Field])
                        WHEN CONVERT(varbinary(80), N'key') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) = CONVERT(varbinary(200), @jobKey) THEN 1 END
                        WHEN CONVERT(varbinary(80), N'kind') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) = CONVERT(varbinary(20), N'recurring') THEN 1 END
                        WHEN CONVERT(varbinary(80), N'state') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) IN (
                                CONVERT(varbinary(20), N'Pending'), CONVERT(varbinary(20), N'Running'),
                                CONVERT(varbinary(20), N'Completed'), CONVERT(varbinary(20), N'Skipped'),
                                CONVERT(varbinary(20), N'Uncertain'), CONVERT(varbinary(20), N'Failed'),
                                CONVERT(varbinary(20), N'Retryable')) THEN 1 END
                      END = 1
              ) = 3 THEN 8 ELSE 0 END
            + CASE WHEN (
                SELECT COUNT(*) FROM [scheduler_goodshepherd2].[Hash] WITH (HOLDLOCK)
                CROSS APPLY (VALUES (CASE WHEN [Field] = N'Job' AND DATALENGTH([Value]) <= 16384
                    AND ISJSON([Value]) = 1 THEN [Value] END)) AS safe([Document])
                CROSS APPLY (VALUES (
                    COALESCE(JSON_VALUE(safe.[Document], '$.Type'), JSON_VALUE(safe.[Document], '$.t')),
                    COALESCE(JSON_VALUE(safe.[Document], '$.Method'), JSON_VALUE(safe.[Document], '$.m')),
                    COALESCE(JSON_VALUE(safe.[Document], '$.Arguments'), JSON_QUERY(safe.[Document], '$.a')),
                    COALESCE(JSON_VALUE(safe.[Document], '$.ParameterTypes'), JSON_QUERY(safe.[Document], '$.p'))
                )) AS job([TypeName], [MethodName], [Arguments], [ParameterTypes])
                CROSS APPLY (VALUES (
                    CASE WHEN ISJSON(job.[Arguments]) = 1 THEN job.[Arguments] END,
                    CASE WHEN ISJSON(job.[ParameterTypes]) = 1 THEN job.[ParameterTypes] END
                )) AS invocation([Arguments], [ParameterTypes])
                WHERE [Key] = @recurring AND CONVERT(varbinary(200), [Key]) = CONVERT(varbinary(200), @recurring)
                  AND [ExpireAt] IS NULL
                  AND [Field] IN (N'Cron', N'TimeZoneId', N'NextExecution', N'Job')
                  AND CASE CONVERT(varbinary(80), [Field])
                        WHEN CONVERT(varbinary(80), N'Cron') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) = CONVERT(varbinary(20), N'0 3 * * *') THEN 1 END
                        WHEN CONVERT(varbinary(80), N'TimeZoneId') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) IN (
                                CONVERT(varbinary(40), N'Asia/Taipei'), CONVERT(varbinary(40), N'Taipei Standard Time')) THEN 1 END
                        WHEN CONVERT(varbinary(80), N'NextExecution') THEN
                            CASE WHEN CONVERT(varbinary(max), [Value]) IN (
                                CONVERT(varbinary(56), @iso), CONVERT(varbinary(40), @unixMs)) THEN 1 END
                        WHEN CONVERT(varbinary(80), N'Job') THEN
                            CASE WHEN (CONVERT(varbinary(max), job.[TypeName]) = CONVERT(varbinary(240), @dispatcher)
                                OR job.[TypeName] COLLATE Latin1_General_100_BIN2 LIKE @dispatcher + N', Version=%')
                              AND CONVERT(varbinary(max), job.[MethodName]) = CONVERT(varbinary(24), N'ExecuteAsync')
                              AND JSON_VALUE(invocation.[ParameterTypes], '$[5]') IS NOT NULL
                              AND CONVERT(varbinary(max), JSON_VALUE(invocation.[Arguments], '$[0]')) =
                                  CONVERT(varbinary(max), N'{"Product":"GoodShepherd2","Name":"channel-health","BusinessKey":"daily"}')
                              AND CONVERT(varbinary(max), JSON_VALUE(invocation.[Arguments], '$[3]')) = CONVERT(varbinary(8), N'"{}"')
                              AND EXISTS (
                                  SELECT 1 FROM [scheduler_goodshepherd2].[Hash] AS binding WITH (HOLDLOCK)
                                  WHERE binding.[Key] = @ledger AND binding.[Field] = N'generation'
                                    AND CONVERT(varbinary(200), binding.[Key]) = CONVERT(varbinary(200), @ledger)
                                    AND CONVERT(varbinary(80), binding.[Field]) = CONVERT(varbinary(20), N'generation')
                                    AND DATALENGTH(binding.[Value]) = 64 AND binding.[ExpireAt] IS NULL
                                    AND CONVERT(varbinary(max), N'"' + binding.[Value] + N'"') =
                                        CONVERT(varbinary(max), JSON_VALUE(invocation.[Arguments], '$[2]'))
                              )
                              AND EXISTS (
                                  SELECT 1 FROM [scheduler_goodshepherd2].[Hash] AS binding WITH (HOLDLOCK)
                                  WHERE binding.[Key] = @ledger AND binding.[Field] = N'scope'
                                    AND CONVERT(varbinary(200), binding.[Key]) = CONVERT(varbinary(200), @ledger)
                                    AND CONVERT(varbinary(80), binding.[Field]) = CONVERT(varbinary(10), N'scope')
                                    AND binding.[ExpireAt] IS NULL
                                    AND CONVERT(varbinary(max), binding.[Value]) =
                                        CONVERT(varbinary(max), JSON_VALUE(invocation.[Arguments], '$[1]'))
                              ) THEN 1 END
                      END = 1
              ) = 4 AND NOT EXISTS (
                SELECT 1 FROM [scheduler_goodshepherd2].[Hash] WITH (HOLDLOCK)
                WHERE [Key] = @recurring AND [Field] = N'Error' AND DATALENGTH([Value]) > 0
              ) THEN 16 ELSE 0 END
            + CASE WHEN EXISTS (
                SELECT 1 FROM [scheduler_goodshepherd2].[Set] WITH (HOLDLOCK)
                WHERE [Key] = N'recurring-jobs' AND [Value] = @ledger AND [ExpireAt] IS NULL
                  AND CONVERT(varbinary(200), [Key]) = CONVERT(varbinary(200), N'recurring-jobs')
                  AND CONVERT(varbinary(512), [Value]) = CONVERT(varbinary(512), @ledger)
                  AND [Score] = DATEDIFF_BIG(second, @epoch, @nextUtc)
              ) THEN 32 ELSE 0 END;
        """;
}
