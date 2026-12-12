/*
檔案整體說明
目的與定位：保護 G2-1 Prayer／代登【暫定】原子交易候選的組裝順序、範圍隔離與 fail-closed 前置。
主要功能與流程：使用合成純值及 SDK request 驗證 Prayer 權威 CAS、Window CAS／Create、OperationId 收據 Create，
以及代登十種權威 fence、原出席週列 mutation、同鍵稽核 Create 均進入單一 ExecuteTransactionRequest。
使用邊界與維護：測試不啟動 Host、不連 D365／LINE，也不驗證真正 role／F8／F6 authority 或已發布 schema。
每個測試自行建立 Entity 與 request，沒有外部 lease、背景工作或持久狀態；負向故障注入需在組裝前拒絕，
並斷言錯誤不包含正文等資料。未發布 Prayer 實體及缺少正式 transaction owner 仍是產品執行阻擋條件。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>Prayer 與 ProxyAttendance 的暫定交易 builder 只組裝完整且一致的候選。</summary>
public sealed class D365G2WriterTransactionCandidateTests
{
    private static readonly Guid Organization = D365VerseReplySchemaCapability.GoodsShepherd20Organization;
    private static readonly Guid Church = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Contact = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Operation = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Prayer 把權威 fencing、Contact Window 建立與同 OperationId 收據置於一個交易。</summary>
    [Fact]
    public void PrayerCandidate_OrdersAuthorityWindowAndOriginalOperationReceiptInOneTransaction()
    {
        var value = PrayerValue();
        var fences = new[]
        {
            PrayerFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel"),
            PrayerFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact"),
            PrayerFence(D365PrayerFenceKind.Tenant, "account"),
            PrayerFence(D365PrayerFenceKind.ChannelSlot, "new_channelslot")
        };
        var window = PrayerWindowMutation(value);
        var receipt = PrayerSubmissionCreate(value);

        var transaction = D365G2WriterTransactionCandidates.BuildPrayer(value, fences, receipt, window);

        Assert.False(transaction.ReturnResponses);
        Assert.Equal(6, transaction.Requests.Count);
        Assert.Equal("contact", ((UpdateRequest)transaction.Requests[0]).Target.LogicalName);
        Assert.Equal("new_linechannel", ((UpdateRequest)transaction.Requests[1]).Target.LogicalName);
        Assert.Equal("account", ((UpdateRequest)transaction.Requests[2]).Target.LogicalName);
        Assert.Equal("new_channelslot", ((UpdateRequest)transaction.Requests[3]).Target.LogicalName);
        Assert.Same(window, transaction.Requests[4]);
        Assert.Same(receipt, transaction.Requests[5]);
        Assert.Equal(Operation.ToString("D"), receipt.Target.GetAttributeValue<string>("new_operationid"));
        Assert.Equal("0000000000000000001", RequestTarget(window).GetAttributeValue<string>("new_generation"));
        Assert.Equal(4, RequestTarget(window).Attributes.Count);
        Assert.False(RequestTarget(window).Contains("new_body"));
        Assert.False(RequestTarget(window).Contains("new_submittedon"));
    }

    /// <summary>Prayer 缺 fencing、CAS 或 scope 一致性時拒絕整筆候選且不輸出正文。</summary>
    [Theory]
    [InlineData("missing-fence")]
    [InlineData("unconditional-fence")]
    [InlineData("wrong-window-contact")]
    [InlineData("wrong-generation-format")]
    [InlineData("wrong-generation-type")]
    [InlineData("window-persists-body")]
    [InlineData("wrong-submission-operation")]
    public void PrayerCandidate_IncompleteOrConflictingInputFailsClosed(string fault)
    {
        var value = PrayerValue();
        var fences = new[]
        {
            PrayerFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel"),
            PrayerFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact"),
            PrayerFence(D365PrayerFenceKind.Tenant, "account"),
            PrayerFence(D365PrayerFenceKind.ChannelSlot, "new_channelslot")
        };
        var window = PrayerWindowMutation(value);
        var receipt = PrayerSubmissionCreate(value);
        switch (fault)
        {
            case "missing-fence":
                fences = [fences[0]];
                break;
            case "unconditional-fence":
                fences[0] = PrayerFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel",
                    ConcurrencyBehavior.AlwaysOverwrite);
                break;
            case "wrong-window-contact":
                RequestTarget(window)["new_contactid"] = new EntityReference("contact", Guid.NewGuid());
                break;
            case "wrong-generation-format":
                RequestTarget(window)["new_generation"] = "1";
                break;
            case "wrong-generation-type":
                RequestTarget(window)["new_generation"] = value.Generation;
                break;
            case "window-persists-body":
                RequestTarget(window)["new_body"] = value.Body;
                break;
            case "wrong-submission-operation":
                receipt.Target["new_operationid"] = Guid.NewGuid().ToString("D");
                break;
        }

        var error = Assert.Throws<InvalidOperationException>(() =>
            D365G2WriterTransactionCandidates.BuildPrayer(value, fences, receipt, window));

        Assert.DoesNotContain(value.Body, error.Message, StringComparison.Ordinal);
    }

    /// <summary>正 Int64 世代一律使用十九位 invariant decimal wire value，與 RowVersion 分開。</summary>
    [Theory]
    [InlineData(1L, null, "0000000000000000001")]
    [InlineData(42L, 41L, "0000000000000000042")]
    [InlineData(long.MaxValue, 9223372036854775806L, "9223372036854775807")]
    public void PrayerWindowGeneration_UsesCanonicalPositiveInt64String(long generation, long? previousGeneration, string expected)
    {
        var value = PrayerValue(generation, previousGeneration);
        var fences = new[]
        {
            PrayerFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel"),
            PrayerFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact"),
            PrayerFence(D365PrayerFenceKind.Tenant, "account"),
            PrayerFence(D365PrayerFenceKind.ChannelSlot, "new_channelslot")
        };
        var window = PrayerWindowMutation(value);

        var transaction = D365G2WriterTransactionCandidates.BuildPrayer(value, fences,
            PrayerSubmissionCreate(value), window);

        Assert.Equal(expected, RequestTarget(window).GetAttributeValue<string>("new_generation"));
        Assert.Equal(19, RequestTarget(window).GetAttributeValue<string>("new_generation")!.Length);
        Assert.IsType<UpdateRequest>(transaction.Requests[0]);
        Assert.Equal("7", ((UpdateRequest)transaction.Requests[0]).Target.RowVersion);
        Assert.Equal(previousGeneration is null, window is CreateRequest);
    }

    /// <summary>世代初值、CAS 遞增、跳號、非正值與 Int64 溢位均採 fail closed。</summary>
    [Theory]
    [InlineData(0L, null)]
    [InlineData(2L, null)]
    [InlineData(42L, 40L)]
    [InlineData(1L, 1L)]
    [InlineData(0L, 1L)]
    [InlineData(long.MinValue, null)]
    [InlineData(long.MaxValue, long.MaxValue)]
    public void PrayerWindowGeneration_RejectsInvalidInitialOrCasIncrement(long generation, long? previousGeneration)
    {
        var value = PrayerValue(generation, previousGeneration);
        var fences = new[]
        {
            PrayerFence(D365PrayerFenceKind.CurrentChannelBinding, "new_linechannel"),
            PrayerFence(D365PrayerFenceKind.CurrentSubjectBinding, "contact"),
            PrayerFence(D365PrayerFenceKind.Tenant, "account"),
            PrayerFence(D365PrayerFenceKind.ChannelSlot, "new_channelslot")
        };

        Assert.Throws<InvalidOperationException>(() => D365G2WriterTransactionCandidates.BuildPrayer(value, fences,
            PrayerSubmissionCreate(value), PrayerWindowMutation(value)));
    }

    /// <summary>代登把十種 F6／Channel、角色、F8、目標及小組 RowVersion fence 與週列及稽核同交易。</summary>
    [Fact]
    public void ProxyCandidate_OrdersAllAuthorityFencesBeforeAttendanceAndAudit()
    {
        var record = Attendance();
        var context = ProxyContext(record);
        var fences = Enum.GetValues<D365ProxyFenceKind>().Select(kind => ProxyFence(kind)).ToArray();
        var attendance = AttendanceCreate(record);
        var audit = ProxyAuditCreate(context);

        var transaction = D365G2WriterTransactionCandidates.BuildProxyAttendance(context, fences, attendance, audit);

        Assert.False(transaction.ReturnResponses);
        Assert.Equal(12, transaction.Requests.Count);
        for (var index = 0; index < 10; index++)
            Assert.IsType<UpdateRequest>(transaction.Requests[index]);
        Assert.Same(attendance, transaction.Requests[10]);
        Assert.Same(audit, transaction.Requests[11]);
        Assert.Equal(100000001, attendance.Target.GetAttributeValue<OptionSetValue>("new_source")!.Value);
    }

    /// <summary>代登不得少任何撤權 fence、重用 fence row、改成非 Proxy 來源或越出固定組織。</summary>
    [Theory]
    [InlineData("missing-f8")]
    [InlineData("duplicate-fence-row")]
    [InlineData("wrong-source")]
    [InlineData("wrong-organization")]
    public void ProxyCandidate_IncompleteAuthorityOrRecordFailsClosed(string fault)
    {
        var record = Attendance();
        var context = ProxyContext(record);
        var fences = Enum.GetValues<D365ProxyFenceKind>().Select(kind => ProxyFence(kind)).ToArray();
        var attendance = AttendanceCreate(record);
        var audit = ProxyAuditCreate(context);
        switch (fault)
        {
            case "missing-f8":
                fences = fences.Where(fence => fence.Kind != D365ProxyFenceKind.ProxyFeaturePermission).ToArray();
                break;
            case "duplicate-fence-row":
                fences[1] = fences[0] with { Kind = D365ProxyFenceKind.GroupLeaderAssignment };
                break;
            case "wrong-source":
                attendance.Target["new_source"] = new OptionSetValue(100000000);
                break;
            case "wrong-organization":
                record = record with { Scope = new AttendanceScope(Guid.NewGuid(), Church) };
                context = ProxyContext(record);
                break;
        }

        Assert.Throws<InvalidOperationException>(() =>
            D365G2WriterTransactionCandidates.BuildProxyAttendance(context, fences, attendance, audit));
    }

    /// <summary>使用每案獨立來源純值；不接觸 request、租約或站台設定。</summary>
    private static D365PrayerTransactionValue PrayerValue(long generation = 1, long? previousGeneration = null)
    {
        var origin = PrayerSubmissionOrigin.FromLiff("1234", Operation);
        return new D365PrayerTransactionValue(new AttendanceScope(Organization, Church), Contact, origin,
            "請為家人代禱", new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero), generation, previousGeneration);
    }

    /// <summary>建立有唯一資料列與 RowVersion 的合成授權更新。</summary>
    private static D365PrayerAuthorityFence PrayerFence(D365PrayerFenceKind kind, string table,
        ConcurrencyBehavior concurrency = ConcurrencyBehavior.IfRowVersionMatches) =>
        new(kind, Fence(table, Guid.NewGuid(), concurrency));

    /// <summary>建立有唯一資料列與 RowVersion 的代登授權更新。</summary>
    private static D365ProxyAuthorityFence ProxyFence(D365ProxyFenceKind kind) =>
        new(kind, Fence($"fence_{(int)kind}", Guid.NewGuid(), ConcurrencyBehavior.IfRowVersionMatches));

    /// <summary>每個 CAS fixture 僅保存非秘密旗標，用於確認 builder 要求 RowVersion 語意。</summary>
    private static UpdateRequest Fence(string table, Guid id, ConcurrencyBehavior concurrency)
    {
        var row = new Entity(table, id) { RowVersion = "7", ["new_enabled"] = true };
        return new UpdateRequest { Target = row, ConcurrencyBehavior = concurrency };
    }

    /// <summary>依 null 初始世代或帶版次更新建立 Window Create／CAS 合成候選。</summary>
    private static OrganizationRequest PrayerWindowMutation(D365PrayerTransactionValue value)
    {
        var row = new Entity("new_gs2prayerwindow",
            value.PreviousGeneration is null ? Guid.Empty : Guid.Parse("44444444-4444-4444-4444-444444444444"))
        {
            RowVersion = value.PreviousGeneration is null ? string.Empty : "7",
                ["new_name"] = $"Gs2PrayerWindow:{Church:N}:{Contact:N}",
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_contactid"] = new EntityReference("contact", Contact),
                ["new_generation"] = value.Generation.ToString("D19", System.Globalization.CultureInfo.InvariantCulture)
        };
        return value.PreviousGeneration is null
            ? new CreateRequest { Target = row }
            : new UpdateRequest { Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>統一取得合成 Window Create 或 CAS Update 的目標列，其他 request 型別立即拒絕。</summary>
    private static Entity RequestTarget(OrganizationRequest request) => request switch
    {
        CreateRequest create => create.Target,
        UpdateRequest update => update.Target,
        _ => throw new InvalidOperationException("Unexpected synthetic Window request.")
    };

    /// <summary>以固定 provisional 欄位組成 OperationId 唯一提交收據。</summary>
    private static CreateRequest PrayerSubmissionCreate(D365PrayerTransactionValue value) =>
        new()
        {
            Target = new Entity("new_gs2prayersubmission")
            {
                ["new_name"] = $"Gs2PrayerSubmission:{Operation:N}",
                ["new_operationid"] = Operation.ToString("D"),
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_contactid"] = new EntityReference("contact", Contact),
                ["new_channelid"] = value.Origin.ChannelId,
                ["new_body"] = value.Body,
                ["new_submittedon"] = value.SubmittedAtUtc.UtcDateTime
            }
        };

    /// <summary>同小組星期日週列作為代登原子交易的來源候選。</summary>
    private static AttendanceRecord Attendance()
    {
        var scope = new AttendanceScope(Organization, Church);
        var group = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var sunday = new DateTime(2026, 12, 6);
        var id = DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, scope.ChurchId, Contact,
            (int)AttendanceMeeting.SmallGroup, sunday);
        return new AttendanceRecord(id, scope, Contact, group, AttendanceMeeting.SmallGroup, sunday,
            new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero));
    }

    /// <summary>只帶必要業務欄位的 Proxy source 週列 Create。</summary>
    private static CreateRequest AttendanceCreate(AttendanceRecord record) =>
        new()
        {
            Target = new Entity("new_present_record")
            {
                Id = WeeklyRowId(record),
                ["new_contact_new_present_record"] = new EntityReference("contact", record.ContactId),
                ["new_list_new_present_record"] = new EntityReference("list", record.GroupId!.Value),
                ["new_weekkey"] = record.LocalSunday.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
                ["new_dedupekey"] = "gs2wk1-" + WeeklyRowId(record).ToString("N"),
                ["new_source"] = new OptionSetValue(100000001),
                ["new_group_present_this_week"] = 1,
                ["new_small_group_signing_time"] = new DateTime(record.RecordedAtUtc.UtcDateTime.Ticks -
                    record.RecordedAtUtc.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc)
            }
        };

    /// <summary>建立固定 goodshepherd20 伺服器部署 Channel 與測試 actor context。</summary>
    private static D365ProxyAuthorityContext ProxyContext(AttendanceRecord record) =>
        new("1234", Guid.Parse("66666666-6666-6666-6666-666666666666"), record.GroupId!.Value, record);

    /// <summary>沿 Store 正式業務鍵規則產生週列主鍵。</summary>
    private static Guid WeeklyRowId(AttendanceRecord record) => DeterministicGuid.Create(
        "Gs2.CheckIn.WeeklyAttendance.v1", record.Scope.OrganizationId, record.Scope.ChurchId, record.ContactId,
        record.LocalSunday.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>以同一資料列 ID 建立穩定操作稽核候選。</summary>
    private static CreateRequest ProxyAuditCreate(D365ProxyAuthorityContext context)
    {
        var record = context.Attendance;
        return
        new()
        {
            Target = new Entity("new_gs2proxyattendanceaudit")
            {
                ["new_name"] = $"Gs2ProxyAttendance:{record.Id:N}",
                ["new_operationid"] = record.Id.ToString("D"),
                ["new_tenantid"] = new EntityReference("account", record.Scope.ChurchId),
                ["new_contactid"] = new EntityReference("contact", record.ContactId),
                ["new_leadercontactid"] = new EntityReference("contact", context.LeaderContactId),
                ["new_groupid"] = new EntityReference("list", context.GroupId),
                ["new_channelid"] = context.ChannelId,
                ["new_weekkey"] = record.LocalSunday.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)
            }
        };
    }
}
