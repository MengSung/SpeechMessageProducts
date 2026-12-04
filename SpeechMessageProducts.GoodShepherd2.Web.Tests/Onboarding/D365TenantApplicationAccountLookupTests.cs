/*
 * 檔案整體說明
 * 目的與定位：驗證 C-032 開通案件與教會帳戶的替代鍵查找，供 G1-2 接入帳戶配發前核對。
 * 主要流程：以單一合成 SDK 租約執行真實查找轉接器，驗證帳戶查找使用指向正式案件的 EntityReference。
 * 失敗與驗證：注入查無鍵、錯案件、錯實體及錯產品。只有明確查無才回空值，其餘不相符結果須拒絕並淘汰租約。
 * 資源與隔離：每案例獨佔 mock、計數與關閉輸出的診斷 owner，只允許一次唯讀 SDK 呼叫，結束時由 xUnit 排空並釋放診斷。
 * 故障測試確認標記及歸還各嘗試一次、依序清理，且保留查詢逾時與原取消權杖。只有歸還失敗時，不得交付帳戶。
 */
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護帳戶查找使用權威案件 Lookup，且拒絕跨案件或跨產品資料。</summary>
public sealed class D365TenantApplicationAccountLookupTests : IAsyncLifetime, IAsyncDisposable
{
    private readonly ExceptionDiagnostics diagnostics = new(
        Path.Combine(Path.GetTempPath(), "gs2-account-lookup-" + Guid.NewGuid().ToString("N")),
        outputOptions: new(false, false));

    /// <summary>診斷 owner 已由當次測試實例建立，兩個輸出皆關閉，無需啟動傳輸或工作。</summary>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>每案例離開時等待診斷 owner 完成清理，避免留下跨案例的狀態。</summary>
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    /// <summary>釋放當次測試獨有的診斷資源，並讓 xUnit 等待相同的清理路徑。</summary>
    public ValueTask DisposeAsync() => diagnostics.DisposeAsync();

    /// <summary>以正式案件 Lookup 組成 SDK 替代鍵，回傳驗過的帳戶 ID 並歸還租約。</summary>
    [Fact]
    public void FindByApplication_UsesLookupAlternateKey()
    {
        Guid applicationId = Guid.NewGuid();
        var row = Account(applicationId);
        var owned = Fixture(_ => new RetrieveResponse { Results = { ["Entity"] = row } }, applicationId);

        Assert.Equal(row.Id, owned.Lookup.FindByApplication(applicationId, CancellationToken.None));
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Never);
    }

    /// <summary>只有 Dataverse 明確回覆無此替代鍵時才回空值並歸還正常租約。</summary>
    [Fact]
    public void FindByApplication_UnresolvedKeyIsAbsent()
    {
        Guid applicationId = Guid.NewGuid();
        var owned = Fixture(_ => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060891) }), applicationId);

        Assert.Null(owned.Lookup.FindByApplication(applicationId, CancellationToken.None));
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Never);
    }

    /// <summary>查詢逾時之後故障標記及歸還皆拋錯，仍只借一次且向呼叫端保留原始逾時。</summary>
    [Fact]
    public void FindByApplication_SecondaryCleanupFailuresPreserveTimeout()
    {
        Guid applicationId = Guid.NewGuid();
        var timeout = new TimeoutException("Synthetic account lookup timeout.");
        var owned = Fixture(_ => throw timeout, applicationId);
        var cleanupCalls = new List<string>();
        owned.Lease.Setup(item => item.MarkFaulted()).Callback(() =>
        {
            cleanupCalls.Add("fault");
            throw new InvalidOperationException("Synthetic eviction failure.");
        });
        owned.Lease.Setup(item => item.Dispose()).Callback(() =>
        {
            cleanupCalls.Add("release");
            throw new InvalidOperationException("Synthetic release failure.");
        });

        Assert.Same(timeout, Assert.Throws<TimeoutException>(() =>
            owned.Lookup.FindByApplication(applicationId, CancellationToken.None)));
        Assert.Collection(cleanupCalls, call => Assert.Equal("fault", call), call => Assert.Equal("release", call));
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Once);
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>查無案件後已發生呼叫端取消，即使歸還失敗也保留原取消權杖，不淘汰正常 SDK。</summary>
    [Fact]
    public void FindByApplication_WhenMissingAndCancelledPreservesCallerToken()
    {
        using var cancellation = new CancellationTokenSource();
        Guid applicationId = Guid.NewGuid();
        var owned = Fixture(_ =>
        {
            cancellation.Cancel();
            throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060891) });
        }, applicationId, cancellation.Token);
        owned.Lease.Setup(item => item.Dispose()).Throws(new InvalidOperationException("Synthetic release failure."));

        var observed = Assert.ThrowsAny<OperationCanceledException>(() =>
            owned.Lookup.FindByApplication(applicationId, cancellation.Token));
        Assert.Equal(cancellation.Token, observed.CancellationToken);
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Never);
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>只在歸還失敗時保留該失敗，呼叫端不會收到表面成功的帳戶識別。</summary>
    [Fact]
    public void FindByApplication_ReleaseFailureDoesNotPublishAccount()
    {
        Guid applicationId = Guid.NewGuid();
        var row = Account(applicationId);
        var owned = Fixture(_ => new RetrieveResponse { Results = { ["Entity"] = row } }, applicationId);
        var release = new InvalidOperationException("Synthetic release failure.");
        owned.Lease.Setup(item => item.Dispose()).Throws(release);

        Assert.Same(release, Assert.Throws<InvalidOperationException>(() =>
            owned.Lookup.FindByApplication(applicationId, CancellationToken.None)));
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Never);
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>注入非本案件、非本產品或非測試教會的讀回，均不得視為可重用的帳戶。</summary>
    [Theory]
    [InlineData("reference")]
    [InlineData("logicalName")]
    [InlineData("product")]
    [InlineData("testTenant")]
    public void FindByApplication_IncompatibleReadbackFailsClosed(string fault)
    {
        Guid applicationId = Guid.NewGuid();
        var row = Account(applicationId);
        switch (fault)
        {
            case "reference":
                row["new_applicationid"] = new EntityReference("new_tenantapplication", Guid.NewGuid());
                break;
            case "logicalName":
                row["new_applicationid"] = new EntityReference("contact", applicationId);
                break;
            case "product":
                row["new_product"] = "SyntheticOtherProduct";
                break;
            case "testTenant":
                row["new_istesttenant"] = new OptionSetValue(100000000);
                break;
        }
        var owned = Fixture(_ => new RetrieveResponse { Results = { ["Entity"] = row } }, applicationId);

        Assert.Throws<InvalidOperationException>(() => owned.Lookup.FindByApplication(applicationId, CancellationToken.None));
        owned.Lease.Verify(item => item.MarkFaulted(), Times.Once);
        owned.Lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>以真實 SDK 物件檢查唯一的鍵欄位與參照型別，無法藉欄位名稱相同接受字串鍵。</summary>
    private (D365TenantApplicationAccountLookup Lookup, Mock<IClientLease> Lease) Fixture(
        Func<RetrieveRequest, RetrieveResponse> result, Guid applicationId, CancellationToken ct = default)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            var retrieve = Assert.IsType<RetrieveRequest>(request);
            Assert.Equal("account", retrieve.Target.LogicalName);
            Assert.Equal(Guid.Empty, retrieve.Target.Id);
            var key = Assert.Single(retrieve.Target.KeyAttributes);
            Assert.Equal("new_applicationid", key.Key);
            var reference = Assert.IsType<EntityReference>(key.Value);
            Assert.Equal("new_tenantapplication", reference.LogicalName);
            Assert.Equal(applicationId, reference.Id);
            Assert.Empty(reference.KeyAttributes);
            return result(retrieve);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(item => item.Service).Returns(service.Object);
        lease.Setup(item => item.Dispose());
        lease.Setup(item => item.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(ct)).Returns(lease.Object);
        return (new D365TenantApplicationAccountLookup(manager.Object, diagnostics), lease);
    }

    /// <summary>建立本產品正常的合成測試教會投影，所有 ID 只存活於該測試。</summary>
    private static Entity Account(Guid applicationId) => new("account", Guid.NewGuid())
    {
        ["new_applicationid"] = new EntityReference("new_tenantapplication", applicationId),
        ["new_product"] = "GoodShepherd2",
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001),
        ["statecode"] = new OptionSetValue(0)
    };
}
