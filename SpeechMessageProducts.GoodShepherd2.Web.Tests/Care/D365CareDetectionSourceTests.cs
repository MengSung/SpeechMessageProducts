/*
檔案整體說明
目的與定位：驗證 G2-3 的 D365 正向小組簽到 reader 在合成 SDK 下只發布已核對的同教會資料。
主要功能與流程：以固定 goodshepherd20 WhoAmI、phase10 出席 metadata、測試教會、有效會友、小組及牧養節點
合成讀取。缺失或非 Active 的去重鍵須在任何資料列查詢前 fail closed；合法簽到只把該週標為 Present，其他週
保持 Unknown，初訪週保持空值。測試同時斷言查詢範圍、零 SDK 寫入與租約釋放。
使用邊界與維護：所有依賴都是記憶體內 Moq SDK，沒有網路或實機組織。故障注入涵蓋缺鍵與錯範圍資料，測試
直接檢查 F4 純值快照及精確 SDK 操作種類。每個 fixture 獨立擁有 lease 與服務替身，Dispose 後不保留狀態。
測試僅證明已發布正證 reader 的離線行為，不證明應出席週期、缺席來源、首次造訪來源、原子 Care writer 或實機。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>以合成 Dataverse SDK 驗證關懷出席正證 reader 的讀取邊界、fail-closed 與資源歸還。</summary>
public sealed class D365CareDetectionSourceTests
{
    private static readonly Guid Organization = D365CareSchemaCapability.GoodsShepherd20Organization;
    private static readonly Guid Church = Guid.NewGuid();
    private static readonly Guid Contact = Guid.NewGuid();
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly Guid Node = Guid.NewGuid();
    private static readonly Guid Leader = Guid.NewGuid();
    private static readonly DateTime TriggerWeek = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTimeOffset Scheduled = new(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);

    /// <summary>缺少已發布 Active 去重鍵時，在查任何出席列前拒絕並歸還唯一 lease。</summary>
    [Fact]
    public async Task ReadAsync_MissingPublishedKey_FailsBeforeDataQueryAndReleasesLease()
    {
        var fixture = new Fixture(activeKey: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Source.ReadAsync(
            new AttendanceScope(Organization, Church), Scheduled, TriggerWeek, 500, default));

        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>有效正向小組簽到只標 Present，其餘十一週均為 Unknown，並維持唯讀與租約確定歸還。</summary>
    [Fact]
    public async Task ReadAsync_ValidPositiveAttendance_PublishesBoundedUnknownPreservingSnapshot()
    {
        var fixture = new Fixture(activeKey: true);

        var batch = await fixture.Source.ReadAsync(new AttendanceScope(Organization, Church),
            Scheduled, TriggerWeek, 500, default);

        var candidate = Assert.Single(batch!.Candidates);
        Assert.Equal(Organization, candidate.Subject.Scope.OrganizationId);
        Assert.Equal(Church, candidate.Subject.Scope.ChurchId);
        Assert.Equal(Contact, candidate.Subject.ContactId);
        Assert.Equal(Group, candidate.Subject.GroupId);
        Assert.Equal(Leader, candidate.Leader.ContactId);
        Assert.Equal(CareWorkerRole.GroupLeader, candidate.Leader.Role);
        Assert.Equal(12, candidate.Attendance.Weeks.Count);
        Assert.Equal(CareAttendanceState.Present, candidate.Attendance.Weeks[0].State);
        Assert.All(candidate.Attendance.Weeks.Skip(1), week => Assert.Equal(CareAttendanceState.Unknown, week.State));
        Assert.Null(candidate.Attendance.FirstVisitWeek);
        Assert.Equal(1, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
    }

    /// <summary>測試 owner 建立單次 SDK lease，提供固定 metadata 與同教會純合成資料列。</summary>
    private sealed class Fixture
    {
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);

        internal Fixture(bool activeKey)
        {
            var metadata = CreateAttendanceMetadata(activeKey);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(service.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => LeaseFaults++);
            lease.Setup(value => value.Dispose()).Callback(() => LeaseDisposals++);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);

            service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                {
                    var identity = new WhoAmIResponse();
                    identity.Results["OrganizationId"] = Organization;
                    identity.Results["UserId"] = Guid.NewGuid();
                    identity.Results["BusinessUnitId"] = Guid.NewGuid();
                    return identity;
                }

                if (request is RetrieveEntityRequest retrieve)
                {
                    Assert.Equal("new_present_record", retrieve.LogicalName);
                    Assert.False(retrieve.RetrieveAsIfPublished);
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = metadata;
                    return response;
                }

                Writes++;
                throw new InvalidOperationException("唯讀來源不允許送出 SDK 寫入要求。");
            });
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                RowQueries++;
                var attendanceQuery = Assert.IsType<QueryExpression>(query);
                Assert.Equal("new_present_record", attendanceQuery.EntityName);
                Assert.Equal(6001, attendanceQuery.TopCount);
                Assert.Contains(attendanceQuery.Criteria.Conditions, condition =>
                    condition.AttributeName == "new_list_new_present_record" && condition.Operator == ConditionOperator.NotNull);
                Assert.Contains(attendanceQuery.LinkEntities, link => link.LinkToEntityName == "contact" &&
                    link.LinkCriteria.Conditions.Any(condition => condition.AttributeName == "parentcustomerid" &&
                        condition.Operator == ConditionOperator.Equal && condition.Values.Contains(Church)));
                var row = new Entity("new_present_record", Guid.NewGuid())
                {
                    ["new_contact_new_present_record"] = new EntityReference("contact", Contact),
                    ["new_list_new_present_record"] = new EntityReference("list", Group),
                    ["new_sunday_date"] = new DateTime(2026, 12, 6, 1, 0, 0, DateTimeKind.Utc),
                    ["new_weekkey"] = "20261206",
                    ["new_group_present_this_week"] = 1,
                    ["new_small_group_signing_time"] = new DateTime(2026, 12, 6, 1, 0, 0, DateTimeKind.Utc),
                    ["statecode"] = new OptionSetValue(0)
                };
                return new EntityCollection([row]);
            });
            service.Setup(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", Church)
                {
                    ["new_product"] = SpeechMessageProducts.GoodShepherd2.Web.GoodShepherd2Product.Name,
                    ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001)
                });
            service.Setup(value => value.Retrieve("contact", Contact, It.IsAny<ColumnSet>()))
                .Returns(new Entity("contact", Contact)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["parentcustomerid"] = new EntityReference("account", Church),
                    ["new_cell_list_contact"] = new EntityReference("list", Group)
                });
            service.Setup(value => value.Retrieve("contact", Leader, It.IsAny<ColumnSet>()))
                .Returns(new Entity("contact", Leader)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["parentcustomerid"] = new EntityReference("account", Church)
                });
            service.Setup(value => value.Retrieve("list", Group, It.IsAny<ColumnSet>()))
                .Returns(() => new Entity("list", Group)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", Node)
                });
            service.Setup(value => value.Retrieve("new_pastoralnode", Node, It.IsAny<ColumnSet>()))
                .Returns(new Entity("new_pastoralnode", Node)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["new_isactive"] = new OptionSetValue(100000001),
                    ["new_tenantid"] = new EntityReference("account", Church),
                    ["new_leadercontactid"] = new EntityReference("contact", Leader)
                });

            Source = new D365CareDetectionSource(manager.Object,
                new SchedulingOptions("GoodShepherd2", Organization, "Server=unused;Database=Synthetic;Integrated Security=true"),
                new ChurchClock());
        }

        internal D365CareDetectionSource Source { get; }
        internal int RowQueries { get; private set; }
        internal int Writes { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }

        /// <summary>以明確型別和私有 SDK setter 建立當前 phase10 候選 metadata。</summary>
        private static EntityMetadata CreateAttendanceMetadata(bool activeKey)
        {
            var metadata = new EntityMetadata { LogicalName = "new_present_record" };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_present_recordid");
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_present_recordid" },
                new LookupAttributeMetadata { LogicalName = "new_contact_new_present_record" },
                new LookupAttributeMetadata { LogicalName = "new_list_new_present_record" },
                new DateTimeAttributeMetadata { LogicalName = "new_sunday_date" },
                new StringAttributeMetadata { LogicalName = "new_weekkey" },
                new IntegerAttributeMetadata { LogicalName = "new_group_present_this_week" },
                new DateTimeAttributeMetadata { LogicalName = "new_small_group_signing_time" },
                new StateAttributeMetadata { LogicalName = "statecode" },
                new StringAttributeMetadata { LogicalName = "new_dedupekey" }
            });
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_presentrecord_dedupe",
                KeyAttributes = ["new_dedupekey"]
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                .SetValue(key, activeKey ? EntityKeyIndexStatus.Active : EntityKeyIndexStatus.InProgress);
            Set(metadata, nameof(EntityMetadata.Keys), new[] { key });
            return metadata;
        }

        /// <summary>封裝 metadata 反射 setter，避免測試透過不合法 SDK 寫入或網路查詢準備型別。</summary>
        private static void Set(EntityMetadata metadata, string name, object value) =>
            typeof(EntityMetadata).GetProperty(name)!.SetValue(metadata, value);
    }
}
