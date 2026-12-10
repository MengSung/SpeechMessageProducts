/*
檔案整體說明
目的與定位：G2-1 出席週列合成 SDK 契約測試，覆蓋唯讀週快照、明確寫入、DateTime 整秒精度及結果未知後的原鍵對帳。
主要功能與流程：固定台北星期日對照 UTC 半開日期，合成已發布週鍵、舊鍵、缺時間的舊出席、場次旗標、
合法零列及跨教會／週／小組、重複列、缺版本、互相矛盾的來源。以查詢欄位、SDK CAS 候選及正式主鍵驗證，
確認三種聚會首次建立用同一週列鍵，既有列僅規劃單場次旗標與時間。
使用邊界與維護：合成 SDK 不連線實機或網路。一般候選案例不提交資料；明確寫入案例只在個案記憶體中模擬
Create、整秒精度截斷、回覆未知及新租約讀回。精度故障注入模擬已觀察到的 Dataverse 寫後時間讀回截斷，
斷言寫入候選先量化到相同整秒、首次提交仍回報新建且原列時間相等。每個 lease 由個案建立並在斷言後 Dispose，未知結果不得重送 Create，
回覆分類只映射已讀回的原週列。案例不啟動背景工作，也不保留其他測試的資料。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Dataverse;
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

    /// <summary>
    /// 模擬 Dataverse 將 UserLocal DateAndTime 寫後截至整秒，保護首次提交回執不因毫秒精度差誤判未知。
    /// 對新列及既有列更新均斷言送出整秒 UTC、讀回原列相同時間並回報本次已寫入。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Commit_UsesDataverseSecondPrecisionForCreateAndUpdate(bool existingRow)
    {
        var fixture = new Fixture();
        if (existingRow)
            fixture.Rows = new EntityCollection([fixture.WeeklyRow()]);

        var preciseRecord = fixture.Record(AttendanceMeeting.Sunday) with
        {
            RecordedAtUtc = RecordTime.AddTicks(7_136_150)
        };
        var expectedTime = preciseRecord.RecordedAtUtc.UtcDateTime;
        var expectedStoredTime = new DateTime(
            expectedTime.Ticks - expectedTime.Ticks % TimeSpan.TicksPerSecond,
            DateTimeKind.Utc);
        DateTime? submittedTime = null;

        fixture.OnExecute = request =>
        {
            var target = request switch
            {
                CreateRequest create => create.Target,
                UpdateRequest update => update.Target,
                _ => throw new InvalidOperationException("Unexpected attendance write request.")
            };
            submittedTime = Assert.IsType<DateTime>(target["new_sunday_signing_time"]);
            var storedTime = new DateTime(
                submittedTime.Value.Ticks - submittedTime.Value.Ticks % TimeSpan.TicksPerSecond,
                DateTimeKind.Utc);

            if (request is CreateRequest)
            {
                var persisted = new Entity(target.LogicalName, target.Id) { RowVersion = "902" };
                foreach (var attribute in target.Attributes)
                    persisted[attribute.Key] = attribute.Value;
                persisted["new_sunday_signing_time"] = storedTime;
                persisted["statecode"] = new OptionSetValue(0);
                fixture.Rows = new EntityCollection([persisted]);
                return new CreateResponse();
            }

            var existing = Assert.Single(fixture.Rows.Entities);
            foreach (var attribute in target.Attributes)
                existing[attribute.Key] = attribute.Value;
            existing["new_sunday_signing_time"] = storedTime;
            existing.RowVersion = "902";
            return new UpdateResponse();
        };

        bool saved = fixture.Store.Commit(fixture.Sdk.Object, preciseRecord,
            D365AttendanceSource.CheckIn, default);

        Assert.True(saved);
        Assert.Equal(expectedStoredTime, submittedTime);
        Assert.Equal(expectedStoredTime, fixture.Rows.Entities.Single()
            .GetAttributeValue<DateTime>("new_sunday_signing_time"));
        fixture.Sdk.Verify(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()), Times.Once);
    }

    /// <summary>
    /// 注入 Create 已持久化後傳輸逾時，保護未知結果分類：僅以新 lease 讀回原週鍵並回傳 false，
    /// 不重送 Create。斷言唯一資料列存在、建立呼叫一次、失敗 lease 標記淘汰且兩個 lease 均已釋放。
    /// </summary>
    [Fact]
    public async Task TryRecordAsync_UnknownCreateRecoveredByOriginalWeekKey_ReturnsAlreadyRecordedWithoutRetry()
    {
        var fixture = new Fixture();
        Entity? persisted = null;
        var identity = new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = fixture.Scope.OrganizationId,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        };
        var leaseMocks = new[]
        {
            new Mock<IClientLease>(MockBehavior.Strict),
            new Mock<IClientLease>(MockBehavior.Strict)
        };
        foreach (var lease in leaseMocks)
        {
            lease.SetupGet(item => item.Service).Returns(fixture.Sdk.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose());
        }

        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var leaseIndex = 0;
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>()))
            .Returns(() => leaseMocks[leaseIndex++].Object);
        fixture.Sdk.Setup(item => item.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                    return identity;

                var create = Assert.IsType<CreateRequest>(request);
                var committed = new Entity(create.Target.LogicalName, create.Target.Id)
                {
                    RowVersion = "902"
                };
                foreach (var attribute in create.Target.Attributes)
                    committed[attribute.Key] = attribute.Value;
                committed["statecode"] = new OptionSetValue(0);
                persisted = committed;
                fixture.WeekRows = new EntityCollection([committed]);
                throw new TimeoutException("合成 Create 回覆遺失");
            });
        fixture.Sdk.Setup(item => item.Retrieve("contact", fixture.ContactId, It.IsAny<ColumnSet>()))
            .Returns(fixture.Contact);
        fixture.Sdk.Setup(item => item.Retrieve("account", fixture.Scope.ChurchId, It.IsAny<ColumnSet>()))
            .Returns(fixture.Account);
        fixture.Sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(_ => new EntityCollection(persisted is null ? [] : [persisted]));

        var deployment = new SchedulingOptions("GoodShepherd2", fixture.Scope.OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        var store = new D365AttendanceWeeklyStore(new ChurchClock(), manager.Object, deployment);

        bool added = await store.TryRecordAsync(fixture.Record(AttendanceMeeting.Sunday), default);

        Assert.False(added);
        Assert.NotNull(persisted);
        Assert.Equal(2, leaseIndex);
        manager.Verify(item => item.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(2));
        fixture.Sdk.Verify(item => item.Execute(It.IsAny<CreateRequest>()), Times.Once);
        leaseMocks[0].Verify(item => item.MarkFaulted(), Times.Once);
        leaseMocks[0].Verify(item => item.Dispose(), Times.Once);
        leaseMocks[1].Verify(item => item.MarkFaulted(), Times.Never);
        leaseMocks[1].Verify(item => item.Dispose(), Times.Once);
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

    /// <summary>週查詢保留同名不同 Contact、只發布已出席聚會，並使用各自穩定事件 ID。</summary>
    [Fact]
    public void ReadWeek_PreservesDistinctContactsAndOmitsAbsentMeetings()
    {
        var fixture = new Fixture();
        var secondContactId = Guid.NewGuid();
        var first = fixture.WeeklyRow();
        first["new_sunday_present_this_week"] = 1;
        first["new_sunday_signing_time"] = new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc);
        first["new_prayer_meeting_number"] = 2;
        first["new_prayer_meeting_on_time"] = new DateTime(2026, 12, 6, 1, 55, 0, DateTimeKind.Utc);
        var second = fixture.WeeklyRow(Guid.NewGuid());
        second["new_contact_new_present_record"] = new EntityReference("contact", secondContactId);
        second["new_group_present_this_week"] = 1;
        second["new_small_group_signing_time"] = new DateTime(2026, 12, 6, 2, 5, 0, DateTimeKind.Utc);
        Fixture.ApplyContactProjection(second, secondContactId, fixture.Scope.ChurchId);
        fixture.WeekRows = new EntityCollection([first, second]);

        var rows = fixture.Store.ReadWeek(fixture.Sdk.Object, fixture.Scope, Sunday, null, fixture.GroupId, default);

        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, row => row.ContactId == fixture.ContactId && row.Meeting == AttendanceMeeting.Sunday &&
            row.Id == DeterministicEventId(fixture.Scope, fixture.ContactId, AttendanceMeeting.Sunday, Sunday));
        Assert.Contains(rows, row => row.ContactId == fixture.ContactId && row.Meeting == AttendanceMeeting.PrayerMeeting);
        Assert.Contains(rows, row => row.ContactId == secondContactId && row.Meeting == AttendanceMeeting.SmallGroup &&
            row.Id == DeterministicEventId(fixture.Scope, secondContactId, AttendanceMeeting.SmallGroup, Sunday));
        Assert.All(rows, row => Assert.Equal(Sunday, row.LocalSunday));
        fixture.VerifyReadOnly();
    }

    /// <summary>分頁在總上限內完整讀回；每頁沿用精確組織、週與查詢對象條件。</summary>
    [Fact]
    public void ReadWeek_FollowsBoundedPagingAndKeepsOriginalQueryScope()
    {
        var fixture = new Fixture();
        var row = fixture.WeeklyRow();
        row["new_sunday_present_this_week"] = 1;
        row["new_sunday_signing_time"] = RecordTime.UtcDateTime;
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection([row])
            { MoreRecords = true, PagingCookie = "page-1" });
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection([]));

        var result = fixture.Store.ReadWeek(fixture.Sdk.Object, fixture.Scope, Sunday, fixture.ContactId,
            fixture.GroupId, default);

        Assert.Single(result);
        Assert.Equal(2, fixture.WeekQueries.Count);
        Assert.All(fixture.WeekQueries, query =>
        {
            Assert.Equal(fixture.ContactId, QueryValue(query, "new_contact_new_present_record"));
            Assert.Equal(fixture.GroupId, QueryValue(query, "new_list_new_present_record"));
            Assert.Equal(TaipeiSundayStart, QueryValue(query, "new_sunday_date", ConditionOperator.GreaterEqual));
            Assert.Equal(TaipeiSundayEnd, QueryValue(query, "new_sunday_date", ConditionOperator.LessThan));
        });
        Assert.Equal(2, fixture.WeekQueries[1].PageInfo.PageNumber);
        Assert.Equal("page-1", fixture.WeekQueries[1].PageInfo.PagingCookie);
        foreach (var query in fixture.WeekQueries) fixture.AssertAuthorityJoins(query);
    }

    /// <summary>整教會週報不要求 Contact 或小組參數，伺服器聯接只回同教會有效測試會員。</summary>
    [Fact]
    public void ReadWeek_WholeChurchQueryReturnsOnlyExactActiveTestChurchRows()
    {
        var fixture = new Fixture();
        var local = fixture.WeeklyRow();
        local["new_sunday_present_this_week"] = 1;
        local["new_sunday_signing_time"] = new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc);
        var foreign = fixture.WeeklyRow(Guid.NewGuid());
        var foreignChurch = Guid.NewGuid();
        var foreignContact = Guid.NewGuid();
        foreign["new_contact_new_present_record"] = new EntityReference("contact", foreignContact);
        Fixture.ApplyContactProjection(foreign, foreignContact, foreignChurch);
        fixture.WeekRows = new EntityCollection([local, foreign]);

        var rows = fixture.Store.ReadWeek(fixture.Sdk.Object, fixture.Scope, Sunday, null, null, default);

        var included = Assert.Single(rows);
        Assert.Equal(fixture.ContactId, included.ContactId);
        var query = Assert.Single(fixture.WeekQueries);
        fixture.AssertAuthorityJoins(query);
        Assert.DoesNotContain(rows, row => row.ContactId == foreignContact);
        fixture.Sdk.Verify(sdk => sdk.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        Assert.Single(fixture.GroupQueries);
    }

    /// <summary>五百零一列與不同小組的完整快照按頁及五百個小組一批查詢，不逐 Contact 或小組往返。</summary>
    [Fact]
    public void ReadWeek_LargeSnapshotBatchesContactAndGroupAuthorityReads()
    {
        var fixture = new Fixture();
        var rows = new List<Entity>(501);
        for (var index = 0; index < 501; index++)
        {
            var contactId = Guid.NewGuid();
            var row = fixture.WeeklyRow(Guid.NewGuid());
            row["new_contact_new_present_record"] = new EntityReference("contact", contactId);
            row["new_list_new_present_record"] = new EntityReference("list", Guid.NewGuid());
            Fixture.ApplyContactProjection(row, contactId, fixture.Scope.ChurchId);
            rows.Add(row);
        }
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection(rows.Take(500).ToArray())
            { MoreRecords = true, PagingCookie = "attendance-page-1" });
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection(rows.Skip(500).ToArray()));

        var result = fixture.Store.ReadWeek(fixture.Sdk.Object, fixture.Scope, Sunday, null, null, default);

        Assert.Empty(result);
        Assert.Equal(2, fixture.WeekQueries.Count);
        Assert.Equal(2, fixture.GroupQueries.Count);
        Assert.All(fixture.GroupQueries, query =>
        {
            var values = Assert.Single(query.Criteria.Conditions, condition =>
                condition.AttributeName == "listid" && condition.Operator == ConditionOperator.In).Values;
            Assert.InRange(values.Count, 1, 500);
        });
        fixture.Sdk.Verify(sdk => sdk.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Sdk.Verify(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Exactly(4));
    }
    /// <summary>重複正式列 ID、後頁故障及已取消 token 均不交付部分快照。</summary>
    [Fact]
    public void ReadWeek_RejectsDuplicateIdentityAndPreservesPageFailureAndCancellation()
    {
        var fixture = new Fixture();
        var duplicate = fixture.WeeklyRow();
        duplicate["new_sunday_present_this_week"] = 1;
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection([duplicate, fixture.WeeklyRow()]));
        Assert.Throws<InvalidOperationException>(() => fixture.Store.ReadWeek(fixture.Sdk.Object,
            fixture.Scope, Sunday, fixture.ContactId, null, default));

        fixture.ResetWeekQueries();
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection([duplicate, fixture.WeeklyRow(Guid.NewGuid())]));
        Assert.Throws<InvalidOperationException>(() => fixture.Store.ReadWeek(fixture.Sdk.Object,
            fixture.Scope, Sunday, fixture.ContactId, null, default));

        fixture.ResetWeekQueries();
        var failure = new TimeoutException("synthetic second page failure");
        var partial = fixture.WeeklyRow();
        partial["new_sunday_present_this_week"] = 1;
        partial["new_sunday_signing_time"] = RecordTime.UtcDateTime;
        fixture.WeekPageResponses.Enqueue(() => new EntityCollection([partial])
            { MoreRecords = true, PagingCookie = "page-1" });
        fixture.WeekPageResponses.Enqueue(() => throw failure);
        Assert.Same(failure, Assert.Throws<TimeoutException>(() => fixture.Store.ReadWeek(fixture.Sdk.Object,
            fixture.Scope, Sunday, fixture.ContactId, null, default)));
    }

    /// <summary>測試教會旗標不符時在出席集合查詢前拒絕，避免把組織設定當成租戶授權。</summary>
    [Fact]
    public void ReadWeek_RejectsNonTestChurchBeforeAttendanceQuery()
    {
        var fixture = new Fixture();
        fixture.Account["new_istesttenant"] = new OptionSetValue(0);

        Assert.Throws<InvalidOperationException>(() => fixture.Store.ReadWeek(fixture.Sdk.Object,
            fixture.Scope, Sunday, fixture.ContactId, null, default));

        fixture.Sdk.Verify(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
    }

    /// <summary>超過有界頁數時整個候選失敗，不留下或回傳前面已讀取的頁。</summary>
    [Fact]
    public void ReadWeek_StopsAtMaximumPagesWithoutPublishingPartialRows()
    {
        var fixture = new Fixture();
        for (var page = 0; page < 10; page++)
        {
            var contactId = Guid.NewGuid();
            var row = fixture.WeeklyRow(Guid.NewGuid());
            row["new_contact_new_present_record"] = new EntityReference("contact", contactId);
            fixture.WeekPageResponses.Enqueue(() => new EntityCollection([row])
                { MoreRecords = true, PagingCookie = null });
        }

        Assert.Throws<InvalidOperationException>(() => fixture.Store.ReadWeek(fixture.Sdk.Object,
            fixture.Scope, Sunday, null, fixture.GroupId, default));
        Assert.Equal(10, fixture.WeekQueries.Count);
    }

    /// <summary>caller 在同步 SDK 頁讀取中取消後，等待原 lease 排空並 Dispose 才完成取消。</summary>
    [Fact]
    public void ReadWeekAsync_CancellationWaitsForLeaseDrainAndRelease()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.WeekPageResponses.Enqueue(() =>
        {
            cancellation.Cancel();
            return new EntityCollection([]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(fixture.Sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(cancellation.Token)).Returns(lease.Object);
        fixture.Sdk.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>()))
            .Returns(new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = fixture.Scope.OrganizationId,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            });
        var deployment = new SchedulingOptions("GoodShepherd2", fixture.Scope.OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        var store = new D365AttendanceWeeklyStore(new ChurchClock(), manager.Object, deployment);

        Assert.Throws<OperationCanceledException>(() => { _ = store.ReadWeekAsync(fixture.Scope, Sunday, null,
            fixture.GroupId, cancellation.Token); });

        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        manager.Verify(value => value.Acquire(cancellation.Token), Times.Once);
    }
    private static Guid DeterministicEventId(AttendanceScope scope, Guid contactId, AttendanceMeeting meeting,
        DateTime week) => DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, scope.ChurchId,
            contactId, (int)meeting, week);

    private static object QueryValue(QueryExpression query, string field, ConditionOperator? operation = null)
    {
        var conditions = query.Criteria.Conditions.Concat(query.Criteria.Filters.SelectMany(filter => filter.Conditions));
        return Assert.Single(Assert.Single(conditions.Where(condition => condition.AttributeName == field &&
            (operation is null || condition.Operator == operation))).Values);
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
        internal EntityCollection WeekRows { get; set; } = new([]);
        internal Queue<Func<EntityCollection>> WeekPageResponses { get; } = new();
        internal List<QueryExpression> WeekQueries { get; } = [];
        internal List<QueryExpression> GroupQueries { get; } = [];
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
            Sdk.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
                query is QueryExpression weeklyQuery && weeklyQuery.EntityName == "new_present_record" &&
                    weeklyQuery.Criteria.Conditions.Any(condition => condition.AttributeName == "new_sunday_date")
                    ? ReadWeekRows(Assert.IsType<QueryExpression>(query))
                    : query is QueryExpression { EntityName: "list" } groupQuery
                        ? ReadGroupRows(groupQuery)
                        : ReadRows(query));
            Sdk.Setup(sdk => sdk.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
                OnExecute?.Invoke(request) ?? throw new InvalidOperationException("Unexpected SDK write."));
        }

        /// <summary>建立署於本教會及星期日的舊鍵列，注入案例再個別移除或替換欄位。</summary>
        internal Entity WeeklyRow(Guid? id = null)
        {
            var rowId = id ?? RowId;
            var row = new Entity("new_present_record", rowId)
            {
                RowVersion = "901",
                ["new_dedupekey"] = $"legacy:{rowId:N}",
                ["new_contact_new_present_record"] = new EntityReference("contact", ContactId),
                ["new_list_new_present_record"] = new EntityReference("list", GroupId),
                ["new_sunday_date"] = TaipeiSundayStart,
                ["statecode"] = new OptionSetValue(0)
            };
            ApplyContactProjection(row, ContactId, Scope.ChurchId);
            return row;
        }

        /// <summary>合成週列的 Contact 聯接回傳欄位，只供驗證 LinkEntity 投影而不代表實機。</summary>
        internal static void ApplyContactProjection(Entity row, Guid contactId, Guid churchId)
        {
            row["attendanceContact.contactid"] = new AliasedValue("contact", "contactid", contactId);
            row["attendanceContact.statecode"] = new AliasedValue("contact", "statecode", new OptionSetValue(0));
            row["attendanceContact.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid",
                new EntityReference("account", churchId));
            row["attendanceTenant.accountid"] = new AliasedValue("account", "accountid", churchId);
            row["attendanceTenant.new_product"] = new AliasedValue("account", "new_product", "GoodShepherd2");
            row["attendanceTenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0));
            row["attendanceTenant.new_istenant"] = new AliasedValue("account", "new_istenant",
                new OptionSetValue(100000001));
            row["attendanceTenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant",
                new OptionSetValue(100000001));
        }

        /// <summary>切換獨立分頁故障腳本，避免前案 SDK 回應滲入後案。</summary>
        internal void ResetWeekQueries()
        {
            WeekQueries.Clear();
            WeekPageResponses.Clear();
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

        /// <summary>按分頁順序回傳本地合成頁，模擬內聯篩選並保存實際查詢供精確斷言。</summary>
        private EntityCollection ReadWeekRows(QueryExpression query)
        {
            WeekQueries.Add(query);
            AssertAuthorityJoins(query);
            if (WeekPageResponses.Count > 0) return WeekPageResponses.Dequeue()();
            var churchRows = WeekRows.Entities.Where(row =>
                row.GetAttributeValue<AliasedValue>("attendanceContact.statecode")?.Value is OptionSetValue { Value: 0 } &&
                row.GetAttributeValue<AliasedValue>("attendanceTenant.accountid")?.Value is Guid churchId &&
                churchId == Scope.ChurchId &&
                row.GetAttributeValue<AliasedValue>("attendanceTenant.new_product")?.Value as string == "GoodShepherd2" &&
                row.GetAttributeValue<AliasedValue>("attendanceTenant.statecode")?.Value is OptionSetValue { Value: 0 } &&
                row.GetAttributeValue<AliasedValue>("attendanceTenant.new_istenant")?.Value is OptionSetValue { Value: 100000001 } &&
                row.GetAttributeValue<AliasedValue>("attendanceTenant.new_istesttenant")?.Value is OptionSetValue { Value: 100000001 });
            return new EntityCollection(churchRows.ToArray());
        }

        /// <summary>驗證 Contact 與 account 的精確內聯聯接及測試教會條件。</summary>
        internal void AssertAuthorityJoins(QueryExpression query)
        {
            var contact = Assert.Single(query.LinkEntities);
            Assert.Equal("contact", contact.LinkToEntityName);
            Assert.Equal("new_contact_new_present_record", contact.LinkFromAttributeName);
            Assert.Equal("contactid", contact.LinkToAttributeName);
            Assert.Equal(JoinOperator.Inner, contact.JoinOperator);
            AssertCondition(contact.LinkCriteria, "statecode", ConditionOperator.Equal, 0);
            var tenant = Assert.Single(contact.LinkEntities);
            Assert.Equal("account", tenant.LinkToEntityName);
            Assert.Equal("parentcustomerid", tenant.LinkFromAttributeName);
            Assert.Equal("accountid", tenant.LinkToAttributeName);
            Assert.Equal(JoinOperator.Inner, tenant.JoinOperator);
            AssertCondition(tenant.LinkCriteria, "accountid", ConditionOperator.Equal, Scope.ChurchId);
            AssertCondition(tenant.LinkCriteria, "new_product", ConditionOperator.Equal, "GoodShepherd2");
            AssertCondition(tenant.LinkCriteria, "statecode", ConditionOperator.Equal, 0);
            AssertCondition(tenant.LinkCriteria, "new_istenant", ConditionOperator.Equal, 100000001);
            AssertCondition(tenant.LinkCriteria, "new_istesttenant", ConditionOperator.Equal, 100000001);
        }

        /// <summary>以一個有界 IN 查詢回傳本案例中每個不同的小組與有效節點聯接。</summary>
        private EntityCollection ReadGroupRows(QueryExpression query)
        {
            GroupQueries.Add(query);
            Assert.Equal("list", query.EntityName);
            var ids = Assert.Single(query.Criteria.Conditions.Where(condition =>
                condition.AttributeName == "listid" && condition.Operator == ConditionOperator.In))
                .Values.Cast<Guid>().ToArray();
            Assert.True(ids.Length <= 500);
            return new EntityCollection(ids.Select(id => new Entity("list", id)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", Node.Id),
                ["attendanceNode.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode",
                    "new_pastoralnodeid", Node.Id),
                ["attendanceNode.statecode"] = new AliasedValue("new_pastoralnode", "statecode",
                    new OptionSetValue(0)),
                ["attendanceNode.new_isactive"] = new AliasedValue("new_pastoralnode", "new_isactive",
                    new OptionSetValue(100000001)),
                ["attendanceNode.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid",
                    new EntityReference("account", Scope.ChurchId))
            }).ToArray());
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
