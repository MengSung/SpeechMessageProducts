/*
檔案整體說明
目的與定位：驗證 G1-7 D365 邀請 Webhook 範圍解析器只把固定部署中的正式 Messaging Channel GUID 交給兌換服務。
主要功能與流程：以合成 WhoAmI 與 new_linechannel 查詢驗證租戶、公開 Channel、產品、類型及狀態，再核對邀請初次解析只帶 Channel、不猜教會。
故障注入與斷言：涵蓋錯誤公開鍵、非法 LINE 主體、重複 Channel、錯產品或停用 Channel，以及 SDK 例外；錯誤輸入不得開租約，異常須標記租約故障。
使用邊界與維護：每案擁有獨立 SDK 與 lease 替身，解析器返回後必須已釋放租約。測試不連 D365、LINE、SQL 或 User Secrets，不能取代已發布結構與 LiveGS2 讀回。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護未綁定的 LINE 使用者只能以已驗公開 Channel 找邀請，不從登入人或候選 Contact 推測教會。</summary>
public sealed class D365InviteWebhookScopeResolverTests
{
    private const string MessagingChannelKey = "1234";
    private const string LineUserId = "U0123456789abcdef0123456789abcdef";
    private static readonly string[] ChannelColumns =
        ["new_channelid", "new_product", "new_channeltype", "new_channelstatus", "statecode"];

    /// <summary>合法固定 Channel 只回空教會的 Channel scope，讓後續持久邀請以 codehash 唯一決定教會。</summary>
    [Fact]
    public async Task ResolveAsync_ReturnsVerifiedChannelWithoutGuessingChurch()
    {
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var (resolver, lifecycle) = Create(organization, channel, [ChannelRow(channel)]);

        var result = await resolver.ResolveAsync(MessagingChannelKey, LineUserId, CancellationToken.None);

        Assert.Equal(new InviteScope(Guid.Empty, channel), result);
        Assert.Equal("dispose", Assert.Single(lifecycle));
    }

    /// <summary>錯誤 Messaging 公開鍵或非法 subject 在取得租約前拒絕，避免把其他 Channel 的事件交給鎖定帳。</summary>
    [Theory]
    [InlineData("9999", LineUserId)]
    [InlineData(MessagingChannelKey, "U-not-a-line-user")]
    public async Task ResolveAsync_InvalidCallerShapeDoesNotAcquireLease(string messagingChannel, string lineUser)
    {
        var (resolver, lifecycle) = Create(Guid.NewGuid(), Guid.NewGuid(), []);

        var result = await resolver.ResolveAsync(messagingChannel, lineUser, CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(lifecycle);
    }

    /// <summary>Channel 投影必須唯一且符合固定產品、類型及啟用狀態，任何重複或錯配都不得回範圍。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("wrong-product")]
    [InlineData("wrong-type")]
    [InlineData("inactive")]
    public async Task ResolveAsync_UnprovenChannelIsRejected(string scenario)
    {
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var row = ChannelRow(channel);
        if (scenario == "wrong-product") row["new_product"] = "OtherProduct";
        if (scenario == "wrong-type") row["new_channeltype"] = new OptionSetValue(100000000);
        if (scenario == "inactive") row["statecode"] = new OptionSetValue(1);
        var rows = scenario == "duplicate" ? new[] { row, ChannelRow(channel) } : [row];
        var (resolver, lifecycle) = Create(organization, channel, rows);

        if (scenario == "duplicate")
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                resolver.ResolveAsync(MessagingChannelKey, LineUserId, CancellationToken.None).AsTask());
        else
            Assert.Null(await resolver.ResolveAsync(MessagingChannelKey, LineUserId, CancellationToken.None));

        Assert.Equal(scenario == "duplicate" ? "fault,dispose" : "dispose", string.Join(",", lifecycle));
    }

    /// <summary>SDK 例外須沿原路徑傳出並標記 lease，finally 仍要歸還同一短期資源。</summary>
    [Fact]
    public async Task ResolveAsync_SdkFailureMarksAndReleasesLease()
    {
        var organization = Guid.NewGuid();
        var (resolver, lifecycle) = Create(organization, Guid.NewGuid(), [], failQuery: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resolver.ResolveAsync(MessagingChannelKey, LineUserId, CancellationToken.None).AsTask());

        Assert.Equal("fault,dispose", string.Join(",", lifecycle));
    }

    /// <summary>以封閉合成 SDK 與固定組織組出解析器，未預期的讀取或寫入會使測試立即失敗。</summary>
    private static (D365InviteWebhookScopeResolver Resolver, List<string> Lifecycle) Create(
        Guid organization, Guid channelId, Entity[] rows, bool failQuery = false)
    {
        var lifecycle = new List<string>();
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(CancellationToken.None)).Returns(() =>
        {
            var service = new Mock<IOrganizationService>(MockBehavior.Strict);
            service.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = organization,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            });
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(queryBase =>
            {
                var query = Assert.IsType<QueryExpression>(queryBase);
                Assert.Equal("new_linechannel", query.EntityName);
                Assert.Equal(2, query.TopCount);
                Assert.Equal(ChannelColumns, query.ColumnSet.Columns);
                var condition = Assert.Single(query.Criteria.Conditions);
                Assert.Equal("new_channelid", condition.AttributeName);
                Assert.Equal(ConditionOperator.Equal, condition.Operator);
                Assert.Equal(MessagingChannelKey, Assert.IsType<string>(Assert.Single(condition.Values)));
                if (failQuery)
                    throw new InvalidOperationException("Synthetic Channel lookup failure.");
                return new EntityCollection(rows);
            });
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(service.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => lifecycle.Add("fault"));
            lease.Setup(value => value.Dispose()).Callback(() => lifecycle.Add("dispose"));
            return lease.Object;
        });

        var options = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        return (new D365InviteWebhookScopeResolver(manager.Object, options,
            new LiffOptions("5678", MessagingChannelKey, "1234-abcd")), lifecycle);
    }

    /// <summary>建立目前啟用的 GoodShepherd2 Messaging Channel 合成列，不提供教會或會友 Lookup。</summary>
    private static Entity ChannelRow(Guid id) => new("new_linechannel", id)
    {
        ["new_channelid"] = MessagingChannelKey,
        ["new_product"] = "GoodShepherd2",
        ["new_channeltype"] = new OptionSetValue(100000001),
        ["new_channelstatus"] = new OptionSetValue((int)DirectoryChannelStatus.Operating),
        ["statecode"] = new OptionSetValue(0)
    };
}
