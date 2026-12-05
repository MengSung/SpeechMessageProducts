/*
檔案整體說明

目的與定位：驗證 Web `IMenuSetService` adapter 以穩定 F4 工作鍵持久排入 G1-4 建立、換版、
單人切換及清理命令，並完整傳遞伺服器 scope 與 cancellation。測試使用 F4 scheduler 記錄替身、
固定時間提供者及合成 SchedulingOptions，不連 SQL、D365、LINE 或測試站。

主要功能與流程：檢查 JobKey 以固定產品、handler 名稱與伺服器冪等 GUID 組成；JobScope 含部署
組織及 Church tenant；UTC 時間來自注入的 TimeProvider；payload 只含版本、固定操作、Channel、
選用 Contact GUID 與 MenuRole。重送相同業務意圖須沿用完全相同的 JobKey。

保護契約與故障注入：正常案例斷言各純值欄位與排程時點，取消案例在 scheduler 前取消並以零呼叫
確認沒有留工作。替身只保存測試方法內的純值列表，無連線、background task、timer 或待 Dispose
資源。離線測試不證明 SQL 持久化、F4 worker、D365 狀態或 LINE 外部副作用已驗收。

使用邊界與維護：請求純值必須先由伺服器授權呼叫端建立；Contact GUID 和角色雖進入 scoped 純值
payload，仍須由工作 handler 執行前重新讀回驗證。變更 payload 須同步更新 handler 契約及同鍵重試測試。
*/
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以純 F4 替身驗證生產宮格服務排程契約、冪等鍵與 scope。</summary>
public sealed class MenuSetServiceTests
{
    private static readonly DateTimeOffset ScheduledAt =
        new DateTimeOffset(2026, 12, 4, 4, 0, 0, TimeSpan.Zero);

    /// <summary>建立工作使用固定 operation key，scope 包含部署組織與 Church，payload 僅保存必要純值。</summary>
    [Fact]
    public async Task MenuSetService_Build_UsesStableKeyScopeAndVersionedPayload()
    {
        var scheduler = new RecordingJobScheduler();
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var service = CreateService(scheduler, organization);
        var request = new MenuSetOperationRequest(channel, church, operation);

        var result = await service.BuildForChurchAsync(request, CancellationToken.None);

        Assert.Equal(operation, result);
        var call = Assert.Single(scheduler.Calls);
        var businessKey = channel.ToString("N") + "-build-" + operation.ToString("N");
        Assert.Equal(new JobKey(GoodShepherd2Product.Name, MenuSetService.HandlerName, businessKey), call.Key);
        Assert.Equal(ScheduledAt, call.RunAtUtc);
        Assert.Equal(new JobScope(GoodShepherd2Product.Name, organization, church), call.Scope);
        using var payload = JsonDocument.Parse(call.PayloadJson);
        Assert.Equal(1, payload.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("build", payload.RootElement.GetProperty("operation").GetString());
        Assert.Equal(channel.ToString("N"), payload.RootElement.GetProperty("channelId").GetString());
        Assert.Equal(operation.ToString("N"), payload.RootElement.GetProperty("idempotencyKey").GetString());
        Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty("contactId").ValueKind);
        Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty("role").ValueKind);
    }

    /// <summary>單人同步工作只保存經伺服器授權的正式 Contact GUID 與 MenuRole 純值。</summary>
    [Fact]
    public async Task MenuSetService_SwitchMember_CarriesServerContactAndRole()
    {
        var scheduler = new RecordingJobScheduler();
        var channel = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var service = CreateService(scheduler, Guid.NewGuid());

        await service.SwitchMemberMenuAsync(new MenuSetMemberSwitchRequest(channel, church, contact,
            operation, MenuRole.StaffAdministration), CancellationToken.None);

        using var payload = JsonDocument.Parse(Assert.Single(scheduler.Calls).PayloadJson);
        Assert.Equal("switch-member", payload.RootElement.GetProperty("operation").GetString());
        Assert.Equal(contact.ToString("N"), payload.RootElement.GetProperty("contactId").GetString());
        Assert.Equal((int)MenuRole.StaffAdministration, payload.RootElement.GetProperty("role").GetInt32());
    }

    /// <summary>同一業務操作重送沿用完全相同的 F4 JobKey，跨程序原子冪等由 F4 SQL 負責。</summary>
    [Fact]
    public async Task MenuSetService_Retry_UsesSameF4JobKey()
    {
        var scheduler = new RecordingJobScheduler();
        var service = CreateService(scheduler, Guid.NewGuid());
        var request = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await service.BuildForChurchAsync(request, CancellationToken.None);
        await service.BuildForChurchAsync(request, CancellationToken.None);

        Assert.Equal(scheduler.Calls[0].Key, scheduler.Calls[1].Key);
    }

    /// <summary>同一伺服器冪等 GUID 在不同 Channel 必須使用不同 F4 key 分區，不覆蓋另一 Channel 工作。</summary>
    [Fact]
    public async Task MenuSetService_ReusedOperationKeyAcrossChannels_HasDistinctF4Keys()
    {
        var scheduler = new RecordingJobScheduler();
        var service = CreateService(scheduler, Guid.NewGuid());
        var church = Guid.NewGuid();
        var operation = Guid.NewGuid();

        await service.BuildForChurchAsync(new MenuSetOperationRequest(Guid.NewGuid(), church, operation),
            CancellationToken.None);
        await service.BuildForChurchAsync(new MenuSetOperationRequest(Guid.NewGuid(), church, operation),
            CancellationToken.None);

        Assert.Equal(2, scheduler.Calls.Count);
        Assert.NotEqual(scheduler.Calls[0].Key, scheduler.Calls[1].Key);
    }

    /// <summary>呼叫端已取消時不建立持久工作，且取消由原 token 傳遞。</summary>
    [Fact]
    public async Task MenuSetService_CancelledBeforeEnqueue_DoesNotSchedule()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var scheduler = new RecordingJobScheduler();
        var service = CreateService(scheduler, Guid.NewGuid());
        var request = new MenuSetOperationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.BuildForChurchAsync(request, cancellation.Token));

        Assert.Empty(scheduler.Calls);
    }

    private static MenuSetService CreateService(RecordingJobScheduler scheduler, Guid organization) =>
        new MenuSetService(scheduler, new SchedulingOptions(GoodShepherd2Product.Name, organization,
                "Server=localhost;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict;TrustServerCertificate=false"),
            new FixedTimeProvider(ScheduledAt));

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingJobScheduler : IJobScheduler
    {
        public List<ScheduledCall> Calls { get; } = new();

        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add(new ScheduledCall(key, runAtUtc, scope, payloadJson));
            return Task.CompletedTask;
        }

        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope,
            string payloadJson, CancellationToken ct) => throw new NotSupportedException();

        public Task CancelAsync(JobKey key, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed record ScheduledCall(JobKey Key, DateTimeOffset RunAtUtc, JobScope Scope, string PayloadJson);
}
