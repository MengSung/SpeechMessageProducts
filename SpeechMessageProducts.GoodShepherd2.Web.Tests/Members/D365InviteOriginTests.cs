/*
檔案整體說明
目的與定位：驗證 G1-7 從首次邀請找出原教會的 D365 唯讀投影。測試主體沒有 Contact 或已選教會。
主要功能與流程：合成 SDK 依輸入雜湊返回原邀請，再交給實際 Channel 權威檢查教會與配發。
注入舊列、異頻道、配發移轉、重複列、錯雜湊、取消與 SDK 故障，確認沒有越界歸屬或交易寫入。
使用邊界與維護：每個測試擁有獨立的 SDK 與租約替身，對照返回前的歸還／故障順序。兩教會測試
並行共用權威物件，故意用同一公開頻道與不同邀請核對隔離。無實際 D365、LINE、秘密或後續寫入。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護共同頻道上原邀請的正式教會來源，以及每次唯讀的資源釋放。</summary>
public sealed class D365InviteOriginTests
{
    private const string Messaging = "1234";
    private static readonly string FirstHash = new('A', 64);
    private static readonly string SecondHash = new('B', 64);

    /// <summary>兩教會共用同一 Channel；各原邀請只能帶回自己的正式教會及列版本，禁止依登入選擇猜教會。</summary>
    [Fact]
    public async Task OriginalInvite_ConcurrentChurchesOnSameChannel_ResolveOnlyTheirOwnScope()
    {
        var channel = Guid.NewGuid();
        var first = Invite(FirstHash, Guid.NewGuid(), channel);
        var second = Invite(SecondHash, Guid.NewGuid(), channel);
        var (authority, leases) = Configure(channel, [first, second]);

        var results = await Task.WhenAll(
            Task.Run(() => authority.ReadInviteOrigin(Messaging, FirstHash, default)),
            Task.Run(() => authority.ReadInviteOrigin(Messaging, SecondHash, default)));

        Assert.Equal(new InviteScope(first.GetAttributeValue<EntityReference>("new_tenantid").Id, channel),
            Assert.IsType<InviteOrigin>(results[0]).Scope);
        Assert.Equal(new InviteScope(second.GetAttributeValue<EntityReference>("new_tenantid").Id, channel),
            Assert.IsType<InviteOrigin>(results[1]).Scope);
        Assert.Equal(first.Id, results[0]!.InviteId);
        Assert.Equal(second.Id, results[1]!.InviteId);
        Assert.Equal("42", results[0]!.RowVersion);
        Assert.Equal(2, leases.Count);
        Assert.All(leases, lease => Assert.Equal("dispose", Assert.Single(lease)));
    }

    /// <summary>錯頻道、未發碼、舊列、重複、雜湊或版本不一致均不能選定教會；來源故障必須標記並歸還租約。</summary>
    [Theory]
    [InlineData("public-channel", false)]
    [InlineData("invalid-digest", false)]
    [InlineData("no-row", true)]
    [InlineData("legacy", true)]
    [InlineData("wrong-channel", true)]
    [InlineData("moved", true)]
    [InlineData("duplicate", true)]
    [InlineData("wrong-digest", true)]
    [InlineData("no-version", true)]
    [InlineData("source-fault", true)]
    [InlineData("cancelled", false)]
    public void OriginalInvite_RejectsUnprovenOriginAndDrainsLease(string scenario, bool borrowed)
    {
        var channel = Guid.NewGuid();
        var invite = Invite(FirstHash, Guid.NewGuid(), channel);
        if (scenario == "legacy") invite.Attributes.Remove("new_channelid");
        if (scenario == "wrong-channel") invite["new_channelid"] = new EntityReference("new_linechannel", Guid.NewGuid());
        if (scenario == "wrong-digest") invite["new_codehash"] = SecondHash;
        if (scenario == "no-version") invite.RowVersion = null;
        Entity[] rows = scenario switch { "no-row" => [], "duplicate" => [invite, invite], _ => [invite] };
        var (authority, leases) = Configure(channel, rows, scenario);
        using var cancellation = new CancellationTokenSource();
        if (scenario == "cancelled") cancellation.Cancel();

        if (scenario == "cancelled")
            Assert.Throws<OperationCanceledException>(() => authority.ReadInviteOrigin(Messaging, FirstHash, cancellation.Token));
        else if (scenario == "source-fault")
            Assert.Throws<InvalidOperationException>(() => authority.ReadInviteOrigin(Messaging, FirstHash, default));
        else
            Assert.Null(authority.ReadInviteOrigin(scenario == "public-channel" ? "9999" : Messaging,
                scenario == "invalid-digest" ? "clear-code" : FirstHash, default));

        if (!borrowed)
            Assert.Empty(leases);
        else
            Assert.Equal(scenario == "source-fault" ? "fault,dispose" : "dispose", string.Join(",", Assert.Single(leases)));
    }

    /// <summary>用實際入口及權威投影，只把 SDK 與連線池換成每個呼叫獨占的合成租約。未宣告的查詢或寫入立即失敗。</summary>
    private static (MenuJobChannelAuthority, System.Collections.Concurrent.ConcurrentBag<List<string>>) Configure(
        Guid channel, Entity[] invites, string? scenario = null)
    {
        var organization = Guid.NewGuid();
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var lifecycle = new System.Collections.Concurrent.ConcurrentBag<List<string>>();
        manager.Setup(value => value.Acquire(default)).Returns(() =>
        {
            var releases = new List<string>();
            lifecycle.Add(releases);
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
            {
                Results = new ParameterCollection { ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid() }
            });
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
            {
                Assert.Empty(releases);
                var query = Assert.IsType<QueryExpression>(request);
                Assert.Equal(2, query.TopCount);
                var condition = Assert.Single(query.Criteria.Conditions);
                Assert.Equal(ConditionOperator.Equal, condition.Operator);
                var value = Assert.Single(condition.Values);
                if (query.EntityName == "new_memberinvite")
                {
                    Assert.Equal("new_codehash", condition.AttributeName);
                    if (scenario == "source-fault") throw new InvalidOperationException("合成讀取失敗");
                    return new EntityCollection(scenario == "wrong-digest"
                        ? invites.ToList()
                        : invites.Where(row => Equals(row["new_codehash"], value)).ToList());
                }

                Assert.Equal("account", query.EntityName);
                Assert.Equal("accountid", condition.AttributeName);
                var church = Assert.IsType<Guid>(value);
                Assert.Contains(invites, row => row.GetAttributeValue<EntityReference>("new_tenantid").Id == church);
                return new EntityCollection([Account(church, scenario == "moved" ? Guid.NewGuid() : channel)]);
            });
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(sdk.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => releases.Add("fault"));
            lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
            return lease.Object;
        });
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        return (new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("5678", Messaging, "1234-abcd")), lifecycle);
    }

    /// <summary>合成已發布欄位的原邀請。刻意不提供 Contact，第一次兌換不得依賴既有綁定。</summary>
    private static Entity Invite(string hash, Guid church, Guid channel) => new("new_memberinvite", Guid.NewGuid())
    {
        RowVersion = "42",
        ["new_codehash"] = hash,
        ["new_tenantid"] = new EntityReference("account", church),
        ["new_channelid"] = new EntityReference("new_linechannel", channel)
    };

    /// <summary>合成真實聯結形狀並明列租戶與頻道反向投影，任一辨識欄位都必須由產品核對。</summary>
    private static Entity Account(Guid church, Guid channel)
    {
        var slot = Guid.NewGuid();
        return new Entity("account", church)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_product"] = "GoodShepherd2",
            ["new_lifecyclestatus"] = new OptionSetValue(100000003),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", church)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", Messaging),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
    }
}
