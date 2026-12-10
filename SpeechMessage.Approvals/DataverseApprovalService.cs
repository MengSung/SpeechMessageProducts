/*
 * 檔案整體說明
 * 目的與定位：F9 固定產品及組織的審核資料 owner，透過短命獨占 SDK 租約完成建立、Actor 解析及 RowVersion 決定。
 * 主要功能與流程：一般建立使用權威事件唯一鍵與隨機 token hash。核定的平台首張卡可沿同一事件恢復，重建的憑證必須核對已存摘要及原效期。決定重新檢查有效 Actor、租戶、F8 權限及到期，並拒絕組合根保留給專用交易的用途，條件衝突只讀完整終態，不以應用鎖代替跨程序一致性。
 * 每次租約只讀已發布的審核表 Entity 與 Attributes 中繼資料，取得 D365 9.1 在純 Entity 範圍省略的 Keys；唯一鍵缺失仍在任何寫入前拒絕。Typed 分派依權威 F9 記錄辨別平台或教會 Actor：平台沿固定 scope policy，教會沿 account→Channel slot→Channel→Contact 原解析路徑；兩者均在離開 F9 租約後做即時 F8、產品預檢及同事件 CAS，Handler 中斷後以原事件續作。
 * 使用邊界與維護：每次候選、token、Entity 只在當次操作存續，不快取使用者資料；工廠固定組織與有界傳輸，SDK 返回後才 fault／Dispose。關閉拒絕新操作並排空既有工作，取消不能遺棄租約或掩蓋已提交成功，故障交共用診斷保留真實 Exception。
 */
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Approvals;

/// <summary>審核資料及生命週期的唯一 owner；不擁有借用的池、授權來源或 diagnostics。</summary>
public sealed class DataverseApprovalService : IApprovalService, IApprovalActorResolver,
    IApprovalTypedEventDispatcher, IPlatformApprovalCardService, IAsyncDisposable
{
    private readonly Func<CancellationToken, IApprovalDataverseLease> acquire;
    private readonly IAccessPolicy policy;
    private readonly ExceptionDiagnostics diagnostics;
    private readonly string product;
    private readonly Guid organizationId;
    private readonly TimeProvider clock;
    private readonly IApprovalScopePolicy? scopePolicy;
    private readonly IPlatformApprovalCardProtector? cardProtector;
    private readonly string? dedicatedDecisionType;
    private readonly object lifecycle = new();
    private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int active;
    private bool closing;

    /// <summary>組合根綁定固定產品、組織與時間；不能由請求提供連線或路由。</summary>
    public DataverseApprovalService(Func<CancellationToken, IApprovalDataverseLease> acquire, IAccessPolicy policy,
        ExceptionDiagnostics diagnostics, string product, Guid organizationId, TimeProvider? timeProvider = null,
        IApprovalScopePolicy? scopePolicy = null, IPlatformApprovalCardProtector? cardProtector = null)
        : this(acquire, policy, diagnostics, product, organizationId, timeProvider, scopePolicy, cardProtector, null)
    {
    }

    /// <summary>
    /// 產品可固定一個須同業務交易決定的正式用途。通用決定只能在同租約讀原單驗憑證後拒絕，
    /// 不會提交該用途的部分終態，也不改其他用途或卡片建立。設定值只由組合根持有至服務停止。
    /// </summary>
    public DataverseApprovalService(Func<CancellationToken, IApprovalDataverseLease> acquire, IAccessPolicy policy,
        ExceptionDiagnostics diagnostics, string product, Guid organizationId, TimeProvider? timeProvider,
        IApprovalScopePolicy? scopePolicy, IPlatformApprovalCardProtector? cardProtector, string? dedicatedDecisionType)
    {
        ArgumentNullException.ThrowIfNull(acquire); ArgumentNullException.ThrowIfNull(policy); ArgumentNullException.ThrowIfNull(diagnostics);
        if (product is not ("GoodShepherd2" or "GoodButler" or "GoodGuild") || organizationId == Guid.Empty)
            throw new ArgumentException("A fixed approval deployment is required.");
        this.acquire = acquire; this.policy = policy; this.diagnostics = diagnostics; this.product = product;
        this.organizationId = organizationId; this.scopePolicy = scopePolicy;
        clock = timeProvider ?? TimeProvider.System;
        this.cardProtector = cardProtector;
        if (dedicatedDecisionType is not null && !ApprovalRequest.Identifier(dedicatedDecisionType))
            throw new ArgumentException("Invalid dedicated approval type.", nameof(dedicatedDecisionType));
        this.dedicatedDecisionType = dedicatedDecisionType;
    }

    /// <summary>建立並確認同一正式 ID 的審核，未知提交不換 ID 重送。</summary>
    public Task<ApprovalCard> CreateAsync(ApprovalRequest request, CancellationToken ct = default) =>
        OperationAsync(() => CreateCoreAsync(request, recoverable: false, ct), ct);

    /// <summary>在獨立可選入口內重驗平台與目前案件，原事件已存在時僅讀取及比對憑證，不重新計算效期或修改資料。</summary>
    public Task<ApprovalCard> CreateOrRecoverAsync(ApprovalRequest request, CancellationToken cancellationToken = default) =>
        OperationAsync(() => CreateCoreAsync(request, recoverable: true, cancellationToken), cancellationToken);

    /// <summary>兩種建立共用唯一鍵、正式 ID 及未知提交處理。只有固定平台選擇恢復時才使用專用憑證。</summary>
    private async Task<ApprovalCard> CreateCoreAsync(ApprovalRequest request, bool recoverable, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (recoverable && (cardProtector is null || scopePolicy?.IsPlatformTenant(request.TenantId) is not true))
            throw InvalidData();

        Guid id = Guid.NewGuid();
        var (token, hash) = IssueCredential(request, id, recoverable);
        // D365 datetime 傳輸以整秒穩定回讀，避免同一事件因儲存精度正規化而誤判未知提交。
        DateTimeOffset expires = DateTimeOffset.FromUnixTimeSeconds((clock.GetUtcNow() + request.ValidFor).ToUnixTimeSeconds());
        var candidate = new Entity("new_approval", id) { ["new_name"] = request.Title,
            ["new_tenantid"] = new EntityReference("account", request.TenantId), ["new_type"] = request.Type,
            ["new_subjectentity"] = request.SubjectEntity, ["new_subjectid"] = request.SubjectId.ToString("N"),
            ["new_status"] = new OptionSetValue(100000000), ["new_tokenhash"] = hash, ["new_expiresat"] = expires.UtcDateTime,
            ["new_approverfeature"] = request.ApproverFeature, ["new_rejectreasons"] = JsonSerializer.Serialize(request.RejectReasons) };
        bool attempted = false;
        try
        {
            return await LeaseAsync(async service =>
            {
                if (scopePolicy?.IsPlatformTenant(request.TenantId) is true)
                {
                    if (!await scopePolicy.ValidatePlatformCreateAsync(service, request, ct).ConfigureAwait(false))
                        throw InvalidData();
                    if (recoverable && FindEvent(service, request, ct) is { } existing)
                        return RecoverCard(existing, request);
                }
                else
                {
                    Entity tenant = Read(service, "account", request.TenantId, new ColumnSet("statecode", "new_istenant"), ct);
                    if (!Active(tenant) || Choice(tenant, "new_istenant") != 100000001) throw InvalidData();
                }
                ct.ThrowIfCancellationRequested(); attempted = true;
                Guid actual;
                try { actual = service.Create(candidate); }
                catch (FaultException<OrganizationServiceFault> duplicate) when (duplicate.Detail?.ErrorCode == unchecked((int)0x80060892))
                { throw new ApprovalEventAlreadyExistsException(); }
                if (actual != id) throw InvalidData();
                // 已確認提交；取消不能把已建立記錄隱藏成未送出。只讀相同 ID，不再送 Create。
                return ConfirmCreated(service, id, request, token, hash, expires, CancellationToken.None);
            }, "Approvals.Create", ct, false).ConfigureAwait(false);
        }
        catch (ApprovalEventAlreadyExistsException) when (attempted && recoverable)
        {
            // 僅處理精確四欄鍵的並行勝者。重新核對同案當前版本，再讀既有待決記錄。
            return await LeaseAsync(async service =>
            {
                if (!await scopePolicy!.ValidatePlatformCreateAsync(service, request, ct).ConfigureAwait(false))
                    throw InvalidData();
                return RecoverCard(FindEvent(service, request, ct) ?? throw InvalidData(), request);
            }, "Approvals.RecoverPlatformCard", ct).ConfigureAwait(false);
        }
        catch (Exception original) when (attempted && Uncertain(original))
        {
            try
            {
                // 前一不確定 client 已完成並淘汰／歸還，新租約只讀同一 ID；額外期限由本操作 owner 確定清理。
                using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                return await LeaseAsync(service => Task.FromResult(ConfirmCreated(service, id, request, token, hash, expires, recovery.Token)),
                    "Approvals.Create.Confirm", recovery.Token, false).ConfigureAwait(false);
            }
            catch (Exception confirmation)
            {
                Report(confirmation, "Approvals.Create.Confirm", CancellationToken.None);
                Report(original, "Approvals.Create", ct);
                ExceptionDispatchInfo.Capture(original).Throw();
                throw;
            }
        }
        catch (Exception failure)
        {
            if (failure is not ApprovalEventAlreadyExistsException) Report(failure, "Approvals.Create", ct);
            throw;
        }
    }

    /// <summary>用 operation-local 緩衝產生憑證及保存用摘要。緩衝在兩個出口均確定清除。</summary>
    private (string Token, string Hash) IssueCredential(ApprovalRequest request, Guid id, bool recoverable)
    {
        Span<byte> bytes = stackalloc byte[32];
        Span<byte> hash = stackalloc byte[32];
        try
        {
            if (recoverable) cardProtector!.Derive(organizationId, id, request, bytes);
            else RandomNumberGenerator.Fill(bytes);
            SHA256.HashData(bytes, hash);
            return (Convert.ToHexStringLower(bytes), Convert.ToHexStringLower(hash));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(hash);
        }
    }

    /// <summary>以已發布的四欄唯一事件鍵查詢，最多讀二列偵測歧義，不採任何候選預設值。</summary>
    private static Entity? FindEvent(IOrganizationService service, ApprovalRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_approval") { TopCount = 2, ColumnSet = Columns() };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, request.TenantId);
        query.Criteria.AddCondition("new_type", ConditionOperator.Equal, request.Type);
        query.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, request.SubjectEntity);
        query.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, request.SubjectId.ToString("N"));
        EntityCollection result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1) throw InvalidData();
        return result.Entities.SingleOrDefault();
    }

    /// <summary>重驗正式記錄範圍、原效期與已存摘要。結案或到期只拒絕重送，資料不符則交固定錯誤，不交付憑證。</summary>
    private ApprovalCard RecoverCard(Entity row, ApprovalRequest request)
    {
        State state = Parse(row);
        if (state.Tenant != request.TenantId || state.Type != request.Type || state.SubjectEntity != request.SubjectEntity ||
            state.SubjectId != request.SubjectId || state.Feature != request.ApproverFeature ||
            !state.Reasons.SequenceEqual(request.RejectReasons, StringComparer.Ordinal) ||
            row.GetAttributeValue<string>("new_name") != request.Title)
            throw InvalidData();
        if (state.Status != 100000000 || clock.GetUtcNow() >= state.Expires)
            throw new ApprovalEventAlreadyExistsException();

        var (token, hash) = IssueCredential(request, row.Id, recoverable: true);
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash), Convert.FromHexString(state.Hash)))
            throw InvalidData();
        return new ApprovalCard(row.Id, state.Expires, request, token);
    }

    /// <summary>透過即時權限與資料庫 CAS 選出唯一勝者；只有授權後可讀既有決定者。</summary>
    public Task<ApprovalOutcome> DecideAsync(ApprovalDecisionInput input, Actor actor, CancellationToken ct = default) =>
        ExecuteAsync(async service =>
        {
            if (input is null || input.ApprovalId == Guid.Empty || !Hex(input.Token) || !Enum.IsDefined(input.Decision) ||
                input.ReasonIndex is < 0 or > 9 || input.Decision == ApprovalDecision.Approve && input.ReasonIndex.HasValue)
                return Outcome(ApprovalOutcomeKind.Invalid);
            if (actor is null || actor.Product != product || actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty)
                return Outcome(ApprovalOutcomeKind.Forbidden);
            Entity? row = Find(service, input.ApprovalId, ct);
            if (row is null) return Outcome(ApprovalOutcomeKind.Invalid);
            var state = Parse(row);
            byte[] tokenBytes = Convert.FromHexString(input.Token);
            byte[] actual = SHA256.HashData(tokenBytes);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(state.Hash))) return Outcome(ApprovalOutcomeKind.Invalid);
            }
            finally { CryptographicOperations.ZeroMemory(tokenBytes); CryptographicOperations.ZeroMemory(actual); }
            if (state.Tenant != actor.TenantId || state.Type == dedicatedDecisionType)
                return Outcome(ApprovalOutcomeKind.Forbidden);
            bool platformScope = scopePolicy?.IsPlatformTenant(state.Tenant) is true;
            if (platformScope)
            {
                if (!await scopePolicy!.ValidatePlatformDecisionAsync(service, state.Tenant, state.Type,
                    state.SubjectEntity, state.SubjectId, actor, ct).ConfigureAwait(false))
                    return Outcome(ApprovalOutcomeKind.Forbidden);
            }
            else if (!ValidActor(service, actor, ct)) return Outcome(ApprovalOutcomeKind.Forbidden);
            var access = await policy.AuthorizeAsync(actor, state.Feature, AccessOperation.Update, new DataScope(state.Tenant, null, null), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!access.Allowed) return Outcome(ApprovalOutcomeKind.Forbidden);
            if (state.Status is 100000001 or 100000002) return Already(service, state, ct);
            if (state.Status == 100000003 || state.Expires <= clock.GetUtcNow()) return Outcome(ApprovalOutcomeKind.Expired);
            if (input.Decision == ApprovalDecision.Reject &&
                (state.Reasons.Length == 0 ? input.ReasonIndex.HasValue : !input.ReasonIndex.HasValue || input.ReasonIndex.Value >= state.Reasons.Length))
                return Outcome(ApprovalOutcomeKind.Invalid);
            DateTimeOffset now = clock.GetUtcNow();
            var patch = new Entity("new_approval", input.ApprovalId) { RowVersion = state.Version,
                ["new_status"] = new OptionSetValue(input.Decision == ApprovalDecision.Approve ? 100000001 : 100000002),
                ["new_decidedby"] = new EntityReference("contact", actor.ContactId), ["new_decidedat"] = now.UtcDateTime };
            if (input.ReasonIndex.HasValue) patch["new_rejectreason"] = state.Reasons[input.ReasonIndex.Value];
            ct.ThrowIfCancellationRequested();
            try { service.Execute(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }); }
            catch (FaultException<OrganizationServiceFault> conflict) when (conflict.Detail?.ErrorCode == -2147088254)
            {
                var current = Parse(Find(service, input.ApprovalId, ct) ?? throw InvalidData());
                if (current.Tenant != state.Tenant || current.Hash != state.Hash || current.Feature != state.Feature || current.Type != state.Type ||
                    current.SubjectEntity != state.SubjectEntity || current.SubjectId != state.SubjectId || current.Expires != state.Expires ||
                    !current.Reasons.SequenceEqual(state.Reasons, StringComparer.Ordinal) || current.Status is not (100000001 or 100000002)) throw InvalidData();
                return Already(service, current, ct);
            }
            // CAS 已確認成功，不再檢查晚到取消；呼叫端必須知道已提交，不能誤判可重送。
            return Outcome(ApprovalOutcomeKind.Applied);
        }, "Approvals.Decide", ct);

    /// <summary>從已驗來源在審核單租戶內找唯一有效 Contact，不能用 LIFF 選擇取代。</summary>
    public Task<Actor?> ResolveAsync(Guid approvalId, string verifiedChannelKey, string sourceLineUserId, CancellationToken ct = default) =>
        ExecuteAsync<Actor?>(service =>
        {
            if (approvalId == Guid.Empty || verifiedChannelKey is not { Length: >= 1 and <= 20 } || verifiedChannelKey[0] == '0' ||
                verifiedChannelKey.Any(c => c is < '0' or > '9') || sourceLineUserId is not { Length: 33 } || sourceLineUserId[0] != 'U' ||
                !LowerHex(sourceLineUserId.AsSpan(1))) return Task.FromResult<Actor?>(null);
            Entity? row = Find(service, approvalId, ct);
            if (row is null) return Task.FromResult<Actor?>(null);
            Guid tenantId = Parse(row).Tenant;
            if (scopePolicy?.IsPlatformTenant(tenantId) is true)
            {
                State platformState = Parse(row);
                return scopePolicy.ResolvePlatformActorAsync(service, tenantId, platformState.Type,
                    platformState.SubjectEntity, platformState.SubjectId, verifiedChannelKey, sourceLineUserId, ct);
            }
            return Task.FromResult(ResolveChurchActor(service, tenantId, verifiedChannelKey, sourceLineUserId, ct));
        }, "Approvals.ResolveActor", ct);

    /// <summary>以已驗 F9 記錄分派平台或教會 typed 決定。教會身分按原 Channel／Contact 路徑重驗，產品預檢及續作期間不借用 F9 租約。</summary>
    public Task<ApprovalTypedDispatchResult> DispatchAsync(ApprovalDecisionInput input, string verifiedChannelKey,
        string sourceLineUserId, IApprovalTypedEventProcessor processor, CancellationToken cancellationToken = default) =>
        OperationAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(processor);
            if (input is null || input.ApprovalId == Guid.Empty || !Hex(input.Token) || !Enum.IsDefined(input.Decision) ||
                input.ReasonIndex is < 0 or > 9 || input.Decision == ApprovalDecision.Approve && input.ReasonIndex.HasValue ||
                verifiedChannelKey is not { Length: >= 1 and <= 20 } || verifiedChannelKey[0] == '0' ||
                verifiedChannelKey.Any(c => c is < '0' or > '9') || sourceLineUserId is not { Length: 33 } ||
                sourceLineUserId[0] != 'U' || !LowerHex(sourceLineUserId.AsSpan(1)))
                return new ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus.Invalid);

            var (status, candidate) = await LeaseAsync(service => ReadTypedCandidateAsync(service, input, verifiedChannelKey,
                sourceLineUserId, processor, cancellationToken), "Approvals.ReadTypedDecision", cancellationToken).ConfigureAwait(false);
            if (candidate is null) return new ApprovalTypedDispatchResult(status);

            var access = await policy.AuthorizeAsync(candidate.Actor, candidate.Event.ApproverFeature, AccessOperation.Update,
                new DataScope(candidate.Actor.TenantId, null, null), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!access.Allowed || access.Scope != ScopeLevel.Tenant)
                return new ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus.Forbidden);

            if (candidate.State.Status == 100000000)
            {
                if (candidate.State.Expires <= clock.GetUtcNow())
                    return new ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus.Expired, candidate.Event);
                status = await processor.ValidateAsync(candidate.Event, candidate.Actor, input.Decision,
                    candidate.Reason, cancellationToken).ConfigureAwait(false);
                if (status is ApprovalTypedDispatchStatus.NotHandled or ApprovalTypedDispatchStatus.Applied)
                    throw new InvalidOperationException("The product did not return an approval preflight result.");
                if (status != ApprovalTypedDispatchStatus.Ready)
                    return TypedResult(status, candidate.Event);
            }

            status = await LeaseAsync(service => CommitTypedDecisionAsync(service, candidate, input.Decision, cancellationToken),
                "Approvals.CommitTypedDecision", cancellationToken).ConfigureAwait(false);
            if (status == ApprovalTypedDispatchStatus.StaleVersion)
            {
                // 讀回新版本後再次驗 F8，此時 F9 租約已歸還。不把已撤權的事件交給回覆端。
                var currentAccess = await policy.AuthorizeAsync(candidate.Actor, candidate.Event.ApproverFeature,
                    AccessOperation.Update, new DataScope(candidate.Actor.TenantId, null, null), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!currentAccess.Allowed || currentAccess.Scope != ScopeLevel.Tenant)
                    return new ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus.Forbidden);
            }
            if (status != ApprovalTypedDispatchStatus.Ready)
                return TypedResult(status, candidate.Event);

            cancellationToken.ThrowIfCancellationRequested();
            status = await processor.HandleAsync(candidate.Event, candidate.Actor, input.Decision, candidate.Reason,
                cancellationToken).ConfigureAwait(false);
            if (status is ApprovalTypedDispatchStatus.Ready or ApprovalTypedDispatchStatus.NotHandled)
                throw new InvalidOperationException("The product did not return a final approval result.");
            return TypedResult(status, candidate.Event);
        }, cancellationToken);

    /// <summary>只有獲授權且可公開固定文字的結果才交付事件範圍，拒絕或不明結果不得引發推播。</summary>
    private static ApprovalTypedDispatchResult TypedResult(ApprovalTypedDispatchStatus status, ApprovalTypedEvent approvalEvent) =>
        new(status, status is ApprovalTypedDispatchStatus.Applied or ApprovalTypedDispatchStatus.AlreadyProcessed or
            ApprovalTypedDispatchStatus.Expired or ApprovalTypedDispatchStatus.StaleVersion or
            ApprovalTypedDispatchStatus.ChecklistIncomplete ? approvalEvent : null);

    /// <summary>由當次 F9 lease 重新解析一般教會的有效 Channel 與唯一 Contact，不接受跨租戶 Actor。</summary>
    private Actor? ResolveChurchActor(IOrganizationService service, Guid tenantId, string verifiedChannelKey,
        string verifiedSourceLineUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entity tenant = Read(service, "account", tenantId,
            new ColumnSet("statecode", "new_istenant", "new_channelslot"), cancellationToken);
        if (!Active(tenant) || Choice(tenant, "new_istenant") != 100000001 || !tenant.Contains("new_channelslot"))
            return null;

        Guid slotId = Reference(tenant, "new_channelslot", "new_channelslot");
        Entity slot = Read(service, "new_channelslot", slotId,
            new ColumnSet("statecode", "new_slotstatus", "new_tenant", "new_channel"), cancellationToken);
        if (!Active(slot) || Choice(slot, "new_slotstatus") != 100000001 ||
            Reference(slot, "new_tenant", "account") != tenantId)
            return null;

        Entity channel = Read(service, "new_linechannel", Reference(slot, "new_channel", "new_linechannel"),
            new ColumnSet("statecode", "new_product", "new_channelid", "new_channelstatus"), cancellationToken);
        if (!Active(channel) || channel.GetAttributeValue<string>("new_product") != product ||
            channel.GetAttributeValue<string>("new_channelid") != verifiedChannelKey ||
            Choice(channel, "new_channelstatus") is not (100000001 or 100000002))
            return null;

        var query = new QueryExpression("contact")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, verifiedSourceLineUserId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        cancellationToken.ThrowIfCancellationRequested();
        EntityCollection contacts = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (contacts is null || contacts.MoreRecords || contacts.Entities.Count > 1)
            throw InvalidData();
        if (contacts.Entities.Count == 0)
            return null;

        Entity contact = contacts.Entities[0];
        if (contact is null || contact.LogicalName != "contact" || contact.Id == Guid.Empty || !Active(contact) ||
            Reference(contact, "parentcustomerid", "account") != tenantId ||
            contact.GetAttributeValue<string>("new_lineid") != verifiedSourceLineUserId)
            throw InvalidData();
        return new Actor(contact.Id, tenantId, product);
    }

    /// <summary>讀取固定組織的權威事件，先驗憑證再解析平台或教會來源；租約不傳給產品處理器。</summary>
    private async Task<(ApprovalTypedDispatchStatus Status, TypedCandidate? Candidate)> ReadTypedCandidateAsync(
        IOrganizationService service, ApprovalDecisionInput input, string channel, string source,
        IApprovalTypedEventProcessor processor, CancellationToken ct)
    {
        Entity? row = Find(service, input.ApprovalId, ct);
        if (row is null) return (ApprovalTypedDispatchStatus.Invalid, null);
        State state = Parse(row);
        byte[] tokenBytes = Convert.FromHexString(input.Token);
        byte[] actual = SHA256.HashData(tokenBytes);
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(state.Hash)))
                return (ApprovalTypedDispatchStatus.Invalid, null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
            CryptographicOperations.ZeroMemory(actual);
        }

        var approvalEvent = new ApprovalTypedEvent(input.ApprovalId, state.Tenant, state.Type, state.SubjectEntity,
            state.SubjectId, state.Feature);
        bool platform = scopePolicy?.IsPlatformTenant(state.Tenant) is true;
        if (!processor.CanHandle(approvalEvent))
            return (platform ? ApprovalTypedDispatchStatus.Forbidden : ApprovalTypedDispatchStatus.NotHandled, null);
        if (input.Decision == ApprovalDecision.Reject &&
            (input.ReasonIndex is not int index || index >= state.Reasons.Length))
            return (ApprovalTypedDispatchStatus.Invalid, null);

        Actor? actor = platform
            ? await scopePolicy!.ResolvePlatformActorAsync(service, state.Tenant, state.Type, state.SubjectEntity,
                state.SubjectId, channel, source, ct).ConfigureAwait(false)
            : ResolveChurchActor(service, state.Tenant, channel, source, ct);
        if (actor is null || actor.Product != product || actor.TenantId != state.Tenant || actor.ContactId == Guid.Empty)
            return (ApprovalTypedDispatchStatus.Forbidden, null);

        string? reason = input.ReasonIndex is int reasonIndex ? state.Reasons[reasonIndex] : null;
        return (ApprovalTypedDispatchStatus.Ready, new TypedCandidate(approvalEvent, state, actor, reason, platform, channel, source));
    }

    /// <summary>以重新查得的 F9 版本提交決定。平台沿專用 policy 驗證，教會重驗原 Channel 與 Contact；競爭或重播只在原決定者、決定及原因相符時允許產品續作。</summary>
    private async Task<ApprovalTypedDispatchStatus> CommitTypedDecisionAsync(IOrganizationService service,
        TypedCandidate candidate, ApprovalDecision decision, CancellationToken ct)
    {
        Guid id = candidate.Event.ApprovalId;
        Entity row = Find(service, id, ct) ?? throw InvalidData();
        State current = Parse(row);
        if (!SameTypedEvent(candidate.State, current))
            return ApprovalTypedDispatchStatus.Forbidden;

        if (candidate.IsPlatformEvent && scopePolicy is IApprovalTypedScopePolicy typed)
        {
            var validation = await typed.ValidateTypedPlatformDecisionAsync(service, current.Tenant, current.Type,
                current.SubjectEntity, current.SubjectId, candidate.Actor, ct).ConfigureAwait(false);
            if (validation is ApprovalTypedDispatchStatus.Forbidden or ApprovalTypedDispatchStatus.StaleVersion)
                return validation;
            if (validation != ApprovalTypedDispatchStatus.Ready)
                throw InvalidData();
        }
        else if (candidate.IsPlatformEvent &&
            (scopePolicy is null || !await scopePolicy.ValidatePlatformDecisionAsync(service, current.Tenant, current.Type,
                current.SubjectEntity, current.SubjectId, candidate.Actor, ct).ConfigureAwait(false)))
            return ApprovalTypedDispatchStatus.Forbidden;
        else if (!candidate.IsPlatformEvent &&
            ResolveChurchActor(service, current.Tenant, candidate.VerifiedChannel, candidate.SourceLineUserId, ct) != candidate.Actor)
            return ApprovalTypedDispatchStatus.Forbidden;

        if (current.Status is 100000001 or 100000002)
            return MatchesTypedDecision(row, current, candidate, decision)
                ? ApprovalTypedDispatchStatus.Ready : ApprovalTypedDispatchStatus.AlreadyProcessed;
        if (current.Status == 100000003 || current.Expires <= clock.GetUtcNow())
            return ApprovalTypedDispatchStatus.Expired;
        if (candidate.State.Status != 100000000 || current.Version != candidate.State.Version)
            return ApprovalTypedDispatchStatus.StaleVersion;

        var patch = new Entity("new_approval", id) { RowVersion = current.Version,
            ["new_status"] = new OptionSetValue(decision == ApprovalDecision.Approve ? 100000001 : 100000002),
            ["new_decidedby"] = new EntityReference("contact", candidate.Actor.ContactId),
            ["new_decidedat"] = clock.GetUtcNow().UtcDateTime };
        if (candidate.Reason is not null) patch["new_rejectreason"] = candidate.Reason;
        bool lostRace = false;
        ct.ThrowIfCancellationRequested();
        try { service.Execute(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }); }
        catch (FaultException<OrganizationServiceFault> conflict) when (conflict.Detail?.ErrorCode == -2147088254)
        { lostRace = true; }

        row = Find(service, id, ct) ?? throw InvalidData();
        State saved = Parse(row);
        if (SameTypedEvent(current, saved) && saved.Version != current.Version &&
            MatchesTypedDecision(row, saved, candidate, decision))
            return ApprovalTypedDispatchStatus.Ready;
        if (lostRace) return ApprovalTypedDispatchStatus.StaleVersion;
        throw InvalidData();
    }

    /// <summary>比對持久決定與本次已驗命令，錯誤類型與空字串不當作沒有原因。</summary>
    private static bool MatchesTypedDecision(Entity row, State state, TypedCandidate candidate, ApprovalDecision decision) =>
        state.Status == (decision == ApprovalDecision.Approve ? 100000001 : 100000002) &&
        state.By == candidate.Actor.ContactId &&
        (!row.Attributes.TryGetValue("new_rejectreason", out object? savedReason) || savedReason is null
            ? candidate.Reason is null
            : savedReason is string reason && string.Equals(reason, candidate.Reason, StringComparison.Ordinal));

    /// <summary>批次內短存的 detached 事件、已驗 Actor、權威理由與原 Channel／來源，不延長 SDK 或原始憑證的生命週期。</summary>
    private sealed record TypedCandidate(ApprovalTypedEvent Event, State State, Actor Actor, string? Reason,
        bool IsPlatformEvent, string VerifiedChannel, string SourceLineUserId);

    /// <summary>停止新操作後等待既有 SDK 與清理完成，不提前關閉借用池。</summary>
    public ValueTask DisposeAsync()
    {
        lock (lifecycle)
        {
            closing = true;
            if (active == 0) drained.TrySetResult();
            return new ValueTask(drained.Task);
        }
    }

    /// <summary>每服務最多三十二個在途操作，滿載立即拒絕而非建立無界等待者；清理完成後才降低計數或完成 drain。</summary>
    private Task<T> ExecuteAsync<T>(Func<IOrganizationService, Task<T>> action, string operation, CancellationToken ct) =>
        OperationAsync(() => LeaseAsync(action, operation, ct), ct);

    /// <summary>涵蓋所有租約及未知提交的唯讀確認，不讓兩租約間的空隙提早完成關閉；本 owner 不另建 worker 或等待佇列。</summary>
    private async Task<T> OperationAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (lifecycle)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (active >= 32) throw new InvalidOperationException("Approval operation capacity exceeded.");
            active++;
        }
        try { return await action().ConfigureAwait(false); }
        finally
        {
            lock (lifecycle)
            {
                active--;
                if (closing && active == 0) drained.TrySetResult();
            }
        }
    }

    /// <summary>單一租約完整等待 SDK 與清理；建立的可恢復傳輸故障先延後告警，真正無法確認時才由上層通知原始例外。</summary>
    private async Task<T> LeaseAsync<T>(Func<IOrganizationService, Task<T>> action, string operation, CancellationToken ct, bool reportFailure = true)
    {
        IApprovalDataverseLease? lease = null;
        ExceptionDispatchInfo? failure = null;
        T? result = default;
        try
        {
            lease = acquire(ct) ?? throw new InvalidOperationException("Approval lease unavailable.");
            ct.ThrowIfCancellationRequested();
            ValidateCapability(lease.Service, ct);
            result = await action(lease.Service).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
            if (lease is not null && exception is not ApprovalEventAlreadyExistsException)
                try { lease.MarkFaulted(); } catch (Exception cleanup) { Report(cleanup, "Approvals.MarkFaulted", ct); }
            if (reportFailure && exception is not ApprovalEventAlreadyExistsException) Report(exception, operation, ct);
        }
        finally
        {
            if (lease is not null)
                try { lease.Dispose(); }
                catch (Exception cleanup) { Report(cleanup, "Approvals.Dispose", ct); failure ??= ExceptionDispatchInfo.Capture(cleanup); }
        }
        failure?.Throw();
        return result!;
    }

    /// <summary>僅讀回同一正式 ID，逐項比對不可變事件及 hash；缺列、非待審或任何內容不符均不發布卡片。</summary>
    private static ApprovalCard ConfirmCreated(IOrganizationService service, Guid id, ApprovalRequest request, string token, string hash,
        DateTimeOffset expires, CancellationToken ct)
    {
        Entity row = Find(service, id, ct) ?? throw InvalidData();
        State state = Parse(row);
        if (state.Tenant != request.TenantId || state.Type != request.Type || state.SubjectEntity != request.SubjectEntity || state.SubjectId != request.SubjectId ||
            state.Feature != request.ApproverFeature || state.Hash != hash || state.Expires != expires || state.Status != 100000000 ||
            !state.Reasons.SequenceEqual(request.RejectReasons, StringComparer.Ordinal) || row.GetAttributeValue<string>("new_name") != request.Title) throw InvalidData();
        return new ApprovalCard(id, expires, request, token);
    }

    /// <summary>只有無確定回應的傳輸／取消故障可觸發唯讀確認；伺服器明確 fault 不證明未知提交，不自動重試。</summary>
    private static bool Uncertain(Exception exception) => exception is TimeoutException or IOException or OperationCanceledException ||
        exception is CommunicationException and not FaultException;

    /// <summary>每租約核實固定組織及 published UserOwned、Active 四欄唯一鍵與 CAS；缺能力直接拒絕，不以本機互斥替代。</summary>
    private void ValidateCapability(IOrganizationService service, CancellationToken ct)
    {
        var identity = service.Execute(new WhoAmIRequest());
        ct.ThrowIfCancellationRequested();
        if (identity is null || !identity.Results.TryGetValue("OrganizationId", out object? value) || value is not Guid actual || actual != organizationId)
            throw new InvalidOperationException("Approval organization boundary mismatch.");
        // D365 9.1 只在本查詢含 Attributes 時回傳已發布的替代鍵；不讀關聯或業務資料。
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_approval",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        EntityMetadata? metadata = response?.EntityMetadata;
        string[] expected = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"];
        if (metadata is null || metadata.LogicalName != "new_approval" || metadata.OwnershipType != OwnershipTypes.UserOwned ||
            metadata.IsOptimisticConcurrencyEnabled != true || metadata.Keys is null ||
            metadata.Keys.Count(key => key.LogicalName == "new_ak_approval_event" && key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes is { Length: 4 } && key.KeyAttributes.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal)) != 1)
            throw new InvalidOperationException("Published approval capability is required.");
    }

    /// <summary>精確正式 ID 的 TopCount2 查詢可區分不存在與資料衝突；重複、缺 ID、錯列或截斷永遠拒絕發布。</summary>
    private static Entity? Find(IOrganizationService service, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_approval") { TopCount = 2, ColumnSet = Columns() };
        query.Criteria.AddCondition("new_approvalid", ConditionOperator.Equal, id);
        EntityCollection result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1) throw InvalidData();
        if (result.Entities.Count == 0) return null;
        Entity row = result.Entities[0]; RequireIdentity(row, "new_approval", id); return row;
    }

    /// <summary>只投影決定與完整事件安全欄位，不讀主體資料、憑證明文或無關個資。</summary>
    private static ColumnSet Columns() => new("new_name", "new_tenantid", "new_type", "new_subjectentity", "new_subjectid", "new_status", "new_tokenhash",
        "new_expiresat", "new_approverfeature", "new_rejectreasons", "new_decidedby", "new_decidedat", "new_rejectreason", "statecode");

    /// <summary>完整驗證後才建立 operation-local 純值；任何不完整 metadata 都是真故障，不假裝一般無效 token。</summary>
    private static State Parse(Entity row)
    {
        if (row.LogicalName != "new_approval" || row.Id == Guid.Empty || string.IsNullOrEmpty(row.RowVersion) || row.RowVersion.Length > 40 ||
            !ulong.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out ulong version) || version == 0 || !Active(row)) throw InvalidData();
        Guid tenant = Reference(row, "new_tenantid", "account");
        string? type = row.GetAttributeValue<string>("new_type"), entity = row.GetAttributeValue<string>("new_subjectentity"), subject = row.GetAttributeValue<string>("new_subjectid"),
            feature = row.GetAttributeValue<string>("new_approverfeature"), hash = row.GetAttributeValue<string>("new_tokenhash"), reasons = row.GetAttributeValue<string>("new_rejectreasons");
        if (!ApprovalRequest.Identifier(type) || !ApprovalRequest.Identifier(entity) || !ApprovalRequest.Identifier(feature) || !Hex(hash) ||
            subject is not { Length: 32 } || !Guid.TryParseExact(subject, "N", out Guid subjectId) || subjectId == Guid.Empty || subject != subjectId.ToString("N") ||
            reasons is null || reasons.Length > 4000) throw InvalidData();
        string[] parsed;
        try { parsed = JsonSerializer.Deserialize<string[]>(reasons) ?? throw InvalidData(); }
        catch (JsonException) { throw InvalidData(); }
        if (parsed.Length > 10 || parsed.Any(reason => !ApprovalRequest.Text(reason, 20))) throw InvalidData();
        int status = Choice(row, "new_status");
        if (status is < 100000000 or > 100000003) throw InvalidData();
        DateTimeOffset expires = Utc(row, "new_expiresat");
        Guid? by = null; DateTimeOffset? at = null;
        if (status is 100000001 or 100000002) { by = Reference(row, "new_decidedby", "contact"); at = Utc(row, "new_decidedat"); }
        else if (row.Contains("new_decidedby") || row.Contains("new_decidedat")) throw InvalidData();
        return new State(tenant, type!, entity!, subjectId, feature!, hash!, expires, parsed, status, row.RowVersion, by, at);
    }

    /// <summary>先驗當次 Actor 仍 active 且同租戶，F8 仍須再次查角色；不從輸入帶來的姓名或選擇建立權威。</summary>
    private static bool ValidActor(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        Entity contact = Read(service, "contact", actor.ContactId, new ColumnSet("parentcustomerid", "statecode"), ct);
        if (!Active(contact) || Reference(contact, "parentcustomerid", "account") != actor.TenantId) return false;
        Entity tenant = Read(service, "account", actor.TenantId, new ColumnSet("statecode", "new_istenant"), ct);
        return Active(tenant) && Choice(tenant, "new_istenant") == 100000001;
    }

    /// <summary>只有同一正式事件的全部不可變欄位相同，CAS 競爭或重播才可恢復產品端操作。</summary>
    private static bool SameTypedEvent(State expected, State actual) => expected.Tenant == actual.Tenant &&
        expected.Type == actual.Type && expected.SubjectEntity == actual.SubjectEntity &&
        expected.SubjectId == actual.SubjectId && expected.Feature == actual.Feature && expected.Hash == actual.Hash &&
        expected.Expires == actual.Expires && expected.Reasons.SequenceEqual(actual.Reasons, StringComparer.Ordinal);

    /// <summary>只有已驗憑證且仍授權的 caller 能讀已決定者；正式 Contact 必須仍屬此租戶，名稱不是身分。</summary>
    private static ApprovalOutcome Already(IOrganizationService service, State state, CancellationToken ct)
    {
        if (state.By is not Guid by || state.At is not DateTimeOffset at) throw InvalidData();
        Entity contact = Read(service, "contact", by, new ColumnSet("fullname", "parentcustomerid"), ct);
        string? name = contact.GetAttributeValue<string>("fullname");
        if (Reference(contact, "parentcustomerid", "account") != state.Tenant || !ApprovalRequest.Text(name, 200)) throw InvalidData();
        return new ApprovalOutcome(ApprovalOutcomeKind.AlreadyDecided, name, at);
    }

    /// <summary>SDK 返回後才檢查取消，物件種類與正式 ID 精確相符，不能用其他記錄作 fallback。</summary>
    private static Entity Read(IOrganizationService service, string name, Guid id, ColumnSet columns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Entity row = service.Retrieve(name, id, columns); ct.ThrowIfCancellationRequested(); RequireIdentity(row, name, id); return row;
    }
    /// <summary>正式記錄身分不可空白或冒用其他表，錯誤只用固定分類。</summary>
    private static void RequireIdentity(Entity? row, string name, Guid id)
    { if (row is null || row.Id != id || id == Guid.Empty || row.LogicalName != name) throw InvalidData(); }
    /// <summary>Lookup 必須有正式表及主鍵，格式化名稱不構成權威。</summary>
    private static Guid Reference(Entity row, string attribute, string name) => row.Attributes.TryGetValue(attribute, out object? value) &&
        value is EntityReference r && r.LogicalName == name && r.Id != Guid.Empty ? r.Id : throw InvalidData();
    /// <summary>Choice 必須是 SDK OptionSetValue，裸整數或 bool 不得冒充正式 metadata。</summary>
    private static int Choice(Entity row, string attribute) => row.Attributes.TryGetValue(attribute, out object? value) && value is OptionSetValue option ? option.Value : throw InvalidData();
    /// <summary>缺 statecode 或未知狀態是真資料故障；停用為 false，不猜預設 active。</summary>
    private static bool Active(Entity row) => Choice(row, "statecode") switch { 0 => true, 1 => false, _ => throw InvalidData() };
    /// <summary>SDK UTC 或未標記的 UTC 傳輸值統一為 UTC；本機 Kind 拒絕，避免以主機時區改變到期與歷史。</summary>
    private static DateTimeOffset Utc(Entity row, string attribute) => row.Attributes.TryGetValue(attribute, out object? value) && value is DateTime time &&
        time.Kind != DateTimeKind.Local ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : throw InvalidData();
    /// <summary>固定六十四小寫 ASCII hex，不接受模糊編碼或不同長度。</summary>
    private static bool Hex(string? value) => value is { Length: 64 } && LowerHex(value.AsSpan());
    /// <summary>以無配置線性掃描核對短 ASCII hex，避免 URL／Unicode 同形字與每次建立搜尋表。</summary>
    private static bool LowerHex(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) return false;
        return true;
    }
    /// <summary>預期拒絕不包含姓名、主鍵或原始本文。</summary>
    private static ApprovalOutcome Outcome(ApprovalOutcomeKind kind) => new(kind);
    /// <summary>固定錯誤文字，不將遠端列或憑證寫入例外。</summary>
    private static InvalidOperationException InvalidData() => new("Invalid approval data.");
    /// <summary>次生通知失敗不得跳過租約釋放或遮蔽主要例外；診斷 owner 另處理固定緊急輸出。</summary>
    private void Report(Exception exception, string operation, CancellationToken ct)
    { try { diagnostics.Report(exception, operation, ct); } catch { /* 保留主要故障及 deterministic cleanup。 */ } }

    /// <summary>單次完整安全候選，私有且不跨操作保存；陣列只在同一 operation 讀取。</summary>
    private sealed record State(Guid Tenant, string Type, string SubjectEntity, Guid SubjectId, string Feature, string Hash,
        DateTimeOffset Expires, string[] Reasons, int Status, string Version, Guid? By, DateTimeOffset? At);
}
