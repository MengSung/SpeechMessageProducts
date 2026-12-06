/*
檔案整體說明
目的與定位：驗證 G2-1 所消費的 Dataverse 簽到事件權威，從已驗事件取得正式 Contact、教會與小組。
主要功能與流程：用真實事件封裝、租約防護、配發與牧養歸屬程式，僅替換 SDK 與其管理器；
透過錯頻道、異機構、重複有效綁定、取消、原始查詢故障及清理故障，斷言不交付錯誤範圍，
同時核對正常小組與未有效歸屬的差異，及每筆租約故障後淘汰再歸還。
使用邊界與維護：識別碼皆為每案合成，所有替身與事件文件只由當次測試建立，文件在封裝時釋放，
後續驗證確認 SDK 歸還次數，不啟動主機、部署、資料庫連線、LINE 請求或背景工作。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>離線核對簽到權威會驗原事件、租戶配發、Contact 與牧養關聯，並於返回前完成租約歸還。</summary>
public sealed class D365CheckInEventAuthorityTests
{
    private const string Subject = "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OriginalChannel = "456";

    /// <summary>僅同教會啟用的牧養節點能交付小組，跨教會、停用或無小組時仍可交付已驗會友。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign-group")]
    [InlineData("disabled-group")]
    [InlineData("no-group")]
    public async Task ResolvesOnlyAuthoritativeMemberAndGroup(string group)
    {
        var fixture = new Fixture();
        if (group == "no-group")
            fixture.Candidate.Attributes.Remove("new_cell_list_contact");
        else if (group == "foreign-group")
            fixture.Node["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        else if (group == "disabled-group")
            fixture.List["statecode"] = new OptionSetValue(1);

        var result = await fixture.Authority.ResolveAsync(Event(), Subject, default);

        Assert.Equal(new CheckInMember(new AttendanceScope(fixture.Organization, fixture.Church), fixture.Contact,
            group == "valid" ? fixture.Group : null), result);
        fixture.VerifyRelease();
    }

    /// <summary>頻道、事件來源與參數主體須精確相符，巢狀重複身分不能先查 Contact 再補驗。</summary>
    [Theory]
    [InlineData("999", "user", Subject, Subject, false)]
    [InlineData(OriginalChannel, "group", Subject, Subject, false)]
    [InlineData(OriginalChannel, "user", "Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Subject, false)]
    [InlineData(OriginalChannel, "user", Subject, Subject, true)]
    [InlineData(OriginalChannel, "user", "UAaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "UAaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    public async Task RefusesAnUnmatchedEventSourceBeforeBorrowing(string channel, string sourceType, string sourceSubject,
        string suppliedSubject, bool duplicate)
    {
        var fixture = new Fixture();

        Assert.Null(await fixture.Authority.ResolveAsync(Event(channel, sourceType, sourceSubject, duplicate),
            suppliedSubject, default));
        fixture.Manager.Verify(x => x.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>零筆、停用、新配發、停用配發或無此產品時不得發布會友與讀小組。</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("inactive-contact")]
    [InlineData("foreign-contact")]
    [InlineData("previous-channel")]
    [InlineData("inactive-channel")]
    [InlineData("other-channel-type")]
    public async Task FailsClosedForMissingOrChangedQualifications(string scenario)
    {
        var fixture = new Fixture();
        if (scenario == "none")
            fixture.Contacts = new EntityCollection([]);
        else if (scenario == "inactive-contact")
            fixture.Candidate["statecode"] = new OptionSetValue(1);
        else if (scenario == "foreign-contact")
            fixture.Candidate["new_lineid"] = "Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        else if (scenario == "previous-channel")
            fixture.Assignment["channel.new_linechannelid"] =
                new AliasedValue("new_linechannel", "new_linechannelid", Guid.NewGuid());
        else if (scenario == "inactive-channel")
            fixture.Assignment["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(1));
        else if (scenario == "other-channel-type")
            fixture.Assignment["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000000));

        Assert.Null(await fixture.Authority.ResolveAsync(Event(), Subject, default));
        fixture.Sdk.Verify(x => x.Retrieve("list", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.VerifyRelease();
    }

    /// <summary>相同資料庫 ID 或同教會另一筆有效 Contact 均視為投影衝突，保留例外供原流程診斷。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsDuplicateStableIdentityAndAmbiguousContact(bool repeatedIdentity)
    {
        var fixture = new Fixture();
        var second = new Entity("contact", repeatedIdentity ? fixture.Contact : Guid.NewGuid());
        foreach (var attribute in fixture.Candidate.Attributes)
            second[attribute.Key] = attribute.Value;
        fixture.Contacts = new EntityCollection([fixture.Candidate, second]);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.Authority.ResolveAsync(Event(), Subject, default));
        fixture.VerifyRelease(faulted: true);
    }

    /// <summary>同頻道跨教會共用 LINE 時，只採有效的 F6 目前選擇。選擇或候選改變即放棄發布。</summary>
    [Theory]
    [InlineData("selected")]
    [InlineData("no-selection")]
    [InlineData("foreign-selection")]
    [InlineData("changed-selection")]
    [InlineData("changed-binding")]
    public async Task ResolvesSharedLineSubjectOnlyWithStableF6Selection(string scenario)
    {
        var fixture = new Fixture();
        var secondChurch = Guid.NewGuid();
        var second = new Entity("contact", Guid.NewGuid());
        foreach (var attribute in fixture.Candidate.Attributes)
            second[attribute.Key] = attribute.Value;
        second["parentcustomerid"] = new EntityReference("account", secondChurch);
        second["tenant.accountid"] = new AliasedValue("account", "accountid", secondChurch);
        fixture.Contacts = new EntityCollection([fixture.Candidate, second]);

        var reads = 0;
        fixture.Selection.Setup(x => x.GetAsync("GoodShepherd2", OriginalChannel, Subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                reads++;
                fixture.Lease.Verify(x => x.Dispose(), Times.Once);
                if (reads > 1)
                    fixture.SecondLease.Verify(x => x.Dispose(), Times.Once);
                if (scenario == "changed-binding")
                    fixture.Contacts = new EntityCollection([fixture.Candidate]);
                return scenario switch
                {
                    "no-selection" => null,
                    "foreign-selection" => Guid.NewGuid(),
                    "changed-selection" when reads > 1 => second.Id,
                    _ => fixture.Contact
                };
            });

        var member = await fixture.Authority.ResolveAsync(Event(), Subject, default);

        if (scenario == "selected")
            Assert.Equal(new CheckInMember(new AttendanceScope(fixture.Organization, fixture.Church), fixture.Contact,
                fixture.Group), member);
        else
            Assert.Null(member);
        Assert.Equal(scenario is "selected" or "changed-selection" ? 2 : 1, reads);
        fixture.VerifyRelease();
        fixture.SecondLease.Verify(x => x.Dispose(),
            scenario is "no-selection" or "foreign-selection" ? Times.Never() : Times.Once());
    }

    /// <summary>並行重複交付兩個已驗主體，固定對應不同教會，斷言沒有跨事件投影且所有租約排空。</summary>
    [Fact]
    public async Task ConcurrentSubjectsStayInTheirChurchAndDrainLeases()
    {
        const string otherSubject = "Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var fixture = new Fixture();
        var otherChurch = Guid.NewGuid();
        var otherContact = Guid.NewGuid();
        var otherCandidate = new Entity("contact", otherContact)
        {
            ["new_lineid"] = otherSubject,
            ["parentcustomerid"] = new EntityReference("account", otherChurch),
            ["statecode"] = new OptionSetValue(0),
            ["tenant.accountid"] = new AliasedValue("account", "accountid", otherChurch),
            ["tenant.new_product"] = new AliasedValue("account", "new_product", "GoodShepherd2"),
            ["channel.new_linechannelid"] = fixture.Candidate["channel.new_linechannelid"]
        };
        var otherAssignment = new Entity("account", otherChurch);
        foreach (var attribute in fixture.Assignment.Attributes)
            otherAssignment[attribute.Key] = attribute.Value;
        var otherSlot = Guid.NewGuid();
        otherAssignment["new_channelslot"] = new EntityReference("new_channelslot", otherSlot);
        otherAssignment["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", otherSlot);
        otherAssignment["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", otherChurch));
        fixture.Sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
        {
            var request = Assert.IsType<QueryExpression>(query);
            return request.EntityName switch
            {
                "contact" when request.Criteria.Conditions.Any(condition => condition.AttributeName == "new_lineid" &&
                    Equals(Assert.Single(condition.Values), Subject)) => new EntityCollection([fixture.Candidate]),
                "contact" when request.Criteria.Conditions.Any(condition => condition.AttributeName == "new_lineid" &&
                    Equals(Assert.Single(condition.Values), otherSubject)) => new EntityCollection([otherCandidate]),
                "account" when Equals(Assert.Single(Assert.Single(request.Criteria.Conditions).Values), fixture.Church) =>
                    new EntityCollection([fixture.Assignment]),
                "account" when Equals(Assert.Single(Assert.Single(request.Criteria.Conditions).Values), otherChurch) =>
                    new EntityCollection([otherAssignment]),
                _ => throw new InvalidOperationException("未預期的合成隔離查詢。")
            };
        });
        var active = 0;
        var released = 0;
        fixture.Manager.Setup(x => x.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref active);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(x => x.Service).Returns(fixture.Sdk.Object);
            lease.Setup(x => x.Dispose()).Callback(() =>
            {
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref released);
            });
            return lease.Object;
        });

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = Enumerable.Range(0, 32).Select(async index =>
        {
            var subject = index % 2 == 0 ? Subject : otherSubject;
            var envelope = Event(user: subject);
            await gate.Task;
            return await fixture.Authority.ResolveAsync(envelope, subject, default);
        }).ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(events);

        for (var index = 0; index < results.Length; index++)
        {
            var expected = index % 2 == 0
                ? new CheckInMember(new AttendanceScope(fixture.Organization, fixture.Church), fixture.Contact, fixture.Group)
                : new CheckInMember(new AttendanceScope(fixture.Organization, otherChurch), otherContact, null);
            Assert.Equal(expected, results[index]);
        }

        Assert.Equal(0, active);
        Assert.Equal(32, released);
    }

    /// <summary>底層查詢例外保留同一物件，取消要等同步 SDK 返回後才淘汰與歸還。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DrainsLeaseAndPreservesQueryFailureOrCancellation(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture();
        var failure = new TimeoutException("Synthetic SDK timeout.");
        fixture.OnContacts = () =>
        {
            if (!cancel)
                throw failure;

            cancellation.Cancel();
            return fixture.Contacts;
        };

        if (cancel)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await fixture.Authority.ResolveAsync(Event(), Subject, cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(async () =>
                await fixture.Authority.ResolveAsync(Event(), Subject, cancellation.Token));
            Assert.Same(failure, error);
        }

        fixture.VerifyRelease(faulted: true);
    }

    /// <summary>即使候選完整，歸還故障也不可發布它。錯機構連線則在查詢候選前停止並淘汰。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsReleaseFailureAndMismatchedOrganization(bool wrongOrganization)
    {
        var fixture = new Fixture();
        var releaseFailure = new InvalidOperationException("Synthetic SDK cleanup failure.");
        if (wrongOrganization)
            fixture.Identity.Results["OrganizationId"] = Guid.NewGuid();
        else
            fixture.Lease.Setup(x => x.Dispose()).Throws(releaseFailure);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.Authority.ResolveAsync(Event(), Subject, default));

        if (wrongOrganization)
            fixture.Sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        else
            Assert.Same(releaseFailure, error);
        fixture.VerifyRelease(wrongOrganization);
    }

    /// <summary>使用與既有 Webhook envelope 一致的 JSON 形狀合成一次事件，文件在傳回複本前處置。</summary>
    private static WebhookEnvelope Event(string channel = OriginalChannel, string type = "user", string user = Subject,
        bool duplicate = false)
    {
        var source = $"\"type\":\"{type}\",\"userId\":\"{user}\"";
        if (duplicate)
            source += $",\"userId\":\"{user}\"";
        using var document = JsonDocument.Parse(
            $"{{\"type\":\"postback\",\"webhookEventId\":\"evt-check-in\",\"replyToken\":\"synthetic\",\"source\":{{{source}}}}}");
        return new WebhookEnvelope(channel, document.RootElement);
    }

    /// <summary>一次離線替身擁有固定合成列與租約，不重用其他測試的資料或連線。</summary>
    private sealed class Fixture
    {
        internal Guid Organization { get; } = Guid.NewGuid();
        internal Guid Church { get; } = Guid.NewGuid();
        internal Guid Contact { get; } = Guid.NewGuid();
        internal Guid Group { get; } = Guid.NewGuid();
        internal Entity Candidate { get; }
        internal Entity Assignment { get; }
        internal Entity List { get; }
        internal Entity Node { get; }
        internal EntityCollection Contacts { get; set; }
        internal Func<EntityCollection>? OnContacts { get; set; }
        internal WhoAmIResponse Identity { get; }
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        internal Mock<IClientLease> Lease { get; } = new(MockBehavior.Strict);
        internal Mock<IClientLease> SecondLease { get; } = new(MockBehavior.Strict);
        internal Mock<ICurrentTenantSelectionStore> Selection { get; } = new(MockBehavior.Strict);
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        internal D365CheckInEventAuthority Authority { get; }

        /// <summary>使用真實配發讀取器及 SDK 模擬建立本案例，配發投影提供相同 slot 的正向與反向關聯。</summary>
        internal Fixture()
        {
            var liff = new LiffOptions("123", OriginalChannel, "synthetic");
            var deployment = new SchedulingOptions("GoodShepherd2", Organization,
                "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
            var slot = Guid.NewGuid();
            var channel = Guid.NewGuid();
            var nodeId = Guid.NewGuid();
            Candidate = new Entity("contact", Contact)
            {
                ["new_lineid"] = Subject,
                ["parentcustomerid"] = new EntityReference("account", Church),
                ["statecode"] = new OptionSetValue(0),
                ["new_cell_list_contact"] = new EntityReference("list", Group),
                ["tenant.accountid"] = new AliasedValue("account", "accountid", Church),
                ["tenant.new_product"] = new AliasedValue("account", "new_product", "GoodShepherd2"),
                ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel)
            };
            Assignment = new Entity("account", Church)
            {
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0),
                ["new_channelslot"] = new EntityReference("new_channelslot", slot),
                ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
                ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", Church)),
                ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
                ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
                ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
                ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
                ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", OriginalChannel),
                ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
                ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
                ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0)),
                ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000001))
            };
            List = new Entity("list", Group)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", nodeId)
            };
            Node = new Entity("new_pastoralnode", nodeId)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_isactive"] = new OptionSetValue(100000001),
                ["new_tenantid"] = new EntityReference("account", Church)
            };
            Contacts = new EntityCollection([Candidate]);
            Identity = new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = Organization,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            };
            Sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(Identity);
            Sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(ReadRows);
            Sdk.Setup(x => x.Retrieve("list", Group, It.IsAny<ColumnSet>())).Returns(List);
            Sdk.Setup(x => x.Retrieve("new_pastoralnode", nodeId, It.IsAny<ColumnSet>())).Returns(Node);
            Lease.SetupGet(x => x.Service).Returns(Sdk.Object);
            Lease.Setup(x => x.MarkFaulted());
            Lease.Setup(x => x.Dispose());
            SecondLease.SetupGet(x => x.Service).Returns(Sdk.Object);
            SecondLease.Setup(x => x.MarkFaulted());
            SecondLease.Setup(x => x.Dispose());
            Manager.SetupSequence(x => x.Acquire(It.IsAny<CancellationToken>())).Returns(Lease.Object).Returns(SecondLease.Object);
            var channels = new MenuJobChannelAuthority(Manager.Object, deployment, liff);
            Authority = new D365CheckInEventAuthority(Manager.Object, channels, deployment, liff, Selection.Object);
        }

        /// <summary>合成 SDK 僅接受對原 LINE 使用者及固定教會配發的有界查詢。</summary>
        private EntityCollection ReadRows(QueryBase query)
        {
            var request = Assert.IsType<QueryExpression>(query);
            if (request.EntityName == "account")
            {
                Assert.Equal(Church, Assert.Single(request.Criteria.Conditions).Values[0]);
                return new EntityCollection([Assignment]);
            }

            Assert.Equal("contact", request.EntityName);
            Assert.InRange(request.TopCount.GetValueOrDefault(), 2, 129);
            HasEqual(request.Criteria, "new_lineid", Subject);
            HasEqual(request.Criteria, "statecode", 0);
            var tenant = Assert.Single(request.LinkEntities);
            Assert.Equal("account", tenant.LinkToEntityName);
            HasEqual(tenant.LinkCriteria, "new_product", "GoodShepherd2");
            var slot = Assert.Single(tenant.LinkEntities);
            Assert.Equal("new_channelslot", slot.LinkToEntityName);
            var channel = Assert.Single(slot.LinkEntities);
            Assert.Equal("new_linechannel", channel.LinkToEntityName);
            HasEqual(channel.LinkCriteria, "new_channelid", OriginalChannel);
            return OnContacts?.Invoke() ?? Contacts;
        }

        /// <summary>斷言實際查詢確實限制在預期的欄位與值，不能以替身固定回傳掩蓋失去隔離的條件。</summary>
        private static void HasEqual(FilterExpression filter, string field, object value)
        {
            var condition = Assert.Single(filter.Conditions, condition => condition.AttributeName == field);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            Assert.Equal(value, Assert.Single(condition.Values));
        }

        /// <summary>每筆借用同一測試租約恰歸還一次，只有不明故障或取消需要先淘汰。</summary>
        internal void VerifyRelease(bool faulted = false)
        {
            Lease.Verify(x => x.Dispose(), Times.Once);
            Lease.Verify(x => x.MarkFaulted(), faulted ? Times.Once() : Times.Never());
        }
    }
}
