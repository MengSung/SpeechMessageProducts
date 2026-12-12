/*
檔案整體說明
目的與定位：G1-7 MemberBinding 邀請的 Dataverse 同交易 owner，僅使用固定 goodshepherd20 與原教會 Channel。
主要功能與流程：由原 InviteId 讀回目標 Contact、教會、Channel、Purpose、期限及 RowVersion，確認 Contact 尚未綁定或已綁定同一 LINE 主體；以 BoundMemberGuard 拒絕改綁與異教會資料。完成前重驗 F3 配發，將帳戶同值 RowVersion CAS、Contact 綁定 CAS、邀請耗用 CAS、失敗窗口清除及唯一 audit 放進同一 ExecuteTransactionRequest，然後依原 InviteId／OperationId 讀回完整結果。
使用邊界與資源生命週期：輸入只接受已驗 Webhook 的 InviteRedemption；教會、Channel、Contact、主體及作業仍由本檔在固定組織租約中重驗。每次同步 SDK 工作只借用一個 lease，WhoAmI 必須等於部署組織，返回前釋放；未知交易結果只讀回原同案，不能另建鍵或盲目重送。
失敗與驗證：明確讀取已發布的實體及欄位投影後檢查鍵與欄型。缺 Published invite／failure metadata、Active key、列版本、角色以外之必要授權、配發或權威回執時均在提交前拒絕。合成測試覆蓋無效範圍、缺欄、綁定衝突、CAS 及原事件讀回；測試不代表 D365 發布讀回或 LiveGS2。
*/
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>在同一邀請交易中完成目標 Contact 綁定與原事件稽核。</summary>
internal interface IMemberInviteBindingStore
{
    /// <summary>依原邀請、指定 Contact 與同一原作業完成或讀回綁定交易。</summary>
    Task<Guid?> EnsureBindingAsync(InviteRedemption redemption, CancellationToken cancellationToken);
}

/// <summary>固定測試組織的 G1-7 MemberBinding 持久交易 owner。</summary>
internal sealed class D365MemberInviteBindingStore(IDataverseConnectionManager manager, IInviteScopeVerifier scopeVerifier,
    SchedulingOptions deployment, TimeProvider clock)
    : IMemberInviteBindingStore
{
    private const string Product = "GoodShepherd2";
    private const string Account = "account";
    private const string Contact = "contact";
    private const string Invite = "new_memberinvite";
    private const string Audit = "new_auditentry";
    private const string BindingKey = "new_gs2linebindingkey";
    private const int MemberBindingPurpose = 100000001;

    /// <summary>核對原邀請及目標 Contact，交易完成後回傳該正式 Contact 識別。</summary>
    public Task<Guid?> EnsureBindingAsync(InviteRedemption redemption, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != Product || deployment.OrganizationId != VerseSeedImporter.TestOrganizationId ||
            redemption is null || redemption.Purpose != InvitePurpose.MemberBinding || redemption.InviteId == Guid.Empty ||
            redemption.Scope.ChurchId == Guid.Empty || redemption.Scope.ChannelId == Guid.Empty ||
            redemption.TargetContactId is not { } targetContactId || targetContactId == Guid.Empty ||
            redemption.OperationId == Guid.Empty || redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 } sourceEventId ||
            sourceEventId.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) ||
            !IsLineUser(redemption.LineUserId))
            return Task.FromResult<Guid?>(null);

        try
        {
            var contactId = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => EnsureWithinLease(service, redemption, targetContactId, cancellationToken), cancellationToken);
            return Task.FromResult<Guid?>(contactId);
        }
        catch (Exception operationFailure)
        {
            if (cancellationToken.IsCancellationRequested)
                ExceptionDispatchInfo.Capture(operationFailure).Throw();

            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ReadCompleted(service, redemption, targetContactId, cancellationToken), cancellationToken);
                if (recovered.HasValue)
                    return Task.FromResult<Guid?>(recovered);
            }
            catch (Exception)
            {
                // 原交易例外必須保留。租約 helper 會淘汰讀回失敗的連線，重試只讀原鍵。
            }

            ExceptionDispatchInfo.Capture(operationFailure).Throw();
            throw;
        }
    }

    /// <summary>同租約驗證已發布能力、原列、Contact 與目前配發，再提交唯一用途交易。</summary>
    private Guid? EnsureWithinLease(IOrganizationService service, InviteRedemption redemption, Guid contactId,
        CancellationToken cancellationToken)
    {
        D365InviteCodeService.VerifyInviteSchema(service);
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;
        var now = clock.GetUtcNow().ToUniversalTime();
        var invite = service.Retrieve(Invite, redemption.InviteId, InviteColumns());
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesInviteBase(invite, redemption, now))
            return null;

        if (HasAnyConsumption(invite))
            return ReadCompleted(service, redemption, redemption.TargetContactId!.Value, cancellationToken);
        if (invite.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } inviteExpiry ||
            inviteExpiry <= now.UtcDateTime)
            return null;

        VerifyContactBindingSchema(service);

        var contact = service.Retrieve(Contact, contactId,
            new ColumnSet("parentcustomerid", "new_lineid", BindingKey, "statecode", "versionnumber"));
        cancellationToken.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: Contact, Id: var savedContactId } || savedContactId != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: Account, Id: var churchId } || churchId != redemption.Scope.ChurchId)
            return null;

        var disposition = BoundMemberGuard.Evaluate(redemption.Scope, churchId,
            contact.GetAttributeValue<string>("new_lineid"), redemption.LineUserId);
        if (disposition is not (BoundMemberDisposition.Bind or BoundMemberDisposition.AlreadyBound))
            return null;

        var bindingKey = D365AdminBindingStore.CreateBindingKey(redemption.Scope.ChurchId, redemption.LineUserId);
        var existingKey = contact.GetAttributeValue<string>(BindingKey);
        if (existingKey is not null && existingKey != bindingKey)
            return null;
        var contactByBinding = ReadUniqueContact(service,
            (BindingKey, bindingKey), cancellationToken);
        var contactBySubject = ReadUniqueContact(service,
            ("parentcustomerid", redemption.Scope.ChurchId), ("new_lineid", redemption.LineUserId), cancellationToken);
        if (contactByBinding is not null && contactByBinding.Id != contactId ||
            contactBySubject is not null && contactBySubject.Id != contactId)
            return null;

        var account = service.Retrieve(Account, redemption.Scope.ChurchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "new_lifecyclestatus", "statecode",
                "new_channelslot", "versionnumber"));
        cancellationToken.ThrowIfCancellationRequested();
        if (account is not { LogicalName: Account, Id: var savedChurchId } || savedChurchId != redemption.Scope.ChurchId ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value is not (100000002 or 100000003))
            return null;

        var failureReset = D365InviteCodeService.PrepareFailureReset(service, redemption.Scope.ChannelId,
            redemption.LineUserId, now, cancellationToken);
        var audit = ReadAudit(service, redemption.Scope, redemption.OperationId, cancellationToken);
        if (audit is not null)
            return null;

        var inviteVersion = ReadVersion(invite);
        var contactVersion = ReadVersion(contact);
        var requests = new OrganizationRequestCollection
        {
            D365AdminBindingStore.CreateCurrentChannelGuard(account, redemption.Scope.ChurchId)
        };
        if (disposition == BoundMemberDisposition.Bind || existingKey is null)
        {
            var contactUpdate = new Entity(Contact, contactId)
            {
                RowVersion = contactVersion,
                ["new_lineid"] = redemption.LineUserId,
                [BindingKey] = bindingKey
            };
            requests.Add(new UpdateRequest
            {
                Target = contactUpdate,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        requests.Add(new UpdateRequest
        {
            Target = new Entity(Invite, redemption.InviteId)
            {
                RowVersion = inviteVersion,
                ["new_usedon"] = now.UtcDateTime,
                ["new_usedbycontactid"] = new EntityReference(Contact, contactId),
                ["new_redeemoperationid"] = redemption.OperationId.ToString("D"),
                ["new_redeemersubjectdigest"] = bindingKey
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });
        requests.Add(new CreateRequest { Target = CreateAudit(redemption, contactId, now) });
        if (failureReset is not null)
            requests.Add(failureReset);

        cancellationToken.ThrowIfCancellationRequested();
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;

        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false }) is not
            ExecuteTransactionResponse)
            throw new InvalidOperationException("會友邀請交易沒有確認同一原子提交。");

        return ReadCompleted(service, redemption, contactId, cancellationToken);
    }

    /// <summary>以原邀請、Contact、稽核及失敗窗口識別讀回完整同案結果，部分交易狀態一律拒絕。</summary>
    private Guid? ReadCompleted(IOrganizationService service, InviteRedemption redemption, Guid contactId,
        CancellationToken cancellationToken)
    {
        D365InviteCodeService.VerifyInviteSchema(service);
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;
        var invite = service.Retrieve(Invite, redemption.InviteId, InviteColumns());
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow().ToUniversalTime();
        var bindingKey = D365AdminBindingStore.CreateBindingKey(redemption.Scope.ChurchId, redemption.LineUserId);
        if (!MatchesInviteBase(invite, redemption, now) ||
            invite.GetAttributeValue<DateTime?>("new_usedon") is not { Kind: DateTimeKind.Utc } usedAt ||
            usedAt > now.UtcDateTime || invite.GetAttributeValue<EntityReference>("new_usedbycontactid") is not
                { LogicalName: Contact, Id: var usedBy } || usedBy != contactId ||
            invite.GetAttributeValue<string>("new_redeemoperationid") != redemption.OperationId.ToString("D") ||
            invite.GetAttributeValue<string>("new_redeemersubjectdigest") != bindingKey)
            return null;

        VerifyContactBindingSchema(service);
        var contact = service.Retrieve(Contact, contactId,
            new ColumnSet("parentcustomerid", "new_lineid", BindingKey, "statecode"));
        cancellationToken.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: Contact, Id: var savedContact } || savedContact != contactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: Account, Id: var churchId } || churchId != redemption.Scope.ChurchId ||
            contact.GetAttributeValue<string>("new_lineid") != redemption.LineUserId ||
            contact.GetAttributeValue<string>(BindingKey) != bindingKey)
            return null;

        var audit = ReadAudit(service, redemption.Scope, redemption.OperationId, cancellationToken);
        if (audit is null || !MatchesAudit(audit, redemption, contactId))
            return null;

        D365InviteCodeService.VerifyFailureReset(service, redemption.Scope.ChannelId, redemption.LineUserId, now,
            cancellationToken);
        return contactId;
    }

    /// <summary>邀請候選欄位僅讀回同一 Entity，避免交易前後套用不同主鍵投影。</summary>
    private static ColumnSet InviteColumns() => new("statecode", "new_tenantid", "new_channelid", "new_purpose",
        "new_contactid", "new_expireson", "new_revokedon", "new_usedon", "new_usedbycontactid",
        "new_redeemoperationid", "new_redeemersubjectdigest", "versionnumber");

    /// <summary>Contact 綁定前要求原子唯一鍵及 RowVersion，避免跨程序將同一主體寫入兩位會友。</summary>
    private static void VerifyContactBindingSchema(IOrganizationService service)
    {
        if (service.Execute(new RetrieveEntityRequest
            {
                LogicalName = Contact,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != Contact ||
            metadata.PrimaryIdAttribute != "contactid" || metadata.IsOptimisticConcurrencyEnabled != true ||
            metadata.Attributes is null || metadata.Attributes.FirstOrDefault(attribute =>
                attribute?.LogicalName == BindingKey) is not StringAttributeMetadata { MaxLength: 64 } ||
            metadata.Attributes.FirstOrDefault(attribute => attribute?.LogicalName == "new_lineid") is not
                StringAttributeMetadata ||
            metadata.Keys?.Where(key => key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes is [BindingKey]).Take(2).ToArray() is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active }])
            throw new InvalidOperationException("Contact 綁定唯一鍵或併發能力未由已發布 metadata 確認。");
    }

    /// <summary>確認啟用原 MemberBinding 邀請及其固定教會、Channel、Contact、用途與期限。</summary>
    private static bool MatchesInviteBase(Entity? invite, InviteRedemption redemption, DateTimeOffset now) =>
        invite is { LogicalName: Invite } && invite.Id == redemption.InviteId &&
        invite.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
        invite.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: Account, Id: var tenant } &&
        tenant == redemption.Scope.ChurchId &&
        invite.GetAttributeValue<EntityReference>("new_channelid") is { LogicalName: "new_linechannel", Id: var channel } &&
        channel == redemption.Scope.ChannelId &&
        invite.GetAttributeValue<OptionSetValue>("new_purpose") is { Value: MemberBindingPurpose } &&
        invite.GetAttributeValue<EntityReference>("new_contactid") is { LogicalName: Contact, Id: var contact } &&
        contact == redemption.TargetContactId &&
        invite.GetAttributeValue<DateTime?>("new_expireson") is { Kind: DateTimeKind.Utc } &&
        !IsSet(invite, "new_revokedon");

    /// <summary>任何耗用欄位存在都表示已提交或部分提交；只可由完整同案讀回分辨。</summary>
    private static bool HasAnyConsumption(Entity invite) => IsSet(invite, "new_usedon") ||
        IsSet(invite, "new_usedbycontactid") || IsSet(invite, "new_redeemoperationid") ||
        IsSet(invite, "new_redeemersubjectdigest");

    /// <summary>按教會及原 OperationId 唯一讀取 audit，不接受截斷或重複事件。</summary>
    private static Entity? ReadAudit(IOrganizationService service, InviteScope scope, Guid operationId,
        CancellationToken cancellationToken)
    {
        var query = new QueryExpression(Audit) { ColumnSet = new ColumnSet("new_tenantid", "new_actorcontactid",
            "new_entity", "new_recordid", "new_eventid"), TopCount = 2 };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, operationId.ToString("D"));
        cancellationToken.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count > 1)
            throw new InvalidOperationException("會友邀請稽核原鍵讀回不唯一。");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>同一次交易前拒絕同教會同主體或綁定鍵已被另一正式 Contact 持有。</summary>
    private static Entity? ReadUniqueContact(IOrganizationService service,
        (string Field, object Value) first, CancellationToken cancellationToken) =>
        ReadUniqueContact(service, first, default, cancellationToken);

    /// <summary>使用唯一 Contact ID 投影比對同教會原主體與穩定綁定鍵的既有持有人。</summary>
    private static Entity? ReadUniqueContact(IOrganizationService service, (string Field, object Value) first,
        (string Field, object Value) second, CancellationToken cancellationToken)
    {
        var query = new QueryExpression(Contact)
        {
            ColumnSet = new ColumnSet(BindingKey, "parentcustomerid", "new_lineid"),
            TopCount = 2
        };
        query.Criteria.AddCondition(first.Field, ConditionOperator.Equal, first.Value);
        if (second.Field is not null)
            query.Criteria.AddCondition(second.Field, ConditionOperator.Equal, second.Value);
        cancellationToken.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count > 1)
            throw new InvalidOperationException("Contact 綁定唯一鍵或原主體查詢不唯一。");
        var row = result.Entities.SingleOrDefault();
        if (row is not null && (row is not { LogicalName: Contact } || row.Id == Guid.Empty ||
            first.Field == BindingKey && row.GetAttributeValue<string>(BindingKey) != first.Value as string ||
            first.Field == "parentcustomerid" && !ReferenceMatches(row, "parentcustomerid", Account, (Guid)first.Value) ||
            first.Field == "new_lineid" && row.GetAttributeValue<string>("new_lineid") != first.Value as string ||
            second.Field == "new_lineid" && row.GetAttributeValue<string>("new_lineid") != second.Value as string))
            throw new InvalidOperationException("Contact 綁定候選讀回與原鍵不符。");
        return row;
    }

    /// <summary>稽核必須雙向指向同教會、Contact 及唯一原邀請事件。</summary>
    private static bool MatchesAudit(Entity audit, InviteRedemption redemption, Guid contactId) =>
        audit.LogicalName == Audit && audit.Id != Guid.Empty &&
        ReferenceMatches(audit, "new_tenantid", Account, redemption.Scope.ChurchId) &&
        ReferenceMatches(audit, "new_actorcontactid", Contact, contactId) &&
        audit.GetAttributeValue<string>("new_entity") == Invite &&
        audit.GetAttributeValue<string>("new_recordid") == redemption.InviteId.ToString("D") &&
        audit.GetAttributeValue<string>("new_eventid") == redemption.OperationId.ToString("D");

    /// <summary>建立不含 LINE 主體、邀請碼或其他憑證的原事件稽核。</summary>
    private static Entity CreateAudit(InviteRedemption redemption, Guid contactId, DateTimeOffset now) => new(Audit)
    {
        ["new_name"] = "G1-7 會友邀請綁定",
        ["new_tenantid"] = new EntityReference(Account, redemption.Scope.ChurchId),
        ["new_actorcontactid"] = new EntityReference(Contact, contactId),
        ["new_at"] = now.UtcDateTime,
        ["new_entity"] = Invite,
        ["new_recordid"] = redemption.InviteId.ToString("D"),
        ["new_eventid"] = redemption.OperationId.ToString("D"),
        ["new_correlationid"] = redemption.OperationId.ToString("D")
    };

    /// <summary>只接受正整數版本並保留 Dataverse 的 RowVersion CAS 比對。</summary>
    private static string ReadVersion(Entity row)
    {
        var version = row.RowVersion;
        if (version is null && row.Attributes.TryGetValue("versionnumber", out var value) && value is long number)
            version = number.ToString(CultureInfo.InvariantCulture);
        return version is { Length: >= 1 and <= 20 } && version[0] != '0' &&
            ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? version : throw new InvalidOperationException("會友邀請或 Contact 缺少 CAS 版本。");
    }

    /// <summary>使用固定邏輯名稱與正式 GUID 比對 Lookup，拒絕同值但指向不同實體的識別。</summary>
    private static bool ReferenceMatches(Entity row, string field, string target, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference && reference.LogicalName == target &&
        reference.Id == id && id != Guid.Empty;

    /// <summary>將 LINE userId 作 ASCII 固定域雜湊前先檢查 canonical 形狀。</summary>
    private static bool IsLineUser(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U')
            return false;
        foreach (var character in value.AsSpan(1))
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }

    /// <summary>欄位不在投影中或明確為 null 都視為未設定。</summary>
    private static bool IsSet(Entity row, string field) => row.Attributes.TryGetValue(field, out var value) && value is not null;
}
