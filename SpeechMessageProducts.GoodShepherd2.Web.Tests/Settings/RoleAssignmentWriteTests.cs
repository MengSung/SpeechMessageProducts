/*
檔案整體說明
目的與定位：驗證 G1-6 撤權交易同時更新教會版本、撤銷權威角色指派及寫入稽核。
主要功能與流程：兩個合成 SDK 連線讀到相同的教會版本及兩位管理員，透過屏障同時提交。
替身強制執行交易首筆的建立唯一鍵或條件式更新，並逐筆核對稽核及被撤銷的正式指派。
唯一成功後再用新讀回嘗試撤銷最後一筆，確認無新交易。另驗證目標會友不屬於當次教會時不寫入。
真實 Host 組合合成排程器，確認先提交與歸還租約才派工，排程回覆遺失不重送交易，異組織或權限不足不派工。
角色異動與宮格同步整合案例用單案時鐘模擬 F4 取件和 LINE 確認的延遲。實際處理器須立即派工，
於一分鐘內完成相同事件的合成確認，再以原列版本結束意圖。驗證逐步核對借用次數，直到所有租約與閘門歸還。
使用邊界與維護：屏障、短期工作與合成資料由本案例持有，等待所有工作返回再釋放。無外部服務、
背景工作或真實 D365，結果證明 SDK 請求契約與合成交易行為，正式競爭仍須測試組織驗證。
*/
using System.ServiceModel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定撤權的教會邊界、資料庫版本約束及同筆稽核。</summary>
public sealed class RoleAssignmentWriteTests
{
    /// <summary>同時撤銷不同管理員時，共用教會版本只能讓其中一筆提交，重讀後也不能移除最後一筆。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Roles_ConcurrentRevocations_KeepOneAdministrator(bool existingRevision)
    {
        var fixture = new Fixture(existingRevision);
        using var barrier = new Barrier(2);
        var operations = fixture.Assignments.Select(assignment =>
            Task.Run(() => Record.Exception(() => fixture.Revoke(fixture.CreateSdk(barrier), assignment)))).ToArray();
        var results = await Task.WhenAll(operations);
        Assert.Single(results, exception => exception is null);
        Assert.IsType<FaultException<OrganizationServiceFault>>(Assert.Single(results, exception => exception is not null));
        Assert.Equal(1, fixture.Commits);

        var remaining = Assert.Single(fixture.Assignments);
        Assert.Throws<LastChurchAdministratorException>(() => fixture.Revoke(fixture.CreateSdk(), remaining));
        Assert.Equal(1, fixture.Commits);
    }

    /// <summary>目標會友交叉教會時，在讀取管理名冊及提交前拒絕。</summary>
    [Fact]
    public void Roles_Revocation_RejectsForeignMemberBeforeTransaction()
    {
        var fixture = new Fixture(true);
        Assert.Throws<TenantSettingsPermissionDeniedException>(() =>
            fixture.Revoke(fixture.CreateSdk(foreignMember: true), fixture.Assignments[0]));
        Assert.Equal(0, fixture.Commits);
        Assert.Equal(2, fixture.Assignments.Length);
    }

    /// <summary>Host 只有在 F8 教會級 Update 與 WhoAmI 組織吻合時才提交。確認租約先歸還，排程逾時仍僅提交一筆。</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Roles_HostRevocation_RevalidatesScopeBeforeWriting(bool tenantPermission, bool correctOrganization, bool schedulingTimeout)
    {
        var fixture = new Fixture(true);
        await fixture.RevokeThroughHostAsync(tenantPermission, correctOrganization, schedulingTimeout);
    }

    /// <summary>提交角色交易後立即派工。以相同原事件經合成排程與供應商確認，驗證一分鐘門檻及原列版本。</summary>
    [Fact]
    public async Task Roles_Change_MenuSyncWithin1Min() =>
        await new Fixture(true).RevokeAndConfirmMenuAsync();

    /// <summary>不同 Host 以同一資料來源重讀原意圖。只在原事件仍待辦時重排，從頭到尾只提交一筆撤權交易。</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("completed")]
    [InlineData("superseded")]
    [InlineData("different-event")]
    public async Task Roles_RevocationRetry_UsesOnlyOriginalPendingIntent(string scenario)
    {
        await new Fixture(true).ReplayRevocationAsync(scenario);
    }

    /// <summary>舊表單的角色世代不能修改目前仍啟用的指派。合成 SDK 保留完整名冊，並核對零交易。</summary>
    [Fact]
    public void Roles_StaleTicketDoesNotRevokeCurrentAssignment()
    {
        var fixture = new Fixture(true);
        Assert.Throws<TenantSettingVersionConflictException>(() =>
            fixture.Revoke(fixture.CreateSdk(), fixture.Assignments[0], expectedRevision: 7));
        Assert.Equal(0, fixture.Commits);
        Assert.Equal(2, fixture.Assignments.Length);
    }

    /// <summary>單案擁有的合成 UTC 時鐘，依序推進交易後的等待，不建立計時器或背景工作。</summary>
    private sealed class RoleSyncTestClock : TimeProvider
    {
        private DateTimeOffset utcNow = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        /// <summary>取得單案目前時點，使提交、派工與供應商確認的時間可重現。</summary>
        public override DateTimeOffset GetUtcNow() => utcNow;

        /// <summary>在循序的合成排程或 LINE 確認中推進經過時間。</summary>
        internal void Advance(TimeSpan elapsed) => utcNow += elapsed;
    }

    /// <summary>模擬有交易唯一鍵及版本比對的組織，資料皆為單案合成識別。</summary>
    private sealed class Fixture(bool existingRevision)
    {
        private readonly object sync = new();
        private readonly Guid church = Guid.NewGuid();
        private readonly Guid organization = Guid.NewGuid();
        private readonly Guid actor = Guid.NewGuid();
        private readonly Guid role = Guid.NewGuid();
        private readonly Guid revisionId = Guid.NewGuid();
        private readonly Dictionary<Guid, Guid> active = new() { [Guid.NewGuid()] = Guid.NewGuid(), [Guid.NewGuid()] = Guid.NewGuid() };
        private readonly Dictionary<Guid, Guid> revoked = new();
        private readonly Dictionary<string, Entity> intents = new(StringComparer.Ordinal);
        private int version = existingRevision ? 8 : 0;

        /// <summary>用正式指派主鍵列出本案尚未撤銷的資料，僅於兩個寫入都已排空時讀取。</summary>
        internal Guid[] Assignments => active.Keys.ToArray();

        /// <summary>已原子模擬的撤權及稽核提交次數，呼叫端等待全部工作後讀取。</summary>
        internal int Commits { get; private set; }

        /// <summary>執行產品儲存程式，每次由伺服器的合成事件識別保護稽核。</summary>
        internal void Revoke(IOrganizationService sdk, Guid assignment, int? expectedRevision = null) =>
            D365RoleAssignmentStore.Revoke(sdk, organization, new Actor(actor, church, "GoodShepherd2"),
                assignment, Guid.NewGuid(), DateTimeOffset.UtcNow, default, expectedRevision);

        /// <summary>使用真實 Host 服務接合成 F8、資料租約與排程，核對派工鍵、前後順序及排程故障處理。</summary>
        internal async Task RevokeThroughHostAsync(bool tenantPermission, bool correctOrganization, bool schedulingTimeout)
        {
            var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
            access.Setup(policy => policy.AuthorizeAsync(new Actor(actor, church, "GoodShepherd2"), "new_roleassignment",
                    AccessOperation.Update, new DataScope(church, null, null), default))
                .ReturnsAsync(new AccessDecision(true, tenantPermission ? ScopeLevel.Tenant : ScopeLevel.Self, "synthetic"));
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(CreateSdk(correctOrganization: correctOrganization));
            lease.Setup(value => value.MarkFaulted());
            lease.Setup(value => value.Dispose());
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
            var eventId = Guid.NewGuid();
            var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
            var job = new JobKey("GoodShepherd2", "role-menu-sync", $"{church:N}-{eventId:N}");
            var scope = new JobScope("GoodShepherd2", organization, church);
            var target = Assignments[0];
            var payload = System.Text.Json.JsonSerializer.Serialize(new { ContactId = active[target], EventId = eventId });
            scheduler.Setup(value => value.ScheduleAsync(job, It.IsAny<DateTimeOffset>(), scope, payload, default))
                .Returns(() =>
                {
                    Assert.Equal(1, Commits);
                    lease.Verify(value => value.Dispose(), Times.Once());
                    return schedulingTimeout ? Task.FromException(new TimeoutException("合成 F4 回覆遺失")) : Task.CompletedTask;
                });
            var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization,
                new RoleMenuSyncSchedule(scheduler.Object, TimeProvider.System));
            Task Revoke() => host.RevokeRoleAssignmentAsync(new LiffActor(actor, church, []), target, eventId, default);

            if (!tenantPermission)
                await Assert.ThrowsAsync<TenantSettingsPermissionDeniedException>(Revoke);
            else if (!correctOrganization)
                await Assert.ThrowsAsync<InvalidOperationException>(Revoke);
            else if (schedulingTimeout)
                await Assert.ThrowsAsync<TimeoutException>(Revoke);
            else
                await Revoke();

            Assert.Equal(tenantPermission && correctOrganization ? 1 : 0, Commits);
            scheduler.Verify(value => value.ScheduleAsync(job, It.IsAny<DateTimeOffset>(), scope, payload, default),
                tenantPermission && correctOrganization ? Times.Once() : Times.Never());
            manager.Verify(value => value.Acquire(default), tenantPermission ? Times.Once() : Times.Never());
            lease.Verify(value => value.Dispose(), tenantPermission ? Times.Once() : Times.Never());
            lease.Verify(value => value.MarkFaulted(), tenantPermission && !correctOrganization ? Times.Once() : Times.Never());
        }

        /// <summary>在合成資料庫與供應商下貫通角色提交、F4 工作及條件完成。只借用同步 SDK，呼叫返回前全部歸還。</summary>
        internal async Task RevokeAndConfirmMenuAsync()
        {
            var scope = new JobScope("GoodShepherd2", organization, church);
            var channel = Guid.NewGuid();
            var eventId = Guid.NewGuid();
            var assignment = Assignments[0];
            var member = active[assignment];
            var settingKey = RoleMenuSyncIntentStore.SettingKey(member);
            var clock = new RoleSyncTestClock();
            var committedAt = clock.GetUtcNow();
            var sdk = Mock.Get(CreateSdk());
            sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "account")))
                .Returns(new EntityCollection([RoleMenuSyncIntentStoreTests.MakeAllocation(church, channel)]));
            sdk.Setup(x => x.Retrieve("new_tenantsetting", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) =>
                {
                    var intent = intents[settingKey];
                    Assert.Equal(intent.Id, id);
                    return intent;
                });

            var borrowed = 0;
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(x => x.Acquire(default)).Returns(() =>
            {
                Assert.Equal(0, borrowed++);
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(x => x.Service).Returns(sdk.Object);
                lease.Setup(x => x.Dispose()).Callback(() => Assert.Equal(1, borrowed--));
                return lease.Object;
            });
            var inGate = false;
            var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
            gate.Setup(x => x.RunAsync(scope, channel, It.IsAny<Func<CancellationToken, Task>>(), default))
                .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(async (_, _, run, token) =>
                {
                    Assert.Equal(0, borrowed);
                    inGate = true;
                    try { await run(token); }
                    finally { inGate = false; }
                    return true;
                });
            DateTimeOffset? confirmedAt = null;
            var menu = new RoleMenuSyncIntentStoreTests.TestSwitch((observedScope, observedChannel, contact, operation) =>
            {
                Assert.Equal(scope, observedScope);
                Assert.Equal(new MenuJobChannel(channel, "1234"), observedChannel);
                Assert.Equal(member, contact);
                Assert.Equal(eventId, operation);
                Assert.True(inGate);
                Assert.Equal(0, borrowed);
                Assert.Equal(0, intents[settingKey].GetAttributeValue<OptionSetValue>("statecode").Value);
                clock.Advance(TimeSpan.FromSeconds(29));
                confirmedAt = clock.GetUtcNow();
            });
            sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
            {
                var update = Assert.IsType<UpdateRequest>(request);
                var intent = intents[settingKey];
                Assert.True(inGate && confirmedAt.HasValue);
                Assert.Equal(intent.Id, update.Target.Id);
                Assert.Equal(intent.RowVersion, update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(1, update.Target.GetAttributeValue<OptionSetValue>("statecode").Value);
                intent["statecode"] = update.Target["statecode"];
                return new UpdateResponse();
            });

            var deployment = new SchedulingOptions("GoodShepherd2", organization,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
            var authority = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", "1234", ""));
            var handler = new RoleMenuSyncJob(deployment, authority, gate.Object, menu);
            var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
            var key = new JobKey(scope.Product, handler.Name, $"{church:N}-{eventId:N}");
            scheduler.Setup(x => x.ScheduleAsync(key, committedAt, scope, It.IsAny<string>(), default))
                .Returns<JobKey, DateTimeOffset, JobScope, string, CancellationToken>((_, _, scheduledScope, payload, token) =>
                {
                    Assert.Equal(1, Commits);
                    Assert.Equal(0, borrowed);
                    Assert.Equal(member, revoked[assignment]);
                    clock.Advance(TimeSpan.FromSeconds(30));
                    return handler.ExecuteAsync(scheduledScope, payload, token);
                });
            var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
            access.Setup(x => x.AuthorizeAsync(new Actor(actor, church, scope.Product), "new_roleassignment",
                    AccessOperation.Update, new DataScope(church, null, null), default))
                .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
            var host = new TenantSettingsHostService(access.Object, manager.Object, clock, organization,
                new RoleMenuSyncSchedule(scheduler.Object, clock));

            await host.RevokeRoleAssignmentAsync(new LiffActor(actor, church, []), assignment, eventId, default);

            var confirmationTime = Assert.IsType<DateTimeOffset>(confirmedAt);
            Assert.InRange(confirmationTime - committedAt, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1));
            Assert.Equal(1, intents[settingKey].GetAttributeValue<OptionSetValue>("statecode").Value);
            Assert.Equal(0, borrowed);
            Assert.False(inGate);
            Assert.Equal(1, menu.Calls);
        }

        /// <summary>第一個 Host 模擬 F4 回覆遺失，第二個 Host 經同一票證與新租約讀回已提交資料。無論待辦狀態均不再改寫角色。</summary>
        internal async Task ReplayRevocationAsync(string scenario)
        {
            var eventId = Guid.NewGuid();
            var target = Assignments[0];
            var caller = new LiffActor(actor, church, []);
            var tickets = new RoleChangeTickets(new EphemeralDataProtectionProvider(), organization);
            var operation = new RoleChangeOperation(eventId, 3, target, Guid.Empty, version);
            var originalTicket = tickets.Issue(caller, operation);
            var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
            access.Setup(policy => policy.AuthorizeAsync(new Actor(actor, church, "GoodShepherd2"), "new_roleassignment",
                    AccessOperation.Update, new DataScope(church, null, null), default))
                .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
            var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
            var job = new JobKey("GoodShepherd2", "role-menu-sync", $"{church:N}-{eventId:N}");
            var scope = new JobScope("GoodShepherd2", organization, church);
            var payload = System.Text.Json.JsonSerializer.Serialize(new { ContactId = active[target], EventId = eventId });
            scheduler.SetupSequence(value => value.ScheduleAsync(job, It.IsAny<DateTimeOffset>(), scope, payload, default))
                .ThrowsAsync(new TimeoutException("合成 F4 回覆遺失")).Returns(Task.CompletedTask);

            await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(originalTicket));
            var intent = Assert.Single(intents).Value;
            if (scenario == "completed")
                intent["statecode"] = new OptionSetValue(1);
            if (scenario == "superseded")
                intent["new_value"] = intent.GetAttributeValue<string>("new_value")
                    .Replace(eventId.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
            var retryTicket = scenario == "different-event"
                ? tickets.Issue(caller, operation with { EventId = Guid.NewGuid() }) : originalTicket;
            var result = await RunAsync(retryTicket);
            Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);

            Assert.Equal(1, Commits);
            scheduler.Verify(value => value.ScheduleAsync(job, It.IsAny<DateTimeOffset>(), scope, payload, default),
                scenario == "pending" ? Times.Exactly(2) : Times.Once());
            scheduler.VerifyNoOtherCalls();

            async Task<IResult> RunAsync(string ticket)
            {
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(value => value.Service).Returns(CreateSdk());
                lease.Setup(value => value.Dispose());
                var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
                manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
                var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization,
                    new RoleMenuSyncSchedule(scheduler.Object, TimeProvider.System));
                var context = new DefaultHttpContext();
                context.Items[LiffAuthenticationFilter.ActorItemKey] = caller;
                context.Request.Headers["X-Role-Change-Ticket"] = ticket;
                try { return await RoleEndpoints.ApplyChangeAsync(context, host, tickets); }
                finally { lease.Verify(value => value.Dispose(), Times.Once()); }
            }
        }

        /// <summary>同一教會的兩個 SDK 呼叫共享已提交資料，並用有界屏障安排版本競爭。</summary>
        internal IOrganizationService CreateSdk(Barrier? barrier = null, bool foreignMember = false, bool correctOrganization = true)
        {
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = correctOrganization ? organization : Guid.NewGuid(),
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            });
            sdk.Setup(x => x.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) => new Entity("contact", id)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["parentcustomerid"] = new EntityReference("account", foreignMember && id != actor ? Guid.NewGuid() : church)
                });
            sdk.Setup(x => x.Retrieve("new_roleassignment", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) =>
                {
                    lock (sync)
                    {
                        if (active.TryGetValue(id, out var member))
                            return MakeAssignment(id, member);
                        var row = MakeAssignment(id, revoked[id]);
                        row["statecode"] = new OptionSetValue(1);
                        return row;
                    }
                });
            sdk.Setup(x => x.Retrieve("new_role", role, It.IsAny<ColumnSet>())).Returns(new Entity("new_role", role)
            {
                ["new_tenantid"] = new EntityReference("account", church),
                ["new_isadmin"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
            sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
            {
                lock (sync)
                {
                    var query = Assert.IsType<QueryExpression>(request);
                    if (query.EntityName == "new_roleassignment")
                        return new EntityCollection(active.Select(pair => MakeAssignment(pair.Key, pair.Value)).ToList());
                    var key = Assert.IsType<string>(Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_settingkey").Values));
                    if (key.StartsWith("role-menu-sync-", StringComparison.Ordinal))
                        return new EntityCollection(intents.TryGetValue(key, out var intent) ? [intent] : []);
                    return new EntityCollection(version == 0 ? [] : [new Entity("new_tenantsetting", revisionId)
                    {
                        RowVersion = VersionText(),
                        ["new_tenantid"] = new EntityReference("account", church),
                        ["new_settingkey"] = D365RoleAssignmentStore.RevisionKey,
                        ["new_settingversion"] = version,
                        ["new_value"] = FormattableString.Invariant($"{{\"version\":{version},\"value\":{{}}}}")
                    }]);
                }
            });
            sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>()))
                .Returns<OrganizationRequest>(request => Metadata(Assert.IsType<RetrieveEntityRequest>(request).LogicalName));
            sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
            {
                var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
                if (barrier is not null)
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));

                lock (sync)
                {
                    Assert.Equal(4, transaction.Requests.Count);
                    var change = transaction.Requests[0];
                    if (change is UpdateRequest update)
                    {
                        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                        Assert.Equal(revisionId, update.Target.Id);
                        if (VersionText() != update.Target.RowVersion)
                            throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                                { ErrorCode = unchecked((int)0x80060882) });
                    }
                    else
                    {
                        var create = Assert.IsType<CreateRequest>(change);
                        Assert.Equal(church, create.Target.GetAttributeValue<EntityReference>("new_tenantid").Id);
                        Assert.Equal(D365RoleAssignmentStore.RevisionKey, create.Target.GetAttributeValue<string>("new_settingkey"));
                        if (version != 0)
                            throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                                { ErrorCode = unchecked((int)0x80060892), FaultedRequestIndex = 0 });
                    }
                    var removal = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, removal.ConcurrencyBehavior);
                    Assert.Equal("42", removal.Target.RowVersion);
                    Assert.Equal(1, removal.Target.GetAttributeValue<OptionSetValue>("statecode").Value);
                    Assert.Equal(-1, removal.Target.GetAttributeValue<OptionSetValue>("statuscode").Value);
                    var audit = Assert.IsType<CreateRequest>(transaction.Requests[2]).Target;
                    Assert.Equal("new_auditentry", audit.LogicalName);
                    Assert.Equal(removal.Target.Id.ToString("D"), audit.GetAttributeValue<string>("new_recordid"));
                    Assert.Equal(church, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
                    Assert.Equal(actor, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
                    var intent = Assert.IsType<CreateRequest>(transaction.Requests[3]).Target;
                    Assert.Equal(church, intent.GetAttributeValue<EntityReference>("new_tenantid").Id);
                    Assert.Equal($"role-menu-sync-{active[removal.Target.Id]:N}", intent.GetAttributeValue<string>("new_settingkey"));
                    Assert.Contains(audit.GetAttributeValue<string>("new_eventid"), intent.GetAttributeValue<string>("new_value"), StringComparison.Ordinal);
                    revoked.Add(removal.Target.Id, active[removal.Target.Id]);
                    Assert.True(active.Remove(removal.Target.Id));
                    intent.RowVersion = "43";
                    intent["statecode"] = new OptionSetValue(0);
                    intents.Add(intent.GetAttributeValue<string>("new_settingkey"), intent);
                    version++;
                    Commits++;
                    return new ExecuteTransactionResponse();
                }
            });
            return sdk.Object;
        }

        /// <summary>用合成權威查閱及聯結欄表示一筆有效的本教會管理員指派。</summary>
        private Entity MakeAssignment(Guid id, Guid member) => new("new_roleassignment", id)
        {
            RowVersion = "42",
            ["new_contactid"] = new EntityReference("contact", member),
            ["new_roleid"] = new EntityReference("new_role", role),
            ["statecode"] = new OptionSetValue(0),
            ["member.contactid"] = new AliasedValue("contact", "contactid", member),
            ["member.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid", new EntityReference("account", church)),
            ["member.statecode"] = new AliasedValue("contact", "statecode", new OptionSetValue(0)),
            ["role.new_roleid"] = new AliasedValue("new_role", "new_roleid", role),
            ["role.new_tenantid"] = new AliasedValue("new_role", "new_tenantid", new EntityReference("account", church)),
            ["role.new_isadmin"] = new AliasedValue("new_role", "new_isadmin", new OptionSetValue(100000001)),
            ["role.statecode"] = new AliasedValue("new_role", "statecode", new OptionSetValue(0))
        };

        /// <summary>由合成交易版本產生條件式更新需要的 SDK 列版本。</summary>
        private string VersionText() => version.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>模擬已發布的教會版本與稽核鍵，禁止依工作輸入改用其他資料表。</summary>
        private static RetrieveEntityResponse Metadata(string entity)
        {
            var key = entity switch
            {
                "new_tenantsetting" => new EntityKeyMetadata { LogicalName = "new_ak_tenantsetting", KeyAttributes = ["new_tenantid", "new_settingkey"] },
                "new_auditentry" => new EntityKeyMetadata { LogicalName = "new_ak_auditevent", KeyAttributes = ["new_tenantid", "new_eventid"] },
                _ => throw new InvalidOperationException("Unexpected synthetic metadata request.")
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata { LogicalName = entity };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
            return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
        }
    }
}
