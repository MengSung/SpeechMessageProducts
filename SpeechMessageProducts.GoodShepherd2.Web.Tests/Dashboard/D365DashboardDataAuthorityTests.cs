/*
檔案整體說明
目的與定位：G4-4 D365 營運快照資料端的來源一致性安全回歸測試。
主要功能與流程：由合成組織與單次唯讀動作提供同一世代的名額及額度，檢查平台、資料版本及逐列主鍵。
使用邊界與維護：測試自行建立嚴格 SDK 替身，注入重複、錯誤綁定、分頁與取消，各路徑均核對租約歸還。
失敗處理與驗證：拒絕不完整來源，並驗證回傳純值不受原始 SDK 集合後續修改影響。全程離線，未呼叫實機。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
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
        var quotas = new EntityCollection { MoreRecords = fault == "page" };
        quotas.Entities.Add(new Entity("account", account) { ["Remaining"] = "0000000000000000005" });
        quotas.Entities.Add(new Entity(fault == "identity" ? "contact" : "account",
            fault == "duplicate" ? account : Guid.NewGuid())
        {
            ["Remaining"] = fault == "negative" ? "-000000000000000005" : "0000000000000000005"
        });
        var slots = new EntityCollection();
        slots.Entities.Add(new Entity("new_channelslot", Guid.NewGuid()));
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
                        ["Generation"] = fault == "generation" ? "1" : "0000000000000000001",
                        ["CapturedAtUtc"] = DateTime.UnixEpoch,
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
