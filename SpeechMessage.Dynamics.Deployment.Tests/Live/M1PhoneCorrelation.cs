/*
檔案整體說明
目的與定位：只在 M1 驗收輪唯讀證明 T01 審核回覆的 D365 correlation 對應已驗簽 Webhook 的 SQL 原列。
主要功能與流程：從已驗回覆取出事件鍵，沿用同一核定平台的連線與身分查證，再以固定參數讀出實際 Channel、事件鍵及接收時間；只回傳同輪證明的雜湊。
使用邊界與維護：固定 GoodShepherd2 測試組織及 T01；不能拿純前綴、查詢參數或其他產品憑據作證。操作限十五秒，不使用連線池；讀者、命令與連線由本操作依序釋放。原始鍵、訊息和憑據不落檔；合成讀者測試不得冒充實機。
*/
using System;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Hosting.Observability;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>從獨立的兩個資料來源建立同一真實 Webhook 與已接受發送的證明。</summary>
internal static class M1PhoneCorrelation
{
    private const string Channel = "2012804957";

    /// <summary>查詢只讀實際資料列，限制在索引鍵與兩列，不查詢、複製或改變訊息本文。</summary>
    private const string ReadWebhookSql = """
        SELECT TOP (2) ChannelId, WebhookEventId, ReceivedUtc
          FROM dbo.LineWebhookEvent
         WHERE ChannelId = @channel AND WebhookEventId = @event
           AND ChannelId COLLATE Latin1_General_100_BIN2 = @channel
           AND WebhookEventId COLLATE Latin1_General_100_BIN2 = @event;
        """;

    /// <summary>透過原核定連線同時驗證身分與事件，僅將已匹配 correlation 的雜湊交給本回合收據。</summary>
    internal static async Task<string> VerifyAsync(IConfiguration settings, Guid organization, string correlation,
        DateTimeOffset sentAt, DateTimeOffset observedAt, CancellationToken ct)
    {
        var eventKey = RequireEventKey(correlation);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        await using var connection = await M1GoodButlerSqlPreflight.OpenShepherdVerifiedAsync(settings, organization, token)
            .ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = ReadWebhookSql;
        command.CommandTimeout = 5;
        command.Parameters.Add(new SqlParameter("@channel", SqlDbType.VarChar, 20) { Value = Channel });
        command.Parameters.Add(new SqlParameter("@event", SqlDbType.VarChar, 64) { Value = eventKey });
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, token).ConfigureAwait(false);
        await RequireEventAsync(reader, correlation, sentAt, observedAt, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(correlation)));
    }

    /// <summary>從唯一實際 SQL 列重算 correlation，並要求核定頻道及本輪送卡到首次讀回之間的 UTC 時間。</summary>
    internal static async Task RequireEventAsync(DbDataReader reader, string correlation,
        DateTimeOffset sentAt, DateTimeOffset observedAt, CancellationToken ct)
    {
        _ = RequireEventKey(correlation);
        if (sentAt >= observedAt || observedAt - sentAt > TimeSpan.FromMinutes(32) || reader.FieldCount != 3 ||
            !await reader.ReadAsync(ct).ConfigureAwait(false) ||
            reader.GetValue(0) is not string channel || channel != Channel ||
            reader.GetValue(1) is not string eventKey || eventKey != correlation[3..] ||
            reader.GetValue(2) is not DateTime received) throw Rejected();
        var receivedAt = new DateTimeOffset(DateTime.SpecifyKind(received, DateTimeKind.Utc));
        if (receivedAt < sentAt || receivedAt > observedAt || await reader.ReadAsync(ct).ConfigureAwait(false))
            throw Rejected();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>只借用產品共通的事件鍵字元規則，拒絕從任意查詢值衍生關聯。</summary>
    private static string RequireEventKey(string correlation)
    {
        if (correlation is not { Length: >= 4 and <= 67 } || !correlation.StartsWith("wh-", StringComparison.Ordinal))
            throw Rejected();
        var eventKey = correlation[3..];
        try { if (CorrelationIds.ForWebhook(eventKey) == correlation) return eventKey; }
        catch (ArgumentException) { }
        throw Rejected();
    }

    /// <summary>固定診斷，不回顯任何 LINE 事件鍵或資料庫回應。</summary>
    private static InvalidDataException Rejected() => new("M1 could not match the approval reply to its signed webhook event.");
}
