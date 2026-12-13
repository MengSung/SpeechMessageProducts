/*
檔案整體說明
目的與定位：驗證 G2-4 的固定 goodshepherd20 祝福 schema gate 只讀 published metadata 並拒絕不完整權威。
主要功能與流程：合成 WhoAmI 與 Contact／new_greetinglog／new_greetingdailycap metadata，覆蓋 UserLocal DateOnly、局部三態偏好、年度欄型、
String(36) 原送出鍵、String(19) 版次、UserOwned／Audit、RowVersion、樂觀並行及三把 Active 唯一鍵與日額度教會欄稽核；故障注入欄位缺漏、錯型、非 Active key 與欄序漂移。
使用邊界與維護：所有 SDK 呼叫由單案 Moq service 及 lease 提供，不連線 D365、SQL、F4 或 LINE。每個 fixture
斷言 RetrieveAsIfPublished=false、零 Create／Update 與 lease Dispose。即使 metadata 完整，偏好 ACL、教會政策、
同意、角色、卡片、前一年已接受卡及額度／F5 權威仍須被列為阻斷，不能宣稱祝福可操作或實機已驗收。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>以合成 SDK 保護 Greeting metadata 的固定組織、已發布欄鍵、只讀及權威缺件拒絕契約。</summary>
public sealed class D365GreetingSchemaCapabilityTests
{
    private static readonly Guid Organization = D365GreetingSchemaCapability.GoodsShepherd20Organization;

    /// <summary>年度表結構符合時只宣告 schema 可讀，所有外部祝福權威仍保持未就緒且無 SDK 寫入。</summary>
    [Fact]
    public void PublishedSchema_ValidatesAnnualActiveKeyButKeepsUnprovidedAuthoritiesClosed()
    {
        var fixture = new Fixture();

        var readiness = D365GreetingSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.True(readiness.ContactSchemaReady, string.Join("; ", readiness.Blockers));
        Assert.True(readiness.AnnualLogSchemaReady, string.Join("; ", readiness.Blockers));
        Assert.True(readiness.DailyCapSchemaReady, string.Join("; ", readiness.Blockers));
        Assert.False(readiness.CanOperate);
        Assert.Contains(readiness.Blockers, value => value.Contains("ACL", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("教會發送時間", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("適用同意", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("角色", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("前一年已接受卡", StringComparison.Ordinal));
        Assert.Equal(3, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
    }

    /// <summary>偏好未發布或年度唯一鍵未 Active 時分別回報結構缺項，不得讓 schema gate 宣告就緒。</summary>
    [Theory]
    [InlineData("preference")]
    [InlineData("key")]
    [InlineData("key-order")]
    [InlineData("date")]
    [InlineData("annual-field")]
    [InlineData("delivery-field")]
    [InlineData("delivery-key")]
    [InlineData("delivery-date")]
    [InlineData("dailycap-field")]
    [InlineData("dailycap-key")]
    [InlineData("delivery-level")]
    [InlineData("dailycap-level")]
    [InlineData("dailycap-audit-off")]
    [InlineData("dailycap-audit-missing")]
    public void IncompletePublishedSchema_FailsClosed(string mismatch)
    {
        var fixture = new Fixture(mismatch);

        var readiness = D365GreetingSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.CanOperate);
        Assert.NotEmpty(readiness.Blockers);
        if (mismatch == "preference") Assert.False(readiness.ContactSchemaReady);
        if (mismatch is "key" or "key-order" or "annual-field" or "delivery-field" or "delivery-key" or
            "delivery-date" or "delivery-level")
            Assert.False(readiness.AnnualLogSchemaReady);
        if (mismatch.StartsWith("dailycap-", StringComparison.Ordinal))
            Assert.False(readiness.DailyCapSchemaReady);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
    }

    /// <summary>非核定組織在取得 SDK lease 前拒絕，避免以呼叫端組織值改向其他環境查詢。</summary>
    [Fact]
    public void WrongExpectedOrganization_StopsBeforeLeaseAcquisition()
    {
        var fixture = new Fixture();

        Assert.Throws<InvalidOperationException>(() => D365GreetingSchemaCapability.Read(
            fixture.Manager.Object, Guid.NewGuid()));

        Assert.Equal(0, fixture.LeaseAcquisitions);
        Assert.Equal(0, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>AddLaneB 僅有排程與唯讀能力前置時不註冊祝福資料權威、派送或任何 F4 工作。</summary>
    [Fact]
    public void AddLaneB_WithOnlyReadOnlyGreetingSchemaGate_DoesNotEnableF4OrWriters()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", Organization,
            "Server=localhost;Database=GreetingAddLaneBTests;Encrypt=True;TrustServerCertificate=False;"));
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingPlanAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingAuthority>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingCapStore>());
        Assert.Null(scope.ServiceProvider.GetService<IGreetingDelivery>());
    }

    /// <summary>fixture 擁有固定合成 metadata、服務及 lease；任何非 metadata SDK 操作都記為寫入並使測試失敗。</summary>
    private sealed class Fixture
    {
        internal Fixture(string? mismatch = null)
        {
            var contact = CreateContact(mismatch);
            var annualLog = CreateAnnualLog(mismatch);
            var dailyCap = CreateDailyCap(mismatch);
            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(Service.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => LeaseFaults++);
            lease.Setup(value => value.Dispose()).Callback(() => LeaseDisposals++);
            Manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            Manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>()))
                .Callback(() => LeaseAcquisitions++).Returns(lease.Object);
            Service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                {
                    var identity = new WhoAmIResponse();
                    identity.Results["OrganizationId"] = Organization;
                    identity.Results["UserId"] = Guid.NewGuid();
                    identity.Results["BusinessUnitId"] = Guid.NewGuid();
                    return identity;
                }

                if (request is RetrieveEntityRequest read)
                {
                    Assert.False(read.RetrieveAsIfPublished);
                    MetadataReads++;
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = read.LogicalName switch
                    {
                        "contact" => contact,
                        "new_greetinglog" => annualLog,
                        "new_greetingdailycap" => dailyCap,
                        _ => throw new InvalidOperationException("Unexpected Greeting metadata request.")
                    };
                    return response;
                }

                Writes++;
                throw new InvalidOperationException("Greeting schema capability must remain read-only.");
            });
        }

        internal Mock<IOrganizationService> Service { get; }
        internal Mock<IDataverseConnectionManager> Manager { get; }
        internal int MetadataReads { get; private set; }
        internal int Writes { get; private set; }
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }

        private static EntityMetadata CreateContact(string? mismatch)
        {
            var attributes = new List<AttributeMetadata>
            {
                new LookupAttributeMetadata { LogicalName = "parentcustomerid", Targets = ["account", "contact"] },
                DateField("birthdate", mismatch == "date" ? DateTimeBehavior.TimeZoneIndependent : DateTimeBehavior.UserLocal),
                DateField("anniversary", DateTimeBehavior.UserLocal)
            };
            if (mismatch != "preference")
            {
                var preference = new PicklistAttributeMetadata
                {
                    LogicalName = "new_gs2blessingenabled",
                    OptionSet = new OptionSetMetadata(new OptionMetadataCollection(
                    [
                        new OptionMetadata(new Label("關閉", 1028), 100000000),
                        new OptionMetadata(new Label("開啟", 1028), 100000001)
                    ]))
                };
                Set(preference.OptionSet!, nameof(OptionSetMetadata.IsGlobal), false);
                Set(preference, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
                attributes.Add(preference);
            }
            return Entity("contact", "contactid", attributes.ToArray(), null, OwnershipTypes.UserOwned, true);
        }

        private static EntityMetadata CreateAnnualLog(string? mismatch)
        {
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_greetinglog",
                KeyAttributes = mismatch == "key-order"
                    ? ["new_tenantid", "new_contactid", "new_eventtype", "new_year"]
                    : ["new_contactid", "new_eventtype", "new_tenantid", "new_year"]
            };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), mismatch == "key"
                ? EntityKeyIndexStatus.InProgress : EntityKeyIndexStatus.Active);
            var deliveryOperationKey = new EntityKeyMetadata
            {
                LogicalName = "new_ak_greetinglog_deliveryoperation",
                KeyAttributes = ["new_deliveryoperationid"]
            };
            Set(deliveryOperationKey, nameof(EntityKeyMetadata.EntityKeyIndexStatus),
                mismatch == "delivery-key" ? EntityKeyIndexStatus.InProgress : EntityKeyIndexStatus.Active);
            var fields = new AttributeMetadata[]
            {
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
                Picklist("new_eventtype", [100000000, 100000001, 100000002]),
                new IntegerAttributeMetadata { LogicalName = "new_year" },
                new StringAttributeMetadata { LogicalName = "new_cardcode", MaxLength = 50 },
                new DateTimeAttributeMetadata
                {
                    LogicalName = "new_senton",
                    DateTimeBehavior = DateTimeBehavior.UserLocal,
                    Format = DateTimeFormat.DateAndTime
                },
                Picklist("new_result", [100000000, 100000001, 100000002]),
                Required(new StringAttributeMetadata
                    { LogicalName = "new_deliveryoperationid", MaxLength = 36 }),
                Required(new DateTimeAttributeMetadata
                {
                    LogicalName = "new_localdate",
                    DateTimeBehavior = mismatch == "delivery-date"
                        ? DateTimeBehavior.TimeZoneIndependent : DateTimeBehavior.UserLocal,
                    Format = DateTimeFormat.DateOnly
                }),
                Required(new StringAttributeMetadata { LogicalName = "new_policyversion", MaxLength = 19 }),
                Required(Picklist("new_deliverystate", [100000000, 100000001, 100000002, 100000003, 100000004]))
            };
            if (mismatch == "delivery-level")
                Set(fields.Single(field => field.LogicalName == "new_policyversion"),
                    nameof(AttributeMetadata.RequiredLevel), new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None));
            var selectedFields = mismatch == "annual-field"
                ? fields.Where(field => field.LogicalName != "new_year").ToArray()
                : mismatch == "delivery-field" ? fields.Where(field => field.LogicalName != "new_deliveryoperationid").ToArray()
                : fields;
            var metadata = Entity("new_greetinglog", "new_greetinglogid", selectedFields, key,
                OwnershipTypes.UserOwned, true);
            Set(metadata, nameof(EntityMetadata.Keys), new[] { key, deliveryOperationKey });
            return metadata;
        }

        private static EntityMetadata CreateDailyCap(string? mismatch)
        {
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_greetingdailycap",
                KeyAttributes = mismatch == "dailycap-key" ? ["new_localdate", "new_tenantid"] : ["new_tenantid", "new_localdate"]
            };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            var fields = new AttributeMetadata[]
            {
                Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }),
                Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }),
                Required(new DateTimeAttributeMetadata
                {
                    LogicalName = "new_localdate",
                    DateTimeBehavior = DateTimeBehavior.UserLocal,
                    Format = DateTimeFormat.DateOnly
                }),
                Required(new IntegerAttributeMetadata { LogicalName = "new_reservedcount" }),
                Required(new IntegerAttributeMetadata { LogicalName = "new_acceptedcount" }),
                new IntegerAttributeMetadata
                {
                    LogicalName = "new_maximumcount",
                    RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                },
                Required(new StringAttributeMetadata { LogicalName = "new_policyversion", MaxLength = 19 })
            };
            // 實體稽核已開啟仍可能漏掉教會欄。單獨注入關閉與未知，避免鍵建立後誤放行。
            if (mismatch != "dailycap-audit-missing")
                Set(fields.Single(field => field.LogicalName == "new_tenantid"),
                    nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(mismatch != "dailycap-audit-off"));
            if (mismatch == "dailycap-level")
                Set(fields.Single(field => field.LogicalName == "new_reservedcount"),
                    nameof(AttributeMetadata.RequiredLevel), new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None));
            var selectedFields = mismatch == "dailycap-field"
                ? fields.Where(field => field.LogicalName != "new_reservedcount").ToArray()
                : fields;
            return Entity("new_greetingdailycap", "new_greetingdailycapid", selectedFields, key,
                OwnershipTypes.UserOwned, true);
        }

        private static EntityMetadata Entity(string name, string primaryId, AttributeMetadata[] fields,
            EntityKeyMetadata? key, OwnershipTypes owner, bool audit)
        {
            var metadata = new EntityMetadata { LogicalName = name };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = primaryId },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" }
            }.Concat(fields).ToArray());
            Set(metadata, nameof(EntityMetadata.Keys), key is null ? Array.Empty<EntityKeyMetadata>() : new[] { key });
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            Set(metadata, nameof(EntityMetadata.OwnershipType), owner);
            Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(audit));
            return metadata;
        }

        private static DateTimeAttributeMetadata DateField(string name, DateTimeBehavior behavior) => new()
        {
            LogicalName = name,
            DateTimeBehavior = behavior,
            Format = DateTimeFormat.DateOnly
        };

        private static PicklistAttributeMetadata Picklist(string name, int[] values) => new()
        {
            LogicalName = name,
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection(values.Select(value =>
                new OptionMetadata(new Label(value.ToString(System.Globalization.CultureInfo.InvariantCulture), 1028), value)).ToArray()))
        };

        private static T Required<T>(T attribute) where T : AttributeMetadata
        {
            Set(attribute, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired));
            return attribute;
        }

        private static void Set(object target, string property, object? value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);
    }
}
