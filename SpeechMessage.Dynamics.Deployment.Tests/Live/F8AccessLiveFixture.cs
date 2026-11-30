/*
檔案整體說明
目的與定位：F8 SDK 實機案例的合成租戶與 T01 名額資料邊界，由 Live3P 編排者在驗證組織並持寫鎖後呼叫。
主要功能與流程：配發前將固定 T01 通道及有界名額投影成供寫前清冊存證的強型別快照，讀回 F12 清冊的租戶、角色、會友與角色指派。關閉前逐查正式主鍵、雙端 lookup、父範圍以及權限、邀請、申請與稽核集合，再委派既有 F12 清理。
使用邊界與維護：輸入只限核定的 B 線候選、當輪合成 LINE 格式識別與已驗證的獨占 SDK。這些識別不作為 LINE 操作或診斷內容；本檔不讀 LINE 憑證或建立 HTTP 用戶端。本檔只在當輪記憶體持有投影與合成識別；外層只能持久化不含合成 LINE 識別的名額快照。鎖和 SDK 由外層唯一管理。
失敗與驗證：任何分頁、正式 ID 重複、額外後代、對不上清冊或不完整名額會停止。已入場的同步 SDK 必須返回才認定取消或清理；未知結果保留清冊。清理後由外層取得新連線重驗正式 ID 與 T01 基線，離線範圍測試不能代替實機。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只讀取及驗證同一回合的 F12/T01 資料，不擁有 SDK 或鎖。</summary>
internal static class F8AccessLiveFixture
{
    internal const string Channel = "2012804957";
    private const int Free = 100000000;
    private const int Yes = 100000001;
    private const int No = 100000000;

    /// <summary>當輪釋放前後應一致的名額狀態；使用次數與歷史時刻屬合理累計而不作回滾。</summary>
    internal sealed record Slot(Guid Id, int Number, int State, Guid? Tenant, int Menus);

    /// <summary>固定測試通道及其正式 ID、狀態和全部名額；沒有 SDK 回應物件、使用者識別或憑證。</summary>
    internal sealed record Pool(Guid Id, string ChannelKey, string Product, int State, int Capacity, Slot[] Slots)
    {
        /// <summary>名額先依正式序號排序，再逐列比對欄位。只用於同輪寫前及清理後核對。</summary>
        internal bool Matches(Pool other) =>
            Id == other.Id && ChannelKey == other.ChannelKey && Product == other.Product &&
            State == other.State && Capacity == other.Capacity && Slots.SequenceEqual(other.Slots);
    }

    /// <summary>只有清冊與父子鏈都證明屬本輪者可交付編排者，合成名冊不跨回合重用。</summary>
    internal sealed record Tenant(TestTenantManifest Manifest, Guid MemberRole, Guid AdminRole,
        Guid Administrator, Guid? Member, Guid AdminMemberAssignment, Guid AdminAssignment, Guid SlotId);

    /// <summary>只接受精確 T01 的產品、營運狀態及完整容量；每個名額以正式主鍵區分。</summary>
    internal static Pool ReadPool(IOrganizationService service, bool before, CancellationToken ct)
    {
        var channel = Read(service, "new_linechannel", "new_channelid", Channel, 1, ct,
            "new_channelid", "new_product", "new_channelstatus", "new_capacity").Single();
        string? channelKey = channel.GetAttributeValue<string>("new_channelid");
        string? product = channel.GetAttributeValue<string>("new_product");
        int state = Choice(channel, "new_channelstatus");
        int capacity = Number(channel, "new_capacity");
        if (channelKey != Channel || product != "GoodShepherd2" || before && state != Yes || capacity != 20)
            throw F8AccessLiveScope.Rejected();
        var slots = Read(service, "new_channelslot", "new_channel", channel.Id, 20, ct,
            "new_channel", "new_slotnumber", "new_slotstatus", "new_tenant", "new_usedrichmenus");
        var states = slots.Select(row =>
        {
            if (Ref(row, "new_channel", "new_linechannel") != channel.Id) throw F8AccessLiveScope.Rejected();
            return new Slot(row.Id, Number(row, "new_slotnumber"), Choice(row, "new_slotstatus"),
                OptionalRef(row, "new_tenant", "account"), Number(row, "new_usedrichmenus"));
        }).OrderBy(row => row.Number).ToArray();
        if (!states.Select(slot => slot.Number).SequenceEqual(Enumerable.Range(1, 20)) ||
            before && states.Count(slot => slot.State == Free && slot.Tenant is null && slot.Menus == 0) < 2)
            throw F8AccessLiveScope.Rejected();
        return new Pool(channel.Id, channelKey, product, state, capacity, states);
    }

    /// <summary>建立前及清理後唯讀核對固定代碼，任何已存在或不完整資料都拒絕。</summary>
    internal static void RequireUnused(IOrganizationService service, string code, CancellationToken ct)
    {
        if (code is not ("c298" or "c299") || Read(service, "account", "new_tenantcode", code, 1, ct).Length != 0)
            throw F8AccessLiveScope.Rejected();
    }

    /// <summary>由正式清冊辨識角色和會友，確認同名資料按 ID 保留，並核對每個預期的角色與指派關係。</summary>
    internal static Tenant ReadTenant(IOrganizationService service, TestTenantManifest manifest, string adminUser, string? memberUser,
        CancellationToken ct)
    {
        if (manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed) throw F8AccessLiveScope.Rejected();
        var account = Read(service, "account", "new_tenantcode", manifest.Code, 1, ct,
            "new_tenantcode", "new_istenant", "new_istesttenant", "new_channelslot").Single();
        if (account.Id != manifest.TenantId || account.GetAttributeValue<string>("new_tenantcode") != manifest.Code ||
            Choice(account, "new_istenant") != Yes || Choice(account, "new_istesttenant") != Yes)
            throw F8AccessLiveScope.Rejected();
        var contacts = Read(service, "contact", "parentcustomerid", manifest.TenantId, 2, ct,
            "parentcustomerid", "new_lineid", "lastname");
        F8AccessLiveScope.RequireExactIds(contacts, Ids(manifest, "contact"));
        if (contacts.Any(row => Ref(row, "parentcustomerid", "account") != manifest.TenantId ||
            row.GetAttributeValue<string>("lastname") != "測試會友")) throw F8AccessLiveScope.Rejected();
        Guid admin = contacts.Single(row => row.GetAttributeValue<string>("new_lineid") == adminUser).Id;
        Guid? member = memberUser is null ? null : contacts.Single(row => row.GetAttributeValue<string>("new_lineid") == memberUser).Id;
        if (contacts.Length != (member is null ? 1 : 2) || admin == member) throw F8AccessLiveScope.Rejected();

        var roles = Read(service, "new_role", "new_tenantid", manifest.TenantId, 2, ct, "new_tenantid", "new_code", "new_isadmin");
        F8AccessLiveScope.RequireExactIds(roles, Ids(manifest, "new_role"));
        if (roles.Any(row => Ref(row, "new_tenantid", "account") != manifest.TenantId)) throw F8AccessLiveScope.Rejected();
        var adminRole = roles.Single(row => row.GetAttributeValue<string>("new_code") == "admin" && Choice(row, "new_isadmin") == Yes);
        var memberRole = roles.Single(row => row.GetAttributeValue<string>("new_code") == "member" && Choice(row, "new_isadmin") == No);
        var assignments = Assignments(service, manifest, ct);
        if (member.HasValue) _ = Assignment(member.Value, memberRole.Id);
        return new Tenant(manifest, memberRole.Id, adminRole.Id, admin, member,
            Assignment(admin, memberRole.Id), Assignment(admin, adminRole.Id), Ref(account, "new_channelslot", "new_channelslot"));

        Guid Assignment(Guid contact, Guid role) => assignments.Single(row =>
            Ref(row, "new_contactid", "contact") == contact && Ref(row, "new_roleid", "new_role") == role).Id;
    }

    /// <summary>以正式讀回確認唯一有效管理員不能移除。成員角色另可移除，保留管理員能力以便後續驗收。</summary>
    internal static void VerifyRemovalRule(IOrganizationService service, Tenant tenant, CancellationToken ct)
    {
        var assignments = Assignments(service, tenant.Manifest, ct).Select(row =>
            new RoleAssignment(row.Id, Ref(row, "new_contactid", "contact"), tenant.Manifest.TenantId,
                Ref(row, "new_roleid", "new_role") == tenant.AdminRole, Choice(row, "statecode") == 0)).ToArray();
        var admin = assignments.Single(row => row.AssignmentId == tenant.AdminAssignment);
        var member = assignments.Single(row => row.AssignmentId == tenant.AdminMemberAssignment);
        if (!admin.IsAdministrator || !admin.IsActive || !member.IsActive ||
            RoleAssignmentRule.CanRemoveAssignment(assignments, admin) ||
            !RoleAssignmentRule.CanRemoveAssignment(assignments, member)) throw F8AccessLiveScope.Rejected();
    }

    /// <summary>外層已精確清額外列。先驗同輪 ID 與無邀請才委派 F12，LINE 清理 callback 只驗當輪合成範圍。</summary>
    internal static Task CleanupAsync(IOrganizationService service, string root, Tenant tenant, bool revoked, string[] syntheticUsers,
        CancellationToken ct)
    {
        var manifest = tenant.Manifest;
        Guid id = manifest.TenantId;
        F8AccessLiveScope.RequireExactIds(Read(service, "contact", "parentcustomerid", id, 2, ct), Ids(manifest, "contact"));
        F8AccessLiveScope.RequireExactIds(Read(service, "new_role", "new_tenantid", id, 2, ct), Ids(manifest, "new_role"));
        F8AccessLiveScope.RequireExactIds(Read(service, "new_slotrequest", "new_tenant", id, 1, ct), Ids(manifest, "new_slotrequest"));
        F8AccessLiveScope.RequireExactIds(Assignments(service, manifest, ct, revoked ? tenant.AdminMemberAssignment : null),
            Ids(manifest, "new_roleassignment").Where(value => !revoked || value != tenant.AdminMemberAssignment));
        if (Read(service, "new_testinvite", "new_tenant", id, 0, ct).Length != 0 ||
            Read(service, "new_auditentry", "new_tenantid", id, 0, ct).Length != 0 ||
            Read(service, "new_rolepermission", "new_roleid", tenant.MemberRole, 0, ct).Length != 0 ||
            Read(service, "new_rolepermission", "new_roleid", tenant.AdminRole, 0, ct).Length != 0)
            throw F8AccessLiveScope.Rejected();

        return new TestTenantService(service, "goodshepherd20", "GoodShepherd2", root).CleanupAsync(manifest.Code,
            (channel, users, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (channel != Channel || users.Count != syntheticUsers.Length ||
                    !syntheticUsers.ToHashSet(StringComparer.Ordinal).SetEquals(users)) throw F8AccessLiveScope.Rejected();
                return Task.CompletedTask;
            }, ct);
    }

    /// <summary>由新租約核對該租戶、清冊所有正式 ID 與附加申請都不再存在。</summary>
    internal static void VerifyGone(IOrganizationService service, TestTenantManifest manifest, CancellationToken ct)
    {
        RequireUnused(service, manifest.Code, ct);
        foreach (var record in manifest.Records)
            RequireMissing(service, record.EntityLogicalName, record.Id, ct);
        _ = Read(service, "new_slotrequest", "new_tenant", manifest.TenantId, 0, ct);
        _ = Read(service, "new_channelslot", "new_tenant", manifest.TenantId, 0, ct);
    }

    /// <summary>以正式主鍵確認列已不存在，對分頁、假空或傳輸失敗皆拒絕。</summary>
    internal static void RequireMissing(IOrganizationService service, string table, Guid id, CancellationToken ct) =>
        _ = Read(service, table, table + "id", id, 0, ct);

    /// <summary>清冊預先指定當輪 ID，雙向掃描角色和會友才能查出額外或跨租戶指派。</summary>
    private static Entity[] Assignments(IOrganizationService service, TestTenantManifest manifest, CancellationToken ct, Guid? revoked = null)
    {
        const string table = "new_roleassignment";
        var roles = Ids(manifest, "new_role").ToHashSet();
        var contacts = Ids(manifest, "contact").ToHashSet();
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(table + "id", "new_contactid", "new_roleid", "statecode") };
        var candidates = query.Criteria.AddFilter(LogicalOperator.Or);
        candidates.AddCondition("new_contactid", ConditionOperator.In, contacts.Cast<object>().ToArray());
        candidates.AddCondition("new_roleid", ConditionOperator.In, roles.Cast<object>().ToArray());
        var rows = F8AccessLiveScope.Read(service, query, 3, ct);
        F8AccessLiveScope.RequireExactIds(rows, Ids(manifest, table).Where(value => value != revoked));
        if (rows.Any(row => !contacts.Contains(Ref(row, "new_contactid", "contact")) ||
            !roles.Contains(Ref(row, "new_roleid", "new_role")))) throw F8AccessLiveScope.Rejected();
        return rows;
    }

    /// <summary>精確單條件的已知 schema 查詢，明確投影正式主鍵，不使用名稱分組。</summary>
    internal static Entity[] Read(IOrganizationService service, string table, string field, object value, int maximum,
        CancellationToken ct, params string[] columns)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns.Prepend(table + "id").ToArray()) };
        query.Criteria.AddCondition(field, ConditionOperator.Equal, value);
        return F8AccessLiveScope.Read(service, query, maximum, ct);
    }

    /// <summary>只從 F12 的先驗清冊選本表識別，不用 SDK 回傳列重建預期集合。</summary>
    private static IEnumerable<Guid> Ids(TestTenantManifest manifest, string table) =>
        manifest.Records.Where(record => record.EntityLogicalName == table).Select(record => record.Id);

    /// <summary>傳回正確型別及正式非空主鍵的必要 lookup；錯誤的目標一律停止。</summary>
    internal static Guid Ref(Entity row, string field, string table) =>
        OptionalRef(row, field, table) ?? throw F8AccessLiveScope.Rejected();

    /// <summary>SDK 可省略 null lookup，其他資料必須為所得欄位規格且不可混淆實體型別。</summary>
    private static Guid? OptionalRef(Entity row, string field, string table) =>
        !row.Attributes.TryGetValue(field, out object? value) || value is null ? null :
        value is EntityReference reference && reference.LogicalName == table && reference.Id != Guid.Empty
            ? reference.Id : throw F8AccessLiveScope.Rejected();

    /// <summary>只接受正式實體的 choice 投影，避免將缺欄預設成合法狀態。</summary>
    private static int Choice(Entity row, string field) =>
        row.GetAttributeValue<OptionSetValue>(field)?.Value ?? throw F8AccessLiveScope.Rejected();

    /// <summary>整數投影必須明確存在且型別吻合，例如 0 次宮格使用不能從缺欄推論。</summary>
    private static int Number(Entity row, string field) =>
        row.Attributes.TryGetValue(field, out object? value) && value is int number ? number : throw F8AccessLiveScope.Rejected();
}
