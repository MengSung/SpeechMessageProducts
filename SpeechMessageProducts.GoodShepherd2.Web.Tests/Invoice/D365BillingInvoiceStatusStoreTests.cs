/*
檔案整體說明
目的與定位：保護 G4-5 帳期狀態候選 adapter 的同列 CAS、原賣方／發票隔離及 AddLaneB 固定組織註冊。
主要功能與流程：以合成帳期 Entity 驗證狀態純值投影、RowVersion IfRowVersionMatches、單調來源版次、
已保存發票身分不可更換，以及 phase 12 缺少 CR-B-013 新增欄時 schema capability 必須 fail closed。
Host 組合測試只解析 scoped store，不呼叫 SDK，不啟用 InvoiceIssueHandler 或外部端點。
使用邊界與維護：每案自行建立 Entity、DI 容器與 strict manager 替身，沒有跨案例狀態、背景工作或網路資源。
決定性斷言涵蓋錯教會、錯賣方、不同 InvoiceId、過期版次、終態回退及新增欄未發布；測試不表示 D365 寫入或 schema 已核准。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Invoice;

/// <summary>以合成原帳期列驗證最小投影與 AddLaneB 條件，不執行 D365 或電子發票 HTTP。</summary>
public sealed class D365BillingInvoiceStatusStoreTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>首次投影固定來源身分、狀態、票號與版次，並以同一原列 RowVersion 更新。</summary>
    [Fact]
    public void CreateUpdateRequest_UsesOriginalBillingPeriodAndConditionalVersion()
    {
        var row = ExistingRow();
        var update = Update(row, BillingInvoiceState.Issued, revision: 2, invoiceNumber: "AA12345678");

        var request = D365BillingInvoiceStatusStore.CreateUpdateRequest(row, update);

        var target = Assert.IsType<UpdateRequest>(request).Target;
        Assert.Equal(row.Id, target.Id);
        Assert.Equal("15", target.RowVersion);
        Assert.False(target.Contains("new_tenantid"));
        Assert.Equal(update.SellerId.ToString("D"), target.GetAttributeValue<string>("new_invoicesellerid"));
        Assert.Equal(update.InvoiceId.ToString("D"), target.GetAttributeValue<string>("new_invoiceledgerid"));
        Assert.Equal("0000000000000000002", target.GetAttributeValue<string>("new_invoicerevision"));
        Assert.Equal(100000001, target.GetAttributeValue<OptionSetValue>("new_invoicestatus")?.Value);
        Assert.Equal("AA12345678", target.GetAttributeValue<string>("new_invoiceno"));
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
    }

    /// <summary>相同版次及完整相同投影安全略過；舊版不倒寫。</summary>
    [Fact]
    public void CreateUpdateRequest_SkipsExactReplayAndOlderRevision()
    {
        var row = ExistingRow(BillingInvoiceState.Issued, revision: 5, invoiceNumber: "AA12345678");

        Assert.Null(D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 5, invoiceNumber: "AA12345678")));
        Assert.Null(D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 4, invoiceNumber: "AA12345678")));
    }

    /// <summary>同版異值、改賣方、換發票或錯教會均拒絕，避免重播污染原帳期。</summary>
    [Fact]
    public void CreateUpdateRequest_RejectsConflictingSourceAndSameRevisionValues()
    {
        var row = ExistingRow(BillingInvoiceState.Issued, revision: 5, invoiceNumber: "AA12345678");

        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.NeedsFix, revision: 5, invoiceNumber: null)));
        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 6, invoiceNumber: "AA12345678") with { SellerId = Guid.NewGuid() }));
        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 6, invoiceNumber: "BB12345678")));
        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 6, invoiceNumber: "AA12345678") with
            { Source = new BillingInvoiceSource(OrganizationId, Guid.NewGuid(), row.Id) }));
    }

    /// <summary>沒有任何已發布欄位 metadata 時，schema capability 明確回傳阻斷且不宣告就緒。</summary>
    [Fact]
    public void SchemaCapability_RejectsPhase12SnapshotWithoutCrb013Fields()
    {
        var metadata = CreateMetadata(includeCrb013Fields: false);

        var readiness = D365BillingInvoiceStatusSchemaCapability.Evaluate(metadata);

        Assert.False(readiness.IsReady);
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_invoicesellerid", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_invoiceledgerid", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_invoicerevision", StringComparison.Ordinal));
    }

    /// <summary>候選三欄可空、RowVersion 與已發布 key 欄序完全符合時才得到就緒純值。</summary>
    [Fact]
    public void SchemaCapability_AcceptsExactCandidateAndRejectsKeyOrderDrift()
    {
        Assert.True(D365BillingInvoiceStatusSchemaCapability.Evaluate(CreateMetadata(includeCrb013Fields: true)).IsReady);
        var drifted = D365BillingInvoiceStatusSchemaCapability.Evaluate(
            CreateMetadata(includeCrb013Fields: true, reversePeriodKey: true));
        Assert.False(drifted.IsReady);
        Assert.Contains(drifted.Blockers, blocker => blocker.Contains("Active 欄序", StringComparison.Ordinal));
    }

    /// <summary>自訂版次只接受部署器可建立的 String(19)，拒絕舊 BigInt 與錯誤長度。</summary>
    [Theory]
    [InlineData("bigint", 19)]
    [InlineData("string", 18)]
    public void SchemaCapability_RejectsNonStringNineteenDigitRevision(string type, int length)
    {
        var readiness = D365BillingInvoiceStatusSchemaCapability.Evaluate(
            CreateMetadata(includeCrb013Fields: true, revisionType: type, revisionLength: length));

        Assert.False(readiness.IsReady);
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_invoicerevision", StringComparison.Ordinal));
    }

    /// <summary>原賣方與發票識別必須以標準 D 格式保存，不能用可寬鬆解析的其他 GUID 表示。</summary>
    [Theory]
    [InlineData("compact")]
    [InlineData("braced")]
    public void CreateUpdateRequest_RejectsNonCanonicalStoredGuid(string format)
    {
        var row = ExistingRow(BillingInvoiceState.Issued, revision: 5, invoiceNumber: "AA12345678");
        var guid = Guid.NewGuid();
        row["new_invoicesellerid"] = format == "compact" ? guid.ToString("N") : guid.ToString("B");

        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 6, invoiceNumber: "AA12345678")));
    }

    /// <summary>業務版次只讀固定 19 位正 Int64，拒絕短值、零值及超出 Int64 的字串。</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("0000000000000000000")]
    [InlineData("9223372036854775808")]
    [InlineData("000000000000000000x")]
    public void CreateUpdateRequest_RejectsMalformedD19Revision(string revision)
    {
        var row = ExistingRow(BillingInvoiceState.Issued, revision: 5, invoiceNumber: "AA12345678");
        row["new_invoicerevision"] = revision;

        Assert.ThrowsAny<InvalidOperationException>(() => D365BillingInvoiceStatusStore.CreateUpdateRequest(row,
            Update(row, BillingInvoiceState.Issued, revision: 6, invoiceNumber: "AA12345678")));
    }

    /// <summary>固定 goodshepherd20 有 scoped writer 描述元；其他組織不得取得候選資料層。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("00000000-0000-0000-0000-000000000001", false)]
    public void AddLaneB_RegistersBillingPeriodWriterOnlyForApprovedOrganization(string organization, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        var deploymentOrganization = Guid.Parse(organization);
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", deploymentOrganization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>(MockBehavior.Strict));

        LaneBComposition.AddLaneB(builder);

        var registrations = builder.Services.Where(item => item.ServiceType == typeof(IBillingInvoiceStatusStore));
        Assert.Equal(expected ? 1 : 0, registrations.Count());
        if (!expected)
            return;
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(registrations).Lifetime);
        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<D365BillingInvoiceStatusStore>(scope.ServiceProvider.GetRequiredService<IBillingInvoiceStatusStore>());
        Assert.Null(scope.ServiceProvider.GetService<BillingPaidEventConsumer>());
    }

    /// <summary>CR-B-013 欄位缺漏時只讀 metadata，不讀或改動帳期資料列。</summary>
    [Fact]
    public async Task ApplyAsync_StopsBeforeBillingPeriodRowIoWhenCandidateFieldsAreMissing()
    {
        var service = OrganizationService(CreateMetadata(includeCrb013Fields: false));
        var manager = ConnectionManager(service.Object, out var releasedLeases, out _);
        var store = new D365BillingInvoiceStatusStore(manager.Object,
            new SchedulingOptions("GoodShepherd2", OrganizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));

        await Assert.ThrowsAsync<BillingInvoiceStatusConflictException>(() =>
            store.ApplyAsync(Update(ExistingRow(), BillingInvoiceState.Pending, 1, null), default));

        service.Verify(client => client.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        Assert.Equal(1, releasedLeases());
    }

    /// <summary>提交回覆逾時但原帳期已更新時，只用新租約讀回完整原投影，不重送 Update。</summary>
    [Fact]
    public async Task ApplyAsync_ReconcilesUnknownUpdateByOriginalPeriodWithoutResending()
    {
        var row = ExistingRow();
        var update = Update(row, BillingInvoiceState.Issued, 1, "AA12345678");
        var metadataService = OrganizationService(CreateMetadata(includeCrb013Fields: true));
        var writeService = new Mock<IOrganizationService>(MockBehavior.Strict);
        var updateCount = 0;
        writeService.Setup(client => client.Retrieve("new_billingperiod", row.Id, It.IsAny<ColumnSet>()))
            .Returns(() => row);
        writeService.Setup(client => client.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => WhoAmI(),
                UpdateRequest write => PersistThenLoseResponse(write),
                _ => throw new InvalidOperationException("Unexpected SDK operation in synthetic writer.")
            });
        var reconciliationService = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupIdentity(reconciliationService);
        reconciliationService.Setup(client => client.Retrieve("new_billingperiod", row.Id, It.IsAny<ColumnSet>()))
            .Returns(() => row);
        var services = new[] { metadataService.Object, writeService.Object, reconciliationService.Object };
        var manager = ConnectionManager(services, out var releasedLeases, out var faultedLeases);
        var store = new D365BillingInvoiceStatusStore(manager.Object,
            new SchedulingOptions("GoodShepherd2", OrganizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));

        await store.ApplyAsync(update, default);

        Assert.Equal(1, updateCount);
        Assert.Equal(3, releasedLeases());
        Assert.Equal(1, faultedLeases());
        Assert.True(D365BillingInvoiceStatusStore.CreateUpdateRequest(row, update) is null);

        OrganizationResponse PersistThenLoseResponse(UpdateRequest write)
        {
            updateCount++;
            foreach (var attribute in write.Target.Attributes)
                row[attribute.Key] = attribute.Value;
            row.RowVersion = "16";
            throw new TimeoutException("Synthetic update response was lost after persistence.");
        }
    }

    /// <summary>建立只供單一案例使用的既有帳期列，預設不含任何 CR-B-013 新增欄。</summary>
    private static Entity ExistingRow(BillingInvoiceState? state = null, long revision = 0, string? invoiceNumber = null)
    {
        var id = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var row = new Entity("new_billingperiod", id)
        {
            RowVersion = "15",
            ["new_tenantid"] = new EntityReference("account", tenant),
            ["new_periodkey"] = "2026-12",
            ["new_invoicestatus"] = new OptionSetValue(100000000)
        };
        if (state is not null)
        {
            var update = Update(row, state.Value, checked((ulong)revision), invoiceNumber);
            row["new_invoicesellerid"] = update.SellerId.ToString("D");
            row["new_invoiceledgerid"] = update.InvoiceId.ToString("D");
            row["new_invoicerevision"] = update.Revision.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
            row["new_invoicestatus"] = new OptionSetValue(state.Value switch
            {
                BillingInvoiceState.Pending => 100000000,
                BillingInvoiceState.Issued or BillingInvoiceState.Deposited => 100000001,
                BillingInvoiceState.NeedsFix => 100000002,
                BillingInvoiceState.Unknown or BillingInvoiceState.ManualReview => 100000003,
                _ => throw new ArgumentOutOfRangeException(nameof(state))
            });
            if (invoiceNumber is not null)
                row["new_invoiceno"] = invoiceNumber;
        }
        return row;
    }

    /// <summary>以同一測試帳期列衍生最小狀態純值，不含付款或買受人資料。</summary>
    private static BillingInvoiceStatusUpdate Update(Entity row, BillingInvoiceState state, ulong revision, string? invoiceNumber)
    {
        var sellerId = Guid.TryParseExact(row.GetAttributeValue<string>("new_invoicesellerid"), "D", out var savedSeller)
            ? savedSeller : Guid.NewGuid();
        var invoiceId = Guid.TryParseExact(row.GetAttributeValue<string>("new_invoiceledgerid"), "D", out var savedInvoice)
            ? savedInvoice : Guid.NewGuid();
        return new BillingInvoiceStatusUpdate(new BillingInvoiceSource(OrganizationId,
            row.GetAttributeValue<EntityReference>("new_tenantid")!.Id, row.Id),
            sellerId, invoiceId, state, revision, invoiceNumber);
    }

    /// <summary>建立 phase 12 原四欄與 CR-B-013 nullable 欄的合成已發布 metadata。</summary>
    private static EntityMetadata CreateMetadata(bool includeCrb013Fields, bool reversePeriodKey = false,
        string revisionType = "string", int revisionLength = 19)
    {
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_billingperiod",
            KeyAttributes = reversePeriodKey
                ? ["new_tenantid", "new_periodkey"]
                : ["new_periodkey", "new_tenantid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, EntityKeyIndexStatus.Active);

        var fields = new List<AttributeMetadata>
        {
            Required(new UniqueIdentifierAttributeMetadata { LogicalName = "new_billingperiodid" }, true),
            Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }, true),
            Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }, true),
            Required(new StringAttributeMetadata { LogicalName = "new_periodkey", MaxLength = 7 }, true),
            Required(new StringAttributeMetadata { LogicalName = "new_invoiceno", MaxLength = 10 }, false),
            Required(new BigIntAttributeMetadata { LogicalName = "versionnumber" }, true),
            Required(new PicklistAttributeMetadata
            {
                LogicalName = "new_invoicestatus",
                OptionSet = new OptionSetMetadata(new OptionMetadataCollection([
                    new OptionMetadata(new Label("未開立", 1028), 100000000),
                    new OptionMetadata(new Label("已開立", 1028), 100000001),
                    new OptionMetadata(new Label("開立失敗", 1028), 100000002),
                    new OptionMetadata(new Label("待查", 1028), 100000003)
                ]))
            }, false)
        };
        if (includeCrb013Fields)
        {
            fields.Add(Required(new StringAttributeMetadata { LogicalName = "new_invoicesellerid", MaxLength = 36 }, false));
            fields.Add(Required(new StringAttributeMetadata { LogicalName = "new_invoiceledgerid", MaxLength = 36 }, false));
            fields.Add(Required<AttributeMetadata>(revisionType == "bigint"
                ? new BigIntAttributeMetadata { LogicalName = "new_invoicerevision" }
                : new StringAttributeMetadata { LogicalName = "new_invoicerevision", MaxLength = revisionLength }, false));
        }

        var metadata = new EntityMetadata { LogicalName = "new_billingperiod" };
        Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_billingperiodid");
        Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        Set(metadata, nameof(EntityMetadata.Attributes), fields.ToArray());
        Set(metadata, nameof(EntityMetadata.Keys), new[] { key });
        Set(metadata, nameof(EntityMetadata.OwnershipType), OwnershipTypes.OrganizationOwned);
        Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
        Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        return metadata;
    }

    /// <summary>合成 metadata 的 RequiredLevel 由單一 helper 設定，避免測試對欄位必填程度產生隱含預設。</summary>
    private static T Required<T>(T attribute, bool required) where T : AttributeMetadata
    {
        Set(attribute, nameof(AttributeMetadata.RequiredLevel), new AttributeRequiredLevelManagedProperty(required
            ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None));
        return attribute;
    }

    /// <summary>只供合成 metadata fixture 設定 SDK 的唯讀或 managed-property backing value。</summary>
    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    /// <summary>建立符合同組織 SDK 回應的合成 metadata service，不提供資料列寫入。</summary>
    private static Mock<IOrganizationService> OrganizationService(EntityMetadata metadata)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(client => client.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => WhoAmI(),
                RetrieveEntityRequest read when read.LogicalName == "new_billingperiod" => MetadataResponse(metadata),
                _ => throw new InvalidOperationException("Unexpected metadata SDK operation.")
            });
        return service;
    }

    /// <summary>讓 metadata／租約案例能依實際 SDK request 取得固定 WhoAmI，不使用真實連線。</summary>
    private static void SetupIdentity(Mock<IOrganizationService> service) =>
        service.Setup(client => client.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request is WhoAmIRequest
                ? WhoAmI()
                : throw new InvalidOperationException("Unexpected identity SDK operation."));

    /// <summary>包裝合成已發布 metadata 回應，供唯一預期 RetrieveEntity request 使用。</summary>
    private static RetrieveEntityResponse MetadataResponse(EntityMetadata metadata)
    {
        var response = new RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    /// <summary>唯一可供合成 lease 使用的部署身份。</summary>
    private static WhoAmIResponse WhoAmI()
    {
        var response = new WhoAmIResponse();
        response.Results["OrganizationId"] = OrganizationId;
        response.Results["UserId"] = Guid.NewGuid();
        response.Results["BusinessUnitId"] = Guid.NewGuid();
        return response;
    }

    /// <summary>每次 Acquire 依序交付獨立合成 service，faulted lease 不會跨呼叫重用。</summary>
    private static Mock<IDataverseConnectionManager> ConnectionManager(IOrganizationService service,
        out Func<int> released, out Func<int> faulted) => ConnectionManager([service], out released, out faulted);

    /// <summary>建立有界 lease queue，並提供可斷言的釋放與淘汰計數。</summary>
    private static Mock<IDataverseConnectionManager> ConnectionManager(IOrganizationService[] services,
        out Func<int> released, out Func<int> faulted)
    {
        var queue = new Queue<IClientLease>();
        var releasedCount = 0;
        var faultedCount = 0;
        foreach (var service in services)
        {
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(service);
            lease.Setup(item => item.MarkFaulted()).Callback(() => faultedCount++);
            lease.Setup(item => item.Dispose()).Callback(() => releasedCount++);
            queue.Enqueue(lease.Object);
        }
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() => queue.Dequeue());
        released = () => releasedCount;
        faulted = () => faultedCount;
        return manager;
    }
}
