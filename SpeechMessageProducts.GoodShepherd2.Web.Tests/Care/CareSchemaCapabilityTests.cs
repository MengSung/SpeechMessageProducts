/*
檔案整體說明
目的與定位：保護 G2-3 D365 關懷介接啟用前的已發布結構與組織身分門檻。
主要功能與流程：以合成 IOrganizationService 回傳 WhoAmI 與兩張 Care 表 metadata，注入缺表、缺欄、錯主鍵、
非 Active 任務替代鍵、未啟用樂觀並行、缺 versionnumber 及未具備關懷紀錄原操作鍵等狀態。
使用邊界與維護：測試只使用記憶體合成 SDK，斷言錯誤組織在讀 metadata 前拒絕、形狀未就緒不取得寫入權，
且 SDK Create／Update 呼叫維持零。每個 fixture 只在單案生命週期內持有合成資料，沒有連線或背景工作。
測試證明的是離線 capability gate，不代表 D365 實機 metadata 或原子交易已驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>驗證關懷 D365 adapter 只在固定組織及已發布結構完整時宣告可用，未知資料不可取得寫入路徑。</summary>
public sealed class CareSchemaCapabilityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>合成 phase 10 metadata 與權威身分可讀回，但缺少 CareLog 原操作唯一鍵時保持不可交易且零寫入。</summary>
    [Fact]
    public void PublishedPhase10Schema_ReportsMissingCareLogIdempotencyKeyWithoutWrites()
    {
        var fixture = new Fixture();

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.CanTransact);
        Assert.Contains("new_carelog 未發布可對帳的原操作唯一鍵", readiness.Blockers);
        Assert.Equal(2, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>原操作欄與教會分區 Active 鍵發布後才允許交易能力，唯讀 gate 仍不得寫入資料列。</summary>
    [Fact]
    public void PublishedCareLogOperationKey_AllowsCapabilityWithoutWritingRows()
    {
        var fixture = new Fixture(careLogIdempotencyKey: true);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.True(readiness.CanTransact);
        Assert.Empty(readiness.Blockers);
        Assert.Equal(2, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>缺任務主鍵、RowVersion 或 Active 替代鍵任一能力時不宣告可寫，且不會呼叫 SDK 修改。</summary>
    [Theory]
    [InlineData("primary")]
    [InlineData("version")]
    [InlineData("key")]
    [InlineData("concurrency")]
    [InlineData("field")]
    public void MissingTaskConcurrencyCapability_FailsClosed(string missing)
    {
        var fixture = new Fixture(missing);

        var readiness = D365CareSchemaCapability.Read(fixture.Manager.Object, Organization);

        Assert.False(readiness.CanTransact);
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
    private sealed class Fixture
    {
        public Fixture(string? missing = null, bool wrongOrganization = false, bool careLogIdempotencyKey = false)
        {
            var task = Metadata("new_caretask", "new_caretaskid", true,
                new EntityKeyMetadata
                {
                    LogicalName = "new_ak_caretask",
                    KeyAttributes = ["new_tenantid", "new_contactid", "new_reason", "new_triggerweek"]
                });
            SetKeyState(task.Keys![0], missing == "key" ? EntityKeyIndexStatus.InProgress : EntityKeyIndexStatus.Active);
            if (missing == "primary") SetMetadataProperty(task, nameof(EntityMetadata.PrimaryIdAttribute), "new_wrongid");
            if (missing == "version") SetMetadataProperty(task, nameof(EntityMetadata.Attributes), task.Attributes!.Where(attribute => attribute.LogicalName != "versionnumber").ToArray());
            if (missing == "concurrency") SetConcurrency(task, false);
            if (missing == "field") SetMetadataProperty(task, nameof(EntityMetadata.Attributes), task.Attributes!.Where(attribute => attribute.LogicalName != "new_taskstatus").ToArray());
            var careLog = careLogIdempotencyKey
                ? Metadata("new_carelog", "new_carelogid", true, new EntityKeyMetadata
                {
                    LogicalName = "new_ak_carelog_operation",
                    KeyAttributes = ["new_tenantid", "new_operationid"]
                })
                : Metadata("new_carelog", "new_carelogid", true);
            if (careLogIdempotencyKey)
                SetMetadataProperty(careLog, nameof(EntityMetadata.Attributes), careLog.Attributes!
                    .Append((AttributeMetadata)new StringAttributeMetadata { LogicalName = "new_operationid", MaxLength = 36 }).ToArray());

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
            }.Concat(requiredFields.Select(field => (AttributeMetadata)new StringAttributeMetadata { LogicalName = field })).ToArray());
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, concurrency);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, keys);
            foreach (var key in keys)
                SetKeyState(key, EntityKeyIndexStatus.Active);
            return metadata;
        }

        private static void SetConcurrency(EntityMetadata metadata, bool enabled) =>
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, enabled);

        private static void SetMetadataProperty(EntityMetadata metadata, string property, object value) =>
            typeof(EntityMetadata).GetProperty(property)!.SetValue(metadata, value);

        private static void SetKeyState(EntityKeyMetadata key, EntityKeyIndexStatus state) =>
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, state);
    }
}
