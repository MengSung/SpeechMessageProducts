/*
檔案整體說明
目的與定位：驗證 G2-2 D365 週報 writer 的交易上限與 UserLocal DateOnly UTC 讀回轉換。
主要功能與流程：以合成組織、教會、週鍵、牧養路徑及 251 個不同出席 ID 建立真實 Core WeeklyReport，再呼叫正式 D365WeeklyReportStore。測試確認請求在 D365 lease 與歷史 List mapping 讀取前被拒絕。
使用邊界與維護：單案持有 strict manager 與 mapping mock，沒有服務連線、租約、SDK Entity、輸入本文或背景工作。250 筆上限保證單次 ExecuteTransaction 的週報與所有出席 Lookup 全有或全無，超限時不得拆成多筆提交。
失敗注入與決定性斷言：用超過固定交易容量一筆的輸入觸發 fail closed，並以 strict mock 的零呼叫斷言證明拒絕早於 D365 和歷史來源 I/O。另以合成 D365 UTC 前一日 16:00 回讀值斷言轉換為台北週日，並拒絕本機 Kind 與錯誤週日。
*/
using Moq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護週報與所有出席 Lookup 在單一 D365 交易中的固定有界容量。</summary>
public sealed class D365WeeklyReportStoreTests
{
    /// <summary>
    /// 保護 Dataverse UserLocal／DateOnly 在 SDK 回傳前一日 UTC 時，依台北時區還原同一業務日期。
    /// 同時驗證未指定 Kind 的合成日期維持本地曆日，並拒絕本機時區值及錯週日。
    /// </summary>
    [Fact]
    public void IsWeekDate_ConvertsUserLocalDateOnlyFromUtcToTaipeiDate()
    {
        var organization = D365WeeklyDirectories.GoodShepherd20Organization;
        var period = new WeeklyPeriod(new WeeklyScope(organization, Guid.NewGuid()), new DateTime(2026, 12, 20));
        var clock = new ChurchClock();

        Assert.True(D365WeeklyReportStore.IsWeekDate(
            new DateTime(2026, 12, 19, 16, 0, 0, DateTimeKind.Utc), period, clock));
        Assert.True(D365WeeklyReportStore.IsWeekDate(
            new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Unspecified), period, clock));
        Assert.False(D365WeeklyReportStore.IsWeekDate(
            new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Local), period, clock));
        Assert.False(D365WeeklyReportStore.IsWeekDate(
            new DateTime(2026, 12, 20, 16, 0, 0, DateTimeKind.Utc), period, clock));
    }

    /// <summary>出席參照超過原子交易上限時，在查歷史 List 或借 SDK lease 前拒絕。</summary>
    [Fact]
    public async Task CreateOnce_RejectsAttendanceTransactionOver250BeforeDataAccess()
    {
        var organization = D365WeeklyDirectories.GoodShepherd20Organization;
        var period = new WeeklyPeriod(new WeeklyScope(organization, Guid.NewGuid()), new DateTime(2026, 12, 6));
        var groupId = Guid.NewGuid();
        var areaId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var tree = new PastoralTreeSnapshot(organization, period.Scope.ChurchId,
        [
            new PastoralNode(rootId, null, "教會"),
            new PastoralNode(areaId, rootId, "區"),
            new PastoralNode(groupId, areaId, "小組")
        ]);
        var path = tree.FindPath(groupId)!;
        var ids = Enumerable.Range(0, 251).Select(_ => Guid.NewGuid()).ToArray();
        var report = new WeeklyReport(Guid.NewGuid(), period, new WeeklyGroup(period.Scope, groupId, areaId), path,
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), new WeeklySubmission(1, 0, null, null), ids);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var mapping = new Mock<IWeeklyAttendanceListMappingSource>(MockBehavior.Strict);
        var clock = Mock.Of<IChurchClock>(MockBehavior.Strict);
        var trees = new Mock<IPastoralTreeReader>(MockBehavior.Strict);
        var deployment = new WeeklyDeployment(organization);
        var reader = new D365WeeklyReportIdentityReader(manager.Object, deployment, clock, mapping.Object);
        var store = new D365WeeklyReportStore(manager.Object, deployment, clock, mapping.Object, trees.Object, reader);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateOnceAsync(report, default));

        manager.VerifyNoOtherCalls();
        mapping.VerifyNoOtherCalls();
        trees.VerifyNoOtherCalls();
    }
}

/// <summary>以合成 Dataverse 服務驗證報告 Create 與出席 Lookup 同交易提交。</summary>
public sealed class D365WeeklyReportStoreTransactionTests
{
    /// <summary>保護 report retention 欄位遵守 Published Optional 契約，不得以候選必填等級自行升級欄位。</summary>
    [Theory]
    [InlineData("new_gs2expiresweek", AttributeRequiredLevel.ApplicationRequired)]
    [InlineData("new_gs2retentionstatus", AttributeRequiredLevel.ApplicationRequired)]
    public async Task CreateOnce_RejectsRetentionRequiredLevelDriftBeforeWriting(string field, AttributeRequiredLevel requiredLevel)
    {
        using var fixture = new TransactionFixture();
        fixture.SetReportFieldRequiredLevel(field, requiredLevel);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.CreateOnceAsync(fixture.Candidate, default));

        Assert.Equal(0, fixture.TransactionCalls);
    }

    /// <summary>單一 ExecuteTransaction 同時 Create 報告與以原 RowVersion 更新出席 Lookup，完成後讀回全組資料。</summary>
    [Fact]
    public async Task CreateOnce_StoresReportAndAttendanceLookupInOneCasTransaction()
    {
        using var fixture = new TransactionFixture();

        var saved = await fixture.Store.CreateOnceAsync(fixture.Candidate, default);

        Assert.Equal(fixture.Candidate.Id, saved.Id);
        Assert.Equal(fixture.Candidate.Period, saved.Period);
        Assert.Equal(fixture.Candidate.Content.Present, saved.Content.Present);
        Assert.Equal(fixture.Candidate.Content.Newcomers, saved.Content.Newcomers);
        Assert.Equal(fixture.AttendanceId, Assert.Single(saved.AttendanceIds));
        var requests = Assert.IsType<OrganizationRequestCollection>(fixture.Transaction!.Requests);
        Assert.Equal(2, requests.Count);
        var create = Assert.IsType<CreateRequest>(requests[0]);
        Assert.Equal(string.Empty, create.Target.GetAttributeValue<string>("new_gs2notes"));
        Assert.Equal(WeeklySubmission.MaximumTextLength, create.Target.GetAttributeValue<string>("new_gs2prayer")!.Length);
        var update = Assert.IsType<UpdateRequest>(requests[1]);
        Assert.Equal(fixture.AttendanceId, update.Target.Id);
        Assert.Equal("7", update.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal(new EntityReference("new_group_present_weekly_report", fixture.Candidate.Id),
            update.Target.GetAttributeValue<EntityReference>("new_group_present_weekly_report_prese"));
        Assert.Equal(2, fixture.LeaseAcquisitions);
        Assert.Equal(2, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
    }

    /// <summary>交易已在伺服器成功但 client 收到 Timeout 時，以新租約查回相同原鍵且不重送交易。</summary>
    [Fact]
    public async Task CreateOnce_UnknownTransactionResponseReadsBackOriginalReportAndLinks()
    {
        using var fixture = new TransactionFixture { LoseTransactionResponse = true };

        var saved = await fixture.Store.CreateOnceAsync(fixture.Candidate, default);

        Assert.Equal(fixture.Candidate.Id, saved.Id);
        Assert.Equal(fixture.AttendanceId, Assert.Single(saved.AttendanceIds));
        Assert.Equal(1, fixture.TransactionCalls);
        Assert.Equal(4, fixture.LeaseAcquisitions);
        Assert.Equal(4, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>持有所有 SDK 假資料及資源生命週期計數的單一測試 fixture。</summary>
    private sealed class TransactionFixture : IDisposable
    {
        private const string ReportTable = "new_group_present_weekly_report";
        private const string AttendanceTable = "new_present_record";
        private const string AttendanceLookup = "new_group_present_weekly_report_prese";
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        private readonly Mock<IDataverseConnectionManager> manager = new(MockBehavior.Strict);
        private readonly Mock<IWeeklyAttendanceListMappingSource> mappings = new(MockBehavior.Strict);
        private readonly EntityMetadata reportMetadata = BuildReportMetadata();
        private readonly EntityMetadata attendanceMetadata = BuildAttendanceMetadata();
        private Entity reportRow = null!;
        private Entity attendanceRow = null!;
        private bool loseTransactionResponse;

        internal Guid ChurchId { get; } = Guid.NewGuid();
        internal Guid GroupId { get; } = Guid.NewGuid();
        internal Guid AreaId { get; } = Guid.NewGuid();
        internal Guid RootId { get; } = Guid.NewGuid();
        internal Guid ListId { get; } = Guid.NewGuid();
        internal Guid AttendanceId { get; } = Guid.NewGuid();
        internal WeeklyPeriod Period { get; }
        internal WeeklyReport Candidate { get; }
        internal D365WeeklyReportStore Store { get; }
        internal ExecuteTransactionRequest? Transaction { get; private set; }
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }
        internal int TransactionCalls { get; private set; }
        internal bool LoseTransactionResponse { get => loseTransactionResponse; set => loseTransactionResponse = value; }

        /// <summary>改變合成 Published 欄位 RequiredLevel 以注入結構漂移，不使用 D365 metadata。</summary>
        internal void SetReportFieldRequiredLevel(string field, AttributeRequiredLevel level)
        {
            var attribute = reportMetadata.Attributes.Single(item => item.LogicalName == field);
            Set(attribute, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(level));
        }

        internal TransactionFixture()
        {
            var organizationId = D365WeeklyDirectories.GoodShepherd20Organization;
            Period = new WeeklyPeriod(new WeeklyScope(organizationId, ChurchId), new DateTime(2026, 12, 6));
            var tree = new PastoralTreeSnapshot(organizationId, ChurchId,
            [
                new PastoralNode(RootId, null, "教會"),
                new PastoralNode(AreaId, RootId, "區"),
                new PastoralNode(GroupId, AreaId, "小組")
            ]);
            var path = tree.FindPath(GroupId)!;
            Candidate = new WeeklyReport(Guid.Parse("bd5a9bb4-c13d-4bba-9e1e-a11c7bb20a5b"), Period,
                new WeeklyGroup(Period.Scope, GroupId, AreaId), path,
                new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
                new WeeklySubmission(4, 1, new string('禱', 400), null), [AttendanceId]);

            mappings.Setup(source => source.ReadAsync(Period, GroupId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new WeeklyAttendanceListMappingSnapshot(Period, GroupId,
                    [new WeeklyAttendanceListMapping(Period, ListId, GroupId)]));
            var clock = new ChurchClock();
            var deployment = new WeeklyDeployment(organizationId);
            var identityReader = new D365WeeklyReportIdentityReader(manager.Object, deployment, clock, mappings.Object);
            Store = new D365WeeklyReportStore(manager.Object, deployment, clock, mappings.Object,
                Mock.Of<IPastoralTreeReader>(MockBehavior.Strict), identityReader);

            var whoAmI = new WhoAmIResponse();
            whoAmI.Results["OrganizationId"] = organizationId;
            whoAmI.Results["UserId"] = Guid.NewGuid();
            whoAmI.Results["BusinessUnitId"] = Guid.NewGuid();
            service.Setup(sdk => sdk.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest) return whoAmI;
                if (request is RetrieveEntityRequest retrieve)
                {
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = retrieve.LogicalName == ReportTable
                        ? reportMetadata
                        : retrieve.LogicalName == AttendanceTable
                            ? attendanceMetadata
                            : throw new InvalidOperationException("Unexpected metadata request.");
                    return response;
                }
                if (request is ExecuteTransactionRequest transaction)
                {
                    TransactionCalls++;
                    Transaction = transaction;
                    foreach (var nested in transaction.Requests)
                    {
                        if (nested is CreateRequest create)
                        {
                            reportRow = Copy(create.Target);
                            reportRow["statecode"] = new OptionSetValue(0);
                            reportRow.RowVersion = "1";
                            reportRow["versionnumber"] = 1L;
                        }
                        else if (nested is UpdateRequest update)
                        {
                            foreach (var (key, value) in update.Target.Attributes)
                                attendanceRow[key] = value;
                            attendanceRow.RowVersion = "8";
                            attendanceRow["versionnumber"] = 8L;
                        }
                        else
                        {
                            throw new InvalidOperationException("Unexpected transaction request.");
                        }
                    }
                    if (LoseTransactionResponse)
                    {
                        LoseTransactionResponse = false;
                        throw new TimeoutException("synthetic transaction response loss");
                    }
                    return new ExecuteTransactionResponse();
                }
                throw new InvalidOperationException("Unexpected SDK execution request.");
            });
            service.Setup(sdk => sdk.Retrieve("account", ChurchId, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", ChurchId)
                {
                    ["new_product"] = "GoodShepherd2",
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0)
                });
            service.Setup(sdk => sdk.Retrieve(ReportTable, Candidate.Id, It.IsAny<ColumnSet>()))
                .Returns(() => reportRow);
            service.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                var expression = Assert.IsType<QueryExpression>(query);
                if (expression.EntityName == ReportTable)
                    return reportRow is null ? new EntityCollection() : new EntityCollection([reportRow]);
                if (expression.EntityName != AttendanceTable)
                    throw new InvalidOperationException("Unexpected data query.");
                if (expression.Criteria.Conditions.Any(condition => condition.AttributeName == AttendanceLookup))
                    return new EntityCollection([attendanceRow]);
                return new EntityCollection([attendanceRow]);
            });

            attendanceRow = new Entity(AttendanceTable, AttendanceId)
            {
                ["new_list_new_present_record"] = new EntityReference("list", ListId),
                ["new_sunday_date"] = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc),
                ["new_weekkey"] = Period.WeekKey,
                ["new_dedupekey"] = "attendance-test-key",
                ["statecode"] = new OptionSetValue(0),
                [AttendanceLookup] = null
            };
            attendanceRow.RowVersion = "7";
            attendanceRow["versionnumber"] = 7L;

            lease.SetupGet(item => item.Service).Returns(service.Object);
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
            lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaults++);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                LeaseAcquisitions++;
                return lease.Object;
            });
        }

        /// <summary>建立測試用 Published report 欄與唯一 Active DedupeKey metadata。</summary>
        private static EntityMetadata BuildReportMetadata()
        {
            static AttributeRequiredLevelManagedProperty Required(AttributeRequiredLevel level) => new(level);
            var required = Required(AttributeRequiredLevel.ApplicationRequired);
            var optional = Required(AttributeRequiredLevel.None);
            var attributes = new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_group_present_weekly_reportid" },
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100, RequiredLevel = optional },
                new LookupAttributeMetadata { LogicalName = "new_list_group_present_weekly_report", Targets = ["list"], RequiredLevel = optional },
                Date("new_sunday_date", DateTimeFormat.DateOnly, optional),
                new StringAttributeMetadata { LogicalName = "new_weekkey", MaxLength = 8, RequiredLevel = optional },
                Date("new_submittedon", DateTimeFormat.DateAndTime, optional),
                new StringAttributeMetadata { LogicalName = "new_nodepath", MaxLength = 400, RequiredLevel = optional },
                new StringAttributeMetadata { LogicalName = "new_dedupekey", MaxLength = 100, RequiredLevel = optional },
                new IntegerAttributeMetadata { LogicalName = "new_gs2presentcount", RequiredLevel = required },
                new IntegerAttributeMetadata { LogicalName = "new_gs2newcomercount", RequiredLevel = required },
                new MemoAttributeMetadata { LogicalName = "new_gs2prayer", MaxLength = 400, RequiredLevel = required },
                new MemoAttributeMetadata { LogicalName = "new_gs2notes", MaxLength = 400, RequiredLevel = required },
                new StringAttributeMetadata { LogicalName = "new_gs2expiresweek", MaxLength = 8, RequiredLevel = optional },
                Choice("new_gs2retentionstatus", optional),
                new MemoAttributeMetadata { LogicalName = "new_nodepathsnapshot", MaxLength = 4000, RequiredLevel = optional }
            };
            foreach (var attribute in attributes.Where(attribute =>
                attribute.LogicalName.StartsWith("new_gs2", StringComparison.Ordinal) ||
                attribute.LogicalName == "new_nodepathsnapshot"))
                Set(attribute, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
            var metadata = new EntityMetadata { LogicalName = ReportTable };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_group_present_weekly_reportid");
            Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
            Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(false));
            Set(metadata, nameof(EntityMetadata.Attributes), attributes);
            var key = new EntityKeyMetadata { LogicalName = "new_ak_groupweekly_dedupe", KeyAttributes = ["new_dedupekey"] };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            Set(metadata, nameof(EntityMetadata.Keys), new[] { key });
            Set(metadata, nameof(EntityMetadata.OneToManyRelationships), new[]
            {
                new OneToManyRelationshipMetadata
                {
                    SchemaName = "new_group_present_weekly_report_presentrecord",
                    ReferencingEntity = AttendanceTable,
                    ReferencingAttribute = AttendanceLookup,
                    ReferencedEntity = ReportTable,
                    ReferencedAttribute = "new_group_present_weekly_reportid",
                    CascadeConfiguration = new CascadeConfiguration
                    {
                        Delete = CascadeType.Cascade,
                        Merge = CascadeType.NoCascade
                    }
                }
            });
            return metadata;
        }

        /// <summary>建立 Published 出席表中同一正式 report Lookup 與 RowVersion wire shape。</summary>
        private static EntityMetadata BuildAttendanceMetadata()
        {
            var metadata = new EntityMetadata { LogicalName = AttendanceTable };
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_present_recordid");
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_present_recordid" },
                new LookupAttributeMetadata { LogicalName = AttendanceLookup, Targets = [ReportTable] },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" }
            });
            return metadata;
        }

        /// <summary>建立含 UserLocal 日期行為的合成 D365 DateOnly 或 DateAndTime 欄位。</summary>
        private static DateTimeAttributeMetadata Date(string name, DateTimeFormat format,
            AttributeRequiredLevelManagedProperty required)
        {
            var metadata = new DateTimeAttributeMetadata { LogicalName = name, Format = format };
            Set(metadata, nameof(DateTimeAttributeMetadata.DateTimeBehavior), DateTimeBehavior.UserLocal);
            Set(metadata, nameof(DateTimeAttributeMetadata.RequiredLevel), required);
            return metadata;
        }

        /// <summary>建立含暫定 Active 與 PendingCleanup 的合成 Choice 欄位。</summary>
        private static PicklistAttributeMetadata Choice(string name, AttributeRequiredLevelManagedProperty required)
        {
            var attribute = new PicklistAttributeMetadata { LogicalName = name, RequiredLevel = required, OptionSet = new OptionSetMetadata() };
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label("Active", 1033), 100000000));
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label("Pending cleanup", 1033), 100000001));
            return attribute;
        }

        /// <summary>複製 SDK Entity 欄位至獨立的合成資料列，避免測試保存 writer 的原物件參照。</summary>
        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id);
            foreach (var (key, value) in source.Attributes) copy[key] = value;
            return copy;
        }

        /// <summary>以反射填入 SDK 唯讀 metadata 屬性，替身本身沒有 D365 連線。</summary>
        private static void Set(object target, string property, object value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);

        /// <summary>交易替身不擁有外部資源，SDK lease 由本 fixture 的每次操作確定釋放。</summary>
        public void Dispose() { }
    }
}
