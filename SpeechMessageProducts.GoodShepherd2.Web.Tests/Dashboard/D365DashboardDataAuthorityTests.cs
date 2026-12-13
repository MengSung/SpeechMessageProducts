/*
檔案整體說明
目的與定位：G4-4 D365 營運快照資料端的來源一致性安全回歸測試。
主要功能與流程：由合成組織與單次唯讀動作提供同一世代的名額及額度，檢查平台、資料版本及逐列主鍵。
使用邊界與維護：測試自行建立嚴格 SDK 替身，注入重複、錯誤綁定、分頁、非標準 UTC 時間字串、租戶或 Channel 主鍵不符及取消，各路徑均核對租約歸還。
失敗處理與驗證：拒絕不完整來源，並驗證固定 UTC 格式、測試教會旗標、名額狀態、owner 與 Channel Join 主鍵；回傳純值不受原始 SDK 集合後續修改影響。全程離線，未呼叫實機。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Dashboard;

/// <summary>保護 dashboard 在來源世代未核定時不得掃描或發布不一致數字。</summary>
public sealed class D365DashboardDataAuthorityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid PlatformAccount = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Published 快照只允許在同一 DataBindingId 內前進世代，重綁不可覆寫舊權威快照。</summary>
    [Fact]
    public void SnapshotTransition_RejectsDifferentDataBindingEvenWhenGenerationIsHigher()
    {
        var scope = new DashboardScope("GoodShepherd2", Organization, PlatformAccount);
        var current = new DashboardSnapshot(scope, Guid.Parse("22222222-2222-2222-2222-222222222222"), 8,
            DateTimeOffset.UnixEpoch, 10, 20);
        var next = current with
        {
            DataBindingId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Generation = 9
        };

        Assert.Throws<InvalidOperationException>(() => D365DashboardDataAuthority.ValidateTransition(current, next));
    }

    /// <summary>錯誤的平台範圍須在租用 SDK 之前拒絕，不能由外部傳入另一個平台帳戶。</summary>
    [Fact]
    public async Task WrongPlatformNeverAcquiresLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create(manager.Object).ReadSourcesAsync(Scope with { PlatformAccountId = Guid.NewGuid() }, default));
        manager.VerifyNoOtherCalls();
    }

    private static readonly Guid Binding = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DashboardScope Scope = new("GoodShepherd2", Organization, PlatformAccount);

    /// <summary>部署與來源均採固定測試組織，假連線字串僅供建構排程選項。</summary>
    private static D365DashboardDataAuthority Create(IDataverseConnectionManager manager) =>
        new(manager, new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new DashboardDataBinding(PlatformAccount, Binding));

    /// <summary>逐項破壞來源回執；完整回執須保留不同主鍵的相同數字，失敗與取消均只釋放一次租約。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("platform")]
    [InlineData("binding")]
    [InlineData("organization")]
    [InlineData("generation")]
    [InlineData("partial")]
    [InlineData("page")]
    [InlineData("duplicate")]
    [InlineData("count")]
    [InlineData("identity")]
    [InlineData("negative")]
    [InlineData("timestamp-offset")]
    [InlineData("timestamp-format")]
    [InlineData("fence-race")]
    [InlineData("fence-format")]
    [InlineData("tenant-product")]
    [InlineData("tenant-role")]
    [InlineData("tenant-test")]
    [InlineData("tenant-inactive")]
    [InlineData("slot-binding")]
    [InlineData("slot-status")]
    [InlineData("slot-owner")]
    [InlineData("slot-owner-id")]
    [InlineData("slot-channel-id")]
    [InlineData("slot-channel-product")]
    [InlineData("slot-channel-inactive")]
    [InlineData("slot-channel-status")]
    [InlineData("cancel")]
    public async Task ReadSourcesValidatesOneAtomicReceipt(string fault)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        using var stop = new CancellationTokenSource();
        manager.Setup(m => m.Acquire(stop.Token)).Returns(lease.Object);
        lease.SetupGet(l => l.Service).Returns(service.Object);
        lease.Setup(l => l.Dispose());
        service.Setup(s => s.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>()))
            .Returns(new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { UniqueName = "goodshepherd20", OrganizationId = Organization } }
            });
        var account = Guid.NewGuid();
        Entity TestAccount(Guid id) => new("account", id)
        {
            ["new_product"] = fault == "tenant-product" ? "OtherProduct" : "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(fault == "tenant-role" ? 100000000 : 100000001),
            ["new_istesttenant"] = new OptionSetValue(fault == "tenant-test" ? 100000000 : 100000001),
            ["statecode"] = new OptionSetValue(fault == "tenant-inactive" ? 1 : 0),
            ["Remaining"] = fault == "negative" ? "-000000000000000005" : "0000000000000000005"
        };
        var quotas = new EntityCollection { MoreRecords = fault == "page" };
        quotas.Entities.Add(TestAccount(account));
        quotas.Entities.Add(fault == "identity" ? new Entity("contact", Guid.NewGuid())
            : TestAccount(fault == "duplicate" ? account : Guid.NewGuid()));
        var slots = new EntityCollection();
        var slotChannelId = Guid.NewGuid();
        var slot = new Entity("new_channelslot", Guid.NewGuid())
        {
            ["new_tenant"] = new EntityReference("account", account),
            ["new_channel"] = new EntityReference("new_linechannel", slotChannelId),
            ["new_slotstatus"] = new OptionSetValue(fault == "slot-status" ? 100000000 : 100000001),
            ["statecode"] = new OptionSetValue(0),
            ["tenant.new_product"] = new AliasedValue("account", "new_product",
                fault == "slot-owner" ? "OtherProduct" : "GoodShepherd2"),
            ["tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
            ["tenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant", new OptionSetValue(100000001)),
            ["tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0)),
            ["tenant.accountid"] = new AliasedValue("account", "accountid",
                fault == "slot-owner-id" ? Guid.NewGuid() : account),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid",
                fault == "slot-channel-id" ? Guid.NewGuid() : slotChannelId),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product",
                fault == "slot-channel-product" ? "OtherProduct" : GoodShepherd2Product.Name),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode",
                new OptionSetValue(fault == "slot-channel-inactive" ? 1 : 0)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus",
                new OptionSetValue(fault == "slot-channel-status" ? (int)DirectoryChannelStatus.Disabled :
                    (int)DirectoryChannelStatus.Operating))
        };
        if (fault == "slot-binding") slot.Attributes.Remove("new_tenant");
        slots.Entities.Add(slot);
        service.Setup(s => s.Execute(It.Is<OrganizationRequest>(r => r.RequestName == "new_GS2ReadDashboardSources")))
            .Returns((OrganizationRequest request) =>
            {
                Assert.Equal(PlatformAccount.ToString("D"), request["PlatformId"]);
                Assert.Equal(Binding.ToString("D"), request["DataBindingId"]);
                if (fault == "cancel") stop.Cancel();
                return new OrganizationResponse
                {
                    Results =
                    {
                        ["OrganizationId"] = (fault == "organization" ? Guid.NewGuid() : Organization).ToString("D"),
                        ["PlatformId"] = (fault == "platform" ? Guid.NewGuid() : PlatformAccount).ToString("D"),
                        ["DataBindingId"] = (fault == "binding" ? Guid.NewGuid() : Binding).ToString("D"),
                        ["FenceBefore"] = fault == "generation" ? "1" : "0000000000000000001",
                        ["FenceAfter"] = fault switch
                        {
                            "generation" or "fence-format" => "1",
                            "fence-race" => "0000000000000000002",
                            _ => "0000000000000000001"
                        },
                        ["CapturedAtUtc"] = fault switch
                        {
                            "timestamp-offset" => "1970-01-01T00:00:00.0000000+00:00",
                            "timestamp-format" => "1970-01-01T00:00:00Z",
                            _ => "1970-01-01T00:00:00.0000000Z"
                        },
                        ["Complete"] = fault != "partial",
                        ["SlotCount"] = 1, ["QuotaCount"] = fault == "count" ? 3 : 2,
                        ["Slots"] = slots, ["Quotas"] = quotas
                    }
                };
            });
        var authority = Create(manager.Object);
        Task<DashboardSourceBatch> Read() => authority.ReadSourcesAsync(Scope, stop.Token);
        if (fault == "valid")
        {
            var batch = await Read();
            quotas.Entities.Clear();
            Assert.Equal(1, Assert.Single(batch.Slots).Count);
            Assert.Equal(2, batch.Quotas.Count);
            Assert.Equal(account, batch.Quotas[0].StableId);
            Assert.All(batch.Quotas, row => Assert.Equal(5, row.Count));
            Assert.Equal(DateTimeOffset.UnixEpoch, batch.CapturedAtUtc);
            Assert.Equal(1, batch.Generation);
        }
        else if (fault == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Read);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Read);
        lease.Verify(l => l.Dispose(), Times.Once);
        service.Verify(s => s.Execute(It.IsAny<OrganizationRequest>()), Times.Exactly(2));
    }
}
