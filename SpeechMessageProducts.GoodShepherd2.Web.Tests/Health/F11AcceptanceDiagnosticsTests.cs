/*
檔案整體說明
目的與定位：驗證 F11 測試站一次性取證不會變成一般日誌或產品資料出口。
主要功能與流程：核對預設未開、錯主機／環境／集區的拒絕；用合成 scope 與固定事件讀回唯一工作編號和四項停機計數。
使用邊界與維護：檔案只出現在單案系統暫存目錄，不連 D365、SQL 或 LINE；每案自行 Dispose logger owner、Meter 與資料夾，測試不代表網站實機通過。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Health;

/// <summary>保護測試站診斷的開關、來源限制與停止後取證，使用完全合成依賴。</summary>
public sealed class F11AcceptanceDiagnosticsTests
{
    /// <summary>沒有開關時描述子不存在；不因主機已註冊 HostingMeters 就建立磁碟與 logger owner。</summary>
    [Fact]
    public void DefaultDisabled_DoesNotRegisterOwner()
    {
        var builder = WebApplication.CreateBuilder();
        try
        {
            F11AcceptanceDiagnostics.AddIfEnabled(builder);
            Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(F11AcceptanceDiagnostics));
        }
        finally { ((IDisposable)builder.Configuration).Dispose(); }
    }

    /// <summary>即使路徑看似有效，正式環境、其他 VM 及其他 IIS 集區一律無法使用測試診斷。</summary>
    [Theory]
    [InlineData("Development", "D365APP01", "IIS APPPOOL\\GoodShepherd2Test", true)]
    [InlineData("Production", "D365APP01", "IIS APPPOOL\\GoodShepherd2Test", false)]
    [InlineData("Development", "D365OTHER", "IIS APPPOOL\\GoodShepherd2Test", false)]
    [InlineData("Development", "D365APP01", "IIS APPPOOL\\Other", false)]
    public void EnvironmentIsLimited(string environment, string host, string identity, bool accepted) =>
        Assert.Equal(accepted, F11AcceptanceDiagnostics.ApprovedHost(environment, host, identity,
            @"C:\inetpub\GoodShepherd2Test\releases\20261201T030000Z-aabbccddeeff00112233445566778899"));

    /// <summary>合成其他 scope／事件及實際計數租約；只保存核定工作的固定終態，停止後數值全零。</summary>
    [Fact]
    public async Task RecordsOnlyFixedJobThenPostStopCounters()
    {
        using var root = new TemporaryProofRoot();
        var file = Path.Combine(root.Path, "proof");
        using var meters = new HostingMeters();
        using var owner = new F11AcceptanceDiagnostics(file, meters);
        using var factory = LoggerFactory.Create(logging => logging.AddProvider(owner));
        var publisher = factory.CreateLogger("SpeechMessage.Scheduling.Hangfire.ScheduledJobDispatcher");
        var logger = factory.CreateLogger(F11AcceptanceDiagnostics.Category);
        var ignored = factory.CreateLogger("Fake.Other");
        var emit = LoggerMessage.Define(LogLevel.Information, F11AcceptanceDiagnostics.Completed, "Do not retain this message");
        var unrelated = new Dictionary<string, object> { ["CorrelationId"] = "private-user-value" };
        using (publisher.BeginScope(unrelated))
            emit(logger, null);
        var valid = new Dictionary<string, object> { ["CorrelationId"] = "job-GoodShepherd2:channel-health:daily-123" };
        using (publisher.BeginScope(valid))
        using (meters.TrackSchedulerJob())
        {
            emit(ignored, null);
            emit(logger, null);
        }
        await owner.StoppedAsync(CancellationToken.None);
        await owner.StoppedAsync(CancellationToken.None);
        owner.Dispose();
        var records = File.ReadAllLines(file);
        Assert.Equal(2, records.Length);
        using var completed = JsonDocument.Parse(records[0]);
        Assert.Equal("job-GoodShepherd2:channel-health:daily-123", completed.RootElement.GetProperty("CorrelationId").GetString());
        Assert.Equal("123", completed.RootElement.GetProperty("ExecutionNumber").GetString());
        using var stopped = JsonDocument.Parse(records[1]);
        Assert.Equal(0L, stopped.RootElement.GetProperty("Counters").GetProperty("SchedulerJobsRunning").GetInt64());
        Assert.All(stopped.RootElement.GetProperty("Counters").EnumerateObject(), field => Assert.Equal(0L, field.Value.GetInt64()));
        Assert.DoesNotContain(records, row => row.Contains("retain", StringComparison.Ordinal) || row.Contains("private", StringComparison.Ordinal));
    }

    /// <summary>持有本案專用的系統暫存資料夾，測試先關 writer 再刪除，其他測試的收據路徑不相交。</summary>
    private sealed class TemporaryProofRoot : IDisposable
    {
        /// <summary>系統建立的單案唯一目錄，不從使用者資料或部署取得。</summary>
        internal string Path { get; } = Directory.CreateTempSubdirectory("F11-acceptance-").FullName;

        /// <summary>只移除本案寫入的小型合成收據與目錄。</summary>
        public void Dispose()
        {
            File.Delete(System.IO.Path.Combine(Path, "proof"));
            Directory.Delete(Path);
        }
    }
}
