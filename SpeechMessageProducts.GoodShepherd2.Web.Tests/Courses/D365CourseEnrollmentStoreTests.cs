/*
 * 檔案整體說明
 * 目的與定位：G2-5 報名及付款資料端測試，檢查 Dataverse 提交形狀、原商戶單讀回、租約生命週期與 CR-A-018 付款診斷欄位 gate。
 * 主要流程：以固定測試教會、會員、課程 authority、課程及 deterministic enrollment 純值組裝交易，並用 Strict SDK 模擬器走過同原單讀取及 F3 Channel 核對。
 * 適用範圍與不變條件：付款確認必須同交易 CAS enrollment／fee／必要 authority；缺幣別不得成功；未知與拒絕不寫實收；免費報名不建立 fee 或 payment stage。
 * 故障及決定性斷言：逐項檢查請求順序、RowVersion、Lookup、原商戶單 key、雙筆重複偵測、資料隔離及精確 lease fault／release。
 * 資源生命週期：SDK 測試由單案 manager 與短期 lease 擁有同步模擬操作，最後斷言每份 lease 歸還一次且依衝突類型決定 fault。
 * 併發測試以案例擁有的兩個同步閘門限時集合兩交易，隨後釋放閘門並 await 全部工作；fixture 結束時 Dispose 閘門，沒有殘留 Task、timer 或外部資源。
 * 所有案例只用合成 SDK，不連線 D365、銀行或 LINE。
 * CR-A-013 的課程實體與 Active keys 已 Published；付款診斷欄 CR-A-018 尚未 Published，付款狀態更新必須在寫入前以 metadata gate 拒絕。
 * 通過本測試不代表未讀回欄位的正式結構或 LiveGS2 實機驗收。
 */
using System;
using System.Collections.Concurrent;
using Microsoft.Crm.Sdk.Messages;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using IChurchClock = SpeechMessage.Localization.IChurchClock;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>保護報名／名額交易中各正式資料列的唯一識別與同交易原子性。</summary>
public sealed class D365CourseEnrollmentStoreTests
{
    private static readonly Guid ChurchId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ContactId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid ChannelId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid CourseId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly Guid AuthorityId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
    private static readonly Guid StoredLessonId = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff");

    /// <summary>付費 enrollment 的所有新列和最後席次 CAS 均位於同一 ExecuteTransactionRequest。</summary>
    [Fact]
    public void BuildCreateTransaction_PaidCourse_ContainsSeatCasStudentLessonFeeAndEnrollment()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: true);
        var candidate = Enrollment(scope, course);
        var transaction = D365CourseEnrollmentStore.BuildCreateTransaction(Authority(), course, candidate, null,
            out var studentIndex, out var enrollmentIndex);

        Assert.False(transaction.ReturnResponses);
        Assert.Equal(6, transaction.Requests.Count);
        Assert.Equal(2, studentIndex);
        Assert.Equal(5, enrollmentIndex);
        var seat = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, seat.ConcurrencyBehavior);
        Assert.Equal("77", seat.Target.RowVersion);
        Assert.Equal(4, seat.Target.GetAttributeValue<int>("new_reservedcount"));

        var rollCard = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
        var studentAuthority = Assert.IsType<CreateRequest>(transaction.Requests[2]).Target;
        var storedLesson = Assert.IsType<CreateRequest>(transaction.Requests[3]).Target;
        var fee = Assert.IsType<CreateRequest>(transaction.Requests[4]).Target;
        var enrollment = Assert.IsType<CreateRequest>(transaction.Requests[5]).Target;
        Assert.Equal(new EntityReference("contact", ContactId), rollCard.GetAttributeValue<EntityReference>("new_contact_student_roll_card"));
        Assert.Equal(rollCard.Id, studentAuthority.GetAttributeValue<EntityReference>("new_rollcardid")?.Id);
        Assert.Equal(ChurchId, studentAuthority.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
        Assert.Equal(ContactId, studentAuthority.GetAttributeValue<EntityReference>("new_contactid")?.Id);
        Assert.Equal(scope.ContactId, storedLesson.GetAttributeValue<EntityReference>("new_contact_new_stor_lessons")?.Id);
        Assert.Equal(ChurchId, storedLesson.GetAttributeValue<EntityReference>("new_account_new_stor_lessons")?.Id);
        Assert.Equal(CourseId, storedLesson.GetAttributeValue<EntityReference>("new_new_disciple_lessons_new_stor_les")?.Id);
        Assert.Equal(storedLesson.Id, fee.GetAttributeValue<EntityReference>("new_stor_lessons_new_fee")?.Id);
        Assert.Equal(candidate.OrderNumber, fee.GetAttributeValue<string>("new_merchantorderno"));
        Assert.Equal(350m, fee.GetAttributeValue<Money>("new_fee_shoud_pay")?.Value);
        Assert.Equal(AuthorityId, enrollment.GetAttributeValue<EntityReference>("new_courseauthorityid")?.Id);
        Assert.Equal(storedLesson.Id, enrollment.GetAttributeValue<EntityReference>("new_storlessonid")?.Id);
        Assert.Equal(candidate.FeeId, enrollment.GetAttributeValue<EntityReference>("new_feeid")?.Id);
        Assert.Equal(candidate.OrderNumber, enrollment.GetAttributeValue<string>("new_orderno"));
        Assert.Equal(100000000, enrollment.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        Assert.Equal(course.EnrollUntilUtc.UtcDateTime, enrollment.GetAttributeValue<DateTime>("new_dueat"));
    }

    /// <summary>免費課程仍占席並建立 registration，但不產生收費單或虛構銀行付款階段。</summary>
    [Fact]
    public void BuildCreateTransaction_FreeCourse_OmitsFeeAndPaymentStage()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 0, approval: false);
        var candidate = Enrollment(scope, course);
        var transaction = D365CourseEnrollmentStore.BuildCreateTransaction(Authority(), course, candidate, null,
            out _, out var enrollmentIndex);

        Assert.Equal(5, transaction.Requests.Count);
        Assert.Equal(4, enrollmentIndex);
        var enrollment = Assert.IsType<CreateRequest>(transaction.Requests[4]).Target;
        Assert.False(enrollment.Contains("new_feeid"));
        Assert.False(enrollment.Contains("new_orderno"));
        Assert.False(enrollment.Contains("new_paymentstage"));
        Assert.False(enrollment.Contains("new_dueat"));
        Assert.Equal(100000003, enrollment.GetAttributeValue<OptionSetValue>("new_enrollmentstatus")?.Value);
    }

    /// <summary>已驗同原商戶單、明示 TWD 與金額才會同交易更新 enrollment 及 fee 實收資料。</summary>
    [Fact]
    public void BuildPaymentUpdateTransaction_ConfirmedTwd_UsesEnrollmentAndFeeCas()
    {
        var (enrollment, authority, fee, expected) = PaymentRows(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(expected.Enrollment.OrderNumber!, 350, "TWD", true,
            CoursePaymentOutcome.Confirmed, false, "1C400");
        var now = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);

        var transaction = D365CourseEnrollmentStore.BuildPaymentUpdateTransaction(enrollment, authority, fee,
            expected, CoursePaymentStage.Confirmed, CourseEnrollmentStatus.Enrolled, false, evidence, now,
            out var enrollmentIndex, out var feeIndex, out var authorityIndex);

        Assert.Equal(2, transaction.Requests.Count);
        Assert.Equal(0, enrollmentIndex);
        Assert.Equal(1, feeIndex);
        Assert.Equal(-1, authorityIndex);
        var enrollmentUpdate = Assert.IsType<UpdateRequest>(transaction.Requests[enrollmentIndex]);
        Assert.Equal("9", enrollmentUpdate.Target.RowVersion);
        Assert.Equal(100000002, enrollmentUpdate.Target.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        var feeUpdate = Assert.IsType<UpdateRequest>(transaction.Requests[feeIndex]);
        Assert.Equal("5", feeUpdate.Target.RowVersion);
        Assert.Equal(350m, feeUpdate.Target.GetAttributeValue<Microsoft.Xrm.Sdk.Money>("new_fee_really_paid")?.Value);
        Assert.Equal(now.UtcDateTime, feeUpdate.Target.GetAttributeValue<DateTime>("new_pay_date"));
    }

    /// <summary>缺幣別的已驗查詢只能保存 Unknown 診斷，不更新實收金額或付款日期。</summary>
    [Fact]
    public void BuildPaymentUpdateTransaction_UnknownCurrency_LeavesFeeUnpaid()
    {
        var (enrollment, authority, fee, expected) = PaymentRows(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(expected.Enrollment.OrderNumber!, 350, null, true,
            CoursePaymentOutcome.Unknown, false, "query-pending", "Q01", "未取得幣別");

        var transaction = D365CourseEnrollmentStore.BuildPaymentUpdateTransaction(enrollment, authority, fee,
            expected, CoursePaymentStage.Unknown, CourseEnrollmentStatus.Unpaid, false, evidence,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), out var enrollmentIndex,
            out var feeIndex, out var authorityIndex);

        Assert.Single(transaction.Requests);
        var update = Assert.IsType<UpdateRequest>(transaction.Requests[enrollmentIndex]);
        Assert.Equal(100000001, update.Target.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        Assert.Equal("query-pending", update.Target.GetAttributeValue<string>("new_providerstatus"));
        Assert.Equal(-1, feeIndex);
        Assert.Equal(-1, authorityIndex);
    }

    /// <summary>已驗簽且同原單的明確拒絕不要求幣別，但不得寫入實收欄位或回補席次。</summary>
    [Fact]
    public void BuildPaymentUpdateTransaction_KnownRejection_DoesNotRequireCurrencyOrReturnSeat()
    {
        var (enrollment, authority, fee, expected) = PaymentRows(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(expected.Enrollment.OrderNumber!, 350, null, true,
            CoursePaymentOutcome.Rejected, true, "declined", "05", "issuer rejected");

        var transaction = D365CourseEnrollmentStore.BuildPaymentUpdateTransaction(enrollment, authority, fee,
            expected, CoursePaymentStage.Rejected, CourseEnrollmentStatus.Unpaid, false, evidence,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), out var enrollmentIndex,
            out var feeIndex, out var authorityIndex);

        Assert.Single(transaction.Requests);
        var update = Assert.IsType<UpdateRequest>(transaction.Requests[enrollmentIndex]);
        Assert.Equal(100000003, update.Target.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        Assert.Equal("declined", update.Target.GetAttributeValue<string>("new_providerstatus"));
        Assert.Equal(-1, feeIndex);
        Assert.Equal(-1, authorityIndex);
    }

    /// <summary>缺幣別或訂單不符的成功證據在組裝交易前拒絕，不能把未知結果寫成已付款。</summary>
    [Fact]
    public void BuildPaymentUpdateTransaction_ConfirmedWithoutCurrency_RejectsBeforeWrite()
    {
        var (enrollment, authority, fee, expected) = PaymentRows(CoursePaymentStage.Unknown);
        var evidence = new CoursePaymentEvidence(expected.Enrollment.OrderNumber!, 350, null, true,
            CoursePaymentOutcome.Confirmed, false, "1C400");

        Assert.Throws<InvalidOperationException>(() => D365CourseEnrollmentStore.BuildPaymentUpdateTransaction(
            enrollment, authority, fee, expected, CoursePaymentStage.Confirmed, CourseEnrollmentStatus.Enrolled,
            false, evidence, new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), out _, out _, out _));
    }

    /// <summary>原單反查只依 fee 穩定主鍵，讀取上限為兩列以便明確拒絕重複關聯。</summary>
    [Fact]
    public void BuildEnrollmentByFeeQuery_UsesFeePrimaryKeyAndBoundedDuplicateDetection()
    {
        var query = D365CourseEnrollmentStore.BuildEnrollmentByFeeQuery(
            Guid.Parse("11111111-1111-4111-8111-111111111111"));

        Assert.Equal("new_gs2courseenrollment", query.EntityName);
        Assert.Equal(2, query.TopCount);
        var condition = Assert.Single(query.Criteria.Conditions);
        Assert.Equal("new_feeid", condition.AttributeName);
        Assert.Equal(ConditionOperator.Equal, condition.Operator);
        Assert.Equal(Guid.Parse("11111111-1111-4111-8111-111111111111"), Assert.IsType<Guid>(Assert.Single(condition.Values)));
        Assert.Throws<ArgumentException>(() => D365CourseEnrollmentStore.BuildEnrollmentByFeeQuery(Guid.Empty));
    }

    /// <summary>原單讀取經 merchant-order Active Key、F3 Channel 及所有原關聯，並歸還兩個同步 lease。</summary>
    [Fact]
    public async Task ReadForOrderAsync_UsesOriginalFeeAndCourseScope_AndReleasesBothLeases()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var order = candidate.OrderNumber!;
        var fee = Fee(candidate);
        var enrollment = PaymentEnrollment(candidate, fee.Id);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        var account = CurrentChannelAccount();
        var sdk = CreatePaymentSdk(order, fee, authority, CourseRow(course),
            ContactRow(), StoredLesson(candidate, StoredLessonId), account, true, null, enrollment);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var clock = new Mock<IChurchClock>(MockBehavior.Strict).Object;
        var store = new D365CourseEnrollmentStore(manager.Object, channels, clock);

        var result = await store.ReadForOrderAsync(order, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(candidate.Id, result.Enrollment.Id);
        Assert.Equal(scope, result.Enrollment.Member);
        Assert.Equal(order, result.Enrollment.OrderNumber);
        Assert.Equal(CoursePaymentStage.Unknown, result.Stage);
        Assert.Equal("9|77|5", result.Version);
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>同一 fee 關聯兩筆報名時 fail closed，且唯讀操作故障會標記並歸還外層 lease。</summary>
    [Fact]
    public async Task ReadForOrderAsync_DuplicateEnrollmentRows_FailsClosedAndReleasesFaultedLease()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var fee = Fee(candidate);
        var enrollment = PaymentEnrollment(candidate, fee.Id);
        var duplicate = new Entity("new_gs2courseenrollment", Guid.Parse("12121212-1212-4212-8212-121212121212"));
        var sdk = CreatePaymentSdk(candidate.OrderNumber!, fee, Authority(), CourseRow(course),
            ContactRow(), StoredLesson(candidate, StoredLessonId), CurrentChannelAccount(), true, null, enrollment, duplicate);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var store = new D365CourseEnrollmentStore(manager.Object, channels,
            new Mock<IChurchClock>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadForOrderAsync(candidate.OrderNumber!, CancellationToken.None));

        outer.Verify(value => value.MarkFaulted(), Times.Once);
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.Dispose(), Times.Never);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>付款成功 SDK 交易同時更新 enrollment 與 fee，提交後依新列版本讀回原意圖。</summary>
    [Fact]
    public async Task TryUpdateAsync_ConfirmedPayment_AtomicallyUpdatesAndReadsBackEnrollmentAndFee()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var fee = Fee(candidate);
        var enrollment = PaymentEnrollment(candidate, fee.Id);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        var account = CurrentChannelAccount();
        var now = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
        ExecuteTransactionRequest? committed = null;
        var sdk = CreatePaymentSdk(candidate.OrderNumber!, fee, authority, CourseRow(course),
            ContactRow(), StoredLesson(candidate, StoredLessonId), account, true, transaction =>
            {
                committed = transaction;
                enrollment.RowVersion = "10";
                enrollment["new_enrollmentstatus"] = new OptionSetValue(100000003);
                enrollment["new_paymentstage"] = new OptionSetValue(100000002);
                fee.RowVersion = "6";
                fee["new_fee_really_paid"] = new Microsoft.Xrm.Sdk.Money(350);
                fee["new_pay_date"] = now.UtcDateTime;
            }, enrollment);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var clock = new Mock<IChurchClock>(MockBehavior.Strict);
        clock.SetupGet(value => value.UtcNow).Returns(now);
        var store = new D365CourseEnrollmentStore(manager.Object, channels, clock.Object);
        var expected = new CoursePaymentSnapshot(candidate, "9|77|5", CoursePaymentStage.Unknown,
            new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), false);
        var evidence = new CoursePaymentEvidence(candidate.OrderNumber!, 350, "TWD", true,
            CoursePaymentOutcome.Confirmed, false, "1C400");

        var result = await store.TryUpdateAsync(expected, CoursePaymentStage.Confirmed,
            CourseEnrollmentStatus.Enrolled, false, CancellationToken.None, evidence);

        Assert.NotNull(result);
        Assert.Equal(CoursePaymentStage.Confirmed, result.Stage);
        Assert.Equal(CourseEnrollmentStatus.Enrolled, result.Enrollment.Status);
        Assert.Equal("10|77|6", result.Version);
        Assert.NotNull(committed);
        Assert.Equal(2, committed.Requests.Count);
        Assert.IsType<UpdateRequest>(committed.Requests[0]);
        Assert.IsType<UpdateRequest>(committed.Requests[1]);
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>CR-A-018 診斷欄未 Published 時，在付款資料讀取與交易寫入前 fail closed 並歸還 lease。</summary>
    [Fact]
    public async Task TryUpdateAsync_UnpublishedProviderEvidenceFields_RejectsBeforeWriteAndReleasesLeases()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var fee = Fee(candidate);
        var enrollment = PaymentEnrollment(candidate, fee.Id);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        int transactionCalls = 0;
        var sdk = CreatePaymentSdk(candidate.OrderNumber!, fee, authority, CourseRow(course),
            ContactRow(), StoredLesson(candidate, StoredLessonId), CurrentChannelAccount(), false,
            _ => transactionCalls++, enrollment);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var clock = new Mock<IChurchClock>(MockBehavior.Strict);
        clock.SetupGet(value => value.UtcNow).Returns(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero));
        var store = new D365CourseEnrollmentStore(manager.Object, channels, clock.Object);
        var expected = new CoursePaymentSnapshot(candidate, "9|77|5", CoursePaymentStage.Unknown,
            new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), false);
        var evidence = new CoursePaymentEvidence(candidate.OrderNumber!, 350, "TWD", true,
            CoursePaymentOutcome.Confirmed, false, "1C400");

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.TryUpdateAsync(expected,
            CoursePaymentStage.Confirmed, CourseEnrollmentStatus.Enrolled, false, CancellationToken.None, evidence));

        Assert.Equal(0, transactionCalls);
        Assert.Null(fee.GetAttributeValue<Microsoft.Xrm.Sdk.Money>("new_fee_really_paid"));
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>明確 enrollment CAS 衝突回 null，保留原付款狀態且不 fault 正常競爭 lease。</summary>
    [Fact]
    public async Task TryUpdateAsync_EnrollmentVersionConflict_ReturnsNullAndReleasesLeases()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var fee = Fee(candidate);
        var enrollment = PaymentEnrollment(candidate, fee.Id);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        var now = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
        var sdk = CreatePaymentSdk(candidate.OrderNumber!, fee, authority, CourseRow(course),
            ContactRow(), StoredLesson(candidate, StoredLessonId), CurrentChannelAccount(), true,
            transaction =>
            {
                Assert.Equal("9", Assert.IsType<UpdateRequest>(transaction.Requests[0]).Target.RowVersion);
                throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                {
                    FaultedRequestIndex = 0,
                    ErrorCode = unchecked((int)0x80060882)
                });
            }, enrollment);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var clock = new Mock<IChurchClock>(MockBehavior.Strict);
        clock.SetupGet(value => value.UtcNow).Returns(now);
        var store = new D365CourseEnrollmentStore(manager.Object, channels, clock.Object);
        var expected = new CoursePaymentSnapshot(candidate, "9|77|5", CoursePaymentStage.Unknown,
            new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), false);
        var evidence = new CoursePaymentEvidence(candidate.OrderNumber!, 350, "TWD", true,
            CoursePaymentOutcome.Confirmed, false, "1C400");

        var result = await store.TryUpdateAsync(expected, CoursePaymentStage.Confirmed,
            CourseEnrollmentStatus.Enrolled, false, CancellationToken.None, evidence);

        Assert.Null(result);
        Assert.Equal("9", enrollment.RowVersion);
        Assert.Equal(100000001, enrollment.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        Assert.Null(fee.GetAttributeValue<Microsoft.Xrm.Sdk.Money>("new_fee_really_paid"));
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>同教會 Contact 與課程的同鍵重送讀回唯一原 enrollment，不再執行新增交易。</summary>
    [Fact]
    public async Task TryCreateAsync_ExistingDedupeKey_ReturnsOriginalEnrollmentWithoutNewTransaction()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var fee = Fee(candidate);
        var original = PaymentEnrollment(candidate, fee.Id);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        var sdk = CreateEnrollmentReplaySdk(course, original, authority, fee,
            StoredLesson(candidate, StoredLessonId), CurrentChannelAccount());
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var store = new D365CourseEnrollmentStore(manager.Object, channels,
            new Mock<IChurchClock>(MockBehavior.Strict).Object);
        var snapshot = new CourseEnrollmentSnapshot(course, "77", 3, null);

        var result = await store.TryCreateAsync(snapshot, candidate,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), CancellationToken.None);

        Assert.Equal(candidate, result);
        sdk.Verify(service => service.Execute(It.Is<OrganizationRequest>(request =>
            request is ExecuteTransactionRequest)), Times.Never);
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>最後席次 authority CAS 遇到明確 RowVersion 衝突時不留下部分交易，並保留正常 lease 狀態。</summary>
    [Fact]
    public async Task TryCreateAsync_LastSeatAuthorityVersionConflict_RollsBackAndReleasesLeases()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var authority = Authority();
        var account = CurrentChannelAccount();
        ExecuteTransactionRequest? attempted = null;
        var sdk = CreateEnrollmentCreateSdk(authority, CourseRow(course), ContactRow(), account,
            transaction =>
            {
                attempted = transaction;
                throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                {
                    FaultedRequestIndex = 0,
                    ErrorCode = unchecked((int)0x80060882)
                });
            });
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var store = new D365CourseEnrollmentStore(manager.Object, channels,
            new Mock<IChurchClock>(MockBehavior.Strict).Object);
        var snapshot = new CourseEnrollmentSnapshot(course, "77", 3, null);

        var result = await store.TryCreateAsync(snapshot, candidate,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), CancellationToken.None);

        Assert.Null(result);
        Assert.NotNull(attempted);
        var seat = Assert.IsType<UpdateRequest>(attempted.Requests[0]);
        Assert.Equal("77", seat.Target.RowVersion);
        Assert.Equal(4, seat.Target.GetAttributeValue<int>("new_reservedcount"));
        Assert.Contains(attempted.Requests, request => request is CreateRequest
            { Target.LogicalName: "new_gs2courseenrollment" });
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>首次付費報名將席次 CAS、學員卡、stored lesson、fee 與 enrollment 同交易提交後讀回。</summary>
    [Fact]
    public async Task TryCreateAsync_NewEnrollment_CommitsAllRowsAndReadsBackSameIntent()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        Guid storedLessonId = DeterministicGuid.Create("GoodShepherd.G2-5.StoredLesson.v1",
            ChurchId, ContactId, CourseId);
        var fee = Fee(candidate, storedLessonId);
        var savedEnrollment = PaymentEnrollment(candidate, fee.Id, storedLessonId);
        var storedLesson = StoredLesson(candidate, storedLessonId);
        var authority = Authority();
        var account = CurrentChannelAccount();
        ExecuteTransactionRequest? committed = null;
        var sdk = CreateEnrollmentCreateSdk(authority, CourseRow(course), ContactRow(), account,
            transaction => committed = transaction, savedEnrollment, fee, storedLesson);
        var outer = Lease(sdk.Object);
        var channel = Lease(sdk.Object);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.SetupSequence(value => value.Acquire(It.IsAny<CancellationToken>()))
            .Returns(outer.Object).Returns(channel.Object);
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var store = new D365CourseEnrollmentStore(manager.Object, channels,
            new Mock<IChurchClock>(MockBehavior.Strict).Object);
        var snapshot = new CourseEnrollmentSnapshot(course, "77", 3, null);

        var result = await store.TryCreateAsync(snapshot, candidate,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), CancellationToken.None);

        Assert.Equal(candidate, result);
        Assert.NotNull(committed);
        Assert.False(committed.ReturnResponses);
        Assert.Equal(6, committed.Requests.Count);
        var seat = Assert.IsType<UpdateRequest>(committed.Requests[0]);
        Assert.Equal("77", seat.Target.RowVersion);
        Assert.Equal(4, seat.Target.GetAttributeValue<int>("new_reservedcount"));
        Assert.Collection(committed.Requests.Skip(1),
            request => Assert.IsType<CreateRequest>(request),
            request => Assert.IsType<CreateRequest>(request),
            request => Assert.IsType<CreateRequest>(request),
            request => Assert.IsType<CreateRequest>(request),
            request => Assert.IsType<CreateRequest>(request));
        outer.Verify(value => value.Dispose(), Times.Once);
        channel.Verify(value => value.Dispose(), Times.Once);
        outer.Verify(value => value.MarkFaulted(), Times.Never);
        channel.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>兩個獨立呼叫同時使用同一 authority 版本競爭最後席次，只能有一個完整交易勝者。</summary>
    [Fact]
    public async Task TryCreateAsync_TwoConcurrentHostsCompeteForLastSeat_OnlyOneTransactionCommits()
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_requiresapproval"] = false;
        var account = CurrentChannelAccount();
        var sync = new object();
        var leases = new ConcurrentBag<Mock<IClientLease>>();
        using var atTransaction = new CountdownEvent(2);
        using var releaseTransactions = new ManualResetEventSlim();
        Entity? savedEnrollment = null;
        Entity? savedFee = null;
        Entity? savedStoredLesson = null;
        var winner = 0;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            if (request is RetrieveRequest retrieve)
            {
                if (retrieve.Target.LogicalName == "new_gs2courseauthority") return Readback(authority);
                if (retrieve.Target.LogicalName == "new_gs2courseenrollment")
                {
                    lock (sync)
                    {
                        return savedEnrollment is null
                            ? throw MissingAlternateKeyFault()
                            : Readback(savedEnrollment);
                    }
                }
                if (retrieve.Target.LogicalName == "new_gs2studentauthority") throw MissingAlternateKeyFault();
                throw new InvalidOperationException("Unexpected concurrent-create alternate key.");
            }
            if (request is ExecuteTransactionRequest transaction)
            {
                atTransaction.Signal();
                if (!releaseTransactions.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The concurrent test did not release both transactions.");
                if (Interlocked.CompareExchange(ref winner, 1, 0) != 0)
                    throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                    {
                        FaultedRequestIndex = 0,
                        ErrorCode = unchecked((int)0x80060882)
                    });

                var seat = Assert.IsType<UpdateRequest>(transaction.Requests[0]).Target;
                Assert.Equal("77", seat.RowVersion);
                Assert.Equal(4, seat.GetAttributeValue<int>("new_reservedcount"));
                var createdStoredLesson = Assert.IsType<CreateRequest>(transaction.Requests[3]).Target;
                var createdFee = Assert.IsType<CreateRequest>(transaction.Requests[4]).Target;
                var createdEnrollment = Assert.IsType<CreateRequest>(transaction.Requests[5]).Target;
                lock (sync)
                {
                    authority.RowVersion = "78";
                    authority["new_reservedcount"] = 4;
                    createdStoredLesson.RowVersion = "1";
                    createdFee.RowVersion = "1";
                    createdEnrollment.RowVersion = "1";
                    savedStoredLesson = createdStoredLesson;
                    savedFee = createdFee;
                    savedEnrollment = createdEnrollment;
                }
                return new ExecuteTransactionResponse();
            }
            throw new InvalidOperationException("Unexpected SDK request during concurrent enrollment.");
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("account", query.EntityName);
            return new EntityCollection([account]);
        });
        sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string table, Guid id, ColumnSet _) =>
            {
                lock (sync)
                {
                    return table switch
                    {
                        "contact" when id == ContactId => ContactRow(),
                        "new_gs2courseauthority" when id == AuthorityId => authority,
                        "new_disciple_lessons" when id == CourseId => CourseRow(course),
                        "new_stor_lessons" when savedStoredLesson?.Id == id => savedStoredLesson,
                        "new_fee" when savedFee?.Id == id => savedFee,
                        _ => throw new InvalidOperationException("Unexpected concurrent-create row read.")
                    };
                }
            });
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            var lease = Lease(sdk.Object);
            leases.Add(lease);
            return lease.Object;
        });
        var channels = new MenuJobChannelAuthority(manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"),
            new LiffOptions("12345", "1234", ""));
        var store = new D365CourseEnrollmentStore(manager.Object, channels,
            new Mock<IChurchClock>(MockBehavior.Strict).Object);
        var snapshot = new CourseEnrollmentSnapshot(course, "77", 3, null);
        var utcNow = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
        var attempts = new[]
        {
            Task.Run(() => store.TryCreateAsync(snapshot, candidate, utcNow, CancellationToken.None)),
            Task.Run(() => store.TryCreateAsync(snapshot, candidate, utcNow, CancellationToken.None))
        };

        var bothReachedTransaction = atTransaction.Wait(TimeSpan.FromSeconds(10));
        releaseTransactions.Set();
        CourseEnrollment?[] results;
        try
        {
            results = await Task.WhenAll(attempts);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"Concurrent enrollment readback was inconsistent. " +
                $"Original={candidate.Id:N}/{candidate.Status}/{candidate.FeeId}/{candidate.OrderNumber}; " +
                $"Saved={savedEnrollment?.Id:N}/{savedEnrollment?.GetAttributeValue<OptionSetValue>("new_enrollmentstatus")?.Value}/" +
                $"{savedEnrollment?.GetAttributeValue<EntityReference>("new_feeid")?.Id}/{savedEnrollment?.GetAttributeValue<string>("new_orderno")}; " +
                $"tenant={savedEnrollment?.GetAttributeValue<EntityReference>("new_tenantid")?.Id}; " +
                $"contact={savedEnrollment?.GetAttributeValue<EntityReference>("new_contactid")?.Id}; " +
                $"courseAuthority={savedEnrollment?.GetAttributeValue<EntityReference>("new_courseauthorityid")?.Id}.", exception);
        }

        Assert.True(bothReachedTransaction, "Both transactions must reach the same original RowVersion.");
        Assert.Single(results.Where(result => result is not null));
        Assert.Single(results.Where(result => result is null));
        Assert.Equal(1, winner);
        Assert.Equal("78", authority.RowVersion);
        Assert.Equal(4, authority.GetAttributeValue<int>("new_reservedcount"));
        Assert.Equal(4, leases.Count);
        foreach (var lease in leases)
        {
            lease.Verify(value => value.Dispose(), Times.Once);
            lease.Verify(value => value.MarkFaulted(), Times.Never);
        }
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Exactly(4));
    }

    /// <summary>取消未送銀行原案時以相同交易 CAS 回補一席，且原 enrollment 保留取消終態。</summary>
    [Fact]
    public void BuildPaymentUpdateTransaction_CancelNotSubmitted_ReturnsSeatAtomically()
    {
        var (enrollment, authority, fee, expected) = PaymentRows(CoursePaymentStage.NotSubmitted);

        var transaction = D365CourseEnrollmentStore.BuildPaymentUpdateTransaction(enrollment, authority, fee,
            expected, CoursePaymentStage.Cancelled, CourseEnrollmentStatus.Cancelled, true, null,
            new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero), out var enrollmentIndex,
            out var feeIndex, out var authorityIndex);

        Assert.Equal(2, transaction.Requests.Count);
        var enrollmentUpdate = Assert.IsType<UpdateRequest>(transaction.Requests[enrollmentIndex]);
        Assert.Equal(100000004, enrollmentUpdate.Target.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        Assert.Equal(100000004, enrollmentUpdate.Target.GetAttributeValue<OptionSetValue>("new_enrollmentstatus")?.Value);
        var authorityUpdate = Assert.IsType<UpdateRequest>(transaction.Requests[authorityIndex]);
        Assert.Equal("77", authorityUpdate.Target.RowVersion);
        Assert.Equal(2, authorityUpdate.Target.GetAttributeValue<int>("new_reservedcount"));
        Assert.Equal(-1, feeIndex);
    }

    /// <summary>建立付費原案 CAS 測試列，列版本和原鍵均為固定純值且不連接外部系統。</summary>
    private static (Entity Enrollment, Entity Authority, Entity Fee, CoursePaymentSnapshot Expected) PaymentRows(
        CoursePaymentStage stage)
    {
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var course = Course(fee: 350, approval: false);
        var candidate = Enrollment(scope, course);
        var enrollment = new Entity("new_gs2courseenrollment", candidate.Id)
        {
            RowVersion = "9",
            ["new_courseauthorityid"] = new EntityReference("new_gs2courseauthority", AuthorityId),
            ["new_storlessonid"] = new EntityReference("new_stor_lessons", StoredLessonId)
        };
        var authority = Authority();
        authority.RowVersion = "77";
        authority["new_courseid"] = CourseId.ToString("D");
        var fee = new Entity("new_fee", candidate.FeeId!.Value)
        {
            RowVersion = "5",
            ["new_contact_new_fee"] = new EntityReference("contact", ContactId),
            ["new_disciple_lessons_new_fee"] = new EntityReference("new_disciple_lessons", CourseId),
            ["new_stor_lessons_new_fee"] = new EntityReference("new_stor_lessons", StoredLessonId),
            ["new_merchantorderno"] = candidate.OrderNumber,
            ["new_fee_shoud_pay"] = new Microsoft.Xrm.Sdk.Money(350)
        };
        var expected = new CoursePaymentSnapshot(candidate, $"9|77|5", stage,
            new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), false);
        return (enrollment, authority, fee, expected);
    }

    /// <summary>合成原 enrollment row 使用已固定主鍵、付款狀態及資料列版本。</summary>
    private static Entity PaymentEnrollment(CourseEnrollment enrollment, Guid feeId, Guid? storedLessonId = null) =>
        new("new_gs2courseenrollment", enrollment.Id)
        {
            RowVersion = "9",
            ["new_tenantid"] = new EntityReference("account", enrollment.Member.ChurchId),
            ["new_contactid"] = new EntityReference("contact", enrollment.Member.ContactId),
            ["new_courseauthorityid"] = new EntityReference("new_gs2courseauthority", AuthorityId),
            ["new_storlessonid"] = new EntityReference("new_stor_lessons", storedLessonId ?? StoredLessonId),
            ["new_feeid"] = new EntityReference("new_fee", feeId),
            ["new_enrollmentstatus"] = new OptionSetValue(100000000),
            ["new_paymentstage"] = new OptionSetValue(100000001),
            ["new_orderno"] = enrollment.OrderNumber,
            ["new_feetwd"] = enrollment.FeeTwd,
            ["new_dueat"] = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Unspecified),
            ["new_dedupekey"] = DedupeKeyForTests(enrollment.Member, enrollment.CourseId)
        };

    /// <summary>以相同伺服器主鍵格式重現同教會、Contact 與課程的報名 Alternate Key。</summary>
    private static string DedupeKeyForTests(CourseMemberScope member, Guid courseId) =>
        $"{member.ChurchId:N}:{member.ContactId:N}:{courseId:N}";

    /// <summary>建構只含收費關聯及目前付款欄位的合成 fee 列。</summary>
    private static Entity Fee(CourseEnrollment enrollment, Guid? storedLessonId = null) => new("new_fee", enrollment.FeeId!.Value)
    {
        RowVersion = "5",
        ["new_contact_new_fee"] = new EntityReference("contact", enrollment.Member.ContactId),
        ["new_disciple_lessons_new_fee"] = new EntityReference("new_disciple_lessons", enrollment.CourseId),
        ["new_stor_lessons_new_fee"] = new EntityReference("new_stor_lessons", storedLessonId ?? StoredLessonId),
        ["new_merchantorderno"] = enrollment.OrderNumber,
        ["new_fee_shoud_pay"] = new Microsoft.Xrm.Sdk.Money(enrollment.FeeTwd)
    };

    /// <summary>建構已發布課程的 Dataverse 形狀，日期欄位符合 UserLocal SDK Unspecified 傳輸。</summary>
    private static Entity CourseRow(CourseDefinition course) => new("new_disciple_lessons", course.Id)
    {
        ["new_name"] = course.Name,
        ["new_capacity"] = course.Capacity,
        ["new_feeamount"] = course.FeeTwd,
        ["new_enrollstart"] = DateTime.SpecifyKind(course.EnrollFromUtc.UtcDateTime, DateTimeKind.Unspecified),
        ["new_enrollend"] = DateTime.SpecifyKind(course.EnrollUntilUtc.UtcDateTime, DateTimeKind.Unspecified),
        ["new_coursestatus"] = new OptionSetValue(100000001),
        ["new_require_sign_or_not"] = course.RequiresApproval,
        ["new_display_list_or_not"] = true,
        ["new_contact_new_disciple_lessons"] = new EntityReference("contact", ContactId)
    };

    /// <summary>建構同一教會、會員、課程與學員卡的既有 stored lesson 關聯。</summary>
    private static Entity StoredLesson(CourseEnrollment enrollment, Guid id) => new("new_stor_lessons", id)
    {
        ["new_contact_new_stor_lessons"] = new EntityReference("contact", enrollment.Member.ContactId),
        ["new_account_new_stor_lessons"] = new EntityReference("account", enrollment.Member.ChurchId),
        ["new_new_disciple_lessons_new_stor_les"] = new EntityReference("new_disciple_lessons", enrollment.CourseId),
        ["new_roll_card_new_stor_lessons"] = new EntityReference("new_roll_card", Guid.Parse("99999999-9999-4999-8999-999999999999"))
    };

    /// <summary>建構 F3 當前配發 Account 投影，包含正反租戶及 Channel 關聯。</summary>
    private static Entity CurrentChannelAccount()
    {
        var slotId = Guid.Parse("88888888-8888-4888-8888-888888888888");
        return new Entity("account", ChurchId)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_channelslot"] = new EntityReference("new_channelslot", slotId),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slotId),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", ChurchId)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", ChannelId)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", ChannelId),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "1234"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue((int)DirectoryChannelStatus.Operating))
        };
    }

    /// <summary>依本案固定資料列回應合成 SDK 呼叫，拒絕任何未列入的查詢或資料表操作。</summary>
    private static Mock<IOrganizationService> CreatePaymentSdk(string order, Entity fee,
        Entity authority, Entity course, Entity contact, Entity storedLesson, Entity channelAccount,
        bool providerEvidenceFieldsPublished, Action<ExecuteTransactionRequest>? onTransaction = null,
        params Entity[] enrollmentRows)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            if (request is RetrieveEntityRequest metadataRequest)
            {
                Assert.Equal("new_gs2courseenrollment", metadataRequest.LogicalName);
                AttributeMetadata[] fields = providerEvidenceFieldsPublished
                    ? [OptionalTextField("new_providerstatus", 64), OptionalTextField("new_providercode", 64),
                        OptionalTextField("new_providermessage", 400)]
                    : [];
                var metadata = new EntityMetadata { LogicalName = "new_gs2courseenrollment" };
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(metadata, fields);
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
            }
            if (request is ExecuteTransactionRequest transaction)
            {
                onTransaction?.Invoke(transaction);
                return new ExecuteTransactionResponse();
            }
            var retrieve = Assert.IsType<RetrieveRequest>(request);
            Assert.Equal("new_fee", retrieve.Target.LogicalName);
            Assert.Equal(order, retrieve.Target.KeyAttributes["new_merchantorderno"]);
            var response = new RetrieveResponse();
            response.Results["Entity"] = fee;
            return response;
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            return query.EntityName switch
            {
                "new_gs2courseenrollment" => new EntityCollection(enrollmentRows),
                "account" => new EntityCollection([channelAccount]),
                _ => throw new InvalidOperationException("Unexpected synthetic query table.")
            };
        });
        sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string table, Guid id, ColumnSet _) =>
            {
                if (table == "new_gs2courseenrollment")
                    return enrollmentRows.Single(row => row.Id == id);
                return table switch
                {
                    "contact" when id == ContactId => contact,
                    "new_gs2courseauthority" when id == AuthorityId => authority,
                    "new_disciple_lessons" when id == CourseId => course,
                    "new_stor_lessons" when id == StoredLessonId => storedLesson,
                    "new_fee" when id == fee.Id => fee,
                    _ => throw new InvalidOperationException("Unexpected synthetic row read.")
                };
            });
        return sdk;
    }

    /// <summary>建立具精確容量及選填 RequiredLevel 的付款診斷欄 metadata。</summary>
    private static StringAttributeMetadata OptionalTextField(string logicalName, int maximum)
    {
        var field = new StringAttributeMetadata { LogicalName = logicalName, MaxLength = maximum };
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.RequiredLevel))!.SetValue(field,
            new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None));
        return field;
    }

    /// <summary>重播只允許讀回既有 authority、enrollment 與關聯，不接受任何新交易執行。</summary>
    private static Mock<IOrganizationService> CreateEnrollmentReplaySdk(CourseDefinition course, Entity enrollment,
        Entity authority, Entity fee, Entity storedLesson, Entity channelAccount)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            var retrieve = Assert.IsType<RetrieveRequest>(request);
            var entity = retrieve.Target.LogicalName switch
            {
                "new_gs2courseauthority" => authority,
                "new_gs2courseenrollment" => enrollment,
                _ => throw new InvalidOperationException("Unexpected alternate-key read in enrollment replay.")
            };
            var response = new RetrieveResponse();
            response.Results["Entity"] = entity;
            return response;
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("account", query.EntityName);
            return new EntityCollection([channelAccount]);
        });
        sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string table, Guid id, ColumnSet _) => table switch
            {
                "contact" when id == ContactId => ContactRow(),
                "new_disciple_lessons" when id == course.Id => CourseRow(course),
                "new_stor_lessons" when id == storedLesson.Id => storedLesson,
                "new_fee" when id == fee.Id => fee,
                _ => throw new InvalidOperationException("Unexpected synthetic enrollment replay row read.")
            });
        return sdk;
    }

    /// <summary>重現首次報名的原子建立流程，並注入首筆 authority RowVersion 衝突。</summary>
    private static Mock<IOrganizationService> CreateEnrollmentCreateSdk(Entity authority, Entity course,
        Entity contact, Entity channelAccount, Action<ExecuteTransactionRequest> onTransaction,
        Entity? savedEnrollment = null, Entity? feeForReadback = null, Entity? storedLessonForReadback = null)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var enrollmentKeyReads = 0;
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            if (request is ExecuteTransactionRequest transaction)
            {
                onTransaction(transaction);
                return new ExecuteTransactionResponse();
            }

            var retrieve = Assert.IsType<RetrieveRequest>(request);
            if (retrieve.Target.LogicalName == "new_gs2courseauthority")
            {
                var response = new RetrieveResponse();
                response.Results["Entity"] = authority;
                return response;
            }
            if (retrieve.Target.LogicalName == "new_gs2courseenrollment")
            {
                enrollmentKeyReads++;
                if (savedEnrollment is not null && enrollmentKeyReads > 1)
                {
                    var response = new RetrieveResponse();
                    response.Results["Entity"] = savedEnrollment;
                    return response;
                }
                throw MissingAlternateKeyFault();
            }
            if (retrieve.Target.LogicalName == "new_gs2studentauthority")
                throw MissingAlternateKeyFault();
            throw new InvalidOperationException("Unexpected alternate-key lookup during course enrollment create.");
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("account", query.EntityName);
            return new EntityCollection([channelAccount]);
        });
        sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string table, Guid id, ColumnSet _) => table switch
            {
                "contact" when id == ContactId => contact,
                "new_gs2courseauthority" when id == authority.Id => authority,
                "new_disciple_lessons" when id == CourseId => course,
                "new_stor_lessons" when storedLessonForReadback is not null && id == storedLessonForReadback.Id => storedLessonForReadback,
                "new_fee" when feeForReadback is not null && id == feeForReadback.Id => feeForReadback,
                _ => throw new InvalidOperationException("Unexpected row read during course enrollment create.")
            });
        return sdk;
    }

    /// <summary>表示已不存在 alternate key 的 SDK fault，供讀回路徑確認僅此代碼可繼續建立。</summary>
    private static FaultException<OrganizationServiceFault> MissingAlternateKeyFault() =>
        new(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060891) });

    /// <summary>建立服務取回替代鍵列時使用的 SDK RetrieveResponse。</summary>
    private static RetrieveResponse Readback(Entity entity)
    {
        var response = new RetrieveResponse();
        response.Results["Entity"] = entity;
        return response;
    }

    /// <summary>兩次 Acquire 各自建立 owner，確保 F3 重驗及資料讀取不共用可重入 lease。</summary>
    private static Mock<IClientLease> Lease(IOrganizationService sdk)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        return lease;
    }

    /// <summary>回傳固定 goodshepherd20 組織的完整 WhoAmI 回應。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
            ["UserId"] = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ["BusinessUnitId"] = Guid.Parse("22222222-2222-4222-8222-222222222222")
        }
    };

    /// <summary>Contact 的正式 parentcustomerid 指回同一核定測試教會。</summary>
    private static Entity ContactRow() => new("contact", ContactId)
    {
        ["parentcustomerid"] = new EntityReference("account", ChurchId)
    };

    /// <summary>固定 authority fixture 使用有效 RowVersion 與剩餘席次，便於精確檢查 CAS 更新。</summary>
    private static Entity Authority() => new("new_gs2courseauthority", AuthorityId)
    {
        ["new_tenantid"] = new EntityReference("account", ChurchId),
        ["new_coursetype"] = new OptionSetValue(100000000),
        ["new_courseid"] = CourseId.ToString("D"),
        ["new_capacity"] = 5,
        ["new_reservedcount"] = 3,
        ["new_scopekey"] = $"{ChurchId:N}:{CourseId:N}",
        ["versionnumber"] = 77L
    };

    /// <summary>建立含已核定三態及 UTC 報名期間的純課程值。</summary>
    private static CourseDefinition Course(int fee, bool approval) => new(CourseId, ChurchId, "受控課程", 5, fee,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), CourseStatus.Published, approval);

    /// <summary>重現 Core 以同一教會、Contact 與課程主鍵產生的穩定報名與 fee ID。</summary>
    private static CourseEnrollment Enrollment(CourseMemberScope scope, CourseDefinition course)
    {
        var enrollmentId = DeterministicGuid.Create("GoodShepherd.G2-5.Enrollment.v1", ChurchId, ContactId, CourseId);
        Guid? feeId = course.FeeTwd > 0
            ? DeterministicGuid.Create("GoodShepherd.G2-5.Fee.v1", ChurchId, ContactId, CourseId)
            : null;
        return new CourseEnrollment(enrollmentId, scope, CourseId,
            feeId.HasValue ? CourseEnrollmentStatus.Unpaid :
                course.RequiresApproval ? CourseEnrollmentStatus.AwaitingApproval : CourseEnrollmentStatus.Enrolled,
            course.FeeTwd, feeId, feeId?.ToString("N"));
    }
}
