/*
檔案整體說明
目的與定位：只在 M1 驗收輪唯讀證明 T01 審核回覆的 D365 correlation 對應已驗簽 Webhook 的 SQL 原列。
主要功能與流程：開場先用同輪外窗的已部署平台設定核對及同一物理 SQL 連線讀回身分、DB、TCP 和去重表欄位。操作後只從已判定的 D365 發送列取事件鍵，以固定參數取回實際 Channel、事件鍵及接收時間；對外只交付同輪關聯雜湊。
使用邊界與維護：SQL 只證明共用 T01 的已驗簽事件，沒有租戶授權語意。租戶證明來自在已核身的 GoodShepherd2 測試組織查得、綁定同輪 c001、T01 的唯一已接受回覆；缺任一來源即拒絕。每次操作限十五秒，不使用連線池；讀者、命令與連線依序釋放。原始鍵、訊息和憑據不落檔；合成測試不得冒充實機。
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

    /// <summary>開場在實際驗證的同一連線編譯並執行零列查詢；同名檢視、缺表或無法讀取都不能放行。</summary>
    private const string ProbeWebhookSql = """
        IF OBJECT_ID(N'dbo.LineWebhookEvent', N'U') IS NULL
            THROW 51000, 'M1 webhook ledger table not available.', 1;
        SELECT TOP (0) ChannelId, WebhookEventId, ReceivedUtc FROM dbo.LineWebhookEvent;
        """;

    /// <summary>只接受外側核定維護程序在三鎖內讀回站台平台設定後交給同一子流程的本輪標記；非授權來源。</summary>
    internal static void RequirePlatformAdmission(Guid run, string? marker)
    {
        if (run == Guid.Empty || !string.Equals(marker, run.ToString("N"), StringComparison.Ordinal))
            throw new InvalidDataException("M1 phone requires the deployed webhook platform proof for this round.");
    }

    /// <summary>
    /// 在第一筆寫入及 QR 前確認部署站的同輪設定標記，以及 F12 設定實際抵達同一核定平台。
    /// 零列查詢只讀三個必要欄位；身分探測、命令及資料 reader 在本方法內依序排空。
    /// </summary>
    internal static async Task VerifyPlatformReadyAsync(IConfiguration settings, Guid run, Guid organization,
        string? marker, CancellationToken ct)
    {
        RequirePlatformAdmission(run, marker);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        await using var connection = await M1GoodButlerSqlPreflight.OpenShepherdVerifiedAsync(settings, organization, token)
            .ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = ProbeWebhookSql;
        command.CommandTimeout = 5;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, token).ConfigureAwait(false);
        await RequireEmptySchemaAsync(reader, token).ConfigureAwait(false);
    }

    /// <summary>確定實際 SQL reader 能查到核定欄位，無須為了前置檢查讀取任何已接收事件內容。</summary>
    internal static async Task RequireEmptySchemaAsync(DbDataReader reader, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reader.FieldCount != 3 ||
            reader.GetName(0) != "ChannelId" || reader.GetFieldType(0) != typeof(string) ||
            reader.GetName(1) != "WebhookEventId" || reader.GetFieldType(1) != typeof(string) ||
            reader.GetName(2) != "ReceivedUtc" || reader.GetFieldType(2) != typeof(DateTime) ||
            await reader.ReadAsync(ct).ConfigureAwait(false))
            throw new InvalidDataException("M1 webhook ledger read-only schema proof was refused.");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>查詢只讀實際資料列，限制在索引鍵與兩列，不查詢、複製或改變訊息本文。</summary>
    private const string ReadWebhookSql = """
        SELECT TOP (2) ChannelId, WebhookEventId, ReceivedUtc
          FROM dbo.LineWebhookEvent
         WHERE ChannelId = @channel AND WebhookEventId = @event
           AND ChannelId COLLATE Latin1_General_100_BIN2 = @channel
           AND WebhookEventId COLLATE Latin1_General_100_BIN2 = @event;
        """;

    /// <summary>只接受 D365 同輪身分的已接受回覆證明；SQL 事件列本身不是租戶身分，也不以裸事件鍵呼叫。</summary>
    internal static async Task<string> VerifyAsync(IConfiguration settings, Guid run, Guid organization, Guid c001,
        M1ShepherdApprovalRun.AcceptedReply reply, DateTimeOffset sentAt, DateTimeOffset observedAt, CancellationToken ct)
    {
        var correlation = reply.RequireCorrelation(run, organization, c001, Channel);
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
