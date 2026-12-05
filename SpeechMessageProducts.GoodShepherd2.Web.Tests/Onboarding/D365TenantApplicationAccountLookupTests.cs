/*
 * 檔案整體說明
 * 目的與定位：驗證 C-032 開通案件與教會帳戶的替代鍵查找，供 G1-2 接入帳戶配發前核對。
 * 主要流程：以單一合成 SDK 租約執行真實查找轉接器，驗證帳戶查找使用指向正式案件的 EntityReference。
 * 失敗與驗證：注入查無鍵、錯案件、錯實體及錯產品。只有明確查無才回空值，其餘不相符結果須拒絕並淘汰租約。
 * 資源與隔離：每案例獨佔 mock、計數與關閉輸出的診斷 owner，結束時由 xUnit 排空並釋放診斷。
 * 帳戶建立測試：合成 SDK 用原子資料列模擬同案件唯一鍵。兩個操作都必須讀到空值後才放行，確認最終只留下勝者。另注入提交後回應遺失、錯組織及未啟用索引。所有案例確認未對既有帳戶送出更新。
 * CX-001 測試另使用本案獨有的合成 F12 保留。驗證錯組織、案件、產品、代碼、過期、缺寫前查證及既有帳戶皆零寫入，
 * 並確認同一原案的併發與回覆遺失只得一個正式帳戶，測試旗標仍由 F12 管理。
 * 故障測試確認標記及歸還各嘗試一次、依序清理，且保留查詢逾時與原取消權杖。只有歸還失敗時，不得交付帳戶。
 */
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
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

    /// <summary>強制兩筆操作都先看到查無，唯一鍵只能接受一筆，後到者讀回勝者且不能覆寫。</summary>
    [Theory]
    [InlineData(0x80060892u, false)]
    [InlineData(0x80040237u, false)]
    [InlineData(0x80060892u, true)]
    [InlineData(0x80040237u, true)]
    public async Task EnsureTenant_ConcurrentApprovedCaseKeepsOneAccount(uint duplicateCode, bool withF12Reservation)
    {
        using var barrier = new Barrier(2);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var application = ApprovedApplication();
        var reservation = withF12Reservation ? Reservation(application) : null;
        var sdk = SetupProvisioningSdk();
        Entity? saved = null;
        int reads = 0;
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            AssertApplicationKey(Assert.IsType<RetrieveRequest>(request), application.Id);
            if (Interlocked.Increment(ref reads) <= 2)
            {
                barrier.SignalAndWait(deadline.Token);
                throw KeyFault(0x80060891);
            }
            return ReadAccount(Volatile.Read(ref saved));
        });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            AssertNewAccount(row, application);
            Assert.Equal(reservation?.TenantCode ?? $"gs2-{application.Id:N}", row.GetAttributeValue<string>("new_tenantcode"));
            if (Interlocked.CompareExchange(ref saved, row, null) is not null) throw KeyFault(duplicateCode);
            return row.Id;
        });
        int acquired = 0, released = 0;
        var manager = ProvisioningManager(sdk.Object, () => Interlocked.Increment(ref acquired),
            () => Interlocked.Increment(ref released));
        var service = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);

        Func<Task<Guid>> confirm = reservation is null
            ? () => service.EnsureTenantAsync(application, deadline.Token)
            : () => service.EnsureReservedTestTenantAsync(application, reservation, deadline.Token);
        var first = Task.Run(confirm, deadline.Token);
        var second = Task.Run(confirm, deadline.Token);
        var results = await Task.WhenAll(first, second);

        Assert.Equal(2, results.Length);
        Assert.All(results, id => Assert.Equal(saved!.Id, id));
        sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Exactly(2));
        sdk.Verify(s => s.Update(It.IsAny<Entity>()), Times.Never);
        Assert.Equal(2, acquired);
        Assert.Equal(acquired, released);
    }

    /// <summary>失去已提交的 Create 回應時，重試只查同一事件。已保存的生命週期不得被候選值覆蓋。</summary>
    [Fact]
    public async Task EnsureTenant_LostResponseRecoversOriginalWithoutChangingAccount()
    {
        var application = ApprovedApplication();
        var sdk = SetupProvisioningSdk();
        Entity? saved = null;
        var timeout = new TimeoutException("Synthetic committed create lost its response.");
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            AssertApplicationKey(Assert.IsType<RetrieveRequest>(request), application.Id);
            return ReadAccount(saved);
        });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            AssertNewAccount(row, application);
            saved = row;
            throw timeout;
        });
        int borrowed = 0, released = 0;
        var manager = ProvisioningManager(sdk.Object, () => borrowed++, () => released++);
        var service = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);

        Assert.Same(timeout, await Assert.ThrowsAsync<TimeoutException>(() =>
            service.EnsureTenantAsync(application, CancellationToken.None)));
        Assert.NotNull(saved);
        saved["new_lifecyclestatus"] = new OptionSetValue(100000003);
        var recovered = await service.EnsureTenantAsync(application, CancellationToken.None);

        Assert.Equal(saved.Id, recovered);
        Assert.Equal(100000003, saved.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
        sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Once);
        sdk.Verify(s => s.Update(It.IsAny<Entity>()), Times.Never);
        Assert.Equal(2, borrowed);
        Assert.Equal(borrowed, released);
    }

    /// <summary>未核准、錯組織或鍵未 Active 都在任何帳戶查詢或寫入前拒絕。</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("wrong-org")]
    [InlineData("pending-key")]
    public async Task EnsureTenant_InvalidPreflightStopsBeforeAccountOperations(string fault)
    {
        var sdk = SetupProvisioningSdk(fault);
        var manager = ProvisioningManager(sdk.Object, () => { }, () => { });
        var service = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureTenantAsync(
            ApprovedApplication(fault != "status"), CancellationToken.None));

        sdk.Verify(s => s.Execute(It.IsAny<RetrieveRequest>()), Times.Never);
        sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(s => s.Update(It.IsAny<Entity>()), Times.Never);
        if (fault == "status") manager.VerifyNoOtherCalls();
    }

    /// <summary>F12 要求原案件、新代碼及寫前無帳戶證據。錯誤或已存在帳戶不可建立、更新或標記。</summary>
    [Theory]
    [InlineData("wrong-org")]
    [InlineData("wrong-case")]
    [InlineData("wrong-product")]
    [InlineData("wrong-code")]
    [InlineData("expired")]
    [InlineData("unknown-prior-account")]
    [InlineData("preexisting")]
    public async Task EnsureReservedTestTenant_IncompatibleManifestDoesNotWrite(string fault)
    {
        var application = ApprovedApplication();
        var certificate = Reservation(application);
        certificate = fault switch
        {
            "wrong-org" => certificate with { OrganizationId = Guid.NewGuid() },
            "wrong-case" => certificate with { ApplicationId = Guid.NewGuid() },
            "wrong-product" => certificate with { Product = "OtherProduct" },
            "wrong-code" => certificate with { TenantCode = "g201" },
            "expired" => certificate with { ExpiresAtUtc = DateTimeOffset.UnixEpoch },
            "unknown-prior-account" => certificate with { AccountAbsentAtReservation = false },
            _ => certificate
        };
        var sdk = SetupProvisioningSdk();
        var existing = Account(application.Id);
        existing["new_tenantcode"] = "gs2-existing-synthetic";
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveRequest>())).Returns(ReadAccount(existing));
        var manager = ProvisioningManager(sdk.Object, () => { }, () => { });
        var service = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.EnsureReservedTestTenantAsync(application, certificate, CancellationToken.None));

        sdk.Verify(x => x.Create(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(x => x.Update(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(x => x.Execute(It.IsAny<RetrieveRequest>()), fault == "preexisting" ? Times.Once() : Times.Never());
        Assert.Equal("gs2-existing-synthetic", existing.GetAttributeValue<string>("new_tenantcode"));
    }

    /// <summary>同一 F12 原案件遇建立回覆遺失時只讀回原帳戶，保持代碼、不設旗標且不做更新。</summary>
    [Fact]
    public async Task EnsureReservedTestTenant_LostCreateResponseReadsSameReservedCode()
    {
        var application = ApprovedApplication();
        var reservation = Reservation(application);
        var sdk = SetupProvisioningSdk();
        Entity? created = null;
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            AssertApplicationKey(Assert.IsType<RetrieveRequest>(request), application.Id);
            return ReadAccount(created);
        });
        sdk.Setup(x => x.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            AssertNewAccount(row, application);
            Assert.Equal(reservation.TenantCode, row.GetAttributeValue<string>("new_tenantcode"));
            created = row;
            throw new TimeoutException("Original account creation response was lost.");
        });
        int borrowed = 0;
        int released = 0;
        var manager = ProvisioningManager(sdk.Object, () => borrowed++, () => released++);
        var first = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            first.EnsureReservedTestTenantAsync(application, reservation, CancellationToken.None));
        var restarted = new D365TenantApplicationAccountLookup(manager.Object, diagnostics);
        Assert.NotNull(created);
        Assert.Equal(created.Id, await restarted.EnsureReservedTestTenantAsync(application, reservation, CancellationToken.None));
        Assert.False(created.Contains("new_istesttenant"));
        sdk.Verify(x => x.Create(It.IsAny<Entity>()), Times.Once());
        sdk.Verify(x => x.Update(It.IsAny<Entity>()), Times.Never);
        Assert.Equal(2, borrowed);
        Assert.Equal(borrowed, released);
    }

    /// <summary>只在案例內建構合成的 F12 保留，沒有建立正式案件、帳戶或清冊。</summary>
    private static F12ApprovedAccountReservation Reservation(TenantApplication application) =>
        new(D365TenantApplicationAccountLookup.TestOrganizationId, application.Product, application.Id,
            "g103", Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), AccountAbsentAtReservation: true);

    /// <summary>固定測試組織及發布鍵的合成 SDK。資料列與寫入另由案例安排。</summary>
    private static Mock<IOrganizationService> SetupProvisioningSdk(string? fault = null)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>()))
            .Returns(new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail
                {
                    UniqueName = "goodshepherd20",
                    OrganizationId = fault == "wrong-org" ? Guid.NewGuid() : new("ec4d281b-bbe7-f111-8cce-00155d007916")
                } }
            });
        var key = new EntityKeyMetadata { LogicalName = "new_ak_tenantapplication", KeyAttributes = ["new_applicationid"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key,
            fault == "pending-key" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "account" && !r.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        return sdk;
    }

    /// <summary>每次借用不同租約，讓故障淘汰與歸還由單次操作完成，不持有網路資源。</summary>
    private static Mock<IDataverseConnectionManager> ProvisioningManager(IOrganizationService sdk, Action acquired, Action released)
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(m => m.Acquire(It.IsAny<CancellationToken>())).Returns((CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            acquired();
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(l => l.Service).Returns(sdk);
            lease.Setup(l => l.MarkFaulted());
            lease.Setup(l => l.Dispose()).Callback(released);
            return lease.Object;
        });
        return manager;
    }

    /// <summary>以合成的完成清單、原審核者和時間表示 ReviewService 已確認的決定。</summary>
    private static TenantApplication ApprovedApplication(bool approved = true)
    {
        const string number = "GS-2026-0001", taxId = "12345678";
        var status = approved ? ApplicationStatus.Approved : ApplicationStatus.UnderReview;
        return new TenantApplication(Guid.NewGuid(), "GoodShepherd2", Guid.NewGuid(), number, "合成教會",
            null, null, taxId, null, "合成申請人", "0900000000", null, "U11111111111111111111111111111111",
            status, new VerificationChecklist(true, true, true), new ApplicationConsent("v1", DateTime.UnixEpoch),
            OpenGuard.Create(status, number, taxId, null), "1",
            reviewerContactId: approved ? Guid.NewGuid() : null, reviewedAtUtc: approved ? DateTime.UnixEpoch : null, reviewVersion: 1);
    }

    /// <summary>建立合成 SDK 錯誤碼，不保存遠端文字或任何使用者值。</summary>
    private static FaultException<OrganizationServiceFault> KeyFault(uint code) =>
        new(new OrganizationServiceFault { ErrorCode = unchecked((int)code) });

    /// <summary>以替代鍵讀回已保存帳戶。未出現正式列時只發出明確的找不到鍵。</summary>
    private static RetrieveResponse ReadAccount(Entity? row)
    {
        if (row is null) throw KeyFault(0x80060891);
        return new RetrieveResponse { Results = { ["Entity"] = row } };
    }

    /// <summary>SDK 查詢只能使用本產品既定的單欄 Lookup 與當案正式 EntityReference。</summary>
    private static void AssertApplicationKey(RetrieveRequest request, Guid id)
    {
        Assert.Equal("account", request.Target.LogicalName);
        var key = Assert.Single(request.Target.KeyAttributes);
        Assert.Equal("new_applicationid", key.Key);
        Assert.Equal(new EntityReference("new_tenantapplication", id), key.Value);
    }

    /// <summary>建立候選只含帳戶、案件與待啟用欄位；測試旗標仍由 F12 工具負責。</summary>
    private static void AssertNewAccount(Entity row, TenantApplication application)
    {
        Assert.NotEqual(Guid.Empty, row.Id);
        Assert.Equal("account", row.LogicalName);
        Assert.Equal(application.OrganizationName, row.GetAttributeValue<string>("name"));
        Assert.Equal(application.Product, row.GetAttributeValue<string>("new_product"));
        Assert.Equal(new EntityReference("new_tenantapplication", application.Id), row["new_applicationid"]);
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_istenant").Value);
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
        Assert.False(string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_tenantcode")));
        Assert.False(row.Contains("new_istesttenant"));
        row["statecode"] = new OptionSetValue(0);
    }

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
