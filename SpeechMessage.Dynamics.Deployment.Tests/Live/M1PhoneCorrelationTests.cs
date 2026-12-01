/*
檔案整體說明
目的與定位：測試 F11 手機 postback 與正式發送紀錄的跨資料源關聯。
主要功能與流程：建記憶體的 SQL 結果替身，覆蓋開場前平台同輪證明、去重表欄位，以及缺列、重複、錯頻道、錯事件及過期資料；只接受當輪精確匹配的已驗簽事件。
使用邊界與維護：固定合成識別及時間，沒有外部連線或秘密。資料表與讀者由單案擁有並釋放。此離線結果不能代替手機或實機核對。
*/
using System;
using System.Data;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護正式 T01 回覆關聯不被另一事件、另一頻道或歷史列冒充。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneCorrelationTests
{
    /// <summary>不能把缺漏、另一輪或非標準表示的外窗平台查證當作本輪開場證明。</summary>
    [Theory]
    [InlineData("match")]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("noncanonical")]
    public void PlatformAdmissionRequiresCurrentWindow(string shape)
    {
        var run = Guid.Parse("a42c1ece-13cf-490d-ac1b-60b3d30b4a76");
        var marker = shape switch
        {
            "match" => run.ToString("N"),
            "foreign" => Guid.NewGuid().ToString("N"),
            "noncanonical" => run.ToString("N").ToUpperInvariant(),
            _ => null
        };
        if (shape == "match") M1PhoneCorrelation.RequirePlatformAdmission(run, marker);
        else Assert.Throws<InvalidDataException>(() => M1PhoneCorrelation.RequirePlatformAdmission(run, marker));
    }

    /// <summary>即使同名資料表存在，也拒絕少欄、型別錯誤、意外資料列或晚到取消，避免耗用手機窗口。</summary>
    [Theory]
    [InlineData("empty-typed")]
    [InlineData("wrong-name")]
    [InlineData("wrong-type")]
    [InlineData("unexpected-row")]
    [InlineData("cancel")]
    public async Task WebhookSchemaProbeRequiresOnlyExpectedColumns(string shape)
    {
        using var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
        table.Columns.Add("ChannelId", typeof(string));
        table.Columns.Add(shape == "wrong-name" ? "EventId" : "WebhookEventId", typeof(string));
        table.Columns.Add("ReceivedUtc", shape == "wrong-type" ? typeof(string) : typeof(DateTime));
        if (shape == "unexpected-row") table.Rows.Add("2012804957", "Event_1", new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc));
        using var reader = table.CreateDataReader();
        using var cancellation = new CancellationTokenSource();
        if (shape == "cancel")
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M1PhoneCorrelation.RequireEmptySchemaAsync(reader, cancellation.Token));
        }
        else if (shape == "empty-typed") await M1PhoneCorrelation.RequireEmptySchemaAsync(reader, cancellation.Token);
        else await Assert.ThrowsAsync<InvalidDataException>(() => M1PhoneCorrelation.RequireEmptySchemaAsync(reader, cancellation.Token));
    }

    /// <summary>比較 SQL 回傳的權威欄位，而非把呼叫端查詢參數當成證據。</summary>
    [Theory]
    [InlineData("matched", true)]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("wrong-channel", false)]
    [InlineData("wrong-case", false)]
    [InlineData("prefix-only", false)]
    [InlineData("too-old", false)]
    [InlineData("future", false)]
    public async Task OnlyExactAuthoritativeEventProvesReply(string shape, bool accepted)
    {
        var start = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);
        var end = start.AddMinutes(1);
        using var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
        table.Columns.Add("ChannelId", typeof(string));
        table.Columns.Add("WebhookEventId", typeof(string));
        table.Columns.Add("ReceivedUtc", typeof(DateTime));
        if (shape != "missing") table.Rows.Add(
            shape == "wrong-channel" ? "2012804966" : "2012804957",
            shape == "wrong-case" ? "evenT_1" : shape == "prefix-only" ? "Event_10" : "Event_1",
            (shape == "too-old" ? start.AddSeconds(-1) : shape == "future" ? end.AddSeconds(1) : start.AddSeconds(1)).UtcDateTime);
        if (shape == "duplicate") table.Rows.Add("2012804957", "Event_1", start.UtcDateTime);
        using var reader = table.CreateDataReader();
        if (accepted)
            await M1PhoneCorrelation.RequireEventAsync(reader, "wh-Event_1", start, end, CancellationToken.None);
        else
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                M1PhoneCorrelation.RequireEventAsync(reader, "wh-Event_1", start, end, CancellationToken.None));
    }
}
