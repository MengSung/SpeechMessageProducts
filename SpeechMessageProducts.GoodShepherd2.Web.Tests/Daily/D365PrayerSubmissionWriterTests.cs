/*
檔案整體說明
目的與定位：驗證 G2-1 Prayer D365 writer 對原事件冪等、十分快速滑動查重、Window generation CAS 與未知提交回讀。
主要功能與流程：使用合成 Published metadata、mock lease、authority fence reader 與 mock IOrganizationService，
模擬完整建立、Body 重複、缺 schema、缺 authority fence，以及 ExecuteTransaction 已提交但傳輸逾時等情境。
使用邊界與維護：所有 SDK／資料表均為測試內記憶體候選，沒有 D365／LINE、SQL 或外部連線。每個 fixture 獨立，
lease Dispose／Fault 計數由 fixture 確認；無 static 資料列或背景 Task。測試保護不跨 Contact／租戶讀取、
不重送未知交易及不保存本文到 Window 的契約，不等同 Published schema、authority reader 實作或 LiveGS2。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>Prayer adapter 的固定組織、唯一原事件、短窗去重及交易未知行為矩陣。</summary>
public sealed class D365PrayerSubmissionWriterTests
{
    private static readonly Guid Organization = D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization;
    private static readonly Guid Church = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Contact = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Operation = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly string[] PersistedWindowAttributes =
        ["new_contactid", "new_generation", "new_name", "new_tenantid"];
    private static readonly string[] ReadWindowAttributes =
        ["new_contactid", "new_generation", "new_name", "new_tenantid", "statecode"];
    private static readonly string[] RecentPrayerProjection =
        ["new_body", "new_channelid", "new_contactid", "new_operationid", "new_submittedon", "new_tenantid", "statecode"];

    /// <summary>Published gate、authority fences、Window Create 與 Submission Create 僅提交於一筆交易。</summary>
    [Fact]
    public async Task NewPrayer_CommitsFenceWindowAndSubmissionTogether()
    {
        using var fixture = new Fixture();

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission, fixture.Submission.SubmittedAtUtc.AddMinutes(-10),
            CancellationToken.None);

        Assert.True(created);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(1, fixture.LeaseAcquired);
        Assert.Equal(1, fixture.LeaseDisposed);
        Assert.Equal(0, fixture.LeaseFaulted);
        Assert.NotNull(fixture.Window);
        Assert.Equal(5, fixture.Window!.Attributes.Count);
        Assert.Equal(ReadWindowAttributes.Order(StringComparer.Ordinal),
            fixture.Window.Attributes.Keys.Order(StringComparer.Ordinal));
        Assert.False(fixture.Window.Contains("new_body"));
        Assert.False(fixture.Window.Contains("new_submittedon"));
        Assert.Equal("0000000000000000001", fixture.Window.GetAttributeValue<string>("new_generation"));
        Assert.Single(fixture.Submissions);
        Assert.Equal(Operation.ToString("D"), fixture.Submissions[0].GetAttributeValue<string>("new_operationid"));
        Assert.Equal("1234", fixture.Submissions[0].GetAttributeValue<string>("new_channelid"));
        Assert.Equal(fixture.Submission.Body, fixture.Submissions[0].GetAttributeValue<string>("new_body"));
    }

    /// <summary>原事件重送與同 Contact 十分鐘內相同正文均不建立第二筆提交或增加 Window generation。</summary>
    [Fact]
    public async Task ExistingOperationOrRecentSameBody_ReturnsFalseWithoutWrite()
    {
        using var fixture = new Fixture();
        fixture.Submissions.Add(Fixture.CreateSubmissionRow(Operation, fixture.Submission.Body,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-5)));

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission, fixture.Submission.SubmittedAtUtc.AddMinutes(-10),
            CancellationToken.None);

        Assert.False(created);
        Assert.Equal(0, fixture.TransactionCount);
        Assert.Single(fixture.Submissions);
        Assert.Equal(1, fixture.LeaseDisposed);
    }

    /// <summary>不同 OperationId 但同 Contact／相同正文仍依十分钟滑動窗口去重。</summary>
    [Fact]
    public async Task RecentSameBodyWithDifferentOperation_ReturnsFalse()
    {
        using var fixture = new Fixture();
        fixture.Submissions.Add(Fixture.CreateSubmissionRow(Guid.NewGuid(), fixture.Submission.Body,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-5)));

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None);

        Assert.False(created);
        Assert.Equal(0, fixture.TransactionCount);
        Assert.Single(fixture.Submissions);
        Assert.Equal(2, fixture.DataReads);
    }

    /// <summary>十分鐘下界之外的相同正文仍可建立新的業務意圖。</summary>
    [Fact]
    public async Task SameBodyOutsideSlidingWindow_AllowsNewSubmission()
    {
        using var fixture = new Fixture();
        fixture.Submissions.Add(Fixture.CreateSubmissionRow(Guid.NewGuid(), fixture.Submission.Body,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10).AddSeconds(-1)));

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None);

        Assert.True(created);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(2, fixture.Submissions.Count);
    }

    /// <summary>D365 秒級 UserLocal 邊界同時量化提交時刻及十分鐘下界，不漏掉整秒起點的重送。</summary>
    [Fact]
    public async Task SubSecondSubmission_NormalizesSlidingWindowBoundaryToStoragePrecision()
    {
        using var fixture = new Fixture();
        var submitAt = fixture.Submission.SubmittedAtUtc.AddMilliseconds(900);
        var operationId = Guid.NewGuid();
        var origin = PrayerSubmissionOrigin.FromLiff("1234", operationId);
        var submission = fixture.Submission with
        {
            OperationId = operationId,
            Origin = origin,
            SubmittedAtUtc = submitAt
        };
        fixture.Submissions.Add(Fixture.CreateSubmissionRow(Guid.NewGuid(), submission.Body,
            new DateTimeOffset(2026, 12, 12, 6, 50, 0, TimeSpan.Zero)));

        var created = await fixture.Writer.TrySubmitAsync(submission, submitAt.AddMinutes(-10), CancellationToken.None);

        Assert.False(created);
        Assert.Equal(0, fixture.TransactionCount);
    }

    /// <summary>十分鐘查重集合超過固定上限時拒絕提交，不將超量資料列載入或略過。</summary>
    [Fact]
    public async Task RecentSubmissionQueryOverLimit_FailsClosed()
    {
        using var fixture = new Fixture();
        for (var index = 0; index <= 1000; index++)
            fixture.Submissions.Add(Fixture.CreateSubmissionRow(Guid.NewGuid(), "其他正文",
                fixture.Submission.SubmittedAtUtc.AddMinutes(-5)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None));

        Assert.Equal(0, fixture.TransactionCount);
        Assert.Equal(1001, fixture.Submissions.Count);
    }

    /// <summary>缺少 Published 欄位時在查詢業務資料列之前拒絕，不能將候選結構視為已部署。</summary>
    [Fact]
    public async Task MissingPublishedChannelField_FailsBeforeDataReads()
    {
        using var fixture = new Fixture(missingChannelField: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None));

        Assert.Equal(0, fixture.DataReads);
        Assert.Equal(0, fixture.TransactionCount);
        Assert.Equal(1, fixture.LeaseFaulted);
        Assert.Equal(1, fixture.LeaseDisposed);
    }

    /// <summary>缺少任何一種提交時 fencing CAS 時，拒絕讀取業務列或提交交易。</summary>
    [Fact]
    public async Task MissingAuthorityFence_FailsBeforeDataReads()
    {
        using var fixture = new Fixture(missingAuthorityFence: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None));

        Assert.Equal(0, fixture.DataReads);
        Assert.Equal(0, fixture.TransactionCount);
        Assert.Equal(1, fixture.LeaseFaulted);
        Assert.Equal(1, fixture.LeaseDisposed);
    }

    /// <summary>交易送達前斷線且原鍵查無，未知的業務結果只允許一次唯讀對帳，禁止再次送交易。</summary>
    [Fact]
    public async Task UnconfirmedTimeout_MissingReceiptRequiresReconciliationWithoutAnotherTransaction()
    {
        using var fixture = new Fixture(timeoutBeforeCommit: true);
        var error = await Assert.ThrowsAsync<DailyPrayerReconciliationRequiredException>(() =>
            fixture.Writer.TrySubmitAsync(fixture.Submission, fixture.Submission.SubmittedAtUtc.AddMinutes(-10), default));
        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Empty(fixture.Submissions);
        Assert.Equal(2, fixture.LeaseAcquired);
        Assert.Equal(2, fixture.LeaseDisposed);
        Assert.Equal(1, fixture.LeaseFaulted);
    }

    /// <summary>ExecuteTransaction 已提交但回覆逾時時，fault 舊 lease、新 lease 只讀原鍵且不再次 Execute。</summary>
    [Fact]
    public async Task CommitTimeout_ReconcilesOriginalOperationWithoutResubmit()
    {
        using var fixture = new Fixture(commitThenTimeout: true);

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None);

        Assert.True(created);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(2, fixture.LeaseAcquired);
        Assert.Equal(2, fixture.LeaseDisposed);
        Assert.Equal(1, fixture.LeaseFaulted);
        Assert.Single(fixture.Submissions);
    }

    /// <summary>交易成功後讀回逾時也必須 fault 舊 lease，再由新 lease 原鍵對帳而不再 Execute。</summary>
    [Fact]
    public async Task PostCommitReadbackTimeout_ReconcilesOriginalOperationWithoutResubmit()
    {
        using var fixture = new Fixture(readbackTimeout: true);

        var created = await fixture.Writer.TrySubmitAsync(fixture.Submission,
            fixture.Submission.SubmittedAtUtc.AddMinutes(-10), CancellationToken.None);

        Assert.True(created);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(2, fixture.LeaseAcquired);
        Assert.Equal(2, fixture.LeaseDisposed);
        Assert.Equal(1, fixture.LeaseFaulted);
        Assert.Single(fixture.Submissions);
    }

    private sealed class Fixture : IDisposable
    {
        private const string Channel = "1234";
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);
        private readonly Mock<IDataverseConnectionManager> manager = new(MockBehavior.Strict);
        private readonly Mock<ID365PrayerSubmissionAuthorityFenceReader> authority = new(MockBehavior.Strict);
        private readonly SchedulingOptions deployment = new("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        private readonly DateTimeOffset submittedAt = new(2026, 12, 12, 7, 0, 0, TimeSpan.Zero);
        private readonly bool timeoutBeforeCommit;
        private readonly bool commitThenTimeout;
        private readonly bool missingChannelField;
        private readonly bool readbackTimeout;
        private bool timeoutInjected;

        internal Fixture(bool commitThenTimeout = false, bool missingChannelField = false,
            bool missingAuthorityFence = false, bool readbackTimeout = false, bool timeoutBeforeCommit = false)
        {
            this.timeoutBeforeCommit = timeoutBeforeCommit;
            this.commitThenTimeout = commitThenTimeout;
            this.missingChannelField = missingChannelField;
            this.readbackTimeout = readbackTimeout;
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(service.Object);
            lease.Setup(item => item.MarkFaulted()).Callback(() => LeaseFaulted++);
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposed++);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                LeaseAcquired++;
                return lease.Object;
            });
            authority.Setup(item => item.ReadFences(service.Object, It.IsAny<D365PrayerAuthorityContext>(),
                    It.IsAny<CancellationToken>()))
                .Returns(() => missingAuthorityFence
                    ? [AuthorityFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact")]
                    : [AuthorityFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact"),
                        AuthorityFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel"),
                        AuthorityFence(D365PrayerFenceKind.Tenant, "account"),
                        AuthorityFence(D365PrayerFenceKind.ChannelSlot, "new_channelslot")]);
            service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(Execute);
            service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(RetrieveMultiple);
            Writer = new D365PrayerSubmissionWriter(manager.Object, deployment, new FixedClock(submittedAt), authority.Object);
            Submission = new PrayerSubmission(new AttendanceScope(Organization, Church), Contact, Operation,
                "合成代禱內容", submittedAt, PrayerSubmissionOrigin.FromLiff(Channel, Operation));
        }

        internal D365PrayerSubmissionWriter Writer { get; }
        internal PrayerSubmission Submission { get; }
        internal List<Entity> Submissions { get; } = [];
        internal Entity? Window { get; private set; }
        internal int TransactionCount { get; private set; }
        internal int DataReads { get; private set; }
        internal int LeaseAcquired { get; private set; }
        internal int LeaseDisposed { get; private set; }
        internal int LeaseFaulted { get; private set; }

        private OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is Microsoft.Crm.Sdk.Messages.WhoAmIRequest)
            {
                var response = new Microsoft.Crm.Sdk.Messages.WhoAmIResponse();
                response.Results["OrganizationId"] = Organization;
                response.Results["UserId"] = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
                response.Results["BusinessUnitId"] = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
                return response;
            }
            if (request is RetrieveEntityRequest metadata)
                return MetadataResponse(metadata.LogicalName);
            if (request is not ExecuteTransactionRequest transaction)
                throw new InvalidOperationException("unexpected synthetic Execute request");

            TransactionCount++;
            if (timeoutBeforeCommit)
                throw new TimeoutException("代禱交易傳輸結果未知。");
            Assert.Equal(6, transaction.Requests.Count);
            Assert.All(transaction.Requests.Take(4), item => Assert.IsType<UpdateRequest>(item));
            if (transaction.Requests[4] is CreateRequest { Target.LogicalName: "new_gs2prayerwindow" } createWindow)
            {
                Assert.Equal(PersistedWindowAttributes.Order(StringComparer.Ordinal),
                    createWindow.Target.Attributes.Keys.Order(StringComparer.Ordinal));
                Window = Clone(createWindow.Target, Guid.Parse("44444444-4444-4444-4444-444444444444"), "1");
                Window["statecode"] = new OptionSetValue(0);
            }
            else if (transaction.Requests[4] is UpdateRequest { Target.LogicalName: "new_gs2prayerwindow" } updateWindow)
            {
                Assert.Equal(PersistedWindowAttributes.Order(StringComparer.Ordinal),
                    updateWindow.Target.Attributes.Keys.Order(StringComparer.Ordinal));
                Assert.NotNull(Window);
                Assert.Equal(Window!.RowVersion, updateWindow.Target.RowVersion);
                Window = Clone(updateWindow.Target, Window.Id, (long.Parse(Window.RowVersion, CultureInfo.InvariantCulture) + 1)
                    .ToString(CultureInfo.InvariantCulture));
                Window["statecode"] = new OptionSetValue(0);
            }
            else
                throw new InvalidOperationException("unexpected Window mutation");

            var createSubmission = Assert.IsType<CreateRequest>(transaction.Requests[5]);
            Submissions.Add(Clone(createSubmission.Target, Guid.NewGuid(), "1"));
            Submissions[^1]["statecode"] = new OptionSetValue(0);
            if (commitThenTimeout && !timeoutInjected)
            {
                timeoutInjected = true;
                throw new TimeoutException("synthetic transport timeout");
            }
            return new ExecuteTransactionResponse();
        }

        private EntityCollection RetrieveMultiple(QueryBase queryBase)
        {
            var query = Assert.IsType<QueryExpression>(queryBase);
            DataReads++;
            if (readbackTimeout && TransactionCount == 1 && !timeoutInjected &&
                query.EntityName == "new_gs2prayersubmission" &&
                query.Criteria.Conditions.Any(condition => condition.AttributeName == "new_operationid"))
            {
                timeoutInjected = true;
                throw new TimeoutException("synthetic post-commit readback timeout");
            }
            if (query.EntityName == "new_gs2prayersubmission" && query.TopCount == 1001)
                Assert.Equal(RecentPrayerProjection.Order(StringComparer.Ordinal),
                    query.ColumnSet.Columns.Order(StringComparer.Ordinal));
            IEnumerable<Entity> rows = query.EntityName switch
            {
                "new_gs2prayersubmission" => Submissions,
                "new_gs2prayerwindow" => Window is null ? [] : [Window],
                _ => throw new InvalidOperationException("unexpected synthetic table query")
            };
            foreach (var condition in query.Criteria.Conditions)
                rows = rows.Where(row => MatchesCondition(row, condition));
            var result = rows.Take(query.TopCount ?? int.MaxValue).ToList();
            return new EntityCollection(result.Select(row => Clone(row, row.Id, row.RowVersion)).ToList());
        }

        private static bool MatchesCondition(Entity row, ConditionExpression condition)
        {
            var stored = row.GetAttributeValue<object>(condition.AttributeName);
            if (stored is EntityReference reference && condition.Values[0] is Guid id)
                stored = reference.Id;
            else if (stored is OptionSetValue option && condition.Values[0] is int state)
                stored = option.Value;

            return condition.Operator switch
            {
                ConditionOperator.Equal => Equals(stored, condition.Values[0]),
                ConditionOperator.GreaterEqual when stored is DateTime date && condition.Values[0] is DateTime lower =>
                    date >= lower,
                ConditionOperator.LessEqual when stored is DateTime date && condition.Values[0] is DateTime upper =>
                    date <= upper,
                _ => false
            };
        }

        internal static Entity CreateSubmissionRow(Guid operation, string body, DateTimeOffset submitted)
        {
            var row = new Entity("new_gs2prayersubmission", Guid.NewGuid())
            {
                ["new_name"] = $"Gs2PrayerSubmission:{operation:N}",
                ["new_operationid"] = operation.ToString("D"),
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_contactid"] = new EntityReference("contact", Contact),
                ["new_channelid"] = Channel,
                ["new_body"] = body,
                ["new_submittedon"] = submitted.UtcDateTime,
                ["statecode"] = new OptionSetValue(0)
            };
            row.RowVersion = "1";
            return row;
        }

        private RetrieveEntityResponse MetadataResponse(string table)
        {
            var response = new RetrieveEntityResponse();
            response.Results["EntityMetadata"] = table switch
            {
                "new_gs2prayersubmission" => CreateEntityMetadata(table, "new_gs2prayersubmissionid",
                    "new_ak_gs2prayersubmission_operation", ["new_operationid"], SubmissionFields()),
                "new_gs2prayerwindow" => CreateEntityMetadata(table, "new_gs2prayerwindowid",
                    "new_ak_gs2prayerwindow_contact", ["new_tenantid", "new_contactid"], WindowFields()),
                "account" => Parent("account", Relation("new_gs2prayersubmission", "new_tenantid"),
                    Relation("new_gs2prayerwindow", "new_tenantid")),
                "contact" => Parent("contact", Relation("new_gs2prayersubmission", "new_contactid"),
                    Relation("new_gs2prayerwindow", "new_contactid")),
                _ => throw new InvalidOperationException("unexpected synthetic metadata query")
            };
            if (missingChannelField && table == "new_gs2prayersubmission")
            {
                var metadata = (EntityMetadata)response.Results["EntityMetadata"];
                Set(metadata, nameof(EntityMetadata.Attributes), metadata.Attributes!
                    .Where(field => field.LogicalName != "new_channelid").ToArray());
            }
            return response;
        }

        private static EntityMetadata CreateEntityMetadata(string table, string primaryId, string keyName,
            string[] keyAttributes, AttributeMetadata[] fields)
        {
            var metadata = new EntityMetadata { LogicalName = table };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
            Set(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = primaryId },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" }
            }.Concat(fields).ToArray());
            var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = keyAttributes };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            Set(metadata, nameof(EntityMetadata.Keys), new[] { key });
            Set(metadata, nameof(EntityMetadata.OwnershipType), OwnershipTypes.UserOwned);
            Set(metadata, nameof(EntityMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            return metadata;
        }

        private static AttributeMetadata[] SubmissionFields() =>
        [
            Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }),
            Required(new StringAttributeMetadata { LogicalName = "new_operationid", MaxLength = 36 }),
            Required(new StringAttributeMetadata { LogicalName = "new_channelid", MaxLength = 20 }),
            Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }),
            Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] }),
            Required(new MemoAttributeMetadata { LogicalName = "new_body", MaxLength = 2000 }),
            Required(new DateTimeAttributeMetadata { LogicalName = "new_submittedon", Format = DateTimeFormat.DateAndTime,
                DateTimeBehavior = DateTimeBehavior.UserLocal })
        ];

        private static AttributeMetadata[] WindowFields() =>
        [
            Required(new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 }),
            Required(new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] }),
            Required(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] }),
            Required(new StringAttributeMetadata { LogicalName = "new_generation", MaxLength = 19 })
        ];

        private static EntityMetadata Parent(string logicalName, params OneToManyRelationshipMetadata[] relationships)
        {
            var metadata = new EntityMetadata { LogicalName = logicalName };
            Set(metadata, nameof(EntityMetadata.OneToManyRelationships), relationships);
            return metadata;
        }

        private static OneToManyRelationshipMetadata Relation(string child, string field) =>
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

        private static T Required<T>(T field) where T : AttributeMetadata
        {
            Set(field, nameof(AttributeMetadata.RequiredLevel),
                new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired));
            Set(field, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(true));
            return field;
        }

        private static D365PrayerAuthorityFence AuthorityFence(D365PrayerFenceKind kind, string table)
        {
            var target = new Entity(table, Guid.NewGuid()) { RowVersion = "1", ["new_enabled"] = true };
            return new D365PrayerAuthorityFence(kind,
                new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }

        private static Entity Clone(Entity source, Guid id, string rowVersion)
        {
            var copy = new Entity(source.LogicalName, id) { RowVersion = rowVersion };
            foreach (var field in source.Attributes)
                copy[field.Key] = field.Value;
            return copy;
        }

        private static void Set(object target, string property, object? value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);

        public void Dispose() { }
    }

    private sealed class FixedClock(DateTimeOffset now) : IChurchClock
    {
        public DateTimeOffset UtcNow => now;
        public DateTime ToChurchTime(DateTime utc, string ianaTimeZoneId) => throw new NotSupportedException();
        public DateTime TodayInChurch(string ianaTimeZoneId) => throw new NotSupportedException();
        public DateTime ToUtc(LocalDateTimeOfChurch local) => throw new NotSupportedException();
    }
}
