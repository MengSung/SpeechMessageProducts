/*
檔案整體說明
目的與定位：以合成 Dataverse SDK 資料驗證 F8 實機協調者的清理候選，不接觸組織、租戶、網路或實機資源。
主要功能與流程：固定本輪正式主鍵、角色、會友、稽核事件及整秒時刻；注入缺列、分頁、重複主鍵、外來查詢範圍、
型別錯誤、跨租戶與不支援樂觀併行等故障。正向斷言只形成攜帶當次版本的條件刪除；修改輸入不影響已發布候選。
使用邊界與維護：每個測試呼叫各自建立並擁有可變的 SDK 列與 metadata，只有不可變合成識別值共用；測試方法返回
後便不再保留候選或可變輸入，沒有 I/O、額外工作或待排空資源。離線結果不代表伺服器已發布或執行任何刪除。
*/
using System;
using System.IO;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>用獨立的合成輸入保護 SDK 清理候選的完整範圍辨識、失敗關閉與版本保護。</summary>
public sealed class F8AccessLiveRowsTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Role = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Contact = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Target = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Event = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Other = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset EventTime = new(2026, 11, 29, 10, 11, 12, 789, TimeSpan.FromHours(8));

    /// <summary>只輸出目標的正式主鍵、類型與原版本，且候選無作用中 SDK 列或 lookup 參照。</summary>
    [Fact]
    public void Permission_UsesExactVersionAndDetachedTarget()
    {
        var permission = Permission();
        var rows = Rows("new_rolepermission", permission);
        var result = F8AccessLiveRows.CreatePermissionDelete(rows, Rows("new_role", RoleRow()), Target, Tenant, Role,
            "MemberInfo", 100000000, 100000002);
        Assert.Equal(6, permission.Attributes.Count);
        Assert.Same(permission, Assert.Single(rows.Entities));

        permission.Id = Other;
        permission.RowVersion = "18";
        ((EntityReference)permission["new_roleid"]).Id = Other;
        rows.Entities.Clear();

        AssertDelete(result, "new_rolepermission");
    }

    /// <summary>零筆、截斷、重複、外來正式主鍵及非 GUID 主鍵皆不可當作本輪資料。</summary>
    [Theory]
    [InlineData("no-row")]
    [InlineData("null-result")]
    [InlineData("no-id")]
    [InlineData("no-expected-id")]
    [InlineData("no-expected-role")]
    [InlineData("no-primary")]
    [InlineData("wrong-primary")]
    [InlineData("typed-primary")]
    [InlineData("wrong-id")]
    [InlineData("wrong-table")]
    [InlineData("wrong-collection")]
    [InlineData("more-records")]
    [InlineData("duplicate")]
    [InlineData("conflicting-exact-result")]
    public void Permission_RejectsUnprovedIdentity(string problem)
    {
        var row = Permission();
        EntityCollection? rows = Rows("new_rolepermission", row);
        Guid id = Target;
        Guid role = Role;
        switch (problem)
        {
            case "no-row": rows.Entities.Clear(); break;
            case "null-result": rows = null; break;
            case "no-id": row.Id = Guid.Empty; break;
            case "no-expected-id": id = Guid.Empty; break;
            case "no-expected-role": role = Guid.Empty; break;
            case "no-primary": row.Attributes.Remove("new_rolepermissionid"); break;
            case "wrong-primary": row["new_rolepermissionid"] = Other; break;
            case "typed-primary": row["new_rolepermissionid"] = Target.ToString("D"); break;
            case "wrong-id": row.Id = Other; break;
            case "wrong-table": row.LogicalName = "new_roleassignment"; break;
            case "wrong-collection": rows.EntityName = "new_roleassignment"; break;
            case "more-records": rows.MoreRecords = true; break;
            case "duplicate": rows.Entities.Add(Permission()); break;
            case "conflicting-exact-result":
                var foreign = Permission();
                foreign.Id = Other;
                foreign["new_rolepermissionid"] = Other;
                rows.Entities.Add(foreign);
                break;
        }
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreatePermissionDelete(rows, Rows("new_role", RoleRow()), id,
            Tenant, role, "MemberInfo", 100000000, 100000002));
    }

    /// <summary>不以名稱、空查詢或其他欄位推定版本，並拒絕非規範數字或溢位。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("017")]
    [InlineData("+17")]
    [InlineData("-17")]
    [InlineData("17 ")]
    [InlineData("18446744073709551616")]
    public void Permission_RejectsMissingOrMalformedVersion(string? version)
    {
        var row = Permission();
        row.RowVersion = version;
        row["versionnumber"] = 17L;
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreatePermissionDelete(Rows("new_rolepermission", row),
            Rows("new_role", RoleRow()), Target, Tenant, Role, "MemberInfo", 100000000, 100000002));
    }

    /// <summary>權限必須是本輪角色且完全符合經確認的功能、操作、範圍；裸數值不是 SDK choice。</summary>
    [Theory]
    [InlineData("feature")]
    [InlineData("operation")]
    [InlineData("invalid-operation")]
    [InlineData("scope")]
    [InlineData("invalid-scope")]
    [InlineData("missing-scope")]
    [InlineData("wrong-choice-type")]
    [InlineData("other-role")]
    [InlineData("wrong-role-type")]
    [InlineData("role-in-other-tenant")]
    [InlineData("role-wrong-parent-type")]
    [InlineData("role-wrong-primary")]
    [InlineData("role-more-records")]
    [InlineData("role-duplicate")]
    [InlineData("empty-tenant")]
    public void Permission_RejectsRoleOrPermissionScopeMismatch(string problem)
    {
        var row = Permission();
        var role = RoleRow();
        var roles = Rows("new_role", role);
        Guid tenant = Tenant;
        int operation = 100000000;
        int scope = 100000002;
        switch (problem)
        {
            case "feature": row["new_feature"] = "memberinfo"; break;
            case "operation": row["new_operation"] = new OptionSetValue(100000001); break;
            case "invalid-operation": row["new_operation"] = new OptionSetValue(operation = 100000004); break;
            case "scope": row["new_scope"] = new OptionSetValue(100000000); break;
            case "invalid-scope": row["new_scope"] = new OptionSetValue(scope = 100000003); break;
            case "missing-scope": row.Attributes.Remove("new_scope"); break;
            case "wrong-choice-type": row["new_scope"] = scope; break;
            case "other-role": row["new_roleid"] = new EntityReference("new_role", Other); break;
            case "wrong-role-type": row["new_roleid"] = new EntityReference("contact", Role); break;
            case "role-in-other-tenant": role["new_tenantid"] = new EntityReference("account", Other); break;
            case "role-wrong-parent-type": role["new_tenantid"] = new EntityReference("contact", Tenant); break;
            case "role-wrong-primary": role["new_roleid"] = Other; break;
            case "role-more-records": roles.MoreRecords = true; break;
            case "role-duplicate": roles.Entities.Add(RoleRow()); break;
            case "empty-tenant":
                tenant = Guid.Empty;
                role["new_tenantid"] = new EntityReference("account", Guid.Empty);
                break;
        }
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreatePermissionDelete(Rows("new_rolepermission", row),
            roles, Target, tenant, Role, "MemberInfo", operation, scope));
    }

    /// <summary>同租戶角色及會友兩端都驗證完成後，才形成指定指派的單筆條件刪除。</summary>
    [Fact]
    public void Assignment_UsesExactVersionForBothEndsInTenant()
    {
        var result = F8AccessLiveRows.CreateAssignmentDelete(Rows("new_roleassignment", Assignment()), Rows("new_role", RoleRow()),
            Rows("contact", ContactRow()), Target, Tenant, Role, Contact);
        AssertDelete(result, "new_roleassignment");
    }

    /// <summary>以兩個方向錯接 lookup 與父租戶故障驗證，已匹配其中一端也不能發布。</summary>
    [Theory]
    [InlineData("other-role")]
    [InlineData("other-contact")]
    [InlineData("wrong-contact-type")]
    [InlineData("contact-other-tenant")]
    [InlineData("contact-wrong-parent-type")]
    [InlineData("contact-wrong-primary")]
    [InlineData("contact-more-records")]
    [InlineData("role-other-tenant")]
    [InlineData("empty-contact")]
    public void Assignment_RejectsEitherEndOutsideFixture(string problem)
    {
        var row = Assignment();
        var role = RoleRow();
        var contact = ContactRow();
        var contacts = Rows("contact", contact);
        Guid contactId = Contact;
        switch (problem)
        {
            case "other-role": row["new_roleid"] = new EntityReference("new_role", Other); break;
            case "other-contact": row["new_contactid"] = new EntityReference("contact", Other); break;
            case "wrong-contact-type": row["new_contactid"] = new EntityReference("account", Contact); break;
            case "contact-other-tenant": contact["parentcustomerid"] = new EntityReference("account", Other); break;
            case "contact-wrong-parent-type": contact["parentcustomerid"] = new EntityReference("contact", Tenant); break;
            case "contact-wrong-primary": contact["contactid"] = Other; break;
            case "contact-more-records": contacts.MoreRecords = true; break;
            case "role-other-tenant": role["new_tenantid"] = new EntityReference("account", Other); break;
            case "empty-contact": contactId = Guid.Empty; break;
        }
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreateAssignmentDelete(Rows("new_roleassignment", row),
            Rows("new_role", role), contacts, Target, Tenant, Role, contactId));
    }

    /// <summary>稽核刪除使用資料庫正式列 ID 而非事件或主體，並比對遮罩結果與 UTC 整秒。</summary>
    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Unspecified)]
    public void Audit_UsesStableRowAndMaskedContent(DateTimeKind kind)
    {
        var row = Audit();
        row["new_at"] = new DateTime(2026, 11, 29, 2, 11, 12, kind);
        var result = F8AccessLiveRows.CreateAuditDelete(Rows("new_auditentry", row), Rows("contact", ContactRow()), Target, Snapshot());
        AssertDelete(result, "new_auditentry");
    }

    /// <summary>使用非敏感欄位確認 Dataverse 省略 null 投影仍可比對，不把空白或空字串當成 null。</summary>
    [Fact]
    public void Audit_AcceptsOmittedNullButNotEmptyString()
    {
        var row = Audit();
        row["new_field"] = "preferredlanguage";
        row.Attributes.Remove("new_before");
        row["new_after"] = "zh-TW";
        var expected = Snapshot() with { Field = "preferredlanguage", Before = null, After = "zh-TW" };
        AssertDelete(F8AccessLiveRows.CreateAuditDelete(Rows("new_auditentry", row), Rows("contact", ContactRow()), Target, expected),
            "new_auditentry");

        row["new_before"] = "";
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreateAuditDelete(Rows("new_auditentry", row),
            Rows("contact", ContactRow()), Target, expected));
    }

    /// <summary>即使事件鍵相符，仍逐一注入主體、操作者、關聯、時間與前後值差異，確認絕不產生候選。</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("event")]
    [InlineData("empty-event")]
    [InlineData("primary-is-event")]
    [InlineData("tenant")]
    [InlineData("tenant-type")]
    [InlineData("actor")]
    [InlineData("actor-type")]
    [InlineData("actor-other-tenant")]
    [InlineData("subject-type")]
    [InlineData("subject-id")]
    [InlineData("empty-subject")]
    [InlineData("field")]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("correlation")]
    [InlineData("at-second")]
    [InlineData("at-fraction")]
    [InlineData("at-local")]
    [InlineData("at-type")]
    public void Audit_RejectsPartialOrConflictingContent(string problem)
    {
        var row = Audit();
        var actor = ContactRow();
        var expected = Snapshot();
        switch (problem)
        {
            case "name": row["new_name"] = "Other"; break;
            case "event": row["new_eventid"] = Other.ToString("D"); break;
            case "empty-event":
                expected = expected with { Event = Guid.Empty };
                row["new_eventid"] = Guid.Empty.ToString("D");
                break;
            case "primary-is-event":
                row.Id = Event;
                row["new_auditentryid"] = Event;
                break;
            case "tenant": row["new_tenantid"] = new EntityReference("account", Other); break;
            case "tenant-type": row["new_tenantid"] = new EntityReference("contact", Tenant); break;
            case "actor": row["new_actorcontactid"] = new EntityReference("contact", Other); break;
            case "actor-type": row["new_actorcontactid"] = new EntityReference("account", Contact); break;
            case "actor-other-tenant": actor["parentcustomerid"] = new EntityReference("account", Other); break;
            case "subject-type": row["new_entity"] = "account"; break;
            case "subject-id": row["new_recordid"] = Other.ToString("D"); break;
            case "empty-subject":
                expected = expected with { Subject = Guid.Empty };
                row["new_recordid"] = Guid.Empty.ToString("D");
                break;
            case "field": row["new_field"] = "new_other"; break;
            case "before": row["new_before"] = "synthetic-unmasked"; break;
            case "after": row.Attributes.Remove("new_after"); break;
            case "correlation": row["new_correlationid"] = "different-case"; break;
            case "at-second": row["new_at"] = new DateTime(2026, 11, 29, 2, 11, 13, DateTimeKind.Utc); break;
            case "at-fraction": row["new_at"] = new DateTime(2026, 11, 29, 2, 11, 12, 1, DateTimeKind.Utc); break;
            case "at-local": row["new_at"] = new DateTime(2026, 11, 29, 2, 11, 12, DateTimeKind.Local); break;
            case "at-type": row["new_at"] = "2026-11-29T02:11:12Z"; break;
        }
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.CreateAuditDelete(Rows("new_auditentry", row),
            Rows("contact", actor), Target, expected));
    }

    /// <summary>實機編排只有收到三張正確表的已發布主鍵與明確支援值，才能繼續任何 fixture 寫入。</summary>
    [Fact]
    public void Metadata_RequiresAllThreeExactPublishedCapabilities() =>
        F8AccessLiveRows.RequirePublishedDeleteSupport(Metadata("new_rolepermission"), Metadata("new_roleassignment"),
            Metadata("new_auditentry"));

    /// <summary>任一表缺 metadata、錯投影、主鍵錯誤或未證明支援條件刪除時，都必須拒絕整輪。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("wrong-table")]
    [InlineData("wrong-primary")]
    [InlineData("false")]
    [InlineData("unknown")]
    public void Metadata_RejectsMissingOrUnsupportedTable(string problem)
    {
        var permission = Metadata("new_rolepermission");
        var assignment = Metadata("new_roleassignment");
        var audit = Metadata("new_auditentry");
        Assert.Throws<InvalidDataException>(() => F8AccessLiveRows.RequirePublishedDeleteSupport(
            problem == "false" ? Metadata("new_rolepermission", supported: false) : permission,
            problem == "wrong-table" ? Metadata("new_rolepermission") :
                problem == "unknown" ? Metadata("new_roleassignment", supported: null) : assignment,
            problem == "missing" ? null :
                problem == "wrong-primary" ? Metadata("new_auditentry", primary: "new_eventid") : audit));
    }

    /// <summary>驗證 SDK 請求只持有正式列的條件版本，未附加商務鍵、別名或其他可變輸入。</summary>
    private static void AssertDelete(DeleteRequest request, string table)
    {
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
        Assert.Equal(table, request.Target.LogicalName);
        Assert.Equal(Target, request.Target.Id);
        Assert.Equal("17", request.Target.RowVersion);
        Assert.Empty(request.Target.KeyAttributes);
        Assert.Null(request.Target.Name);
    }

    /// <summary>每次配置獨立模擬查詢頁，避免不同測試之間共用可變 SDK 列。</summary>
    private static EntityCollection Rows(string table, params Entity[] rows) => new(rows) { EntityName = table };

    /// <summary>合成 SDK 列同時攜帶伺服器主鍵欄與 SDK Id，便於分別注入故障。</summary>
    private static Entity Row(string table, Guid id) => new(table, id) { RowVersion = "17", [table + "id"] = id };

    /// <summary>本輪角色的真實父 lookup 結構，不會把任意租戶代號視為帳戶主鍵。</summary>
    private static Entity RoleRow()
    {
        var row = Row("new_role", Role);
        row["new_tenantid"] = new EntityReference("account", Tenant);
        return row;
    }

    /// <summary>本輪會友掛於本輪 Account；不建立名稱、LINE 身分或其他個人資料。</summary>
    private static Entity ContactRow()
    {
        var row = Row("contact", Contact);
        row["parentcustomerid"] = new EntityReference("account", Tenant);
        return row;
    }

    /// <summary>組成含完整 alternate key 的合成資料，不拿顯示名稱當作識別。</summary>
    private static Entity Permission()
    {
        var row = Row("new_rolepermission", Target);
        row["new_name"] = "Repeated display name";
        row["new_roleid"] = new EntityReference("new_role", Role);
        row["new_feature"] = "MemberInfo";
        row["new_operation"] = new OptionSetValue(100000000);
        row["new_scope"] = new OptionSetValue(100000002);
        return row;
    }

    /// <summary>兩端同屬本輪 fixture，刻意保留各自型別以測試不相容 lookup。</summary>
    private static Entity Assignment()
    {
        var row = Row("new_roleassignment", Target);
        row["new_roleid"] = new EntityReference("new_role", Role);
        row["new_contactid"] = new EntityReference("contact", Contact);
        return row;
    }

    /// <summary>手工建構與實際 AuditLog 投影相同的持久欄位，時刻不取系統時鐘。</summary>
    private static Entity Audit()
    {
        var row = Row("new_auditentry", Target);
        row["new_name"] = "Audit";
        row["new_tenantid"] = new EntityReference("account", Tenant);
        row["new_eventid"] = Event.ToString("D");
        row["new_actorcontactid"] = new EntityReference("contact", Contact);
        row["new_entity"] = "contact";
        row["new_recordid"] = Contact.ToString("D");
        row["new_field"] = "new_token";
        row["new_before"] = "***";
        row["new_after"] = "***";
        row["new_correlationid"] = "f8-live-synthetic";
        row["new_at"] = new DateTime(2026, 11, 29, 2, 11, 12, DateTimeKind.Utc);
        return row;
    }

    /// <summary>待比對契約由案例獨立指定，來源不是要驗證的可變查詢結果。</summary>
    private static F8AccessLiveRows.AuditSnapshot Snapshot() =>
        new(Tenant, Event, Contact, "contact", Contact, "new_token", "***", "***", "f8-live-synthetic", EventTime);

    /// <summary>和現有部署測試相同，僅在合成 SDK 回應填入序列化 setter；正式程式不使用反射。</summary>
    private static EntityMetadata Metadata(string table, string? primary = null, bool? supported = true)
    {
        var metadata = new EntityMetadata { LogicalName = table };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(metadata, primary ?? table + "id");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, supported);
        return metadata;
    }
}
