/*
檔案整體說明
目的與定位：保護 G2-1 CR-B-014 Prayer Published metadata gate 的欄型、鍵、權限及父列關聯契約。
主要功能與流程：以 strict 合成 IOrganizationService 回傳固定 WhoAmI 以外的 metadata response，驗證完整候選會開啟
能力，缺少欄位或關聯策略漂移會保持關閉。測試只讀 metadata，不建立資料列、不執行 schema plan／apply。
使用邊界與維護：每個 fixture 擁有獨立 SDK substitute，沒有 D365、LINE、租約或背景工作。測試明確保護
UserOwned／Audit／Concurrency、String(36)／String(19)、RequiredLevel、Active key 與 Delete／Merge gate；它不證明
goodshepherd20 已發布實體或提交時 F6／Channel／Contact authority 已存在。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>CR-B-014 Prayer metadata gate 的正向與負向離線契約。</summary>
public sealed class D365PrayerSubmissionSchemaCapabilityTests
{
    private static readonly Guid Organization = D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization;

    /// <summary>完整候選 metadata 只回傳能力純值，不發出任何資料列寫入。</summary>
    [Fact]
    public void CompletePublishedCandidate_IsReady()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupMetadata(service, mismatch: null);

        var result = D365PrayerSubmissionSchemaCapability.Read(service.Object, Organization);

        Assert.True(result.IsReady);
        Assert.Empty(result.Blockers);
    }

    /// <summary>合成反序鍵與同名文字主鍵，兩者皆須拒絕，避免誤把欄名相同當成契約相符。</summary>
    [Theory]
    [InlineData("key-order")]
    [InlineData("primary-type")]
    public void PublishedIdentityDrift_IsNotReady(string mismatch)
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupMetadata(service, mismatch);

        Assert.False(D365PrayerSubmissionSchemaCapability.Read(service.Object, Organization).IsReady);
    }

    /// <summary>缺少 Submission Channel 欄時 gate fail closed，不能以候選欄位替代已發布讀回。</summary>
    [Fact]
    public void MissingSubmissionChannel_IsNotReady()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupMetadata(service, mismatch: "missing-channel");

        var result = D365PrayerSubmissionSchemaCapability.Read(service.Object, Organization);

        Assert.False(result.IsReady);
        Assert.Contains(result.Blockers, blocker => blocker.Contains("new_channelid", StringComparison.Ordinal));
    }

    /// <summary>D365 9.1 Lookup Audit 未 Published=true 時拒絕資料列 owner 啟用。</summary>
    [Fact]
    public void LookupAuditFalse_IsNotReady()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupMetadata(service, mismatch: "lookup-audit-false");

        var result = D365PrayerSubmissionSchemaCapability.Read(service.Object, Organization);

        Assert.False(result.IsReady);
        Assert.Contains(result.Blockers, blocker => blocker.Contains("Audit=true", StringComparison.Ordinal));
    }

    /// <summary>Table Audit=true 不能替代每個必要資料欄位本身的 Published audit 狀態。</summary>
    [Fact]
    public void SubmissionBodyAuditFalse_IsNotReady()
    {
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        SetupMetadata(service, mismatch: "body-audit-false");

        var result = D365PrayerSubmissionSchemaCapability.Read(service.Object, Organization);

        Assert.False(result.IsReady);
        Assert.Contains(result.Blockers, blocker => blocker.Contains("new_body", StringComparison.Ordinal));
    }

    /// <summary>以固定 metadata response 建立四個父子關聯，無 SDK client 或可變資料列。</summary>
    private static void SetupMetadata(Mock<IOrganizationService> service, string? mismatch)
    {
        var submission = Entity("new_gs2prayersubmission", "new_gs2prayersubmissionid",
            "new_ak_gs2prayersubmission_operation", ["new_operationid"], SubmissionFields(mismatch));
        var window = Entity("new_gs2prayerwindow", "new_gs2prayerwindowid",
            "new_ak_gs2prayerwindow_contact",
            mismatch == "key-order" ? ["new_tenantid", "new_contactid"] : ["new_contactid", "new_tenantid"], WindowFields());
        if (mismatch == "primary-type")
        {
            var fields = window.Attributes.Select(field => field.LogicalName == window.PrimaryIdAttribute
                ? new StringAttributeMetadata { LogicalName = field.LogicalName } : field).ToArray();
            Set(window, nameof(EntityMetadata.Attributes), fields);
        }
        var account = Parent("account", Relationship("new_gs2prayersubmission", "new_tenantid"),
            Relationship("new_gs2prayerwindow", "new_tenantid"));
        var contact = Parent("contact", Relationship("new_gs2prayersubmission", "new_contactid"),
            Relationship("new_gs2prayerwindow", "new_contactid"));
        service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => request switch
            {
                Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest read => Response(read.LogicalName switch
                {
                    "new_gs2prayersubmission" => submission,
                    "new_gs2prayerwindow" => window,
                    "account" => account,
                    "contact" => contact,
                    _ => throw new InvalidOperationException("unexpected metadata")
                }),
                _ => throw new InvalidOperationException("schema gate must remain read only")
            });
    }

    private static Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse Response(EntityMetadata metadata)
    {
        var response = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    private static EntityMetadata Entity(string logicalName, string primaryId, string keyName,
        string[] keyFields, AttributeMetadata[] fields)
    {
        var metadata = new EntityMetadata { LogicalName = logicalName };
        Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            new UniqueIdentifierAttributeMetadata { LogicalName = primaryId },
            new BigIntAttributeMetadata { LogicalName = "versionnumber" }
        }.Concat(fields).ToArray());
        Set(metadata, nameof(EntityMetadata.Keys), new[] { new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = keyFields } });
        Set(metadata, nameof(EntityMetadata.OwnershipType), OwnershipTypes.UserOwned);
        Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
        Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(metadata.Keys![0], EntityKeyIndexStatus.Active);
        return metadata;
    }

    private static EntityMetadata Parent(string logicalName, params OneToManyRelationshipMetadata[] relationships)
    {
        var metadata = new EntityMetadata { LogicalName = logicalName };
        Set(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
        return metadata;
    }

    private static OneToManyRelationshipMetadata Relationship(string child, string field) =>
        new()
        {
            ReferencingEntity = child,
            ReferencingAttribute = field,
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict,
                Merge = CascadeType.Cascade
            }
        };

    private static AttributeMetadata[] SubmissionFields(string? mismatch)
    {
        var fields = new List<AttributeMetadata>
        {
            Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }),
            Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }),
            Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] }),
            Required(new StringAttributeMetadata { LogicalName = "new_operationid", MaxLength = 36 }),
            Required(new StringAttributeMetadata { LogicalName = "new_channelid", MaxLength = 20 }),
            Required(new MemoAttributeMetadata { LogicalName = "new_body", MaxLength = 2000 }),
            Required(new DateTimeAttributeMetadata { LogicalName = "new_submittedon", Format = DateTimeFormat.DateAndTime,
                DateTimeBehavior = DateTimeBehavior.UserLocal })
        };
        if (mismatch == "missing-channel")
            fields.RemoveAll(field => field.LogicalName == "new_channelid");
        if (mismatch == "lookup-audit-false")
            Set(fields.Single(field => field.LogicalName == "new_tenantid"),
                nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(false));
        if (mismatch == "body-audit-false")
            Set(fields.Single(field => field.LogicalName == "new_body"),
                nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(false));
        return fields.ToArray();
    }

    private static AttributeMetadata[] WindowFields() =>
    [
        Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }),
        Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }),
        Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] }),
        Required(new StringAttributeMetadata { LogicalName = "new_generation", MaxLength = 19 })
    ];

    private static T Required<T>(T attribute) where T : AttributeMetadata
    {
        Set(attribute, nameof(AttributeMetadata.RequiredLevel),
            new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired));
        Set(attribute, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
        return attribute;
    }

    private static void Set(object target, string property, object? value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);
}
