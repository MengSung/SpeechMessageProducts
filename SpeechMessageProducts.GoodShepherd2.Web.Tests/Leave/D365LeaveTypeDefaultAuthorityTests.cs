/*
檔案整體說明
目的與定位：驗證 G3-4 GS-D8 暫定假別範本的 Dataverse adapter 只會在有效 F8／同工及 Published schema 下保存。
主要功能與流程：以嚴格組織服務替身回應 WhoAmI、goodshepherd20、測試教會、new_leavetype Published metadata、版本鍵查詢及原子建立，
再確認九個 v2 provisional 模板逐值讀回。另注入 F8 Tenant Update 拒絕，斷言不取得 D365 租約、不讀取或建立假別列。
使用邊界與維護：所有組織、Contact、metadata 與假別列都是當次記憶體合成值；沒有機器設定、D365、LINE、銀行、SQL 或檔案副作用。
測試替身只由測試方法擁有，租約 dispose 後釋放；未知交易回覆由 adapter 使用新租約按原鍵讀回。
決定性斷言：暫定 JSON 狀態原樣保存且不轉成可用政策、唯一鍵只 Create、不改寫既有同鍵資料；F8 拒絕時租約及業務列 I/O 均為零。
此測試不證明教會已確認假別，也不代替 goodshepherd20 LiveGS2、CR-A-012 其他持久權威或外部雙模型審查。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>保護 G3-4 暫定 GS-D8 seed 的租戶隔離、F8 前置、唯一鍵與冪等讀回。</summary>
public sealed class D365LeaveTypeDefaultAuthorityTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Contact = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Organization = D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>通過 F8 後以單一交易建立九筆版本化模板，逐鍵讀回的規則仍標示待教會確認。</summary>
    [Fact]
    public async Task EnsureInitializedAsync_CreatesPendingTemplatesAtomicallyAndReadsOriginalKeys()
    {
        var rows = new List<Entity>();
        var (manager, service, leases) = CreateManager(rows);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(It.Is<Actor>(actor => actor.ContactId == Contact && actor.TenantId == Tenant),
                "leave.configure", AccessOperation.Update, It.Is<DataScope>(scope => scope.TenantId == Tenant),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var entry = new AllowingEntryOptions(Tenant, Contact);
        var authority = new D365LeaveTypeDefaultAuthority(manager.Object, access.Object, entry);
        var templates = ReadEmbeddedTemplates();

        await authority.EnsureInitializedAsync(new LeaveActorScope(Tenant, Contact), templates, CancellationToken.None);

        Assert.Equal(9, rows.Count);
        Assert.All(rows, row =>
        {
            using var rules = System.Text.Json.JsonDocument.Parse(row.GetAttributeValue<string>("new_rules"));
            Assert.Equal("provisional", rules.RootElement.GetProperty("status").GetString());
            Assert.True(rules.RootElement.GetProperty("churchConfirmationRequired").GetBoolean());
            Assert.Equal(Tenant, row.GetAttributeValue<EntityReference>("new_tenantid")!.Id);
        });
        service.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        var lease = Assert.Single(leases);
        lease.Verify(item => item.Dispose(), Times.Once);
        lease.Verify(item => item.MarkFaulted(), Times.Never);
        access.VerifyAll();
        Assert.Equal(1, entry.Calls);
    }

    /// <summary>交易已提交但 SDK 回覆遺失時，淘汰原 lease 並以新 lease 依原唯一鍵恢復。</summary>
    [Fact]
    public async Task EnsureInitializedAsync_CommitReplyLost_ReadsOriginalKeysWithoutSecondCreate()
    {
        var rows = new List<Entity>();
        var (manager, service, leases) = CreateManager(rows, loseFirstCommitReply: true);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "leave.configure", AccessOperation.Update,
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var entry = new AllowingEntryOptions(Tenant, Contact);
        var authority = new D365LeaveTypeDefaultAuthority(manager.Object, access.Object, entry);

        await authority.EnsureInitializedAsync(new LeaveActorScope(Tenant, Contact), ReadEmbeddedTemplates(), CancellationToken.None);

        Assert.Equal(9, rows.Count);
        service.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        Assert.Equal(2, leases.Count);
        leases[0].Verify(item => item.MarkFaulted(), Times.Once);
        leases[0].Verify(item => item.Dispose(), Times.Once);
        leases[1].Verify(item => item.MarkFaulted(), Times.Never);
        leases[1].Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>相同教會／代碼／版次的既有列逐欄一致時只讀回，不送第二次 Create。</summary>
    [Fact]
    public async Task EnsureInitializedAsync_ExistingExactVersion_IsIdempotentWithoutCreate()
    {
        var templates = ReadEmbeddedTemplates();
        var rows = templates.Select(template => SeedRow(template)).ToList();
        var (manager, service, leases) = CreateManager(rows);
        var access = CreateAllowedPolicy();
        var entry = new AllowingEntryOptions(Tenant, Contact);
        var authority = new D365LeaveTypeDefaultAuthority(manager.Object, access.Object, entry);

        await authority.EnsureInitializedAsync(new LeaveActorScope(Tenant, Contact), templates, CancellationToken.None);

        Assert.Equal(9, rows.Count);
        service.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        var lease = Assert.Single(leases);
        lease.Verify(item => item.Dispose(), Times.Once);
        lease.Verify(item => item.MarkFaulted(), Times.Never);
    }

    /// <summary>同一唯一鍵若名稱或規則內容不同即拒絕，且不覆寫或送出交易。</summary>
    [Fact]
    public async Task EnsureInitializedAsync_ExistingVersionConflict_FailsBeforeCreate()
    {
        var templates = ReadEmbeddedTemplates();
        var rows = templates.Select(template => SeedRow(template)).ToList();
        rows[0]["new_name"] = "不相同的既有名稱";
        var (manager, service, leases) = CreateManager(rows);
        var access = CreateAllowedPolicy();
        var entry = new AllowingEntryOptions(Tenant, Contact);
        var authority = new D365LeaveTypeDefaultAuthority(manager.Object, access.Object, entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() => authority.EnsureInitializedAsync(
            new LeaveActorScope(Tenant, Contact), templates, CancellationToken.None));

        service.Verify(item => item.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
        Assert.Equal("不相同的既有名稱", rows[0].GetAttributeValue<string>("new_name"));
        leases.Single().Verify(item => item.Dispose(), Times.Once);
        leases.Single().Verify(item => item.MarkFaulted(), Times.Once);
    }

    /// <summary>F8 不允許教會級更新時，在申請任何 Dataverse lease 前拒絕 seed。</summary>
    [Fact]
    public async Task EnsureInitializedAsync_F8Denied_DoesNotAcquireDataverseLease()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "leave.configure", AccessOperation.Update,
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(false, ScopeLevel.Self, "denied"));
        var entry = new AllowingEntryOptions(Tenant, Contact);
        var authority = new D365LeaveTypeDefaultAuthority(manager.Object, access.Object, entry);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => authority.EnsureInitializedAsync(
            new LeaveActorScope(Tenant, Contact), ReadEmbeddedTemplates(), CancellationToken.None));

        manager.Verify(item => item.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, entry.Calls);
    }

    /// <summary>解析固定內嵌來源，資源流於本 helper 返回前關閉。</summary>
    private static IReadOnlyList<LeaveTypeDefault> ReadEmbeddedTemplates()
    {
        using var stream = typeof(LeaveTypeDefaults).Assembly.GetManifestResourceStream(
            "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json")
            ?? throw new InvalidOperationException("The GS-D8 template resource is missing.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return LeaveTypeDefaults.Parse(memory.ToArray());
    }

    /// <summary>從解析後固定純值建立一列合成原始版本，用於同鍵重播與衝突測試。</summary>
    private static Entity SeedRow(LeaveTypeDefault template) => new("new_leavetype", Guid.NewGuid())
    {
        ["new_name"] = template.Name,
        ["new_tenantid"] = new EntityReference("account", Tenant),
        ["new_code"] = template.Code,
        ["new_version"] = template.Version,
        ["new_rules"] = template.RulesJson,
        ["new_effectivefrom"] = template.EffectiveFrom,
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>F8 合成全租戶允許只用於確認權威是否碰到通過前置，不會發送或保留使用者資料。</summary>
    private static Mock<IAccessPolicy> CreateAllowedPolicy()
    {
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "leave.configure", AccessOperation.Update,
                It.IsAny<DataScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        return access;
    }

    /// <summary>建立只支援本測試所需同步 D365 請求的嚴格 manager 與 lease。</summary>
    private static (Mock<IDataverseConnectionManager> Manager, Mock<IOrganizationService> Service,
        List<Mock<IClientLease>> Leases) CreateManager(List<Entity> rows, bool loseFirstCommitReply = false)
    {
        int commits = 0;
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = Organization,
                    ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid() } },
                RetrieveCurrentOrganizationRequest => CurrentOrganization(),
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = Metadata() } },
                ExecuteTransactionRequest transaction => Apply(transaction, rows, loseFirstCommitReply && commits++ == 0),
                _ => throw new InvalidOperationException("Unexpected synthetic organization request.")
            });
        service.Setup(item => item.Retrieve("account", Tenant,
                It.Is<ColumnSet>(columns => columns.Columns.Contains("new_product") &&
                    columns.Columns.Contains("new_istesttenant") && columns.Columns.Contains("statecode"))))
            .Returns(new Entity("account", Tenant)
            {
                ["new_product"] = GoodShepherd2Product.Name,
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(query => ReadRows((QueryExpression)query, rows));
        var leases = new List<Mock<IClientLease>>();
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(service.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose());
            leases.Add(lease);
            return lease.Object;
        });
        return (manager, service, leases);
    }

    /// <summary>模擬 WhoAmI 顯示的正式組織名稱與主鍵。</summary>
    private static RetrieveCurrentOrganizationResponse CurrentOrganization() => new()
    {
        Results = { ["Detail"] = new OrganizationDetail
        {
            UniqueName = "goodshepherd20",
            OrganizationId = Organization
        } }
    };

    /// <summary>回應唯一 GS-D8 實體、欄位形狀及 Active alternate key metadata。</summary>
    private static EntityMetadata Metadata()
    {
        var metadata = new EntityMetadata { LogicalName = "new_leavetype" };
        Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_leavetypeid");
        Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        Set(metadata, nameof(EntityMetadata.OwnershipType), OwnershipTypes.UserOwned);
        Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
        Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            String("new_name", 100, required: true),
            Lookup("new_tenantid", "account", required: true),
            String("new_code", 30, required: true),
            new IntegerAttributeMetadata { LogicalName = "new_version", RequiredLevel = Required(true) },
            new MemoAttributeMetadata { LogicalName = "new_rules", MaxLength = 2000, RequiredLevel = Required(false) },
            new DateTimeAttributeMetadata
            {
                LogicalName = "new_effectivefrom", Format = DateTimeFormat.DateOnly,
                DateTimeBehavior = DateTimeBehavior.DateOnly, RequiredLevel = Required(false)
            }
        });
        Set(metadata, nameof(EntityMetadata.Keys), new[] { Key() });
        return metadata;
    }

    /// <summary>SDK 將索引狀態設為唯讀；合成 metadata 透過相同反射投影建立 Active key。</summary>
    private static EntityKeyMetadata Key()
    {
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_leavetype",
            KeyAttributes = ["new_tenantid", "new_code", "new_version"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, EntityKeyIndexStatus.Active);
        return key;
    }

    /// <summary>模擬原子交易的 Create 集合，逐個保留 adapter 實際送出的 entities。</summary>
    private static ExecuteTransactionResponse Apply(ExecuteTransactionRequest transaction, List<Entity> rows,
        bool loseReply)
    {
        Assert.Equal(9, transaction.Requests.Count);
        foreach (var request in transaction.Requests)
        {
            var create = Assert.IsType<CreateRequest>(request);
            var stored = new Entity(create.Target.LogicalName, create.Target.Id);
            foreach (var attribute in create.Target.Attributes) stored[attribute.Key] = attribute.Value;
            stored["statecode"] = new OptionSetValue(0);
            rows.Add(stored);
        }
        if (loseReply) throw new IOException("Synthetic reply loss after atomic commit.");
        return new ExecuteTransactionResponse();
    }

    /// <summary>只依完整 alternate-key 欄位讀回本租戶範本，不以名稱過濾或覆蓋其他 row。</summary>
    private static EntityCollection ReadRows(QueryExpression query, List<Entity> rows)
    {
        Assert.Equal("new_leavetype", query.EntityName);
        Assert.Equal(2, query.TopCount);
        var tenant = Assert.Single(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid");
        Assert.Equal(Tenant, Assert.IsType<Guid>(Assert.Single(tenant.Values)));
        var code = Assert.Single(query.Criteria.Conditions, condition => condition.AttributeName == "new_code");
        var version = Assert.Single(query.Criteria.Conditions, condition => condition.AttributeName == "new_version");
        return new EntityCollection(rows.Where(row =>
            row.GetAttributeValue<EntityReference>("new_tenantid")?.Id == Tenant &&
            row.GetAttributeValue<string>("new_code") == Assert.IsType<string>(Assert.Single(code.Values)) &&
            row.GetAttributeValue<int?>("new_version") == Assert.IsType<int>(Assert.Single(version.Values))).ToList());
    }

    /// <summary>固定 metadata 建構 helper，不重用其他測試的型別實例。</summary>
    private static StringAttributeMetadata String(string name, int length, bool required) => new()
    {
        LogicalName = name, MaxLength = length, RequiredLevel = Required(required)
    };

    /// <summary>Lookup 欄位只指向核定的 Account 實體。</summary>
    private static LookupAttributeMetadata Lookup(string name, string target, bool required) => new()
    {
        LogicalName = name, Targets = [target], RequiredLevel = Required(required)
    };

    /// <summary>明確產生 D365 required level metadata。</summary>
    private static AttributeRequiredLevelManagedProperty Required(bool required) =>
        new(required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None);

    /// <summary>SDK metadata DTO 的多數形狀屬性唯讀，測試只用反射建立伺服器讀回形狀。</summary>
    private static void Set(object target, string property, object? value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    /// <summary>以固定測試 scope 模擬 D365LeaveEntryOptions 已完成的 Contact／同工唯讀驗證。</summary>
    private sealed class AllowingEntryOptions(Guid tenantId, Guid contactId) : ILeaveEntryOptions
    {
        public int Calls { get; private set; }

        /// <summary>只回傳本測試建立的固定同工 scope，不保存跨案例資料。</summary>
        public Task<LeaveEntryOptions?> ReadAsync(LeaveActorScope scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<LeaveEntryOptions?>(scope.TenantId == tenantId && scope.ContactId == contactId
                ? new LeaveEntryOptions(tenantId, contactId, Array.Empty<LeaveTypeOption>(), Array.Empty<LeaveDeputyOption>())
                : null);
        }
    }
}
