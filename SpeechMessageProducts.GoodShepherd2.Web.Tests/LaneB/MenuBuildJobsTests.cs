/*
檔案整體說明
目的與定位：驗證線 B 的 F4 宮格工作會使用已重新授權的 Channel，並在閘門內再次核對。
主要功能與流程：以獨立的合成權威資料、F4 閘門及建置 session 輸入工作。測試組織不符、
錯誤本文、等待閘門時更換 Channel、持久容量拒絕、有界延期及工作完成，核對排程只觸及本次教會與操作。
使用邊界與維護：替身只在單案記錄呼叫，無資料庫、LINE、timer 或未觀察工作。單案替身注入
供應商備妥、額度不足及候選隔離結果，確認 publication 的先後與 session 在閘門釋放前完成處置。
另以正式組合根解析 C-038 角色設定、C-012、F3 短租約及 F4 工作，確認宮格和角色同步處理器可解析。另核對草稿到期在同一 F4 以固定組織登記，不依賴角色宮格開關。
本組是離線執行期邊界證據，跨主機閘門由 F4 SQL 測試驗證，外部權威連線另由實機驗收。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using LineMessagingProcessor.Core.ChannelPool;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>保護排程工作在拒絕、再次授權、延期與釋放時的邊界。</summary>
public sealed class MenuBuildJobsTests
{
    private static readonly Guid Organization = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid Church = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid Channel = Guid.Parse("20000000-0000-0000-0000-000000000003");
    private static readonly Guid Operation = Guid.Parse("20000000-0000-0000-0000-000000000004");
    private static readonly Guid Previous = Guid.Parse("20000000-0000-0000-0000-000000000005");
    private static readonly JobScope Scope = new(GoodShepherd2Product.Name, Organization, Church);
    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web);

    /// <summary>真實線 B 組合根遇到未就緒的 Host 保留拒絕服務，不會建立排程 handler。</summary>
    [Fact]
    public void Composition_NoAuthorityAdapter_KeepsSchedulingDisabled()
    {
        var builder = WebApplication.CreateSlimBuilder();
        LaneBComposition.AddLaneB(builder);

        using var services = builder.Services.BuildServiceProvider();
        using var scope = services.CreateScope();
        Assert.IsType<UnconfiguredMenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler.Name == MenuSetService.HandlerName);
    }

    /// <summary>
    /// 用合成平台設定驗證 C-012 可供初始化流程解析。缺少權威轉接時，即使容量帳就緒也不排工作。
    /// 解析服務不開 SQL，兩個 scope 借用同一無狀態容量帳。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Composition_PlatformCapacityDoesNotBypassAuthority(bool hasAuthority)
    {
        var builder = WebApplication.CreateSlimBuilder();
        using var configuration = builder.Configuration;
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Platform"] = "Server=localhost;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict",
            ["MenuSets:Budget:ChannelBudget"] = "272",
            ["MenuSets:Budget:SystemReservedMenus"] = "20",
            ["MenuSets:Budget:ChurchesPerChannel"] = "20",
            ["MenuSets:Budget:PerChurchLimit"] = "12",
            ["MenuSets:Budget:SwapTemporaryMenus"] = "12",
            ["MenuSets:Budget:BulkLinkBatchSize"] = "500"
        });
        builder.Services.AddSingleton(CreateDeployment());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>(MockBehavior.Strict));
        builder.Services.AddScoped(_ => Mock.Of<IChannelRateBudget>(MockBehavior.Strict));
        builder.Services.AddScoped(_ => Mock.Of<IChannelJobGate>(MockBehavior.Strict));
        if (hasAuthority)
            builder.Services.AddScoped<IMenuBuildJobOperations, Operations>();

        LaneBComposition.AddLaneB(builder);

        using var services = builder.Services.BuildServiceProvider();
        using var first = services.CreateScope();
        using var second = services.CreateScope();
        var capacity = Assert.IsType<SqlMenuCapacityStore>(first.ServiceProvider.GetRequiredService<IMenuBuildCapacity>());
        Assert.Equal(20, capacity.SystemReservedMenus);
        Assert.Same(capacity, second.ServiceProvider.GetRequiredService<IMenuBuildCapacity>());
        if (hasAuthority)
        {
            Assert.IsType<MenuSetService>(first.ServiceProvider.GetRequiredService<IMenuSetService>());
            Assert.IsType<MenuBuildJobs>(first.ServiceProvider.GetRequiredService<IScheduledJobHandler>());
        }
        else
        {
            Assert.IsType<UnconfiguredMenuSetService>(first.ServiceProvider.GetRequiredService<IMenuSetService>());
            Assert.Empty(first.ServiceProvider.GetServices<IScheduledJobHandler>());
        }
    }

    /// <summary>以固定 F4 組合核對草稿到期單獨排程，角色設定只控制單人切換、LINE 租約及宮格工作。</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("gs2.groupleader", true)]
    [InlineData("invalid role code", false)]
    public async Task Composition_WithVerifiedRoleSetting_ResolvesScopedWork(string? roleCode, bool enabled)
    {
        var builder = WebApplication.CreateSlimBuilder();
        using var configuration = builder.Configuration;
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Platform"] = "Server=localhost;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict",
            ["Liff:LiffId"] = "1234-test",
            ["MenuSets:GroupLeaderRoleCode"] = roleCode,
            ["MenuSets:Budget:ChannelBudget"] = "272",
            ["MenuSets:Budget:SystemReservedMenus"] = "20",
            ["MenuSets:Budget:ChurchesPerChannel"] = "20",
            ["MenuSets:Budget:PerChurchLimit"] = "12",
            ["MenuSets:Budget:SwapTemporaryMenus"] = "12",
            ["MenuSets:Budget:BulkLinkBatchSize"] = "500"
        });
        builder.Services.AddSingleton(CreateDeployment());
        builder.Services.AddSingleton(new LiffOptions("1234", "1234", "1234-test"));
        builder.Services.AddSingleton(new AssetOptions(Path.GetTempPath(), new Uri("https://assets.example/assets/")));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<ICurrentTenantSelectionStore>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<IChannelCredentialSource>(MockBehavior.Strict));
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var recovery = new JobKey("GoodShepherd2", "role-menu-recovery", "pending");
        var recoveryScope = new JobScope("GoodShepherd2",
            ((SchedulingOptions)builder.Services.Single(item => item.ServiceType == typeof(SchedulingOptions)).ImplementationInstance!).OrganizationId, null);
        scheduler.Setup(value => value.ScheduleRecurringAsync(recovery, "* * * * *", "Asia/Taipei", recoveryScope, "{}", default))
            .Returns(Task.CompletedTask);
        var expiry = new JobKey("GoodShepherd2", "member-draft-expiry", "retention");
        scheduler.Setup(value => value.ScheduleRecurringAsync(expiry, "*/15 * * * *", "Asia/Taipei", recoveryScope, "{}", default))
            .Returns(Task.CompletedTask);
        builder.Services.AddSingleton(scheduler.Object);
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));
        builder.Services.AddSingleton(diagnostics);
        builder.Services.AddScoped(_ => Mock.Of<IChannelRateBudget>(MockBehavior.Strict));
        builder.Services.AddScoped(_ => Mock.Of<IChannelJobGate>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(MockBehavior.Strict));
        if (roleCode == "invalid role code")
        {
            Assert.Throws<InvalidOperationException>(() => LaneBComposition.AddLaneB(builder));
            return;
        }

        LaneBComposition.AddLaneB(builder);
        using var services = builder.Services.BuildServiceProvider();
        using var scope = services.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();
        Assert.Equal("member-draft-expiry", Assert.Single(handlers.OfType<DraftPurgeJob>()).Name);
        var expiryRegistration = Assert.Single(services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<DraftExpiryRegistration>());
        await expiryRegistration.StartAsync(default);
        await expiryRegistration.StopAsync(default);
        scheduler.Verify(value => value.ScheduleRecurringAsync(expiry, "*/15 * * * *", "Asia/Taipei",
            recoveryScope, "{}", default), Times.Once);

        if (enabled)
        {
            Assert.IsType<MenuMemberSwitchOperation>(scope.ServiceProvider.GetRequiredService<IMenuMemberSwitchOperation>());
            Assert.IsType<MenuJobLineLeaseFactory>(scope.ServiceProvider.GetRequiredService<IMenuJobLineLeaseFactory>());
            Assert.Collection(handlers,
                handler => Assert.IsType<MenuBuildJobs>(handler),
                handler => Assert.IsType<RoleMenuSyncJob>(handler),
                handler => Assert.IsType<RoleMenuSyncRecovery>(handler),
                handler => Assert.IsType<DraftPurgeJob>(handler));
            Assert.IsType<MenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<RoleMenuSyncSchedule>());
            var registration = Assert.Single(services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<RoleMenuSyncRecoveryRegistration>());
            await registration.StartAsync(default);
            await registration.StopAsync(default);
            scheduler.VerifyAll();
        }
        else
        {
            Assert.Null(scope.ServiceProvider.GetService<IMenuMemberSwitchOperation>());
            Assert.IsType<DraftPurgeJob>(Assert.Single(handlers));
            Assert.IsType<UnconfiguredMenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
            Assert.Null(scope.ServiceProvider.GetService<RoleMenuSyncSchedule>());
            Assert.Empty(services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<RoleMenuSyncRecoveryRegistration>());
            scheduler.VerifyNoOtherCalls();
        }
    }

    /// <summary>只有一併配置權威轉接、F4 及容量帳時，才可發布 enqueue 與 scoped 工作處理器。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Composition_WithAuthorityAdapterAndF4_RequiresCapacity(bool hasCapacity)
    {
        var builder = WebApplication.CreateSlimBuilder();
        using var configuration = builder.Configuration;
        configuration.Sources.Clear();
        builder.Services.AddSingleton(CreateDeployment());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>(MockBehavior.Strict));
        builder.Services.AddScoped(_ => Mock.Of<IChannelRateBudget>(MockBehavior.Strict));
        builder.Services.AddScoped(_ => Mock.Of<IChannelJobGate>(MockBehavior.Strict));
        builder.Services.AddScoped<IMenuBuildJobOperations, Operations>();
        if (hasCapacity)
            builder.Services.AddScoped<IMenuBuildCapacity>(_ => new Capacity());
        LaneBComposition.AddLaneB(builder);

        using var services = builder.Services.BuildServiceProvider();
        using var scope = services.CreateScope();
        using var second = services.CreateScope();
        if (!hasCapacity)
        {
            Assert.IsType<UnconfiguredMenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
            Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
            return;
        }

        Assert.IsType<MenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
        var handler = Assert.IsType<MenuBuildJobs>(scope.ServiceProvider.GetRequiredService<IScheduledJobHandler>());
        Assert.Equal(MenuSetService.HandlerName, handler.Name);
        Assert.NotSame(handler, second.ServiceProvider.GetRequiredService<IScheduledJobHandler>());
    }

    /// <summary>本文的 Channel 及角色不能取代權威授權，組織不符或任何未宣告欄位在 I/O 前拒絕。</summary>
    [Fact]
    public async Task InvalidInputs_DoNotReachAuthorityOrGate()
    {
        var operations = new Operations();
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        var handler = Create(operations, gate.Object);
        var valid = Payload("build");
        var duplicate = valid.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal);
        var extra = valid.Replace("\"version\":1", "\"version\":1,\"unexpected\":true", StringComparison.Ordinal);
        var unknownRole = Payload("switch-member", Guid.NewGuid(), (MenuRole)99);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.ExecuteAsync(Scope with { OrganizationId = Guid.NewGuid() }, valid, CancellationToken.None));
        await Assert.ThrowsAsync<JsonException>(() => handler.ExecuteAsync(Scope, duplicate, CancellationToken.None));
        await Assert.ThrowsAsync<JsonException>(() => handler.ExecuteAsync(Scope, extra, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.ExecuteAsync(Scope, unknownRole, CancellationToken.None));

        Assert.Equal(0, operations.BuildCalls + operations.ExistingCalls);
        gate.VerifyNoOtherCalls();
        Assert.Equal(0, operations.AuthorityCalls);
    }

    /// <summary>
    /// C-013 Host 守門拒絕缺少正式教會的工作。以呼叫計數與嚴格閘門替身證明 F4 尚未取得閘門，
    /// 也未解析 D365 權威、開啟資料工作或呼叫容量及 LINE。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingChurchScope_RejectsBeforeAuthorityAndWrites(bool missing)
    {
        var operations = new Operations();
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        var capacity = new Capacity();
        var handler = Create(operations, gate.Object, capacity: capacity);
        var unscoped = Scope with { TenantId = missing ? null : Guid.Empty };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.ExecuteAsync(unscoped, Payload("build"), CancellationToken.None));

        Assert.Equal("The menu job is outside the configured church scope.", error.Message);
        Assert.Equal(0, operations.AuthorityCalls);
        Assert.Equal(0, operations.BuildCalls + operations.ExistingCalls);
        gate.VerifyNoOtherCalls();
        Assert.Equal(0, capacity.Calls);
    }

    /// <summary>Channel 在取得閘門前後的任一輪查核不符時，停止該教會工作。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChannelMismatch_NeverExecutesOperations(bool changesWhileWaiting)
    {
        var operations = new Operations();
        var command = new MenuJobCommand(MenuJobOperation.Swap, Channel, Operation, null, null);
        operations.Command = command;
        operations.Resolve = count => changesWhileWaiting && count == 1 ? Channel : Guid.NewGuid();
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        if (changesWhileWaiting)
        {
            gate.Setup(g => g.RunAsync(Scope, Channel, It.IsAny<Func<CancellationToken, Task>>(), CancellationToken.None))
                .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(
                    async (_, _, work, ct) => { await work(ct); return true; });
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create(operations, gate.Object).ExecuteAsync(Scope, Payload("swap"), CancellationToken.None));

        Assert.Equal(changesWhileWaiting ? 2 : 1, operations.AuthorityCalls);
        Assert.Equal(0, operations.BuildCalls + operations.ExistingCalls);
        if (changesWhileWaiting)
            gate.VerifyAll();
        else
            gate.VerifyNoOtherCalls();
    }

    /// <summary>放進 F4 的單人切換在第二次 Channel 重驗後取 C-012 原版，缺可用版本時不觸及 Host 轉接。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Switch_UsesActiveBuildOperationInsideChannelGate(bool hasVersion)
    {
        var contact = Guid.NewGuid();
        var active = Guid.NewGuid();
        var command = new MenuJobCommand(MenuJobOperation.SwitchMember, Channel, Operation, contact, MenuRole.Member);
        var operations = new Operations { Command = command };
        using var gateDeadline = new CancellationTokenSource();
        var gateToken = gateDeadline.Token;
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        gate.Setup(value => value.RunAsync(Scope, Channel, It.IsAny<Func<CancellationToken, Task>>(), CancellationToken.None))
            .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(
                async (_, _, work, _) => { await work(gateToken); return true; });
        var capacity = new Capacity
        {
            ReadSwitchTarget = (scope, channel, ct) =>
            {
                Assert.Equal((Scope, Channel, gateToken, 2), (scope, channel, ct, operations.AuthorityCalls));
                return hasVersion ? active : null;
            },
            ReadQuantity = (scope, channel, version, ct) =>
            {
                Assert.True(hasVersion);
                Assert.Equal((Scope, Channel, active, gateToken), (scope, channel, version, ct));
                return 7;
            }
        };
        var handler = Create(operations, gate.Object, capacity: capacity);
        var payload = Payload("switch-member", contact, MenuRole.Member);

        if (hasVersion)
        {
            await handler.ExecuteAsync(Scope, payload, default);
            Assert.Equal(new MenuSwitchCapacityTarget(active, 7), operations.SwitchTarget);
            Assert.Equal(1, operations.ExistingCalls);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(Scope, payload, default));
            Assert.Equal(0, operations.ExistingCalls);
        }
    }

    /// <summary>用精確 scope 與作業鍵預留整組容量，拒絕時不觸及批次或 F4 速率；每條路徑在閘門釋放前處置。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task Build_ReservesCapacityBeforeProviderWorkAndDisposesBeforeGateRelease(
        bool hasCapacity, bool hasBudget, bool retired)
    {
        var command = new MenuJobCommand(MenuJobOperation.Build, Channel, Operation, null, null);
        var operations = new Operations();
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        var entry = new MenuSetTemplateEntry(Guid.NewGuid(), MenuRole.Member, "合成會友宮格", null);
        var candidate = MenuSetPlanner.BuildCandidate(Channel, Church, [entry], 12);
        using var gateLifetime = new CancellationTokenSource();
        var gateToken = gateLifetime.Token;
        var session = new BuildSession(candidate, entry, gateToken);
        var capacity = new Capacity((scope, channel, operation, quantity, token) =>
        {
            Assert.Equal((Scope, Channel, Operation, 1, gateToken), (scope, channel, operation, quantity, token));
            Assert.Empty(session.Calls);
            return retired ? MenuCapacityDecision.Retired :
                hasCapacity ? MenuCapacityDecision.Reserved : MenuCapacityDecision.Exhausted;
        });
        operations.Command = command;
        operations.Session = session;
        gate.Setup(g => g.RunAsync(Scope, Channel, It.IsAny<Func<CancellationToken, Task>>(), CancellationToken.None))
            .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(async (_, _, work, _) =>
            {
                Assert.Equal(1, operations.AuthorityCalls);
                try
                {
                    await work(gateToken);
                }
                finally
                {
                    Assert.Equal(2, operations.AuthorityCalls);
                    Assert.True(session.Disposed);
                }
                return true;
            });
        budget.Setup(b => b.TryAcquireAsync(GoodShepherd2Product.Name, Channel.ToString("N"),
            "richmenu-create", gateToken)).Callback(() => Assert.Equal("read", Assert.Single(session.Calls)))
            .ReturnsAsync(hasBudget);

        var handler = Create(operations, gate.Object, budget.Object, capacity);
        if (hasCapacity || retired)
            await handler.ExecuteAsync(Scope, Payload("build"), CancellationToken.None);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.ExecuteAsync(Scope, Payload("build"), CancellationToken.None));

        Assert.Equal(1, operations.BuildCalls);
        Assert.Equal(1, capacity.Calls);
        budget.Verify(b => b.TryAcquireAsync(GoodShepherd2Product.Name, Channel.ToString("N"),
            "richmenu-create", gateToken), hasCapacity ? Times.Once() : Times.Never());
        string[] expected = hasBudget ? ["read", "mark", "create", "confirm", "publish", "dispose"] :
            hasCapacity ? ["read", "dispose"] : ["dispose"];
        Assert.Equal(expected, session.Calls);
    }

    /// <summary>換版只在完整確認會員與舊版清理後轉正。失敗、延期與已完成重播都不再轉帳。</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("replay")]
    [InlineData("switch-fault")]
    [InlineData("delete-deferred")]
    [InlineData("wrong-version")]
    public async Task Swap_OnlyPromotesAfterVerifiedCleanup(string scenario)
    {
        var entry = new MenuSetTemplateEntry(Guid.NewGuid(), MenuRole.Member, "合成換版宮格", null);
        using var lifetime = new CancellationTokenSource();
        var ct = lifetime.Token;
        var session = new BuildSession(MenuSetPlanner.BuildCandidate(Channel, Church, [entry], 12), entry, ct)
        {
            SwitchFails = scenario == "switch-fault",
            DeleteConfirmed = scenario != "delete-deferred",
            ReturnedOperation = scenario == "wrong-version" ? Guid.NewGuid() : Previous
        };
        var operations = new Operations
        {
            Command = new(MenuJobOperation.Swap, Channel, Operation, null, null),
            Session = session
        };
        var capacity = new Capacity
        {
            ReadSwapTarget = (scope, channel, commandId, token) =>
            {
                Assert.Equal((Scope, Channel, Operation, ct), (scope, channel, commandId, token));
                session.Calls.Add("target");
                return Previous;
            },
            ReadQuantity = (scope, channel, target, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, ct), (scope, channel, target, token));
                session.Calls.Add("quantity");
                return 6;
            },
            Swap = (scope, channel, previous, replacement, count, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, Operation, 1, ct),
                    (scope, channel, previous, replacement, count, token));
                session.Calls.Add("reserve");
                return scenario == "replay" ? MenuCapacityDecision.Completed : MenuCapacityDecision.Reserved;
            },
            Promote = (scope, channel, previous, replacement, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, Operation, ct), (scope, channel, previous, replacement, token));
                session.Calls.Add("promote");
                return true;
            }
        };
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        budget.Setup(item => item.TryAcquireAsync(GoodShepherd2Product.Name, Channel.ToString("N"), "richmenu-create", ct))
            .ReturnsAsync(true);
        var handler = Create(operations, GateWithDisposalCheck(session, ct), budget.Object, capacity);

        if (session.SwitchFails || scenario == "wrong-version")
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.ExecuteAsync(Scope, Payload("swap"), CancellationToken.None));
        else
            await handler.ExecuteAsync(Scope, Payload("swap"), CancellationToken.None);

        string[] expected = scenario switch
        {
            "wrong-version" => ["target", "dispose"],
            "replay" => ["target", "reserve", "dispose"],
            "switch-fault" => ["target", "reserve", "quantity", "read", "mark", "create", "confirm", "publish", "switch", "dispose"],
            "delete-deferred" => ["target", "reserve", "quantity", "read", "mark", "create", "confirm", "publish", "switch", "delete", "dispose"],
            _ => ["target", "reserve", "quantity", "read", "mark", "create", "confirm", "publish", "switch", "delete", "promote", "dispose"]
        };
        Assert.Equal(expected, session.Calls);
    }

    /// <summary>清理只使用權威資源帳的原作業鍵，讀回未完成時保留容量，終止重送不重複刪除。</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task Cleanup_OnlyReleasesAfterVerifiedDeletion(bool confirmed, bool retired, bool protectedBySwap)
    {
        var entry = new MenuSetTemplateEntry(Guid.NewGuid(), MenuRole.Member, "合成清理宮格", null);
        using var lifetime = new CancellationTokenSource();
        var ct = lifetime.Token;
        var session = new BuildSession(MenuSetPlanner.BuildCandidate(Channel, Church, [entry], 12), entry, ct)
        {
            DeleteConfirmed = confirmed
        };
        var operations = new Operations
        {
            Command = new(MenuJobOperation.Cleanup, Channel, Operation, null, null),
            Session = session
        };
        var capacity = new Capacity
        {
            BindCleanupTarget = (scope, channel, commandId, token) =>
            {
                Assert.Equal((Scope, Channel, Operation, ct), (scope, channel, commandId, token));
                session.Calls.Add("target");
                return Previous;
            },
            ReadQuantity = (scope, channel, target, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, ct), (scope, channel, target, token));
                session.Calls.Add("quantity");
                return 6;
            },
            Check = (scope, channel, target, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, ct), (scope, channel, target, token));
                session.Calls.Add("check");
                if (retired) return MenuCapacityDecision.Retired;
                return protectedBySwap ? MenuCapacityDecision.Exhausted : MenuCapacityDecision.Reserved;
            },
            Release = (scope, channel, target, token) =>
            {
                Assert.Equal((Scope, Channel, Previous, ct), (scope, channel, target, token));
                session.Calls.Add("release");
                return true;
            }
        };
        var handler = Create(operations, GateWithDisposalCheck(session, ct, expectDisposal: !retired && !protectedBySwap),
            capacity: capacity);
        if (protectedBySwap)
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.ExecuteAsync(Scope, Payload("cleanup"), CancellationToken.None));
        else
            await handler.ExecuteAsync(Scope, Payload("cleanup"), CancellationToken.None);

        string[] expected = retired || protectedBySwap ? ["target", "check"] :
            confirmed ? ["target", "check", "quantity", "delete", "release", "dispose"] :
            ["target", "check", "quantity", "delete", "dispose"];
        Assert.Equal(expected, session.Calls);
    }

    /// <summary>空清理命令只確認容量帳。無前版的換版則失敗，兩者都不可開啟供應商資源或改選目標。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MenuJobs_NoCapacityTargetDoesNotOpenSession(bool swap)
    {
        var command = swap ? MenuJobOperation.Swap : MenuJobOperation.Cleanup;
        var operations = new Operations { Command = new(command, Channel, Operation, null, null) };
        var checks = 0;
        var capacity = new Capacity
        {
            ReadSwapTarget = swap ? ConfirmEmpty : null,
            BindCleanupTarget = swap ? null : ConfirmEmpty
        };
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        gate.Setup(item => item.RunAsync(Scope, Channel, It.IsAny<Func<CancellationToken, Task>>(), CancellationToken.None))
            .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(async (_, _, work, token) =>
            {
                await work(token);
                return true;
            });
        var handler = Create(operations, gate.Object, capacity: capacity);

        if (swap)
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(Scope, Payload("swap"), default));
        else
            await handler.ExecuteAsync(Scope, Payload("cleanup"), default);
        Assert.Equal(1, checks);
        Assert.Equal(0, operations.ExistingCalls);

        Guid? ConfirmEmpty(JobScope scope, Guid channel, Guid commandId, CancellationToken ct)
        {
            Assert.Equal((Scope, Channel, Operation), (scope, channel, commandId));
            Assert.Equal(2, operations.AuthorityCalls);
            checks++;
            return null;
        }
    }

    /// <summary>模擬 F4 持鎖並檢查資源在成功、延期或故障後均先於閘門釋放。</summary>
    private static IChannelJobGate GateWithDisposalCheck(BuildSession session, CancellationToken token,
        bool expectDisposal = true)
    {
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        gate.Setup(item => item.RunAsync(Scope, Channel, It.IsAny<Func<CancellationToken, Task>>(), CancellationToken.None))
            .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(async (_, _, work, _) =>
            {
                try { await work(token); }
                finally { Assert.Equal(expectDisposal, session.Disposed); }
                return true;
            });
        return gate.Object;
    }

    /// <summary>單案容量替身只保存呼叫數，沒有 SQL 或跨工作狀態。未指定行為時，任何呼叫均使測試失敗。</summary>
    private sealed class Capacity(
        Func<JobScope, Guid, Guid, int, CancellationToken, MenuCapacityDecision>? acquire = null) : IMenuBuildCapacity
    {
        /// <summary>注入容量帳查回的原版作業，驗證完整工作範圍。</summary>
        internal Func<JobScope, Guid, Guid, CancellationToken, Guid?>? ReadSwapTarget { get; init; }
        /// <summary>注入首次或既有清理命令綁定，空值代表確認空帳。</summary>
        internal Func<JobScope, Guid, Guid, CancellationToken, Guid?>? BindCleanupTarget { get; init; }
        /// <summary>只依本案安排提供換版原作業，未安排的呼叫使測試失敗。</summary>
        public Task<Guid?> ReadSwapTargetAsync(JobScope scope, Guid channel, Guid command, CancellationToken ct) =>
            Task.FromResult((ReadSwapTarget ?? throw new InvalidOperationException())(scope, channel, command, ct));
        /// <summary>當次 F4 案例指定的已核對切換版本，未指定不得查詢。</summary>
        internal Func<JobScope, Guid, CancellationToken, Guid?>? ReadSwitchTarget { get; init; }
        /// <summary>只依本案例提供容量帳選出的活動版本，且無 SQL 或待清理資源。</summary>
        public Task<Guid?> ReadSwitchTargetAsync(JobScope scope, Guid channel, CancellationToken ct) =>
            Task.FromResult((ReadSwitchTarget ?? throw new InvalidOperationException())(scope, channel, ct));
        /// <summary>只依本案安排提供清理綁定，未安排的呼叫使測試失敗。</summary>
        public Task<Guid?> BindCleanupTargetAsync(JobScope scope, Guid channel, Guid command, CancellationToken ct) =>
            Task.FromResult((BindCleanupTarget ?? throw new InvalidOperationException())(scope, channel, command, ct));

        /// <summary>注入活動原作業的張數，供換版與清理確認 F4 傳遞來源。</summary>
        internal Func<JobScope, Guid, Guid, CancellationToken, int>? ReadQuantity { get; init; }

        /// <summary>只有測試安排讀取時才提供原作業的已保留張數。</summary>
        public Task<int> ReadActiveQuantityAsync(JobScope scope, Guid channel, Guid target, CancellationToken ct) =>
            Task.FromResult((ReadQuantity ?? throw new InvalidOperationException())(scope, channel, target, ct));

        /// <summary>注入當次換版預留結果，核對新舊作業識別。</summary>
        internal Func<JobScope, Guid, Guid, Guid, int, CancellationToken, MenuCapacityDecision>? Swap { get; init; }
        /// <summary>記錄已確認舊版清理後的轉正。</summary>
        internal Func<JobScope, Guid, Guid, Guid, CancellationToken, bool>? Promote { get; init; }
        /// <summary>注入權威容量帳所判定的清理資格。</summary>
        internal Func<JobScope, Guid, Guid, CancellationToken, MenuCapacityDecision>? Check { get; init; }
        /// <summary>記錄已讀回確認後的容量歸還。</summary>
        internal Func<JobScope, Guid, Guid, CancellationToken, bool>? Release { get; init; }

        /// <summary>本案收到的預留呼叫次數，供測試檢查未重複扣額。</summary>
        internal int Calls { get; private set; }

        /// <summary>記錄精確作用範圍並回傳預留、耗盡或終止結果。沒有待釋放資源。</summary>
        public Task<MenuCapacityDecision> ReserveForBuildAsync(
            JobScope scope, Guid channelId, Guid operationId, int quantity, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult((acquire ?? throw new InvalidOperationException("Unexpected test capacity call."))(
                scope, channelId, operationId, quantity, ct));
        }

        /// <summary>啟動本案換版預留斷言，未安排的呼叫使測試失敗。</summary>
        public Task<MenuCapacityDecision> ReserveForSwapAsync(JobScope scope, Guid channel, Guid previous,
            Guid replacement, int quantity, CancellationToken ct) =>
            Task.FromResult((Swap ?? throw new InvalidOperationException())(scope, channel, previous, replacement, quantity, ct));

        /// <summary>執行本案轉正斷言，沒有持有連線或交易。</summary>
        public Task<bool> CompleteSwapAfterCleanupAsync(JobScope scope, Guid channel, Guid previous,
            Guid replacement, CancellationToken ct) =>
            Task.FromResult((Promote ?? throw new InvalidOperationException())(scope, channel, previous, replacement, ct));

        /// <summary>核對目標作業並注入清理資格結果，不寫入任何資源。</summary>
        public Task<MenuCapacityDecision> BeginCleanupAsync(JobScope scope, Guid channel, Guid target, CancellationToken ct) =>
            Task.FromResult((Check ?? throw new InvalidOperationException())(scope, channel, target, ct));

        /// <summary>執行本案歸還斷言，任何意外呼叫均使測試失敗。</summary>
        public Task<bool> ReleaseAfterCleanupAsync(JobScope scope, Guid channel, Guid target, CancellationToken ct) =>
            Task.FromResult((Release ?? throw new InvalidOperationException())(scope, channel, target, ct));
    }

    /// <summary>單案權威替身僅記錄固定 scope；可在閘門前後模擬不同的 Channel 關聯。</summary>
    private sealed class Operations : IMenuBuildJobOperations
    {
        /// <summary>單案注入的權威查詢結果。</summary>
        internal Func<int, Guid?> Resolve { get; set; } = _ => Channel;
        /// <summary>要求處理器完整還原的業務命令。</summary>
        internal MenuJobCommand Command { get; set; }
        /// <summary>由該測試建置轉交處理器釋放的 session。</summary>
        internal BuildSession? Session { get; set; }
        /// <summary>查詢次數用來證明第二次權威檢查。</summary>
        internal int AuthorityCalls { get; private set; }
        /// <summary>通過兩次權威查詢的建置次數。</summary>
        internal int BuildCalls { get; private set; }
        /// <summary>其他動作的執行次數，用於拒絕路徑的零呼叫斷言。</summary>
        internal int ExistingCalls { get; private set; }

        /// <summary>核對 payload 解析及固定 scope，回傳本案指定的目前關聯。</summary>
        public Task<Guid?> ResolveChannelAsync(JobScope scope, MenuJobCommand command, CancellationToken ct)
        {
            Assert.Equal(Scope, scope);
            Assert.Equal(Command, command);
            return Task.FromResult(Resolve(++AuthorityCalls));
        }

        /// <summary>確認已在閘門內重新核對後才交出本案 session。</summary>
        public Task<IMenuBuildSession> OpenBuildAsync(JobScope scope, MenuJobCommand command, CancellationToken ct)
        {
            Assert.Equal(Scope, scope);
            Assert.Equal(Command, command);
            Assert.Equal(2, AuthorityCalls);
            BuildCalls++;
            return Task.FromResult<IMenuBuildSession>(Assert.IsType<BuildSession>(Session));
        }

        /// <summary>僅於兩次重驗後交付換版候選，同一替身由處理器釋放。</summary>
        public Task<IMenuSwapSession> OpenSwapAsync(JobScope scope, MenuJobCommand command, Guid previous,
            CancellationToken ct)
        {
            Assert.Equal((Scope, Command, 2), (scope, command, AuthorityCalls));
            Assert.Equal(Previous, previous);
            ExistingCalls++;
            return Task.FromResult<IMenuSwapSession>(Assert.IsType<BuildSession>(Session));
        }

        /// <summary>僅於兩次重驗後交付清理目標，同一替身由處理器釋放。</summary>
        public Task<IMenuCleanupSession> OpenCleanupAsync(JobScope scope, MenuJobCommand command, Guid target,
            CancellationToken ct)
        {
            Assert.Equal((Scope, Command, 2), (scope, command, AuthorityCalls));
            Assert.Equal(Previous, target);
            ExistingCalls++;
            return Task.FromResult<IMenuCleanupSession>(Assert.IsType<BuildSession>(Session));
        }

        /// <summary>保存當次測試所收到的容量帳識別與張數，以驗證 F4 不使用工作本身的識別。</summary>
        internal MenuSwitchCapacityTarget? SwitchTarget { get; private set; }

        /// <summary>記錄交付的已驗版本，替身不持有外部資源。</summary>
        public Task ExecuteExistingAsync(JobScope scope, MenuJobCommand command, MenuSwitchCapacityTarget? target,
            CancellationToken ct)
        {
            Assert.Equal((Scope, Command, 2), (scope, command, AuthorityCalls));
            SwitchTarget = target;
            ExistingCalls++;
            return Task.CompletedTask;
        }
    }

    /// <summary>單案建置的順序與處置替身，拒絕未傳遞 F4 閘門 token 的 I/O。</summary>
    private sealed class BuildSession(MenuSetCandidate candidate, MenuSetTemplateEntry entry, CancellationToken gateToken)
        : IMenuSwapSession, IMenuCleanupSession
    {
        /// <summary>精確記錄讀取、建立與發布順序。</summary>
        internal List<string> Calls { get; } = [];
        /// <summary>以單一終點驗證閘門釋放前已完成 session 處置。</summary>
        internal bool Disposed { get; private set; }
        /// <summary>同一份教會與模板候選，沒有資源參照。</summary>
        public MenuSetCandidate Candidate => candidate;
        /// <summary>此案固定的 Channel 範圍。</summary>
        public Guid ChannelId => candidate.ChannelId;
        /// <summary>此案固定的教會範圍。</summary>
        public Guid ChurchId => candidate.ChurchId;
        /// <summary>本案權威前版作業。</summary>
        public Guid PreviousOperationId => ReturnedOperation;
        /// <summary>本案清理的原始作業，與排入的清理命令識別不同。</summary>
        public Guid TargetOperationId => ReturnedOperation;
        /// <summary>可模擬轉接器回傳與容量帳不符的作業。</summary>
        internal Guid ReturnedOperation { get; init; } = Previous;
        /// <summary>在切換會員時注入失敗，以確認舊版未刪除。</summary>
        internal bool SwitchFails { get; init; }
        /// <summary>模擬確認刪除完整或因額度延期。</summary>
        internal bool DeleteConfirmed { get; init; }

        /// <summary>模擬權威會員切換與讀回，失敗應阻止後續刪除。</summary>
        public async Task SwitchAndConfirmMembersAsync(int previousQuantity, CancellationToken ct)
        {
            Assert.Equal(6, previousQuantity);
            await Add("switch", entry, ct);
            if (SwitchFails) throw new InvalidOperationException("Synthetic membership confirmation failure.");
        }

        /// <summary>模擬換版舊組的刪除讀回，不持有供應商資源。</summary>
        public Task<bool> DeleteAndConfirmPreviousAsync(MenuBuildRateBudget rate, int previousQuantity, CancellationToken ct) =>
            DeleteAndConfirmAsync(rate, previousQuantity, ct);

        /// <summary>以假結果模擬刪除已確認或額度延期。沒有外部操作待清理。</summary>
        public async Task<bool> DeleteAndConfirmAsync(MenuBuildRateBudget rate, int expectedQuantity, CancellationToken ct)
        {
            Assert.Equal(6, expectedQuantity);
            await Add("delete", entry, ct);
            return DeleteConfirmed;
        }

        /// <summary>注入尚未建立的同一筆模板，啟動額度及持久標記順序驗證。</summary>
        public Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry value, CancellationToken ct)
        {
            Add("read", value, ct);
            return Task.FromResult(new MenuBuildReadback(MenuBuildReadbackStatus.NeverAttempted, null));
        }

        /// <summary>記錄建立標記是否早於供應商建立。</summary>
        public Task MarkCreateAttemptedAsync(MenuSetTemplateEntry value, CancellationToken ct) => Add("mark", value, ct);

        /// <summary>回傳可供後續確認的合成 LINE 正式識別。</summary>
        public Task<string> CreateAsync(MenuSetTemplateEntry value, CancellationToken ct)
        {
            Add("create", value, ct);
            return Task.FromResult("richmenu-test");
        }

        /// <summary>驗證確認使用與本案供應商一致的合成識別。</summary>
        public Task ConfirmReadyAsync(MenuSetTemplateEntry value, string providerId, CancellationToken ct)
        {
            Assert.Equal("richmenu-test", providerId);
            return Add("confirm", value, ct);
        }

        /// <summary>只接受已完整對應到本案模板及供應商識別的快照。</summary>
        public Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> ready, CancellationToken ct)
        {
            Assert.Equal(new MenuBuildReadyItem(entry.TemplateId, "richmenu-test"), Assert.Single(ready));
            return Add("publish", entry, ct);
        }

        /// <summary>模擬結束單案資源所有權，重複釋放會使測試失敗。</summary>
        public ValueTask DisposeAsync()
        {
            Assert.False(Disposed);
            Calls.Add("dispose");
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        /// <summary>斷言所有工作沿用同一候選及閘門權杖。</summary>
        private Task Add(string step, MenuSetTemplateEntry value, CancellationToken ct)
        {
            Assert.False(Disposed);
            Assert.Same(entry, value);
            Assert.Equal(gateToken, ct);
            Calls.Add(step);
            return Task.CompletedTask;
        }
    }

    /// <summary>建立只借用單次模擬預算與閘門，部署快照使用本機測試組態且不開連線。</summary>
    private static MenuBuildJobs Create(IMenuBuildJobOperations operations, IChannelJobGate gate,
        IChannelRateBudget? budget = null, IMenuBuildCapacity? capacity = null)
    {
        var rate = new MenuBuildRateBudget(budget ?? Mock.Of<IChannelRateBudget>(MockBehavior.Strict));
        return new MenuBuildJobs(CreateDeployment(), gate, new MenuBuildBatch(rate),
            operations, capacity ?? new Capacity(), rate);
    }

    /// <summary>只建立本機合成組態，不連接 SQL 或 Dataverse。</summary>
    private static SchedulingOptions CreateDeployment() =>
        new(GoodShepherd2Product.Name, Organization,
            "Server=localhost;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict");

    /// <summary>以與排入端相同的序列化契約組出合成命令，操作識別在重送時保持穩定。</summary>
    private static string Payload(string operation, Guid? contact = null, MenuRole? role = null) =>
        JsonSerializer.Serialize(new MenuSetJobPayload(1, operation, Channel.ToString("N"), Operation.ToString("N"),
            contact?.ToString("N"), role), WriteOptions);
}
