/*
檔案整體說明
目的與定位：G2-5 課程目錄的 Dataverse 讀取轉接器，將已核身的會員教會範圍映射至正式課程純值。
主要流程：每次操作借用一個短期 SDK lease，由 WhoAmI 核對 goodshepherd20，再讀取該教會已核定課程權威列，
依權威列所指正式課程主鍵讀取課程名稱、名額、費用、報名期間、三態與審核旗標。所有列完成驗證後才發布唯讀集合。
使用邊界與不變條件：教會 ID 必須來自已驗 F3 scope，部署組織固定為核定測試組織。權威實體及其欄位目前依 CR-A-013 候選，
待線 C 發布讀回確認後才能宣稱與正式 metadata 相符。本檔不建立或修改 Dataverse 結構、不使用課程名稱作身分，
不保留 SDK entity、連線、會員資料或跨請求快取。Dataverse UserLocal 日期以 SDK 回傳的未指定 wall value 解讀為 UTC；Local kind 拒絕。
失敗處理與資源生命週期：錯誤教會、重複主鍵、欄位缺漏、未知選項、容量矛盾與時間格式錯誤均拒絕整份結果。
同步 SDK 完成後才釋放 lease；任何失敗由共用 lease helper 標記故障並確定歸還。合成 SDK 測試驗證查詢範圍、投影及釋放，
此離線結果不代表 goodshepherd20 實機讀回。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>以已驗教會權威列讀取正式課程，並只交付完成隔離與欄位驗證的不可變課程快照。</summary>
internal sealed class D365CourseCatalogReader(IDataverseConnectionManager manager) : ICourseCatalogReader
{
    private const string AuthorityTable = "new_gs2courseauthority";
    private const string CourseTable = "new_disciple_lessons";
    private const string AccountTable = "account";
    private const string ContactTable = "contact";
    private const string TenantField = "new_tenantid";
    private const string CourseIdField = "new_courseid";
    private const string CourseTypeField = "new_coursetype";
    private const string ScopeKeyField = "new_scopekey";
    private const string CapacityField = "new_capacity";
    private const string ReservedCountField = "new_reservedcount";
    private const int CourseType = 100000000;
    private const int IsTestTenant = 100000001;

    /// <summary>讀取特定已驗教會的有限課程目錄；Authority 與課程列皆重驗主鍵及教會歸屬。</summary>
    /// <param name="member">由伺服器核身及 F3 配發解析的單次會員範圍。</param>
    /// <param name="limit">呼叫端要求的最大列數，必須是正數且不超過 501。</param>
    /// <param name="ct">呼叫端取消權杖，於 SDK 呼叫前後檢查。</param>
    /// <returns>全部資料通過驗證後發布的唯讀課程集合。</returns>
    public Task<IReadOnlyList<CourseDefinition>> ReadAsync(CourseMemberScope member, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.ChurchId == Guid.Empty || member.ChannelId == Guid.Empty || member.ContactId == Guid.Empty ||
            limit is < 1 or > 501)
            throw new ArgumentException("A verified course scope and bounded result limit are required.", nameof(member));

        var rows = GoodShepherd2SchedulingCrmLease.Execute(manager, D365TenantApplicationAccountLookup.TestOrganizationId,
            service => ReadRows(service, member.ChurchId, limit, ct), ct);
        return Task.FromResult<IReadOnlyList<CourseDefinition>>(rows.AsReadOnly());
    }

    /// <summary>依 CR-A-013 authority 候選查詢教會課程，逐一讀取 authority 指定的正式主鍵。</summary>
    private static List<CourseDefinition> ReadRows(IOrganizationService service, Guid churchId, int limit, CancellationToken ct)
    {
        var query = new QueryExpression(AuthorityTable)
        {
            ColumnSet = new ColumnSet(TenantField, CourseTypeField, CourseIdField, CapacityField, ReservedCountField, ScopeKeyField),
            TopCount = limit
        };
        query.Criteria.AddCondition(TenantField, ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition(CourseTypeField, ConditionOperator.Equal, CourseType);
        var tenant = query.AddLink(AccountTable, TenantField, "accountid", JoinOperator.Inner);
        tenant.Columns = new ColumnSet(false);
        tenant.EntityAlias = "testtenant";
        tenant.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, IsTestTenant);
        tenant.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);

        var authorities = service.RetrieveMultiple(query).Entities;
        if (authorities.Count > limit)
            throw new InvalidOperationException("The course authority result exceeded its requested limit.");

        var courses = new List<CourseDefinition>(authorities.Count);
        var seen = new HashSet<Guid>();
        var verifiedCourseOwners = new HashSet<Guid>();
        foreach (var authority in authorities)
        {
            ct.ThrowIfCancellationRequested();
            if (authority.LogicalName != AuthorityTable || authority.Id == Guid.Empty ||
                authority.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: AccountTable } tenantReference ||
                tenantReference.Id != churchId || authority.GetAttributeValue<OptionSetValue>(CourseTypeField)?.Value != CourseType ||
                authority.GetAttributeValue<string>(CourseIdField) is not { } courseIdText ||
                !Guid.TryParseExact(courseIdText, "D", out var courseId) ||
                !string.Equals(courseIdText, courseId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                courseId == Guid.Empty || !seen.Add(courseId) ||
                !string.Equals(authority.GetAttributeValue<string>(ScopeKeyField), $"{churchId:N}:{courseId:N}", StringComparison.Ordinal) ||
                !authority.TryGetAttributeValue<int>(CapacityField, out var reservedCapacity) || reservedCapacity <= 0 ||
                !authority.TryGetAttributeValue<int>(ReservedCountField, out var reservedCount) || reservedCount < 0 || reservedCount > reservedCapacity)
                throw new InvalidOperationException("The course authority row is incomplete or outside the verified church.");

            var course = service.Retrieve(CourseTable, courseId, new ColumnSet("new_name", CapacityField,
                "new_feeamount", "new_enrollstart", "new_enrollend", "new_coursestatus", "new_require_sign_or_not",
                "new_display_list_or_not", "new_contact_new_disciple_lessons"));
            var owner = course.GetAttributeValue<EntityReference>("new_contact_new_disciple_lessons");
            if (owner is not { LogicalName: ContactTable } || owner.Id == Guid.Empty)
                throw new InvalidOperationException("The course row has no valid owning contact.");
            if (verifiedCourseOwners.Add(owner.Id))
            {
                var contact = service.Retrieve(ContactTable, owner.Id, new ColumnSet("parentcustomerid"));
                if (contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                    { LogicalName: AccountTable } parent || parent.Id != churchId)
                    throw new InvalidOperationException("The course owner is outside the verified church.");
            }
            if (course.GetAttributeValue<bool?>("new_display_list_or_not") != true)
                continue;
            var projected = Project(course, churchId);
            if (projected.Capacity != reservedCapacity)
                throw new InvalidOperationException("The course authority capacity does not match its course row.");
            courses.Add(projected);
        }
        return courses;
    }

    /// <summary>嚴格映射已發布課程三態及欄位，未知或缺少資料時不發布局部快照。</summary>
    internal static CourseDefinition Project(Entity row, Guid churchId)
    {
        var statusValue = row.GetAttributeValue<OptionSetValue>("new_coursestatus")?.Value;
        if (row.LogicalName != CourseTable || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>("new_name") is not { Length: > 0 and <= 120 } name || name.Any(char.IsControl) ||
            !row.TryGetAttributeValue<int>(CapacityField, out var capacity) || capacity <= 0 ||
            !row.TryGetAttributeValue<int>("new_feeamount", out var fee) || fee is < 0 or > 2_000_000 ||
            statusValue is not (100000000 or 100000001 or 100000002) ||
            row.GetAttributeValue<bool?>("new_require_sign_or_not") is not bool requiresApproval)
            throw new InvalidOperationException("The published course row is incomplete or invalid.");

        var from = ReadUserLocalUtc(row, "new_enrollstart");
        var until = ReadUserLocalUtc(row, "new_enrollend");
        if (until <= from)
            throw new InvalidOperationException("The course enrollment window is invalid.");

        var courseStatus = statusValue switch
        {
            100000000 => CourseStatus.Draft,
            100000001 => CourseStatus.Published,
            100000002 => CourseStatus.Ended,
            _ => throw new InvalidOperationException("The course status is unknown.")
        };
        return new CourseDefinition(row.Id, churchId, name, capacity, fee, from, until, courseStatus, requiresApproval);
    }

    /// <summary>把 Dataverse UserLocal 的 Unspecified wall value 按 SDK UTC 傳輸慣例轉成明確 UTC。</summary>
    private static DateTimeOffset ReadUserLocalUtc(Entity row, string field)
    {
        if (row.GetAttributeValue<DateTime?>(field) is not DateTime value || value.Kind == DateTimeKind.Local)
            throw new InvalidOperationException("The course date field is missing or has an unsupported time kind.");
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }
}
