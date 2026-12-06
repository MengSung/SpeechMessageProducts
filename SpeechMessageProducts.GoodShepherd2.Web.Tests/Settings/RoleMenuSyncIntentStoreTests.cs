/*
檔案整體說明
目的與定位：驗證 G1-6 宮格同步意圖以教會範圍、有界批次及正式列版本取件與完成。
主要功能與流程：合成 SDK 於讀取時注入異教會、重複、錯誤內容與分頁，完成時注入新版本競爭。
F4 案例覆蓋延期、待辦更新、配發改變及切換結果未明，核對租約及閘門歸還與條件更新順序。
週期恢復以合成 SDK 注入異產品、重複跨頁及排程逾時，驗證同教會派工鍵與資料租約的歸還。
使用邊界與維護：每個案例獨佔 SDK 替身及暫存列，測試結束後不保留任何記錄、租約或背景程序。
本檔只驗證合成 SDK 請求與結果的範圍，實機狀態轉移與寫入行為另依停寫放行後驗證。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定取件只交付完整範圍、完成只改當次讀到的列版本。</summary>
public sealed class RoleMenuSyncIntentStoreTests
{
    /// <summary>週期工作只派整批所有權均已核對的原事件，且第一筆派工故障時仍嘗試下一筆。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("scheduler-fault")]
    public async Task Recovery_OnlyDispatchesVerifiedIntentsAfterLeaseReturns(string scenario)
    {
        var org = Guid.NewGuid();
        var deployment = new SchedulingOptions("GoodShepherd2", org,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var events = new[] { (Church: Guid.NewGuid(), Contact: Guid.NewGuid(), Event: Guid.NewGuid()),
            (Church: Guid.NewGuid(), Contact: Guid.NewGuid(), Event: Guid.NewGuid()) };
        var rows = events.Select(value =>
        {
            var row = MakeRow(value.Church, value.Contact, value.Event, "fresh");
            row["church.accountid"] = new AliasedValue("account", "accountid", value.Church);
            row["church.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001));
            row["church.new_istesttenant"] = new AliasedValue("account", "new_istesttenant", new OptionSetValue(100000001));
            row["church.new_product"] = new AliasedValue("account", "new_product", "GoodShepherd2");
            row["church.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0));
            return row;
        }).ToArray();
        if (scenario == "foreign")
            rows[1]["church.new_product"] = new AliasedValue("account", "new_product", "another-product");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection { ["OrganizationId"] = org, ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid() }
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(64, query.PageInfo.Count);
            Assert.Equal("new_tenantsettingid", Assert.Single(query.Orders).AttributeName);
            Assert.Contains(Assert.Single(query.LinkEntities).LinkCriteria.Conditions,
                condition => condition.AttributeName == "new_istesttenant");
            if (query.PageInfo.PageNumber == 1)
                return new EntityCollection([rows[0]]) { MoreRecords = true, PagingCookie = "synthetic-next" };
            Assert.Equal(2, query.PageInfo.PageNumber);
            Assert.Equal("synthetic-next", query.PageInfo.PagingCookie);
            return new EntityCollection([scenario == "duplicate" ? rows[0] : rows[1]]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        lease.Setup(value => value.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        foreach (var (church, contact, eventId) in events)
        {
            var key = new JobKey("GoodShepherd2", "role-menu-sync", $"{church:N}-{eventId:N}");
            var scope = new JobScope("GoodShepherd2", org, church);
            var payload = System.Text.Json.JsonSerializer.Serialize(new { ContactId = contact, EventId = eventId });
            scheduler.Setup(value => value.ScheduleAsync(key, It.IsAny<DateTimeOffset>(), scope, payload, default))
                .Returns(() =>
                {
                    lease.Verify(value => value.Dispose(), Times.Once());
                    return scenario == "scheduler-fault" && church == events[0].Church
                        ? Task.FromException(new TimeoutException("合成排程逾時")) : Task.CompletedTask;
                });
        }
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));
        var handler = new RoleMenuSyncRecovery(deployment, manager.Object,
            new RoleMenuSyncSchedule(scheduler.Object, TimeProvider.System), diagnostics);
        var orgScope = new JobScope("GoodShepherd2", org, null);
        if (scenario is "matched" or "scheduler-fault")
        {
            await handler.ExecuteAsync(orgScope, "{}", default);
            scheduler.VerifyAll();
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(orgScope, "{}", default));
        }
        scheduler.VerifyNoOtherCalls();
        lease.Verify(value => value.Dispose(), Times.Once());
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never());
    }

    /// <summary>資料錯置或重複時不交付部分結果。後續頁存在時只回當次有界批次。</summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("paged")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("wrong-event-format")]
    [InlineData("wrong-version")]
    [InlineData("inactive")]
    public void Read_OnlyPublishesVerifiedPendingIntents(string scenario)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var row = MakeRow(church, contact, eventId, scenario);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(64, query.PageInfo.Count);
            Assert.Equal("new_tenantsettingid", Assert.Single(query.Orders).AttributeName);
            Assert.Equal(church, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_tenantid").Values));
            Assert.Equal(0, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "statecode").Values));
            return new EntityCollection(scenario == "duplicate" ? [row, row] : [row]) { MoreRecords = scenario == "paged" };
        });

        if (scenario is "fresh" or "paged")
        {
            var intent = Assert.Single(RoleMenuSyncIntentStore.ReadPending(sdk.Object, church, default));
            Assert.Equal(row.Id, intent.RowId);
            Assert.Equal(contact, intent.ContactId);
            Assert.Equal(eventId, intent.EventId);
            Assert.Equal("17", intent.RowVersion);
        }
        else
            Assert.Throws<InvalidOperationException>(() => RoleMenuSyncIntentStore.ReadPending(sdk.Object, church, default));
        sdk.Verify(x => x.Execute(It.IsAny<OrganizationRequest>()), Times.Never());
    }

    /// <summary>完成只送一次帶舊版本的停用，故障保留原例外並交後續工作查證。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complete_UsesTheReadVersionWithoutRetry(bool conflict)
    {
        var church = Guid.NewGuid();
        var row = MakeRow(church, Guid.NewGuid(), Guid.NewGuid(), "fresh");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns(new EntityCollection([row]));
        var intent = Assert.Single(RoleMenuSyncIntentStore.ReadPending(sdk.Object, church, default));
        var fault = new InvalidOperationException("模擬已被較新的意圖覆寫。");
        sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal("17", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(1, update.Target.GetAttributeValue<OptionSetValue>("statecode").Value);
            Assert.False(update.Target.Contains("new_value"));
            if (conflict)
                throw fault;
            return new UpdateResponse();
        });

        if (conflict)
            Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => RoleMenuSyncIntentStore.Complete(sdk.Object, intent, default)));
        else
            RoleMenuSyncIntentStore.Complete(sdk.Object, intent, default);
        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()), Times.Once());
    }

    /// <summary>
    /// 以合成配發與 F4 閘門驗證同教會作業。未確認切換、配發漂移、延期與舊事件都保留待辦。
    /// 供應商委派執行前必須歸還 D365 租約，完成寫入仍在同一閘門內。
    /// </summary>
    [Theory]
    [InlineData("confirmed", 1, 4, 1)]
    [InlineData("unknown", 1, 3, 0)]
    [InlineData("changed-channel", 1, 4, 0)]
    [InlineData("deferred", 0, 2, 0)]
    [InlineData("superseded", 0, 3, 0)]
    [InlineData("foreign-job", 0, 0, 0)]
    [InlineData("exact", 1, 4, 1)]
    [InlineData("exact-other-event", 0, 2, 0)]
    public async Task Handler_CompletesOnlyConfirmedCurrentWork(string scenario, int switches, int leases, int writes)
    {
        var church = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var scope = new JobScope("GoodShepherd2", scenario == "foreign-job" ? Guid.NewGuid() : organization, church);
        var row = MakeRow(church, contact, eventId, "fresh");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var borrowed = 0;
        var inGate = false;
        var confirmed = false;
        var reallocated = false;
        var original = new TimeoutException("合成供應商回覆遺失。");
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        manager.Setup(x => x.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Assert.Equal(0, borrowed++);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(x => x.Service).Returns(sdk.Object);
            lease.Setup(x => x.MarkFaulted());
            lease.Setup(x => x.Dispose()).Callback(() => Assert.Equal(1, borrowed--));
            return lease.Object;
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "account")
                return new EntityCollection([MakeAllocation(church, reallocated ? Guid.NewGuid() : channel)]);
            if (scenario.StartsWith("exact", StringComparison.Ordinal))
            {
                var key = Assert.Single(query.Criteria.Conditions, value => value.AttributeName == "new_settingkey");
                Assert.Equal(ConditionOperator.Equal, key.Operator);
                Assert.Equal(RoleMenuSyncIntentStore.SettingKey(contact), Assert.Single(key.Values));
            }
            return new EntityCollection([row]);
        });
        sdk.Setup(x => x.Retrieve(row.LogicalName, row.Id, It.IsAny<ColumnSet>())).Returns(() =>
        {
            Assert.True(inGate);
            if (scenario == "superseded")
                row.RowVersion = "18";
            return row;
        });
        sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
        {
            Assert.True(inGate);
            Assert.True(confirmed);
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal("17", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            return new UpdateResponse();
        });
        var gate = new Mock<IChannelJobGate>(MockBehavior.Strict);
        gate.Setup(x => x.RunAsync(scope, channel, It.IsAny<Func<CancellationToken, Task>>(), default))
            .Returns<JobScope, Guid, Func<CancellationToken, Task>, CancellationToken>(async (_, _, action, token) =>
            {
                Assert.Equal(0, borrowed);
                if (scenario == "deferred")
                    return false;
                inGate = true;
                try { await action(token); }
                finally { inGate = false; }
                return true;
            });
        var menu = new TestSwitch((observedScope, observedChannel, observedContact, observedEvent) =>
        {
            Assert.Equal(scope, observedScope);
            Assert.Equal(new MenuJobChannel(channel, "1234"), observedChannel);
            Assert.Equal(contact, observedContact);
            Assert.Equal(eventId, observedEvent);
            Assert.True(inGate);
            Assert.Equal(0, borrowed);
            if (scenario == "unknown")
                throw original;
            confirmed = true;
            reallocated = scenario == "changed-channel";
        });
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", "1234", ""));
        var handler = new RoleMenuSyncJob(deployment, authority, gate.Object, menu);
        var payload = scenario.StartsWith("exact", StringComparison.Ordinal)
            ? System.Text.Json.JsonSerializer.Serialize(new
            {
                ContactId = contact,
                EventId = scenario == "exact" ? eventId : Guid.NewGuid()
            })
            : "{}";

        if (scenario == "unknown")
            Assert.Same(original, await Assert.ThrowsAsync<TimeoutException>(() => handler.ExecuteAsync(scope, "{}", default)));
        else if (scenario is "changed-channel" or "foreign-job")
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, "{}", default));
        else
            await handler.ExecuteAsync(scope, payload, default);
        Assert.Equal(0, borrowed);
        Assert.False(inGate);
        manager.Verify(x => x.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(leases));
        Assert.Equal(switches, menu.Calls);
        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()), Times.Exactly(writes));
    }

    /// <summary>每案獨佔的切換替身，記錄實際借用次數並同步注入確認或原故障，不持有外部資源。</summary>
    internal sealed class TestSwitch(Action<JobScope, MenuJobChannel, Guid, Guid> observe) : IRoleMenuSyncSwitch
    {
        /// <summary>該案例交給替身的切換次數，包含結果未明的一次呼叫。</summary>
        internal int Calls { get; private set; }

        /// <summary>驗證呼叫範圍後回傳合成的已確認結果，或原樣傳回案例注入的故障。</summary>
        public Task ApplyAndConfirmAsync(JobScope scope, MenuJobChannel channel, Guid contactId, Guid eventId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            observe(scope, channel, contactId, eventId);
            return Task.CompletedTask;
        }
    }

    /// <summary>產生指定測試教會的合成配發，正式 Channel 與反向關聯取自單一來源。</summary>
    internal static Entity MakeAllocation(Guid church, Guid channel)
    {
        var slot = Guid.NewGuid();
        return new Entity("account", church)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", church)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "1234"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
    }

    /// <summary>提供不含真實身分的投影。每案可獨立替換一個範圍或格式限制。</summary>
    private static Entity MakeRow(Guid church, Guid contact, Guid eventId, string scenario) => new("new_tenantsetting", Guid.NewGuid())
    {
        RowVersion = "17",
        ["new_tenantid"] = new EntityReference("account", scenario == "foreign" ? Guid.NewGuid() : church),
        ["new_settingkey"] = $"role-menu-sync-{contact:N}",
        ["new_settingversion"] = 2,
        ["statecode"] = new OptionSetValue(scenario == "inactive" ? 1 : 0),
        ["new_value"] = System.Text.Json.JsonSerializer.Serialize(new
        {
            version = scenario == "wrong-version" ? 1 : 2,
            value = new { contactId = contact, eventId = scenario == "wrong-event-format" ? "無效" : eventId.ToString("D") }
        })
    };
}
