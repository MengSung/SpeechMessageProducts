/*
 * 檔案整體說明
 * 目的與定位：G4-1 Dataverse 權威交易的離線候選入口，限制於固定 goodshepherd20 測試組織。
 * 主要流程：檢查部署組態、帳務教會、產品及測試旗標，借用單次 F4 CRM lease 後先核對 account 新鮮 Published metadata，
 * 確認租戶讀取所需欄位仍符合預期型別，再讀取教會資料並建立操作範圍。
 * 欄位現況：帳務聯絡人只讀投影以 phase 12 已發布的 new_billingcontact、Contact 與教會關聯為依據；
 * `gs2-g4-billing.schema.json` 仍是欄位形狀參考，並非此程式執行時的發布能力證明。新增付款候選以已發布帳期與付款嘗試欄位，
 * 新帳期以教會／月份穩定 Active key Create，保存方案、人數、金額、原 IANA 時區、UTC 到期時間及獨立業務版次，並按原 GUID 讀回。
 * 付款帳期／嘗試 RowVersion CAS 與 Pending outbox Create 暫存為單一 ExecuteTransactionRequest，提交後再按 EventId 讀回。
 * 未知、金額不符及查無原單的安全診斷候選以 deterministic EventId 寫入 `new_gs2billingincident`，重播先按原 EventId 讀回且欄位不符即拒絕。
 * 金額／幣別差異以收據鍵、付款列和帳期同交易保留，讀回時逐一核對教會、原單與事件，不從結果選項推定解除。
 * D12 讀取同教會欠費版次與帳期，只有完整狀態可供補繳或連續欠費判定。
 * D8／D11 僅在已驗拒絕且傳輸結束後，以兩列版本核對推進原單，最多留存兩次拒絕及時槽。
 * D5 只由排程核對 D1 帳期快照，將帳期 CAS 和首次未傳輸的 REGULAR 意圖同交易提交，重播依原單還原。
 * D1 marker 與五種日期通知工作採固定帳期和 deterministic JobKey 一併提交，交易後依原鍵讀回；
 * F4 恢復器以 RowVersion 及有限 lease owner／expiry CAS 領取到期或租約逾期工作，並為高次數工作留下人工核對狀態。
 * Core 帳期業務版次使用 CR-A-014 新增的 `new_businessversion` String(19) 固定補零十進位字串，與平台 RowVersion CAS 分開保存；
 * 欄位缺失或型別錯誤時，adapter 在付款列查詢前拒絕。
 * 此路徑只有在每次交易都通過 CR-A-014 的 Published metadata／Active key gate 時才可寫入；F4 工作消費／租約續作、
 * 異常收據依 CR-A-014 三態檢查。明確拒絕以原付款嘗試 RowVersion 更新並核對原教會、帳期與診斷。
 * 本檔另提供本人帳單、虛擬帳號 fail-closed adapter，及暫定 `billing.contacts` Tenant Read F8 保護的唯讀名單。
 * 聯絡人唯讀操作會先以 Published metadata 核對正式帳務聯絡人實體的 Primary ID／Name、UserOwned、Audit、
 * 樂觀並行、必填 Lookup、欄型及 Active key `(new_contactid,new_tenantid)`，再查最多三筆資料。
 * 聯絡人更新仍需 CR-A-014 原子權限／寫入契約；本人帳單缺資料不以 null 假裝查無，不建立或補發付款資料。
 * 使用邊界與維護：scope 必須由伺服器既有授權流程建立；每次同步 SDK 呼叫使用固定組織 WhoAmI
 * 並在操作完成或例外時確定 Dispose lease。SDK entity、scope 及操作委派不會逃逸本次呼叫。
 * 失敗與驗證：不完整交易契約一律在送出 ExecuteTransactionRequest 前 fail closed；付款 CAS 或 outbox Create
 * 的任何單一衝突都使同一交易失敗。D1 在開帳時保存原測試 Channel 與教會／Contact RowVersion 綁定世代；F4 claim owner、Channel 或世代不符時不呼叫 F5，授權最多一分鐘且不跨網路呼叫持有 SDK lease。F10 未接正式查詢時只回 Unknown。
 * SDK fake 測試只驗候選原子交易及 fail-closed 邊界，不代表 CR-A-014 欄鍵已發布、銀行結果已查證或 LiveGS2 通過。
 */
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>代表候選 schema 無法保存必要業務狀態，或缺少跨程序原子守門的固定錯誤。</summary>
internal sealed class BillingPersistenceContractException(string message) : InvalidOperationException(message);

/// <summary>
/// G4-1 的 Dataverse 交易候選。共用服務只允許固定測試組織與 JesusTest 商店設定進入，
/// 實際欄位／key 讀回及 F4/F5 同交易能力確認前不支援任何持久寫入。
/// </summary>
internal sealed class D365BillingAuthority : IBillingSettlementAuthority, IBillingPaidEventOutbox, IBillingTimelineJobStore
{
    private const string Product = "GoodShepherd2";
    internal const string TimelineJobEntity = "new_gs2billingjob";
    internal const int TimelineJobPending = 100000000;
    internal const int TimelineJobProcessing = 100000001;
    internal const int TimelineJobCompleted = 100000002;
    internal const int TimelineJobFailed = 100000003;
    /// <summary>CR-A-014 已有四態中的 Failed 用於停止自動嘗試；以持久重試次數與已釋放租約確認耗盡。</summary>
    internal const int TimelineJobRequiresReview = TimelineJobFailed;
    internal const int MaximumTimelineJobAttempts = 8;
    private const int MaximumTimelineClaimsPerBatch = 32;
    private const int Yes = 100000001;
    private const int TrialLifecycle = 100000002;
    private const int ActiveLifecycle = 100000003;
    private const int DelinquentLifecycle = 100000007;
    private const int SuspendedLifecycle = 100000008;
    internal const string PaidOutboxEntity = "new_gs2billingeventoutbox";
    internal const int PaidOutboxPending = 100000000;
    internal const int PaidOutboxDispatched = 100000001;
    internal const string IncidentEntity = "new_gs2billingincident";
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly string providerCode;
    private readonly string merchantId;
    private readonly MenuJobChannelAuthority? channelAuthority;

    /// <summary>
    /// 建立固定部署快照。商店識別只來自 Host 組態，不接受匿名 callback 或 F4 payload 改寫。
    /// </summary>
    public D365BillingAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
        string providerCode, string merchantId, MenuJobChannelAuthority? channelAuthority = null)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.providerCode = providerCode ?? throw new ArgumentNullException(nameof(providerCode));
        this.merchantId = merchantId ?? throw new ArgumentNullException(nameof(merchantId));
        this.channelAuthority = channelAuthority;
    }

    /// <summary>
    /// 只在固定 goodshepherd20、產品及商店範圍借用短期租約。操作任何不完整資料前置時，
    /// 直接拋出不含教會或商戶識別的固定契約例外，Helper 會 fault 並釋放 lease。
    /// </summary>
    public Task<T> ExecuteAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation,
        CancellationToken cancellationToken) => ExecuteCore(scope, operation, false, cancellationToken);

    /// <summary>清償專用租約接受欠費與暫停，提交前另拒絕任何建單或排程新增操作。</summary>
    public Task<T> ExecuteSettlementAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation,
        CancellationToken cancellationToken) => ExecuteCore(scope, operation, true, cancellationToken);

    private Task<T> ExecuteCore<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation,
        bool settlementOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != Product ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.TenantId == Guid.Empty || scope.ProviderCode != providerCode || scope.MerchantId != merchantId ||
            !IsIdentifier(providerCode) || !IsIdentifier(merchantId))
            throw new InvalidOperationException("The billing deployment scope is invalid.");

        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            VerifyTenant(service, scope.TenantId, settlementOnly);
            var transaction = new D365BillingTransaction(service, scope, channelAuthority, settlementOnly);
            var candidate = operation(transaction);
            transaction.Commit();
            return candidate;
        }, cancellationToken);
        return Task.FromResult(result);
    }

    /// <summary>
    /// 將已持久化的 outbox 事件交付前讀回；此方法不信任傳入 DTO 作為事件權威，
    /// 只接受同組織、同教會、同帳期及同付款嘗試且完整欄位一致的 Pending／Dispatched 列。
    /// 每次讀取獨立借用短期 lease，完成後即釋放，不把 SDK Entity 或連線交給 consumer。
    /// </summary>
    public Task<BillingPaidEventOutboxEntry?> ReadAsync(BillingPaidEvent expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        BillingPaidEventPublisher.ValidateMessage(expected);
        cancellationToken.ThrowIfCancellationRequested();
        RequireTestDeployment();
        var entry = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            VerifyTenant(service, expected.TenantId, allowSettlement: true);
            RequirePublishedPaidOutboxShape(service);
            RequirePublishedPaymentAttemptShape(service);
            RequirePublishedBillingPeriodShape(service);
            return ReadPaidOutboxEntry(service, expected);
        }, cancellationToken);
        return Task.FromResult(entry);
    }

    /// <summary>
    /// 只有 consumer 已完整成功才呼叫此確認。以原列 RowVersion CAS 設 Dispatched，
    /// 提交回覆遺失時保留例外；dispatcher 用同 EventId 重送，讀回已確認列即可冪等完成。
    /// </summary>
    public Task MarkDispatchedAsync(BillingPaidEvent expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        BillingPaidEventPublisher.ValidateMessage(expected);
        cancellationToken.ThrowIfCancellationRequested();
        RequireTestDeployment();
        GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            VerifyTenant(service, expected.TenantId, allowSettlement: true);
            RequirePublishedPaidOutboxShape(service);
            RequirePublishedPaymentAttemptShape(service);
            RequirePublishedBillingPeriodShape(service);
            var current = ReadPaidOutboxEntity(service, expected.EventId);
            VerifyOutboxContents(service, current, expected);
            if (current.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value == PaidOutboxDispatched)
                return true;
            if (current.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value != PaidOutboxPending ||
                string.IsNullOrWhiteSpace(current.RowVersion))
                throw new BillingPersistenceContractException("The paid-event outbox state cannot be acknowledged.");

            var target = new Entity(PaidOutboxEntity, current.Id)
            {
                RowVersion = current.RowVersion
            };
            target["new_deliverystatus"] = new OptionSetValue(PaidOutboxDispatched);
            var update = new UpdateRequest
            {
                Target = target
            };
            update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
            if (service.Execute(new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection { update },
                    ReturnResponses = false
                }) is not ExecuteTransactionResponse)
                throw new BillingPersistenceContractException("The paid-event outbox acknowledgement was not committed.");

            var readback = ReadPaidOutboxEntity(service, expected.EventId);
            VerifyOutboxContents(service, readback, expected);
            if (readback.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value != PaidOutboxDispatched)
                throw new BillingPersistenceContractException("The paid-event outbox acknowledgement was not read back.");
            return true;
        }, cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 以固定上限查找已到期 Pending 或租約逾期的工作，對本批每筆工作使用 RowVersion CAS，
    /// 並在同一 ExecuteTransactionRequest 中領取。併發批次任一列衝突時整批不提交，下一輪以新鮮讀回重試。
    /// 超過八次領取的工作轉入 RequiresReview，不會無限重試或被標成已完成。
    /// </summary>
    public Task<IReadOnlyList<BillingTimelineJobClaim>> ClaimDueAsync(DateTimeOffset nowUtc, int maximumCount,
        TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (nowUtc.Offset != TimeSpan.Zero || nowUtc == default || maximumCount is < 1 or > MaximumTimelineClaimsPerBatch ||
            leaseDuration < TimeSpan.FromMinutes(1) || leaseDuration > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        RequireTestDeployment();

        var claims = GoodShepherd2SchedulingCrmLease.Execute<IReadOnlyList<BillingTimelineJobClaim>>(
            manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            RequirePublishedBillingJobShape(service);
            var query = BuildDueTimelineJobsQuery(nowUtc.UtcDateTime, maximumCount + 1);
            var response = service.RetrieveMultiple(query);
            if (response is null || response.Entities.Count > maximumCount + 1)
                throw ContractGap();
            if (response.Entities.Count == 0)
                return Array.Empty<BillingTimelineJobClaim>();

            var now = nowUtc.UtcDateTime;
            var until = nowUtc.Add(leaseDuration).UtcDateTime;
            var updates = new OrganizationRequestCollection();
            var candidates = new List<(Guid Id, Guid Owner, int Status, int Attempts)>();
            var seenIds = new HashSet<Guid>();
            foreach (var row in response.Entities.Take(maximumCount))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var intent = ReadTimelineIntent(service, row);
                if (!seenIds.Add(intent.Id))
                    throw ContractGap();
                VerifyTenant(service, intent.Scope.TenantId, allowSettlement: intent.Stage == BillingTimelineStage.Day12);
                if (string.IsNullOrWhiteSpace(row.RowVersion) ||
                    row.GetAttributeValue<OptionSetValue>("new_status")?.Value is not
                        (TimelineJobPending or TimelineJobProcessing) ||
                    row.GetAttributeValue<int?>("new_retrycount") is not int attempts || attempts < 0)
                    throw ContractGap();

                bool due = IsTimelineJobDue(row, intent, now);
                if (!due)
                    throw ContractGap();

                var target = new Entity(TimelineJobEntity, row.Id) { RowVersion = row.RowVersion };
                int nextAttempts = checked(attempts + 1);
                if (attempts >= MaximumTimelineJobAttempts)
                {
                    target["new_status"] = new OptionSetValue(TimelineJobRequiresReview);
                    target["new_claimoperationid"] = null;
                    target["new_leaseexpireson"] = null;
                    updates.Add(CreateTimelineJobCas(target));
                    candidates.Add((row.Id, Guid.Empty, TimelineJobRequiresReview, attempts));
                    continue;
                }

                Guid owner = Guid.NewGuid();
                target["new_status"] = new OptionSetValue(TimelineJobProcessing);
                target["new_claimoperationid"] = owner.ToString("D");
                target["new_leaseexpireson"] = until;
                target["new_retrycount"] = nextAttempts;
                updates.Add(CreateTimelineJobCas(target));
                candidates.Add((row.Id, owner, TimelineJobProcessing, nextAttempts));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (updates.Count == 0)
                return Array.Empty<BillingTimelineJobClaim>();
            if (service.Execute(new ExecuteTransactionRequest { Requests = updates, ReturnResponses = false })
                is not ExecuteTransactionResponse)
                throw ContractGap();

            var claimed = new List<BillingTimelineJobClaim>(candidates.Count);
            foreach (var candidate in candidates)
            {
                var readback = ReadTimelineJob(service, candidate.Id);
                if (readback is null || readback.GetAttributeValue<OptionSetValue>("new_status")?.Value != candidate.Status)
                    throw ContractGap();
                if (candidate.Status == TimelineJobRequiresReview)
                {
                    if (readback.GetAttributeValue<int?>("new_retrycount") != candidate.Attempts ||
                        readback.GetAttributeValue<string>("new_claimoperationid") is not null ||
                        readback.GetAttributeValue<DateTime?>("new_leaseexpireson") is not null)
                        throw ContractGap();
                    continue;
                }
                var intent = ReadTimelineIntent(service, readback);
                if (readback.GetAttributeValue<string>("new_claimoperationid") != candidate.Owner.ToString("D") ||
                    readback.GetAttributeValue<int?>("new_retrycount") != candidate.Attempts ||
                    readback.GetAttributeValue<DateTime?>("new_leaseexpireson") is not { } leaseUntil ||
                    ToUtc(leaseUntil) != nowUtc.Add(leaseDuration) || string.IsNullOrWhiteSpace(readback.RowVersion))
                    throw ContractGap();
                claimed.Add(new BillingTimelineJobClaim(intent, candidate.Owner,
                    nowUtc.Add(leaseDuration), candidate.Attempts, readback.RowVersion));
            }
            return claimed.AsReadOnly();
        }, cancellationToken);
        return Task.FromResult(claims);
    }

    /// <summary>依原工作主鍵及 lease owner 重讀單一 claim；已接手、已完成、錯教會或逾期工作一律回 null。</summary>
    public Task<BillingTimelineJobClaim?> ReadClaimAsync(Guid jobId, Guid leaseOwner, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (jobId == Guid.Empty || leaseOwner == Guid.Empty || nowUtc == default || nowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("A saved billing job claim is required.");
        RequireTestDeployment();
        var claim = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            RequirePublishedBillingJobShape(service);
            var row = ReadTimelineJob(service, jobId);
            if (row is null || row.GetAttributeValue<OptionSetValue>("new_status")?.Value != TimelineJobProcessing ||
                row.GetAttributeValue<string>("new_claimoperationid") != leaseOwner.ToString("D") ||
                row.GetAttributeValue<DateTime?>("new_leaseexpireson") is not { } expiresAt ||
                ToUtc(expiresAt) <= nowUtc || string.IsNullOrWhiteSpace(row.RowVersion))
                return null;
            var intent = ReadTimelineIntent(service, row);
            VerifyTenant(service, intent.Scope.TenantId, allowSettlement: intent.Stage == BillingTimelineStage.Day12);
            return (BillingTimelineJobClaim?)new BillingTimelineJobClaim(intent, leaseOwner,
                ToUtc(row.GetAttributeValue<DateTime>("new_leaseexpireson")),
                row.GetAttributeValue<int>("new_retrycount"), row.RowVersion);
        }, cancellationToken);
        return Task.FromResult(claim);
    }

    /// <summary>以原 RowVersion 及 lease owner 將一筆已完成的 F4 工作設為 Completed，重播只回 false。</summary>
    public Task<bool> CompleteAsync(BillingTimelineJobClaim claim, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        if (nowUtc == default || nowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("A UTC acknowledgement time is required.", nameof(nowUtc));
        RequireTestDeployment();
        bool completed = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            RequirePublishedBillingJobShape(service);
            var row = ReadTimelineJob(service, claim.Intent.Id);
            if (row is null || ReadTimelineIntent(service, row) != claim.Intent ||
                !MatchesClaim(row, claim, nowUtc))
                return false;
            VerifyTenant(service, claim.Intent.Scope.TenantId,
                allowSettlement: claim.Intent.Stage == BillingTimelineStage.Day12);
            var target = new Entity(TimelineJobEntity, claim.Intent.Id) { RowVersion = claim.RowVersion };
            target["new_status"] = new OptionSetValue(TimelineJobCompleted);
            target["new_claimoperationid"] = null;
            target["new_leaseexpireson"] = null;
            if (service.Execute(new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection { CreateTimelineJobCas(target) },
                    ReturnResponses = false
                }) is not ExecuteTransactionResponse)
                throw ContractGap();
            var readback = ReadTimelineJob(service, claim.Intent.Id);
            return readback?.GetAttributeValue<OptionSetValue>("new_status")?.Value == TimelineJobCompleted &&
                readback.GetAttributeValue<string>("new_claimoperationid") is null &&
                readback.GetAttributeValue<DateTime?>("new_leaseexpireson") is null;
        }, cancellationToken);
        return Task.FromResult(completed);
    }

    /// <summary>用固定安全碼釋放為立即可重領，或在次數上限將原工作標為 RequiresReview。</summary>
    public Task<bool> RetryAsync(BillingTimelineJobClaim claim, string safeErrorCode, DateTimeOffset nowUtc,
        int maximumAttempts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        if (nowUtc.Offset != TimeSpan.Zero || nowUtc == default || maximumAttempts != MaximumTimelineJobAttempts ||
            safeErrorCode is not ("scheduler-unavailable" or "handler-failed" or "recipient-unavailable" or
                "recipient-uncertain" or "recipient-rejected"))
            throw new ArgumentException("The billing job retry classification is invalid.");
        RequireTestDeployment();
        bool released = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            RequirePublishedTenantShape(service);
            RequirePublishedBillingJobShape(service);
            var row = ReadTimelineJob(service, claim.Intent.Id);
            if (row is null || ReadTimelineIntent(service, row) != claim.Intent ||
                !MatchesClaim(row, claim, nowUtc))
                return false;
            VerifyTenant(service, claim.Intent.Scope.TenantId,
                allowSettlement: claim.Intent.Stage == BillingTimelineStage.Day12);
            bool exhausted = claim.AttemptCount >= maximumAttempts;
            var target = new Entity(TimelineJobEntity, claim.Intent.Id) { RowVersion = claim.RowVersion };
            target["new_status"] = new OptionSetValue(exhausted ? TimelineJobRequiresReview : TimelineJobProcessing);
            target["new_claimoperationid"] = exhausted ? null : claim.LeaseOwner.ToString("D");
            target["new_leaseexpireson"] = exhausted ? null : nowUtc.UtcDateTime;
            if (service.Execute(new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection { CreateTimelineJobCas(target) },
                    ReturnResponses = false
                }) is not ExecuteTransactionResponse)
                throw ContractGap();
            var readback = ReadTimelineJob(service, claim.Intent.Id);
            return readback?.GetAttributeValue<OptionSetValue>("new_status")?.Value ==
                (exhausted ? TimelineJobRequiresReview : TimelineJobProcessing) &&
                readback.GetAttributeValue<int?>("new_retrycount") == claim.AttemptCount &&
                readback.GetAttributeValue<string>("new_claimoperationid") == (exhausted ? null : claim.LeaseOwner.ToString("D")) &&
                readback.GetAttributeValue<DateTime?>("new_leaseexpireson") == (exhausted ? null : nowUtc.UtcDateTime);
        }, cancellationToken);
        return Task.FromResult(released);
    }

    /// <summary>以 Published job metadata 篩選固定測試教會可執行的到期 Pending 或租約逾期工作。</summary>
    private static QueryExpression BuildDueTimelineJobsQuery(DateTime nowUtc, int topCount)
    {
        var query = new QueryExpression(TimelineJobEntity)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_billingperiodid", "new_contactid",
                "new_jobkey", "new_stage", "new_dueon", "new_status", "new_retrycount", "new_claimoperationid",
                "new_leaseexpireson", "new_channelid", "new_bindingversion"),
            TopCount = topCount
        };
        var duePending = new FilterExpression(LogicalOperator.And);
        duePending.AddCondition("new_status", ConditionOperator.Equal, TimelineJobPending);
        duePending.AddCondition("new_dueon", ConditionOperator.LessEqual, nowUtc);
        var expiredProcessing = new FilterExpression(LogicalOperator.And);
        expiredProcessing.AddCondition("new_status", ConditionOperator.Equal, TimelineJobProcessing);
        expiredProcessing.AddCondition("new_leaseexpireson", ConditionOperator.LessEqual, nowUtc);
        var due = new FilterExpression(LogicalOperator.Or);
        due.AddFilter(duePending);
        due.AddFilter(expiredProcessing);
        query.Criteria.AddFilter(due);
        query.Criteria.AddCondition("new_retrycount", ConditionOperator.LessEqual, MaximumTimelineJobAttempts);
        query.AddOrder("new_dueon", OrderType.Ascending);
        query.AddOrder("new_gs2billingjobid", OrderType.Ascending);
        var tenant = query.AddLink("account", "new_tenantid", "accountid", JoinOperator.Inner);
        tenant.EntityAlias = "billingTenant";
        tenant.Columns = new ColumnSet("accountid", "new_product", "new_istenant", "new_istesttenant", "statecode");
        tenant.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        tenant.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
        tenant.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        return query;
    }

    /// <summary>重讀單一工作主鍵，重複或不完整頁面一律拒絕，不把查詢空值誤認成完成。</summary>
    private static Entity? ReadTimelineJob(IOrganizationService service, Guid jobId)
    {
        var query = new QueryExpression(TimelineJobEntity)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_billingperiodid", "new_contactid",
                "new_jobkey", "new_stage", "new_dueon", "new_status", "new_retrycount", "new_claimoperationid",
                "new_leaseexpireson", "new_channelid", "new_bindingversion"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_gs2billingjobid", ConditionOperator.Equal, jobId);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1 ||
            result.Entities.Count == 1 && result.Entities[0].Id != jobId)
            throw ContractGap();
        return result.Entities.Count == 0 ? null : result.Entities[0];
    }

    /// <summary>從已驗的 Published 列重建純值 intent，並核對 deterministic job ID 與所有原始 scope。</summary>
    private BillingJobIntent ReadTimelineIntent(IOrganizationService service, Entity row)
    {
        var tenant = row.GetAttributeValue<EntityReference>("new_tenantid");
        var period = row.GetAttributeValue<EntityReference>("new_billingperiodid");
        var contact = row.GetAttributeValue<EntityReference>("new_contactid");
        var channel = row.GetAttributeValue<EntityReference>("new_channelid");
        var bindingVersion = row.GetAttributeValue<string>("new_bindingversion");
        int? stageValue = row.GetAttributeValue<OptionSetValue>("new_stage")?.Value;
        var stage = StageFromChoice(stageValue);
        var dueAt = row.GetAttributeValue<DateTime?>("new_dueon");
        if (row.LogicalName != TimelineJobEntity || row.Id == Guid.Empty ||
            tenant is not { LogicalName: "account", Id: var tenantId } || tenantId == Guid.Empty ||
            period is not { LogicalName: "new_billingperiod", Id: var periodId } || periodId == Guid.Empty ||
            stage is not { } validStage || dueAt is null || row.RowVersion is not { Length: > 0 and <= 20 } ||
            row.GetAttributeValue<string>("new_name") != "GS2BillingJob:" + row.Id.ToString("N") ||
            row.GetAttributeValue<string>("new_jobkey") != row.Id.ToString("N") ||
            row.GetAttributeValue<int?>("new_retrycount") is not int attempts || attempts < 0 ||
            (validStage == BillingTimelineStage.Day1
                ? contact is not { LogicalName: "contact", Id: var contactId } || contactId == Guid.Empty ||
                    channel is not { LogicalName: "new_linechannel", Id: var channelId } || channelId == Guid.Empty ||
                    bindingVersion is not { Length: > 0 and <= 64 }
                : contact is not null || channel is not null || bindingVersion is not null))
            throw ContractGap();
        Guid? contactIdValue = validStage == BillingTimelineStage.Day1 ? contact!.Id : null;
        Guid expectedId = DeterministicGuid.Create("goodshepherd.billing.job", tenantId, periodId,
            (int)validStage, contactIdValue ?? Guid.Empty);
        if (expectedId != row.Id)
            throw ContractGap();
        var scope = CreateScope(tenantId);
        var utc = ToUtc(dueAt.Value);
        var cycle = new D365BillingTransaction(service, scope).FindCycle(periodId);
        if (utc.Offset != TimeSpan.Zero || cycle is not { } savedCycle || savedCycle.Id != periodId ||
            savedCycle.Scope != scope || ToUtc(BillingTimelineDueAt(savedCycle, validStage)) != utc)
            throw ContractGap();
        return new BillingJobIntent(row.Id, scope, periodId, validStage, utc, contactIdValue,
            validStage == BillingTimelineStage.Day1 ? channel!.Id : null,
            validStage == BillingTimelineStage.Day1 ? bindingVersion : null);
    }

    /// <summary>已到期 Pending 或 leaseUntil 已過的 Processing 才可領取；缺少 lease 不推論已逾期。</summary>
    private static bool IsTimelineJobDue(Entity row, BillingJobIntent intent, DateTime nowUtc)
    {
        int? status = row.GetAttributeValue<OptionSetValue>("new_status")?.Value;
        var dueAt = row.GetAttributeValue<DateTime?>("new_dueon");
        if (dueAt is null || ToUtc(dueAt.Value) > new DateTimeOffset(nowUtc))
            return false;
        if (status == TimelineJobPending)
            return row.GetAttributeValue<string>("new_claimoperationid") is null &&
                row.GetAttributeValue<DateTime?>("new_leaseexpireson") is null;
        if (status != TimelineJobProcessing ||
            row.GetAttributeValue<string>("new_claimoperationid") is not { Length: 36 } owner ||
            !Guid.TryParseExact(owner, "D", out var ownerId) || ownerId == Guid.Empty ||
            row.GetAttributeValue<DateTime?>("new_leaseexpireson") is not { } expiresAt ||
            ToUtc(expiresAt) > new DateTimeOffset(nowUtc))
            return false;
        _ = intent;
        return true;
    }

    /// <summary>所有工作狀態轉換都使用同一原 RowVersion 的條件式更新。</summary>
    private static UpdateRequest CreateTimelineJobCas(Entity target)
    {
        var update = new UpdateRequest { Target = target };
        update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
        return update;
    }

    /// <summary>只接受目前尚未過期的同 owner claim，避免延遲或重播的 F4 本文確認舊工作。</summary>
    private static bool MatchesClaim(Entity? row, BillingTimelineJobClaim claim, DateTimeOffset nowUtc) =>
        row is { LogicalName: TimelineJobEntity, Id: var id } && id == claim.Intent.Id &&
        row.RowVersion == claim.RowVersion &&
        row.GetAttributeValue<OptionSetValue>("new_status")?.Value == TimelineJobProcessing &&
        row.GetAttributeValue<string>("new_claimoperationid") == claim.LeaseOwner.ToString("D") &&
        row.GetAttributeValue<int?>("new_retrycount") == claim.AttemptCount &&
        row.GetAttributeValue<DateTime?>("new_leaseexpireson") is { } expiresAt && ToUtc(expiresAt) > nowUtc;

    /// <summary>拒絕壞格式、錯 scope、過期租約及不符合固定 work payload 的完成／重試要求。</summary>
    private static void ValidateClaim(BillingTimelineJobClaim claim)
    {
        if (claim.Intent.Id == Guid.Empty || claim.Intent.Scope.TenantId == Guid.Empty ||
            claim.LeaseOwner == Guid.Empty || claim.LeaseExpiresAtUtc.Offset != TimeSpan.Zero ||
            claim.LeaseExpiresAtUtc == default || claim.AttemptCount is < 1 or > MaximumTimelineJobAttempts ||
            string.IsNullOrWhiteSpace(claim.RowVersion))
            throw new ArgumentException("A current billing job lease is required.", nameof(claim));
    }

    /// <summary>使用 Published stage 值還原 Core 排程類別，不接受未知 Choice。</summary>
    private static BillingTimelineStage? StageFromChoice(int? value) => value switch
    {
        100000000 => BillingTimelineStage.Day1,
        100000001 => BillingTimelineStage.Day5,
        100000002 => BillingTimelineStage.Day8,
        100000003 => BillingTimelineStage.Day11,
        100000004 => BillingTimelineStage.Day12,
        _ => null
    };

    /// <summary>
    /// 在讀取租戶資料列前確認固定組織的 Published account 欄位符合本 adapter 的讀取契約。
    /// metadata 缺失、非 Published、實體主鍵漂移或欄型不符都以固定契約錯誤拒絕，避免在錯誤 schema 上執行資料查詢。
    /// 此檢查只證明欄位可讀，不授予使用者或 F4 工作權限；呼叫端仍須先完成對應授權。
    /// </summary>
    internal static void RequirePublishedTenantShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "account",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != "account" || metadata.PrimaryIdAttribute != "accountid" ||
            !HasAttribute<StringAttributeMetadata>(metadata, "new_product") ||
            !HasAttribute<PicklistAttributeMetadata>(metadata, "new_istenant") ||
            !HasAttribute<PicklistAttributeMetadata>(metadata, "new_istesttenant") ||
            !HasAttribute<PicklistAttributeMetadata>(metadata, "new_lifecyclestatus") ||
            !HasAttribute<StateAttributeMetadata>(metadata, "statecode"))
            throw new BillingPersistenceContractException("The published billing-tenant read contract is incomplete.");
    }

    /// <summary>欠費欄位必須支援帳戶 CAS，生命週期須為已核定九值，未知版次或缺欄不能推論為零。</summary>
    internal static void RequireDelinquencyShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "account",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { LogicalName: "account", PrimaryIdAttribute: "accountid",
                IsOptimisticConcurrencyEnabled: true } metadata ||
            !HasString(metadata, "new_lastdelinquencyperiod", 7) ||
            !HasString(metadata, "new_delinquencyversion", 19) ||
            !HasInteger(metadata, "new_consecutivedelinquency") ||
            !HasChoice(metadata, "new_lifecyclestatus", 100000000, 100000001, 100000002, 100000003,
                100000004, 100000005, 100000006, 100000007, 100000008))
            throw new BillingPersistenceContractException("The delinquency projection is incomplete.");
    }

    /// <summary>每個固定租戶查詢欄位都必須恰有一個指定 SDK metadata 型別，拒絕重複或同名錯型欄位。</summary>
    private static bool HasAttribute<TMetadata>(EntityMetadata metadata, string logicalName)
        where TMetadata : AttributeMetadata => metadata.Attributes?.OfType<TMetadata>()
            .Count(attribute => attribute.LogicalName == logicalName) == 1;

    /// <summary>由 Host 固定的供應商與商店識別建立本人帳務查詢範圍，拒絕只靠 tenant ID 自行選商店。</summary>
    internal BillingTenantScope CreateScope(Guid tenantId)
    {
        if (tenantId == Guid.Empty || !IsIdentifier(providerCode) || !IsIdentifier(merchantId))
            throw new InvalidOperationException("The billing deployment scope is invalid.");
        return new BillingTenantScope(tenantId, providerCode, merchantId);
    }

    /// <summary>
    /// 驗證 CR-A-014 暫定 outbox 所需的整體 Published metadata。此 gate 是使用候選欄位前的防漂移檢查，
    /// 不代表這些欄位已在 goodshepherd20 發布；缺任何欄型、必填、Owner、稽核、RowVersion 或 Active key 時，
    /// 在業務列查詢及交易提交前拒絕。
    /// </summary>
    internal static void RequirePublishedPaidOutboxShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = PaidOutboxEntity,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != PaidOutboxEntity ||
            metadata.PrimaryIdAttribute != "new_gs2billingeventoutboxid" ||
            metadata.PrimaryNameAttribute != "new_name" || metadata.OwnershipType != OwnershipTypes.OrganizationOwned ||
            metadata.IsAuditEnabled?.Value != true || metadata.IsOptimisticConcurrencyEnabled != true ||
            !HasRequiredString(metadata, "new_name", 100) || !HasGuidString(metadata, "new_eventid", required: true) ||
            !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredLookup(metadata, "new_billingperiodid", "new_billingperiod") ||
            !HasRequiredLookup(metadata, "new_paymentattemptid", "new_paymentattempt") ||
            !HasInteger(metadata, "new_amount") || !HasString(metadata, "new_currency", 3) ||
            !HasUserLocalDateTime(metadata, "new_paidon") ||
            !HasRequiredChoice(metadata, "new_deliverystatus", PaidOutboxPending, PaidOutboxDispatched) ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_gs2billingeventoutbox_event") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_gs2billingeventoutbox_event") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_eventid"] })
            throw new BillingPersistenceContractException("The published paid-event outbox contract is incomplete.");
    }

    /// <summary>
    /// 付款事件必須能由既有商戶單唯一鍵回到原付款嘗試，且該列以同一教會及帳期保存。
    /// 先核對 Published metadata、兩把既有 Active key 的精確欄序與成功結果選項，再進行任何嘗試資料查詢。
    /// </summary>
    internal static void RequirePublishedPaymentAttemptShape(IOrganizationService service) =>
        _ = ReadAttemptCapabilities(service);

    /// <summary>共用一次已發布結構讀取。舊組織仍能查原單，只有選填的完整歷史欄允許推進序號。</summary>
    internal static (bool Retry, bool Mismatch) ReadAttemptCapabilities(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_paymentattempt",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != "new_paymentattempt" ||
            metadata.PrimaryIdAttribute != "new_paymentattemptid" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.OrganizationOwned ||
            metadata.IsAuditEnabled?.Value != true || metadata.IsOptimisticConcurrencyEnabled != true ||
            !HasRequiredString(metadata, "new_name", 100) || !HasRequiredString(metadata, "new_merchantorderno", 40) ||
            !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredLookup(metadata, "new_billingperiodid", "new_billingperiod") ||
            !HasRequiredInteger(metadata, "new_attemptno") ||
            !HasString(metadata, "new_providerstatus", 50) || !HasString(metadata, "new_providercode", 50) ||
            !HasString(metadata, "new_providermessage", 400) ||
            !HasString(metadata, "new_virtualbankcode", 10) || !HasString(metadata, "new_virtualaccount", 32) ||
            !HasUserLocalDateTime(metadata, "new_virtualaccountexpireson") ||
            !HasUserLocalDateTime(metadata, "new_attemptedon") ||
            !HasUserLocalDateTime(metadata, "new_transportclosedon") ||
            !HasChoice(metadata, "new_transportstate", 100000000, 100000001, 100000002, 100000003) ||
            !HasChoice(metadata, "new_outcome", 100000000, 100000001, 100000002, 100000003) ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_paymentattempt_orderno") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_paymentattempt_orderno") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_merchantorderno"] } ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_paymentattempt_sequence") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_paymentattempt_sequence") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_attemptno", "new_billingperiodid"] })
            throw new BillingPersistenceContractException("The published payment-attempt readback contract is incomplete.");
        return (OptionalText("new_retryhistory", 4000), OptionalText("new_mismatchid", 36));

        bool OptionalText(string name, int length)
        {
            if (!metadata.Attributes.Any(a => a.LogicalName == name))
                return false;
            if (!HasString(metadata, name, length) ||
                metadata.Attributes.Single(a => a.LogicalName == name).RequiredLevel?.Value != AttributeRequiredLevel.None)
                throw ContractGap();
            return true;
        }
    }

    /// <summary>付款事件來源帳期須符合教會、金額、幣別、入帳日期、狀態及 String(19) 固定補零業務版次契約。</summary>
    internal static void RequirePublishedBillingPeriodShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_billingperiod",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != "new_billingperiod" ||
            metadata.PrimaryIdAttribute != "new_billingperiodid" ||
            !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasInteger(metadata, "new_amount") || !HasString(metadata, "new_currency", 3) ||
            !HasRequiredString(metadata, "new_businessversion", 19) ||
            !HasUserLocalDateTime(metadata, "new_paidon") ||
            !HasChoice(metadata, "new_periodstatus", 100000000, 100000001, 100000002, 100000003, 100000004, 100000005))
            throw new BillingPersistenceContractException("The published billing-period payment readback contract is incomplete.");
    }

    /// <summary>新增帳期只在完整快照欄位、D1 marker、獨立業務版次及已發布教會／月份 Active key 都讀回後允許寫入。</summary>
    internal static void RequirePublishedBillingCycleShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_billingperiod",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != "new_billingperiod" ||
            metadata.PrimaryIdAttribute != "new_billingperiodid" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.OrganizationOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true ||
            !HasRequiredString(metadata, "new_name", 100) || !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredString(metadata, "new_periodkey", 7) || !HasString(metadata, "new_plancode", 32) ||
            !HasInteger(metadata, "new_membercount") || !HasInteger(metadata, "new_amount") ||
            !HasString(metadata, "new_currency", 3) || !HasUserLocalDateTime(metadata, "new_dueon") ||
            !HasRequiredString(metadata, "new_timezoneid", 80) || !HasRequiredString(metadata, "new_businessversion", 19) ||
            !HasRequiredBoolean(metadata, "new_timelineopened") ||
            !HasChoice(metadata, "new_periodstatus", 100000000, 100000001, 100000002, 100000003, 100000004, 100000005) ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_billingperiod") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_billingperiod") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_periodkey", "new_tenantid"] })
            throw new BillingPersistenceContractException("The published billing-cycle create/read contract is incomplete.");
    }

    /// <summary>只接受 CR-A-014 耐久 F4 工作欄位及原始單欄 JobKey Active key。</summary>
    internal static void RequirePublishedBillingJobShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = TimelineJobEntity,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != TimelineJobEntity ||
            metadata.PrimaryIdAttribute != "new_gs2billingjobid" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.OrganizationOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true ||
            !HasRequiredString(metadata, "new_name", 100) || !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredLookup(metadata, "new_billingperiodid", "new_billingperiod") ||
            !HasLookup(metadata, "new_contactid", "contact") ||
            !HasRequiredString(metadata, "new_jobkey", 128) ||
            !HasRequiredChoice(metadata, "new_stage", 100000000, 100000001, 100000002, 100000003, 100000004) ||
            !HasRequiredUserLocalDateTime(metadata, "new_dueon") ||
            !HasRequiredChoice(metadata, "new_status", TimelineJobPending, TimelineJobProcessing,
                TimelineJobCompleted, TimelineJobFailed) ||
            !HasRequiredInteger(metadata, "new_retrycount") ||
            !HasGuidString(metadata, "new_claimoperationid", required: false) || !HasUserLocalDateTime(metadata, "new_leaseexpireson") ||
            !HasLookup(metadata, "new_channelid", "new_linechannel") || !HasString(metadata, "new_bindingversion", 64) ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_gs2billingjob_jobkey") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_gs2billingjob_jobkey") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_jobkey"] })
            throw new BillingPersistenceContractException("The published durable billing-job contract is incomplete.");
    }

    /// <summary>要求唯一指定的 RequiredLevel、型別與欄位長度，避免名稱相同但形狀不同的候邊界。</summary>
    private static bool HasRequiredString(EntityMetadata entity, string name, int maxLength) =>
        entity.Attributes?.OfType<StringAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { MaxLength: var length, RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired } && length == maxLength;

    /// <summary>新建 GUID 欄固定使用 String(36) D 格式；必填／選填狀態與 Published RequiredLevel 完全相符。</summary>
    private static bool HasGuidString(EntityMetadata entity, string name, bool required) =>
        entity.Attributes?.OfType<StringAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { MaxLength: 36, RequiredLevel.Value: var level } &&
            level == (required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None);

    /// <summary>Lookup 必須只有一個正式目標且是 ApplicationRequired，避免跨實體或空歸屬事件。</summary>
    private static bool HasRequiredLookup(EntityMetadata entity, string name, string target) =>
        entity.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets, RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired } &&
        targets[0] == target;

    /// <summary>選填 Lookup 仍須唯一且只指向正式帳務聯絡人實體。</summary>
    private static bool HasLookup(EntityMetadata entity, string name, string target) =>
        entity.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets } && targets[0] == target;

    /// <summary>既有帳期金額欄只要求維持唯一 Whole Number 型別，列值完整性由原帳期讀回確認。</summary>
    private static bool HasInteger(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<IntegerAttributeMetadata>().Count(attribute => attribute.LogicalName == name) == 1;

    /// <summary>既有帳期幣別欄只要求維持唯一固定長度字串型別，列值須再與付款事件逐字比對。</summary>
    private static bool HasString(EntityMetadata entity, string name, int maxLength) =>
        entity.Attributes?.OfType<StringAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { MaxLength: var length } && length == maxLength;

    /// <summary>將正業務版次轉成 D365 可新增的固定 19 位十進位文字欄位。</summary>
    internal static string FormatD19(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value.ToString("D19", CultureInfo.InvariantCulture);
    }

    /// <summary>拒絕未補零、非數字、非正值或超出 Int64 的版次文字。</summary>
    internal static bool TryReadD19(string? value, out long parsed)
    {
        parsed = 0;
        return value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) &&
            parsed > 0 && string.Equals(value, FormatD19(parsed), StringComparison.Ordinal);
    }

    /// <summary>既有入帳時間欄須為唯一 UserLocal DateAndTime，是否有值由已付款帳期資料列驗證。</summary>
    private static bool HasUserLocalDateTime(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<DateTimeAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal" };

    /// <summary>事件金額須是可無損保存的 Whole Number 欄位。</summary>
    private static bool HasRequiredInteger(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<IntegerAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired };

    /// <summary>逐欄驗證候選付款異常收據的 Published shape 與唯一事件鍵。</summary>
    internal static void RequirePublishedIncidentShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = IncidentEntity,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != IncidentEntity ||
            metadata.PrimaryIdAttribute != "new_gs2billingincidentid" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.OrganizationOwned || metadata.IsAuditEnabled?.Value != true ||
            !HasRequiredString(metadata, "new_name", 100) || !HasGuidString(metadata, "new_eventid", required: true) ||
            !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredString(metadata, "new_merchantorderno", 40) ||
            !HasRequiredChoice(metadata, "new_incidentstatus", 100000000, 100000001, 100000002) ||
            !HasString(metadata, "new_providerstatus", 50) || !HasString(metadata, "new_providercode", 50) ||
            !HasString(metadata, "new_providermessage", 400) || !HasRequiredBoolean(metadata, "new_alertrequested") ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_gs2billingincident_event") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_gs2billingincident_event") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_eventid"] })
            throw ContractGap();
    }

    /// <summary>按原 EventId 唯一讀回診斷收據；空、重複或錯主鍵列均視為持久契約衝突。</summary>
    internal static Entity? ReadIncident(IOrganizationService service, Guid eventId)
    {
        var query = new QueryExpression(IncidentEntity)
        {
            ColumnSet = new ColumnSet("new_name", "new_eventid", "new_tenantid", "new_merchantorderno",
                "new_incidentstatus", "new_providerstatus", "new_providercode", "new_providermessage",
                "new_alertrequested"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventId.ToString("D"));
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1 ||
            result.Entities.Count == 1 && (result.Entities[0].LogicalName != IncidentEntity || result.Entities[0].Id == Guid.Empty))
            throw ContractGap();
        return result.Entities.Count == 0 ? null : result.Entities[0];
    }

    /// <summary>建立不含付款憑證的唯一診斷列；EventId 由 Core 依原事件與安全觀察 deterministic 產生。</summary>
    internal static CreateRequest CreateIncidentRequest(BillingIncident incident, bool alert)
    {
        int status = IncidentStatus(incident.Status);
        var target = new Entity(IncidentEntity)
        {
            ["new_name"] = "GS2BillingIncident:" + incident.Id.ToString("N"),
            ["new_eventid"] = incident.Id.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", incident.TenantId),
            ["new_merchantorderno"] = incident.OrderNo,
            ["new_incidentstatus"] = new OptionSetValue(status),
            ["new_alertrequested"] = alert
        };
        if (incident.StatusText is not null) target["new_providerstatus"] = incident.StatusText;
        if (incident.Code is not null) target["new_providercode"] = incident.Code;
        if (incident.Description is not null) target["new_providermessage"] = incident.Description;
        return new CreateRequest { Target = target };
    }

    /// <summary>驗原事件回讀的所有欄位完全一致，禁止相同 EventId 以不同診斷覆蓋或合併。</summary>
    internal static bool IncidentMatches(Entity row, BillingIncident incident, bool alert) =>
        row.GetAttributeValue<string>("new_name") == "GS2BillingIncident:" + incident.Id.ToString("N") &&
        row.GetAttributeValue<string>("new_eventid") == incident.Id.ToString("D") &&
        row.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account", Id: var tenantId } &&
        tenantId == incident.TenantId && row.GetAttributeValue<string>("new_merchantorderno") == incident.OrderNo &&
        row.GetAttributeValue<OptionSetValue>("new_incidentstatus")?.Value == IncidentStatus(incident.Status) &&
        row.GetAttributeValue<string>("new_providerstatus") == incident.StatusText &&
        row.GetAttributeValue<string>("new_providercode") == incident.Code &&
        row.GetAttributeValue<string>("new_providermessage") == incident.Description &&
        row.GetAttributeValue<bool?>("new_alertrequested") == alert;

    /// <summary>已發布三態只接受未知、金額幣別不符與查無原單。禁止以其他類型代存已知拒絕。</summary>
    private static int IncidentStatus(BillingPaymentStatus status) => status switch
    {
        BillingPaymentStatus.Unknown => 100000000,
        BillingPaymentStatus.RejectedForMismatch => 100000001,
        BillingPaymentStatus.OrderMissing => 100000002,
        _ => throw ContractGap()
    };
    /// <summary>要求以必填 Boolean 保存 D1 開帳狀態，不用缺值或帳期 Choice 推定是否排過工作。</summary>
    private static bool HasRequiredBoolean(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<BooleanAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired };

    /// <summary>付款時間必須使用已核定 UserLocal／DateAndTime 欄位，不把缺時間或 DateOnly 當等價值。</summary>
    private static bool HasRequiredUserLocalDateTime(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<DateTimeAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal",
                RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired };

    /// <summary>既有選項欄只檢查唯一欄位、固定選項值及無重複值；RequiredLevel 依發布基線另行維護。</summary>
    private static bool HasChoice(EntityMetadata entity, string name, params int[] values)
    {
        var attribute = entity.Attributes?.OfType<PicklistAttributeMetadata>()
            .SingleOrDefault(item => item.LogicalName == name);
        if (attribute?.OptionSet.Options is not { } options || options.Count != values.Length)
            return false;

        return options.All(option => option.Value.HasValue) &&
            options.Select(option => option.Value!.Value).Order().SequenceEqual(values.Order()) &&
            options.Select(option => option.Value).Distinct().Count() == values.Length;
    }

    /// <summary>Choice 的候選數值集合必須完整，且所有列均有唯一數值。</summary>
    private static bool HasRequiredChoice(EntityMetadata entity, string name, params int[] values)
    {
        var attribute = entity.Attributes?.OfType<PicklistAttributeMetadata>()
            .SingleOrDefault(item => item.LogicalName == name);
        if (attribute is not { RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired,
                OptionSet.Options: { } options } || options.Count != values.Length)
            return false;

        return options.All(option => option.Value.HasValue) &&
            options.Select(option => option.Value!.Value).Order().SequenceEqual(values.Order()) &&
            options.Select(option => option.Value).Distinct().Count() == values.Length;
    }

    /// <summary>以原事件 key 讀回至多一筆 outbox，回傳值不含 SDK row 或連線資源。</summary>
    internal static BillingPaidEventOutboxEntry? ReadPaidOutboxEntry(IOrganizationService service, BillingPaidEvent expected)
    {
        var row = ReadPaidOutboxEntity(service, expected.EventId);
        VerifyOutboxContents(service, row, expected);
        int status = row.GetAttributeValue<OptionSetValue>("new_deliverystatus")?.Value ?? -1;
        if (status is not (PaidOutboxPending or PaidOutboxDispatched))
            throw new BillingPersistenceContractException("The paid-event outbox has an unsupported delivery state.");
        return new BillingPaidEventOutboxEntry(expected, status == PaidOutboxDispatched);
    }

    /// <summary>查唯一 EventId；零筆代表尚未建立，多筆代表 Active key 保護已失效。</summary>
    internal static Entity ReadPaidOutboxEntity(IOrganizationService service, Guid eventId)
    {
        var query = new QueryExpression(PaidOutboxEntity)
        {
            ColumnSet = new ColumnSet("new_eventid", "new_tenantid", "new_billingperiodid", "new_paymentattemptid",
                "new_amount", "new_currency", "new_paidon", "new_deliverystatus"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, eventId.ToString("D"));
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count != 1 || rows[0].LogicalName != PaidOutboxEntity || rows[0].Id == Guid.Empty)
            throw new BillingPersistenceContractException("The original paid-event outbox row is unavailable or ambiguous.");
        return rows[0];
    }

    /// <summary>
    /// 建立只供付款權威交易加入同一 ExecuteTransactionRequest 的 Pending outbox CreateRequest。
    /// 金額必須可無損寫入已核定的 Whole Number 欄，事件以原 EventId 作唯一鍵，付款嘗試 Lookup
    /// 必須是同交易已核對的正式主鍵；本方法不執行 SDK，也不宣稱 Published metadata 已就緒。
    /// </summary>
    internal static CreateRequest CreatePaidOutboxRequest(BillingPaidEvent message, Guid paymentAttemptId)
    {
        ArgumentNullException.ThrowIfNull(message);
        BillingPaidEventPublisher.ValidateMessage(message);
        if (paymentAttemptId == Guid.Empty || message.Amount != decimal.Truncate(message.Amount) ||
            message.Amount > int.MaxValue)
            throw new BillingPersistenceContractException("The paid-event outbox values cannot be stored without loss.");

        var row = new Entity(PaidOutboxEntity)
        {
            ["new_name"] = message.EventId.ToString("N"),
            ["new_eventid"] = message.EventId.ToString("D"),
            ["new_tenantid"] = new EntityReference("account", message.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", message.BillId),
            ["new_paymentattemptid"] = new EntityReference("new_paymentattempt", paymentAttemptId),
            ["new_amount"] = decimal.ToInt32(message.Amount),
            ["new_currency"] = message.Currency,
            ["new_paidon"] = message.PaidAtUtc.UtcDateTime,
            ["new_deliverystatus"] = new OptionSetValue(PaidOutboxPending)
        };
        return new CreateRequest { Target = row };
    }

    /// <summary>
    /// 建立 CR-A-014 候選帳期列。Core 月份、方案、人數、金額與 IANA 時區都是首次出帳快照，
    /// 由穩定帳期 GUID 及教會／月份 Active key 保護重送；金額須可無損存入 Whole Number。
    /// 此 pure builder 不呼叫 SDK；正式使用仍要求 published metadata gate 與交易 owner。
    /// </summary>
    internal static CreateRequest CreateBillingPeriodRequest(BillingCycleSnapshot cycle)
    {
        if (cycle.Id == Guid.Empty || cycle.Scope.TenantId == Guid.Empty ||
            cycle.OrderNo != cycle.Id.ToString("N") || cycle.Input.Period.Year is < 2000 or > 9998 ||
            cycle.Input.Period.Month is < 1 or > 12 || !IsIdentifier(cycle.Input.PlanCode) ||
            cycle.Input.BillableContacts < 0 || cycle.Input.Due.Amount <= 0 ||
            cycle.Input.Due.Amount != decimal.Truncate(cycle.Input.Due.Amount) ||
            cycle.Input.Due.Amount > int.MaxValue || cycle.Input.TimeZoneId is not { Length: > 0 and <= 80 })
            throw new BillingPersistenceContractException("The billing cycle cannot be stored without loss.");

        var dueAt = BillingCycleDueAt(cycle);
        string periodKey = string.Create(CultureInfo.InvariantCulture,
            $"{cycle.Input.Period.Year:D4}-{cycle.Input.Period.Month:D2}");
        var row = new Entity("new_billingperiod", cycle.Id)
        {
            ["new_name"] = cycle.Id.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", cycle.Scope.TenantId),
            ["new_periodkey"] = periodKey,
            ["new_plancode"] = cycle.Input.PlanCode,
            ["new_membercount"] = cycle.Input.BillableContacts,
            ["new_amount"] = decimal.ToInt32(cycle.Input.Due.Amount),
            ["new_currency"] = cycle.Input.Due.Currency,
            ["new_dueon"] = dueAt,
            ["new_timezoneid"] = cycle.Input.TimeZoneId,
            ["new_periodstatus"] = new OptionSetValue(100000000),
            ["new_businessversion"] = FormatD19(1),
            ["new_timelineopened"] = false
        };
        return new CreateRequest { Target = row };
    }

    /// <summary>建立一筆可用原帳期與 deterministic JobKey 恢復的【暫定】F4 工作 outbox 列。</summary>
    internal static CreateRequest CreateBillingJobRequest(BillingJobIntent intent)
    {
        if (intent.Id == Guid.Empty || intent.Scope.TenantId == Guid.Empty || intent.CycleId == Guid.Empty ||
            intent.DueAtUtc.Offset != TimeSpan.Zero || intent.DueAtUtc == default ||
            StageChoice(intent.Stage) is not int stage ||
            intent.Stage == BillingTimelineStage.Day1 && intent.BillingContactId is null ||
            intent.Stage != BillingTimelineStage.Day1 && intent.BillingContactId is not null)
            throw new BillingPersistenceContractException("The billing job cannot be stored without loss.");

        var row = new Entity(TimelineJobEntity, intent.Id)
        {
            ["new_name"] = "GS2BillingJob:" + intent.Id.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", intent.Scope.TenantId),
            ["new_billingperiodid"] = new EntityReference("new_billingperiod", intent.CycleId),
            ["new_jobkey"] = intent.Id.ToString("N"),
            ["new_stage"] = new OptionSetValue(stage),
            ["new_dueon"] = intent.DueAtUtc.UtcDateTime,
            ["new_status"] = new OptionSetValue(100000000),
            ["new_retrycount"] = 0
        };
        if (intent.BillingContactId is { } contactId)
        {
            if (intent.BillingChannelId is not { } channelId || channelId == Guid.Empty ||
                intent.BillingBindingVersion is not { Length: > 0 and <= 64 })
                throw new BillingPersistenceContractException("The D1 job has no original Channel binding snapshot.");
            row["new_contactid"] = new EntityReference("contact", contactId);
            row["new_channelid"] = new EntityReference("new_linechannel", channelId);
            row["new_bindingversion"] = intent.BillingBindingVersion;
        }
        return new CreateRequest { Target = row };
    }

    /// <summary>把五個 Core 時點映射為 CR-A-014 列明的 D365 stage Choice 值。</summary>
    internal static int? StageChoice(BillingTimelineStage stage) => stage switch
    {
        BillingTimelineStage.Day1 => 100000000,
        BillingTimelineStage.Day5 => 100000001,
        BillingTimelineStage.Day8 => 100000002,
        BillingTimelineStage.Day11 => 100000003,
        BillingTimelineStage.Day12 => 100000004,
        _ => null
    };

    /// <summary>依帳期首次保存的 IANA 時區計算 D1 到期瞬間，拒絕 DST 歧義及無效時間。</summary>
    internal static DateTime BillingCycleDueAt(BillingCycleSnapshot cycle)
    {
        try
        {
            var periodStart = new DateTime(cycle.Input.Period.Year, cycle.Input.Period.Month, 1);
            return new ChurchClock(new SystemClock()).ToUtc(new LocalDateTimeOfChurch(
                DateTime.SpecifyKind(periodStart.AddMonths(1), DateTimeKind.Unspecified), cycle.Input.TimeZoneId));
        }
        catch (ArgumentException)
        {
            throw new BillingPersistenceContractException("The billing cycle time zone or period is invalid.");
        }
    }

    /// <summary>以帳期首次保存的 IANA zone 計算指定 F4 日期，絕不以目前主機 local zone 代替。</summary>
    internal static DateTime BillingTimelineDueAt(BillingCycleSnapshot cycle, BillingTimelineStage stage)
    {
        int dayOffset = stage switch
        {
            BillingTimelineStage.Day1 => 0,
            BillingTimelineStage.Day5 => 4,
            BillingTimelineStage.Day8 => 7,
            BillingTimelineStage.Day11 => 10,
            BillingTimelineStage.Day12 => 11,
            _ => throw new BillingPersistenceContractException("The billing timeline stage is unsupported.")
        };
        try
        {
            var periodStart = new DateTime(cycle.Input.Period.Year, cycle.Input.Period.Month, 1);
            var local = DateTime.SpecifyKind(periodStart.AddMonths(1).AddDays(dayOffset), DateTimeKind.Unspecified);
            return new ChurchClock(new SystemClock()).ToUtc(new LocalDateTimeOfChurch(local, cycle.Input.TimeZoneId));
        }
        catch (ArgumentException)
        {
            throw new BillingPersistenceContractException("The billing timeline zone or stage time is invalid.");
        }
    }

    /// <summary>
    /// 從原 EventId 讀回 outbox、唯一商戶單號對應的付款嘗試及原帳期，逐項核對教會、帳期、付款結果、
    /// 金額、幣別與入帳時間。不得只靠 outbox 自我宣稱的 Lookup 接受另一張教會或另一筆原單。
    /// </summary>
    internal static void VerifyOutboxContents(IOrganizationService service, Entity row, BillingPaidEvent expected)
    {
        var paidAt = row.GetAttributeValue<DateTime?>("new_paidon");
        var attempt = ReadPaidPaymentAttempt(service, expected.OrderNumber);
        var period = service.Retrieve("new_billingperiod", expected.BillId,
            new ColumnSet("new_tenantid", "new_amount", "new_currency", "new_periodstatus", "new_paidon"));
        var periodPaidAt = period.GetAttributeValue<DateTime?>("new_paidon");
        if (row.GetAttributeValue<string>("new_eventid") != expected.EventId.ToString("D") ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant || tenant.Id != expected.TenantId ||
            row.GetAttributeValue<EntityReference>("new_billingperiodid") is not { LogicalName: "new_billingperiod" } bill || bill.Id != expected.BillId ||
            row.GetAttributeValue<EntityReference>("new_paymentattemptid") is not { LogicalName: "new_paymentattempt", Id: var attemptId } ||
            attemptId != attempt.Id ||
            row.GetAttributeValue<int?>("new_amount") is not int amount || amount != expected.Amount ||
            row.GetAttributeValue<string>("new_currency") != expected.Currency || paidAt is null ||
            ToUtc(paidAt.Value) != expected.PaidAtUtc ||
            attempt.GetAttributeValue<string>("new_merchantorderno") != expected.OrderNumber ||
            attempt.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } attemptTenant ||
            attemptTenant.Id != expected.TenantId ||
            attempt.GetAttributeValue<EntityReference>("new_billingperiodid") is not { LogicalName: "new_billingperiod" } attemptBill ||
            attemptBill.Id != expected.BillId ||
            attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value != 100000000 ||
            period is not { LogicalName: "new_billingperiod", Id: var periodId } || periodId != expected.BillId ||
            period.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } periodTenant ||
            periodTenant.Id != expected.TenantId ||
            period.GetAttributeValue<int?>("new_amount") is not int periodAmount || periodAmount != expected.Amount ||
            period.GetAttributeValue<string>("new_currency") != expected.Currency ||
            period.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000002 ||
            periodPaidAt is null || ToUtc(periodPaidAt.Value) != expected.PaidAtUtc)
            throw new BillingPersistenceContractException("The paid-event outbox row does not match its original payment.");
    }

    /// <summary>只用既有 Active merchant-order key 讀取一筆原付款嘗試；缺列、重複或主鍵錯誤均拒絕。</summary>
    private static Entity ReadPaidPaymentAttempt(IOrganizationService service, string orderNumber)
    {
        var query = new QueryExpression("new_paymentattempt")
        {
            ColumnSet = new ColumnSet("new_merchantorderno", "new_tenantid", "new_billingperiodid", "new_outcome"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_merchantorderno", ConditionOperator.Equal, orderNumber);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count != 1 || rows[0] is not { LogicalName: "new_paymentattempt", Id: var id } || id == Guid.Empty)
            throw new BillingPersistenceContractException("The original payment attempt is unavailable or ambiguous.");
        return rows[0];
    }


    /// <summary>UserLocal Dataverse 回讀依 SDK Kind 解讀；只輸出明確 UTC 供不可變事件比對。</summary>
    internal static DateTimeOffset ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => new DateTimeOffset(value),
        DateTimeKind.Local => new DateTimeOffset(value.ToUniversalTime()),
        _ => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime())
    };

    /// <summary>
    /// 驗固定 account 主鍵、產品、租戶／測試旗標及允許的生命週期。
    /// 授權仍由 endpoint／F4 在建立 scope 前取得，這項檢查不會將 GUID 升格為使用者權限。
    /// </summary>
    internal static void VerifyTenant(IOrganizationService service, Guid tenantId, bool allowSettlement = false)
    {
        var account = service.Retrieve("account", tenantId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "new_lifecyclestatus", "statecode"));
        if (account is not { LogicalName: "account", Id: var id } || id != tenantId ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != Yes ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            !IsAllowedBillingLifecycle(account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value,
                allowSettlement))
            throw new InvalidOperationException("The billing tenant is not an active test tenant.");
    }

    /// <summary>欠費與暫停只供 D12 與原單清償；一般帳務交易維持試用或啟用狀態。</summary>
    private static bool IsAllowedBillingLifecycle(int? lifecycle, bool allowSettlement) =>
        lifecycle is TrialLifecycle or ActiveLifecycle ||
        allowSettlement && lifecycle is (DelinquentLifecycle or SuspendedLifecycle);

    /// <summary>所有付款 outbox 租約建立前均限定到核定的 goodshepherd20 測試組織。</summary>
    private void RequireTestDeployment()
    {
        if (deployment.Product != Product ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            !IsIdentifier(providerCode) || !IsIdentifier(merchantId))
            throw new InvalidOperationException("The billing deployment scope is invalid.");
    }

    /// <summary>持久 F4 欄位或權威列不完整時使用不帶租戶及付款資料的固定例外。</summary>
    private static BillingPersistenceContractException ContractGap() =>
        new("The published G4-1 persistence contract is incomplete.");

    /// <summary>限制 Host 的供應商與商戶識別為有界 ASCII token，避免把不可信字串帶入查詢。</summary>
    internal static bool IsIdentifier(string value)
    {
        if (value.Length is < 1 or > 64) return false;
        foreach (var character in value)
            if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
                return false;
        return true;
    }
}

/// <summary>
/// 單次 G4-1 Dataverse 交易 owner。已付款更新及事件只先加入操作本地 request 集合，
/// 離開 Core callback 後才以一個 ExecuteTransactionRequest 原子提交；callback 或前置驗證失敗時集合不會送出。
/// 尚未有足夠已發布欄鍵的其他帳期、F4 工作、診斷及 F5 權威操作仍明確拒絕。
/// </summary>
internal sealed class D365BillingTransaction : IBillingTransaction, IBillingScheduledOrder
{
    private const int PaidPeriodStatus = 100000002;
    private const int PaidAttemptOutcome = 100000000;
    private const int RejectedAttemptOutcome = 100000001;
    private readonly IOrganizationService service;
    private readonly BillingTenantScope scope;
    private readonly MenuJobChannelAuthority? channelAuthority;
    private readonly OrganizationRequestCollection requests = [];
    private readonly bool settlementOnly;
    private BillingOrder? originalOrder;
    private BillingMonth? unpaidMonth;
    private BillingDelinquencyState? savedState;
    private UpdateRequest? accountUpdate;
    private Entity? delinquencyAccount;
    private BillingDelinquencyState? delinquency;
    private bool supportsMismatch;
    private BillingOrder? mismatchOrder;
    private bool supportsRetry;
    private UpdateRequest? rejectionUpdate;
    private UpdateRequest? retryUpdate;
    private string? retryHistory;
    private BillingCycleSnapshot? scheduledCycle;
    private BillingOrder? firstOrder;
    private BillingOrder? stagedOrder;
    private CreateRequest? attemptCreate;
    private Entity? paymentAttempt;
    private Entity? billingPeriod;
    private UpdateRequest? billingPeriodUpdate;
    private BillingCycleSnapshot? pendingCycle;
    private CreateRequest? cycleCreateRequest;
    private bool billingCycleShapeValidated;
    private bool billingJobShapeValidated;
    private UpdateRequest? timelineMarkerUpdate;
    private BillingCycleSnapshot? timelineCycle;
    private Guid timelineCycleId;
    private bool timelineMarkerStaged;
    private readonly List<BillingJobIntent> stagedTimelineJobs = [];
    private BillingOrder? pendingPaidOrder;
    private BillingPaidEvent? pendingPaidEvent;
    private BillingIncident? pendingIncident;
    private bool pendingIncidentAlert;
    private CreateRequest? incidentCreateRequest;

    /// <summary>
    /// 建立由外層 authority 唯一持有的單次交易狀態。SDK 服務為借用資源，不會離開本次同步操作。
    /// </summary>
    public D365BillingTransaction(IOrganizationService service, BillingTenantScope scope,
        MenuJobChannelAuthority? channelAuthority = null, bool settlementOnly = false)
    {
        this.settlementOnly = settlementOnly;
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.scope = scope;
        this.channelAuthority = channelAuthority;
    }

    /// <summary>本次 F4／F10 已驗證且固定的教會、供應商及商店 scope。</summary>
    public BillingTenantScope Scope => scope;

    /// <summary>
    /// 先只依全域唯一商戶單 Active key 讀回付款嘗試，再核對教會並以其正式帳期 Lookup 讀取帳期。
    /// 查詢不得先加教會條件，否則另一教會占用同一商戶單時會被誤認為不存在，破壞唯一鍵衝突的 fail-closed 行為。
    /// 只有完整欄位、相同教會、正整數金額、獨立業務版次及 D365 RowVersion 都有效時才發布 Core 值；
    /// 0 筆可代表查無此原單，重複列或資料形狀不符一律拒絕，避免另一教會資料被當成本案。
    /// </summary>
    public BillingOrder? FindOrder(string orderNo)
    {
        if (!IsOrderNumber(orderNo))
            throw new ArgumentException("A valid original merchant order is required.", nameof(orderNo));
        if (originalOrder is { } original && original.OrderNo == orderNo)
            return pendingPaidOrder ?? original;
        if (paymentAttempt is not null || billingPeriod is not null)
            throw new BillingPersistenceContractException("A billing transaction can read only one original order.");

        (supportsRetry, supportsMismatch) = D365BillingAuthority.ReadAttemptCapabilities(service);
        D365BillingAuthority.RequirePublishedBillingPeriodShape(service);
        var query = new QueryExpression("new_paymentattempt")
        {
            ColumnSet = new ColumnSet("new_merchantorderno", "new_tenantid", "new_billingperiodid", "new_outcome",
                "new_providerstatus", "new_providercode", "new_providermessage", "new_attemptno",
                "new_transportstate", "new_attemptedon", "new_transportclosedon"),
            TopCount = 2
        };
        if (supportsMismatch)
            query.ColumnSet.AddColumn("new_mismatchid");
        if (supportsRetry)
            query.ColumnSet.AddColumn("new_retryhistory");
        query.Criteria.AddCondition("new_merchantorderno", ConditionOperator.Equal, orderNo);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count == 0)
            return null;
        if (rows.Count != 1 || rows[0] is not { LogicalName: "new_paymentattempt", Id: var attemptId } ||
            attemptId == Guid.Empty ||
            rows[0].GetAttributeValue<string>("new_merchantorderno") != orderNo ||
            rows[0].GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var attemptTenant } || attemptTenant != scope.TenantId ||
            rows[0].GetAttributeValue<EntityReference>("new_billingperiodid") is not
                { LogicalName: "new_billingperiod", Id: var periodId } || periodId == Guid.Empty ||
            rows[0].GetAttributeValue<OptionSetValue>("new_outcome")?.Value is not
                (PaidAttemptOutcome or 100000001 or 100000002 or 100000003))
            throw ContractGap();

        var attempt = rows[0];
        var period = service.Retrieve("new_billingperiod", periodId,
            new ColumnSet("new_tenantid", "new_amount", "new_currency", "new_periodstatus", "new_paidon",
                "new_businessversion", "versionnumber"));
        if (!D365BillingAuthority.TryReadD19(period.GetAttributeValue<string>("new_businessversion"), out long version))
            throw ContractGap();
        if (period is not { LogicalName: "new_billingperiod", Id: var actualPeriodId } || actualPeriodId != periodId ||
            period.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var periodTenant } || periodTenant != scope.TenantId ||
            period.GetAttributeValue<int?>("new_amount") is not int amount || amount <= 0 ||
            period.GetAttributeValue<string>("new_currency") is not { Length: 3 } currency ||
            period.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value is not
                (100000000 or 100000001 or PaidPeriodStatus or 100000003 or 100000004 or 100000005) ||
            version <= 0 || string.IsNullOrWhiteSpace(period.RowVersion))
            throw ContractGap();

        int status = period.GetAttributeValue<OptionSetValue>("new_periodstatus")!.Value;
        if (attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value == PaidAttemptOutcome &&
            status != PaidPeriodStatus || status == PaidPeriodStatus &&
            attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value != PaidAttemptOutcome)
            throw ContractGap();

        if (attempt.GetAttributeValue<int?>("new_attemptno") is not int sequence || sequence is < 1 or > 3)
            throw ContractGap();
        bool mismatch = false;
        if (attempt.GetAttributeValue<string>("new_mismatchid") is { } marker)
        {
            if (!supportsMismatch || status == PaidPeriodStatus || !Guid.TryParseExact(marker, "D", out var id) ||
                id == Guid.Empty || marker != id.ToString("D"))
                throw ContractGap();
            D365BillingAuthority.RequirePublishedIncidentShape(service);
            var receipt = D365BillingAuthority.ReadIncident(service, id) ?? throw ContractGap();
            var evidence = new BillingIncident(id, scope.TenantId, orderNo, BillingPaymentStatus.RejectedForMismatch,
                receipt.GetAttributeValue<string>("new_providerstatus"), receipt.GetAttributeValue<string>("new_providercode"),
                receipt.GetAttributeValue<string>("new_providermessage"));
            if (!D365BillingAuthority.IncidentMatches(receipt, evidence, true) || IncidentId(evidence) != id)
                throw ContractGap();
            mismatch = true;
        }
        paymentAttempt = attempt;
        billingPeriod = period;
        return originalOrder = new BillingOrder(periodId, scope, orderNo,
            new SpeechMessage.Localization.Money(amount, currency), version,
            mismatch ? BillingPaymentStatus.RejectedForMismatch : attempt.GetAttributeValue<OptionSetValue>("new_outcome")!.Value switch
            {
                PaidAttemptOutcome => BillingPaymentStatus.Paid,
                RejectedAttemptOutcome => BillingPaymentStatus.KnownRejected,
                _ => BillingPaymentStatus.Unknown
            }, sequence, ReadSlot(attempt, periodId, sequence));
    }

    /// <summary>單次原單拒絕與下一意圖的關聯。僅保留已通過診斷檢查的三欄與 UTC 時間，不保存銀行回應物件。</summary>
    private sealed record RetryProof(Guid Intent, int Day, DateTimeOffset Started, DateTimeOffset Closed,
        string Status, string Code, string? Description);

    private RetryProof[] proofs = [];

    /// <summary>
    /// 歷史最多兩筆，以同教會、同帳期及序號重算識別。舊第二序無證據只許查單；
    /// 拒絕非標準序列化、缺筆及倒序時間，避免錯用其他帳期的重試資格。
    /// </summary>
    private int ReadSlot(Entity row, Guid billId, int sequence)
    {
        if (!supportsRetry || row.GetAttributeValue<string>("new_retryhistory") is not { } history)
            return sequence switch { 1 => 5, 2 => 0, _ => 11 };
        if (history.Length is 0 or > 4000 || sequence == 1)
            throw ContractGap();
        var entries = JsonSerializer.Deserialize<RetryProof[]>(history);
        if (entries is null || entries.Length != sequence - 1 || JsonSerializer.Serialize(entries) != history)
            throw ContractGap();
        int day = 5;
        DateTimeOffset previous = DateTimeOffset.MinValue;
        for (int index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            if (entry is null || entry.Day is not (8 or 11) || entry.Day <= day ||
                entry.Intent != DeterministicGuid.Create("goodshepherd.billing.attempt", scope.TenantId, billId, index + 2) ||
                entry.Started.Offset != TimeSpan.Zero || entry.Closed.Offset != TimeSpan.Zero ||
                entry.Started < previous || entry.Started > entry.Closed || entry.Closed > DateTimeOffset.UtcNow ||
                entry.Status is not { Length: > 0 and <= 50 } || !D365BillingAuthority.IsIdentifier(entry.Status) ||
                entry.Code is not { Length: > 0 and <= 50 } || !D365BillingAuthority.IsIdentifier(entry.Code) ||
                entry.Description is not null && !IsSafeIncidentDescription(entry.Description))
                throw ContractGap();
            previous = entry.Closed;
            day = entry.Day;
        }
        proofs = entries;
        return day;
    }

    /// <summary>僅原排程可保留下一時槽，先完整檢查舊傳輸與拒絕，再由 StageAttempt 同交易取代拒絕更新。</summary>
    private void ReserveRetry(BillingOrder updated, long expectedVersion)
    {
        if (settlementOnly || !supportsRetry || stagedOrder is not null || scheduledCycle is null ||
            originalOrder is not { } prior || prior.Version != expectedVersion ||
            prior.Status is not (BillingPaymentStatus.Unknown or BillingPaymentStatus.KnownRejected) ||
            prior.Attempts is not (1 or 2) || proofs.Length != prior.Attempts - 1 ||
            prior.LastAttemptDay == 0 || updated.LastAttemptDay is not (8 or 11) || updated.LastAttemptDay <= prior.LastAttemptDay ||
            updated != (prior with { Attempts = prior.Attempts + 1, Version = checked(expectedVersion + 1),
                LastAttemptDay = updated.LastAttemptDay, Status = BillingPaymentStatus.Unknown }) ||
            pendingIncident is not { Status: BillingPaymentStatus.KnownRejected } ||
            billingPeriod?.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000001 ||
            !IsAttemptTransportClosed(prior.BillId, prior.Attempts) ||
            (rejectionUpdate is null ? requests.Count != 0 : requests.Count != 1 || requests[0] != rejectionUpdate))
            throw ContractGap();
        stagedOrder = updated;
    }

    /// <summary>
    /// 僅排程可取得尚未傳輸的首次意圖。先查全域原單，缺列時才按穩定主鍵驗證完整帳期，
    /// 未開帳、既有付款歷程或非初版均不能補建。查詢及回跳只能使用 FindOrder。
    /// </summary>
    public BillingOrder FindScheduledOrder(BillingCycleSnapshot cycle)
    {
        if (cycle.Scope != scope || cycle.Id == Guid.Empty || cycle.OrderNo != cycle.Id.ToString("N"))
            throw ContractGap();
        var existing = FindOrder(cycle.OrderNo);
        if (ReadBillingCycle(cycle.Id, out var row) != cycle || row is null ||
            row.GetAttributeValue<bool?>("new_timelineopened") != true || string.IsNullOrWhiteSpace(row.RowVersion))
            throw ContractGap();
        if (existing is { } order)
        {
            if (order.BillId != cycle.Id || order.Due != cycle.Input.Due || row.RowVersion != billingPeriod?.RowVersion)
                throw ContractGap();
            scheduledCycle = cycle;
            return order;
        }
        if (row.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000000 ||
            row.GetAttributeValue<string>("new_businessversion") != D365BillingAuthority.FormatD19(1))
            throw ContractGap();
        var history = new QueryExpression("new_paymentattempt") { TopCount = 1, ColumnSet = new ColumnSet(false) };
        history.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycle.Id);
        if (service.RetrieveMultiple(history).Entities.Count != 0)
            throw ContractGap();
        billingPeriod = row;
        scheduledCycle = cycle;
        firstOrder = new BillingOrder(cycle.Id, scope, cycle.OrderNo, cycle.Input.Due, 1);
        return firstOrder.Value;
    }

    /// <summary>
    /// D5 先保留同一原單的首筆意圖，再由 StageAttempt 加入帳期 CAS。付款成功則暫存兩列 CAS，
    /// 帳期 RowVersion 與核心業務版次各自驗證，
    /// 付款嘗試與帳期的 RowVersion 都放進同一交易，因此任一併行更新會令整筆提交回滾。
    /// 再試只保留時槽，必須補齊同一意圖及已驗原拒絕才能提交。
    /// </summary>
    public bool TryUpdateOrder(BillingOrder updated, long expectedVersion)
    {
        if (firstOrder is { } first)
        {
            if (stagedOrder is not null || requests.Count != 0 || expectedVersion != first.Version ||
                updated != (first with { Attempts = 1, LastAttemptDay = 5, Version = 2 }))
                throw ContractGap();
            stagedOrder = updated;
            return true;
        }
        if (paymentAttempt is null || billingPeriod is null || pendingPaidOrder is not null ||
            originalOrder?.Status == BillingPaymentStatus.RejectedForMismatch || mismatchOrder is not null)
            throw ContractGap();
        if (updated.Status == BillingPaymentStatus.RejectedForMismatch)
        {
            if (!supportsMismatch || originalOrder is not { } prior || prior.Status == BillingPaymentStatus.Paid ||
                !pendingIncidentAlert || pendingIncident is not { Status: BillingPaymentStatus.RejectedForMismatch } evidence ||
                evidence.OrderNo != prior.OrderNo || expectedVersion != prior.Version ||
                updated != (prior with { Status = BillingPaymentStatus.RejectedForMismatch, Version = checked(prior.Version + 1) }) ||
                string.IsNullOrWhiteSpace(paymentAttempt.RowVersion) ||
                (incidentCreateRequest is null ? requests.Count != 0 : requests.Count != 1 || requests[0] != incidentCreateRequest))
                throw ContractGap();
            requests.Add(new UpdateRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = new Entity("new_paymentattempt", paymentAttempt.Id)
                {
                    RowVersion = paymentAttempt.RowVersion,
                    ["new_mismatchid"] = evidence.Id.ToString("D")
                }
            });
            requests.Add(new UpdateRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = new Entity("new_billingperiod", billingPeriod.Id)
                {
                    RowVersion = billingPeriod.RowVersion,
                    ["new_businessversion"] = D365BillingAuthority.FormatD19(updated.Version)
                }
            });
            mismatchOrder = updated;
            return true;
        }
        if (updated.Status == BillingPaymentStatus.Unknown)
        {
            ReserveRetry(updated, expectedVersion);
            return true;
        }
        if (!D365BillingAuthority.TryReadD19(billingPeriod.GetAttributeValue<string>("new_businessversion"), out long actualVersion) ||
            updated.Scope != scope || updated.BillId != billingPeriod.Id ||
            updated.OrderNo != paymentAttempt.GetAttributeValue<string>("new_merchantorderno") ||
            updated.Status != BillingPaymentStatus.Paid || updated.Version != checked(expectedVersion + 1) ||
            expectedVersion != actualVersion ||
            string.IsNullOrWhiteSpace(paymentAttempt.RowVersion) || string.IsNullOrWhiteSpace(billingPeriod.RowVersion))
            throw ContractGap();

        var periodTarget = new Entity("new_billingperiod", billingPeriod.Id)
        {
            RowVersion = billingPeriod.RowVersion,
            ["new_periodstatus"] = new OptionSetValue(PaidPeriodStatus),
            ["new_businessversion"] = D365BillingAuthority.FormatD19(updated.Version)
        };
        billingPeriodUpdate = new UpdateRequest { Target = periodTarget };
        billingPeriodUpdate.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
        var attemptTarget = new Entity("new_paymentattempt", paymentAttempt.Id)
        {
            RowVersion = paymentAttempt.RowVersion,
            ["new_outcome"] = new OptionSetValue(PaidAttemptOutcome)
        };
        var attemptUpdate = new UpdateRequest { Target = attemptTarget };
        attemptUpdate.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
        requests.Add(billingPeriodUpdate);
        requests.Add(attemptUpdate);
        pendingPaidOrder = updated;
        return true;
    }

    /// <summary>
    /// 將已付款事件 CreateRequest 暫存至付款狀態 CAS 的同一交易。只接受剛完成相同原單、帳期、金額、幣別
    /// 與教會的 Paid 更新；outbox metadata 或 Active EventId key 未發布時不提交任何列。
    /// </summary>
    public void StagePaidEvent(BillingPaidEvent message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (pendingPaidOrder is not BillingOrder order || paymentAttempt is null || billingPeriodUpdate is null ||
            pendingPaidEvent is not null || message.TenantId != scope.TenantId || message.BillId != order.BillId ||
            message.OrderNumber != order.OrderNo || message.Amount != order.Due.Amount ||
            message.Currency != order.Due.Currency || message.PaidAtUtc.Offset != TimeSpan.Zero)
            throw ContractGap();

        D365BillingAuthority.RequirePublishedPaidOutboxShape(service);
        var request = D365BillingAuthority.CreatePaidOutboxRequest(message, paymentAttempt.Id);
        billingPeriodUpdate.Target["new_paidon"] = message.PaidAtUtc.UtcDateTime;
        requests.Add(request);
        pendingPaidEvent = message;
    }

    /// <summary>
    /// 在外層 callback 正常返回後一次提交付款 CAS 與 outbox Create，並以原 EventId 和來源欄位讀回。
    /// Dataverse 回應若遺失則保留例外；後續重試會沿原商戶單及確定性 EventId 讀回既有結果，不另建事件。
    /// </summary>
    internal void Commit()
    {
        if (settlementOnly && (attemptCreate is not null || pendingCycle is not null || timelineMarkerStaged ||
            stagedOrder is not null || stagedTimelineJobs.Count != 0))
            throw ContractGap();
        if (stagedOrder is not null && (requests.Count != 2 || requests[1] != ((OrganizationRequest?)attemptCreate ?? retryUpdate) ||
            accountUpdate is not null || savedState.HasValue))
            throw ContractGap();
        if (unpaidMonth.HasValue && !savedState.HasValue)
            throw ContractGap();
        // 補繳與 D12 可各評估一次，最後才附上唯一帳戶 CAS，保留全部既有付款及事件請求。
        if (accountUpdate is not null)
            requests.Add(accountUpdate);
        if (requests.Count == 0)
            return;
        int paymentWrites = requests.Count - (savedState.HasValue ? 1 : 0) - (unpaidMonth.HasValue ? 1 : 0);
        bool isReviewCommit = savedState.HasValue && paymentWrites == 0 &&
            (unpaidMonth.HasValue || originalOrder?.Status == BillingPaymentStatus.Paid);
        bool isPaidEventCommit = pendingPaidEvent is not null && pendingCycle is null &&
            paymentWrites == 3 && billingPeriodUpdate is not null;
        bool isRejectionCommit = pendingIncident?.Status == BillingPaymentStatus.KnownRejected &&
            paymentWrites == 1 && requests[0] is UpdateRequest && pendingPaidOrder is null;
        bool isMismatchCommit = mismatchOrder is not null && requests.Count == (incidentCreateRequest is null ? 2 : 3);
        bool isIncidentCommit = pendingIncident is not null && pendingPaidEvent is null && pendingCycle is null &&
            pendingPaidOrder is null && !timelineMarkerStaged && incidentCreateRequest is not null && requests.Count == 1;
        bool isTimelineOpenCommit = pendingPaidEvent is null && pendingPaidOrder is null && timelineMarkerStaged &&
            timelineCycle is not null && timelineCycleId == timelineCycle.Value.Id &&
            HasCompleteTimelineJobSet() && requests.Count == stagedTimelineJobs.Count + 1 &&
            (cycleCreateRequest is not null && timelineMarkerUpdate is null ||
             cycleCreateRequest is null && timelineMarkerUpdate is not null);
        bool isCycleCreateCommit = pendingPaidEvent is null && pendingCycle is not null &&
            cycleCreateRequest is not null && timelineCycleId == Guid.Empty && requests.Count == 1;
        if (!isMismatchCommit && !isReviewCommit && attemptCreate is null && retryUpdate is null && !isPaidEventCommit && !isCycleCreateCommit && !isTimelineOpenCommit && !isIncidentCommit && !isRejectionCommit)
            throw ContractGap();

        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw new BillingPersistenceContractException("The billing authority transaction was not committed.");

        if (isMismatchCommit)
        {
            var check = new D365BillingTransaction(service, scope);
            if (check.FindOrder(mismatchOrder!.Value.OrderNo) != mismatchOrder || check.paymentAttempt?.Id != paymentAttempt?.Id ||
                check.paymentAttempt!.GetAttributeValue<string>("new_mismatchid") != pendingIncident!.Value.Id.ToString("D"))
                throw ContractGap();
            return;
        }
        if (savedState is { } expectedState)
        {
            var check = new D365BillingTransaction(service, scope);
            if (check.ReadDelinquency() != expectedState ||
                unpaidMonth.HasValue && !check.HasUnpaidDelinquency(unpaidMonth))
                throw ContractGap();
            if (unpaidMonth.HasValue)
            {
                var original = originalOrder!.Value;
                var expected = original with { Version = checked(original.Version + 1), Status = BillingPaymentStatus.KnownRejected };
                if (check.FindOrder(original.OrderNo) != expected || check.paymentAttempt?.Id != paymentAttempt?.Id ||
                    check.billingPeriod?.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000003)
                    throw ContractGap();
                VerifyRejection(check.paymentAttempt!, pendingIncident!.Value);
                return;
            }
            if (isReviewCommit)
                return;
        }
        if ((attemptCreate is not null || retryUpdate is not null) && scheduledCycle is { } cycle)
        {
            var verifier = new D365BillingTransaction(service, scope);
            if (verifier.FindScheduledOrder(cycle) != stagedOrder || verifier.paymentAttempt?.Id != (attemptCreate?.Target.Id ?? retryUpdate!.Target.Id) ||
                verifier.paymentAttempt.GetAttributeValue<string>("new_retryhistory") != retryHistory ||
                verifier.paymentAttempt.Contains("new_attemptedon") || verifier.paymentAttempt.Contains("new_transportclosedon") ||
                verifier.paymentAttempt.Contains("new_providerstatus") || verifier.paymentAttempt.Contains("new_providercode") ||
                verifier.paymentAttempt.Contains("new_providermessage") ||
                verifier.paymentAttempt.GetAttributeValue<OptionSetValue>("new_transportstate")?.Value != 100000000 ||
                verifier.paymentAttempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value != 100000002 ||
                verifier.billingPeriod?.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000001)
                throw ContractGap();
            return;
        }
        if (isPaidEventCommit)
        {
            var entry = D365BillingAuthority.ReadPaidOutboxEntry(service, pendingPaidEvent!);
            if (entry is null || entry.IsDispatched)
                throw new BillingPersistenceContractException("The committed paid-event outbox row was not read back as Pending.");
            return;
        }

        if (isRejectionCommit)
        {
            var persisted = service.Retrieve("new_paymentattempt", paymentAttempt!.Id,
                new ColumnSet("new_tenantid", "new_billingperiodid", "new_merchantorderno", "new_outcome",
                    "new_providerstatus", "new_providercode", "new_providermessage"));
            VerifyRejection(persisted, pendingIncident!.Value);
            return;
        }
        if (isIncidentCommit)
        {
            var readback = D365BillingAuthority.ReadIncident(service, pendingIncident!.Value.Id);
            if (readback is null || !D365BillingAuthority.IncidentMatches(readback, pendingIncident.Value, pendingIncidentAlert))
                throw new BillingPersistenceContractException("The committed billing incident was not read back as its original event.");
            return;
        }

        var expectedCycle = isTimelineOpenCommit ? timelineCycle!.Value : pendingCycle!.Value;
        var persistedCycle = ReadBillingCycle(expectedCycle.Id);
        if (persistedCycle is null || persistedCycle.Value != expectedCycle)
            throw new BillingPersistenceContractException("The committed billing cycle did not read back as the original snapshot.");
        if (isTimelineOpenCommit)
        {
            if (!ReadTimelineOpened(expectedCycle.Id))
                throw new BillingPersistenceContractException("The committed D1 timeline marker was not read back as opened.");
            foreach (var intent in stagedTimelineJobs)
                VerifyBillingJobReadback(intent);
        }
    }

    /// <summary>以正式帳期主鍵確認 D1 marker 已提交；不以 Core 快照或 Create 回覆代替讀回。</summary>
    private bool ReadTimelineOpened(Guid cycleId)
    {
        var row = service.Retrieve("new_billingperiod", cycleId,
            new ColumnSet("new_tenantid", "new_timelineopened"));
        return row is { LogicalName: "new_billingperiod", Id: var actualId } && actualId == cycleId &&
            row.GetAttributeValue<EntityReference>("new_tenantid") is
                { LogicalName: "account", Id: var tenantId } && tenantId == scope.TenantId &&
            row.GetAttributeValue<bool?>("new_timelineopened") is true;
    }

    /// <summary>依帳期與 deterministic JobKey 唯一讀回 Pending 工作，拒絕錯教會、錯排程或重複列。</summary>
    private void VerifyBillingJobReadback(BillingJobIntent intent)
    {
        var query = new QueryExpression(D365BillingAuthority.TimelineJobEntity)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_billingperiodid", "new_contactid",
                "new_jobkey", "new_stage", "new_dueon", "new_status", "new_retrycount", "new_channelid", "new_bindingversion"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, intent.CycleId);
        query.Criteria.AddCondition("new_jobkey", ConditionOperator.Equal, intent.Id.ToString("N"));
        var matches = service.RetrieveMultiple(query);
        int? stage = D365BillingAuthority.StageChoice(intent.Stage);
        if (matches is null || matches.MoreRecords || matches.Entities.Count != 1 || stage is null)
            throw new BillingPersistenceContractException("The durable billing job was not read back uniquely.");

        var row = matches.Entities[0];
        var dueAt = row.GetAttributeValue<DateTime?>("new_dueon");
        var savedContact = row.GetAttributeValue<EntityReference>("new_contactid");
        var savedChannel = row.GetAttributeValue<EntityReference>("new_channelid");
        var savedBindingVersion = row.GetAttributeValue<string>("new_bindingversion");
        if (row is not { LogicalName: D365BillingAuthority.TimelineJobEntity, Id: var jobId } || jobId != intent.Id ||
            row.GetAttributeValue<string>("new_name") != "GS2BillingJob:" + intent.Id.ToString("N") ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenantId } || tenantId != scope.TenantId ||
            row.GetAttributeValue<EntityReference>("new_billingperiodid") is not
                { LogicalName: "new_billingperiod", Id: var cycleId } || cycleId != intent.CycleId ||
            row.GetAttributeValue<string>("new_jobkey") != intent.Id.ToString("N") ||
            row.GetAttributeValue<OptionSetValue>("new_stage")?.Value != stage.Value ||
            dueAt is null || D365BillingAuthority.ToUtc(dueAt.Value) != intent.DueAtUtc ||
            row.GetAttributeValue<OptionSetValue>("new_status")?.Value != 100000000 ||
            row.GetAttributeValue<int?>("new_retrycount") != 0 ||
            (intent.BillingContactId is { } contactId
                ? savedContact is not { LogicalName: "contact", Id: var savedContactId } || savedContactId != contactId ||
                    savedChannel is not { LogicalName: "new_linechannel", Id: var savedChannelId } ||
                    savedChannelId != intent.BillingChannelId || savedBindingVersion != intent.BillingBindingVersion
                : savedContact is not null || savedChannel is not null || savedBindingVersion is not null))
            throw new BillingPersistenceContractException("The durable billing job readback did not match its original intent.");
    }

    /// <summary>只接受三位以內 D1 聯絡人工作及每期恰好一筆 D5／D8／D11／D12 工作。</summary>
    private bool HasCompleteTimelineJobSet()
    {
        if (stagedTimelineJobs.Count is < 5 or > 7)
            return false;

        return stagedTimelineJobs.Count(job => job.Stage == BillingTimelineStage.Day1) is >= 1 and <= 3 &&
            stagedTimelineJobs.Count(job => job.Stage == BillingTimelineStage.Day5) == 1 &&
            stagedTimelineJobs.Count(job => job.Stage == BillingTimelineStage.Day8) == 1 &&
            stagedTimelineJobs.Count(job => job.Stage == BillingTimelineStage.Day11) == 1 &&
            stagedTimelineJobs.Count(job => job.Stage == BillingTimelineStage.Day12) == 1;
    }

    /// <summary>已開帳重送時驗證既有工作集合完整，避免 marker 存在但 F4 工作缺失仍被當成成功。</summary>
    private void VerifyExistingTimelineJobs(BillingCycleSnapshot cycle)
    {
        if (!billingJobShapeValidated)
        {
            D365BillingAuthority.RequirePublishedBillingJobShape(service);
            billingJobShapeValidated = true;
        }

        var query = new QueryExpression(D365BillingAuthority.TimelineJobEntity)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_billingperiodid", "new_contactid",
                "new_jobkey", "new_stage", "new_dueon", "new_status", "new_retrycount", "new_channelid", "new_bindingversion"),
            TopCount = 8
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycle.Id);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count is < 5 or > 7)
            throw new BillingPersistenceContractException("The opened billing period has an incomplete F4 job set.");

        var stageCounts = new int[5];
        foreach (var row in result.Entities)
        {
            int stageIndex = row.GetAttributeValue<OptionSetValue>("new_stage")?.Value switch
            {
                100000000 => 0,
                100000001 => 1,
                100000002 => 2,
                100000003 => 3,
                100000004 => 4,
                _ => -1
            };
            if (row.LogicalName != D365BillingAuthority.TimelineJobEntity || row.Id == Guid.Empty || stageIndex < 0)
                throw ContractGap();

            var stage = stageIndex switch
            {
                0 => BillingTimelineStage.Day1,
                1 => BillingTimelineStage.Day5,
                2 => BillingTimelineStage.Day8,
                3 => BillingTimelineStage.Day11,
                4 => BillingTimelineStage.Day12,
                _ => throw ContractGap()
            };
            var contact = row.GetAttributeValue<EntityReference>("new_contactid");
            Guid? contactId = null;
            if (stage == BillingTimelineStage.Day1)
            {
                if (contact is not { LogicalName: "contact", Id: var id } || id == Guid.Empty)
                    throw ContractGap();
                contactId = id;
            }
            else if (contact is not null)
            {
                throw ContractGap();
            }

            var expectedId = DeterministicGuid.Create("goodshepherd.billing.job", scope.TenantId, cycle.Id,
                (int)stage, contactId ?? Guid.Empty);
            var dueAt = row.GetAttributeValue<DateTime?>("new_dueon");
            if (row.Id != expectedId || row.GetAttributeValue<string>("new_name") !=
                    "GS2BillingJob:" + expectedId.ToString("N") ||
                row.GetAttributeValue<string>("new_jobkey") != expectedId.ToString("N") ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: "account", Id: var tenantId } || tenantId != scope.TenantId ||
                row.GetAttributeValue<EntityReference>("new_billingperiodid") is not
                    { LogicalName: "new_billingperiod", Id: var cycleId } || cycleId != cycle.Id ||
                dueAt is null || D365BillingAuthority.ToUtc(dueAt.Value) !=
                    D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, stage)) ||
                row.GetAttributeValue<OptionSetValue>("new_status")?.Value is not
                    (100000000 or 100000001 or 100000002 or 100000003) ||
                row.GetAttributeValue<int?>("new_retrycount") is not >= 0)
                throw ContractGap();

            stageCounts[stageIndex]++;
        }

        if (stageCounts[0] is < 1 or > 3 || stageCounts.Skip(1).Any(count => count != 1))
            throw new BillingPersistenceContractException("The opened billing period has a duplicate or missing F4 stage.");
    }

    /// <summary>原商戶單必須符合已發布 String(40) 及 F10 查詢使用的有界 ASCII 形式。</summary>
    private static bool IsOrderNumber(string value)
    {
        if (value.Length is < 1 or > 40)
            return false;
        foreach (char character in value)
            if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
                return false;
        return true;
    }

    /// <summary>只將已驗拒絕暫存到本交易原單。已拒絕的重播逐欄比對，禁止覆蓋成功、替換診斷或混入其他交易。</summary>
    private void StageRejection(BillingIncident incident)
    {
        if (paymentAttempt is null || billingPeriod is null || requests.Count != 0 ||
            originalOrder?.Status == BillingPaymentStatus.RejectedForMismatch ||
            paymentAttempt.GetAttributeValue<string>("new_merchantorderno") != incident.OrderNo ||
            string.IsNullOrWhiteSpace(paymentAttempt.RowVersion) || incident.StatusText is null || incident.Code is null)
            throw ContractGap();
        int? outcome = paymentAttempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value;
        if (outcome == RejectedAttemptOutcome)
        {
            VerifyRejection(paymentAttempt, incident);
            return;
        }
        if (outcome is not (100000002 or 100000003))
            throw ContractGap();
        var target = new Entity("new_paymentattempt", paymentAttempt.Id)
        {
            RowVersion = paymentAttempt.RowVersion,
            ["new_outcome"] = new OptionSetValue(RejectedAttemptOutcome),
            ["new_providerstatus"] = incident.StatusText,
            ["new_providercode"] = incident.Code,
            ["new_providermessage"] = incident.Description
        };
        rejectionUpdate = new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        requests.Add(rejectionUpdate);
    }

    /// <summary>讀回與重播共用原付款主鍵及兩個 Lookup 核對。任何錯置都中止本次結果發布，不重送更新。</summary>
    private void VerifyRejection(Entity row, BillingIncident incident)
    {
        if (row.LogicalName != "new_paymentattempt" || row.Id != paymentAttempt!.Id ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != scope.TenantId ||
            row.GetAttributeValue<EntityReference>("new_billingperiodid") is not { LogicalName: "new_billingperiod" } period ||
            period.Id != billingPeriod!.Id || row.GetAttributeValue<string>("new_merchantorderno") != incident.OrderNo ||
            row.GetAttributeValue<OptionSetValue>("new_outcome")?.Value != RejectedAttemptOutcome ||
            row.GetAttributeValue<string>("new_providerstatus") != incident.StatusText ||
            row.GetAttributeValue<string>("new_providercode") != incident.Code ||
            row.GetAttributeValue<string>("new_providermessage") != incident.Description)
            throw ContractGap();
    }

    /// <summary>用本次交易的伺服器範圍重算收據主鍵，防止異教會或異商戶診斷被套用至本單。</summary>
    private Guid IncidentId(BillingIncident incident) =>
        DeterministicGuid.Create("goodshepherd.billing.incident", scope.TenantId, scope.ProviderCode,
            scope.MerchantId, incident.OrderNo, (int)incident.Status, incident.StatusText ?? "", incident.Code ?? "", incident.Description ?? "");

    /// <summary>依 Published 唯一 EventId 冪等保存安全診斷，重播只讀回原列且不覆蓋資料。</summary>
    public void RecordIncident(BillingIncident incident, bool alert)
    {
        if (incident.Id == Guid.Empty || incident.TenantId != scope.TenantId || !IsOrderNumber(incident.OrderNo) ||
            pendingIncident is not null && (pendingIncident.Value != incident || pendingIncidentAlert != alert) ||
            incident.Status is BillingPaymentStatus.Paid || incident.StatusText?.Length > 50 || incident.Code?.Length > 50 ||
            incident.StatusText is not null && !D365BillingAuthority.IsIdentifier(incident.StatusText) ||
            incident.Code is not null && !D365BillingAuthority.IsIdentifier(incident.Code) ||
            incident.Description is not null && !IsSafeIncidentDescription(incident.Description))
            throw ContractGap();
        if (incident.Id != IncidentId(incident))
            throw ContractGap();
        if (pendingIncident is not null)
            return;

        if (incident.Status == BillingPaymentStatus.KnownRejected)
        {
            if (alert)
                throw ContractGap();
            StageRejection(incident);
            pendingIncident = incident;
            return;
        }
        D365BillingAuthority.RequirePublishedIncidentShape(service);
        var existing = D365BillingAuthority.ReadIncident(service, incident.Id);
        if (existing is not null)
        {
            if (!D365BillingAuthority.IncidentMatches(existing, incident, alert))
                throw ContractGap();
        }
        else
        {
            incidentCreateRequest = D365BillingAuthority.CreateIncidentRequest(incident, alert);
            requests.Add(incidentCreateRequest);
        }
        pendingIncident = incident;
        pendingIncidentAlert = alert;
    }

    /// <summary>拒絕多行、過長或連續疑似卡號數字；收據只保存 Core 過濾後的安全說明。</summary>
    private static bool IsSafeIncidentDescription(string value)
    {
        if (value.Length > 256) return false;
        int consecutiveDigits = 0;
        foreach (char character in value)
        {
            if (char.IsControl(character)) return false;
            consecutiveDigits = character is >= '0' and <= '9' ? consecutiveDigits + 1 : 0;
            if (consecutiveDigits >= 12) return false;
        }
        return true;
    }

    /// <summary>
    /// 以正式帳期主鍵讀取唯一帳期，依保存的原月份與 IANA 時區重建 Core 純值，並核對 UserLocal dueon、
    /// 帳期狀態、教會、金額、人數及獨立業務版次。缺列回 null，重複或任何欄位不吻合都拒絕，絕不以目前設定補歷史值。
    /// </summary>
    public BillingCycleSnapshot? FindCycle(Guid cycleId)
    {
        if (cycleId == Guid.Empty)
            throw new ArgumentException("A saved billing cycle is required.", nameof(cycleId));
        if (pendingCycle is { } pending && pending.Id == cycleId)
            return pending;
        return ReadBillingCycle(cycleId);
    }

    /// <summary>
    /// 將首次帳期 Create 暫存至目前 authority 交易。固定主鍵由教會及月份衍生，Active alternate key
    /// 同時以 tenant／period 阻止跨程序重複；Core callback 失敗時 CreateRequest 不送出。
    /// </summary>
    public void CreateCycle(BillingCycleSnapshot cycle)
    {
        if (cycle.Scope != scope || cycle.Id == Guid.Empty || cycle.OrderNo != cycle.Id.ToString("N") ||
            cycle.Input.Due.Amount <= 0 || cycle.Input.BillableContacts < 0 ||
            cycle.Id != BillingCycleService.StableId(scope, cycle.Input.Period) ||
            cycleCreateRequest is not null && pendingCycle != cycle)
            throw ContractGap();
        if (cycleCreateRequest is not null)
            return;

        EnsureBillingCycleShape();
        cycleCreateRequest = D365BillingAuthority.CreateBillingPeriodRequest(cycle);
        requests.Add(cycleCreateRequest);
        pendingCycle = cycle;
    }

    /// <summary>以 fresh Published 欄位與 Active key 讀回一個帳期，將日期與時間還原為首次保存的原輸入。</summary>
    private BillingCycleSnapshot? ReadBillingCycle(Guid cycleId) => ReadBillingCycle(cycleId, out _);

    /// <summary>保留同次讀取的來源列供 D5 驗證開帳旗標與 CAS，避免二次讀取混入另一世代。</summary>
    private BillingCycleSnapshot? ReadBillingCycle(Guid cycleId, out Entity? source)
    {
        source = null;
        EnsureBillingCycleShape();
        var query = new QueryExpression("new_billingperiod")
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_periodkey", "new_plancode", "new_membercount",
                "new_amount", "new_currency", "new_dueon", "new_timezoneid", "new_periodstatus",
                "new_businessversion", "new_timelineopened", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycleId);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count == 0)
            return null;
        if (rows.Count != 1 || rows[0] is not { LogicalName: "new_billingperiod", Id: var rowId } || rowId != cycleId)
            throw ContractGap();

        var row = rows[0];
        var tenant = row.GetAttributeValue<EntityReference>("new_tenantid");
        string? name = row.GetAttributeValue<string>("new_name");
        string? periodKey = row.GetAttributeValue<string>("new_periodkey");
        string? planCode = row.GetAttributeValue<string>("new_plancode");
        int? memberCountValue = row.GetAttributeValue<int?>("new_membercount");
        int? amountValue = row.GetAttributeValue<int?>("new_amount");
        string? currency = row.GetAttributeValue<string>("new_currency");
        string? timeZoneId = row.GetAttributeValue<string>("new_timezoneid");
        DateTime? dueOnValue = row.GetAttributeValue<DateTime?>("new_dueon");
        long? businessVersion = D365BillingAuthority.TryReadD19(row.GetAttributeValue<string>("new_businessversion"), out long parsedBusinessVersion)
            ? parsedBusinessVersion : null;
        bool? timelineOpened = row.GetAttributeValue<bool?>("new_timelineopened");
        int? periodStatus = row.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value;
        DateTime periodStart = default;
        DateTime dueOn = dueOnValue.GetValueOrDefault();
        int memberCount = memberCountValue ?? -1;
        int amount = amountValue ?? -1;
        bool validPeriodKey = periodKey is { Length: 7 } && DateTime.TryParseExact(periodKey + "-01",
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out periodStart);

        if (tenant is not { LogicalName: "account", Id: var tenantId } || tenantId != scope.TenantId ||
            name != cycleId.ToString("N") || !validPeriodKey || planCode is not { Length: > 0 and <= 32 } ||
            !D365BillingAuthority.IsIdentifier(planCode) || memberCount < 0 || amount <= 0 || currency is not { Length: 3 } ||
            timeZoneId is not { Length: > 0 and <= 80 } || dueOnValue is null ||
            businessVersion is not > 0 || timelineOpened is null || periodStatus is not
                (100000000 or 100000001 or 100000002 or 100000003 or 100000004 or 100000005))
            throw ContractGap();

        var input = new BillingCycleInput(new BillingMonth(periodStart.Year, periodStart.Month), planCode,
            memberCount, CreateMoney(amount, currency), timeZoneId);
        if (BillingCycleService.StableId(scope, input.Period) != cycleId)
            throw ContractGap();
        var cycle = new BillingCycleSnapshot(cycleId, scope, input, cycleId.ToString("N"));
        if (D365BillingAuthority.ToUtc(dueOn) !=
            new DateTimeOffset(D365BillingAuthority.BillingCycleDueAt(cycle)))
            throw ContractGap();
        source = row;
        return cycle;
    }

    /// <summary>
    /// 每個 authority transaction 最多查一次帳期 Published metadata，通過後只在本交易生命週期內重用結果；
    /// 此布林不跨請求、scope、SDK lease 或 D365 schema 變更保留。
    /// </summary>
    private void EnsureBillingCycleShape()
    {
        if (billingCycleShapeValidated)
            return;
        D365BillingAuthority.RequirePublishedBillingCycleShape(service);
        billingCycleShapeValidated = true;
    }

    /// <summary>已保存幣別若不在 Core 白名單內代表資料列損壞，不把低階解析例外帶到 API。</summary>
    private static SpeechMessage.Localization.Money CreateMoney(int amount, string currency)
    {
        try
        {
            return new SpeechMessage.Localization.Money(amount, currency);
        }
        catch (ArgumentException)
        {
            throw ContractGap();
        }
    }

    /// <summary>
    /// 先核對 fresh Published metadata，再讀取當次教會已啟用的帳務聯絡人，最多三位；每一列都要重新驗證 Contact 主鍵、
    /// account 歸屬與啟用狀態。Active key 欄序漂移或 metadata 未就緒時，在 RetrieveMultiple 前拒絕。此投影只供已授權的呼叫者或 F4/F5 後續權威使用，
    /// 不會自行授予本人帳單讀取權，也不在呼叫間快取 Contact 資料。
    /// </summary>
    public IReadOnlyList<BillingContact> ReadBillingContacts()
    {
        if (settlementOnly)
            throw ContractGap();
        RequirePublishedBillingContactShape(service);
        var channelSnapshot = channelAuthority?.ReadCurrentSnapshot(service, Scope.TenantId, CancellationToken.None);
        var query = new QueryExpression("new_billingcontact")
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_rank", "statecode"),
            TopCount = 4
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, Scope.TenantId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("new_rank", OrderType.Ascending);

        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > 3)
            throw new InvalidOperationException("The billing contact set exceeds its supported limit.");

        var contacts = new List<BillingContact>(rows.Count);
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (row.LogicalName != "new_billingcontact" || row.Id == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: "account" } tenant || tenant.Id != Scope.TenantId ||
                row.GetAttributeValue<EntityReference>("new_contactid") is not
                    { LogicalName: "contact" } contact || contact.Id == Guid.Empty || !seen.Add(contact.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("The billing contact projection is inconsistent.");

            var contactRow = service.Retrieve("contact", contact.Id,
                new ColumnSet("parentcustomerid", "statecode", "fullname", "versionnumber"));
            if (contactRow is not { LogicalName: "contact", Id: var contactId } || contactId != contact.Id ||
                contactRow.GetAttributeValue<EntityReference>("parentcustomerid") is not
                    { LogicalName: "account" } parent || parent.Id != Scope.TenantId ||
                contactRow.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                contactRow.GetAttributeValue<string>("fullname") is not { Length: > 0 and <= 200 } displayName)
                throw new InvalidOperationException("A billing contact is outside the active tenant.");

            Guid? channelId = null;
            string? bindingVersion = null;
            if (channelSnapshot is { } frozenChannel && contactRow.RowVersion is { Length: > 0 and <= 20 } contactVersion)
            {
                var combinedVersion = frozenChannel.AccountRowVersion + ":" + contactVersion;
                if (combinedVersion.Length > 64)
                    throw new BillingPersistenceContractException("The D1 Channel binding version is too long.");
                channelId = frozenChannel.Channel.Id;
                bindingVersion = combinedVersion;
            }

            contacts.Add(new BillingContact(Scope.TenantId, contact.Id, IsBillingContact: true, IsActive: true)
            {
                DisplayName = displayName,
                ChannelId = channelId,
                BindingVersion = bindingVersion
            });
        }

        return contacts.AsReadOnly();
    }

    /// <summary>
    /// 每次讀取前以 Published metadata 核對正式帳務聯絡人主鍵、欄型、必要 Lookup、Owner／Audit、
    /// 樂觀並行及新鮮讀回的 Active key 欄序；schema 漂移時不得送出資料列查詢。
    /// </summary>
    internal static void RequirePublishedBillingContactShape(IOrganizationService service)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = "new_billingcontact",
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != "new_billingcontact" ||
            metadata.PrimaryIdAttribute != "new_billingcontactid" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true ||
            !HasRequiredLookup(metadata, "new_tenantid", "account") ||
            !HasRequiredLookup(metadata, "new_contactid", "contact") ||
            !HasInteger(metadata, "new_rank") || !HasState(metadata, "statecode") ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_billingcontact") != 1 ||
            metadata.Keys?.SingleOrDefault(key => key.LogicalName == "new_ak_billingcontact") is not
                { EntityKeyIndexStatus: EntityKeyIndexStatus.Active,
                    KeyAttributes: ["new_contactid", "new_tenantid"] })
            throw new BillingPersistenceContractException(
                "The published billing-contact readback contract is incomplete.");
    }

    /// <summary>只接受單一目標、正式必填的教會或 Contact Lookup 欄位。</summary>
    private static bool HasRequiredLookup(EntityMetadata entity, string name, string target) =>
        entity.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets, RequiredLevel: { Value: var level } } &&
        targets[0] == target && level == AttributeRequiredLevel.ApplicationRequired;

    /// <summary>確認排序欄位為整數，不接受同名但型別不同的欄位。</summary>
    private static bool HasInteger(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<IntegerAttributeMetadata>().Count(attribute => attribute.LogicalName == name) == 1;

    /// <summary>確認列啟用狀態使用平台 State 欄位，避免以自訂選項誤判啟用狀態。</summary>
    private static bool HasState(EntityMetadata entity, string name) =>
        entity.Attributes?.OfType<StateAttributeMetadata>().Count(attribute => attribute.LogicalName == name) == 1;

    /// <summary>
    /// 在同一交易候選中取得唯一 D1 開帳權。首次建立時將 marker 寫入原 Create，既有帳期則以原 RowVersion CAS；
    /// 呼叫端必須在同一交易補齊五個階段工作，否則 Commit 會拒絕送出 marker。
    /// </summary>
    public bool TryMarkTimelineOpened(Guid cycleId)
    {
        if (cycleId == Guid.Empty || timelineCycleId != Guid.Empty || pendingPaidEvent is not null ||
            pendingPaidOrder is not null)
            throw ContractGap();
        EnsureBillingCycleShape();

        if (cycleCreateRequest is not null)
        {
            if (pendingCycle is not { } created || created.Id != cycleId ||
                cycleCreateRequest.Target.GetAttributeValue<bool?>("new_timelineopened") is not false)
                throw ContractGap();

            cycleCreateRequest.Target["new_timelineopened"] = true;
            timelineCycle = created;
            timelineCycleId = cycleId;
            timelineMarkerStaged = true;
            return true;
        }

        var currentCycle = FindCycle(cycleId);
        if (currentCycle is not { } cycle)
            return false;
        var row = service.Retrieve("new_billingperiod", cycleId,
            new ColumnSet("new_tenantid", "new_timelineopened"));
        if (row is not { LogicalName: "new_billingperiod", Id: var rowId } || rowId != cycleId ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var tenantId } || tenantId != scope.TenantId ||
            row.GetAttributeValue<bool?>("new_timelineopened") is not bool opened ||
            string.IsNullOrWhiteSpace(row.RowVersion))
            throw ContractGap();
        if (opened)
        {
            VerifyExistingTimelineJobs(cycle);
            return false;
        }

        var target = new Entity("new_billingperiod", cycleId) { RowVersion = row.RowVersion };
        target["new_timelineopened"] = true;
        timelineMarkerUpdate = new UpdateRequest { Target = target };
        timelineMarkerUpdate.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
        requests.Add(timelineMarkerUpdate);
        timelineCycle = cycle;
        timelineCycleId = cycleId;
        timelineMarkerStaged = true;
        return true;
    }

    /// <summary>
    /// 將 D1／D5／D8／D11／D12 的耐久工作寫入同一帳期交易。唯一鍵以原帳期及 deterministic JobKey 組成，
    /// D1 工作固定攜帶原帳務聯絡人 Lookup；本類僅產生 Pending 工作，不自行派送、重試或觸發 F5。
    /// </summary>
    public void StageJob(BillingJobIntent intent)
    {
        if (!timelineMarkerStaged || timelineCycle is not { } cycle || timelineCycleId != intent.CycleId ||
            intent.Scope != scope || intent.Id == Guid.Empty || intent.DueAtUtc.Offset != TimeSpan.Zero ||
            intent.DueAtUtc == default || stagedTimelineJobs.Count >= 7 ||
            intent.Id != DeterministicGuid.Create("goodshepherd.billing.job", scope.TenantId, cycle.Id,
                (int)intent.Stage, intent.BillingContactId ?? Guid.Empty) ||
            intent.DueAtUtc != D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, intent.Stage)))
            throw ContractGap();

        if (stagedTimelineJobs.Any(job => job.Id == intent.Id))
            throw ContractGap();

        if (intent.Stage == BillingTimelineStage.Day1)
        {
            if (intent.BillingContactId is not { } contactId || contactId == Guid.Empty)
                throw ContractGap();
        }
        else if (intent.BillingContactId is not null)
        {
            throw ContractGap();
        }

        if (!billingJobShapeValidated)
        {
            D365BillingAuthority.RequirePublishedBillingJobShape(service);
            billingJobShapeValidated = true;
        }
        requests.Add(D365BillingAuthority.CreateBillingJobRequest(intent));
        stagedTimelineJobs.Add(intent);
    }

    /// <summary>
    /// D5 建立唯一首次意圖，D8／D11 在原付款列保存已驗拒絕與下一序，均與帳期版次同交易。REGULAR 的 D12 截止時間由原帳期時區推導，
    /// 傳輸尚未開始，禁止填造銀行時間或直接扣款。任一唯一鍵或列版本衝突使整筆回滾。
    /// </summary>
    public void StageAttempt(BillingAttemptIntent intent)
    {
        if (scheduledCycle is not { } cycle || stagedOrder is not { } order || billingPeriod is null ||
            (rejectionUpdate is null ? requests.Count != 0 : requests.Count != 1 || requests[0] != rejectionUpdate) ||
            intent.Scope != scope || intent.BillId != cycle.Id || intent.OrderNo != cycle.OrderNo ||
            intent.Mode != "REGULAR" || intent.Sequence != order.Attempts || intent.ExpiresAtUtc.Offset != TimeSpan.Zero ||
            intent.ExpiresAtUtc != D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day12)) ||
            intent.Id != DeterministicGuid.Create("goodshepherd.billing.attempt", scope.TenantId, cycle.Id, intent.Sequence))
            throw ContractGap();
        var target = new Entity("new_billingperiod", cycle.Id)
        {
            RowVersion = billingPeriod.RowVersion,
            ["new_businessversion"] = D365BillingAuthority.FormatD19(order.Version),
            ["new_periodstatus"] = new OptionSetValue(100000001)
        };
        var update = new UpdateRequest { Target = target };
        update.Parameters["ConcurrencyBehavior"] = ConcurrencyBehavior.IfRowVersionMatches;
        if (intent.Sequence > 1)
        {
            var previous = paymentAttempt ?? throw ContractGap();
            var incident = pendingIncident ?? throw ContractGap();
            var started = D365BillingAuthority.ToUtc(previous.GetAttributeValue<DateTime>("new_attemptedon"));
            var closed = D365BillingAuthority.ToUtc(previous.GetAttributeValue<DateTime>("new_transportclosedon"));
            if (proofs.Length > 0 && started < proofs[^1].Closed)
                throw ContractGap();
            var proof = new RetryProof(intent.Id, order.LastAttemptDay, started, closed,
                incident.StatusText!, incident.Code!, incident.Description);
            retryHistory = JsonSerializer.Serialize(proofs.Append(proof).ToArray());
            if (retryHistory.Length > 4000)
                throw ContractGap();
            var next = new Entity("new_paymentattempt", previous.Id)
            {
                RowVersion = previous.RowVersion,
                ["new_attemptno"] = intent.Sequence,
                ["new_retryhistory"] = retryHistory,
                ["new_outcome"] = new OptionSetValue(100000002),
                ["new_transportstate"] = new OptionSetValue(100000000),
                ["new_attemptedon"] = null,
                ["new_transportclosedon"] = null,
                ["new_providerstatus"] = null,
                ["new_providercode"] = null,
                ["new_providermessage"] = null
            };
            retryUpdate = new UpdateRequest { Target = next, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
            if (rejectionUpdate is not null)
                requests.Remove(rejectionUpdate);
            requests.Add(update);
            requests.Add(retryUpdate);
            return;
        }
        attemptCreate = new CreateRequest
        {
            Target = new Entity("new_paymentattempt", intent.Id)
            {
                ["new_name"] = cycle.OrderNo,
                ["new_tenantid"] = new EntityReference("account", scope.TenantId),
                ["new_billingperiodid"] = new EntityReference("new_billingperiod", cycle.Id),
                ["new_merchantorderno"] = cycle.OrderNo,
                ["new_attemptno"] = 1,
                ["new_outcome"] = new OptionSetValue(100000002),
                ["new_transportstate"] = new OptionSetValue(100000000)
            }
        };
        requests.Add(update);
        requests.Add(attemptCreate);
    }

    /// <summary>
    /// 僅採信這次交易已按唯一原單核對的同教會與帳期。傳輸開始、結束及目前時間須依序成立，
    /// 不可把未知傳輸或其他序號的已結束旗標當成允許續作的證據。銀行結果由呼叫端另驗。
    /// </summary>
    public bool IsAttemptTransportClosed(Guid billId, int sequence)
    {
        return paymentAttempt is not null && billingPeriod?.Id == billId && sequence is >= 1 and <= 3 &&
            paymentAttempt.GetAttributeValue<int?>("new_attemptno") == sequence &&
            HasClosedTransport(paymentAttempt, DateTimeOffset.UtcNow);
    }

    /// <summary>同一筆已驗歸屬的嘗試須有明確結束旗標及有序的傳輸時間，補繳及排程共用同一條件。</summary>
    internal static bool HasClosedTransport(Entity paymentAttempt, DateTimeOffset now)
    {
        if (paymentAttempt.GetAttributeValue<OptionSetValue>("new_transportstate")?.Value != 100000002 ||
            paymentAttempt.GetAttributeValue<DateTime?>("new_attemptedon") is not { } started ||
            paymentAttempt.GetAttributeValue<DateTime?>("new_transportclosedon") is not { } closed)
            return false;
        var end = D365BillingAuthority.ToUtc(closed);
        return D365BillingAuthority.ToUtc(started) <= end && end <= now;
    }

    /// <summary>只接受有當次已驗拒絕、同序傳輸確已結束、已開帳的原案。欠費與帳戶更新須一起提交。</summary>
    public void MarkUnpaidPeriod(BillingMonth period, Guid billId)
    {
        if (delinquencyAccount is null || unpaidMonth.HasValue || pendingPaidOrder.HasValue ||
            scheduledCycle is not { } cycle || cycle.Input.Period != period || cycle.Id != billId ||
            originalOrder is not { } order || pendingIncident?.Status != BillingPaymentStatus.KnownRejected ||
            billingPeriod?.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value != 100000001 ||
            !IsAttemptTransportClosed(billId, order.Attempts))
            throw ContractGap();
        unpaidMonth = period;
        var target = new Entity("new_billingperiod", billId)
        {
            RowVersion = billingPeriod.RowVersion,
            ["new_periodstatus"] = new OptionSetValue(100000003),
            ["new_businessversion"] = D365BillingAuthority.FormatD19(checked(order.Version + 1))
        };
        requests.Add(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
    }

    /// <summary>限同教會查一筆欠費或暫停帳期。當次交易已入帳者從查詢排除，其他月份仍阻止解除暫停。</summary>
    public bool HasUnpaidDelinquency(BillingMonth? period = null)
    {
        if (delinquencyAccount is null)
            throw ContractGap();
        if (unpaidMonth.HasValue && (period is null || unpaidMonth == period))
            return true;
        EnsureBillingCycleShape();
        var query = new QueryExpression("new_billingperiod")
        {
            TopCount = 1,
            ColumnSet = new ColumnSet("new_tenantid", "new_periodkey", "new_periodstatus")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        query.Criteria.AddCondition("new_periodstatus", ConditionOperator.In, 100000003, 100000004);
        if (period is { } month)
            query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, BillingCycleService.StableId(scope, month));
        if (pendingPaidOrder is { } paid)
            query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.NotEqual, paid.BillId);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count == 0)
            return false;
        if (rows.Count != 1 || rows[0] is not { LogicalName: "new_billingperiod" } row ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != scope.TenantId || row.Id == pendingPaidOrder?.BillId ||
            row.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value is not (100000003 or 100000004))
            throw ContractGap();
        var saved = ParsePeriod(row.GetAttributeValue<string>("new_periodkey"));
        if (period.HasValue && saved != period || row.Id != BillingCycleService.StableId(scope, saved))
            throw ContractGap();
        return true;
    }

    /// <summary>只接受固定七字元的公曆月份，避免不完整或地區格式值錯認為未曾欠費。</summary>
    private static BillingMonth ParsePeriod(string? text)
    {
        if (text is not { Length: 7 } || !DateTime.TryParseExact(text + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date.Year is < 2000 or > 9998)
            throw ContractGap();
        return new BillingMonth(date.Year, date.Month);
    }

    /// <summary>只在本次租約與交易內留存帳戶版次。三欄全空才代表尚無 D12 歷程，部分缺漏一律拒絕。</summary>
    public BillingDelinquencyState ReadDelinquency()
    {
        if (delinquency is { } current)
            return current;
        D365BillingAuthority.RequireDelinquencyShape(service);
        var account = service.Retrieve("account", scope.TenantId, new ColumnSet("new_product", "new_istenant",
            "new_istesttenant", "statecode", "new_lifecyclestatus", "new_lastdelinquencyperiod",
            "new_consecutivedelinquency", "new_delinquencyversion", "versionnumber"));
        if (account.LogicalName != "account" || account.Id != scope.TenantId || string.IsNullOrWhiteSpace(account.RowVersion) ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw ContractGap();
        var status = account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value switch
        {
            100000002 or 100000003 => BillingAccessStatus.Active,
            100000007 => BillingAccessStatus.Delinquent,
            100000008 => BillingAccessStatus.Suspended,
            _ => throw ContractGap()
        };
        var key = account.GetAttributeValue<string>("new_lastdelinquencyperiod");
        var count = account.GetAttributeValue<int?>("new_consecutivedelinquency");
        var version = account.GetAttributeValue<string>("new_delinquencyversion");
        if (key is null && count is null && version is null && status == BillingAccessStatus.Active)
            delinquency = new BillingDelinquencyState(null, 0, 0, status);
        else
        {
            if (count is not (>= 0 and <= 2) || status == BillingAccessStatus.Active && count != 0 ||
                !D365BillingAuthority.TryReadD19(version, out var generation))
                throw ContractGap();
            delinquency = new BillingDelinquencyState(ParsePeriod(key), count.Value, generation, status);
        }
        delinquencyAccount = account;
        return delinquency.Value;
    }

    /// <summary>
    /// 同一筆帳戶 CAS 序列化不同月份的欠費與清償。補繳及當月 D12 同時發生時只更新一次，
    /// 後續判斷沿用本交易暫存世代。試用中的教會不能經欠費流程升格為正式啟用。
    /// </summary>
    public void SaveDelinquency(BillingDelinquencyState state)
    {
        if (delinquency is not { } current || delinquencyAccount is null || state.LastReviewed is not { } month ||
            state.Version != checked(current.Version + 1) || state.ConsecutiveUnpaid is < 0 or > 2 ||
            originalOrder is not { } original || unpaidMonth.HasValue && month != unpaidMonth ||
            !unpaidMonth.HasValue && (pendingPaidOrder ?? original).Status != BillingPaymentStatus.Paid ||
            current.LastReviewed is { } last && (month.Year, month.Month).CompareTo((last.Year, last.Month)) < 0)
            throw ContractGap();
        if (state.Status == BillingAccessStatus.Delinquent && (current.Status == BillingAccessStatus.Suspended ||
                state.ConsecutiveUnpaid == 2) ||
            state.Status == BillingAccessStatus.Active && (state.ConsecutiveUnpaid != 0 || HasUnpaidDelinquency()))
            throw ContractGap();
        var lifecycle = state.Status switch
        {
            BillingAccessStatus.Active => 100000003,
            BillingAccessStatus.Delinquent => 100000007,
            BillingAccessStatus.Suspended when current.Status == BillingAccessStatus.Suspended ||
                state.ConsecutiveUnpaid == 2 => 100000008,
            _ => throw ContractGap()
        };
        if (delinquencyAccount.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == 100000002)
            throw ContractGap();
        var target = new Entity("account", scope.TenantId)
        {
            RowVersion = delinquencyAccount.RowVersion,
            ["new_lifecyclestatus"] = new OptionSetValue(lifecycle),
            ["new_lastdelinquencyperiod"] = FormattableString.Invariant($"{month.Year:D4}-{month.Month:D2}"),
            ["new_consecutivedelinquency"] = state.ConsecutiveUnpaid,
            ["new_delinquencyversion"] = D365BillingAuthority.FormatD19(state.Version)
        };
        accountUpdate = new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        savedState = state;
        delinquency = state;
    }

    /// <summary>產生不含資料列、商戶或教會識別的固定診斷例外。</summary>
    private static BillingPersistenceContractException ContractGap() =>
        new("The published G4-1 persistence contract is incomplete.");
}

/// <summary>
/// 沿用伺服器核定商店與權威原單。D365 租約在 F10 查詢前釋放，限時只讀一次，
/// 不保留跨請求教會、商戶單或回應。查詢服務的錯誤碼不能證明原交易遭拒。
/// </summary>
internal sealed class D365BillingOrderQuery(IBillingAuthority? authority = null,
    IPaymentMerchantOrderQueryGateway? gateway = null, IConfiguration? configuration = null) : IBillingOrderQuery
{
    /// <summary>只有已驗簽且關聯相符的 1C400 可送入帳比對。幣別證據缺漏時保留未知，取消亦不轉為扣款拒絕。</summary>
    public async Task<BillingProviderEvidence> QueryOriginalAsync(BillingTenantScope scope, string orderNo,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var unknown = new BillingProviderEvidence(orderNo, BillingProviderOutcome.Unknown, false, false,
            null, null, null, null, null);
        if (gateway is null || authority is null || configuration is null ||
            !Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.TenantId == Guid.Empty || scope.ProviderCode != "Sinopac" ||
            configuration["Payment:Profiles:JesusTest:Provider"] != scope.ProviderCode ||
            configuration["Payment:Profiles:JesusTest:Environment"] != "Sandbox" ||
            string.IsNullOrWhiteSpace(scope.MerchantId) ||
            configuration["Payment:Profiles:JesusTest:Credentials:ShopNo"] != scope.MerchantId ||
            !Uri.TryCreate(configuration["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"], UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || !endpoint.IsDefaultPort || endpoint.UserInfo.Length != 0 ||
            endpoint.DnsSafeHost != "sandbox.sinopac.com")
            return unknown;

        var original = await authority.ExecuteSettlementAsync(scope, transaction =>
        {
            if (transaction.Scope != scope)
                throw new BillingPersistenceContractException("Billing query scope mismatch.");
            return transaction.FindOrder(orderNo);
        }, cancellationToken).ConfigureAwait(false);
        if (original is not { } order || order.Scope != scope || order.BillId == Guid.Empty ||
            order.OrderNo != orderNo || order.Status == BillingPaymentStatus.Paid ||
            order.Due.Currency != "TWD" || order.Due.Amount <= 0)
            return unknown;

        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await gateway.QueryByMerchantOrderAsync(
            new PaymentMerchantOrderQueryRequest("JesusTest", orderNo, "C", order.Due), deadline.Token).ConfigureAwait(false);
        deadline.Token.ThrowIfCancellationRequested();
        if (!result.Verified || result.Error is not { HasError: false })
            return unknown;
        var outcome = result.ProviderStatus == "1C400" && result.VerifiedCurrency is not null
            ? BillingProviderOutcome.Paid : BillingProviderOutcome.Unknown;
        return new BillingProviderEvidence(orderNo, outcome, true, true, order.Due.Amount,
            result.VerifiedCurrency, result.ProviderStatus, result.Diagnostics?.ProviderCode, result.Diagnostics?.ProviderMessage);
    }
}

/// <summary>以原 D1 工作的 F4 claim owner、教會 Channel 與 Contact RowVersion 重驗唯一收件人。</summary>
internal sealed class D365BillingD1RecipientAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
    D365BillingAuthority billing, MenuJobChannelAuthority? channels, TimeProvider clock) : IBillingD1RecipientAuthority
{
    private const string BillingContactEntity = "new_billingcontact";
    private const int Processing = D365BillingAuthority.TimelineJobProcessing;
    private static readonly TimeSpan MaximumAuthorization = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 只在固定 goodshepherd20 組織持一個短租約，核對原 F4 owner、D1、教會、帳期、帳務聯絡人、Channel 與綁定世代。
    /// 首次排程時已把原 Channel GUID 和 account／Contact RowVersion 組合版次存入同一 D1 工作；任何重綁或換 Channel 都拒絕。
    /// 本方法只在釋放 SDK lease 後呼叫一次 F5 delegate，授權有效期最多一分鐘且不超過 F4 lease expiry，無網路呼叫持鎖。
    /// </summary>
    public Task<BillingD1DeliveryOutcome> WithCurrentRecipientAsync(JobScope scope, BillingJobIntent intent,
        Guid leaseOwner,
        Func<BillingD1RecipientProof, CancellationToken, Task<BillingD1DeliveryOutcome>> deliver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deliver);
        cancellationToken.ThrowIfCancellationRequested();
        if (channels is null || deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.Product != deployment.Product || scope.OrganizationId != deployment.OrganizationId ||
            scope.TenantId != intent.Scope.TenantId || scope.TenantId == Guid.Empty || leaseOwner == Guid.Empty ||
            intent.Stage != BillingTimelineStage.Day1 || intent.Id == Guid.Empty || intent.CycleId == Guid.Empty ||
            intent.BillingContactId is not { } contactId || contactId == Guid.Empty ||
            intent.BillingChannelId is not { } expectedChannel || expectedChannel == Guid.Empty ||
            intent.BillingBindingVersion is not { Length: > 0 and <= 64 })
            return Task.FromResult(BillingD1DeliveryOutcome.Unavailable);

        var now = clock.GetUtcNow();
        if (now.Offset != TimeSpan.Zero || now < intent.DueAtUtc)
            return Task.FromResult(BillingD1DeliveryOutcome.NotDue);

        BillingD1RecipientProof? proof = GoodShepherd2SchedulingCrmLease.Execute(manager,
            deployment.OrganizationId, service => ReadProof(service, scope, intent, leaseOwner, contactId, expectedChannel, now,
                cancellationToken), cancellationToken);
        if (proof is null)
            return Task.FromResult(BillingD1DeliveryOutcome.NotAuthorized);

        cancellationToken.ThrowIfCancellationRequested();
        return deliver(proof, cancellationToken);
    }

    /// <summary>所有資料列都留在同一租約，回傳物只有已驗證的純值 proof，沒有 SDK Entity 或 Contact 欄位。</summary>
    private BillingD1RecipientProof? ReadProof(IOrganizationService service, JobScope scope, BillingJobIntent intent,
        Guid leaseOwner, Guid contactId, Guid expectedChannel, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return null;
        D365BillingAuthority.RequirePublishedTenantShape(service);
        D365BillingAuthority.RequirePublishedBillingJobShape(service);
        D365BillingTransaction.RequirePublishedBillingContactShape(service);
        D365BillingAuthority.RequirePublishedBillingPeriodShape(service);
        D365BillingAuthority.VerifyTenant(service, tenantId);

        var currentChannel = channels!.ReadCurrentSnapshot(service, tenantId, ct);
        if (currentChannel is not { } channel || channel.Channel.Id != expectedChannel)
            return null;

        var assignmentQuery = new QueryExpression(BillingContactEntity)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "statecode"),
            TopCount = 2
        };
        assignmentQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        assignmentQuery.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        assignmentQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var assignments = service.RetrieveMultiple(assignmentQuery);
        if (assignments is not { MoreRecords: false } || assignments.Entities.Count != 1 ||
            assignments.Entities[0] is not { LogicalName: BillingContactEntity, Id: var assignmentId } assignment || assignmentId == Guid.Empty ||
            assignment.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var assignedTenant } ||
            assignedTenant != tenantId ||
            assignment.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var assignedContact } ||
            assignedContact != contactId)
            return null;

        var switchCandidate = MenuJobMemberRoster.ReadSwitchCandidate(service, tenantId, channel.Channel.Id,
            contactId, allowUnbound: false, ct);
        if (switchCandidate is not { Member.Enabled: true } member)
            return null;

        var contactRow = service.Retrieve("contact", contactId,
            new ColumnSet("parentcustomerid", "statecode", "new_lineid", "versionnumber"));
        if (contactRow is not { LogicalName: "contact", Id: var actualContact } || actualContact != contactId ||
            contactRow.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var parent } ||
            parent != tenantId || contactRow.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            contactRow.GetAttributeValue<string>("new_lineid") != member.Member.UserId ||
            contactRow.RowVersion is not { Length: > 0 and <= 20 } contactVersion)
            return null;

        var bindingVersion = channel.AccountRowVersion + ":" + contactVersion;
        if (bindingVersion.Length > 64 || bindingVersion != intent.BillingBindingVersion)
            return null;

        var period = service.Retrieve("new_billingperiod", intent.CycleId,
            new ColumnSet("new_tenantid", "new_periodkey"));
        if (period is not { LogicalName: "new_billingperiod", Id: var actualPeriod } || actualPeriod != intent.CycleId ||
            period.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var periodTenant } ||
            periodTenant != tenantId || !TryReadPeriod(period.GetAttributeValue<string>("new_periodkey"), out var billingMonth))
            return null;

        var job = service.Retrieve(D365BillingAuthority.TimelineJobEntity, intent.Id,
            new ColumnSet("new_name", "new_tenantid", "new_billingperiodid", "new_contactid", "new_jobkey", "new_stage",
                "new_dueon", "new_status", "new_retrycount", "new_claimoperationid", "new_leaseexpireson",
                "new_channelid", "new_bindingversion"));
        var expiresOn = job.GetAttributeValue<DateTime?>("new_leaseexpireson");
        if (job is not { LogicalName: D365BillingAuthority.TimelineJobEntity, Id: var jobId } || jobId != intent.Id ||
            job.GetAttributeValue<string>("new_name") != "GS2BillingJob:" + intent.Id.ToString("N") ||
            job.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var jobTenant } ||
            jobTenant != tenantId ||
            job.GetAttributeValue<EntityReference>("new_billingperiodid") is not { LogicalName: "new_billingperiod", Id: var jobPeriod } ||
            jobPeriod != intent.CycleId ||
            job.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var jobContact } ||
            jobContact != contactId || job.GetAttributeValue<string>("new_jobkey") != intent.Id.ToString("N") ||
            job.GetAttributeValue<OptionSetValue>("new_stage")?.Value != 100000000 ||
            job.GetAttributeValue<DateTime?>("new_dueon") is not { } dueAt || D365BillingAuthority.ToUtc(dueAt) != intent.DueAtUtc ||
            job.GetAttributeValue<OptionSetValue>("new_status")?.Value != Processing ||
            job.GetAttributeValue<string>("new_claimoperationid") != leaseOwner.ToString("D") ||
            expiresOn is not { } leaseEnd || D365BillingAuthority.ToUtc(leaseEnd) <= now ||
            D365BillingAuthority.ToUtc(leaseEnd) - now > TimeSpan.FromMinutes(15) ||
            job.GetAttributeValue<EntityReference>("new_channelid") is not { LogicalName: "new_linechannel", Id: var jobChannel } ||
            jobChannel != channel.Channel.Id || job.GetAttributeValue<string>("new_bindingversion") != bindingVersion)
            return null;

        var authorizedUntil = Min(D365BillingAuthority.ToUtc(leaseEnd), now.Add(MaximumAuthorization));
        var billingScope = billing.CreateScope(tenantId);
        var bill = new BillingD1BillReference(intent.CycleId, billingScope, billingMonth);
        var contact = new BillingContact(tenantId, contactId, IsBillingContact: true, IsActive: true,
            channel.Channel.Id, bindingVersion);
        return new BillingD1RecipientProof(scope.OrganizationId, intent, bill, contact, channel.Channel.MessagingKey,
            member.Member.UserId, true, channel.Channel.MessagingKey, bindingVersion, bindingVersion, authorizedUntil);
    }

    /// <summary>將正式 YYYY-MM 帳期字串解析為純月份，其他外形不會推測。</summary>
    private static bool TryReadPeriod(string? value, out BillingMonth period)
    {
        period = default;
        if (value is not { Length: 7 } || value[4] != '-' ||
            !int.TryParse(value.AsSpan(0, 4), out int year) || !int.TryParse(value.AsSpan(5, 2), out int month))
            return false;
        try
        {
            _ = new DateTime(year, month, 1);
            period = new BillingMonth(year, month);
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>取 UTC 到期與一分鐘 grant 的較早值，確保 F5 外送永遠在原 F4 lease 期限內授權。</summary>
    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second) => first <= second ? first : second;
}

/// <summary>本人帳單讀取只在 F8、Published 欄位與本人教會指派吻合時發布；原單查詢仍需已驗證的銀行權威。</summary>
internal sealed partial class D365BillingReadStore : IBillingReadStore
{
    /// <summary>讀取本人教會最新已保存帳期；不建立帳期、不推定付款成功，也不替代銀行原單查詢。</summary>
    public Task<BillingReadModel?> ReadMineAsync(Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        return ReadCurrentAsync(actor, billId: null, ct);
    }

    /// <summary>不能在原帳單資料形狀未驗證時將同一 bill ID 誤當查無原單。</summary>
    public Task<BillingReadModel?> ReconcileOriginalAsync(Actor actor, Guid billId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        if (billId == Guid.Empty)
            throw new ArgumentException("A saved billing record is required.", nameof(billId));
        return Task.FromException<BillingReadModel?>(ReadContractGap());
    }

    /// <summary>例外不包含教會、付款、銀行或個人識別值。</summary>
    private static BillingPersistenceContractException ReadContractGap() =>
        new("The published G4-1 readback contract is incomplete.");
}

/// <summary>虛擬帳號補繳 adapter，在權威原單及 F8／金流讀回未確認前不提供任何帳號。</summary>
internal sealed class D365VirtualAccountBilling(IBillingReadStore? store = null) : IVirtualAccountBilling
{
    /// <summary>拒絕缺少已驗原帳單、本人授權及有效期限的補繳資料。</summary>
    public Task<VirtualAccountReadback?> ReadOriginalAsync(Actor actor, Guid billId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        if (billId == Guid.Empty)
            throw new ArgumentException("A saved billing record is required.", nameof(billId));
        if (store is D365BillingReadStore reader)
            return reader.ReadAccountAsync(actor, billId, ct);
        return Task.FromException<VirtualAccountReadback?>(
            new BillingPersistenceContractException("The published virtual-account readback contract is incomplete."));
    }
}

/// <summary>以 F8 即時 Tenant Read 權限保護已發布帳務聯絡人唯讀投影；更新仍需原子寫入契約。</summary>
internal sealed class D365BillingContactAdministration(D365BillingAuthority authority, IAccessPolicy? accessPolicy = null)
    : IBillingContactAdministration
{
    private const string Feature = "billing.contacts";

    /// <summary>每次依暫定固定功能代碼及同教會 Tenant 範圍即時查 F8 Read，缺 policy 時拒絕。</summary>
    public Task<bool> CanReadAsync(Actor scope, CancellationToken ct) => AuthorizeAsync(scope, AccessOperation.Read, ct);

    /// <summary>CR-A-014 尚未確認帳務聯絡人更新 feature 與範圍，因此不授予更新。</summary>
    public Task<bool> CanEditAsync(Actor scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        return Task.FromResult(false);
    }

    /// <summary>先重查 F8，再用固定 Host 商店與同教會資料範圍讀取不超過三位的已發布名單。</summary>
    public async Task<IReadOnlyList<BillingContactRow>> ReadAsync(Actor scope, CancellationToken ct)
    {
        if (!await CanReadAsync(scope, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The billing contact read permission was denied.");

        var persisted = await authority.ExecuteAsync(authority.CreateScope(scope.TenantId),
            transaction => transaction.ReadBillingContacts(), ct).ConfigureAwait(false);
        var candidate = new BillingContactRow[persisted.Count];
        for (var index = 0; index < persisted.Count; index++)
        {
            var contact = persisted[index];
            if (contact.TenantId != scope.TenantId || contact.ContactId == Guid.Empty ||
                !contact.IsBillingContact || !contact.IsActive ||
                contact.DisplayName is not { Length: > 0 and <= 200 })
                throw new InvalidOperationException("The billing contact projection is inconsistent.");
            candidate[index] = new BillingContactRow(contact.ContactId, contact.DisplayName, scope.TenantId);
        }
        return Array.AsReadOnly(candidate);
    }

    /// <summary>防止呼叫端略過 CanEditAsync 後寫入尚未證實授權的帳務聯絡人。</summary>
    public Task<bool> SaveAsync(Actor scope, IReadOnlyList<Guid> contactIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(contactIds);
        throw new BillingPersistenceContractException("The billing-contact F8 update authority is unavailable.");
    }

    /// <summary>每次授權都重新核對產品主體與 Tenant 範圍，不快取角色或決策。</summary>
    private Task<bool> AuthorizeAsync(Actor scope, AccessOperation operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.ContactId == Guid.Empty || scope.TenantId == Guid.Empty ||
            scope.Product != "GoodShepherd2" || accessPolicy is null)
            return Task.FromResult(false);

        return AuthorizeCoreAsync(scope, operation, ct);
    }

    /// <summary>只有明確 tenant-level Allow 才讀取，Self／Group 範圍不能取得帳務聯絡人全集。</summary>
    private async Task<bool> AuthorizeCoreAsync(Actor actor, AccessOperation operation, CancellationToken ct)
    {
        var decision = await accessPolicy!.AuthorizeAsync(actor, Feature, operation,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return decision.Allowed && decision.Scope == ScopeLevel.Tenant;
    }
}
