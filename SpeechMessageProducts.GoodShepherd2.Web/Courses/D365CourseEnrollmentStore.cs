/*
檔案整體說明
目的與定位：G2-5 課程報名及付款 Dataverse adapter，實作 ICourseEnrollmentStore、ICoursePaymentStore 與 ICourseExpiryScopeReader，
讓固定教會的最後席次、學員卡、課程列、收費單、報名、原單查詢與付款轉態由單一權威資料層處理。
主要流程：每次以短期 lease 核對 goodshepherd20、F3 當前 Channel、會員 Contact 的 parentcustomerid、課程 authority 與已發布課程；
先依教會＋Contact＋課程讀回原報名。首次建立以 authority RowVersion CAS 更新席次，並在同一 ExecuteTransactionRequest 建立所需學員卡權威映射、new_stor_lessons、
付費 new_fee 及 CR-A-013 enrollment 列。交易成功後依原 dedupekey 讀回並逐欄核對。付款期限採課程報名截止 UTC，未知付款不由本檔判成成功或拒絕。
付款更新以 enrollment、fee 與必要時的課程 authority RowVersion 組成同一 ExecuteTransactionRequest。成功付款需符合銀行明示 TWD、金額與原訂單；拒絕需已驗簽原單及已知拒絕碼；未知只更新原案診斷；到期取消只回補尚未送銀行的原席次。
使用邊界與維護：呼叫端 scope 必須來自 F6/F3；本檔再次驗證固定測試組織、教會、Contact、課程與 Channel。CR-A-013 的課程／報名／學籍實體與四把 Active key 已由線 C Published 讀回；付款診斷欄 CR-A-018 尚未讀回，狀態更新會先驗精確 String 長度及選填 RequiredLevel，缺欄即在交易前拒絕。使用既有 `new_roll_card`、`new_stor_lessons`、`new_fee` 欄位，不猜未發布的學期 Choice。
失敗處理與資源生命週期：每一同步操作由單一 lease helper 擁有並完整等待後釋放；明確 authority／enrollment／fee RowVersion 衝突回 null，由 Core 有界重新讀取，未知提交保留原例外並須沿同一 dedupekey 或原訂單恢復。
學生卡以教會＋Contact 穩定鍵唯一；只在精確 student-authority duplicate fault 後讀回勝者並最多重組一次原交易。任一其他 duplicate、欄位不符或讀回矛盾皆 fail closed。
測試方式：Strict SDK 合成測試核對 query scope、交易請求、唯一鍵競爭、完整讀回及 lease 清理；離線測試不代表 goodshepherd20 實機資料或 LiveGS2。
*/
using System;
using System.Globalization;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>以同一筆課程 authority RowVersion 原子控制席次，並保存正式課程報名及收費意圖。</summary>
internal sealed class D365CourseEnrollmentStore(IDataverseConnectionManager manager, MenuJobChannelAuthority channels,
    SpeechMessage.Localization.IChurchClock clock) : ICourseEnrollmentStore, ICourseExpiryScopeReader, ICoursePaymentStore
{
    private const string AuthorityTable = "new_gs2courseauthority";
    private const string EnrollmentTable = "new_gs2courseenrollment";
    private const string StudentAuthorityTable = "new_gs2studentauthority";
    private const string CourseTable = "new_disciple_lessons";
    private const string StorTable = "new_stor_lessons";
    private const string RollCardTable = "new_roll_card";
    private const string FeeTable = "new_fee";
    private const string AccountTable = "account";
    private const string ContactTable = "contact";
    private const string ScopeKeyField = "new_scopekey";
    private const string DedupeKeyField = "new_dedupekey";
    private const string StudentKeyField = "new_studentkey";
    private const int VersionConflict = unchecked((int)0x80060882);
    private const int MissingKey = unchecked((int)0x80060891);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);

    /// <summary>依目前已核身會員與原報名主鍵重讀付款權威，不跨請求保留付款快照。</summary>
    public Task<CoursePaymentSnapshot?> ReadForMemberAsync(CourseMemberScope member, Guid enrollmentId,
        CancellationToken ct)
    {
        ValidateScope(member);
        if (enrollmentId == Guid.Empty) throw new ArgumentException("An enrollment identity is required.", nameof(enrollmentId));
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireCurrentChannel(member, ct);
                var row = ReadEnrollmentById(service, enrollmentId);
                return row is null ? null : ProjectPayment(service, row, member);
            }, ct));
    }

    /// <summary>以唯一原商戶單查詢付款列，重驗其教會、Contact、課程及目前 F3 Channel。</summary>
    public Task<CoursePaymentSnapshot?> ReadForOrderAsync(string order, CancellationToken ct)
    {
        if (!Guid.TryParseExact(order, "N", out var orderId) || orderId == Guid.Empty || order != orderId.ToString("N"))
            throw new ArgumentException("A canonical course merchant order is required.", nameof(order));
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                ct.ThrowIfCancellationRequested();
                var fee = ReadByKey(service, FeeTable,
                    new KeyAttributeCollection { ["new_merchantorderno"] = order }, FeeColumns());
                if (fee is null) return null;
                if (fee.LogicalName != FeeTable || fee.Id == Guid.Empty ||
                    fee.GetAttributeValue<string>("new_merchantorderno") != order)
                    throw new InvalidOperationException("The course merchant-order key returned an inconsistent fee row.");

                var rows = service.RetrieveMultiple(BuildEnrollmentByFeeQuery(fee.Id)).Entities;
                if (rows.Count > 1)
                    throw new InvalidOperationException("The course merchant order is not unique.");
                if (rows.Count == 0) return null;

                var row = rows[0];
                if (row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: AccountTable } tenant || tenant.Id == Guid.Empty ||
                    row.GetAttributeValue<EntityReference>("new_contactid") is not
                    { LogicalName: ContactTable } contact || contact.Id == Guid.Empty)
                    throw new InvalidOperationException("The saved course order has no valid member scope.");
                if (row.GetAttributeValue<EntityReference>("new_feeid") is not
                    { LogicalName: FeeTable } enrollmentFee || enrollmentFee.Id != fee.Id ||
                    row.GetAttributeValue<string>("new_orderno") != order)
                    throw new InvalidOperationException("The course enrollment does not reference the original fee order.");
                var job = new JobScope(GoodShepherd2Product.Name,
                    D365TenantApplicationAccountLookup.TestOrganizationId, tenant.Id);
                var channel = channels.ResolveCurrent(job, ct);
                if (channel is null || channel.Value.Id == Guid.Empty) return null;
                return ProjectPayment(service, row, new CourseMemberScope(tenant.Id, channel.Value.Id, contact.Id));
            }, ct));
    }

    /// <summary>以原三列版本做付款 CAS，成功、拒絕、未知或取消都在一筆 Dataverse 交易內提交。</summary>
    public Task<CoursePaymentSnapshot?> TryUpdateAsync(CoursePaymentSnapshot expected, CoursePaymentStage stage,
        CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct, CoursePaymentEvidence? evidence = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ValidateScope(expected.Enrollment.Member);
        ValidatePaymentTransition(expected, stage, status, returnSeat, evidence);
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                ct.ThrowIfCancellationRequested();
                var member = expected.Enrollment.Member;
                RequireCurrentChannel(member, ct);
                if (stage != CoursePaymentStage.Cancelled)
                    RequirePublishedProviderEvidenceFields(service);
                var enrollment = ReadEnrollmentById(service, expected.Enrollment.Id);
                if (enrollment is null) return null;
                var current = ProjectPayment(service, enrollment, member);
                if (current != expected) return null;
                var authorityReference = RequireAuthority(enrollment);
                var authority = service.Retrieve(AuthorityTable, authorityReference.Id,
                    new ColumnSet("new_tenantid", "new_courseid", "new_capacity", "new_reservedcount",
                        "new_requiresapproval", "versionnumber"));
                var fee = expected.Enrollment.FeeId is { } feeId
                    ? service.Retrieve(FeeTable, feeId, FeeColumns())
                    : null;
                var versions = expected.Version.Split('|');
                if (versions.Length != 3 || RowVersion(enrollment) != versions[0] ||
                    RowVersion(authority) != versions[1] || fee is null || RowVersion(fee) != versions[2])
                    return null;
                var transaction = BuildPaymentUpdateTransaction(enrollment, authority, fee, expected,
                    stage, status, returnSeat, evidence, clock.UtcNow, out var enrollmentIndex,
                    out var feeIndex, out var authorityIndex);
                try
                {
                    if (service.Execute(transaction) is not ExecuteTransactionResponse)
                        throw new InvalidOperationException("The course payment transaction returned an invalid response.");
                }
                catch (FaultException<OrganizationServiceFault> exception) when
                    (IsVersionConflict(exception, enrollmentIndex) ||
                     feeIndex >= 0 && IsVersionConflict(exception, feeIndex) ||
                     authorityIndex >= 0 && IsVersionConflict(exception, authorityIndex))
                {
                    return null;
                }

                var saved = ReadEnrollmentById(service, expected.Enrollment.Id);
                if (saved is null) throw new InvalidOperationException("The updated course payment row was not readable.");
                var confirmed = ProjectPayment(service, saved, member);
                if (confirmed.Stage != stage || confirmed.Enrollment.Status != status ||
                    confirmed.Version == expected.Version)
                    throw new InvalidOperationException("The course payment readback did not match the committed state.");
                return confirmed;
            }, ct));
    }

    /// <summary>依已驗會員、正式課程與教會 authority 讀取席次版本及同一 Contact 的原報名。</summary>
    public Task<CourseEnrollmentSnapshot?> ReadAsync(CourseMemberScope member, Guid courseId, CancellationToken ct)
    {
        ValidateScope(member);
        if (courseId == Guid.Empty) throw new ArgumentException("A course identity is required.", nameof(courseId));
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service => ReadEnrollmentSnapshot(service, member, courseId, ct), ct));
    }

    /// <summary>以正式課程與教會席次原版本，原子新增唯一學員卡、課程列、付款單及報名列。</summary>
    public Task<CourseEnrollment?> TryCreateAsync(CourseEnrollmentSnapshot snapshot, CourseEnrollment candidate,
        DateTimeOffset utcNow, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(candidate);
        ValidateScope(candidate.Member);
        if (utcNow.Offset != TimeSpan.Zero || snapshot.Course.Id != candidate.CourseId ||
            snapshot.Course.ChurchId != candidate.Member.ChurchId || string.IsNullOrWhiteSpace(snapshot.Version) ||
            !CandidateMatches(snapshot.Course, candidate))
            throw new ArgumentException("The course enrollment transaction input is inconsistent.", nameof(candidate));

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service => CreateEnrollment(service, snapshot, candidate, utcNow, ct), ct));
    }

    /// <summary>F4 依原教會及報名主鍵重驗報名與目前 Channel，無權或已撤銷的 scope 不回傳。</summary>
    public Task<CourseMemberScope?> ReadAsync(Guid churchId, Guid enrollmentId, CancellationToken ct)
    {
        if (churchId == Guid.Empty || enrollmentId == Guid.Empty)
            throw new ArgumentException("The course expiry scope is incomplete.");
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service =>
            {
                var row = ReadEnrollmentById(service, enrollmentId);
                if (row is null) return null;
                if (row.GetAttributeValue<EntityReference>("new_tenantid") is not
                        { LogicalName: AccountTable } tenant || tenant.Id != churchId ||
                    row.GetAttributeValue<EntityReference>("new_contactid") is not
                        { LogicalName: ContactTable } contact || contact.Id == Guid.Empty)
                    return null;
                var job = new JobScope(GoodShepherd2Product.Name,
                    D365TenantApplicationAccountLookup.TestOrganizationId, churchId);
                if (channels.ResolveCurrent(job, ct) is not { } channel || channel.Id == Guid.Empty)
                    return null;
                var member = new CourseMemberScope(churchId, channel.Id, contact.Id);
                RequireContactChurch(service, member);
                var authorityReference = row.GetAttributeValue<EntityReference>("new_courseauthorityid");
                if (authorityReference is not { LogicalName: AuthorityTable }) return null;
                var authority = service.Retrieve(AuthorityTable, authorityReference.Id,
                    new ColumnSet("new_tenantid", "new_courseid", "new_capacity", "new_reservedcount",
                        "new_requiresapproval", "versionnumber"));
                var payment = ProjectPayment(service, row, member, authority);
                return payment.Enrollment.Status == CourseEnrollmentStatus.Cancelled ? null : member;
            }, ct));
    }

    /// <summary>組裝原報名、收費單與席次 authority 的版本條件交易，供正式 adapter 與離線測試共用。</summary>
    internal static ExecuteTransactionRequest BuildPaymentUpdateTransaction(Entity enrollment, Entity authority,
        Entity? fee, CoursePaymentSnapshot expected, CoursePaymentStage stage, CourseEnrollmentStatus status,
        bool returnSeat, CoursePaymentEvidence? evidence, DateTimeOffset utcNow, out int enrollmentIndex,
        out int feeIndex, out int authorityIndex)
    {
        ValidatePaymentTransition(expected, stage, status, returnSeat, evidence);
        ValidateProviderEvidence(evidence);
        if (utcNow.Offset != TimeSpan.Zero || enrollment.Id != expected.Enrollment.Id ||
            authority.Id != RequireAuthority(enrollment).Id || fee?.Id != expected.Enrollment.FeeId ||
            authority.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: AccountTable } authorityTenant || authorityTenant.Id != expected.Enrollment.Member.ChurchId ||
            !Guid.TryParseExact(authority.GetAttributeValue<string>("new_courseid"), "D", out var courseId) ||
            courseId != expected.Enrollment.CourseId)
            throw new ArgumentException("The course payment transaction rows do not match the original intent.");
        if (enrollment.GetAttributeValue<EntityReference>("new_storlessonid") is not
            { LogicalName: StorTable } storedLesson || storedLesson.Id == Guid.Empty)
            throw new InvalidOperationException("The course payment enrollment has no original stored lesson.");
        VerifyFee(fee!, expected.Enrollment, storedLesson.Id, courseId);
        var versions = expected.Version.Split('|');
        if (versions.Length != 3 || RowVersion(enrollment) != versions[0] ||
            RowVersion(authority) != versions[1] || fee is null || RowVersion(fee) != versions[2])
            throw new InvalidOperationException("The course payment transaction rows changed after the original read.");

        var requests = new OrganizationRequestCollection();
        var enrollmentUpdate = new Entity(EnrollmentTable, enrollment.Id)
        {
            RowVersion = versions[0]
        };
        enrollmentUpdate["new_enrollmentstatus"] = new OptionSetValue(WriteEnrollmentStatus(status));
        enrollmentUpdate["new_paymentstage"] = new OptionSetValue(WritePaymentStage(stage));
        if (evidence is not null)
        {
            enrollmentUpdate["new_providerstatus"] = evidence.ProviderStatus;
            enrollmentUpdate["new_providercode"] = evidence.ProviderCode;
            enrollmentUpdate["new_providermessage"] = evidence.ProviderMessage;
        }
        enrollmentIndex = requests.Count;
        requests.Add(new UpdateRequest
        {
            Target = enrollmentUpdate,
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });

        feeIndex = -1;
        if (stage == CoursePaymentStage.Confirmed)
        {
            var feeUpdate = new Entity(FeeTable, fee!.Id) { RowVersion = versions[2] };
            feeUpdate["new_fee_really_paid"] = new Microsoft.Xrm.Sdk.Money(expected.Enrollment.FeeTwd);
            feeUpdate["new_pay_date"] = utcNow.UtcDateTime;
            feeIndex = requests.Count;
            requests.Add(new UpdateRequest
            {
                Target = feeUpdate,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        authorityIndex = -1;
        if (returnSeat)
        {
            if (!authority.TryGetAttributeValue<int>("new_reservedcount", out var reserved) || reserved <= 0)
                throw new InvalidOperationException("The course authority has no reserved seat to return.");
            var authorityUpdate = new Entity(AuthorityTable, authority.Id) { RowVersion = versions[1] };
            authorityUpdate["new_reservedcount"] = reserved - 1;
            authorityIndex = requests.Count;
            requests.Add(new UpdateRequest
            {
                Target = authorityUpdate,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        return new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
    }

    /// <summary>以唯一收費單主鍵反查報名，最多讀兩列以偵測並拒絕非唯一關聯。</summary>
    internal static QueryExpression BuildEnrollmentByFeeQuery(Guid feeId)
    {
        if (feeId == Guid.Empty) throw new ArgumentException("A saved fee identity is required.", nameof(feeId));
        var query = new QueryExpression(EnrollmentTable)
        {
            ColumnSet = EnrollmentColumns(),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_feeid", ConditionOperator.Equal, feeId);
        return query;
    }

    /// <summary>封閉允許的付款狀態轉移，確保只有已驗明示 TWD 才可提交成功。</summary>
    private static void ValidatePaymentTransition(CoursePaymentSnapshot expected, CoursePaymentStage stage,
        CourseEnrollmentStatus status, bool returnSeat, CoursePaymentEvidence? evidence)
    {
        if (expected.Enrollment.FeeTwd <= 0 || expected.Enrollment.FeeId is null ||
            expected.Enrollment.Status != CourseEnrollmentStatus.Unpaid ||
            expected.Stage is CoursePaymentStage.Confirmed or CoursePaymentStage.Rejected or CoursePaymentStage.Cancelled ||
            stage switch
            {
                CoursePaymentStage.Unknown => status != CourseEnrollmentStatus.Unpaid || returnSeat ||
                    expected.Stage is not (CoursePaymentStage.NotSubmitted or CoursePaymentStage.Unknown) ||
                    expected.Stage == CoursePaymentStage.NotSubmitted && evidence is not null ||
                    expected.Stage == CoursePaymentStage.Unknown && evidence is null,
                CoursePaymentStage.Confirmed => status is not (CourseEnrollmentStatus.Paid or
                    CourseEnrollmentStatus.AwaitingApproval or CourseEnrollmentStatus.Enrolled) || returnSeat ||
                    expected.Stage != CoursePaymentStage.Unknown,
                CoursePaymentStage.Rejected => status != CourseEnrollmentStatus.Unpaid || returnSeat ||
                    expected.Stage != CoursePaymentStage.Unknown,
                CoursePaymentStage.Cancelled => status != CourseEnrollmentStatus.Cancelled || !returnSeat ||
                    expected.Stage != CoursePaymentStage.NotSubmitted,
                _ => true
            })
            throw new InvalidOperationException("The course payment state transition is not allowed.");

        if (stage == CoursePaymentStage.Confirmed)
        {
            if (evidence is not { Authenticated: true, Outcome: CoursePaymentOutcome.Confirmed, Currency: "TWD" } confirmed ||
                confirmed.OrderNumber != expected.Enrollment.OrderNumber ||
                confirmed.AmountTwd != expected.Enrollment.FeeTwd)
                throw new InvalidOperationException("A course payment cannot be confirmed without matching TWD evidence.");
        }
        if (stage == CoursePaymentStage.Rejected)
        {
            if (evidence is not { Authenticated: true, Outcome: CoursePaymentOutcome.Rejected, KnownRejection: true } rejected ||
                rejected.OrderNumber != expected.Enrollment.OrderNumber ||
                rejected.AmountTwd != expected.Enrollment.FeeTwd)
                throw new InvalidOperationException("A course payment rejection requires verified original-order evidence.");
        }
        if (evidence is not null &&
            (evidence.OrderNumber != expected.Enrollment.OrderNumber ||
             evidence.AmountTwd != expected.Enrollment.FeeTwd || !evidence.Authenticated))
            throw new InvalidOperationException("Course payment diagnostics must match the verified original order.");
    }

    /// <summary>讀取完整會員範圍快照，先重驗 F3 及教會，後讀 course authority 與同一業務鍵。</summary>
    private CourseEnrollmentSnapshot? ReadEnrollmentSnapshot(IOrganizationService service, CourseMemberScope member,
        Guid courseId, CancellationToken ct)
    {
        RequireCurrentChannel(member, ct);
        RequireContactChurch(service, member);
        var authority = ReadAuthority(service, member.ChurchId, courseId);
        if (authority is null) return null;
        var course = ReadCourse(service, authority, member.ChurchId);
        var enrollment = ReadEnrollmentByDedupe(service, DedupeKey(member, courseId));
        if (enrollment is null)
            return new CourseEnrollmentSnapshot(course, RowVersion(authority),
                authority.GetAttributeValue<int>("new_reservedcount"), null);

        var payment = ProjectPayment(service, enrollment, expectedMember: member, knownAuthority: authority);
        return new CourseEnrollmentSnapshot(course, RowVersion(authority),
            authority.GetAttributeValue<int>("new_reservedcount"), payment.Enrollment);
    }

    /// <summary>建立操作以同一原鍵恢復；座位 Authority CAS 是每個課程的跨主機互斥點。</summary>
    private CourseEnrollment? CreateEnrollment(IOrganizationService service, CourseEnrollmentSnapshot snapshot,
        CourseEnrollment candidate, DateTimeOffset utcNow, CancellationToken ct)
    {
        RequireCurrentChannel(candidate.Member, ct);
        RequireContactChurch(service, candidate.Member);
        var authority = ReadAuthority(service, candidate.Member.ChurchId, candidate.CourseId);
        if (authority is null) return null;
        var course = ReadCourse(service, authority, candidate.Member.ChurchId);
        var prior = ReadEnrollmentByDedupe(service, DedupeKey(candidate.Member, candidate.CourseId));
        if (prior is not null)
        {
            var existing = ProjectPayment(service, prior, candidate.Member, authority).Enrollment;
            return existing == candidate ? existing : throw new InvalidOperationException("The course enrollment key belongs to a different intent.");
        }

        if (RowVersion(authority) != snapshot.Version || course != snapshot.Course ||
            authority.GetAttributeValue<int>("new_reservedcount") != snapshot.Occupied ||
            snapshot.Occupied >= course.Capacity || !CourseCatalog.IsEnrollmentOpen(course, utcNow))
            return null;

        var student = ReadStudentAuthority(service, candidate.Member);
        for (int studentRaceAttempt = 0; studentRaceAttempt < 2; studentRaceAttempt++)
        {
            var transaction = BuildCreateTransaction(authority, course, candidate, student, out int studentAuthorityRequestIndex,
                out int enrollmentRequestIndex);
            ct.ThrowIfCancellationRequested();
            try
            {
                if (service.Execute(transaction) is not ExecuteTransactionResponse)
                    throw new InvalidOperationException("The course enrollment transaction returned an invalid response.");
            }
            catch (FaultException<OrganizationServiceFault> exception) when (IsVersionConflict(exception, 0))
            {
                return null;
            }
            catch (FaultException<OrganizationServiceFault> exception) when (IsDuplicateAt(exception, enrollmentRequestIndex))
            {
                var winner = ReadEnrollmentByDedupe(service, DedupeKey(candidate.Member, candidate.CourseId));
                if (winner is null) throw;
                var existing = ProjectPayment(service, winner, candidate.Member).Enrollment;
                return existing == candidate ? existing : throw new InvalidOperationException("The enrollment duplicate key conflicts with another intent.");
            }
            catch (FaultException<OrganizationServiceFault> exception) when
                (studentAuthorityRequestIndex >= 0 && IsDuplicateAt(exception, studentAuthorityRequestIndex) && studentRaceAttempt == 0)
            {
                student = ReadStudentAuthority(service, candidate.Member);
                if (student is null) throw;
                continue;
            }

            var saved = ReadEnrollmentByDedupe(service, DedupeKey(candidate.Member, candidate.CourseId));
            if (saved is null) throw new InvalidOperationException("The committed course enrollment was not readable by its original key.");
            var confirmed = ProjectPayment(service, saved, candidate.Member).Enrollment;
            if (confirmed != candidate)
                throw new InvalidOperationException("The committed course enrollment did not match its original request.");
            return confirmed;
        }
        throw new InvalidOperationException("The course enrollment student mapping remained in conflict.");
    }

    /// <summary>建立一筆完整交易，先提交席次 CAS，再建立學員身份／課程紀錄／收費單／付款意圖。</summary>
    internal static ExecuteTransactionRequest BuildCreateTransaction(Entity authority, CourseDefinition course,
        CourseEnrollment enrollment, Entity? studentAuthority, out int studentAuthorityRequestIndex,
        out int enrollmentRequestIndex)
    {
        var requests = new OrganizationRequestCollection();
        var nextReserved = checked(authority.GetAttributeValue<int>("new_reservedcount") + 1);
        requests.Add(new UpdateRequest
        {
            Target = new Entity(AuthorityTable, authority.Id)
            {
                RowVersion = RowVersion(authority),
                ["new_reservedcount"] = nextReserved
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });

        var studentKey = StudentKey(enrollment.Member);
        Guid rollCardId;
        string studentId;
        if (studentAuthority is null)
        {
            rollCardId = DeterministicGuid.Create("GoodShepherd.G2-5.RollCard.v1",
                enrollment.Member.ChurchId, enrollment.Member.ContactId);
            studentId = studentKey;
            var rollCard = new Entity(RollCardTable, rollCardId)
            {
                ["new_contact_student_roll_card"] = new EntityReference(ContactTable, enrollment.Member.ContactId),
                ["new_student_id"] = studentId
            };
            var mapping = new Entity(StudentAuthorityTable,
                DeterministicGuid.Create("GoodShepherd.G2-5.StudentAuthority.v1", enrollment.Member.ChurchId,
                    enrollment.Member.ContactId))
            {
                ["new_name"] = studentId,
                ["new_tenantid"] = new EntityReference(AccountTable, enrollment.Member.ChurchId),
                ["new_contactid"] = new EntityReference(ContactTable, enrollment.Member.ContactId),
                ["new_rollcardid"] = new EntityReference(RollCardTable, rollCardId),
                ["new_studentid"] = studentId,
                [StudentKeyField] = studentKey
            };
            requests.Add(new CreateRequest { Target = rollCard });
            studentAuthorityRequestIndex = requests.Count;
            requests.Add(new CreateRequest { Target = mapping });
        }
        else
        {
            studentAuthorityRequestIndex = -1;
            rollCardId = ReadStudentRollCardId(studentAuthority, enrollment.Member);
            studentId = studentAuthority.GetAttributeValue<string>("new_studentid")!;
        }

        Guid storedLessonId = DeterministicGuid.Create("GoodShepherd.G2-5.StoredLesson.v1",
            enrollment.Member.ChurchId, enrollment.Member.ContactId, enrollment.CourseId);
        var storedLesson = new Entity(StorTable, storedLessonId)
        {
            ["new_contact_new_stor_lessons"] = new EntityReference(ContactTable, enrollment.Member.ContactId),
            ["new_account_new_stor_lessons"] = new EntityReference(AccountTable, enrollment.Member.ChurchId),
            ["new_new_disciple_lessons_new_stor_les"] = new EntityReference(CourseTable, enrollment.CourseId),
            ["new_roll_card_new_stor_lessons"] = new EntityReference(RollCardTable, rollCardId)
        };
        requests.Add(new CreateRequest { Target = storedLesson });

        if (enrollment.FeeId is { } feeId)
        {
            var fee = new Entity(FeeTable, feeId)
            {
                ["new_name"] = enrollment.OrderNumber,
                ["new_contact_new_fee"] = new EntityReference(ContactTable, enrollment.Member.ContactId),
                ["new_disciple_lessons_new_fee"] = new EntityReference(CourseTable, enrollment.CourseId),
                ["new_stor_lessons_new_fee"] = new EntityReference(StorTable, storedLessonId),
                ["new_merchantorderno"] = enrollment.OrderNumber,
                ["new_fee_shoud_pay"] = new Microsoft.Xrm.Sdk.Money(enrollment.FeeTwd)
            };
            requests.Add(new CreateRequest { Target = fee });
        }

        var dueAt = enrollment.FeeTwd > 0 ? course.EnrollUntilUtc.UtcDateTime : (DateTime?)null;
        var enrollmentRow = new Entity(EnrollmentTable, enrollment.Id)
        {
            ["new_name"] = DedupeKey(enrollment.Member, enrollment.CourseId),
            ["new_tenantid"] = new EntityReference(AccountTable, enrollment.Member.ChurchId),
            ["new_contactid"] = new EntityReference(ContactTable, enrollment.Member.ContactId),
            ["new_courseauthorityid"] = authority.ToEntityReference(),
            ["new_storlessonid"] = new EntityReference(StorTable, storedLessonId),
            ["new_enrollmentstatus"] = new OptionSetValue(WriteEnrollmentStatus(enrollment.Status)),
            ["new_feetwd"] = enrollment.FeeTwd,
            ["new_requiresapproval"] = course.RequiresApproval,
            [DedupeKeyField] = DedupeKey(enrollment.Member, enrollment.CourseId)
        };
        if (enrollment.FeeId is { } savedFeeId)
        {
            enrollmentRow["new_feeid"] = new EntityReference(FeeTable, savedFeeId);
            enrollmentRow["new_orderno"] = enrollment.OrderNumber;
            enrollmentRow["new_paymentstage"] = new OptionSetValue(100000000);
            enrollmentRow["new_dueat"] = dueAt!.Value;
        }
        enrollmentRequestIndex = requests.Count;
        requests.Add(new CreateRequest { Target = enrollmentRow });
        return new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
    }

    /// <summary>依原報名 EntityReference 讀出課程管理資料，payment 與 expiry 後續共用此穩定列。</summary>
    private static Entity? ReadEnrollmentById(IOrganizationService service, Guid id)
    {
        try { return service.Retrieve(EnrollmentTable, id, EnrollmentColumns()); }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == MissingKey)
        {
            return null;
        }
    }

    /// <summary>依 Active `new_dedupekey` 讀取一位會員對同一課程的唯一原報名。</summary>
    private static Entity? ReadEnrollmentByDedupe(IOrganizationService service, string dedupeKey) =>
        ReadByKey(service, EnrollmentTable, new KeyAttributeCollection { [DedupeKeyField] = dedupeKey }, EnrollmentColumns());

    /// <summary>以 Dataverse alternate key 讀取權威列，只有明確 key-missing fault 才回空。</summary>
    private static Entity? ReadByKey(IOrganizationService service, string table, KeyAttributeCollection key, ColumnSet columns)
    {
        try
        {
            return (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(table, key),
                ColumnSet = columns
            }) as RetrieveResponse)?.Entity;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == MissingKey)
        {
            return null;
        }
        catch (FaultException<OrganizationServiceFault> exception)
        {
            string keyFields = string.Join(",", key.Keys.OrderBy(name => name, StringComparer.Ordinal));
            int errorCode = exception.Detail?.ErrorCode ?? 0;
            throw new InvalidOperationException(
                $"G2-5 alternate-key read failed for {table} key fields [{keyFields}] with SDK error {errorCode}.",
                exception);
        }
    }

    /// <summary>依教會＋課程 Active Alternate Key 取得 authority，驗證席次及原版次。</summary>
    private static Entity? ReadAuthority(IOrganizationService service, Guid churchId, Guid courseId)
    {
        var scopeKey = $"{churchId:N}:{courseId:N}";
        var authority = ReadByKey(service, AuthorityTable,
            new KeyAttributeCollection { [ScopeKeyField] = scopeKey },
            new ColumnSet("new_tenantid", "new_coursetype", "new_courseid", "new_capacity", "new_reservedcount",
                "new_requiresapproval", ScopeKeyField, "versionnumber"));
        if (authority is null) return null;
        if (authority.LogicalName != AuthorityTable || authority.Id == Guid.Empty ||
            authority.GetAttributeValue<string>("new_courseid") != courseId.ToString("D") ||
            authority.GetAttributeValue<string>(ScopeKeyField) != scopeKey ||
            authority.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: AccountTable } tenant ||
            tenant.Id != churchId || authority.GetAttributeValue<OptionSetValue>("new_coursetype")?.Value != 100000000 ||
            !authority.TryGetAttributeValue<int>("new_capacity", out var capacity) || capacity <= 0 ||
            !authority.TryGetAttributeValue<int>("new_reservedcount", out var reserved) || reserved < 0 || reserved > capacity)
            throw new InvalidOperationException("The course authority is outside the verified scope or malformed.");
        _ = RowVersion(authority);
        return authority;
    }

    /// <summary>由已核對 authority 的 GUID 讀回原課程，並驗主聯絡人仍隸屬該教會。</summary>
    private static CourseDefinition ReadCourse(IOrganizationService service, Entity authority, Guid churchId)
    {
        if (!Guid.TryParseExact(authority.GetAttributeValue<string>("new_courseid"), "D", out var courseId) || courseId == Guid.Empty)
            throw new InvalidOperationException("The course authority has an invalid course identity.");
        var courseRow = service.Retrieve(CourseTable, courseId,
            new ColumnSet("new_name", "new_capacity", "new_feeamount", "new_enrollstart", "new_enrollend",
                "new_coursestatus", "new_require_sign_or_not", "new_display_list_or_not", "new_contact_new_disciple_lessons"));
        var owner = courseRow.GetAttributeValue<EntityReference>("new_contact_new_disciple_lessons");
        if (owner is not { LogicalName: ContactTable } || owner.Id == Guid.Empty)
            throw new InvalidOperationException("The course row has no valid owning contact.");
        var ownerContact = service.Retrieve(ContactTable, owner.Id, new ColumnSet("parentcustomerid"));
        if (ownerContact.GetAttributeValue<EntityReference>("parentcustomerid") is not
            { LogicalName: AccountTable } parent || parent.Id != churchId)
            throw new InvalidOperationException("The course owner is outside the verified church.");
        return D365CourseCatalogReader.Project(courseRow, churchId);
    }

    /// <summary>將 enrollment row 驗證為同一教會／Contact／課程的原業務識別，拒絕不一致的 legacy Lookup。</summary>
    private static CourseEnrollment ProjectEnrollment(Entity row, CourseMemberScope member, Guid courseId)
    {
        if (row.LogicalName != EnrollmentTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: AccountTable } tenant || tenant.Id != member.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: ContactTable } contact || contact.Id != member.ContactId ||
            row.GetAttributeValue<EntityReference>("new_courseauthorityid") is not { LogicalName: AuthorityTable } authority || authority.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_storlessonid") is not { LogicalName: StorTable } storedLesson || storedLesson.Id == Guid.Empty ||
            !row.TryGetAttributeValue<int>("new_feetwd", out var feeTwd) || feeTwd is < 0 or > 2_000_000)
            throw new InvalidOperationException("The course enrollment identity or amount is malformed.");

        var feeReference = row.GetAttributeValue<EntityReference>("new_feeid");
        var order = row.GetAttributeValue<string>("new_orderno");
        if (feeTwd == 0 ? feeReference is not null || order is not null :
            feeReference is not { LogicalName: FeeTable } || feeReference.Id == Guid.Empty ||
            !Guid.TryParseExact(order, "N", out var orderId) || orderId == Guid.Empty || order != orderId.ToString("N") ||
            orderId != feeReference.Id)
            throw new InvalidOperationException("The course enrollment fee relation is inconsistent.");

        var stored = row.GetAttributeValue<EntityReference>("new_storlessonid")!;
        var status = ReadEnrollmentStatus(row.GetAttributeValue<OptionSetValue>("new_enrollmentstatus")?.Value);
        return new CourseEnrollment(row.Id, member, courseId, status, feeTwd,
            feeReference?.Id, order);
    }

    /// <summary>讀付款階段與 UTC 期限，並以 Enrollment、Authority 及 Fee 三列版本組成單次 CAS token。</summary>
    private static CoursePaymentSnapshot ProjectPayment(IOrganizationService service, Entity row,
        CourseMemberScope expectedMember, Entity? knownAuthority = null)
    {
        var member = expectedMember;
        if (row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: AccountTable } tenant || tenant.Id != member.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: ContactTable } contact || contact.Id != member.ContactId)
            throw new InvalidOperationException("The course payment row does not match the authorized member.");
        RequireContactChurch(service, member);
        if (row.GetAttributeValue<EntityReference>("new_courseauthorityid") is not
            { LogicalName: AuthorityTable } authorityReference || authorityReference.Id == Guid.Empty)
            throw new InvalidOperationException("The course payment row has no authority relation.");
        var authority = knownAuthority ?? service.Retrieve(AuthorityTable, authorityReference.Id,
            new ColumnSet("new_tenantid", "new_courseid", "new_capacity", "new_reservedcount", "new_requiresapproval", "versionnumber"));
        if (authority.Id != authorityReference.Id || authority.GetAttributeValue<EntityReference>("new_tenantid") is not
            { LogicalName: AccountTable } authorityTenant || authorityTenant.Id != member.ChurchId)
            throw new InvalidOperationException("The course payment authority scope is inconsistent.");
        var course = ReadCourse(service, authority, member.ChurchId);
        var enrollment = ProjectEnrollment(row, member, course.Id);
        var storedReference = row.GetAttributeValue<EntityReference>("new_storlessonid")!;
        VerifyStoredLesson(service, storedReference.Id, member, course.Id);

        if (enrollment.FeeTwd == 0)
        {
            if (row.GetAttributeValue<OptionSetValue>("new_paymentstage") is not null || row.Contains("new_dueat"))
                throw new InvalidOperationException("A free course cannot contain a payment stage or deadline.");
            return new CoursePaymentSnapshot(enrollment, RowVersion(row), CoursePaymentStage.NotSubmitted,
                course.EnrollUntilUtc, course.RequiresApproval);
        }

        var feeReference = row.GetAttributeValue<EntityReference>("new_feeid")!;
        var fee = service.Retrieve(FeeTable, feeReference.Id, FeeColumns());
        VerifyFee(fee, enrollment, storedReference.Id, course.Id);
        var dueAt = ReadUserLocalUtc(row, "new_dueat");
        if (dueAt == default || dueAt.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("The course payment deadline is invalid.");
        var stage = ReadPaymentStage(row.GetAttributeValue<OptionSetValue>("new_paymentstage")?.Value);
        var version = $"{RowVersion(row)}|{RowVersion(authority)}|{RowVersion(fee)}";
        return new CoursePaymentSnapshot(enrollment, version, stage, dueAt, course.RequiresApproval,
            row.GetAttributeValue<string>("new_providerstatus"), row.GetAttributeValue<string>("new_providercode"),
            row.GetAttributeValue<string>("new_providermessage"));
    }

    /// <summary>再次解析 F3 current Channel，不將課程列內儲存的歷史 Channel 當成目前授權。</summary>
    private void RequireCurrentChannel(CourseMemberScope member, CancellationToken ct)
    {
        var job = new JobScope(GoodShepherd2Product.Name, D365TenantApplicationAccountLookup.TestOrganizationId, member.ChurchId);
        if (channels.ResolveCurrent(job, ct) is not { } channel || channel.Id != member.ChannelId)
            throw new InvalidOperationException("The course member no longer has the verified current Channel.");
    }

    /// <summary>重讀會員 Contact 的既有 account parent，保護正式同教會資料隔離。</summary>
    private static void RequireContactChurch(IOrganizationService service, CourseMemberScope member)
    {
        var contact = service.Retrieve(ContactTable, member.ContactId, new ColumnSet("parentcustomerid"));
        if (contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
            { LogicalName: AccountTable } parent || parent.Id != member.ChurchId)
            throw new InvalidOperationException("The course Contact is outside the verified church.");
    }

    /// <summary>用 `new_stor_lessons` 的正式 Lookup 反向核對報名、教會、Contact、課程及學生卡關聯。</summary>
    private static void VerifyStoredLesson(IOrganizationService service, Guid id, CourseMemberScope member, Guid courseId)
    {
        var row = service.Retrieve(StorTable, id, new ColumnSet("new_contact_new_stor_lessons", "new_account_new_stor_lessons",
            "new_new_disciple_lessons_new_stor_les", "new_roll_card_new_stor_lessons"));
        if (row.GetAttributeValue<EntityReference>("new_contact_new_stor_lessons") is not
                { LogicalName: ContactTable } contact || contact.Id != member.ContactId ||
            row.GetAttributeValue<EntityReference>("new_account_new_stor_lessons") is not
                { LogicalName: AccountTable } tenant || tenant.Id != member.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_new_disciple_lessons_new_stor_les") is not
                { LogicalName: CourseTable } course || course.Id != courseId ||
            row.GetAttributeValue<EntityReference>("new_roll_card_new_stor_lessons") is not
                { LogicalName: RollCardTable } card || card.Id == Guid.Empty)
            throw new InvalidOperationException("The stored course lesson relations are inconsistent.");
    }

    /// <summary>收費列必須反向連至同一 Contact、課程、報名課程紀錄及固定原商戶單。</summary>
    private static void VerifyFee(Entity fee, CourseEnrollment enrollment, Guid storedLessonId, Guid courseId)
    {
        if (fee.LogicalName != FeeTable || fee.Id != enrollment.FeeId ||
            fee.GetAttributeValue<EntityReference>("new_contact_new_fee") is not { LogicalName: ContactTable } contact ||
            contact.Id != enrollment.Member.ContactId ||
            fee.GetAttributeValue<EntityReference>("new_disciple_lessons_new_fee") is not { LogicalName: CourseTable } course ||
            course.Id != courseId ||
            fee.GetAttributeValue<EntityReference>("new_stor_lessons_new_fee") is not { LogicalName: StorTable } lesson ||
            lesson.Id != storedLessonId || fee.GetAttributeValue<string>("new_merchantorderno") != enrollment.OrderNumber ||
            fee.GetAttributeValue<Microsoft.Xrm.Sdk.Money>("new_fee_shoud_pay")?.Value != enrollment.FeeTwd)
            throw new InvalidOperationException("The course fee row does not match the saved enrollment.");
        _ = RowVersion(fee);
    }

    /// <summary>非成功與未知付款結果必須有已發布欄位保存原始非秘密銀行狀態，不得無聲遺失診斷。</summary>
    private static void RequirePublishedProviderEvidenceFields(IOrganizationService service)
    {
        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EnrollmentTable,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) is RetrieveEntityResponse response ? response.EntityMetadata : null;
        if (metadata?.LogicalName != EnrollmentTable ||
            !HasOptionalText(metadata, "new_providerstatus", 64) ||
            !HasOptionalText(metadata, "new_providercode", 64) ||
            !HasOptionalText(metadata, "new_providermessage", 400))
            throw new InvalidOperationException("G2-5 payment evidence fields are not fully Published; checkout remains unavailable.");
    }

    /// <summary>拒絕超出已發布容量或含控制字元的銀行診斷，不截斷、不改寫原始結果。</summary>
    private static void ValidateProviderEvidence(CoursePaymentEvidence? evidence)
    {
        if (evidence is null) return;
        if (!ValidProviderText(evidence.ProviderStatus, 64) || !ValidProviderText(evidence.ProviderCode, 64) ||
            !ValidProviderText(evidence.ProviderMessage, 400))
            throw new InvalidOperationException("G2-5 payment evidence exceeds its safe Published storage shape.");
    }

    /// <summary>只接受 null 或有界非控制文字；實際銀行 SDK 仍負責剔除秘密欄位。</summary>
    private static bool ValidProviderText(string? value, int maximum) =>
        value is null || value.Length <= maximum && !value.Any(char.IsControl);

    /// <summary>Published 診斷欄必須是精確容量、選填 String，避免把銀行原文寫入錯型或更短欄。</summary>
    private static bool HasOptionalText(EntityMetadata metadata, string name, int maximum) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is StringAttributeMetadata text && text.MaxLength == maximum &&
            attribute.RequiredLevel?.Value == AttributeRequiredLevel.None) == 1;

    /// <summary>解析 Dataverse UserLocal UTC 傳輸值，拒絕本機時間與未定義 DateTime。</summary>
    private static DateTimeOffset ReadUserLocalUtc(Entity row, string field)
    {
        if (row.GetAttributeValue<DateTime?>(field) is not DateTime value || value.Kind == DateTimeKind.Local)
            throw new InvalidOperationException("The course payment date is missing or has an unsupported time kind.");
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero);
    }

    /// <summary>新報名的三個正式識別與選項必須與 Core 唯一產生結果完全一致。</summary>
    private static bool CandidateMatches(CourseDefinition course, CourseEnrollment value)
    {
        var id = DeterministicGuid.Create("GoodShepherd.G2-5.Enrollment.v1", value.Member.ChurchId, value.Member.ContactId, course.Id);
        var feeId = course.FeeTwd > 0
            ? DeterministicGuid.Create("GoodShepherd.G2-5.Fee.v1", value.Member.ChurchId, value.Member.ContactId, course.Id)
            : (Guid?)null;
        var status = feeId.HasValue ? CourseEnrollmentStatus.Unpaid :
            course.RequiresApproval ? CourseEnrollmentStatus.AwaitingApproval : CourseEnrollmentStatus.Enrolled;
        return value.Id == id && value.CourseId == course.Id && value.Member.ChurchId == course.ChurchId &&
            value.FeeTwd == course.FeeTwd && value.FeeId == feeId && value.OrderNumber == feeId?.ToString("N") &&
            value.Status == status;
    }

    /// <summary>以已核定測試教會驗證 scope 的三個非空識別。</summary>
    private static void ValidateScope(CourseMemberScope member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.ChurchId == Guid.Empty || member.ChannelId == Guid.Empty || member.ContactId == Guid.Empty)
            throw new ArgumentException("A verified course member scope is required.", nameof(member));
    }

    /// <summary>由 server-owned 主鍵複合出有界且跨程序穩定的教會／Contact／課程鍵。</summary>
    private static string DedupeKey(CourseMemberScope member, Guid courseId) =>
        $"{member.ChurchId:N}:{member.ContactId:N}:{courseId:N}";

    /// <summary>教會＋Contact 是同一門徒學員卡唯一自然鍵，不依 display name 或課程切割。</summary>
    private static string StudentKey(CourseMemberScope member) =>
        $"{member.ChurchId:N}:{member.ContactId:N}";

    /// <summary>取得已驗 student authority 及其唯一 roll card 映射；缺 key 才回空。</summary>
    private static Entity? ReadStudentAuthority(IOrganizationService service, CourseMemberScope member)
    {
        var studentKey = StudentKey(member);
        var row = ReadByKey(service, StudentAuthorityTable, new KeyAttributeCollection { [StudentKeyField] = studentKey },
            new ColumnSet("new_tenantid", "new_contactid", "new_rollcardid", "new_studentid", StudentKeyField));
        if (row is null) return null;
        if (row.LogicalName != StudentAuthorityTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: AccountTable } tenant || tenant.Id != member.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: ContactTable } contact || contact.Id != member.ContactId ||
            row.GetAttributeValue<EntityReference>("new_rollcardid") is not { LogicalName: RollCardTable } card || card.Id == Guid.Empty ||
            row.GetAttributeValue<string>("new_studentid") is not { Length: > 0 and <= 100 } studentId ||
            row.GetAttributeValue<string>(StudentKeyField) != studentKey)
            throw new InvalidOperationException("The student authority mapping is inconsistent.");
        var rollCard = service.Retrieve(RollCardTable, card.Id, new ColumnSet("new_contact_student_roll_card", "new_student_id"));
        if (rollCard.GetAttributeValue<EntityReference>("new_contact_student_roll_card") is not
                { LogicalName: ContactTable } rollCardContact || rollCardContact.Id != member.ContactId ||
            rollCard.GetAttributeValue<string>("new_student_id") != studentId)
            throw new InvalidOperationException("The student roll-card mapping is inconsistent.");
        return row;
    }

    /// <summary>核對已映射 roll card 的 Contact 與相同穩定 student ID。</summary>
    private static Guid ReadStudentRollCardId(Entity authority, CourseMemberScope member)
    {
        var cardReference = authority.GetAttributeValue<EntityReference>("new_rollcardid")!;
        return cardReference.Id;
    }

    /// <summary>由列版本或 versionnumber 取得正的 CAS 版本，拒絕零、負值及無版本資料。</summary>
    private static string RowVersion(Entity row)
    {
        var value = row.RowVersion;
        if (value is null && row.TryGetAttributeValue<long>("versionnumber", out var number))
            value = number.ToString(CultureInfo.InvariantCulture);
        if (value is null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            throw new InvalidOperationException("The Dataverse row has no usable version.");
        return value;
    }

    /// <summary>有限欄位投影避免從 enrollment 權威列反序列化任意資料。</summary>
    private static ColumnSet EnrollmentColumns() => new("new_tenantid", "new_contactid", "new_courseauthorityid", "new_registrationformid",
        "new_storlessonid", "new_feeid", "new_enrollmentstatus", "new_paymentstage", "new_orderno", "new_feetwd",
        "new_dueat", "new_requiresapproval", DedupeKeyField, "versionnumber");

    /// <summary>有限收費投影不取付款憑證、銀行 token 或付款頁。</summary>
    private static ColumnSet FeeColumns() => new("new_contact_new_fee", "new_disciple_lessons_new_fee", "new_stor_lessons_new_fee",
        "new_merchantorderno", "new_fee_shoud_pay", "new_fee_really_paid", "new_pay_date", "versionnumber");

    /// <summary>把產品狀態投影到 CR-A-013 暫定 choice；未知值不得降級為待付款。</summary>
    private static int WriteEnrollmentStatus(CourseEnrollmentStatus status) => status switch
    {
        CourseEnrollmentStatus.Unpaid => 100000000,
        CourseEnrollmentStatus.Paid => 100000001,
        CourseEnrollmentStatus.AwaitingApproval => 100000002,
        CourseEnrollmentStatus.Enrolled => 100000003,
        CourseEnrollmentStatus.Cancelled => 100000004,
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    /// <summary>讀取 CR-A-013 暫定 enrollment choice 的有限集合。</summary>
    private static CourseEnrollmentStatus ReadEnrollmentStatus(int? value) => value switch
    {
        100000000 => CourseEnrollmentStatus.Unpaid,
        100000001 => CourseEnrollmentStatus.Paid,
        100000002 => CourseEnrollmentStatus.AwaitingApproval,
        100000003 => CourseEnrollmentStatus.Enrolled,
        100000004 => CourseEnrollmentStatus.Cancelled,
        _ => throw new InvalidOperationException("The saved course enrollment status is unknown.")
    };

    /// <summary>讀取 CR-A-013 暫定 paymentstage choice 的有限集合。</summary>
    private static CoursePaymentStage ReadPaymentStage(int? value) => value switch
    {
        100000000 => CoursePaymentStage.NotSubmitted,
        100000001 => CoursePaymentStage.Unknown,
        100000002 => CoursePaymentStage.Confirmed,
        100000003 => CoursePaymentStage.Rejected,
        100000004 => CoursePaymentStage.Cancelled,
        _ => throw new InvalidOperationException("The saved course payment stage is unknown.")
    };

    /// <summary>將付款流程的有限 stage 寫為 CR-A-013 暫定 Choice 整數。</summary>
    private static int WritePaymentStage(CoursePaymentStage stage) => stage switch
    {
        CoursePaymentStage.NotSubmitted => 100000000,
        CoursePaymentStage.Unknown => 100000001,
        CoursePaymentStage.Confirmed => 100000002,
        CoursePaymentStage.Rejected => 100000003,
        CoursePaymentStage.Cancelled => 100000004,
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    /// <summary>只把席次 authority 第零筆 CAS 衝突分類為可重讀的併發失敗。</summary>
    private static bool IsVersionConflict(FaultException<OrganizationServiceFault> exception, int index) =>
        exception.Detail is ExecuteTransactionFault { FaultedRequestIndex: var faultedIndex, ErrorCode: VersionConflict } &&
        faultedIndex == index;

    /// <summary>只把指定唯一鍵建立請求的精確 duplicate fault 分類為可沿原鍵讀回的重播。</summary>
    private static bool IsDuplicateAt(FaultException<OrganizationServiceFault> exception, int index) =>
        exception.Detail is ExecuteTransactionFault { FaultedRequestIndex: var faultedIndex, ErrorCode: var code } &&
        faultedIndex == index && code is DuplicateKey or DuplicateRecord;

    /// <summary>唯讀資料欄與穩定鍵在正式 environment 尚待線 C 發布讀回，故所有存取都 fail closed 於缺欄位。</summary>
    private static EntityReference RequireAuthority(Entity row) =>
        row.GetAttributeValue<EntityReference>("new_courseauthorityid") is { LogicalName: AuthorityTable } authority && authority.Id != Guid.Empty
            ? authority : throw new InvalidOperationException("The enrollment has no valid course authority lookup.");
}
