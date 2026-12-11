/*
 * 檔案整體說明
 * 目的與定位：G1-5 管理員邀請兌換的 Dataverse 權威資料端，實作 Core 的 IAdminBindingStore。
 * 主要流程：固定 goodshepherd20 並以 F3 權威核對同教會目前 Channel，讀取本次原邀請、伺服器原事件及帳戶 RowVersion，
 * 把帳戶既有 new_channelslot 同值 CAS、Contact 綁定、管理員角色指派、邀請 RowVersion 耗用、同主體失敗窗口清除及唯一 new_auditentry
 * 放進同一 ExecuteTransactionRequest。成功兌換會推進帳戶版本並觸發該列既有更新／稽核管線，交易後按原邀請／事件及窗口狀態讀回。
 * 使用邊界與不變條件：教會、Channel、InviteId、LINE 主體與操作識別只接受伺服器已驗證的兌換回執；
 * 同教會同 LINE 主體重複、異教會綁定、邀請用途／期限／Channel 不符、角色歧義或已撤銷均 fail closed。
 * D365 欄位與 CR-A-007、CX-024 候選一致，仍須以本輪發布 metadata／LiveGS2 回執確認。
 * 失敗處理與資源生命週期：每次同步 SDK 操作借用一個 Host 擁有的短期 lease，WhoAmI 驗證固定組織，
 * 完成後確定歸還。交易內帳戶 CAS 與 F3 改派競爭時整筆回滾；未知交易結果只按同一邀請及原 operationId 讀回，
 * 無法證明完整同案成功則保留原例外。帳戶版本／更新管線的實機形狀仍須 LiveGS2 驗證。
 * 本檔不保留 LINE 身分、Entity、SDK、租約、跨請求快取或背景工作。合成測試驗證同案交易形狀及隔離，
 * LiveGS2 測試另驗發布欄位、Contact、角色、配發及稽核，不以離線測試冒充實機結果。
 */
using System.Buffers;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Hosting;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>以固定組織及當前 F3 配發完成管理員 Contact 綁定，原邀請與權限稽核同交易提交。</summary>
internal sealed class D365AdminBindingStore(IDataverseConnectionManager manager, MenuJobChannelAuthority channels,
    SchedulingOptions deployment, TimeProvider timeProvider) : IAdminBindingStore
{
    private const string Account = "account";
    private const string Contact = "contact";
    private const string Invite = "new_memberinvite";
    private const string Role = "new_role";
    private const string Assignment = "new_roleassignment";
    private const string Audit = "new_auditentry";
    private const string BindingKey = "new_gs2linebindingkey";
    private const int AdministratorPurpose = 100000000;
    private const string AdministratorRoleCode = "admin";
    private const string Product = "GoodShepherd2";
    private const int VersionMismatch = unchecked((int)0x80060882);
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    /// <summary>重驗 F3 與原兌換；首次以同一交易建立綁定、角色、原邀請耗用及稽核。</summary>
    /// <param name="redemption">由已驗證 Webhook 取得的原邀請、教會、Channel 與 LINE 主體。</param>
    /// <param name="ct">當次 webhook cancellation token。</param>
    /// <returns>完整權威讀回的綁定，或不符合業務前置條件時回 null。</returns>
    public Task<AdminBindingReceipt?> EnsureBindingAsync(AdminInviteRedemption redemption, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        ct.ThrowIfCancellationRequested();
        if (deployment.Product != Product || deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            redemption.ChurchId == Guid.Empty || redemption.ChannelId == Guid.Empty || redemption.InviteId == Guid.Empty ||
            redemption.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(redemption.SourceWebhookEventId) ||
            !IsValidLineUser(redemption.LineUserId))
            return Task.FromResult<AdminBindingReceipt?>(null);

        if (channels.ResolveCurrent(new JobScope(Product, deployment.OrganizationId, redemption.ChurchId), ct) is not
            { Id: var currentChannel } || currentChannel != redemption.ChannelId)
            return Task.FromResult<AdminBindingReceipt?>(null);

        try
        {
            var receipt = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => EnsureInTransaction(service, redemption, ct), ct);
            return Task.FromResult(receipt);
        }
        catch (FaultException<OrganizationServiceFault> conflict) when
            (conflict.Detail is ExecuteTransactionFault { FaultedRequestIndex: 0, ErrorCode: VersionMismatch })
        {
            return Task.FromResult<AdminBindingReceipt?>(null);
        }
        catch (Exception operationFailure)
        {
            if (ct.IsCancellationRequested) ExceptionDispatchInfo.Capture(operationFailure).Throw();

            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ReadCompletedBinding(service, redemption, ct), ct);
                if (recovered is not null) return Task.FromResult<AdminBindingReceipt?>(recovered);
            }
            catch (Exception readbackFailure)
            {
                ExceptionReporting.Report(readbackFailure, "GoodShepherd2.AdminBinding.ReadbackAfterUnknown",
                    CancellationToken.None);
            }

            ExceptionDispatchInfo.Capture(operationFailure).Throw();
            throw;
        }
    }

    /// <summary>在同一 SDK lease 讀取完整候選，提交前再核對配發並建立單一原子交易。</summary>
    private AdminBindingReceipt? EnsureInTransaction(IOrganizationService service, AdminInviteRedemption redemption,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var context = ReadContext(service, redemption, now, ct);
        if (context is null) return null;

        var role = ReadUnique(service, Role, new ColumnSet("new_tenantid", "new_code", "new_isadmin", "statecode"),
            ("new_tenantid", redemption.ChurchId), ("new_code", AdministratorRoleCode));
        if (role is null || !ReferenceMatches(role, "new_tenantid", Account, redemption.ChurchId) ||
            role.GetAttributeValue<string>("new_code") != AdministratorRoleCode ||
            Choice(role, "new_isadmin") != 100000001 || Choice(role, "statecode") != 0)
            return null;

        string bindingKey = CreateBindingKey(redemption.ChurchId, redemption.LineUserId);
        var contactByKey = ReadUnique(service, Contact, new ColumnSet("parentcustomerid", "new_lineid", BindingKey,
            "statecode", "versionnumber"), (BindingKey, bindingKey));
        var contactBySubject = ReadUnique(service, Contact, new ColumnSet("parentcustomerid", "new_lineid", BindingKey,
            "statecode", "versionnumber"), ("parentcustomerid", redemption.ChurchId), ("new_lineid", redemption.LineUserId));
        if (contactByKey is not null && contactBySubject is not null && contactByKey.Id != contactBySubject.Id)
            return null;

        Entity? existingContact = contactByKey ?? contactBySubject;
        if (existingContact is not null && (Choice(existingContact, "statecode") != 0 ||
            !ReferenceMatches(existingContact, "parentcustomerid", Account, redemption.ChurchId) ||
            existingContact.GetAttributeValue<string>("new_lineid") != redemption.LineUserId ||
            existingContact.GetAttributeValue<string>(BindingKey) is { } savedKey && savedKey != bindingKey))
            return null;

        Guid contactId = existingContact?.Id ?? Guid.NewGuid();
        var assignment = ReadUnique(service, Assignment, new ColumnSet("new_contactid", "new_roleid", "statecode"),
            ("new_contactid", contactId), ("new_roleid", role.Id));
        if (assignment is not null && (Choice(assignment, "statecode") != 0 ||
            !ReferenceMatches(assignment, "new_contactid", Contact, contactId) ||
            !ReferenceMatches(assignment, "new_roleid", Role, role.Id)))
            return null;

        var audit = ReadUnique(service, Audit, new ColumnSet("new_tenantid", "new_actorcontactid", "new_entity",
            "new_recordid", "new_eventid"), ("new_tenantid", redemption.ChurchId),
            ("new_eventid", context.OperationId.ToString("D")));
        if (audit is not null)
        {
            if (!MatchesAudit(audit, redemption, contactId, context.OperationId)) return null;
            return assignment is null ? null : ReadCompletedBinding(service, redemption, ct);
        }

        var origin = new InviteOrigin(new InviteScope(redemption.ChurchId, redemption.ChannelId), redemption.InviteId,
            context.Invite.RowVersion ?? string.Empty);
        var consumption = D365AdminInviteConsumption.Prepare(service, origin, origin.Scope, context.OperationId,
            contactId, context.SubjectDigest, now, ct);
        if (consumption?.Mutation is not { } inviteMutation) return null;
        var failureReset = D365InviteCodeService.PrepareFailureReset(service, redemption.ChannelId,
            redemption.LineUserId, now, ct);

        // F3 is re-read after all candidate construction and immediately before the atomic write.
        ct.ThrowIfCancellationRequested();
        if (channels.ResolveCurrent(new JobScope(Product, deployment.OrganizationId, redemption.ChurchId), ct) is not
            { Id: var confirmedChannel } || confirmedChannel != redemption.ChannelId)
            return null;

        var requests = new OrganizationRequestCollection();
        requests.Add(CreateCurrentChannelGuard(context.Account, redemption.ChurchId));
        if (existingContact is null)
        {
            requests.Add(new CreateRequest { Target = new Entity(Contact, contactId)
            {
                ["parentcustomerid"] = new EntityReference(Account, redemption.ChurchId),
                ["new_lineid"] = redemption.LineUserId,
                [BindingKey] = bindingKey,
                ["lastname"] = "管理員"
            }});
        }
        else if (existingContact.GetAttributeValue<string>(BindingKey) is null)
        {
            if (existingContact.RowVersion is not { Length: > 0 } contactVersion) return null;
            requests.Add(new UpdateRequest
            {
                Target = new Entity(Contact, existingContact.Id)
                {
                    RowVersion = contactVersion,
                    [BindingKey] = bindingKey
                },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        requests.Add(inviteMutation);
        if (assignment is null)
        {
            requests.Add(new CreateRequest { Target = new Entity(Assignment)
            {
                ["new_name"] = "GoodShepherd2 管理員",
                ["new_contactid"] = new EntityReference(Contact, contactId),
                ["new_roleid"] = new EntityReference(Role, role.Id)
            }});
        }
        requests.Add(new CreateRequest { Target = CreateAudit(redemption, contactId, context.OperationId, now) });
        if (failureReset is not null)
            requests.Add(failureReset);
        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false }) is not ExecuteTransactionResponse)
            throw new InvalidOperationException("The administrator binding transaction returned an invalid response.");

        if (failureReset is not null)
            D365InviteCodeService.VerifyFailureReset(service, redemption.ChannelId, redemption.LineUserId, now, ct);

        var completed = ReadCompletedBinding(service, redemption, ct);
        return completed is { ContactId: var savedContact } && savedContact == contactId
            ? completed
            : throw new InvalidOperationException("The administrator binding transaction did not read back its complete result.");
    }

    /// <summary>完整讀取邀請、Channel、期限及原事件，拒絕缺欄或部分耗用狀態。</summary>
    private static BindingContext? ReadContext(IOrganizationService service, AdminInviteRedemption redemption,
        DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(Invite, redemption.InviteId, new ColumnSet("statecode", "new_tenantid", "new_channelid",
            "new_purpose", "new_expireson", "new_revokedon", "new_usedon", "new_usedbycontactid", "new_contactid",
            "new_redeemoperationid", "new_redeemersubjectdigest", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: Invite } || row.Id != redemption.InviteId ||
            Choice(row, "statecode") != 0 || !ReferenceMatches(row, "new_tenantid", Account, redemption.ChurchId) ||
            !ReferenceMatches(row, "new_channelid", "new_linechannel", redemption.ChannelId) ||
            Choice(row, "new_purpose") != D365AdminInviteConsumptionPurpose ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires || expires <= now.UtcDateTime ||
            row.GetAttributeValue<DateTime?>("new_revokedon") is not null)
            return null;

        var operationId = redemption.OperationId;
        string digest = CreateBindingKey(redemption.ChurchId, redemption.LineUserId);
        string? storedOperation = row.GetAttributeValue<string>("new_redeemoperationid");
        string? storedDigest = row.GetAttributeValue<string>("new_redeemersubjectdigest");
        if ((storedOperation is null) != (storedDigest is null) ||
            storedOperation is not null && storedOperation != operationId.ToString("D") ||
            storedDigest is not null && storedDigest != digest)
            return null;

        var account = service.Retrieve(Account, redemption.ChurchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "new_lifecyclestatus", "statecode",
                "new_channelslot", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: Account, Id: var accountId } || accountId != redemption.ChurchId ||
            account.GetAttributeValue<string>("new_product") != Product || Choice(account, "statecode") != 0 ||
            Choice(account, "new_istenant") != 100000001 || Choice(account, "new_istesttenant") != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value is not (100000002 or 100000003) ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not
                { LogicalName: "new_channelslot", Id: var slotId } || slotId == Guid.Empty)
            return null;
        _ = ReadRequiredRowVersion(account);

        return new BindingContext(row, account, operationId, digest,
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")!.Value);
    }

    /// <summary>僅按同一原邀請及事件讀回已提交的 Contact、當前角色與稽核。</summary>
    private AdminBindingReceipt? ReadCompletedBinding(IOrganizationService service, AdminInviteRedemption redemption,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var context = ReadContext(service, redemption, now, ct);
        if (context is null || context.Invite.GetAttributeValue<DateTime?>("new_usedon") is not { } usedAt ||
            usedAt.Kind == DateTimeKind.Local || usedAt > now.UtcDateTime ||
            context.Invite.GetAttributeValue<EntityReference>("new_usedbycontactid") is not
                { LogicalName: Contact } usedBy || usedBy.Id == Guid.Empty ||
            context.Invite.GetAttributeValue<EntityReference>("new_contactid") is not null)
            return null;

        string bindingKey = CreateBindingKey(redemption.ChurchId, redemption.LineUserId);
        var contact = ReadUnique(service, Contact, new ColumnSet("parentcustomerid", "new_lineid", BindingKey, "statecode"),
            (BindingKey, bindingKey));
        if (contact is null || contact.Id != usedBy.Id || Choice(contact, "statecode") != 0 ||
            !ReferenceMatches(contact, "parentcustomerid", Account, redemption.ChurchId) ||
            contact.GetAttributeValue<string>("new_lineid") != redemption.LineUserId ||
            contact.GetAttributeValue<string>(BindingKey) != bindingKey)
            return null;

        var role = ReadUnique(service, Role, new ColumnSet("new_tenantid", "new_code", "new_isadmin", "statecode"),
            ("new_tenantid", redemption.ChurchId), ("new_code", AdministratorRoleCode));
        if (role is null || Choice(role, "statecode") != 0 ||
            !ReferenceMatches(role, "new_tenantid", Account, redemption.ChurchId) ||
            role.GetAttributeValue<string>("new_code") != AdministratorRoleCode || Choice(role, "new_isadmin") != 100000001)
            return null;

        var assignment = ReadUnique(service, Assignment, new ColumnSet("new_contactid", "new_roleid", "statecode"),
            ("new_contactid", contact.Id), ("new_roleid", role.Id));
        var audit = ReadUnique(service, Audit, new ColumnSet("new_tenantid", "new_actorcontactid", "new_entity",
            "new_recordid", "new_eventid"), ("new_tenantid", redemption.ChurchId),
            ("new_eventid", context.OperationId.ToString("D")));
        if (assignment is null || Choice(assignment, "statecode") != 0 ||
            !ReferenceMatches(assignment, "new_contactid", Contact, contact.Id) ||
            !ReferenceMatches(assignment, "new_roleid", Role, role.Id) ||
            audit is null || !MatchesAudit(audit, redemption, contact.Id, context.OperationId))
            return null;

        D365InviteCodeService.VerifyFailureReset(service, redemption.ChannelId, redemption.LineUserId, now, ct);

        return BuildReceipt(redemption, contact.Id, context.Lifecycle);
    }

    /// <summary>建立唯一原事件 audit，內容不含 LINE 主體、邀請碼、token 或任何密碼。</summary>
    private static Entity CreateAudit(AdminInviteRedemption redemption, Guid contactId, Guid operationId, DateTimeOffset now) =>
        new(Audit)
        {
            ["new_name"] = "G1-5 管理員邀請兌換",
            ["new_tenantid"] = new EntityReference(Account, redemption.ChurchId),
            ["new_actorcontactid"] = new EntityReference(Contact, contactId),
            ["new_at"] = now.UtcDateTime,
            ["new_entity"] = Invite,
            ["new_recordid"] = redemption.InviteId.ToString("D"),
            ["new_eventid"] = operationId.ToString("D"),
            ["new_correlationid"] = operationId.ToString("D")
        };

    /// <summary>既有稽核必須完整指向同一教會、Contact、邀請和伺服器原事件。</summary>
    private static bool MatchesAudit(Entity audit, AdminInviteRedemption redemption, Guid contactId, Guid operationId) =>
        audit.LogicalName == Audit && audit.Id != Guid.Empty &&
        ReferenceMatches(audit, "new_tenantid", Account, redemption.ChurchId) &&
        ReferenceMatches(audit, "new_actorcontactid", Contact, contactId) &&
        audit.GetAttributeValue<string>("new_entity") == Invite &&
        audit.GetAttributeValue<string>("new_recordid") == redemption.InviteId.ToString("D") &&
        audit.GetAttributeValue<string>("new_eventid") == operationId.ToString("D");

    /// <summary>以既有教會生命週期挑選相同管理員用途的宮格角色。</summary>
    private static AdminBindingReceipt BuildReceipt(AdminInviteRedemption redemption, Guid contactId, int lifecycle) =>
        new(redemption, contactId, lifecycle == 100000002
            ? MenuRole.TrialStaffAdministration : MenuRole.StaffAdministration);

    /// <summary>以完整主鍵及型別查閱範圍取得唯一列，重複、截斷或錯誤實體均拒絕。</summary>
    private static Entity? ReadUnique(IOrganizationService service, string table, ColumnSet columns,
        params (string Field, object Value)[] conditions)
    {
        var query = new QueryExpression(table) { ColumnSet = columns, TopCount = 2 };
        foreach (var (field, value) in conditions)
            query.Criteria.AddCondition(field, ConditionOperator.Equal, value);
        var result = service.RetrieveMultiple(query);
        if (result is not { MoreRecords: false } || result.Entities.Count > 1)
            throw new InvalidOperationException("The administrator binding query was incomplete or ambiguous.");
        var row = result.Entities.SingleOrDefault();
        return row is null || row.LogicalName == table && row.Id != Guid.Empty
            ? row
            : throw new InvalidOperationException("The administrator binding query returned an invalid row.");
    }

    /// <summary>以 canonical教會與LINE主體組合的固定域 SHA-256 產生 Contact 替代鍵值。</summary>
    internal static string CreateBindingKey(Guid churchId, string lineUserId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes($"gs2-linebinding-v1:{churchId:N}:{lineUserId}")));

    /// <summary>選項欄位缺席或型別錯誤都視為權威資料不完整。</summary>
    private static int Choice(Entity row, string field) =>
        row.Attributes.TryGetValue(field, out var value) && value is OptionSetValue choice
            ? choice.Value : throw new InvalidOperationException("The administrator binding option is missing.");

    /// <summary>同時核對正式 Lookup logical name 與 ID，拒絕使用單純 GUID 或同名列替代。</summary>
    private static bool ReferenceMatches(Entity row, string field, string target, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference && reference.LogicalName == target &&
        reference.Id == id && id != Guid.Empty;

    /// <summary>
    /// 以同一帳戶列的 CAS 將 F3 配發狀態帶入邀請兌換交易。只重寫已讀回的原 `new_channelslot`，
    /// 不改變配發值；F3 改派若先提交，RowVersion 競爭會使本交易在 Contact、邀請、角色與稽核之前回滾。
    /// 成功兌換會使帳戶列版本前進並觸發該列既有稽核／更新管線，這是跨程序序列化所需的明確副作用。
    /// </summary>
    /// <param name="account">本次短期 SDK lease 中查得並已確認測試教會狀態的帳戶列。</param>
    /// <param name="churchId">已驗證的教會正式主鍵。</param>
    /// <returns>要求 Dataverse 以讀回版本比對的同值更新，必須排在同一原子交易首項。</returns>
    internal static UpdateRequest CreateCurrentChannelGuard(Entity account, Guid churchId)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (churchId == Guid.Empty || account.LogicalName != Account || account.Id != churchId ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not
                { LogicalName: "new_channelslot", Id: var slotId } || slotId == Guid.Empty)
            throw new InvalidOperationException("The current F3 assignment cannot be guarded.");

        string version = ReadRequiredRowVersion(account);
        return new UpdateRequest
        {
            Target = new Entity(Account, churchId)
            {
                RowVersion = version,
                ["new_channelslot"] = new EntityReference("new_channelslot", slotId)
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>將 SDK RowVersion 或同列 versionnumber 正規化為 Dataverse CAS 可用的正整數字串。</summary>
    private static string ReadRequiredRowVersion(Entity row)
    {
        string? version = row.RowVersion;
        if (version is null && row.Attributes.TryGetValue("versionnumber", out var rawVersion) && rawVersion is long number)
            version = number.ToString(CultureInfo.InvariantCulture);
        if (version is null || !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) || parsed <= 0)
            throw new InvalidOperationException("The administrator binding account has no usable RowVersion.");
        return version;
    }

    /// <summary>只接受 LINE canonical userId 的固定 ASCII 格式；核身仍由上游已驗證 Webhook 完成。</summary>
    private static bool IsValidLineUser(string? value) => value is { Length: 33 } && value[0] == 'U' &&
        value.AsSpan(1).IndexOfAnyExcept(LowerHex) < 0;

    private const int D365AdminInviteConsumptionPurpose = 100000000;

    /// <summary>每次操作的邀請原文、原事件與 account 生命週期，均不逃逸本次 SDK lease。</summary>
    private sealed record BindingContext(Entity Invite, Entity Account, Guid OperationId, string SubjectDigest, int Lifecycle);
}
