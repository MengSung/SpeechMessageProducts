/*
檔案整體說明
目的與定位：驗證 G3-3 服務預設 D365 store 的固定組織、Published metadata 閘門、商業鍵初始化與 Host 註冊契約。
測試範圍與主要流程：使用內嵌 61 職分／5 群組種子建立合成 Create 計畫，核對 86 個穩定鍵投影及同名資料仍保留；另用合成 SDK metadata 驗缺結構時不讀資料列，並以 AddLaneB 組合 Host 確認只在 goodshepherd20 解析正式介面。
使用邊界與維護：所有資料都在測例區域及 Moq SDK 中，沒有 D365、LINE、F4 或外部環境連線。測試唯一擁有合成 lease，案例完成後驗證 lease 歸還；沒有共享快取、背景工作或跨案例資料。
失敗注入與判定：錯教會／欄鍵缺失必須在資料列操作前拒絕；初始化只能產生 CreateRequest，不得更新或刪除。另以合成執行交易及提交後逾時證明未知結果沿既有種子鍵讀回，不再次建立。這些離線結果不代表 Published 實機讀回或 LiveGS2 驗收。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>用合成資料保護服事預設資料端不跨教會、不接受未發布欄鍵，也不覆寫既有投影。</summary>
public sealed class D365ServiceDefaultsStoreTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>固定 seed 的新初始化只規劃 61 角色、5 群組及 20 關聯的原子新增。</summary>
    [Fact]
    public void BuildCreatePlan_CreatesAllStableRowsWithoutUpdatesOrDeletes()
    {
        var church = Guid.NewGuid();
        var plan = D365ServiceDefaultsStore.BuildCreatePlan(church, ServiceRoleDefaults.ReadEmbedded(),
            Array.Empty<Entity>(), Array.Empty<Entity>(), Array.Empty<Entity>());

        Assert.Equal(86, plan.Requests.Count);
        Assert.All(plan.Requests, request => Assert.IsType<CreateRequest>(request));
        var created = plan.Requests.Cast<CreateRequest>().Select(request => request.Target).ToArray();
        Assert.Equal(61, created.Count(entity => entity.LogicalName == "new_servicerole"));
        Assert.Equal(5, created.Count(entity => entity.LogicalName == "new_conflictgroup"));
        Assert.Equal(20, created.Count(entity => entity.LogicalName == "new_conflictmember"));
        Assert.All(created, entity => Assert.NotEqual(Guid.Empty, entity.Id));
        Assert.All(created.Where(entity => entity.LogicalName != "new_conflictmember"),
            entity => Assert.Equal(church, entity.GetAttributeValue<EntityReference>("new_tenantid")?.Id));
    }

    /// <summary>相同顯示名的不同代碼仍建立兩個資料列，不用姓名合併或覆寫身份。</summary>
    [Fact]
    public void BuildCreatePlan_PreservesDistinctCodesWithSameName()
    {
        var source = ServiceRoleDefaults.ReadEmbedded();
        var roles = source.Roles.ToArray();
        roles[0] = roles[0] with { Name = "相同名稱" };
        roles[1] = roles[1] with { Name = "相同名稱" };
        var seeds = new ServiceDefaultsSnapshot(Array.AsReadOnly(roles), source.Groups);

        var plan = D365ServiceDefaultsStore.BuildCreatePlan(Guid.NewGuid(), seeds,
            Array.Empty<Entity>(), Array.Empty<Entity>(), Array.Empty<Entity>());
        var sameName = plan.Requests.Cast<CreateRequest>().Select(request => request.Target)
            .Where(entity => entity.LogicalName == "new_servicerole" && entity.GetAttributeValue<string>("new_name") == "相同名稱")
            .ToArray();

        Assert.Equal(2, sameName.Length);
        Assert.Equal(2, sameName.Select(entity => entity.GetAttributeValue<string>("new_code")).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, sameName.Select(entity => entity.Id).Distinct().Count());
    }

    /// <summary>既有 seed 代碼若屬其他教會，必須拒絕而不轉成更新或接受回執。</summary>
    [Fact]
    public void BuildCreatePlan_RejectsExistingRoleOwnedByAnotherChurch()
    {
        var seeds = ServiceRoleDefaults.ReadEmbedded();
        var church = Guid.NewGuid();
        var role = seeds.Roles[0];
        var foreign = new Entity("new_servicerole", Guid.NewGuid())
        {
            ["new_name"] = role.Name,
            ["new_tenantid"] = new EntityReference("account", Guid.NewGuid()),
            ["new_code"] = role.Code,
            ["new_category"] = new OptionSetValue(role.Category),
            ["new_aliases"] = System.Text.Json.JsonSerializer.Serialize(role.Aliases),
            ["new_requiredcount"] = role.MinimumCount,
            ["new_sortorder"] = 1,
            ["new_isactive"] = new OptionSetValue(role.DefaultEnabled ? 100000001 : 100000000),
            ["statecode"] = new OptionSetValue(0)
        };

        Assert.Throws<InvalidOperationException>(() => D365ServiceDefaultsStore.BuildCreatePlan(church, seeds,
            [foreign], Array.Empty<Entity>(), Array.Empty<Entity>()));
    }

    /// <summary>完整同教會角色／群組／關聯投影重播時不產生第二份 Create。</summary>
    [Fact]
    public void BuildCreatePlan_LeavesCompleteSeedProjectionUntouched()
    {
        var seeds = ServiceRoleDefaults.ReadEmbedded();
        var church = Guid.NewGuid();
        var roleEntities = seeds.Roles.Select((seed, index) =>
        {
            var id = Guid.NewGuid();
            return new Entity("new_servicerole", id)
            {
                ["new_name"] = seed.Name,
                ["new_tenantid"] = new EntityReference("account", church),
                ["new_code"] = seed.Code,
                ["new_category"] = new OptionSetValue(seed.Category),
                ["new_aliases"] = System.Text.Json.JsonSerializer.Serialize(seed.Aliases),
                ["new_requiredcount"] = seed.MinimumCount,
                ["new_sortorder"] = index + 1,
                ["new_isactive"] = new OptionSetValue(seed.DefaultEnabled ? 100000001 : 100000000),
                ["statecode"] = new OptionSetValue(0)
            };
        }).ToArray();
        var groupEntities = seeds.Groups.Select(seed =>
        {
            var id = Guid.NewGuid();
            return new Entity("new_conflictgroup", id)
            {
                ["new_name"] = seed.Name,
                ["new_tenantid"] = new EntityReference("account", church),
                ["new_code"] = seed.Code,
                ["new_level"] = new OptionSetValue(seed.Level),
                ["statecode"] = new OptionSetValue(0)
            };
        }).ToArray();
        var members = seeds.Groups.SelectMany(group => group.RoleCodes.Select(roleCode =>
        {
            var roleId = roleEntities.Single(entity => entity.GetAttributeValue<string>("new_code") == roleCode).Id;
            var groupId = groupEntities.Single(entity => entity.GetAttributeValue<string>("new_code") == group.Code).Id;
            return new Entity("new_conflictmember", Guid.NewGuid())
            {
                ["new_name"] = $"{group.Code}:{roleCode}",
                ["new_tenantid"] = new EntityReference("account", church),
                ["new_conflictgroupid"] = new EntityReference("new_conflictgroup", groupId),
                ["new_serviceroleid"] = new EntityReference("new_servicerole", roleId),
                ["statecode"] = new OptionSetValue(0)
            };
        })).ToArray();

        var plan = D365ServiceDefaultsStore.BuildCreatePlan(church, seeds, roleEntities, groupEntities, members);

        Assert.Empty(plan.Requests);
    }

    /// <summary>缺 Published metadata 時 D365 store 只碰三個結構端點，不查或寫業務資料列。</summary>
    [Fact]
    public async Task EnsureAsync_RejectsIncompletePublishedMetadataBeforeRowAccess()
    {
        var fixture = new MetadataFixture();
        var store = new D365ServiceDefaultsStore(fixture.Manager.Object,
            new SchedulingOptions("GoodShepherd2", Organization,
                "Server=localhost;Database=ServiceDefaultsTests;Encrypt=True;TrustServerCertificate=False;"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.EnsureAsync(Organization, Guid.NewGuid(), ServiceRoleDefaults.ReadEmbedded(), default));

        Assert.Equal(3, fixture.MetadataReads);
        Assert.Equal(0, fixture.RowReads);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
    }

    /// <summary>固定 Published 形狀下以單筆 ExecuteTransaction 建立完整投影，原鍵重播不重複建立。</summary>
    [Fact]
    public async Task EnsureAsync_CreatesCompleteProjectionAtomicallyAndReplaysWithoutDuplicates()
    {
        using var fixture = new CompleteMetadataFixture();
        var store = new D365ServiceDefaultsStore(fixture.Manager.Object,
            new SchedulingOptions("GoodShepherd2", Organization,
                "Server=localhost;Database=ServiceDefaultsTests;Encrypt=True;TrustServerCertificate=False;"));
        var church = Guid.NewGuid();
        var seeds = ServiceRoleDefaults.ReadEmbedded();

        await store.EnsureAsync(Organization, church, seeds, default);
        await store.EnsureAsync(Organization, church, seeds, default);

        var transaction = Assert.Single(fixture.Transactions);
        Assert.Equal(86, transaction.Requests.Count);
        Assert.All(transaction.Requests, request => Assert.IsType<CreateRequest>(request));
        Assert.Equal(61, fixture.Rows["new_servicerole"].Count);
        Assert.Equal(5, fixture.Rows["new_conflictgroup"].Count);
        Assert.Equal(20, fixture.Rows["new_conflictmember"].Count);
        Assert.Equal(0, fixture.LeaseFaults);
        Assert.Equal(fixture.LeaseAcquisitions, fixture.LeaseDisposals);
    }

    /// <summary>交易已提交但回覆遺失時只以新 lease 讀回原投影，不重送 Create 交易。</summary>
    [Fact]
    public async Task EnsureAsync_CommitResponseLossReadsOriginalProjectionWithoutRetryingTransaction()
    {
        using var fixture = new CompleteMetadataFixture { LoseFirstTransactionResponse = true };
        var store = new D365ServiceDefaultsStore(fixture.Manager.Object,
            new SchedulingOptions("GoodShepherd2", Organization,
                "Server=localhost;Database=ServiceDefaultsTests;Encrypt=True;TrustServerCertificate=False;"));

        await store.EnsureAsync(Organization, Guid.NewGuid(), ServiceRoleDefaults.ReadEmbedded(), default);

        Assert.Single(fixture.Transactions);
        Assert.Equal(61, fixture.Rows["new_servicerole"].Count);
        Assert.Equal(5, fixture.Rows["new_conflictgroup"].Count);
        Assert.Equal(20, fixture.Rows["new_conflictmember"].Count);
        Assert.Equal(1, fixture.LeaseFaults);
        Assert.Equal(fixture.LeaseAcquisitions, fixture.LeaseDisposals);
    }

    /// <summary>AddLaneB 只在固定組織組態下解析服事預設 D365 介面。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("11111111-1111-1111-1111-111111111111", false)]
    public void AddLaneB_RegistersDefaultsStoreOnlyForGoodshepherd20(string organizationText, bool expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organizationText
        });
        var organization = Guid.Parse(organizationText);
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organization,
            "Server=localhost;Database=ServiceDefaultsTests;Encrypt=True;TrustServerCertificate=False;"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetService<IServiceDefaultsStore>();

        if (expected) Assert.IsType<D365ServiceDefaultsStore>(store);
        else Assert.Null(store);
    }

    /// <summary>合成 metadata SDK 僅回空形狀，並精確追蹤讀取和 lease 清理。</summary>
    private sealed class MetadataFixture
    {
        internal MetadataFixture()
        {
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results =
                    {
                        ["OrganizationId"] = Organization,
                        ["UserId"] = Guid.NewGuid(),
                        ["BusinessUnitId"] = Guid.NewGuid()
                    } };
                var metadataRequest = Assert.IsType<RetrieveEntityRequest>(request);
                Assert.False(metadataRequest.RetrieveAsIfPublished);
                MetadataReads++;
                var response = new RetrieveEntityResponse();
                response.Results["EntityMetadata"] = new EntityMetadata { LogicalName = metadataRequest.LogicalName };
                return response;
            });
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
                .Callback(() => RowReads++)
                .Throws(new InvalidOperationException("Schema gate must precede row access."));

            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaults++);
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
            Manager = manager;
        }

        internal Mock<IDataverseConnectionManager> Manager { get; }
        internal int MetadataReads { get; private set; }
        internal int RowReads { get; private set; }
        internal int LeaseFaults { get; private set; }
        internal int LeaseDisposals { get; private set; }
    }

    /// <summary>以記憶體資料列與 Published metadata 驗證成功交易及提交後回覆遺失的恢復路徑。</summary>
    private sealed class CompleteMetadataFixture : IDisposable
    {
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);
        private readonly List<Mock<IClientLease>> leases = [];

        internal CompleteMetadataFixture()
        {
            foreach (var table in new[] { "new_servicerole", "new_conflictgroup", "new_conflictmember" })
                Rows.Add(table, []);

            service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(Execute);
            service.Setup(item => item.RetrieveMultiple(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryBase>()))
                .Returns<Microsoft.Xrm.Sdk.Query.QueryBase>(query =>
                {
                    var expression = Assert.IsType<Microsoft.Xrm.Sdk.Query.QueryExpression>(query);
                    return new EntityCollection(Rows[expression.EntityName].Select(Clone).ToList());
                });
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                LeaseAcquisitions++;
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(item => item.Service).Returns(service.Object);
                lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaults++);
                lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
                leases.Add(lease);
                return lease.Object;
            });
            Manager = manager;
        }

        internal Mock<IDataverseConnectionManager> Manager { get; }
        internal Dictionary<string, List<Entity>> Rows { get; } = new(StringComparer.Ordinal);
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        internal bool LoseFirstTransactionResponse { get; set; }
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }

        /// <summary>只允許 WhoAmI、Published metadata 與單筆 Create-only 交易，其他 SDK 動作立即失敗。</summary>
        private OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results =
                {
                    ["OrganizationId"] = Organization,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                } };
            if (request is RetrieveEntityRequest metadataRequest)
            {
                Assert.False(metadataRequest.RetrieveAsIfPublished);
                return new RetrieveEntityResponse { Results =
                {
                    ["EntityMetadata"] = PublishedMetadata(metadataRequest.LogicalName)
                } };
            }
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.All(transaction.Requests, child => Assert.IsType<CreateRequest>(child));
            Transactions.Add(transaction);
            foreach (var child in transaction.Requests.Cast<CreateRequest>())
            {
                var row = Clone(child.Target);
                row["statecode"] = new OptionSetValue(0);
                Rows[child.Target.LogicalName].Add(row);
            }
            if (LoseFirstTransactionResponse)
            {
                LoseFirstTransactionResponse = false;
                throw new TimeoutException("合成交易已提交但確認回覆遺失。");
            }
            return new ExecuteTransactionResponse();
        }

        /// <summary>建立與候選完全相符的 Published 主鍵、Audit、並行、欄型及 Active alternate key。</summary>
        private static EntityMetadata PublishedMetadata(string table)
        {
            var required = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
            var optional = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None);
            var primaryId = table switch
            {
                "new_servicerole" => "new_serviceroleid",
                "new_conflictgroup" => "new_conflictgroupid",
                "new_conflictmember" => "new_conflictmemberid",
                _ => throw new InvalidOperationException("未知合成 metadata 實體。")
            };
            var attributes = new List<AttributeMetadata>
            {
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100, RequiredLevel = required },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"], RequiredLevel = required }
            };
            string keyName;
            string[] keyFields;
            if (table == "new_servicerole")
            {
                attributes.AddRange([
                    new StringAttributeMetadata { LogicalName = "new_code", MaxLength = 50, RequiredLevel = required },
                    new StringAttributeMetadata { LogicalName = "new_aliases", MaxLength = 200, RequiredLevel = optional },
                    new IntegerAttributeMetadata { LogicalName = "new_requiredcount", RequiredLevel = optional },
                    new IntegerAttributeMetadata { LogicalName = "new_sortorder", RequiredLevel = optional },
                    Picklist("new_category", Enumerable.Range(100000000, 8)),
                    Picklist("new_isactive", [100000000, 100000001])
                ]);
                keyName = "new_ak_servicerole";
                keyFields = ["new_tenantid", "new_code"];
            }
            else if (table == "new_conflictgroup")
            {
                attributes.Add(new StringAttributeMetadata { LogicalName = "new_code", MaxLength = 50, RequiredLevel = required });
                attributes.Add(Picklist("new_level", [100000000, 100000001]));
                keyName = "new_ak_conflictgroup";
                keyFields = ["new_tenantid", "new_code"];
            }
            else
            {
                attributes.Add(new LookupAttributeMetadata { LogicalName = "new_conflictgroupid", Targets = ["new_conflictgroup"], RequiredLevel = required });
                attributes.Add(new LookupAttributeMetadata { LogicalName = "new_serviceroleid", Targets = ["new_servicerole"], RequiredLevel = required });
                keyName = "new_ak_conflictmember";
                keyFields = ["new_conflictgroupid", "new_serviceroleid"];
            }

            var metadata = new EntityMetadata { LogicalName = table, OwnershipType = OwnershipTypes.UserOwned };
            SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
            SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
            SetMetadata(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
            SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            SetMetadata(metadata, nameof(EntityMetadata.Attributes), attributes.ToArray());
            var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = keyFields };
            SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            SetMetadata(metadata, nameof(EntityMetadata.Keys), new[] { key });
            return metadata;
        }

        /// <summary>建立局部 Choice 並提供所有預期代碼。</summary>
        private static PicklistAttributeMetadata Picklist(string name, IEnumerable<int> values)
        {
            var field = new PicklistAttributeMetadata { LogicalName = name, RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None) };
            field.OptionSet = new OptionSetMetadata { IsGlobal = false };
            field.OptionSet.Options.AddRange(values.Select(value => new OptionMetadata(null, value)));
            return field;
        }

        /// <summary>複製合成列與可變 SDK 值，避免查詢回傳資料反向修改 fixture 狀態。</summary>
        private static Entity Clone(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id);
            foreach (var pair in source.Attributes)
                copy[pair.Key] = pair.Value switch
                {
                    EntityReference reference => new EntityReference(reference.LogicalName, reference.Id),
                    OptionSetValue option => new OptionSetValue(option.Value),
                    _ => pair.Value
                };
            return copy;
        }

        /// <summary>設定 SDK 僅供讀取的合成 metadata 屬性。</summary>
        private static void SetMetadata(object target, string propertyName, object value) =>
            target.GetType().GetProperty(propertyName)!.SetValue(target, value);

        /// <summary>測試結束時解除唯一合成 lease owner 的 SDK 參照。</summary>
        public void Dispose()
        {
            service.Reset();
            foreach (var lease in leases) lease.Reset();
            leases.Clear();
        }
    }
}
