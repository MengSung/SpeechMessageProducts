/*
檔案整體說明
目的與定位：G2-1 出席週列唯讀定位與候選規劃的合成 SDK 契約測試。
主要功能與流程：固定台北星期日對照 UTC 半開日期，合成已發布週鍵、舊鍵、缺時間的舊出席、場次旗標、
合法零列及跨教會／週／小組、重複列、缺版本、互相矛盾的來源。以查詢欄位、SDK CAS 候選及正式主鍵驗證，
確認三種聚會首次建立用同一週列鍵，既有列僅規劃單場次旗標與時間。
使用邊界與維護：替身只接受同步讀取，沒有實機、網路、資料建立或狀態提交。每案獨立擁有候選 SDK，
取消以當次 token 驅動，驗證原故障向呼叫者傳播，沒有背景工作或保留其他案例的資料。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>在早期候選階段驗證正式週列的定位與最小 SDK 請求，不送出任何資料變更。</summary>
public sealed class D365AttendanceWeeklyStoreTests
{
    private static readonly DateTime Sunday = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTime TaipeiSundayStart = new(2026, 12, 5, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime TaipeiSundayEnd = new(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset RecordTime = new(2026, 12, 6, 2, 0, 0, TimeSpan.Zero);

    /// <summary>同次查詢兼容有週鍵及歷史日期，輸出只含來源正式識別與已驗證場次。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_LocatesKeyedAndLegacyRowsUsingExactTaipeiDay(bool hasWeekKey)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        if (hasWeekKey) row["new_weekkey"] = "20261206";
        row["new_sunday_date"] = DateTime.SpecifyKind(TaipeiSundayEnd.AddTicks(-1), DateTimeKind.Unspecified);
        row["new_sunday_present_this_week"] = 1;
        row["new_sunday_signing_time"] = DateTime.SpecifyKind(RecordTime.UtcDateTime, DateTimeKind.Unspecified);
        fixture.Rows = new EntityCollection([row]);

        var read = fixture.Store.Read(fixture.Sdk.Object, fixture.Scope, fixture.ContactId, Sunday, default);

        Assert.NotNull(read);
        Assert.Equal(fixture.RowId, read.Id);
        Assert.Equal("901", read.RowVersion);
        Assert.Equal(hasWeekKey ? "20261206" : null, read.WeekKey);
        Assert.Equal($"legacy:{fixture.RowId:N}", read.DedupeKey);
        Assert.Equal(fixture.GroupId, read.GroupId);
        Assert.Equal(1, read.Sunday.Count);
        Assert.Equal(RecordTime, read.Sunday.RecordedAtUtc);
        Assert.Equal(0, read.SmallGroup.Count);
        fixture.VerifyReadOnly();
    }

    /// <summary>1.5 舊匯入只有出席旗標時沿用已出席；已有原時間也不得以本次時間覆寫。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_AlreadyRecordedKeepsOriginalTimeAndNeverBuildsPatch(bool withTime)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        row["new_prayer_meeting_number"] = 2;
        if (withTime) row["new_prayer_meeting_on_time"] = RecordTime.AddMinutes(-15).UtcDateTime;
        fixture.Rows = new EntityCollection([row]);

        var result = fixture.Plan(AttendanceMeeting.PrayerMeeting);

        Assert.Equal(fixture.RowId, result.RowId);
        Assert.Null(result.Candidate);
        Assert.NotNull(result.Existing);
        Assert.Equal(2, result.Existing.Count);
        Assert.Equal(withTime ? RecordTime.AddMinutes(-15) : null, result.Existing.RecordedAtUtc);
        fixture.VerifyReadOnly();
    }

    /// <summary>已有週列必須按目前 RowVersion 更新原 ID，欄位依該場次單獨規劃。</summary>
    [Theory]
    [InlineData(AttendanceMeeting.Sunday, "new_sunday_present_this_week", "new_sunday_signing_time")]
    [InlineData(AttendanceMeeting.SmallGroup, "new_group_present_this_week", "new_small_group_signing_time")]
    [InlineData(AttendanceMeeting.PrayerMeeting, "new_prayer_meeting_number", "new_prayer_meeting_on_time")]
    public void Plan_UpdatesOnlyRequestedMeetingWithOriginalIdAndRowVersion(AttendanceMeeting meeting,
        string count, string time)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        row["new_source"] = new OptionSetValue(100000003);
        if (meeting is not AttendanceMeeting.Sunday)
        {
            row["new_sunday_present_this_week"] = 1;
            row["new_sunday_signing_time"] = RecordTime.AddHours(-1).UtcDateTime;
        }
        else
        {
            row["new_group_present_this_week"] = 1;
            row["new_small_group_signing_time"] = RecordTime.AddHours(-1).UtcDateTime;
        }
        fixture.Rows = new EntityCollection([row]);
        var before = row.Attributes.Count;

        var result = fixture.Plan(meeting);
        var update = Assert.IsType<UpdateRequest>(result.Candidate);

        Assert.Null(result.Existing);
        Assert.Equal(fixture.RowId, result.RowId);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal(fixture.RowId, update.Target.Id);
        Assert.Equal("901", update.Target.RowVersion);
        Assert.Equal(2, update.Target.Attributes.Count);
        Assert.Equal(1, update.Target[count]);
        Assert.Equal(RecordTime.UtcDateTime, update.Target[time]);
        Assert.Equal(DateTimeKind.Utc, Assert.IsType<DateTime>(update.Target[time]).Kind);
        Assert.Equal(before, row.Attributes.Count);
        Assert.Equal(100000003, Assert.IsType<OptionSetValue>(row["new_source"]).Value);
        Assert.Equal($"legacy:{fixture.RowId:N}", row["new_dedupekey"]);
        Assert.False(row.Attributes.Contains(time));
    }

    /// <summary>三聚會及不同原事件競爭同一週列正式鍵，只有不同教會、Contact 或週可有不同鍵。</summary>
    [Fact]
    public void Plan_CreateUsesStableWeeklyIdentityAndCapturedGroup()
    {
        var fixture = new Fixture();
        Assert.Null(fixture.Store.Read(fixture.Sdk.Object, fixture.Scope, fixture.ContactId, Sunday, default));
        var sunday = Assert.IsType<CreateRequest>(fixture.Plan(AttendanceMeeting.Sunday).Candidate).Target;
        var group = Assert.IsType<CreateRequest>(fixture.Plan(AttendanceMeeting.SmallGroup).Candidate).Target;
        var prayer = Assert.IsType<CreateRequest>(fixture.Plan(AttendanceMeeting.PrayerMeeting).Candidate).Target;

        Assert.NotEqual(Guid.Empty, sunday.Id);
        Assert.Equal(sunday.Id, group.Id);
        Assert.Equal(sunday.Id, prayer.Id);
        Assert.Equal(sunday["new_dedupekey"], group["new_dedupekey"]);
        Assert.Equal(sunday["new_dedupekey"], prayer["new_dedupekey"]);
        Assert.Equal("20261206", sunday["new_weekkey"]);
        Assert.Equal(TaipeiSundayStart, sunday["new_sunday_date"]);
        Assert.Equal(fixture.GroupId, Assert.IsType<EntityReference>(sunday["new_list_new_present_record"]).Id);
        Assert.Equal(fixture.ContactId, Assert.IsType<EntityReference>(group["new_contact_new_present_record"]).Id);
        Assert.Equal(1, prayer["new_prayer_meeting_number"]);
        Assert.Equal(100000000, Assert.IsType<OptionSetValue>(sunday["new_source"]).Value);
        Assert.False(sunday.Attributes.Contains("new_prayer_meeting_number"));
        Assert.False(group.Attributes.Contains("new_sunday_present_this_week"));
        Assert.False(prayer.Attributes.Contains("new_group_present_this_week"));

        var secondFixture = new Fixture();
        var otherChurch = Assert.IsType<CreateRequest>(secondFixture.Plan(AttendanceMeeting.Sunday).Candidate).Target;
        Assert.NotEqual(sunday.Id, otherChurch.Id);
        Assert.NotEqual(sunday["new_dedupekey"], otherChurch["new_dedupekey"]);
    }

    /// <summary>首次簽到實際送出正式 CreateRequest，並以同一教會與 Contact 週列讀回確認結果。</summary>
    [Fact]
    public void Commit_NewWeeklyRow_ExecutesCreateAndReadsBackPersistedMeeting()
    {
        var fixture = new Fixture();
        fixture.OnExecute = request =>
        {
            var create = Assert.IsType<CreateRequest>(request);
            Assert.Equal("new_present_record", create.Target.LogicalName);
            Assert.Equal($"gs2wk1-{create.Target.Id:N}", create.Target["new_dedupekey"]);
            Assert.Equal(1, create.Target["new_sunday_present_this_week"]);
            create.Target["statecode"] = new OptionSetValue(0);
            create.Target.RowVersion = "902";
            fixture.Rows = new EntityCollection([create.Target]);
            return new CreateResponse();
        };

        var saved = fixture.Commit(AttendanceMeeting.Sunday);

        Assert.True(saved);
        fixture.Sdk.Verify(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()), Times.Once);
        Assert.Equal(1, fixture.Rows.Entities[0].GetAttributeValue<int>("new_sunday_present_this_week"));
        Assert.Equal(RecordTime.UtcDateTime,
            fixture.Rows.Entities[0].GetAttributeValue<DateTime>("new_sunday_signing_time"));
    }

    /// <summary>小組長代登首次建立週列時標記 Proxy；此列級來源只代表首筆建立者，後續場次不得覆寫。</summary>
    [Fact]
    public void Commit_NewWeeklyRow_UsesProxySourceWhenRequested()
    {
        var fixture = new Fixture();
        fixture.OnExecute = request =>
        {
            var create = Assert.IsType<CreateRequest>(request);
            Assert.Equal((int)D365AttendanceSource.Proxy,
                Assert.IsType<OptionSetValue>(create.Target["new_source"]).Value);
            create.Target["statecode"] = new OptionSetValue(0);
            create.Target.RowVersion = "902";
            fixture.Rows = new EntityCollection([create.Target]);
            return new CreateResponse();
        };

        var saved = fixture.Commit(AttendanceMeeting.SmallGroup, D365AttendanceSource.Proxy);

        Assert.True(saved);
        fixture.Sdk.Verify(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()), Times.Once);
    }

    /// <summary>代登追加場次時保留原週列首建來源，不把另一來源改標為 Proxy。</summary>
    [Fact]
    public void Commit_ExistingWeeklyRow_ProxyDoesNotOverwriteOriginalSource()
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        row["new_source"] = new OptionSetValue((int)D365AttendanceSource.Import);
        fixture.Rows = new EntityCollection([row]);
        fixture.OnExecute = request =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.False(update.Target.Attributes.Contains("new_source"));
            var saved = fixture.Rows.Entities[0];
            foreach (var attribute in update.Target.Attributes)
                saved[attribute.Key] = attribute.Value;
            saved.RowVersion = "902";
            return new UpdateResponse();
        };

        Assert.True(fixture.Commit(AttendanceMeeting.SmallGroup, D365AttendanceSource.Proxy));

        Assert.Equal((int)D365AttendanceSource.Import,
            Assert.IsType<OptionSetValue>(fixture.Rows.Entities[0]["new_source"]).Value);
    }

    /// <summary>既有週列以原列版本更新單一聚會，成功後讀回新版本及指定場次時間。</summary>
    [Fact]
    public void Commit_ExistingWeeklyRow_UsesRowVersionAndReadsBackUpdate()
    {
        var fixture = new Fixture();
        fixture.Rows = new EntityCollection([fixture.WeeklyRow()]);
        fixture.OnExecute = request =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(fixture.RowId, update.Target.Id);
            Assert.Equal("901", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            var saved = fixture.Rows.Entities[0];
            foreach (var attribute in update.Target.Attributes)
                saved[attribute.Key] = attribute.Value;
            saved.RowVersion = "902";
            return new UpdateResponse();
        };

        var saved = fixture.Commit(AttendanceMeeting.PrayerMeeting);

        Assert.True(saved);
        Assert.Equal(1, fixture.Rows.Entities[0].GetAttributeValue<int>("new_prayer_meeting_number"));
        Assert.Equal(RecordTime.UtcDateTime,
            fixture.Rows.Entities[0].GetAttributeValue<DateTime>("new_prayer_meeting_on_time"));
        fixture.Sdk.Verify(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()), Times.Once);
    }

    /// <summary>舊列和新鍵列並存、重複 ID 或結果尚有下一頁均不得回傳可更新或可建立的候選。</summary>
    [Theory]
    [InlineData("legacy-and-keyed")]
    [InlineData("same-id")]
    [InlineData("more-records")]
    public void Plan_RejectsAnyAmbiguousWeeklyProjection(string scenario)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        var second = scenario == "same-id" ? row : fixture.WeeklyRow(Guid.NewGuid());
        if (scenario == "legacy-and-keyed") second["new_weekkey"] = "20261206";
        fixture.Rows = scenario == "more-records" ? new EntityCollection([row]) { MoreRecords = true } :
            new EntityCollection([row, second]);

        Assert.Throws<InvalidOperationException>(() => fixture.Plan(AttendanceMeeting.Sunday));
        fixture.VerifyReadOnly();
    }

    /// <summary>錯日期、歧義鍵、錯來源或缺條件更新版本都應進入原診斷流程。</summary>
    [Theory]
    [InlineData("other-key")]
    [InlineData("outside-date")]
    [InlineData("missing-date")]
    [InlineData("server-local")]
    [InlineData("missing-version")]
    [InlineData("wrong-legacy-key")]
    [InlineData("wrong-contact")]
    [InlineData("wrong-source")]
    [InlineData("time-without-count")]
    [InlineData("inactive-row")]
    public void Plan_RejectsConflictingOrIncompleteRows(string scenario)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        switch (scenario)
        {
            case "other-key": row["new_weekkey"] = "20261213"; break;
            case "outside-date": row["new_sunday_date"] = TaipeiSundayEnd; row["new_weekkey"] = "20261206"; break;
            case "missing-date": row.Attributes.Remove("new_sunday_date"); row["new_weekkey"] = "20261206"; break;
            case "server-local": row["new_sunday_date"] = DateTime.SpecifyKind(TaipeiSundayStart, DateTimeKind.Local); break;
            case "missing-version": row.RowVersion = null; break;
            case "wrong-legacy-key": row["new_dedupekey"] = $"legacy:{Guid.NewGuid():N}"; break;
            case "wrong-contact": row["new_contact_new_present_record"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "wrong-source": row["new_source"] = new OptionSetValue(900000000); break;
            case "time-without-count": row["new_sunday_signing_time"] = RecordTime.UtcDateTime; break;
            case "inactive-row": row["statecode"] = new OptionSetValue(1); break;
        }
        fixture.Rows = new EntityCollection([row]);

        Assert.Throws<InvalidOperationException>(() => fixture.Plan(AttendanceMeeting.Sunday));
        fixture.VerifyReadOnly();
    }

    /// <summary>查詢前重驗 Contact 所屬與教會產品，並守住儲存的原小組與已驗現行小組。</summary>
    [Theory]
    [InlineData("foreign-church")]
    [InlineData("wrong-product")]
    [InlineData("foreign-group")]
    [InlineData("group-changed")]
    [InlineData("group-missing")]
    public void Plan_RejectsInvalidContactAccountOrGroup(string scenario)
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        if (scenario == "foreign-church")
            fixture.Contact["parentcustomerid"] = new EntityReference("contact", fixture.Scope.ChurchId);
        else if (scenario == "wrong-product")
            fixture.Account["new_product"] = "GoodGuild";
        else if (scenario == "foreign-group")
            fixture.Node["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        else if (scenario == "group-changed")
            fixture.Contact["new_cell_list_contact"] = new EntityReference("list", Guid.NewGuid());
        else if (scenario == "group-missing")
            row.Attributes.Remove("new_list_new_present_record");
        fixture.Rows = new EntityCollection([row]);

        Assert.Throws<InvalidOperationException>(() => fixture.Plan(AttendanceMeeting.SmallGroup));
        if (scenario is "foreign-church" or "wrong-product")
            fixture.Sdk.Verify(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
    }

    /// <summary>傳輸例外保留同一物件，合作式取消後不交付已讀到的候選。</summary>
    [Fact]
    public void Plan_PreservesOriginalFailureAndCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture();
        var failure = new TimeoutException("Synthetic SDK fault.");
        fixture.OnRows = () => throw failure;
        Assert.Same(failure, Assert.Throws<TimeoutException>(() => fixture.Plan(AttendanceMeeting.Sunday)));

        fixture.OnRows = () =>
        {
            cancellation.Cancel();
            return new EntityCollection([fixture.WeeklyRow()]);
        };
        var stopped = Assert.Throws<OperationCanceledException>(() => fixture.Plan(AttendanceMeeting.Sunday, cancellation.Token));
        Assert.Equal(cancellation.Token, stopped.CancellationToken);
        fixture.VerifyReadOnly();
    }

    /// <summary>單案獨立的合成 SDK 及正式參照，所有實際寫入呼叫都會被 strict mock 拒絕。</summary>
    private sealed class Fixture
    {
        internal AttendanceScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        internal Guid ContactId { get; } = Guid.NewGuid();
        internal Guid GroupId { get; } = Guid.NewGuid();
        internal Guid RowId { get; } = Guid.NewGuid();
        internal Entity Contact { get; }
        internal Entity Account { get; }
        internal Entity Node { get; }
        internal EntityCollection Rows { get; set; } = new([]);
        internal Func<EntityCollection>? OnRows { get; set; }
        internal Func<OrganizationRequest, OrganizationResponse>? OnExecute { get; set; }
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        internal D365AttendanceWeeklyStore Store { get; } = new(new ChurchClock());

        /// <summary>建立此案已核對組織中一間教會、會友與牧養小組，SDK 替身限定該批固定表與正式主鍵。</summary>
        internal Fixture()
        {
            Contact = new Entity("contact", ContactId)
            {
                ["parentcustomerid"] = new EntityReference("account", Scope.ChurchId),
                ["statecode"] = new OptionSetValue(0),
                ["new_cell_list_contact"] = new EntityReference("list", GroupId)
            };
            Account = new Entity("account", Scope.ChurchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["statecode"] = new OptionSetValue(0),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001)
            };
            Node = new Entity("new_pastoralnode", Guid.NewGuid())
            {
                ["new_tenantid"] = new EntityReference("account", Scope.ChurchId),
                ["statecode"] = new OptionSetValue(0),
                ["new_isactive"] = new OptionSetValue(100000001)
            };
            var list = new Entity("list", GroupId)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", Node.Id)
            };
            Sdk.Setup(sdk => sdk.Retrieve("contact", ContactId, It.IsAny<ColumnSet>())).Returns(Contact);
            Sdk.Setup(sdk => sdk.Retrieve("account", Scope.ChurchId, It.IsAny<ColumnSet>())).Returns(Account);
            Sdk.Setup(sdk => sdk.Retrieve("list", GroupId, It.IsAny<ColumnSet>())).Returns(list);
            Sdk.Setup(sdk => sdk.Retrieve("new_pastoralnode", Node.Id, It.IsAny<ColumnSet>())).Returns(Node);
            Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(ReadRows);
            Sdk.Setup(sdk => sdk.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
                OnExecute?.Invoke(request) ?? throw new InvalidOperationException("Unexpected SDK write."));
        }

        /// <summary>建立署於本教會及星期日的舊鍵列，注入案例再個別移除或替換欄位。</summary>
        internal Entity WeeklyRow(Guid? id = null)
        {
            var rowId = id ?? RowId;
            return new Entity("new_present_record", rowId)
            {
                RowVersion = "901",
                ["new_dedupekey"] = $"legacy:{rowId:N}",
                ["new_contact_new_present_record"] = new EntityReference("contact", ContactId),
                ["new_list_new_present_record"] = new EntityReference("list", GroupId),
                ["new_sunday_date"] = TaipeiSundayStart,
                ["statecode"] = new OptionSetValue(0)
            };
        }

        /// <summary>每次送入獨立事件 ID。正式週列鍵依組織、教會、會友及週鍵決定。</summary>
        internal D365AttendanceWeeklyPlan Plan(AttendanceMeeting meeting, CancellationToken ct = default) =>
            Store.Plan(Sdk.Object, Record(meeting),
                D365AttendanceSource.CheckIn, ct);

        /// <summary>建立由 CheckInService 相同伺服器規則產生的事件識別，不把隨機值當作業權威。</summary>
        internal AttendanceRecord Record(AttendanceMeeting meeting) => new(
            DeterministicGuid.Create("Gs2.CheckIn.Record.v1", Scope.OrganizationId, Scope.ChurchId,
                ContactId, (int)meeting, Sunday), Scope, ContactId,
            meeting == AttendanceMeeting.SmallGroup ? GroupId : null, meeting, Sunday, RecordTime);

        /// <summary>送出合成資料端提交並觀察指定週列的正式讀回。</summary>
        internal bool Commit(AttendanceMeeting meeting) => Commit(meeting, D365AttendanceSource.CheckIn);

        internal bool Commit(AttendanceMeeting meeting, D365AttendanceSource source) =>
            Store.Commit(Sdk.Object, Record(meeting), source, default);

        /// <summary>候選、取消及正常讀取都不得經 SDK Execute 或其他寫入方法。</summary>
        internal void VerifyReadOnly()
        {
            Sdk.Verify(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()), Times.Never);
            Sdk.Verify(sdk => sdk.Create(It.IsAny<Entity>()), Times.Never);
            Sdk.Verify(sdk => sdk.Update(It.IsAny<Entity>()), Times.Never);
        }

        /// <summary>驗證實際 SDK 查詢有正式 Contact、完整週鍵與台北日期半開區間，不靠固定回覆隱藏查錯週。</summary>
        private EntityCollection ReadRows(QueryBase query)
        {
            var request = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_present_record", request.EntityName);
            Assert.Equal(2, request.TopCount);
            Assert.Contains("versionnumber", request.ColumnSet.Columns);
            AssertCondition(request.Criteria, "new_contact_new_present_record", ConditionOperator.Equal, ContactId);
            var either = Assert.Single(request.Criteria.Filters);
            Assert.Equal(LogicalOperator.Or, either.FilterOperator);
            AssertCondition(either, "new_weekkey", ConditionOperator.Equal, "20261206");
            var date = Assert.Single(either.Filters);
            Assert.Equal(LogicalOperator.And, date.FilterOperator);
            AssertCondition(date, "new_sunday_date", ConditionOperator.GreaterEqual, TaipeiSundayStart);
            AssertCondition(date, "new_sunday_date", ConditionOperator.LessThan, TaipeiSundayEnd);
            return OnRows?.Invoke() ?? Rows;
        }

        /// <summary>精確查驗固定屬性、運算子及合成值，UTC 參數不能沿裝置時區轉換。</summary>
        private static void AssertCondition(FilterExpression filter, string name, ConditionOperator op, object value)
        {
            var condition = Assert.Single(filter.Conditions, condition => condition.AttributeName == name && condition.Operator == op);
            var actual = Assert.Single(condition.Values);
            Assert.Equal(value, actual);
            if (value is DateTime date) Assert.Equal(date.Kind, Assert.IsType<DateTime>(actual).Kind);
        }
    }
}
