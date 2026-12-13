/*
檔案整體說明
目的與定位：保護 CR-B-011 暫定 G2-1 歷史／收據 adapter 的已發布 metadata fail-closed gate。
主要功能與流程：以合成 IOrganizationService 回傳固定 WhoAmI、兩個候選實體及兩個父實體關聯 metadata，驗證精確兩把 Active key、
UserOwned、Audit、Primary ID／Name、RowVersion、Concurrency、欄位 RequiredLevel、型別／長度／Lookup target、
父列 Delete=Restrict／Merge=Cascade、UserLocal DateAndTime 及 Selected／NoVerseAvailable 選項值。負向案例逐欄注入缺必填程度、
Delete／Merge 策略漂移及錯 Owner／Audit。
使用邊界與維護：Fixture 由單一測試擁有，所有 SDK 呼叫均在 Moq strict substitute 內完成，Create／Update／
ExecuteTransaction 永遠拒絕。這些案例僅驗離線 capability gate，不連 D365、不發布結構，也不證明候選已核定。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>已發布 metadata 不完全等於暫定 CR-B-011 契約時，能力保持關閉且不執行資料列操作。</summary>
public sealed class D365VerseReplySchemaCapabilityTests
{
    private static readonly Guid Organization = D365VerseReplySchemaCapability.GoodsShepherd20Organization;

    /// <summary>完整候選 metadata 只開啟能力純值，不會因此寫入任何 D365 資料列。</summary>
    [Fact]
    public void PublishedCandidateShape_ReportsReadyWithoutDataWrites()
    {
        var fixture = new Fixture();

        var result = D365VerseReplySchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.True(result.IsReady);
        Assert.Empty(result.Blockers);
        Assert.Equal(4, fixture.MetadataReads);
        Assert.Equal(0, fixture.DataWrites);
        Assert.Equal(1, fixture.ReleasedLeases);
    }

    /// <summary>每個不符欄鍵、RequiredLevel、父列刪除策略、選項或 Owner/Audit 前置都回報未就緒。</summary>
    [Theory]
    [InlineData("primary-type")]
    [InlineData("history-key-order")]
    [InlineData("receipt-key-state")]
    [InlineData("receipt-status")]
    [InlineData("receipt-verse-required")]
    [InlineData("receipt-owner")]
    [InlineData("receipt-audit")]
    [InlineData("history-primary-name")]
    [InlineData("receipt-primary-name")]
    [InlineData("history-name-required")]
    [InlineData("history-tenant-required")]
    [InlineData("history-contact-required")]
    [InlineData("history-recent-required")]
    [InlineData("receipt-name-required")]
    [InlineData("receipt-tenant-required")]
    [InlineData("receipt-contact-required")]
    [InlineData("receipt-channel-required")]
    [InlineData("receipt-operation-required")]
    [InlineData("receipt-status-required")]
    [InlineData("receipt-selectedon-required")]
    [InlineData("history-tenant-cascade")]
    [InlineData("history-contact-cascade")]
    [InlineData("receipt-tenant-cascade")]
    [InlineData("receipt-contact-cascade")]
    [InlineData("history-tenant-merge")]
    [InlineData("history-contact-merge")]
    [InlineData("receipt-tenant-merge")]
    [InlineData("receipt-contact-merge")]
    public void CandidateMetadataMismatch_FailsClosedBeforeDataWrites(string mismatch)
    {
        var fixture = new Fixture(mismatch);

        var result = D365VerseReplySchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(result.IsReady);
        Assert.NotEmpty(result.Blockers);
        Assert.Equal(0, fixture.DataWrites);
    }

    /// <summary>部署預期組織不符 goodshepherd20 時，連 WhoAmI lease 也不借用。</summary>
    [Fact]
    public void WrongOrganization_StopsBeforeLeaseAcquisition()
    {
        var fixture = new Fixture();

        Assert.Throws<InvalidOperationException>(() =>
            D365VerseReplySchemaCapability.Read(fixture.Manager.Object, Guid.NewGuid()));

        Assert.Equal(0, fixture.MetadataReads);
        Assert.Equal(0, fixture.AcquiredLeases);
        Assert.Equal(0, fixture.DataWrites);
    }

    /// <summary>每個 fixture 僅持有兩張合成 metadata 與 strict SDK／lease 替身。</summary>
    private sealed class Fixture
    {
        internal Fixture(string? mismatch = null)
        {
            var history = Metadata("new_gs2versehistory", "new_gs2versehistoryid",
                new EntityKeyMetadata
                {
                    LogicalName = "new_ak_gs2versehistory_contact",
                    KeyAttributes = mismatch == "history-key-order"
                        ? ["new_contactid", "new_tenantid"]
                        : ["new_tenantid", "new_contactid"]
                }, HistoryFields(mismatch), mismatch);
            var receipt = Metadata("new_gs2versereceipt", "new_gs2versereceiptid",
                new EntityKeyMetadata
                {
                    LogicalName = "new_ak_gs2versereceipt_operation",
                    KeyAttributes = ["new_operationid"]
                }, ReceiptFields(mismatch), mismatch);
            var account = ParentMetadata("account",
                Relationship("new_gs2versehistory", "new_tenantid", mismatch),
                Relationship("new_gs2versereceipt", "new_tenantid", mismatch));
            var contact = ParentMetadata("contact",
                Relationship("new_gs2versehistory", "new_contactid", mismatch),
                Relationship("new_gs2versereceipt", "new_contactid", mismatch));
            if (mismatch == "receipt-key-state")
                SetKeyState(receipt.Keys![0], EntityKeyIndexStatus.InProgress);

            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(Service.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose()).Callback(() => ReleasedLeases++);
            Manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            Manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    AcquiredLeases++;
                    return lease.Object;
                });
            Service.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(request =>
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
                            "account" => account,
                            "contact" => contact,
                            "new_gs2versehistory" => history,
                            "new_gs2versereceipt" => receipt,
                            _ => throw new InvalidOperationException("Unexpected metadata read.")
                        };
                        return response;
                    }
                    DataWrites++;
                    throw new InvalidOperationException("Schema capability must never write data.");
                });
            Service.Setup(service => service.Create(It.IsAny<Entity>())).Returns<Entity>(_ =>
            {
                DataWrites++;
                throw new InvalidOperationException("Schema capability must never create data.");
            });
            Service.Setup(service => service.Update(It.IsAny<Entity>())).Callback(() =>
            {
                DataWrites++;
                throw new InvalidOperationException("Schema capability must never update data.");
            });
        }

        internal Mock<IOrganizationService> Service { get; }
        internal Mock<IDataverseConnectionManager> Manager { get; }
        internal int MetadataReads { get; private set; }
        internal int DataWrites { get; private set; }
        internal int AcquiredLeases { get; private set; }
        internal int ReleasedLeases { get; private set; }

        private static EntityMetadata Metadata(string table, string primaryId, EntityKeyMetadata key,
            AttributeMetadata[] fields, string? mismatch)
        {
            var metadata = new EntityMetadata { LogicalName = table };
            SetMetadataProperty(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
            SetMetadataProperty(metadata, nameof(EntityMetadata.PrimaryNameAttribute),
                (mismatch == "history-primary-name" && table == "new_gs2versehistory" ||
                 mismatch == "receipt-primary-name" && table == "new_gs2versereceipt") ? "wrong_name" : "new_name");
            var attributes = new AttributeMetadata[]
            {
                mismatch == "primary-type"
                    ? new StringAttributeMetadata { LogicalName = primaryId }
                    : new UniqueIdentifierAttributeMetadata { LogicalName = primaryId },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" }
            }.Concat(fields).ToArray();
            SetMetadataProperty(metadata, nameof(EntityMetadata.Attributes), attributes);
            SetMetadataProperty(metadata, nameof(EntityMetadata.Keys), new[] { key });
            SetMetadataProperty(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            SetMetadataProperty(metadata, nameof(EntityMetadata.OwnershipType),
                mismatch == "receipt-owner" && table == "new_gs2versereceipt"
                    ? OwnershipTypes.OrganizationOwned
                    : OwnershipTypes.UserOwned);
            SetMetadataProperty(metadata, nameof(EntityMetadata.IsAuditEnabled),
                new BooleanManagedProperty(!(mismatch == "receipt-audit" && table == "new_gs2versereceipt")));
            SetKeyState(key, EntityKeyIndexStatus.Active);
            return metadata;
        }

        private static AttributeMetadata[] HistoryFields(string? mismatch) =>
        [
            Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                mismatch != "history-name-required"),
            Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                mismatch != "history-tenant-required"),
            Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
                mismatch != "history-contact-required"),
            Required(new MemoAttributeMetadata { LogicalName = "new_recentverseids", MaxLength = 4000 },
                mismatch != "history-recent-required")
        ];

        private static AttributeMetadata[] ReceiptFields(string? mismatch)
        {
            var options = mismatch == "receipt-status"
                ? new OptionMetadataCollection([new OptionMetadata(new Label("Selected", 1033), 100000000)])
                : new OptionMetadataCollection([
                    new OptionMetadata(new Label("Selected", 1033), 100000000),
                    new OptionMetadata(new Label("NoVerseAvailable", 1033), 100000001)
                ]);
            var status = new PicklistAttributeMetadata { LogicalName = "new_selectionstatus" };
            var verse = new LookupAttributeMetadata { LogicalName = "new_verseid", Targets = ["new_verse"] };
            SetMetadataProperty(verse, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(mismatch == "receipt-verse-required"
                    ? AttributeRequiredLevel.ApplicationRequired
                    : AttributeRequiredLevel.None));
            SetMetadataProperty(status, nameof(PicklistAttributeMetadata.OptionSet), new OptionSetMetadata(options));
            return
            [
                Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                    mismatch != "receipt-name-required"),
                Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                    mismatch != "receipt-tenant-required"),
                Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
                    mismatch != "receipt-contact-required"),
                Required(new LookupAttributeMetadata { LogicalName = "new_channelid", Targets = ["new_linechannel"] },
                    mismatch != "receipt-channel-required"),
                Required(new StringAttributeMetadata { LogicalName = "new_operationid", MaxLength = 36 },
                    mismatch != "receipt-operation-required"),
                Required(status, mismatch != "receipt-status-required"),
                verse,
                Required(new DateTimeAttributeMetadata
                {
                    LogicalName = "new_selectedon",
                    DateTimeBehavior = DateTimeBehavior.UserLocal,
                    Format = DateTimeFormat.DateAndTime
                }, mismatch != "receipt-selectedon-required")
            ];
        }

        /// <summary>建立父教會或 Contact 關聯 metadata，並可獨立注入 Delete 或 Merge 策略漂移。</summary>
        private static EntityMetadata ParentMetadata(string logicalName,
            params OneToManyRelationshipMetadata[] relationships)
        {
            var metadata = new EntityMetadata { LogicalName = logicalName };
            SetMetadataProperty(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
            return metadata;
        }

        private static OneToManyRelationshipMetadata Relationship(string childTable, string field, string? mismatch)
        {
            var tableName = childTable == "new_gs2versehistory" ? "history" : "receipt";
            var fieldName = field == "new_tenantid" ? "tenant" : "contact";
            return new OneToManyRelationshipMetadata
            {
                ReferencingEntity = childTable,
                ReferencingAttribute = field,
                CascadeConfiguration = new CascadeConfiguration
                {
                    Delete = mismatch == $"{tableName}-{fieldName}-cascade"
                        ? CascadeType.Cascade
                        : CascadeType.Restrict,
                    Merge = mismatch == $"{tableName}-{fieldName}-merge"
                        ? CascadeType.NoCascade
                        : CascadeType.Cascade
                }
            };
        }

        /// <summary>合成欄位明確標示核定 requiredness，並可注入 RequiredLevel 缺件。</summary>
        private static T Required<T>(T attribute, bool required) where T : AttributeMetadata
        {
            SetMetadataProperty(attribute, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(required
                    ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None));
            return attribute;
        }

        private static void SetMetadataProperty(object target, string property, object? value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);

        private static void SetKeyState(EntityKeyMetadata key, EntityKeyIndexStatus state) =>
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, state);
    }
}
