/*
檔案整體說明
合成派送層級依 CR-B-015 使用局部選項，注入任務整數碼以驗證欄位漂移會阻止交易。
本檔的週快照與投遞合成欄位亦供關懷交易測試逐案建立，以免兩個守門使用相異結構。
目的與定位：保護 G2-3 D365 關懷介接的固定組織、核心任務／結果結構及【暫定】派送 outbox 候選門檻。
主要功能與流程：以合成 IOrganizationService 回傳 WhoAmI、Care 表、原小組及 outbox metadata，注入缺表、缺欄、錯主鍵、
原操作選填、反序鍵、非 Active 任務替代鍵、未啟用樂觀並行、缺 versionnumber 及未具備關懷紀錄原操作鍵等狀態。
使用邊界與維護：測試只使用記憶體合成 SDK，斷言錯誤組織在讀 metadata 前拒絕、形狀未就緒不取得寫入權，
且 SDK Create／Update 呼叫維持零。每個 fixture 只在單案生命週期內持有合成資料，沒有連線或背景工作。
測試證明的是離線 capability gate，不代表 D365 實機 metadata 或原子交易已驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>驗證 Care 候選結構只在固定組織與 metadata 形狀相符時通過，且始終不寫資料列。</summary>
public sealed class CareSchemaCapabilityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>phase 10 形狀缺原小組、原操作鍵與 outbox 時保持 shape not ready 且零寫入。</summary>
    [Fact]
    public void PublishedPhase10Schema_ReportsMissingCareLogIdempotencyKeyWithoutWrites()
    {
        var fixture = new Fixture();

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.SchemaReady);
        Assert.Contains("new_carelog 未發布可對帳的原操作唯一鍵", readiness.Blockers);
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_originalgroupid", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains("new_caredeliveryoutbox", StringComparison.Ordinal));
        Assert.Equal(5, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>候選原小組、原操作與 outbox shape 完整時只回 schema ready，唯讀 gate 仍不得寫入資料列。</summary>
    [Fact]
    public void CompleteSyntheticCandidateShape_AllowsSchemaReadinessWithoutWritingRows()
    {
        var fixture = new Fixture(candidateReady: true);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.True(readiness.SchemaReady, string.Join("; ", readiness.Blockers));
        Assert.Empty(readiness.Blockers);
        Assert.Equal(5, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>F4 既有投遞只依賴核心與 outbox；新任務建立專用週快照缺件不得阻擋派送結構。</summary>
    [Fact]
    public void DispatchReadiness_DoesNotRequireWeeklySnapshotSchema()
    {
        var fixture = new Fixture(missing: "weekly-version", candidateReady: true);

        var readiness = D365CareSchemaCapability.ReadForDispatch(fixture.Manager.Object, Organization);

        Assert.True(readiness.SchemaReady, string.Join("; ", readiness.Blockers));
        Assert.Empty(readiness.Blockers);
        Assert.Equal(4, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>核心 readiness 只讀任務、日誌與原小組關聯，不碰派送 outbox 或建立專用週快照。</summary>
    [Fact]
    public void CoreReadiness_OnlyReadsCoreAndPastoralRelationship()
    {
        var fixture = new Fixture();

        var readiness = D365CareSchemaCapability.ReadCore(fixture.Manager.Object, Organization);

        Assert.False(readiness.SchemaReady);
        Assert.Equal(3, fixture.MetadataReads);
        Assert.DoesNotContain(readiness.Blockers,
            blocker => blocker.Contains("new_caredeliveryoutbox", StringComparison.Ordinal));
        Assert.DoesNotContain(readiness.Blockers,
            blocker => blocker.Contains("new_gs2weeklysnapshot", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>缺任務主鍵、RowVersion 或 Active 替代鍵任一能力時不宣告可寫，且不會呼叫 SDK 修改。</summary>
    [Theory]
    [InlineData("operation-optional")]
    [InlineData("operation-order")]
    [InlineData("primary")]
    [InlineData("version")]
    [InlineData("key")]
    [InlineData("key-order")]
    [InlineData("concurrency")]
    [InlineData("field")]
    public void MissingTaskConcurrencyCapability_FailsClosed(string missing)
    {
        var fixture = new Fixture(missing, candidateReady: true);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.SchemaReady);
        Assert.NotEmpty(readiness.Blockers);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>原牧養節點關聯必須保留歷史任務，不接受刪除級聯、合併級聯或關聯缺失。</summary>
    [Theory]
    [InlineData("group-relationship")]
    [InlineData("group-delete")]
    [InlineData("group-merge")]
    [InlineData("group-required")]
    public void OriginalGroupRelationship_MustRestrictDeleteAndPreventMergeCascade(string mismatch)
    {
        var fixture = new Fixture(candidateReady: true, relationshipMismatch: mismatch);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.SchemaReady);
        Assert.Contains(readiness.Blockers, blocker => blocker.Contains(mismatch == "group-required"
            ? "new_originalgroupid 必須是選填" : "new_originalgroupid relationship", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>依 CR-B-015 獨立列出三種正式選項，驗證任務整數與派送選項在往返時保持同一受眾。</summary>
    [Theory]
    [InlineData(CareEscalationLevel.Group, 100000000)]
    [InlineData(CareEscalationLevel.Area, 100000001)]
    [InlineData(CareEscalationLevel.Pastor, 100000002)]
    public void DeliveryLevel_RoundTripsPublishedChoice(CareEscalationLevel level, int choice)
    {
        Assert.Equal(choice, CareDeliveryLevel.Encode(level));
        Assert.Equal(level, CareDeliveryLevel.Decode(choice));
        Assert.Throws<InvalidOperationException>(() => CareDeliveryLevel.Decode((int)level));
    }

    /// <summary>F4 原事件候選的欄型、上限、Active 唯一鍵及併發能力漂移時拒絕 shape readiness。</summary>
    [Theory]
    [InlineData("outbox-level")]
    [InlineData("outbox-key")]
    [InlineData("outbox-eventid")]
    [InlineData("outbox-target")]
    [InlineData("outbox-concurrency")]
    public void DeliveryOutboxCandidate_MustMatchExactSchemaAndActiveKey(string mismatch)
    {
        var fixture = new Fixture(candidateReady: true, outboxMismatch: mismatch);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.SchemaReady);
        Assert.NotEmpty(readiness.Blockers);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>固定部署組織與 SDK WhoAmI 不相同時，拒絕在讀取任何 Care metadata 前繼續。</summary>
    [Fact]
    public void WrongOrganization_StopsBeforeMetadataRead()
    {
        var fixture = new Fixture(wrongOrganization: true);

        Assert.Throws<InvalidOperationException>(() =>
            D365CareSchemaCapability.Read(fixture.Manager.Object, Organization));

        Assert.Equal(0, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>測試 owner 持有嚴格合成 SDK；metadata 僅回傳固定產品 phase 10 結構且任何非讀取訊息都計為寫入。</summary>
    internal sealed class Fixture
    {
        public Fixture(string? missing = null, bool wrongOrganization = false, bool candidateReady = false,
            string? relationshipMismatch = null, string? outboxMismatch = null)
        {
            var taskKey = missing == "key-order"
                ? new[] { "new_tenantid", "new_contactid", "new_reason", "new_triggerweek" }
                : new[] { "new_contactid", "new_reason", "new_tenantid", "new_triggerweek" };
            var task = Metadata("new_caretask", "new_caretaskid", true,
                new EntityKeyMetadata
                {
                    LogicalName = "new_ak_caretask",
                    KeyAttributes = taskKey
                });
            SetKeyState(task.Keys![0], missing == "key" ? EntityKeyIndexStatus.InProgress : EntityKeyIndexStatus.Active);
            if (missing == "primary") SetMetadataProperty(task, nameof(EntityMetadata.PrimaryIdAttribute), "new_wrongid");
            if (missing == "version") SetMetadataProperty(task, nameof(EntityMetadata.Attributes), task.Attributes!.Where(attribute => attribute.LogicalName != "versionnumber").ToArray());
            if (missing == "concurrency") SetConcurrency(task, false);
            if (missing == "field") SetMetadataProperty(task, nameof(EntityMetadata.Attributes), task.Attributes!.Where(attribute => attribute.LogicalName != "new_taskstatus").ToArray());
            if (candidateReady && missing != "field")
            {
                var originalGroup = new LookupAttributeMetadata
                    { LogicalName = "new_originalgroupid", Targets = ["new_pastoralnode"] };
                SetMetadataProperty(originalGroup, nameof(AttributeMetadata.RequiredLevel),
                    new AttributeRequiredLevelManagedProperty(relationshipMismatch == "group-required"
                        ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None));
                SetMetadataProperty(task, nameof(EntityMetadata.Attributes), task.Attributes!
                    .Append(originalGroup).ToArray());
            }
            var careLog = candidateReady
                ? Metadata("new_carelog", "new_carelogid", true, new EntityKeyMetadata
                {
                    LogicalName = "new_ak_carelog_operation",
                    KeyAttributes = missing == "operation-order"
                        ? ["new_tenantid", "new_operationid"] : ["new_operationid", "new_tenantid"]
                })
                : Metadata("new_carelog", "new_carelogid", true);
            if (candidateReady)
                SetMetadataProperty(careLog, nameof(EntityMetadata.Attributes), careLog.Attributes!
                    .Append((AttributeMetadata)new StringAttributeMetadata
                    {
                        LogicalName = "new_operationid", MaxLength = 36,
                        RequiredLevel = new AttributeRequiredLevelManagedProperty(missing == "operation-optional"
                            ? AttributeRequiredLevel.None : AttributeRequiredLevel.ApplicationRequired)
                    }).ToArray());
            var outbox = OutboxMetadata(candidateReady, outboxMismatch);
            var pastoralNode = PastoralNodeMetadata(candidateReady, relationshipMismatch);
            var weeklySnapshot = WeeklySnapshotMetadata(missing);

            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(Service.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose());
            Manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            Manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
            Service.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(request =>
                {
                    if (request is WhoAmIRequest)
                    {
                        var identity = new WhoAmIResponse();
                        identity.Results["OrganizationId"] = wrongOrganization ? Guid.NewGuid() : Organization;
                        identity.Results["UserId"] = Guid.NewGuid();
                        identity.Results["BusinessUnitId"] = Guid.NewGuid();
                        return identity;
                    }

                    if (request is RetrieveEntityRequest read)
                    {
                        MetadataReads++;
                        Assert.False(read.RetrieveAsIfPublished);
                        var metadata = read.LogicalName switch
                        {
                            "new_caretask" => task,
                            "new_carelog" => careLog,
                            "new_caredeliveryoutbox" => outbox,
                            "new_pastoralnode" => pastoralNode,
                            "new_gs2weeklysnapshot" => weeklySnapshot,
                            _ => throw new InvalidOperationException("Unexpected metadata entity.")
                        };
                        var response = new RetrieveEntityResponse();
                        response.Results["EntityMetadata"] = metadata;
                        return response;
                    }

                    Writes++;
                    throw new InvalidOperationException("Care schema capability must not write data.");
                });
        }

        public Mock<IOrganizationService> Service { get; }
        public Mock<IDataverseConnectionManager> Manager { get; }
        public int MetadataReads { get; private set; }
        public int Writes { get; private set; }

        private static EntityMetadata Metadata(string logicalName, string primaryId, bool concurrency,
            params EntityKeyMetadata[] keys)
        {
            var metadata = new EntityMetadata
            {
                LogicalName = logicalName
            };
            SetMetadataProperty(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
            var requiredFields = logicalName == "new_caretask"
                ? new[] { "new_name", "new_tenantid", "new_contactid", "new_reason", "new_triggerweek", "new_assigneecontactid",
                    "new_dueon", "new_taskstatus", "new_resultcode", "new_escalationlevel" }
                : new[] { "new_name", "new_tenantid", "new_caretaskid", "new_actorcontactid", "new_loggedon", "new_resultcode" };
            SetMetadataProperty(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = primaryId },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" }
            }.Concat(requiredFields.Select(field => CreateRequiredFieldMetadata(logicalName, field))).ToArray());
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, concurrency);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, keys);
            foreach (var key in keys)
                SetKeyState(key, EntityKeyIndexStatus.Active);
            return metadata;
        }

        /// <summary>依正式 CareTask 與 CareLog 欄位契約建立有型別的合成 metadata，避免 readiness 測試以寬鬆字串假資料通過。</summary>
        private static AttributeMetadata CreateRequiredFieldMetadata(string table, string field) => (table, field) switch
        {
            ("new_caretask", "new_name") => new StringAttributeMetadata { LogicalName = field, MaxLength = 100 },
            ("new_caretask", "new_tenantid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["account"] },
            ("new_caretask", "new_contactid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["contact"] },
            ("new_caretask", "new_reason") => new PicklistAttributeMetadata { LogicalName = field },
            ("new_caretask", "new_triggerweek") => new StringAttributeMetadata { LogicalName = field, MaxLength = 8 },
            ("new_caretask", "new_assigneecontactid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["contact"] },
            ("new_caretask", "new_dueon") => new DateTimeAttributeMetadata { LogicalName = field },
            ("new_caretask", "new_taskstatus") => new PicklistAttributeMetadata { LogicalName = field },
            ("new_caretask", "new_resultcode") => new PicklistAttributeMetadata { LogicalName = field },
            ("new_caretask", "new_escalationlevel") => new IntegerAttributeMetadata { LogicalName = field },
            ("new_carelog", "new_name") => new StringAttributeMetadata { LogicalName = field, MaxLength = 100 },
            ("new_carelog", "new_tenantid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["account"] },
            ("new_carelog", "new_caretaskid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["new_caretask"] },
            ("new_carelog", "new_actorcontactid") => new LookupAttributeMetadata { LogicalName = field, Targets = ["contact"] },
            ("new_carelog", "new_loggedon") => new DateTimeAttributeMetadata { LogicalName = field },
            ("new_carelog", "new_resultcode") => new PicklistAttributeMetadata { LogicalName = field },
            _ => new StringAttributeMetadata { LogicalName = field }
        };

        /// <summary>建立 G2-2【暫定】週快照版本欄；缺欄或錯型測試必須使 G2-3 gate 保持 fail closed。</summary>
        internal static EntityMetadata WeeklySnapshotMetadata(string? mismatch)
        {
            var metadata = Metadata("new_gs2weeklysnapshot", "new_gs2weeklysnapshotid", true);
            SetMetadataProperty(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_gs2weeklysnapshotid" },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" },
                new StringAttributeMetadata { LogicalName = "new_version", MaxLength = mismatch == "weekly-version" ? 18 : 19 }
            });
            return metadata;
        }

        /// <summary>建立線 C【暫定】outbox 欄位與 Active key；錯配 fixture 驗證離線 gate 的精確拒絕。</summary>
        internal static EntityMetadata OutboxMetadata(bool candidateReady, string? mismatch)
        {
            if (!candidateReady)
                return Metadata("new_caredeliveryoutbox", "new_caredeliveryoutboxid", true);
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_caredeliveryoutbox",
                KeyAttributes = mismatch == "outbox-key"
                    ? ["new_eventid"]
                    : ["new_eventid", "new_tenantid"]
            };
            var metadata = Metadata("new_caredeliveryoutbox", "new_caredeliveryoutboxid",
                mismatch != "outbox-concurrency", key);
            SetMetadataProperty(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_caredeliveryoutboxid" },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" },
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                new LookupAttributeMetadata { LogicalName = "new_caretaskid", Targets = ["new_caretask"] },
                new StringAttributeMetadata { LogicalName = "new_eventid", MaxLength = mismatch == "outbox-eventid" ? 35 : 36 },
                new LookupAttributeMetadata { LogicalName = "new_recipientcontactid", Targets = [mismatch == "outbox-target" ? "account" : "contact"] },
                new StringAttributeMetadata { LogicalName = "new_channelkey", MaxLength = 20 },
                new StringAttributeMetadata { LogicalName = "new_liffid", MaxLength = 128 },
                new PicklistAttributeMetadata
                {
                    LogicalName = "new_level",
                    OptionSet = new OptionSetMetadata
                    {
                        IsGlobal = false,
                        Options =
                        {
                            new OptionMetadata { Value = 100000002 },
                            new OptionMetadata { Value = mismatch == "outbox-level" ? 0 : 100000000 },
                            new OptionMetadata { Value = 100000001 }
                        }
                    }
                }
            });
            return metadata;
        }

        /// <summary>建立原牧養節點父實體的合成 relationship metadata，可注入 Delete／Merge 漂移。</summary>
        private static EntityMetadata PastoralNodeMetadata(bool candidateReady, string? mismatch)
        {
            var metadata = Metadata("new_pastoralnode", "new_pastoralnodeid", true);
            var relationships = candidateReady && mismatch != "group-relationship"
                ? new[]
                {
                    new OneToManyRelationshipMetadata
                    {
                        ReferencingEntity = "new_caretask",
                        ReferencingAttribute = "new_originalgroupid",
                        CascadeConfiguration = new CascadeConfiguration
                        {
                            Delete = mismatch == "group-delete" ? CascadeType.Cascade : CascadeType.Restrict,
                            Merge = mismatch == "group-merge" ? CascadeType.Cascade : CascadeType.NoCascade
                        }
                    }
                }
                : Array.Empty<OneToManyRelationshipMetadata>();
            SetMetadataProperty(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
            return metadata;
        }

        private static void SetConcurrency(EntityMetadata metadata, bool enabled) =>
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, enabled);

        private static void SetMetadataProperty(object metadata, string property, object value) =>
            metadata.GetType().GetProperty(property)!.SetValue(metadata, value);

        private static void SetKeyState(EntityKeyMetadata key, EntityKeyIndexStatus state) =>
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, state);
    }
}
