/*
檔案整體說明
目的與定位：G1-7 固定測試組織的 D365 邀請碼持久服務，實作 Core 的發碼、單次兌換、撤銷及代理註冊待審同交易契約。
主要功能與流程：以 new_memberinviteid 保存原伺服器 OperationId，以 new_codehash Active 鍵查碼，期限與用途
由服務端設定。明碼只在單次呼叫短暫存在，落盤前使用以組織及 OperationId 分區的 ASP.NET Data Protection
保護；原作業續辦只讀回原列並解封原碼，不能重發或延長期限。一般用途兌換保存原 webhook OperationId 與 LINE 主體摘要並同交易清除失敗窗口。管理員用途邀請消耗、Contact 綁定、有效角色與 audit 同一交易；ProxyRegistration 用途則將邀請 RowVersion CAS、待審草稿 Create、原 webhook audit 與同 Channel／主體失敗窗口重設一起提交，結果未知只讀回原邀請與草稿鍵。
信任與生命週期：服務僅接受核定 goodshepherd20 的 SchedulingOptions，所有 SDK 都由共用固定組織租約短期借用，
WhoAmI 不符會拒絕且淘汰租約。Data Protection key ring 由 Host 管理且須跨部署穩定保存；服務不自建、複製或輸出金鑰。
每個請求的 SDK、邀請碼及 LINE 主體只存活於本次呼叫，無快取或背景任務。未知寫入沿原作業主鍵讀回，不盲目重送。
失敗與驗證：明確讀取已發布的實體及欄位投影後檢查鍵與欄型。缺欄、鍵非 Active、範圍不符、保護資料不可解封、重複資料、版本競爭及不明提交均 fail closed。

失敗事件保留完整 UTC 精度，日期欄投影至整秒，鎖定依原事件起算。合成 SDK 測試檢查實際 Create／CAS 請求、回讀與資源歸還；它們不代表新欄已發布或測試站實機完成。
合成 SDK 測試檢查實際 Create／CAS 請求、回讀與資源歸還；它們不代表新欄已發布或測試站實機完成。

*/
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>在持久交易的同一 Dataverse 租約內，重驗邀請所屬教會仍配置到原 Channel。</summary>
internal interface IInviteScopeVerifier
{
    /// <summary>以已發布配發資料確認完整教會及 Channel；缺席或換綁回 false，SDK 故障保留例外。</summary>
    bool IsCurrentScope(IOrganizationService service, InviteScope scope, CancellationToken cancellationToken);
}

/// <summary>由 Host 建立的邀請碼 D365 服務。僅固定測試組織可建立，不接收呼叫端指定的組織連線。</summary>
internal sealed class D365InviteCodeService(
    IDataverseConnectionManager manager,
    SchedulingOptions deployment,
    IInviteScopeVerifier scopeVerifier,
    IDataProtectionProvider protection,
    TimeProvider clock) : IInviteCodeService, IInviteMessageRedemptionService, IProxyRegistrationDraftStore
{
    private const string Table = "new_memberinvite";
    private const string FailureTable = "new_inviteredeemfailure";
    private const int MaximumCreateAttempts = 8;
    private const int MaximumFailureAttempts = 32;
    private const int MaximumCasRetries = 3;
    private const int LockoutThreshold = 5;
    private const int ConcurrencyConflict = unchecked((int)0x80060882);
    private static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(15);
    private static readonly string[] RequiredInviteFields =
    [
        "new_name", "new_tenantid", "new_channelid", "new_purpose", "new_codehash", "new_codeprotected", "new_expireson",
        "new_contactid", "new_revokedon", "new_usedon", "new_usedbycontactid", "new_redeemoperationid",
        "new_redeemersubjectdigest", "statecode"
    ];
    private static readonly string[] RequiredFailureFields =
    [
        "new_name", "new_channelid", "new_subjectdigest", "new_recentattempts", "new_failedattempts", "new_lockoutuntil",
        "new_lastattempton"
    ];
    private static readonly JsonSerializerOptions FailureReadOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// 將已驗 ProxyRegistration 邀請耗用、待審草稿及原事件稽核合併到一筆 Dataverse 交易。
    /// 缺 Published 欄鍵、現行 Channel、有效原邀請或一致的原作業時，在任何列寫入前拒絕。
    /// 交易結果未知只讀回相同邀請與草稿業務鍵，不更換 OperationId 或盲目重送。
    /// </summary>
    /// <param name="redemption">由同一固定邀請 service 驗證並帶有原 Webhook 事件鍵的回執。</param>
    /// <param name="request">Core 產生的原邀請穩定待審命令，僅保存姓名電話及同教會候選 ID。</param>
    /// <param name="now">呼叫端已驗身分時刻，用於草稿到期及邀請期限比較。</param>
    /// <param name="cancellationToken">當次呼叫取消訊號；同步 SDK 返回後重新檢查。</param>
    /// <returns>已確認或以同案讀回復原的正式草稿 ID；拒絕時為 null。</returns>
    public Guid? SavePending(InviteRedemption redemption, PendingRegistration request, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VerifyDeployment();
        if (redemption is null || request is null || redemption.Purpose != InvitePurpose.ProxyRegistration ||
            redemption.InviteId == Guid.Empty || redemption.OperationId == Guid.Empty ||
            redemption.TargetContactId.HasValue || redemption.Scope != request.Scope ||
            redemption.Scope.ChurchId == Guid.Empty || redemption.Scope.ChannelId == Guid.Empty ||
            redemption.LineUserId != request.LineUserId || redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 } eventId ||
            eventId.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)) || request.OperationId == Guid.Empty ||
            !D365InviteCodeHash.IsLineUser(redemption.LineUserId))
            return null;

        var utcNow = now.ToUniversalTime();
        var transactionStarted = false;
        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => SavePendingProxyWithinLease(service, redemption, request, utcNow,
                    () => transactionStarted = true, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (!transactionStarted)
        {
            throw;
        }
        catch (Exception writeFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => ReadCompletedProxyRegistration(service, redemption, request, clock.GetUtcNow(), cancellationToken),
                cancellationToken);
            if (recovered.HasValue)
                return recovered;
            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>在單一 lease 核對原事件、草稿與稽核，再以邀請 CAS 及兩筆 Create 原子提交。</summary>
    private Guid? SavePendingProxyWithinLease(IOrganizationService service, InviteRedemption redemption,
        PendingRegistration request, DateTimeOffset now, Action markTransactionStarted,
        CancellationToken cancellationToken)
    {
        VerifyInviteSchema(service);
        VerifyFailureSchema(service);
        D365TenantSettingsStore.VerifyPublishedKey(service, "new_memberdraft", "new_ak_memberdraft",
            "new_lineuserid", requireConcurrency: false, scopeField: "new_tenantid");
        D365TenantSettingsStore.VerifyPublishedKey(service, "new_auditentry", "new_ak_auditevent",
            "new_eventid", requireConcurrency: false, scopeField: "new_tenantid");
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;

        var invite = service.Retrieve(Table, redemption.InviteId, InviteColumns());
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesProxyInvite(invite, redemption, now))
            return null;

        if (HasAnyRedemptionFields(invite!))
            return ReadCompletedProxyRegistration(service, redemption, request, now, cancellationToken);
        if (invite.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } eligibleExpiry ||
            eligibleExpiry <= now.UtcDateTime)
            return null;

        var existingDraft = D365RegistrationDraftStore.ReadExisting(service, request, now.UtcDateTime, cancellationToken);
        if (existingDraft.HasValue)
            return null;

        var failure = ReadFailure(service, redemption.Scope.ChannelId, D365InviteCodeHash.HashSubject(redemption.LineUserId),
            now, cancellationToken);
        if (failure.IsLocked(now) || failure.Contains(redemption.OperationId))
            return null;

        var audit = ReadProxyRegistrationAudit(service, redemption, cancellationToken);
        if (audit is not null)
            return null;

        var failureReset = PrepareFailureReset(service, redemption.Scope.ChannelId, redemption.LineUserId,
            now, cancellationToken);
        var draft = D365RegistrationDraftStore.CreatePendingCandidate(request, now);
        var requests = new OrganizationRequestCollection
        {
            new UpdateRequest
            {
                Target = new Entity(Table, redemption.InviteId)
                {
                    RowVersion = ReadInviteRowVersion(invite!),
                    ["new_usedon"] = now.UtcDateTime,
                    ["new_redeemoperationid"] = redemption.OperationId.ToString("D"),
                    ["new_redeemersubjectdigest"] = D365InviteCodeHash.HashSubject(redemption.LineUserId)
                },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            },
            new CreateRequest { Target = draft },
            new CreateRequest { Target = CreateProxyRegistrationAudit(redemption, now) }
        };
        if (failureReset is not null)
            requests.Add(failureReset);

        cancellationToken.ThrowIfCancellationRequested();
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;
        markTransactionStarted();
        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false }) is not
            ExecuteTransactionResponse)
            throw new InvalidOperationException("ProxyRegistration 邀請與草稿沒有同筆交易確認。");

        var saved = ReadCompletedProxyRegistration(service, redemption, request, now, cancellationToken);
        return saved == draft.Id ? saved : null;
    }

    /// <summary>只沿原 InviteId、Webhook OperationId 及穩定草稿業務鍵確認先前已提交的同一交易。</summary>
    private Guid? ReadCompletedProxyRegistration(IOrganizationService service, InviteRedemption redemption,
        PendingRegistration request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        VerifyInviteSchema(service);
        if (!scopeVerifier.IsCurrentScope(service, redemption.Scope, cancellationToken))
            return null;
        var invite = service.Retrieve(Table, redemption.InviteId, InviteColumns());
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesProxyInvite(invite, redemption, now) ||
            invite!.GetAttributeValue<DateTime?>("new_usedon") is not { Kind: DateTimeKind.Utc } usedOn ||
            usedOn > now.UtcDateTime ||
            invite.GetAttributeValue<string>("new_redeemoperationid") != redemption.OperationId.ToString("D") ||
            invite.GetAttributeValue<string>("new_redeemersubjectdigest") is not { Length: 64 } digest ||
            !FixedDigestEquals(digest, D365InviteCodeHash.HashSubject(redemption.LineUserId)) ||
            IsSet(invite, "new_usedbycontactid"))
            return null;

        var draftId = D365RegistrationDraftStore.ReadExisting(service, request, now.UtcDateTime, cancellationToken);
        var audit = ReadProxyRegistrationAudit(service, redemption, cancellationToken);
        if (draftId is not Guid id || id == Guid.Empty || audit is null || !MatchesProxyRegistrationAudit(audit, redemption))
            return null;
        VerifyFailureReset(service, redemption.Scope.ChannelId, redemption.LineUserId, now, cancellationToken);
        return id;
    }

    /// <summary>邀請必須為原教會、原 Channel、ProxyRegistration 且尚未撤銷或過期。</summary>
    private static bool MatchesProxyInvite(Entity? invite, InviteRedemption redemption, DateTimeOffset now) =>
        invite is { LogicalName: Table } && invite.Id == redemption.InviteId &&
        invite.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
        ReadInviteScope(invite) == redemption.Scope &&
        invite.GetAttributeValue<OptionSetValue>("new_purpose") is { Value: 100000002 } &&
        !IsSet(invite, "new_revokedon") &&
        invite.GetAttributeValue<DateTime?>("new_expireson") is { Kind: DateTimeKind.Utc } expires &&
        (!IsSet(invite, "new_usedon") ||
            invite.GetAttributeValue<DateTime?>("new_usedon") is { Kind: DateTimeKind.Utc } usedOn && usedOn <= expires) &&
        ValidRowVersion(invite.RowVersion);

    /// <summary>邀請列更新必須使用 SDK 正式 RowVersion，缺值或非正整數即拒絕。</summary>
    private static string ReadInviteRowVersion(Entity invite)
    {
        var version = invite.RowVersion;
        if (version is null && invite.Attributes.TryGetValue("versionnumber", out var value) && value is long number)
            version = number.ToString(CultureInfo.InvariantCulture);
        return ValidRowVersion(version) ? version! : throw new InvalidOperationException("原邀請缺少有效 RowVersion。");
    }

    /// <summary>讀取原 EventId 與教會下至多一筆唯一 audit；重複或異範圍 audit 停止續作。</summary>
    private static Entity? ReadProxyRegistrationAudit(IOrganizationService service, InviteRedemption redemption,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_auditentry")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_eventid", "new_entity", "new_recordid", "new_field",
                "new_correlationid")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, redemption.Scope.ChurchId);
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, redemption.OperationId.ToString("D"));
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("ProxyRegistration 原事件稽核讀回不唯一。");
        return rows.Entities.Count == 0 ? null : rows.Entities[0];
    }

    /// <summary>成功讀回的 audit 雙向指向原教會、邀請資料列與相同 Webhook OperationId。</summary>
    private static bool MatchesProxyRegistrationAudit(Entity audit, InviteRedemption redemption) =>
        audit is { LogicalName: "new_auditentry" } && audit.Id != Guid.Empty &&
        audit.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var tenant } &&
        tenant == redemption.Scope.ChurchId &&
        audit.GetAttributeValue<string>("new_eventid") == redemption.OperationId.ToString("D") &&
        audit.GetAttributeValue<string>("new_entity") == Table &&
        audit.GetAttributeValue<string>("new_recordid") == redemption.InviteId.ToString("D") &&
        audit.GetAttributeValue<string>("new_field") == "proxyregistration" &&
        audit.GetAttributeValue<string>("new_correlationid") == redemption.OperationId.ToString("D");

    /// <summary>不將尚未建立的 Contact 誤記成 actor，稽核固定記錄原邀請與原事件。</summary>
    private static Entity CreateProxyRegistrationAudit(InviteRedemption redemption, DateTimeOffset now) =>
        new("new_auditentry")
        {
            ["new_name"] = "G1-7 代註冊邀請續作",
            ["new_tenantid"] = new EntityReference("account", redemption.Scope.ChurchId),
            ["new_at"] = now.UtcDateTime,
            ["new_entity"] = Table,
            ["new_recordid"] = redemption.InviteId.ToString("D"),
            ["new_field"] = "proxyregistration",
            ["new_eventid"] = redemption.OperationId.ToString("D"),
            ["new_correlationid"] = redemption.OperationId.ToString("D")
        };

    /// <summary>建立或續用同一原作業邀請。僅在原列不存在時產生新候選，唯一鍵拒絕後不更換原 OperationId。</summary>
    public Task<IssuedInvite> IssueAsync(InviteIssueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyDeployment();
        ValidateIssue(request);

        var now = clock.GetUtcNow();
        Exception? lastDuplicate = null;
        for (var attempt = 0; attempt < MaximumCreateAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = D365InviteCodeHash.DeriveCode(request, attempt);
            var protectedCode = Protector(request.OperationId).Protect(code);
            if (protectedCode.Length is 0 or > 4000)
                throw new InvalidOperationException("受保護邀請碼超出已核定欄位容量。");

            var row = CreateInvite(request, code, protectedCode, now);
            try
            {
                var issued = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    VerifyInviteSchema(service);
                    if (!scopeVerifier.IsCurrentScope(service, request.Scope, cancellationToken))
                        throw new InvalidOperationException("邀請教會目前未配置到原 Channel。");
                    var original = ReadByOperation(service, request.OperationId, cancellationToken);
                    if (original is not null)
                        return ReadIssued(original, request, now);
                    var response = service.Execute(new CreateRequest { Target = row });
                    cancellationToken.ThrowIfCancellationRequested();
                    if (response is not CreateResponse create || create.id != request.OperationId)
                        throw new InvalidOperationException("D365 未確認原邀請主鍵。");
                    var confirmed = ReadByOperation(service, request.OperationId, cancellationToken);
                    return confirmed is null ? throw new InvalidOperationException("建立後未讀回原邀請列。")
                        : ReadIssued(confirmed, request, now);
                }, cancellationToken);
                return Task.FromResult(issued);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (FaultException<OrganizationServiceFault> fault) when (IsDuplicateKey(fault))
            {
                lastDuplicate = fault;
                var saved = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
                {
                    var original = ReadByOperation(service, request.OperationId, cancellationToken);
                    return original is not null && ReadInviteScope(original) is { } savedScope &&
                        scopeVerifier.IsCurrentScope(service, savedScope, cancellationToken) ? original : null;
                }, cancellationToken);
                if (saved is not null)
                    return Task.FromResult(ReadIssued(saved, request, now));

                var collision = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ReadByHash(service, D365InviteCodeHash.HashCode(code), cancellationToken), cancellationToken);
                if (collision is not null)
                    continue;

                ExceptionDispatchInfo.Capture(fault).Throw();
            }
            catch (Exception writeFailure) when (writeFailure is not OperationCanceledException)
            {
                var saved = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
                {
                    var original = ReadByOperation(service, request.OperationId, cancellationToken);
                    return original is not null && ReadInviteScope(original) is { } savedScope &&
                        scopeVerifier.IsCurrentScope(service, savedScope, cancellationToken) ? original : null;
                }, cancellationToken);
                if (saved is not null)
                    return Task.FromResult(ReadIssued(saved, request, now));
                ExceptionDispatchInfo.Capture(writeFailure).Throw();
            }
        }

        throw new InvalidOperationException("無法配置唯一邀請碼。", lastDuplicate);
    }

    /// <summary>驗證同 Channel 主體鎖定後，以同一交易耗用邀請及歸零該主體的失敗窗口。</summary>
    public Task<InviteRedemption?> RedeemAsync(InviteRedeemRequest request, CancellationToken cancellationToken)
        => RedeemCoreAsync(request, deferPurposeOwner: false, cancellationToken);

    /// <summary>訊息入口只驗證用途候選，保留邀請未耗用至目的處理器的權威交易。</summary>
    public Task<InviteRedemption?> RedeemForDispatchAsync(InviteRedeemRequest request, CancellationToken cancellationToken)
        => RedeemCoreAsync(request, deferPurposeOwner: true, cancellationToken);

    /// <summary>共用同 Channel 鎖定、邀請驗證、失敗紀錄及未知結果讀回，差異只在用途是否交由交易 owner 完成。</summary>
    private Task<InviteRedemption?> RedeemCoreAsync(InviteRedeemRequest request, bool deferPurposeOwner,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VerifyDeployment();
        if (request is null || request.Scope.ChannelId == Guid.Empty || request.OperationId == Guid.Empty ||
            request.SourceWebhookEventId is not { Length: >= 1 and <= 200 } eventId || eventId.Any(char.IsControl) ||
            !D365InviteCodeHash.IsLineUser(request.LineUserId))
            return Task.FromResult<InviteRedemption?>(null);

        var normalizedCode = D365InviteCodeHash.Normalize(request.Code);
        var codeHash = normalizedCode is null ? null : D365InviteCodeHash.HashCode(normalizedCode);
        var subjectDigest = D365InviteCodeHash.HashSubject(request.LineUserId);
        var now = clock.GetUtcNow();
        try
        {
            var redeemed = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
            {
                VerifyInviteSchema(service);
                VerifyFailureSchema(service);
                var invite = codeHash is null ? null : ReadByHash(service, codeHash, cancellationToken, includeInvite: true);
                if (invite is not null && ReadInviteScope(invite) is { } originalScope &&
                    scopeVerifier.IsCurrentScope(service, originalScope, cancellationToken) &&
                    TryReadRedemption(invite, request, codeHash!, subjectDigest, now, out var previous))
                    return previous;

                // 欄位不完整時代表可能有未知提交，不能再交用途 owner，也不把無法歸屬的部分狀態記成新的碼錯。
                // 完整但屬其他 OperationId 的兌換仍走一般失敗計數，保留並行錯碼的既有節流契約。
                if (invite is not null && HasAnyRedemptionFields(invite) && !HasCompleteRedemptionShape(invite))
                    return null;

                if (!deferPurposeOwner && invite?.GetAttributeValue<OptionSetValue>("new_purpose") is { Value: 100000000 })
                    throw new InvalidOperationException("管理員邀請必須由同交易綁定用途 owner 完成兌換。");

                var failure = ReadFailure(service, request.Scope.ChannelId, subjectDigest, now, cancellationToken);
                if (failure.IsLocked(now))
                    return null;

                if (invite is null || !IsEligible(invite, request.Scope, codeHash!, now, service, cancellationToken))
                {
                    RecordFailure(service, request.Scope.ChannelId, subjectDigest, request.OperationId, now,
                        cancellationToken);
                    return null;
                }

                if (deferPurposeOwner && invite.GetAttributeValue<OptionSetValue>("new_purpose") is { Value: var purposeValue } &&
                    TryPurpose(purposeValue, out _))
                {
                    if (failure.IsLocked(now) || failure.Contains(request.OperationId))
                        return null;
                    return CreateRedemption(invite, request);
                }

                return CommitRedemption(service, invite, failure, request, codeHash!, subjectDigest, now,
                    cancellationToken);
            }, cancellationToken);
            return Task.FromResult<InviteRedemption?>(redeemed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception writeFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
            {
                VerifyInviteSchema(service);
                if (codeHash is not null && ReadByHash(service, codeHash, cancellationToken, includeInvite: true) is { } invite &&
                    ReadInviteScope(invite) is { } recoveredScope &&
                    scopeVerifier.IsCurrentScope(service, recoveredScope, cancellationToken) &&
                    TryReadRedemption(invite, request, codeHash, subjectDigest, clock.GetUtcNow(), out var receipt))
                    return receipt;

                VerifyFailureSchema(service);
                return ReadFailure(service, request.Scope.ChannelId, subjectDigest, clock.GetUtcNow(), cancellationToken)
                    .Contains(request.OperationId) ? null : Rethrow<InviteRedemption?>(writeFailure);
            }, cancellationToken);
            return Task.FromResult(recovered);
        }
    }

    /// <summary>建立本次用途交易交接回執；此值只證明驗證通過，不證明邀請已耗用。</summary>
    private static InviteRedemption CreateRedemption(Entity invite, InviteRedeemRequest request)
    {
        var scope = ReadInviteScope(invite) ?? throw new InvalidOperationException("邀請缺少權威範圍。");
        if (invite.Id == Guid.Empty || invite.GetAttributeValue<OptionSetValue>("new_purpose") is not { Value: var value } ||
            !TryPurpose(value, out var purpose) || !ReadTargetContact(invite, out var targetContact) ||
            purpose == InvitePurpose.MemberBinding && targetContact is null ||
            (purpose is InvitePurpose.Administrator or InvitePurpose.ProxyRegistration) && targetContact.HasValue)
            throw new InvalidOperationException("邀請用途或主鍵無效。");
        return new InviteRedemption(invite.Id, scope, purpose, request.LineUserId, targetContact)
        {
            OperationId = request.OperationId,
            SourceWebhookEventId = request.SourceWebhookEventId
        };
    }

    /// <summary>部分耗用欄位不是失敗碼，也不可由訊息入口自動補寫或轉成重試成功。</summary>
    private static bool HasAnyRedemptionFields(Entity invite) =>
        IsSet(invite, "new_usedon") || IsSet(invite, "new_usedbycontactid") ||
        IsSet(invite, "new_redeemoperationid") || IsSet(invite, "new_redeemersubjectdigest");

    /// <summary>辨認最小完整耗用形狀，讓其他事件的重用碼仍計入失敗鎖；原事件相符另由收據核對。</summary>
    private static bool HasCompleteRedemptionShape(Entity invite) =>
        invite.GetAttributeValue<DateTime?>("new_usedon") is { Kind: DateTimeKind.Utc } usedOn &&
        usedOn != default &&
        Guid.TryParseExact(invite.GetAttributeValue<string>("new_redeemoperationid"), "D", out var operationId) &&
        operationId != Guid.Empty &&
        invite.GetAttributeValue<string>("new_redeemersubjectdigest") is { Length: 64 } digest &&
        digest.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F') &&
        (!IsSet(invite, "new_usedbycontactid") ||
            invite.GetAttributeValue<EntityReference>("new_usedbycontactid") is { LogicalName: "contact", Id: var contactId } &&
            contactId != Guid.Empty);

    /// <summary>以同教會、同 Channel 的邀請列版本 CAS 撤銷，已耗用、到期或部分狀態不完整皆拒絕。</summary>
    public Task<bool> RevokeAsync(InviteScope scope, Guid inviteId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VerifyDeployment();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || inviteId == Guid.Empty)
            return Task.FromResult(false);

        var now = clock.GetUtcNow();
        try
        {
            var revoked = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
            {
                VerifyInviteSchema(service);
                if (!scopeVerifier.IsCurrentScope(service, scope, cancellationToken))
                    return false;
                var row = ReadById(service, inviteId, cancellationToken);
                if (!IsUnredeemed(row, scope) || row!.GetAttributeValue<DateTime?>("new_expireson") is not { } expires ||
                    expires <= now.UtcDateTime || !ValidRowVersion(row.RowVersion))
                    return false;
                var update = new Entity(Table, inviteId)
                {
                    RowVersion = row.RowVersion,
                    ["new_revokedon"] = now.UtcDateTime
                };
                var response = service.Execute(new UpdateRequest
                {
                    Target = update,
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
                cancellationToken.ThrowIfCancellationRequested();
                if (response is not UpdateResponse)
                    throw new InvalidOperationException("D365 未確認邀請撤銷更新。");
                var confirmed = ReadById(service, inviteId, cancellationToken);
                return IsUnredeemed(confirmed, scope) == false &&
                    confirmed?.GetAttributeValue<DateTime?>("new_revokedon") == now.UtcDateTime;
            }, cancellationToken);
            return Task.FromResult(revoked);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception writeFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var confirmed = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service => scopeVerifier.IsCurrentScope(service, scope, cancellationToken)
                    ? ReadById(service, inviteId, cancellationToken)
                    : null, cancellationToken);
            if (confirmed?.GetAttributeValue<DateTime?>("new_revokedon") == now.UtcDateTime &&
                ReferenceMatches(confirmed, "new_tenantid", "account", scope.ChurchId) &&
                ReferenceMatches(confirmed, "new_channelid", "new_linechannel", scope.ChannelId))
                return Task.FromResult(true);
            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>在持有邀請與失敗摘要同一 SDK 租約時提交兌換；RowVersion 競爭由原事件重查處理。</summary>
    private InviteRedemption? CommitRedemption(IOrganizationService service, Entity invite, FailureSnapshot failure,
        InviteRedeemRequest request, string codeHash, string subjectDigest, DateTimeOffset now, CancellationToken ct)
    {
        Entity? candidate = invite;
        var failures = failure;
        Exception? lastConflict = null;
        for (var retry = 0; retry < MaximumCasRetries; retry++)
        {
            ct.ThrowIfCancellationRequested();
            if (candidate is null)
                return null;
            if (ReadInviteScope(candidate) is not { } candidateScope ||
                !scopeVerifier.IsCurrentScope(service, candidateScope, ct))
                return null;
            if (TryReadRedemption(candidate, request, codeHash, subjectDigest, now, out var replay))
                return replay;
            if (!ValidRowVersion(candidate.RowVersion) ||
                !IsEligible(candidate, request.Scope, codeHash, now, service, ct))
            {
                RecordFailure(service, request.Scope.ChannelId, subjectDigest, request.OperationId, now, ct);
                return null;
            }
            if (failures.IsLocked(now) || failures.Contains(request.OperationId))
                return null;

            var update = new Entity(Table, candidate.Id)
            {
                RowVersion = candidate.RowVersion,
                ["new_usedon"] = now.UtcDateTime,
                ["new_redeemoperationid"] = request.OperationId.ToString("D"),
                ["new_redeemersubjectdigest"] = subjectDigest
            };
            var requests = new OrganizationRequestCollection
            {
                new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }
            };
            if (failures.Row is { } savedFailure)
                requests.Add(BuildFailureReset(savedFailure, now));

            try
            {
                var result = service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false });
                ct.ThrowIfCancellationRequested();
                if (result is not ExecuteTransactionResponse)
                    throw new InvalidOperationException("D365 未確認邀請兌換交易。");
                var confirmed = ReadByHash(service, codeHash, ct, includeInvite: true);
                if (confirmed is null || !TryReadRedemption(confirmed, request, codeHash, subjectDigest, now,
                        out var redemption))
                    throw new InvalidOperationException("邀請兌換提交後未讀回原事件收據。");
                if (failures.Row is not null)
                {
                    var reset = ReadFailure(service, request.Scope.ChannelId, subjectDigest, now, ct);
                    if (reset.Attempts.Count != 0 || reset.IsLocked(now))
                        throw new InvalidOperationException("邀請成功後未讀回清除的失敗窗口。");
                }
                return redemption;
            }
            catch (FaultException<OrganizationServiceFault> fault) when (IsConcurrentFailure(fault))
            {
                lastConflict = fault;
                candidate = ReadByHash(service, codeHash, ct, includeInvite: true);
                failures = ReadFailure(service, request.Scope.ChannelId, subjectDigest, now, ct);
            }
        }

        throw new InvalidOperationException("邀請兌換併發競爭超過重試上限，原事件須對帳。", lastConflict);
    }

    /// <summary>檢查碼、教會、原 Channel、有效期及未耗用狀態，最後在相同租約重驗現行配發。</summary>
    private bool IsEligible(Entity row, InviteScope requestedScope, string codeHash, DateTimeOffset now,
        IOrganizationService service, CancellationToken ct)
    {
        if (ReadInviteScope(row) is not { } scope || scope.ChannelId != requestedScope.ChannelId ||
            requestedScope.ChurchId != Guid.Empty && requestedScope.ChurchId != scope.ChurchId ||
            row.GetAttributeValue<string>("new_codehash") != codeHash ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<OptionSetValue>("new_purpose") is not { Value: var purpose } ||
            purpose is not (100000000 or 100000001 or 100000002) ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires ||
            expires <= now.UtcDateTime || !ValidRowVersion(row.RowVersion) ||
            IsSet(row, "new_revokedon") || IsSet(row, "new_usedon") || IsSet(row, "new_usedbycontactid") ||
            IsSet(row, "new_redeemoperationid") || IsSet(row, "new_redeemersubjectdigest") ||
            !ReadTargetContact(row, out _))
            return false;

        return scopeVerifier.IsCurrentScope(service, scope, ct);
    }

    /// <summary>只讓完整、相同 scope、相同主體與原作業讀回既有耗用收據，並列出原保存用途。</summary>
    private static bool TryReadRedemption(Entity row, InviteRedeemRequest request, string codeHash, string subjectDigest,
        DateTimeOffset now, out InviteRedemption? redemption)
    {
        redemption = null;
        var scope = ReadInviteScope(row);
        if (scope is null || row.GetAttributeValue<OptionSetValue>("new_purpose") is not { Value: var purposeValue } ||
            !TryPurpose(purposeValue, out var purpose))
            return false;

        var expectedDigest = subjectDigest;
        if (IsSet(row, "new_usedbycontactid"))
        {
            if (row.GetAttributeValue<EntityReference>("new_usedbycontactid") is not
                { LogicalName: "contact", Id: var usedByContactId } || usedByContactId == Guid.Empty)
                return false;
            if (purpose == InvitePurpose.MemberBinding &&
                (!ReadTargetContact(row, out var targetContactId) || targetContactId != usedByContactId))
                return false;
            expectedDigest = D365AdminBindingStore.CreateBindingKey(scope.Value.ChurchId, request.LineUserId);
        }

        if (scope.Value.ChannelId != request.Scope.ChannelId ||
            request.Scope.ChurchId != Guid.Empty && request.Scope.ChurchId != scope.Value.ChurchId ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<string>("new_codehash") != codeHash ||
            row.GetAttributeValue<DateTime?>("new_usedon") is not { Kind: DateTimeKind.Utc } usedAt ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires ||
            usedAt >= expires || usedAt > now.UtcDateTime ||
            row.GetAttributeValue<string>("new_redeemoperationid") != request.OperationId.ToString("D") ||
            row.GetAttributeValue<string>("new_redeemersubjectdigest") is not { Length: 64 } savedDigest ||
            !FixedDigestEquals(savedDigest, expectedDigest) || !ReadTargetContact(row, out var target))
            return false;

        // 資料列已對上原通道、主體與衍生作業，回執才可附帶已驗的本次 Webhook 事件。
        redemption = new InviteRedemption(row.Id, scope.Value, purpose, request.LineUserId, target)
        {
            OperationId = request.OperationId,
            SourceWebhookEventId = request.SourceWebhookEventId
        };
        return true;
    }

    /// <summary>記錄單次失敗事件並更新 15 分鐘窗口。原事件重送只讀回，不重複增加次數。</summary>
    private static void RecordFailure(IOrganizationService service, Guid channelId, string subjectDigest,
        Guid operationId, DateTimeOffset now, CancellationToken ct)
    {
        Exception? lastConflict = null;
        for (var retry = 0; retry < MaximumCasRetries; retry++)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = ReadFailure(service, channelId, subjectDigest, now, ct);
            if (snapshot.IsLocked(now) || snapshot.Contains(operationId))
                return;

            var attempts = snapshot.Attempts.Where(item => item.AtUtc > now - AttemptWindow).ToList();
            if (attempts.Count < MaximumFailureAttempts)
                attempts.Add(new FailureAttempt(operationId.ToString("D"), now));
            var lockedUntil = attempts.Count >= LockoutThreshold || snapshot.Attempts.Count >= MaximumFailureAttempts
                ? now.Add(AttemptWindow).UtcDateTime
                : (DateTime?)null;
            var operation = BuildFailureUpdate(snapshot.Row, channelId, subjectDigest, attempts, lockedUntil, now);
            try
            {
                var response = service.Execute(new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection { operation },
                    ReturnResponses = false
                });
                ct.ThrowIfCancellationRequested();
                if (response is not ExecuteTransactionResponse)
                    throw new InvalidOperationException("D365 未確認邀請失敗計數交易。");
                var confirmed = ReadFailure(service, channelId, subjectDigest, now, ct);
                if (!confirmed.Contains(operationId) || confirmed.Attempts.Count != attempts.Count ||
                    (lockedUntil is not null && !confirmed.IsLocked(now)))
                    throw new InvalidOperationException("邀請失敗事件提交後未能由原鍵讀回。");
                return;
            }
            catch (FaultException<OrganizationServiceFault> fault) when (IsConcurrentFailure(fault))
            {
                lastConflict = fault;
            }
        }

        throw new InvalidOperationException("邀請失敗窗口競爭超過重試上限，必須沿原事件對帳。", lastConflict);
    }

    /// <summary>建立原子更新候選；缺列用固定主鍵 Create，其餘只允許 RowVersion CAS。</summary>
    private static OrganizationRequest BuildFailureUpdate(Entity? current, Guid channelId, string subjectDigest,
        IReadOnlyList<FailureAttempt> attempts, DateTime? lockedUntil, DateTimeOffset now)
    {
        var recent = JsonSerializer.Serialize(attempts);
        if (recent.Length > 4000)
            throw new InvalidOperationException("邀請失敗摘要超出已核定欄位容量。");
        var values = new Entity(FailureTable, current?.Id ??
            DeterministicGuid.Create("Gs2.Invite.Failure.v1", channelId, subjectDigest))
        {
            ["new_name"] = "GoodShepherd2 邀請失敗摘要",
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_subjectdigest"] = subjectDigest,
            ["new_recentattempts"] = recent,
            ["new_failedattempts"] = attempts.Count,
            ["new_lockoutuntil"] = lockedUntil is null ? null : WholeSecond(lockedUntil.Value),
            ["new_lastattempton"] = WholeSecond(now.UtcDateTime)
        };
        if (current is null)
            return new CreateRequest { Target = values };
        if (!ValidRowVersion(current.RowVersion))
            throw new InvalidOperationException("邀請失敗摘要缺少併發版本。");
        values.RowVersion = current.RowVersion;
        return new UpdateRequest { Target = values, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>成功耗用時清除同主體的失敗窗口，與邀請 CAS 同一 ExecuteTransactionRequest 原子提交。</summary>
    private static UpdateRequest BuildFailureReset(Entity row, DateTimeOffset now)
    {
        if (!ValidRowVersion(row.RowVersion))
            throw new InvalidOperationException("邀請失敗摘要缺少併發版本。");
        return new UpdateRequest
        {
            Target = new Entity(FailureTable, row.Id)
            {
                RowVersion = row.RowVersion,
                ["new_recentattempts"] = "[]",
                ["new_failedattempts"] = 0,
                ["new_lockoutuntil"] = null,
                ["new_lastattempton"] = WholeSecond(now.UtcDateTime)
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>
    /// 由管理員綁定交易 owner 重讀同 Channel／主體摘要，將成功清窗候選納入原子交易。
    /// 缺摘要列時沒有清除操作；表、鍵或欄位能力不符時拒絕整筆綁定。
    /// </summary>
    internal static UpdateRequest? PrepareFailureReset(IOrganizationService service, Guid channelId, string lineUserId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (channelId == Guid.Empty || !D365InviteCodeHash.IsLineUser(lineUserId))
            throw new ArgumentException("邀請失敗摘要範圍無效。");
        VerifyFailureSchema(service);
        var snapshot = ReadFailure(service, channelId, D365InviteCodeHash.HashSubject(lineUserId), now, cancellationToken);
        return snapshot.Row is null ? null : BuildFailureReset(snapshot.Row, now);
    }

    /// <summary>同原 Channel／主體鍵讀回窗口清空狀態，不能把不完整或未知結果當成功。</summary>
    internal static void VerifyFailureReset(IOrganizationService service, Guid channelId, string lineUserId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshot = ReadFailure(service, channelId, D365InviteCodeHash.HashSubject(lineUserId), now, cancellationToken);
        if (snapshot.Attempts.Count != 0 || snapshot.IsLocked(now))
            throw new InvalidOperationException("管理員邀請交易後未讀回清除的失敗窗口。");
    }

    /// <summary>每次兌換前確認只新增的失敗摘要實體、複合 Active 鍵及 RowVersion 已發布。</summary>
    internal static void VerifyFailureSchema(IOrganizationService service)
    {
        if (service.Execute(new RetrieveEntityRequest
            {
                LogicalName = FailureTable,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != FailureTable ||
            metadata.PrimaryIdAttribute != "new_inviteredeemfailureid" || metadata.IsOptimisticConcurrencyEnabled != true ||
            metadata.Keys?.Where(key => key?.LogicalName == "new_ak_inviteredeemfailure").Take(2).ToArray() is not
                [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { Length: 2 } attributes }]
                || !attributes.Contains("new_channelid", StringComparer.Ordinal) ||
                !attributes.Contains("new_subjectdigest", StringComparer.Ordinal) || metadata.Attributes is null ||
            !RequiredFailureFields.All(name => metadata.Attributes.Any(attribute => attribute?.LogicalName == name)) ||
            metadata.Attributes.First(attribute => attribute?.LogicalName == "new_recentattempts") is not
                MemoAttributeMetadata { MaxLength: 4000 })
            throw new InvalidOperationException("邀請失敗摘要已發布鍵、欄位或版本能力不符合候選契約。");
    }

    /// <summary>由原實體主鍵讀回唯一完整邀請，為未知撤銷結果及精確原作業核對使用。</summary>
    private static Entity? ReadById(IOrganizationService service, Guid inviteId, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = InviteColumns(), TopCount = 2 };
        query.Criteria.AddCondition("new_memberinviteid", ConditionOperator.Equal, inviteId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("原邀請主鍵讀回不唯一。");
        if (rows.Entities.Count == 0)
            return null;
        return rows.Entities[0] is { LogicalName: Table, Id: var id } row && id == inviteId
            ? row
            : throw new InvalidOperationException("原邀請主鍵讀回不一致。");
    }

    /// <summary>在交易 SDK 內讀取唯一已使用碼，完整投影只在當次租約存活。</summary>
    private static Entity? ReadByHash(IOrganizationService service, string hash, CancellationToken ct,
        bool includeInvite = false)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = includeInvite ? InviteColumns() : new ColumnSet("new_memberinviteid", "new_codehash"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_codehash", ConditionOperator.Equal, hash);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("邀請碼 Active 鍵讀回不唯一。");
        if (rows.Entities.Count == 0)
            return null;
        return rows.Entities[0] is { LogicalName: Table, Id: var id } row && id != Guid.Empty &&
            row.GetAttributeValue<string>("new_codehash") == hash
            ? row
            : throw new InvalidOperationException("邀請碼 Active 鍵投影不一致。");
    }

    /// <summary>只有 Account 與正式 Channel Lookup 均有效時，才可將邀請轉成教會範圍。</summary>
    private static InviteScope? ReadInviteScope(Entity row) =>
        row.LogicalName == Table && row.Id != Guid.Empty &&
        row.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var church } && church != Guid.Empty &&
        row.GetAttributeValue<EntityReference>("new_channelid") is { LogicalName: "new_linechannel", Id: var channel } && channel != Guid.Empty
            ? new InviteScope(church, channel)
            : null;

    /// <summary>檢查選填目標 Contact 型別；缺值合法，任何其他非空型別都拒絕。</summary>
    private static bool ReadTargetContact(Entity row, out Guid? target)
    {
        target = null;
        if (!row.Attributes.TryGetValue("new_contactid", out var value) || value is null)
            return true;
        if (value is not EntityReference { LogicalName: "contact", Id: var id } || id == Guid.Empty)
            return false;
        target = id;
        return true;
    }

    /// <summary>撤銷只能針對精確同教會、同 Channel 且所有耗用欄仍為空的啟用列。</summary>
    private static bool IsUnredeemed(Entity? row, InviteScope scope) =>
        row is { LogicalName: Table } && row.Id != Guid.Empty &&
        row.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
        ReferenceMatches(row, "new_tenantid", "account", scope.ChurchId) &&
        ReferenceMatches(row, "new_channelid", "new_linechannel", scope.ChannelId) &&
        !IsSet(row, "new_revokedon") && !IsSet(row, "new_usedon") && !IsSet(row, "new_usedbycontactid") &&
        !IsSet(row, "new_redeemoperationid") && !IsSet(row, "new_redeemersubjectdigest");

    /// <summary>只接受由 D365 既有 Purpose Choice 映射出的三種邀請用途。</summary>
    private static bool TryPurpose(int value, out InvitePurpose purpose)
    {
        purpose = value switch
        {
            100000000 => InvitePurpose.Administrator,
            100000001 => InvitePurpose.MemberBinding,
            100000002 => InvitePurpose.ProxyRegistration,
            _ => 0
        };
        return value is 100000000 or 100000001 or 100000002;
    }

    /// <summary>版本須為正整數文字，避免無條件更新把競爭者或未知原列覆寫。</summary>
    private static bool ValidRowVersion(string? value) =>
        value is { Length: >= 1 and <= 20 } && value[0] != '0' &&
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0;

    /// <summary>摘要欄只保存固定長度十六進位雜湊，比對時採 constant-time 並立即清除暫存位元組。</summary>
    private static bool FixedDigestEquals(string left, string right)
    {
        if (left.Length != 64 || right.Length != 64 || !left.All(Uri.IsHexDigit) || !right.All(Uri.IsHexDigit))
            return false;
        var leftBytes = Convert.FromHexString(left);
        var rightBytes = Convert.FromHexString(right);
        try { return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes); }
        finally
        {
            CryptographicOperations.ZeroMemory(leftBytes);
            CryptographicOperations.ZeroMemory(rightBytes);
        }
    }

    /// <summary>讀取失敗事件 JSON，拒絕超量、重複、無效或非遞增操作識別。</summary>
    private static bool TryReadFailureAttempts(string json, DateTimeOffset now, out List<FailureAttempt> attempts)
    {
        attempts = [];
        try
        {
            var parsed = JsonSerializer.Deserialize<List<FailureAttempt>>(json, FailureReadOptions);
            if (parsed is null || parsed.Count > MaximumFailureAttempts)
                return false;
            var ids = new HashSet<Guid>();
            DateTimeOffset? previous = null;
            foreach (var item in parsed)
            {
                if (!Guid.TryParseExact(item.OperationId, "D", out var operation) || operation == Guid.Empty ||
                    !ids.Add(operation) || item.AtUtc.Offset != TimeSpan.Zero || item.AtUtc > now ||
                    previous is { } last && item.AtUtc < last)
                    return false;
                previous = item.AtUtc;
            }
            attempts = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>整秒投影只供 D365 欄位交叉核對。保留原 JSON 事件時間，避免縮短十五分鐘視窗。</summary>
    private static DateTime WholeSecond(DateTime utc) => utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));

    /// <summary>鎖定期限必須與五筆失敗窗口及其最後事件相符；成功清零可保留更新時間。</summary>
    private static bool ValidLockoutValue(Entity row, int failedCount, IReadOnlyList<FailureAttempt> attempts,
        DateTime lastAttemptUtc)
    {
        var hasLockout = row.Attributes.TryGetValue("new_lockoutuntil", out var value) && value is not null;
        if (attempts.Count == 0)
            return failedCount == 0 && !hasLockout;

        var original = attempts[^1].AtUtc.UtcDateTime;
        if ((original != lastAttemptUtc && WholeSecond(original) != lastAttemptUtc) ||
            failedCount >= LockoutThreshold != hasLockout)
            return false;

        return !hasLockout || value is DateTime { Kind: DateTimeKind.Utc } lockoutUntil &&
            lockoutUntil == lastAttemptUtc.Add(AttemptWindow);
    }

    /// <summary>Concurrent alternate-key insertion or IfRowVersionMatches rejection may reread and retry.</summary>
    private static bool IsConcurrentFailure(FaultException<OrganizationServiceFault> fault) =>
        IsDuplicateKey(fault) || fault.Detail?.ErrorCode == ConcurrencyConflict;

    /// <summary>Lookup 必須同時符合實體名稱及非空正式主鍵。</summary>
    private static bool ReferenceMatches(Entity row, string field, string entity, Guid id) =>
        id != Guid.Empty && row.GetAttributeValue<EntityReference>(field) is { LogicalName: var type, Id: var actual } &&
        type == entity && actual == id;

    /// <summary>失敗事件只保留原作業識別及 UTC 時間，不含輸入邀請碼或 LINE 主體。</summary>
    private sealed record FailureAttempt(string OperationId, DateTimeOffset AtUtc);

    /// <summary>一次失敗窗口快照，擁有者只保留在單一 SDK 交易及其有限重試範圍。</summary>
    private sealed record FailureSnapshot(Entity? Row, List<FailureAttempt> Attempts)
    {
        /// <summary>不存在的摘要列由建立候選按完整 Channel 與主體摘要衍生正式主鍵。</summary>
        internal static FailureSnapshot Empty() => new(null, []);

        /// <summary>鎖定時間尚未屆滿時拒絕所有新猜測。</summary>
        internal bool IsLocked(DateTimeOffset now) =>
            Row?.GetAttributeValue<DateTime?>("new_lockoutuntil") is { Kind: DateTimeKind.Utc } &&
            Attempts.Count > 0 && Attempts[^1].AtUtc.Add(AttemptWindow) > now;

        /// <summary>在窗口內重送原事件不再次計數。</summary>
        internal bool Contains(Guid operationId) =>
            Attempts.Any(attempt => attempt.OperationId == operationId.ToString("D"));
    }

    /// <summary>以 Channel 與主體摘要為固定鍵讀到的已驗資料，缺列時回傳空 snapshot。</summary>
    private static FailureSnapshot ReadFailure(IOrganizationService service, Guid channelId, string subjectDigest,
        DateTimeOffset now, CancellationToken ct)
    {
        var query = new QueryExpression(FailureTable)
        {
            ColumnSet = new ColumnSet("new_channelid", "new_subjectdigest", "new_recentattempts", "new_failedattempts",
                "new_lockoutuntil", "new_lastattempton", "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
        query.Criteria.AddCondition("new_subjectdigest", ConditionOperator.Equal, subjectDigest);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("邀請失敗摘要未能唯一讀回。");
        if (rows.Entities.Count == 0)
            return FailureSnapshot.Empty();

        var row = rows.Entities[0];
        if (row is not { LogicalName: FailureTable, Id: var id, RowVersion: { Length: > 0 } version } ||
            id != DeterministicGuid.Create("Gs2.Invite.Failure.v1", channelId, subjectDigest) ||
            !ReferenceMatches(row, "new_channelid", "new_linechannel", channelId) ||
            row.GetAttributeValue<string>("new_subjectdigest") != subjectDigest ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) || sequence == 0 ||
            row.GetAttributeValue<string>("new_recentattempts") is not { Length: <= 4000 } json ||
            row.GetAttributeValue<int?>("new_failedattempts") is not { } failedCount ||
            row.GetAttributeValue<DateTime?>("new_lastattempton") is not { Kind: DateTimeKind.Utc } lastAttemptUtc ||
            !TryReadFailureAttempts(json, now, out var attempts) || failedCount != attempts.Count ||
            !ValidLockoutValue(row, failedCount, attempts, lastAttemptUtc))
            throw new InvalidOperationException("邀請失敗摘要欄位、版次或事件資料無效。");

        return new FailureSnapshot(row, attempts);
    }

    /// <summary>只允許 goodshepherd20 已核定測試組織，並在取得租約後由共同入口再驗 WhoAmI。</summary>
    private void VerifyDeployment()
    {
        if (manager is null || deployment is null || protection is null || clock is null ||
            deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("邀請服務只允許固定 goodshepherd20 測試組織。");
    }

    /// <summary>檢查可信伺服器建立的發碼命令。格式檢查不替代上游核對權限及 Channel 配發。</summary>
    private static void ValidateIssue(InviteIssueRequest request)
    {
        if (request.Scope.ChurchId == Guid.Empty || request.Scope.ChannelId == Guid.Empty || request.OperationId == Guid.Empty ||
            request.Purpose is not (InvitePurpose.Administrator or InvitePurpose.MemberBinding or InvitePurpose.ProxyRegistration) ||
            request.IssuerContactId == Guid.Empty || request.TargetContactId == Guid.Empty ||
            request.Purpose == InvitePurpose.MemberBinding && request.TargetContactId is null ||
            request.IsAdministratorHandover &&
            (request.Purpose != InvitePurpose.Administrator || request.IssuerContactId is null))
            throw new ArgumentException("邀請發碼範圍或用途無效。", nameof(request));
    }

    /// <summary>以主鍵讀回本次 OperationId 對應的唯一原邀請；多列或錯主鍵不轉成新建。</summary>
    private static Entity? ReadByOperation(IOrganizationService service, Guid operationId, CancellationToken ct)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = InviteColumns(),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_memberinviteid", ConditionOperator.Equal, operationId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("原邀請作業主鍵不是唯一結果。");
        if (rows.Entities.Count == 0)
            return null;
        return rows.Entities[0] is { LogicalName: Table, Id: var id } row && id == operationId
            ? row
            : throw new InvalidOperationException("原邀請主鍵讀回不一致。");
    }

    /// <summary>建立只含核定邀請欄位的實體，ID 明確固定為原伺服器作業識別。</summary>
    private static Entity CreateInvite(InviteIssueRequest request, string code, string protectedCode, DateTimeOffset now)
    {
        var days = request.IsAdministratorHandover ? 7 : 14;
        var row = new Entity(Table, request.OperationId)
        {
            ["new_name"] = InviteName(request),
            ["new_tenantid"] = new EntityReference("account", request.Scope.ChurchId),
            ["new_channelid"] = new EntityReference("new_linechannel", request.Scope.ChannelId),
            ["new_purpose"] = new OptionSetValue(PurposeValue(request.Purpose)),
            ["new_codehash"] = D365InviteCodeHash.HashCode(code),
            ["new_codeprotected"] = protectedCode,
            ["new_expireson"] = now.AddDays(days).UtcDateTime
        };
        if (request.TargetContactId is { } target)
            row["new_contactid"] = new EntityReference("contact", target);
        return row;
    }

    /// <summary>比對完整原命令及有效期後解封同一明碼；到期、撤銷、兌換或資料不全不得重新發碼。</summary>
    private IssuedInvite ReadIssued(Entity row, InviteIssueRequest request, DateTimeOffset now)
    {
        var handover = request.IsAdministratorHandover;
        var expectedExpiryDays = handover ? 7 : 14;
        if (row.GetAttributeValue<string>("new_name") != InviteName(request) ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != request.Scope.ChurchId ||
            row.GetAttributeValue<EntityReference>("new_channelid") is not { LogicalName: "new_linechannel", Id: var channel } ||
            channel != request.Scope.ChannelId ||
            row.GetAttributeValue<OptionSetValue>("new_purpose") is not { Value: var purpose } ||
            purpose != PurposeValue(request.Purpose) ||
            row.GetAttributeValue<string>("new_codehash") is not { Length: 64 } hash ||
            row.GetAttributeValue<string>("new_codeprotected") is not { Length: > 0 and <= 4000 } protectedCode ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires ||
            expires <= now.UtcDateTime || expires > now.AddDays(expectedExpiryDays).UtcDateTime ||
            IsSet(row, "new_revokedon") || IsSet(row, "new_usedon") || IsSet(row, "new_usedbycontactid") ||
            IsSet(row, "new_redeemoperationid") || IsSet(row, "new_redeemersubjectdigest") ||
            !ReferenceMatchesOptional(row, "new_contactid", request.TargetContactId))
            throw new InvalidOperationException("原邀請已變更、失效或無法核對。");

        string code;
        try
        {
            code = Protector(request.OperationId).Unprotect(protectedCode);
        }
        catch (CryptographicException failure)
        {
            throw new InvalidOperationException("原邀請保護資料無法解封，必須保留原作業對帳。", failure);
        }
        var savedHash = Convert.FromHexString(hash);
        var calculatedHash = Convert.FromHexString(D365InviteCodeHash.HashCode(code));
        var matches = false;
        try
        {
            matches = D365InviteCodeHash.Normalize(code) is not null &&
                CryptographicOperations.FixedTimeEquals(savedHash, calculatedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(savedHash);
            CryptographicOperations.ZeroMemory(calculatedHash);
        }
        if (!matches)
            throw new InvalidOperationException("原邀請保護資料與查詢摘要不一致。");
        return new IssuedInvite(request.OperationId, code, new DateTimeOffset(expires, TimeSpan.Zero));
    }

    /// <summary>建立以固定產品、組織及原作業分區的保護器，不保存明碼或 key ring 參照於邀請資料。</summary>
    private IDataProtector Protector(Guid operationId) => protection.CreateProtector(
        "GoodShepherd2.Invite.Code.v1", deployment.OrganizationId.ToString("N"), operationId.ToString("N"));

    /// <summary>將產品用途映射至當前核定的 D365 選項值。</summary>
    private static int PurposeValue(InvitePurpose purpose) => purpose switch
    {
        InvitePurpose.Administrator => 100000000,
        InvitePurpose.MemberBinding => 100000001,
        InvitePurpose.ProxyRegistration => 100000002,
        _ => throw new ArgumentOutOfRangeException(nameof(purpose))
    };

    /// <summary>持久名稱區分管理員交接與一般發碼，讓原 OperationId 續辦能核對七天或十四天規則。</summary>
    private static string InviteName(InviteIssueRequest request) => request.IsAdministratorHandover
        ? $"GoodShepherd2 邀請 交接 {PurposeValue(request.Purpose)}"
        : $"GoodShepherd2 邀請 一般 {PurposeValue(request.Purpose)}";

    /// <summary>每次資料操作前以已發布 metadata 確認唯一鍵、RowVersion 與受保護明碼欄仍符合候選契約。</summary>
    internal static void VerifyInviteSchema(IOrganizationService service)
    {
        if (service.Execute(new RetrieveEntityRequest
            {
                LogicalName = Table,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != Table ||
            metadata.PrimaryIdAttribute != "new_memberinviteid" || metadata.IsOptimisticConcurrencyEnabled != true ||
            metadata.Keys?.Where(key => key?.LogicalName == "new_ak_memberinvite_codehash").Take(2).ToArray() is not
                [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_codehash"] }] ||
            metadata.Attributes is null ||
            !RequiredInviteFields.All(name => metadata.Attributes.Any(attribute => attribute?.LogicalName == name)) ||
            metadata.Attributes.First(attribute => attribute?.LogicalName == "new_codeprotected") is not
                MemoAttributeMetadata { MaxLength: 4000 })
            throw new InvalidOperationException("邀請碼已發布唯一鍵、欄位或版本能力不符合候選契約。");
    }

    /// <summary>固定查詢本服務自行讀寫並用於同案驗證的欄位。</summary>
    private static ColumnSet InviteColumns() => new("new_memberinviteid", "new_tenantid", "new_channelid", "new_purpose",
        "new_name", "new_codehash", "new_codeprotected", "new_expireson", "new_contactid", "new_revokedon", "new_usedon",
        "new_usedbycontactid", "new_redeemoperationid", "new_redeemersubjectdigest", "statecode", "versionnumber");

    /// <summary>判斷列是否已帶任何非空耗用或撤銷資料，部分資料亦視為已用。</summary>
    private static bool IsSet(Entity row, string name) => row.Attributes.TryGetValue(name, out var value) && value is not null;

    /// <summary>選填 Contact 必須精確符合原命令的空值或正式主鍵。</summary>
    private static bool ReferenceMatchesOptional(Entity row, string field, Guid? expected)
    {
        var actual = row.GetAttributeValue<EntityReference>(field);
        return expected is null ? actual is null : actual is { LogicalName: "contact" } && actual.Id == expected.Value;
    }

    /// <summary>只對明確唯一鍵拒絕採碰撞重試，其餘 fault 保留原錯誤。</summary>
    private static bool IsDuplicateKey(FaultException<OrganizationServiceFault> fault) =>
        fault.Detail?.ErrorCode is unchecked((int)0x80060892) or unchecked((int)0x80040237);

    /// <summary>保留未知提交的原例外與堆疊，讓外層診斷不把傳輸失敗改寫成成功或普通拒絕。</summary>
    private static T Rethrow<T>(Exception failure)
    {
        ExceptionDispatchInfo.Capture(failure).Throw();
        throw new InvalidOperationException("不可到達的例外控制流程。");
    }
}
