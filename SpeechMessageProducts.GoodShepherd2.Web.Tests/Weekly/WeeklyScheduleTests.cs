/*
檔案整體說明
目的與定位：驗證 G2-2 使用 F4 建立真正的單教會排程命令時的固定部署及週鍵契約。
主要功能與流程：用固定時鐘、合成雙教會名冊及錄下純值的 F4 替身執行真正的
WeeklyScheduleJob。重送應產生同鍵，重複、跨組織及不完整部署須零交付。
另組合真正的 WeeklyHosting，確認未登錄完整權威來源時不啟用出席轉接、週報提交與排程。
使用邊界與維護：合成時鐘與名冊各測試獨有，等待所有工作返回。測試不建立 SQL、
Hangfire 主機、D365、網路或真實收件人。測試釋放組合根和 DI scope，不啟動主機。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護正式週鍵、教會獨立的 F4 JobKey 及不完整名冊不得部分交付。</summary>
public sealed class WeeklyScheduleTests
{
    /// <summary>以兩間測試教會及同一週的重送模擬 F4 重試，命令和各自的正式作用域必須穩定。</summary>
    [Fact]
    public async Task Weekly_SchedulerReusesOfficialPerChurchKeys()
    {
        var fixture = new Fixture();
        var primary = fixture.Scope;
        var secondary = new WeeklyScope(primary.OrganizationId, Guid.NewGuid());
        fixture.Churches = [primary, secondary];
        await fixture.Job.ExecuteAsync(fixture.JobScope, "{}", CancellationToken.None);
        await fixture.Job.ExecuteAsync(fixture.JobScope, "{}", CancellationToken.None);
        Assert.Equal(4, fixture.Requests.Count);
        Assert.Equal(fixture.Requests[0], fixture.Requests[2]);
        Assert.Equal(fixture.Requests[1], fixture.Requests[3]);
        Assert.NotEqual(fixture.Requests[0].Key, fixture.Requests[1].Key);
        Assert.Equal($"{primary.ChurchId:N}_20261206", fixture.Requests[0].Key.BusinessKey);
        Assert.Equal(primary.ChurchId, fixture.Requests[0].Scope.TenantId);
        Assert.Equal(secondary.ChurchId, fixture.Requests[1].Scope.TenantId);
        Assert.Equal("\"20261206\"", fixture.Requests[0].Payload);
    }

    /// <summary>第二筆名冊跨組織或重複，正確的第一筆也不能部分發出排程。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Weekly_InvalidTenantDirectory_NeverSchedules(bool duplicate)
    {
        var fixture = new Fixture();
        fixture.Churches = [fixture.Scope, duplicate ? fixture.Scope : fixture.Scope with { OrganizationId = Guid.NewGuid() }];
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(fixture.JobScope, "{}", CancellationToken.None));
        Assert.Empty(fixture.Requests);
    }

    /// <summary>其他產品或部署的背景操作一律在讀取正式名冊前拒絕。</summary>
    [Fact]
    public async Task Weekly_ForeignScheduledScope_NeverReadsDirectory()
    {
        var fixture = new Fixture();
        var foreign = fixture.JobScope with { OrganizationId = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(foreign, "{}", CancellationToken.None));
        Assert.Equal(0, fixture.Reads);
        Assert.Empty(fixture.Requests);
    }

    /// <summary>兩個未具名的權威服務都可解析時才啟用轉接。缺任一個或只提供具名對照均保持關閉。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task Weekly_HostRequiresBothAttendanceAndHistoricalAuthority(bool reader, bool mapping, bool keyed)
    {
        var fixture = new Fixture();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Scheduling:OrganizationId"] = fixture.Scope.OrganizationId.ToString("D");
        builder.Configuration["Channels:OrganizationId"] = fixture.Scope.OrganizationId.ToString("D");
        builder.Services.AddSingleton<IJobScheduler>(fixture);
        builder.Services.AddSingleton<IWeeklyTenantDirectory>(fixture);
        builder.Services.AddSingleton<IChurchClock>(new ChurchClock(fixture));
        builder.Services.AddSingleton(Mock.Of<IPastoralTreeReader>());
        builder.Services.AddSingleton(Mock.Of<IWeeklyReportStore>());
        builder.Services.AddSingleton(Mock.Of<IWeeklySnapshotStore>());
        builder.Services.AddSingleton(Mock.Of<IWeeklyAreaDirectory>());
        builder.Services.AddSingleton(Mock.Of<IWeeklyAreaReportSender>());

        if (reader) builder.Services.AddScoped(_ => Mock.Of<IAttendanceQuery>());
        if (mapping && keyed)
            builder.Services.AddKeyedScoped("signed-authority", (_, _) => Mock.Of<IWeeklyAttendanceListMappingSource>());
        if (mapping && !keyed)
            builder.Services.AddScoped(_ => Mock.Of<IWeeklyAttendanceListMappingSource>());
        WeeklyHosting.Add(builder);

        await using var host = builder.Build();
        await using var first = host.Services.CreateAsyncScope();
        await using var second = host.Services.CreateAsyncScope();
        var adapter = first.ServiceProvider.GetService<IWeeklyAttendanceQuery>();
        if (reader && mapping && !keyed)
        {
            Assert.IsType<WeeklyAttendanceQueryAdapter>(adapter);
            Assert.NotSame(adapter, second.ServiceProvider.GetRequiredService<IWeeklyAttendanceQuery>());
            Assert.NotNull(first.ServiceProvider.GetService<WeeklyReportService>());
            Assert.NotNull(first.ServiceProvider.GetService<WeeklyRollupJob>());
            Assert.Contains(first.ServiceProvider.GetServices<IScheduledJobHandler>(), handler => handler.Name == WeeklyPublishJob.JobName);
        }
        else
        {
            Assert.Null(adapter);
            Assert.Null(first.ServiceProvider.GetService<WeeklyReportService>());
            Assert.Null(first.ServiceProvider.GetService<WeeklyRollupJob>());
            Assert.Empty(first.ServiceProvider.GetServices<IScheduledJobHandler>());
        }
    }

    /// <summary>只存其執行範圍內的合成名冊及正式排程命令，不保存任何外部依賴。</summary>
    private sealed class Fixture : IWeeklyTenantDirectory, IJobScheduler, IClock
    {
        internal WeeklyScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        internal IReadOnlyList<WeeklyScope> Churches { get; set; } = [];
        internal WeeklyScheduleJob Job => new(new WeeklyDeployment(Scope.OrganizationId), this, this, new ChurchClock(this));
        internal JobScope JobScope => new(GoodShepherd2Product.Name, Scope.OrganizationId, null);
        internal int Reads { get; private set; }
        internal List<(JobKey Key, JobScope Scope, string Payload)> Requests { get; } = [];
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);

        public Task<IReadOnlyList<WeeklyScope>> ReadAsync(Guid organization, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Churches);
        }

        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct)
        {
            Requests.Add((key, scope, payloadJson));
            return Task.CompletedTask;
        }

        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson,
            CancellationToken ct) => throw new InvalidOperationException("不應從週期處理器另建週期排程。");

        public Task CancelAsync(JobKey key, CancellationToken ct) =>
            throw new InvalidOperationException("不應取消其他範圍的排程。");
    }
}
