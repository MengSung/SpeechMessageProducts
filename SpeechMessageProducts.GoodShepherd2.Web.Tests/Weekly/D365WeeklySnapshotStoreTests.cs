/*
檔案整體說明
目的與定位：驗證 G2-2 D365 快照 store 的 Published schema gate、D19 版次及原 RowVersion CAS。
主要功能與流程：以合成 SDK 供應 UserOwned／Audit／Concurrency metadata、教會與快照列，
呼叫正式 D365WeeklySnapshotStore，並驗證首次建立、競爭拒絕、未知 Create 結果的同鍵查回。
使用邊界與維護：每案獨占合成 SDK 與 lease mock，只有本 fixture 會建立或修改本地 Entity，
不連 D365、不保存跨請求狀態，離開測試時驗證 lease 已釋放。
失敗注入與決定性斷言：錯誤欄型／Audit／Active key 名稱 gate 在資料查詢前拒絕；RowVersion 不符回傳衝突；
Create 已落列但回覆逾時時，新租約沿同教會同週原鍵讀回完整 payload，且只發出一次 Create。
離線結果不代表 Published metadata 已讀回或 LiveGS2 實機完成。
*/
using System.Globalization;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>以合成 Dataverse 回覆核對快照 CAS、D19 版次與不確定結果對帳。</summary>
public sealed class D365WeeklySnapshotStoreTests
{
    /// <summary>首次提交使用同一替代鍵建立快照並讀回完整版次與 payload。</summary>
    [Fact]
    public async Task TryPublish_CreatesAndReadsBackD19Snapshot()
    {
        using var fixture = new Fixture();

        var stored = await fixture.Store.TryPublishAsync(fixture.Candidate(1), 0, default);
        var restored = await fixture.Store.ReadAsync(fixture.Period, default);

        Assert.True(stored);
        Assert.NotNull(restored);
        Assert.Equal(1, restored.Version);
        Assert.Equal(fixture.Period, restored.Period);
        Assert.Equal(fixture.GroupId, Assert.Single(restored.Rows).GroupId);
        Assert.Equal("0000000000000000001", Assert.Single(fixture.Rows).GetAttributeValue<string>("new_version"));
        Assert.Equal(1, fixture.CreateCalls);
        Assert.Equal(0, fixture.UpdateCalls);
        Assert.Equal(2, fixture.LeaseAcquisitions);
        Assert.Equal(fixture.LeaseAcquisitions, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
        fixture.Manager.Verify(manager => manager.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(2));
        fixture.Manager.VerifyNoOtherCalls();
    }

    /// <summary>同教會同週已有較新版時返回 CAS 衝突且不追加 Create 或 Update。</summary>
    [Fact]
    public async Task TryPublish_ReturnsFalseWhenExpectedVersionIsStale()
    {
        using var fixture = new Fixture();
        await fixture.Store.TryPublishAsync(fixture.Candidate(1), 0, default);

        var changed = await fixture.Store.TryPublishAsync(fixture.Candidate(3), 2, default);

        Assert.False(changed);
        Assert.Equal(1, fixture.CreateCalls);
        Assert.Equal(0, fixture.UpdateCalls);
    }

    /// <summary>Create 已在伺服器落列但 client 回覆遺失時，只以新 lease 查回相同原鍵。</summary>
    [Fact]
    public async Task TryPublish_UnknownCreateResponseReadsBackOriginalKeyWithoutRetry()
    {
        using var fixture = new Fixture { LoseCreateResponse = true };

        var stored = await fixture.Store.TryPublishAsync(fixture.Candidate(1), 0, default);

        Assert.True(stored);
        Assert.Equal(1, fixture.CreateCalls);
        Assert.Equal(2, fixture.LeaseAcquisitions);
        Assert.Equal(fixture.LeaseAcquisitions, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>Audit metadata 不符時在第一次快照列查詢前拒絕資料操作。</summary>
    [Fact]
    public async Task ReadAsync_RejectsPublishedAuditMismatchBeforeRowQuery()
    {
        using var fixture = new Fixture { AuditEnabled = false };

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.ReadAsync(fixture.Period, default));

        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>同欄序但 Published key 名稱錯誤仍須在列查詢前拒絕，避免 plan 候選代替實際索引鍵。</summary>
    [Fact]
    public async Task ReadAsync_RejectsPublishedAlternateKeyNameMismatchBeforeRowQuery()
    {
        using var fixture = new Fixture();
        fixture.SetSnapshotKeyName("new_ak_gs2weeklysnapshot");

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.ReadAsync(fixture.Period, default));

        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>主鍵必須仍是 Uniqueidentifier wire type，不能只靠 PrimaryIdAttribute 名稱相同通過。</summary>
    [Fact]
    public async Task ReadAsync_RejectsPublishedPrimaryIdTypeMismatchBeforeRowQuery()
    {
        using var fixture = new Fixture();
        fixture.SetSnapshotPrimaryIdType(AttributeTypeCode.String);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.ReadAsync(fixture.Period, default));

        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>測試專屬 Dataverse manager、SDK、Entity 清單及 lease 計數。</summary>
    private sealed class Fixture : IDisposable
    {
        private const string Table = "new_gs2weeklysnapshot";
        private const string PrimaryId = "new_gs2weeklysnapshotid";
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        private readonly EntityMetadata metadata;
        private bool loseCreateResponse;

        internal WeeklyPeriod Period { get; } = new(
            new WeeklyScope(D365WeeklyDirectories.GoodShepherd20Organization, Guid.NewGuid()),
            new DateTime(2026, 12, 6));
        internal Guid GroupId { get; } = Guid.NewGuid();
        internal List<Entity> Rows { get; } = [];
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        internal D365WeeklySnapshotStore Store { get; }
        internal int CreateCalls { get; private set; }
        internal int UpdateCalls { get; private set; }
        internal int RowQueries { get; private set; }
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }
        internal bool LoseCreateResponse { get => loseCreateResponse; set => loseCreateResponse = value; }
        internal bool AuditEnabled { get; set; } = true;

        /// <summary>只改合成 Published metadata 的索引名稱，保留欄位、順序與 Active 狀態供負向 gate 測試。</summary>
        internal void SetSnapshotKeyName(string name)
        {
            var key = Assert.Single(metadata.Keys!);
            SetMetadata(key, nameof(EntityKeyMetadata.LogicalName), name);
        }

        /// <summary>只改合成 Primary ID attribute wire type，保留 metadata 主鍵名稱不變以注入漂移。</summary>
        internal void SetSnapshotPrimaryIdType(AttributeTypeCode type)
        {
            var primaryId = metadata.Attributes!.Single(attribute => attribute.LogicalName == PrimaryId);
            SetMetadata(primaryId, nameof(AttributeMetadata.AttributeType), type);
        }

        /// <summary>使用目前正確 Published 候選 shape 組合 SDK；每個測試可單獨注入故障。</summary>
        internal Fixture()
        {
            metadata = CreateMetadata();
            var identity = new WhoAmIResponse();
            identity.Results["OrganizationId"] = Period.Scope.OrganizationId;
            identity.Results["UserId"] = Guid.NewGuid();
            identity.Results["BusinessUnitId"] = Guid.NewGuid();
            sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest) return identity;
                if (request is RetrieveEntityRequest entityRequest)
                {
                    Assert.Equal(Table, entityRequest.LogicalName);
                    Assert.False(entityRequest.RetrieveAsIfPublished);
                    SetMetadata(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(AuditEnabled));
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = metadata;
                    return response;
                }
                if (request is CreateRequest create)
                {
                    CreateCalls++;
                    var target = create.Target;
                    var id = Guid.NewGuid();
                    var row = new Entity(Table, id) { RowVersion = "1" };
                    foreach (var attribute in target.Attributes)
                        row[attribute.Key] = attribute.Value;
                    row["statecode"] = new OptionSetValue(0);
                    row["versionnumber"] = 1L;
                    Rows.Add(row);
                    if (LoseCreateResponse)
                    {
                        LoseCreateResponse = false;
                        throw new TimeoutException("synthetic create response loss");
                    }
                    var response = new CreateResponse();
                    response.Results["id"] = id;
                    return response;
                }
                if (request is UpdateRequest update)
                {
                    UpdateCalls++;
                    var target = update.Target;
                    var row = Rows.Single(candidate => candidate.Id == target.Id);
                    foreach (var attribute in target.Attributes)
                        row[attribute.Key] = attribute.Value;
                    row.RowVersion = (int.Parse(row.RowVersion, CultureInfo.InvariantCulture) + 1)
                        .ToString(CultureInfo.InvariantCulture);
                    row["versionnumber"] = long.Parse(row.RowVersion, CultureInfo.InvariantCulture);
                    return new UpdateResponse();
                }
                throw new InvalidOperationException($"Unexpected organization request {request.RequestName}.");
            });
            sdk.Setup(service => service.Retrieve("account", Period.Scope.ChurchId, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", Period.Scope.ChurchId)
                {
                    ["new_product"] = "GoodShepherd2",
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0)
                });
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                var expression = Assert.IsType<QueryExpression>(query);
                Assert.Equal(Table, expression.EntityName);
                RowQueries++;
                var collection = new EntityCollection();
                foreach (var row in Rows)
                    collection.Entities.Add(row);
                return collection;
            });
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
            lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaults++);
            Manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                LeaseAcquisitions++;
                return lease.Object;
            });
            Store = new D365WeeklySnapshotStore(Manager.Object,
                new WeeklyDeployment(Period.Scope.OrganizationId));
        }

        /// <summary>建立單一小組的不可變快照，路徑以正式節點 ID 組成且不帶私人描述。</summary>
        internal WeeklySnapshot Candidate(long version)
        {
            var rootId = Guid.NewGuid();
            var areaId = Guid.NewGuid();
            var tree = new PastoralTreeSnapshot(Period.Scope.OrganizationId, Period.Scope.ChurchId,
            [
                new PastoralNode(rootId, null, "教會"),
                new PastoralNode(areaId, rootId, "區"),
                new PastoralNode(GroupId, areaId, "小組")
            ]);
            var path = tree.FindPath(GroupId)!;
            return new WeeklySnapshot(Period, version,
                [new WeeklyRollupRow(GroupId, areaId, path, 5, 1, 4)]);
        }

        /// <summary>完整合成 snapshot metadata，所有欄位要求與 Active key 欄序都可由 gate 驗證。</summary>
        private static EntityMetadata CreateMetadata()
        {
            var required = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired);
            var attributes = new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = PrimaryId },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" },
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100, RequiredLevel = required },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"], RequiredLevel = required },
                new StringAttributeMetadata { LogicalName = "new_weekkey", MaxLength = 8, RequiredLevel = required },
                new StringAttributeMetadata { LogicalName = "new_version", MaxLength = 19, RequiredLevel = required },
                new MemoAttributeMetadata { LogicalName = "new_payload", MaxLength = 1_000_000, RequiredLevel = required },
                new StringAttributeMetadata { LogicalName = "new_expiresweek", MaxLength = 8, RequiredLevel = required },
                new PicklistAttributeMetadata { LogicalName = "new_retentionstatus", RequiredLevel = required }
            };
            var metadata = new EntityMetadata { LogicalName = Table, OwnershipType = OwnershipTypes.UserOwned };
            SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), PrimaryId);
            SetMetadata(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
            SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            SetMetadata(metadata, nameof(EntityMetadata.Attributes), attributes);
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_gs2weeklysnapshot_tenant_week",
                KeyAttributes = ["new_tenantid", "new_weekkey"]
            };
            SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            SetMetadata(metadata, nameof(EntityMetadata.Keys), new[] { key });
            return metadata;
        }

        /// <summary>合成唯讀 SDK metadata 回應需用反射設定平台唯讀欄位。</summary>
        private static void SetMetadata(object target, string propertyName, object value) =>
            target.GetType().GetProperty(propertyName)!.SetValue(target, value);

        /// <summary>每案只釋放自身 lease；測試替身沒有外部資源。</summary>
        public void Dispose() { }
    }
}
