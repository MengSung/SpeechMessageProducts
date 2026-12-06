/*
檔案整體說明
目的與定位：CX-024 原管理員邀請耗用的 Dataverse 交易候選，由持有已驗組織與同 Channel 配發的交易擁有者呼叫。
主要功能與流程：按正式邀請鍵讀原列，核對教會、Channel、管理員用途、有效期限及列版本。
未耗用時只準備同一邀請列的 RowVersion CAS，與外層的 Contact、有效角色指派及稽核一起提交。
已耗用時只核對同一原作業、受控主體摘要與已使用的 Contact，回原 UTC 耗用時間，供外層繼續核對其他三項。
使用邊界與維護：本檔不取得 SDK、不執行寫入，無快取或背景工作。合作方持有並釋放組織租約。
摘要與列只在本次操作存續，呼叫前後傳遞取消，讀取故障保留原例外。已耗用的確認不延長效期，
也不能用來認定其他寫入已提交。首次無 Contact 可組裝四項新增及耗用的單次 SDK 交易，既有 Contact 必須先由身分權威核對，才用同版本 CAS 保留同一綁定鍵。離線合成 SDK 驗異教會、換頻道、過期、重送、部分資料與列版本衝突。
*/
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>同一原邀請的前置條件或既有耗用證據，供同交易處理器核對。</summary>
internal sealed record AdminInviteConsumption(InviteScope Scope, Guid OperationId, UpdateRequest? Mutation, DateTime ConsumedAtUtc)
{
    /// <summary>診斷不展開邀請鍵或受控主體摘要。</summary>
    public override string ToString() => nameof(AdminInviteConsumption);
}

/// <summary>管理員邀請的唯讀核對及單列 CAS 準備，與權威綁定、角色與稽核交易搭配。</summary>
internal static class D365AdminInviteConsumption
{
    private const string InviteTable = "new_memberinvite";
    private const string UsedAt = "new_usedon";
    private const string UsedBy = "new_usedbycontactid";
    private const string RedeemOperation = "new_redeemoperationid";
    private const string SubjectDigest = "new_redeemersubjectdigest";

    /// <summary>
    /// 以已驗的同範圍原邀請及原業務鍵重讀正式列。既有的相同完整耗用只供對帳，
    /// 即使邀請已過期也不做新寫入。交易擁有者仍須核對當前配發、綁定、角色及唯一稽核，
    /// 並在同筆提交以鎖或 CAS 保護這些條件。簽章核身及五次失敗鎖定由上游處理。
    /// </summary>
    internal static AdminInviteConsumption? Prepare(IOrganizationService service, InviteOrigin origin, InviteScope scope,
        Guid operationId, Guid contactId, string subjectDigest, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || origin.Scope != scope ||
            origin.InviteId == Guid.Empty || operationId == Guid.Empty || contactId == Guid.Empty ||
            subjectDigest is not { Length: 64 } || !subjectDigest.All(Uri.IsHexDigit) ||
            origin.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return null;

        var row = service.Retrieve(InviteTable, origin.InviteId, new ColumnSet("statecode", "new_tenantid",
            "new_channelid", "new_purpose", "new_expireson", "new_revokedon", "new_contactid", "versionnumber",
            UsedAt, UsedBy, RedeemOperation, SubjectDigest));
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: InviteTable } || row.Id != origin.InviteId ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            !ReferenceMatches(row, "new_tenantid", "account", scope.ChurchId) ||
            !ReferenceMatches(row, "new_channelid", "new_linechannel", scope.ChannelId) ||
            row.GetAttributeValue<OptionSetValue>("new_purpose") is not { Value: 100000000 } ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires ||
            IsSet(row, "new_contactid") || IsSet(row, "new_revokedon"))
            return null;

        var originalOperation = operationId.ToString("D");
        if (IsSet(row, UsedAt) || IsSet(row, UsedBy) || IsSet(row, RedeemOperation) || IsSet(row, SubjectDigest))
        {
            if (row.RowVersion is not { Length: >= 1 and <= 20 } usedVersion ||
                !ulong.TryParse(usedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var usedSequence) ||
                usedSequence == 0 || row.GetAttributeValue<DateTime?>(UsedAt) is not { Kind: DateTimeKind.Utc } used ||
                used >= expires || used > now.UtcDateTime || !ReferenceMatches(row, UsedBy, "contact", contactId) ||
                row.GetAttributeValue<string>(RedeemOperation) != originalOperation ||
                row.GetAttributeValue<string>(SubjectDigest) is not { Length: 64 } savedDigest ||
                !CryptographicOperations.FixedTimeEquals(MemoryMarshal.AsBytes(savedDigest.AsSpan()),
                    MemoryMarshal.AsBytes(subjectDigest.AsSpan())))
                return null;

            return new AdminInviteConsumption(scope, operationId, null, used);
        }

        if (expires <= now.UtcDateTime || row.RowVersion != version)
            return null;

        var change = new Entity(InviteTable, origin.InviteId)
        {
            RowVersion = version,
            [UsedAt] = now.UtcDateTime,
            [UsedBy] = new EntityReference("contact", contactId),
            [RedeemOperation] = originalOperation,
            [SubjectDigest] = subjectDigest
        };
        return new AdminInviteConsumption(scope, operationId, new UpdateRequest
        {
            Target = change,
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        }, now.UtcDateTime);
    }

    /// <summary>
    /// 組裝首次無 Contact 的四項原子寫入。只接受同一教會、Contact、有效管理員角色及原事件的已授權子請求。
    /// 新 Contact 的正式 GUID 由交易擁有者在同次作業指定，Contact 必須在邀請及角色 Lookup 前建立。
    /// 原驗簽事件、配發與角色能力仍須由擁有者在真正權威交易保護。這裡只組裝，既有會友與未知結果走各自的讀回。
    /// </summary>
    internal static ExecuteTransactionRequest? PrepareTransaction(InviteScope scope, Guid operationId, Guid adminRoleId,
        AdminInviteConsumption consumption, CreateRequest contact, CreateRequest assignment, CreateRequest audit)
    {
        if (contact.Target is not { LogicalName: "contact", Id: var contactId } member ||
            !ReferenceMatches(member, "parentcustomerid", "account", scope.ChurchId) ||
            member.GetAttributeValue<string>("new_gs2linebindingkey") is not { Length: 64 } bindingKey ||
            !bindingKey.All(Uri.IsHexDigit))
            return null;

        return AssembleTransaction(scope, operationId, adminRoleId, consumption, contactId, contact, assignment, audit);
    }

    /// <summary>
    /// 已經由權威找到既有 Contact 時，保留同一 LINE 綁定與鍵，只以比對過的列版本參與四項交易。
    /// 限已啟用且目前綁定吻合的同教會會友。缺鍵的舊列、改綁、轉籍、停用不沿此入口修復。
    /// </summary>
    internal static ExecuteTransactionRequest? PrepareExistingContactTransaction(InviteScope scope, Guid operationId,
        Guid adminRoleId, AdminInviteConsumption consumption, Entity existingContact, string verifiedSubject,
        string verifiedBindingKey, CreateRequest assignment, CreateRequest audit)
    {
        if (existingContact.LogicalName != "contact" ||
            existingContact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            !ReferenceMatches(existingContact, "parentcustomerid", "account", scope.ChurchId) ||
            existingContact.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            verifiedSubject is not { Length: 33 } || verifiedSubject[0] != 'U' ||
            verifiedSubject.Skip(1).Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
            existingContact.GetAttributeValue<string>("new_lineid") != verifiedSubject ||
            verifiedBindingKey is not { Length: 64 } || !verifiedBindingKey.All(Uri.IsHexDigit) ||
            existingContact.GetAttributeValue<string>("new_gs2linebindingkey") != verifiedBindingKey)
            return null;

        var contact = new UpdateRequest
        {
            Target = new Entity("contact", existingContact.Id)
            {
                RowVersion = version,
                ["new_gs2linebindingkey"] = verifiedBindingKey
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
        return AssembleTransaction(scope, operationId, adminRoleId, consumption, existingContact.Id, contact, assignment, audit);
    }

    /// <summary>共同檢查邀請、會友、管理員指派與稽核是否為同一原案。只組裝，不執行外部 I/O。</summary>
    private static ExecuteTransactionRequest? AssembleTransaction(InviteScope scope, Guid operationId, Guid adminRoleId,
        AdminInviteConsumption consumption, Guid contactId, OrganizationRequest contact, CreateRequest assignment, CreateRequest audit)
    {
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || operationId == Guid.Empty || adminRoleId == Guid.Empty ||
            consumption.Scope != scope || consumption.OperationId != operationId ||
            consumption.Mutation is not { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches, Target: { } invite } mutation ||
            invite.LogicalName != InviteTable || invite.Id == Guid.Empty || invite.RowVersion is not { Length: > 0 } ||
            invite.GetAttributeValue<string>(RedeemOperation) != operationId.ToString("D"))
            return null;

        if (contactId == Guid.Empty || !ReferenceMatches(invite, UsedBy, "contact", contactId) ||
            assignment.Target is not { LogicalName: "new_roleassignment" } assigned ||
            !ReferenceMatches(assigned, "new_contactid", "contact", contactId) ||
            !ReferenceMatches(assigned, "new_roleid", "new_role", adminRoleId) ||
            audit.Target is not { LogicalName: "new_auditentry" } entry ||
            !ReferenceMatches(entry, "new_tenantid", "account", scope.ChurchId) ||
            !ReferenceMatches(entry, "new_actorcontactid", "contact", contactId) ||
            entry.GetAttributeValue<string>("new_eventid") != operationId.ToString("D") ||
            entry.GetAttributeValue<string>("new_entity") != InviteTable ||
            entry.GetAttributeValue<string>("new_recordid") != invite.Id.ToString("D"))
            return null;

        return new ExecuteTransactionRequest
        {
            Requests = new OrganizationRequestCollection { contact, mutation, assignment, audit },
            ReturnResponses = false
        };
    }


    /// <summary>同時比對 Lookup 實體及正式主鍵，拒絕無類型的識別。</summary>
    private static bool ReferenceMatches(Entity row, string field, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference && reference.LogicalName == table && reference.Id == id;

    /// <summary>任何非空的既有值都視為已寫過，部分耗用不得轉為可用邀請。</summary>
    private static bool IsSet(Entity row, string field) =>
        row.Attributes.TryGetValue(field, out var value) && value is not null;
}
