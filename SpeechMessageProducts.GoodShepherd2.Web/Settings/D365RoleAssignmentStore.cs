/*
檔案整體說明
目的與定位：供 G1-6 權限管理在已驗組織的 D365 租約內授予或停用正式 F8 角色指派。
主要功能與流程：確認操作者、目標會友及角色屬同一教會。先取得教會指派世代，再讀有效管理員名冊。
世代條件更新（或唯一鍵首次新增）、指派異動、稽核及單一會友的宮格同步意圖在同一交易提交，
避免兩筆撤權同時使用同一名冊，也保留提交後重啟可查的同步來源。
授予以已發布的會友與角色組合鍵查回；新建及重新啟用分開授權。原狀態已一致時只回讀，
並確認同會友的原事件仍待同步才允許續派，避免舊操作替已完成或新事件派工。
HTTP 票證固定核發當時的角色世代。世代已前進時只允許讀回已相符的狀態，禁止舊確認修改較新的指派。
使用邊界與維護：此方法只保護使用同一教會世代的寫入端。其他會改變管理員資格的產品寫入須先接上此契約，
才能啟用管理入口。F8 授權與固定組織由 Host 先核對。只借用原 SDK，不保留跨請求狀態。
同步提交完整排空才返回，由 Host 歸還租約。未確認結果保留原例外及稽核事件供後續查證，不自行重送。
每教會每位會友只保存最新一筆意圖，只含正式識別，不保存角色結果或 SDK。F4 消費時須另驗當前權威。
*/
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>使用既有教會設定替代鍵與列版本保護同教會指派異動，不修改 D365 結構。</summary>
internal static class D365RoleAssignmentStore
{
    /// <summary>產品內部指派世代，透過既有教會與設定鍵唯一性互斥，不是管理表單欄位。</summary>
    internal const string RevisionKey = "role-assignment-revision";

    /// <summary>
    /// 在已驗的同教會範圍內首次授予或重新啟用指派。呼叫端已針對指定操作取得 F8 教會級權限。
    /// 已啟用時只回原主鍵與原事件的待辦判定；版本衝突保留原帳並由呼叫端查證。
    /// </summary>
    internal static (Guid AssignmentId, bool NeedsMenuSync) Grant(IOrganizationService service, Guid organizationId, Actor actor, Guid memberId, Guid roleId,
        bool reactivate, Guid eventId, DateTimeOffset at, CancellationToken ct, int? expectedRevision = null)
    {
        if (memberId == Guid.Empty || roleId == Guid.Empty)
            throw new TenantSettingsPermissionDeniedException();

        var (revision, currentRevision) = PrepareRevision(service, organizationId, actor, eventId, at, ct);
        var member = new Actor(memberId, actor.TenantId, actor.Product);
        D365TenantSettingsStore.VerifyActor(service, member);
        if (!ReadRole(service, actor, roleId, ct).Active)
            throw new TenantSettingsPermissionDeniedException();
        D365TenantSettingsStore.VerifyPublishedKey(service, D365RoleDirectory.AssignmentEntityName,
            "new_ak_roleassignment", "new_roleid", requireConcurrency: reactivate, scopeField: "new_contactid");
        ct.ThrowIfCancellationRequested();

        var query = new QueryExpression(D365RoleDirectory.AssignmentEntityName)
        {
            ColumnSet = new ColumnSet("new_contactid", "new_roleid", "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, memberId);
        query.Criteria.AddCondition("new_roleid", ConditionOperator.Equal, roleId);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("角色指派組合鍵回傳重複或不完整的資料。");

        var existing = result.Entities.SingleOrDefault();
        if (result.Entities.Count == 1 &&
            (existing is not { LogicalName: D365RoleDirectory.AssignmentEntityName } || existing.Id == Guid.Empty ||
             existing.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var existingMember } ||
             existingMember != memberId ||
             existing.GetAttributeValue<EntityReference>("new_roleid") is not { LogicalName: D365RoleDirectory.EntityName, Id: var existingRole } ||
             existingRole != roleId || existing.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 or 1 }))
            throw new InvalidOperationException("角色指派讀回的正式識別或狀態不符。");

        if (existing?.GetAttributeValue<OptionSetValue>("statecode").Value == 0)
        {
            var pending = RoleMenuSyncIntentStore.IsPendingEvent(service, member.TenantId, memberId, eventId, ct);
            VerifyMembers(service, actor, member, ct);
            return (existing.Id, pending);
        }
        if (expectedRevision is int expected && expected != currentRevision ||
            reactivate != (existing is not null) || (existing is not null && !IsVersion(existing.RowVersion)))
        {
            VerifyMembers(service, actor, member, ct);
            throw new TenantSettingVersionConflictException();
        }

        var id = existing?.Id ?? Guid.NewGuid();
        OrganizationRequest mutation = existing is null
            ? new CreateRequest
            {
                Target = new Entity(D365RoleDirectory.AssignmentEntityName, id)
                {
                    ["new_name"] = "教會角色指派",
                    ["new_contactid"] = new EntityReference("contact", memberId),
                    ["new_roleid"] = new EntityReference(D365RoleDirectory.EntityName, roleId)
                }
            }
            : ChangeState(id, existing.RowVersion, 0);
        var sync = PrepareMenuSync(service, organizationId, member, eventId, ct);
        VerifyMembers(service, actor, member, ct);
        Commit(service, revision, mutation, SettingsAuditWriter.PrepareRoleGrant(actor, eventId, at, id, reactivate), sync, ct);
        return (id, true);
    }

    /// <summary>
    /// 停用正式指派並加入同筆稽核。只接已授權操作者及固定組織。一旦進入提交，等待 SDK 返回，
    /// 保留真正的錯誤及未知狀態給呼叫端以原事件查證。只在仍須同步時交付已驗會友 ID，不保留租約或狀態。
    /// </summary>
    internal static Guid? Revoke(IOrganizationService service, Guid organizationId, Actor actor, Guid assignmentId,
        Guid eventId, DateTimeOffset at, CancellationToken ct, int? expectedRevision = null)
    {
        if (assignmentId == Guid.Empty)
            throw new TenantSettingsPermissionDeniedException();

        var (revision, currentRevision) = PrepareRevision(service, organizationId, actor, eventId, at, ct);
        ct.ThrowIfCancellationRequested();
        var assignment = service.Retrieve(D365RoleDirectory.AssignmentEntityName, assignmentId,
            new ColumnSet("new_contactid", "new_roleid", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (assignment is not { LogicalName: D365RoleDirectory.AssignmentEntityName } || assignment.Id != assignmentId ||
            assignment.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var memberId } ||
            memberId == Guid.Empty ||
            assignment.GetAttributeValue<EntityReference>("new_roleid") is not { LogicalName: D365RoleDirectory.EntityName, Id: var roleId } ||
            roleId == Guid.Empty || assignment.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 or 1 })
            throw new TenantSettingsPermissionDeniedException();

        var member = new Actor(memberId, actor.TenantId, actor.Product);
        D365TenantSettingsStore.VerifyActor(service, member);
        var role = ReadRole(service, actor, roleId, ct);

        if (assignment.GetAttributeValue<OptionSetValue>("statecode").Value == 1)
        {
            var pending = RoleMenuSyncIntentStore.IsPendingEvent(service, member.TenantId, memberId, eventId, ct);
            VerifyMembers(service, actor, member, ct);
            return pending ? memberId : null;
        }
        if (expectedRevision is int expected && expected != currentRevision || !IsVersion(assignment.RowVersion))
            throw new TenantSettingVersionConflictException();
        if (role.Active && role.Administrator)
            RoleRevocationGuard.RequireRemainingAdministrator(service, actor.TenantId, assignment.Id, ct);

        var sync = PrepareMenuSync(service, organizationId, member, eventId, ct);
        VerifyMembers(service, actor, member, ct);
        Commit(service, revision, ChangeState(assignmentId, assignment.RowVersion, 1),
            SettingsAuditWriter.PrepareRoleRevocation(actor, eventId, at, assignmentId), sync, ct);
        return memberId;
    }

    /// <summary>
    /// 以同教會與正式會友為固定設定鍵，保存最新異動事件。進入交易前只讀一次，沿用既有列版本，
    /// 覆寫前以取件契約確認原列的會友、事件及 JSON 版本。意圖只代表待重新評估，未保存已核准的角色或 Channel。
    /// </summary>
    private static OrganizationRequest PrepareMenuSync(IOrganizationService service, Guid organizationId, Actor member,
        Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = RoleMenuSyncIntentStore.SettingKey(member.ContactId);
        var row = D365TenantSettingsStore.ReadCurrent(service, member.TenantId, key);
        ct.ThrowIfCancellationRequested();
        var previousVersion = row is null ? 0 : RoleMenuSyncIntentStore.ValidateForReplacement(row, member.TenantId);
        if (previousVersion == int.MaxValue)
            throw new TenantSettingVersionConflictException();

        var version = previousVersion + 1;
        var value = new TenantSettingValue(organizationId, member.TenantId, key, version,
            JsonSerializer.Serialize(new { version, value = new { contactId = member.ContactId, eventId } }));
        var write = D365TenantSettingsStore.PrepareSettingRequest(row, value, out _);
        if (write is UpdateRequest update)
        {
            update.Target["statecode"] = new OptionSetValue(0);
            update.Target["statuscode"] = new OptionSetValue(-1);
        }
        return write;
    }

    /// <summary>同一借用租約只讀正式角色及其教會歸屬，未知旗標拒絕授予或撤權。</summary>
    private static (bool Active, bool Administrator) ReadRole(IOrganizationService service, Actor actor, Guid roleId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var role = service.Retrieve(D365RoleDirectory.EntityName, roleId, new ColumnSet("new_tenantid", "new_isadmin", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (role is not { LogicalName: D365RoleDirectory.EntityName } || role.Id != roleId ||
            role.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != actor.TenantId || role.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 or 1 } state ||
            role.GetAttributeValue<OptionSetValue>("new_isadmin") is not { Value: 100000000 or 100000001 } admin)
            throw new TenantSettingsPermissionDeniedException();
        return (state.Value == 0, admin.Value == 100000001);
    }

    /// <summary>在讀取候選資料前準備同教會世代的新列或條件更新，使所有參與協定的寫入共用一個版本邊界。</summary>
    private static (OrganizationRequest Write, int Current) PrepareRevision(IOrganizationService service, Guid organizationId, Actor actor,
        Guid eventId, DateTimeOffset at, CancellationToken ct)
    {
        if (organizationId == Guid.Empty || actor.Product != GoodShepherd2Product.Name || actor.TenantId == Guid.Empty ||
            actor.ContactId == Guid.Empty || eventId == Guid.Empty || at.UtcDateTime.Year < 1753)
            throw new TenantSettingsPermissionDeniedException();

        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
            "new_ak_tenantsetting", "new_settingkey", requireConcurrency: true);
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, "new_auditentry", "new_ak_auditevent", "new_eventid", requireConcurrency: false);
        ct.ThrowIfCancellationRequested();

        var revision = D365TenantSettingsStore.ReadCurrent(service, actor.TenantId, RevisionKey);
        var previousVersion = ValidateRevision(revision);
        var version = previousVersion + 1;
        var value = new TenantSettingValue(organizationId, actor.TenantId, RevisionKey, version, RevisionJson(version));
        return (D365TenantSettingsStore.PrepareSettingRequest(revision, value, out _), previousVersion);
    }

    /// <summary>核發票證只讀同教會世代，返回前再次核對操作者歸屬。檢查結果不代替提交時的 F8 與交易條件。</summary>
    internal static int ReadRevisionForTicket(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var revision = ValidateRevision(D365TenantSettingsStore.ReadCurrent(service, actor.TenantId, RevisionKey));
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        ct.ThrowIfCancellationRequested();
        return revision;
    }

    /// <summary>未建立世代列時回零。已存在的列須有正式版本及吻合的值，錯誤與溢位都拒絕核發或寫入。</summary>
    private static int ValidateRevision(Entity? revision)
    {
        var version = revision?.GetAttributeValue<int>("new_settingversion") ?? 0;
        if (version == int.MaxValue || revision is not null &&
            (!IsVersion(revision.RowVersion) || revision.GetAttributeValue<string>("new_value") != RevisionJson(version)))
            throw new TenantSettingVersionConflictException();
        return version;
    }

    /// <summary>在最後讀回後重驗當次操作者及不同的目標會友，取消或轉籍時不送出交易。</summary>
    private static void VerifyMembers(IOrganizationService service, Actor actor, Actor member, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        if (member.ContactId != actor.ContactId)
        {
            ct.ThrowIfCancellationRequested();
            D365TenantSettingsStore.VerifyActor(service, member);
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>沿已核對的列版本變更啟用狀態，狀態原因交由 D365 使用目標狀態的預設值。</summary>
    private static UpdateRequest ChangeState(Guid assignmentId, string version, int state) => new()
    {
        Target = new Entity(D365RoleDirectory.AssignmentEntityName, assignmentId)
        {
            RowVersion = version,
            ["statecode"] = new OptionSetValue(state),
            ["statuscode"] = new OptionSetValue(-1)
        },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
    };

    /// <summary>版本、指派、稽核及同步意圖按順序進入同一交易。未知提交保留原例外，不自動重跑。</summary>
    private static void Commit(IOrganizationService service, OrganizationRequest revision, OrganizationRequest mutation,
        CreateRequest audit, OrganizationRequest sync, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { ReturnResponses = false, Requests = new() { revision, mutation, audit, sync } })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("缺少角色指派交易的確認結果。");
    }

    /// <summary>只接受 D365 回傳的非零正式列版本，不使用顯示值或呼叫端版本代替。</summary>
    private static bool IsVersion(string? version) => version is { Length: >= 1 and <= 20 } && version[0] != '0' &&
        ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    /// <summary>世代列僅保存同版號的固定內容，不複製角色、會友或請求資料。</summary>
    private static string RevisionJson(int version) => FormattableString.Invariant($"{{\"version\":{version},\"value\":{{}}}}");
}
