/*
檔案整體說明
目的與定位：G2-5 課程管理資料端，實作 ICourseAdminStore 並使用既有 Dataverse lease 與交易 API。
主要流程：新增草稿時驗證已核身的教會／Contact scope，以教會＋Idempotency-Key 的 Active alternate key 先讀回既有建立意圖；首次才在單一
ExecuteTransactionRequest 建立既有課程主列及 CR-A-013 暫定教會權威列，交易後按持久冪等鍵回讀並驗證。上架或結束時重新讀取課程與權威列，
使用雙 RowVersion 在同一交易 CAS，避免課程轉態與最後席次更新交錯覆蓋。
使用邊界與維護：只允許 goodshepherd20；scope 需含正式教會、Channel 與 Contact。CR-A-013 authority 欄位、Primary ID 及鍵仍是待線 C 核對的候選，
因此本檔只供離線合成驗證，未有發布讀回前不執行 D365 實機寫入。課程狀態轉移仍由 Core 限制為草稿到上架、上架到結束。
失敗與資源生命週期：每操作借用一個短期 SDK lease，先 WhoAmI 核對固定組織，所有同步讀寫完成後才 Dispose。精確 RowVersion 衝突回傳 null；未知交易錯誤原樣拋出，
不得猜測提交結果或自動重試。交易成功後以原識別讀回，不吻合即拒絕發布。無跨請求快取、背景工作或保留 SDK Entity。
驗證方式：Strict SDK 測試檢查交易請求順序、雙版本 CAS、競爭與 lease 清理；Program-backed 組合測試確認固定測試組織能解析管理 adapter。離線結果不代表 D365 讀回。
*/
using System;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>課程草稿與狀態轉移的 Dataverse adapter，對既有課程列與教會權威列採雙列交易。</summary>
internal sealed class D365CourseAdminStore(IDataverseConnectionManager manager) : ICourseAdminStore
{
    private const string CourseTable = "new_disciple_lessons";
    private const string AuthorityTable = "new_gs2courseauthority";
    private const string AccountTable = "account";
    private const string ContactTable = "contact";
    private const string TenantField = "new_tenantid";
    private const string CourseIdField = "new_courseid";
    private const string ScopeKeyField = "new_scopekey";
    private const string CreateKeyField = "new_createkey";
    private const string MissingKeyMessage = "The course authority could not be confirmed.";
    private const int CourseType = 100000000;
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);
    private const int ChangedVersion = unchecked((int)0x80060882);

    /// <summary>依同教會穩定冪等鍵新增或讀回草稿與教會權威列，未知提交重送不建立第二門課程。</summary>
    public Task<CourseDefinition> CreateAsync(CourseMemberScope scope, CourseDefinition draft, string idempotencyKey,
        CancellationToken ct)
    {
        ValidateScope(scope);
        ValidateDefinition(draft);
        ValidateCreateKey(idempotencyKey);
        if (draft.Id == Guid.Empty || draft.ChurchId != scope.ChurchId || draft.Status != CourseStatus.Draft)
            throw new ArgumentException("The course draft does not match its verified scope.", nameof(draft));

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireContactChurch(service, scope);
                var prior = ReadAuthorityByCreateKey(service, scope.ChurchId, idempotencyKey);
                if (prior is not null) return ReadIdempotentWinner(service, prior, draft);

                var course = CourseEntity(draft, scope.ContactId);
                var authority = AuthorityEntity(draft, Guid.NewGuid(), idempotencyKey);
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (service.Execute(new ExecuteTransactionRequest
                    {
                        ReturnResponses = false,
                        Requests = new OrganizationRequestCollection
                        {
                            new CreateRequest { Target = course },
                            new CreateRequest { Target = authority }
                        }
                    }) is not ExecuteTransactionResponse)
                        throw new InvalidOperationException("The course creation transaction returned an invalid response.");
                }
                catch (FaultException<OrganizationServiceFault> exception) when (IsDuplicateKey(exception))
                {
                    var winner = ReadAuthorityByCreateKey(service, scope.ChurchId, idempotencyKey);
                    if (winner is null) throw;
                    return ReadIdempotentWinner(service, winner, draft);
                }

                var savedAuthority = ReadAuthorityByCreateKey(service, scope.ChurchId, idempotencyKey);
                if (savedAuthority is null) throw new InvalidOperationException("The course creation authority readback is missing.");
                return ReadIdempotentWinner(service, savedAuthority, draft);
            }, ct));
    }

    /// <summary>以課程與 authority 雙版本讀取管理快照；scope 不符或讀回歧義時拒絕發布。</summary>
    public Task<CourseAdminSnapshot?> ReadAsync(CourseMemberScope scope, Guid id, CancellationToken ct)
    {
        ValidateScope(scope);
        if (id == Guid.Empty) throw new ArgumentException("A course identity is required.", nameof(id));
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireContactChurch(service, scope);
                var authority = ReadAuthority(service, scope.ChurchId, id);
                if (authority is null) return null;
                var course = service.Retrieve(CourseTable, id, CourseColumns());
                var projected = D365CourseCatalogReader.Project(course, scope.ChurchId);
                if (authority.GetAttributeValue<EntityReference>(TenantField) is not
                        { LogicalName: AccountTable } tenant || tenant.Id != scope.ChurchId ||
                    authority.GetAttributeValue<int>("new_capacity") != projected.Capacity ||
                    authority.GetAttributeValue<bool>("new_requiresapproval") != projected.RequiresApproval)
                    throw new InvalidOperationException("The course authority does not match its course.");
                var version = CombinedVersion(course, authority);
                return new CourseAdminSnapshot(projected, version);
            }, ct));
    }

    /// <summary>同一 ExecuteTransactionRequest 條件更新課程狀態與 authority 世代，讓報名席次 CAS 與轉態互斥。</summary>
    public Task<CourseDefinition?> TryTransitionAsync(CourseMemberScope scope, CourseAdminSnapshot original,
        CourseDefinition next, CancellationToken ct)
    {
        ValidateScope(scope);
        ArgumentNullException.ThrowIfNull(original);
        ValidateDefinition(next);
        if (original.Course.ChurchId != scope.ChurchId || next.Id != original.Course.Id ||
            next.ChurchId != scope.ChurchId || string.IsNullOrWhiteSpace(original.Version))
            throw new ArgumentException("The course transition scope is invalid.", nameof(next));

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireContactChurch(service, scope);
                var authority = ReadAuthority(service, scope.ChurchId, next.Id);
                if (authority is null) return null;
                var current = service.Retrieve(CourseTable, next.Id, CourseColumns());
                var currentDefinition = D365CourseCatalogReader.Project(current, scope.ChurchId);
                if (currentDefinition != original.Course || CombinedVersion(current, authority) != original.Version)
                    return null;

                var (courseVersion, authorityVersion) = SplitVersion(original.Version);
                var courseUpdate = new Entity(CourseTable, next.Id)
                {
                    RowVersion = courseVersion,
                    ["new_coursestatus"] = new OptionSetValue((int)next.Status)
                };
                var authorityUpdate = new Entity(AuthorityTable, authority.Id)
                {
                    RowVersion = authorityVersion,
                    ["new_reservedcount"] = authority.GetAttributeValue<int>("new_reservedcount")
                };
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (service.Execute(new ExecuteTransactionRequest
                        {
                            ReturnResponses = false,
                            Requests = new OrganizationRequestCollection
                            {
                                new UpdateRequest { Target = courseUpdate, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
                                new UpdateRequest { Target = authorityUpdate, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }
                            }
                        }) is not ExecuteTransactionResponse)
                        throw new InvalidOperationException("The course transition transaction returned an invalid response.");
                }
                catch (FaultException<OrganizationServiceFault> exception) when (IsVersionConflict(exception))
                {
                    return null;
                }

                var saved = D365CourseCatalogReader.Project(service.Retrieve(CourseTable, next.Id, CourseColumns()), scope.ChurchId);
                var confirmedAuthority = ReadAuthority(service, scope.ChurchId, next.Id);
                if (confirmedAuthority is null || saved != next ||
                    CombinedVersion(service.Retrieve(CourseTable, next.Id, CourseColumns()), confirmedAuthority) == original.Version)
                    throw new InvalidOperationException("The course transition readback did not match its transaction.");
                return saved;
            }, ct));
    }

    /// <summary>驗證已核身教會範圍完整，避免空 Channel 或 Contact 進入正式資料操作。</summary>
    private static void ValidateScope(CourseMemberScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || scope.ContactId == Guid.Empty)
            throw new ArgumentException("A verified course scope is required.", nameof(scope));
    }

    /// <summary>不依賴目前時鐘檢查課程值本身，避免資料 adapter 將已結束課程誤當成不合法輸入。</summary>
    private static void ValidateDefinition(CourseDefinition course)
    {
        ArgumentNullException.ThrowIfNull(course);
        if (course.Id == Guid.Empty || course.ChurchId == Guid.Empty || string.IsNullOrWhiteSpace(course.Name) ||
            course.Name.Length > 120 || course.Name.Any(char.IsControl) || course.Capacity <= 0 ||
            course.FeeTwd is < 0 or > 2_000_000 || course.EnrollFromUtc.Offset != TimeSpan.Zero ||
            course.EnrollUntilUtc.Offset != TimeSpan.Zero || course.EnrollUntilUtc <= course.EnrollFromUtc ||
            !Enum.IsDefined(course.Status))
            throw new ArgumentException("The course definition is invalid.", nameof(course));
    }

    /// <summary>當次確認課程建立／管理者 Contact 的 parentcustomerid 與課程教會一致。</summary>
    private static void RequireContactChurch(IOrganizationService service, CourseMemberScope scope)
    {
        var contact = service.Retrieve(ContactTable, scope.ContactId, new ColumnSet("parentcustomerid"));
        if (contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: AccountTable } parent || parent.Id != scope.ChurchId)
            throw new InvalidOperationException("The course administrator is outside the verified church.");
    }

    /// <summary>組成與使用者要求一致的既有課程列，並由同交易新增教會 authority。</summary>
    private static Entity CourseEntity(CourseDefinition course, Guid ownerContact) => new(CourseTable, course.Id)
    {
        ["new_name"] = course.Name,
        ["new_contact_new_disciple_lessons"] = new EntityReference(ContactTable, ownerContact),
        ["new_capacity"] = course.Capacity,
        ["new_feeamount"] = course.FeeTwd,
        ["new_enrollstart"] = course.EnrollFromUtc.UtcDateTime,
        ["new_enrollend"] = course.EnrollUntilUtc.UtcDateTime,
        ["new_coursestatus"] = new OptionSetValue((int)course.Status),
        ["new_require_sign_or_not"] = course.RequiresApproval,
        ["new_display_list_or_not"] = true
    };

    /// <summary>CR-A-013 暫定 authority 候選，初始席次為零並綁定唯一教會及課程 GUID。</summary>
    private static Entity AuthorityEntity(CourseDefinition course, Guid id, string idempotencyKey) => new(AuthorityTable, id)
    {
        ["new_name"] = course.Id.ToString("N"),
        [TenantField] = new EntityReference(AccountTable, course.ChurchId),
        ["new_coursetype"] = new OptionSetValue(CourseType),
        [CourseIdField] = course.Id.ToString("D"),
        ["new_capacity"] = course.Capacity,
        ["new_reservedcount"] = 0,
        ["new_requiresapproval"] = course.RequiresApproval,
        [ScopeKeyField] = $"{course.ChurchId:N}:{course.Id:N}",
        [CreateKeyField] = idempotencyKey
    };

    /// <summary>依教會與同一建立冪等鍵讀既有 authority，供逾時、回覆遺失與跨主機競爭恢復。</summary>
    private static Entity? ReadAuthorityByCreateKey(IOrganizationService service, Guid churchId, string idempotencyKey)
    {
        Entity? row;
        try
        {
            row = (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(AuthorityTable, new KeyAttributeCollection
                {
                    [TenantField] = new EntityReference(AccountTable, churchId),
                    [CreateKeyField] = idempotencyKey
                }),
                ColumnSet = new ColumnSet(TenantField, CourseIdField, ScopeKeyField, CreateKeyField,
                    "new_capacity", "new_reservedcount", "new_requiresapproval", "versionnumber")
            }) as RetrieveResponse)?.Entity;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == unchecked((int)0x80060891))
        {
            return null;
        }
        if (row is null) return null;
        if (row.LogicalName != AuthorityTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: AccountTable } tenant || tenant.Id != churchId ||
            row.GetAttributeValue<string>(CreateKeyField) != idempotencyKey ||
            row.GetAttributeValue<string>(CourseIdField) is not { } courseText || !Guid.TryParseExact(courseText, "D", out var courseId) ||
            row.GetAttributeValue<string>(ScopeKeyField) != $"{churchId:N}:{courseId:N}" ||
            !row.TryGetAttributeValue<int>("new_capacity", out var capacity) || capacity <= 0 ||
            !row.TryGetAttributeValue<int>("new_reservedcount", out var reserved) || reserved < 0 || reserved > capacity)
            throw new InvalidOperationException("The course create-key readback is inconsistent.");
        return row;
    }

    /// <summary>依持久冪等列的正式 course ID 讀回並核對相同內容；重用不同內容的鍵一律拒絕。</summary>
    private static CourseDefinition ReadIdempotentWinner(IOrganizationService service, Entity authority, CourseDefinition requested)
    {
        var idText = authority.GetAttributeValue<string>(CourseIdField);
        if (!Guid.TryParseExact(idText, "D", out var id) || id == Guid.Empty)
            throw new InvalidOperationException("The idempotent course identity is invalid.");
        var saved = D365CourseCatalogReader.Project(service.Retrieve(CourseTable, id, CourseColumns()), requested.ChurchId);
        if (saved with { Id = requested.Id } != requested)
            throw new InvalidOperationException("The idempotency key was reused with different course content.");
        return saved;
    }

    /// <summary>只有精確 DuplicateKey／DuplicateRecord 才讀回冪等勝者，其餘未知交易沿原例外返回。</summary>
    private static bool IsDuplicateKey(FaultException<OrganizationServiceFault> exception) =>
        exception.Detail?.ErrorCode is DuplicateKey or DuplicateRecord ||
        exception.Detail is ExecuteTransactionFault { ErrorCode: DuplicateKey or DuplicateRecord };

    /// <summary>冪等鍵是每次建立操作的穩定 GUID，不提供教會或課程授權。</summary>
    private static void ValidateCreateKey(string value)
    {
        if (!Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty ||
            !string.Equals(value, id.ToString("D"), StringComparison.Ordinal))
            throw new ArgumentException("A canonical course idempotency key is required.", nameof(value));
    }

    /// <summary>依教會＋課程唯一 scope key 讀 authority，僅明確鍵不存在時回空。</summary>
    private static Entity? ReadAuthority(IOrganizationService service, Guid churchId, Guid courseId)
    {
        Entity? row;
        try
        {
            row = (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(AuthorityTable, new KeyAttributeCollection
                {
                    [ScopeKeyField] = $"{churchId:N}:{courseId:N}"
                }),
                ColumnSet = new ColumnSet(TenantField, CourseIdField, "new_capacity", "new_reservedcount",
                    "new_requiresapproval", ScopeKeyField, "versionnumber")
            }) as RetrieveResponse)?.Entity;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (exception.Detail?.ErrorCode == unchecked((int)0x80060891))
        {
            return null;
        }
        if (row is not { LogicalName: AuthorityTable } || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>(CourseIdField) != courseId.ToString("D") ||
            row.GetAttributeValue<string>(ScopeKeyField) != $"{churchId:N}:{courseId:N}" ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: AccountTable } tenant || tenant.Id != churchId ||
            !row.TryGetAttributeValue<int>("new_capacity", out var capacity) || capacity <= 0 ||
            !row.TryGetAttributeValue<int>("new_reservedcount", out var reserved) || reserved < 0 || reserved > capacity)
            throw new InvalidOperationException(MissingKeyMessage);
        return row;
    }

    /// <summary>讀取課程端點所需完整欄位，不以 Entity 名稱或 SDK 物件離開 lease。</summary>
    private static ColumnSet CourseColumns() => new("new_name", "new_capacity", "new_feeamount", "new_enrollstart",
        "new_enrollend", "new_coursestatus", "new_require_sign_or_not", "new_display_list_or_not",
        "new_contact_new_disciple_lessons", "versionnumber");

    /// <summary>將兩個原列版本組成不透明的當次 CAS token。</summary>
    private static string CombinedVersion(Entity course, Entity authority) =>
        $"{Version(course)}|{Version(authority)}";

    /// <summary>依 Dataverse RowVersion 或 versionnumber 讀取可用的正整數版本。</summary>
    private static string Version(Entity row)
    {
        var value = row.RowVersion;
        if (value is null && row.TryGetAttributeValue<long>("versionnumber", out var number))
            value = number.ToString(CultureInfo.InvariantCulture);
        if (value is null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            throw new InvalidOperationException("The course record has no usable RowVersion.");
        return value;
    }

    /// <summary>只接受兩個正整數版本且無額外分隔，避免呼叫端偽造 CAS token。</summary>
    private static (string Course, string Authority) SplitVersion(string value)
    {
        var parts = value.Split('|');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var course) || course <= 0 ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var authority) || authority <= 0)
            throw new ArgumentException("The course RowVersion token is invalid.", nameof(value));
        return (parts[0], parts[1]);
    }

    /// <summary>辨識 Dataverse 權威版本衝突；其他交易錯誤與未知提交仍沿原例外回報。</summary>
    private static bool IsVersionConflict(FaultException<OrganizationServiceFault> exception) =>
        exception.Detail?.ErrorCode == ChangedVersion ||
        exception.Detail is ExecuteTransactionFault { ErrorCode: ChangedVersion };
}
