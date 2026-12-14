/*
檔案整體說明
目的與定位：G4-3 固定 goodshepherd20 測試組織的 Dataverse 額度帳本 adapter，實作 F5 預扣、結算、退還與單教會餘額事實讀取。
主要流程：每次借用 F5 已持有的 IOrganizationService，先驗 WhoAmI，再讀 Published metadata、測試教會、Channel 配發、月額度與帳本；
Reserve 以月額度 RowVersion fence 和唯一帳本列同交易預扣，Settle 以同一 fence 同交易保存接受數、退還數及 70／90 門檻 outbox。
月帳本依主鍵排序，每頁至多五千列、最多四頁，任一分頁缺失或重複即拒絕結算。
使用邊界與維護：factory 不擁有或釋放 SDK、租約、F3 憑證或 LINE 傳輸；adapter 僅在單次 F5 操作 scope 存活，所有同步 SDK 呼叫返回後才把控制權交還外層。缺欄、型別、RequiredLevel、Owner、Audit、Concurrency 或 Active key 不符時，在業務列讀寫前拒絕。未知提交不自行重送，由下一個 F5 操作沿原事件鍵讀回。門檻 outbox 僅建立待送列，本檔不發送 LINE。
能力界線與驗證：月額度／帳本與 70／90 outbox 分別依 CR-A-017 暫定 shape 做 fail-closed gate；Published 帳本路徑可獨立使用，outbox 未完整讀回時則拒絕會跨越通知門檻的結算，不查詢或建立 outbox。ReadChurchBalanceFactsAsync 需同世代 DataBindingId 與共同截止點的 owner，目前沒有已 Published 權威來源，故明確拒絕，不以 organization id 假裝來源版次。合成 SDK 測試只證明離線映射與原子交易，不代表 D365 或 LINE 實機已驗收。
輸入與輸出：工廠只接受固定組織 GUID 與 F5 當次借入的 IOrganizationService；回傳 IQuotaLedger 供同一推播操作 scope 使用，非同步方法回傳純值結果。ReadChurchBalanceFactsAsync 因缺乏共同版本 authority 會明確失敗，不產出看似完整的零餘額。
*/
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Quota;

/// <summary>只保存固定測試組織識別；每次 Create 僅包裝 caller 借入的 SDK，不跨操作快取服務或資料。</summary>
internal sealed class D365QuotaLedgerFactory(Guid organizationId) : IQuotaLedgerFactory
{
    /// <summary>建立一次 F5 發送操作範圍內的帳本 adapter。</summary>
    /// <param name="service">由 F5 外層租約擁有的同步 SDK，adapter 不得 Dispose 或跨發送保存。</param>
    public IQuotaLedger Create(IOrganizationService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (organizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("訊息額度資料端只允許固定 goodshepherd20 測試組織。");
        return new D365QuotaLedger(service, organizationId, TimeProvider.System);
    }
}

/// <summary>分別描述已發布月額度／帳本與通知 outbox 的 shape 驗證結果，不含資料列或 SDK 參照。</summary>
internal sealed record D365QuotaSchemaReadiness(
    bool LedgerReady,
    bool ThresholdOutboxReady,
    IReadOnlyList<string> LedgerBlockers,
    IReadOnlyList<string> ThresholdOutboxBlockers);

/// <summary>分開檢查 CR-A-017 已讀回的帳本能力與部分發布的通知 outbox，避免以未讀回結構放行通知寫入。</summary>
internal static class D365QuotaSchemaCapability
{
    private const string MonthEntity = "new_quotamonth";
    private const string LedgerEntity = "new_quotaledger";
    private const string OutboxEntity = "new_quotaoutbox";
    private static readonly string[] MonthKey = ["new_monthkey", "new_tenantid"];
    private static readonly string[] LedgerRetryKey = ["new_entrytype", "new_retrykey"];
    private static readonly string[] LedgerEventKey = ["new_entrytype", "new_eventkey"];
    private static readonly string[] OutboxThresholdKey = ["new_tenantid", "new_monthid", "new_threshold"];

    /// <summary>只接固定測試組織，並將月額度／帳本與門檻 outbox 的 Published 能力分別判定。</summary>
    internal static D365QuotaSchemaReadiness Read(IOrganizationService service, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (organizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("額度 metadata 只允許固定 goodshepherd20 測試組織。");
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse current ||
            current.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != organizationId)
            throw new InvalidOperationException("額度資料端組織身分與核定測試組織不符。");

        return Evaluate(ReadEntity(service, MonthEntity), ReadEntity(service, LedgerEntity), ReadEntity(service, OutboxEntity));
    }

    /// <summary>供合成 SDK 測試驗證缺欄、錯型、未 Active key 或欄序變動會關閉相依 writer。</summary>
    internal static D365QuotaSchemaReadiness Evaluate(EntityMetadata? month, EntityMetadata? ledger, EntityMetadata? outbox)
    {
        var ledgerBlockers = new List<string>();
        var outboxBlockers = new List<string>();
        CheckEntity(month, MonthEntity, "new_quotamonthid", OwnershipTypes.UserOwned, ledgerBlockers);
        CheckEntity(ledger, LedgerEntity, "new_quotaledgerid", OwnershipTypes.OrganizationOwned, ledgerBlockers);
        CheckEntity(outbox, OutboxEntity, "new_quotaoutboxid", OwnershipTypes.UserOwned, outboxBlockers);

        if (month is not null)
        {
            RequireString(month, "new_name", 100, true, ledgerBlockers);
            RequireLookup(month, "new_tenantid", "account", true, ledgerBlockers);
            RequireString(month, "new_monthkey", 7, true, ledgerBlockers);
            RequireInteger(month, "new_allowance", false, ledgerBlockers);
            RequireChoice(month, "new_quotastatus", [100000000, 100000001, 100000002, 100000003], false, ledgerBlockers);
            RequireString(month, "new_fence", 19, true, ledgerBlockers);
            RequireKey(month, "new_ak_quotamonth", MonthKey, ledgerBlockers);
        }
        if (ledger is not null)
        {
            RequireString(ledger, "new_name", 100, true, ledgerBlockers);
            RequireLookup(ledger, "new_tenantid", "account", true, ledgerBlockers);
            RequireString(ledger, "new_monthkey", 7, true, ledgerBlockers);
            RequireChoice(ledger, "new_entrytype", [100000000, 100000001, 100000002, 100000003, 100000004], true, ledgerBlockers);
            RequireInteger(ledger, "new_points", false, ledgerBlockers);
            RequireString(ledger, "new_retrykey", 100, true, ledgerBlockers);
            RequireString(ledger, "new_eventkey", 64, true, ledgerBlockers);
            RequireString(ledger, "new_operationhash", 64, true, ledgerBlockers);
            RequireLookup(ledger, "new_channelid", "new_linechannel", true, ledgerBlockers);
            RequireChoice(ledger, "new_category", [100000000, 100000001], true, ledgerBlockers);
            RequireLookup(ledger, "new_reservationid", LedgerEntity, false, ledgerBlockers);
            RequireKey(ledger, "new_ak_quotaledger", LedgerRetryKey, ledgerBlockers);
            RequireKey(ledger, "new_ak_quotaledger_eventtype", LedgerEventKey, ledgerBlockers);
        }
        if (outbox is not null)
        {
            RequireString(outbox, "new_name", 100, true, outboxBlockers);
            RequireLookup(outbox, "new_tenantid", "account", true, outboxBlockers);
            RequireLookup(outbox, "new_monthid", MonthEntity, true, outboxBlockers);
            RequireChoice(outbox, "new_threshold", [100000000, 100000001], true, outboxBlockers);
            RequireGuidString(outbox, "new_operationid", required: true, outboxBlockers);
            RequireChoice(outbox, "new_status", [100000000, 100000001, 100000002, 100000003], true, outboxBlockers);
            RequireGuidString(outbox, "new_claimid", required: false, outboxBlockers);
            RequireUtcDateTime(outbox, "new_claimuntil", false, outboxBlockers);
            RequireInteger(outbox, "new_attemptcount", true, outboxBlockers);
            RequireString(outbox, "new_lastfailurecode", 64, false, outboxBlockers);
            RequireKey(outbox, "new_ak_quotaoutbox_threshold", OutboxThresholdKey, outboxBlockers);
        }
        return new D365QuotaSchemaReadiness(
            ledgerBlockers.Count == 0,
            outboxBlockers.Count == 0,
            ledgerBlockers.AsReadOnly(),
            outboxBlockers.AsReadOnly());
    }

    /// <summary>每次操作重新讀取已發布 metadata；不採用本機 schema 清單或 OrganizationService 實例間快取。</summary>
    private static EntityMetadata? ReadEntity(IOrganizationService service, string logicalName) =>
        (service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse)?.EntityMetadata;

    /// <summary>核對穩定主鍵、PrimaryName、Owner、Audit 與樂觀並行能力。</summary>
    private static void CheckEntity(EntityMetadata? metadata, string logicalName, string primaryId,
        OwnershipTypes ownership, List<string> blockers)
    {
        if (metadata is null || metadata.LogicalName != logicalName || metadata.PrimaryIdAttribute != primaryId ||
            metadata.PrimaryNameAttribute != "new_name" || metadata.OwnershipType != ownership ||
            metadata.IsAuditEnabled?.Value != true || metadata.IsOptimisticConcurrencyEnabled != true ||
            // 9.1 的系統主鍵可能以基底 AttributeMetadata 回傳，依 SDK 型別碼核對，不能把自訂 GUID 字串當成主鍵。
            Field(metadata, primaryId)?.AttributeType != AttributeTypeCode.Uniqueidentifier)
            blockers.Add($"{logicalName} 主鍵 {metadata?.PrimaryIdAttribute}/{(metadata is null ? null : Field(metadata, primaryId)?.AttributeType)}、名稱 {metadata?.PrimaryNameAttribute}、擁有權 {metadata?.OwnershipType}、稽核 {metadata?.IsAuditEnabled?.Value} 或並行 {metadata?.IsOptimisticConcurrencyEnabled} 不符");
    }

    /// <summary>精確核對非空字串型別、長度及應用程式必填程度。</summary>
    private static void RequireString(EntityMetadata metadata, string name, int length, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not StringAttributeMetadata field || field.MaxLength != length || !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} String shape 不符");
    }

    /// <summary>要求 canonical D 格式 GUID 欄使用 String(36) 並精確符合 RequiredLevel。</summary>
    private static void RequireGuidString(EntityMetadata metadata, string name, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not StringAttributeMetadata field || field.MaxLength != 36 || !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} GUID String shape 不符");
    }

    /// <summary>精確核對唯一 Lookup target 與 RequiredLevel。</summary>
    private static void RequireLookup(EntityMetadata metadata, string name, string target, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not LookupAttributeMetadata { Targets: { Length: 1 } targets } field ||
            targets[0] != target || !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} Lookup shape 不符");
    }

    /// <summary>確認整數欄型與必填程度。</summary>
    private static void RequireInteger(EntityMetadata metadata, string name, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not IntegerAttributeMetadata field || !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} Integer shape 不符");
    }

    /// <summary>Choice 只比較暫定核定數值集合，避免使用不存在或額外的選項。</summary>
    private static void RequireChoice(EntityMetadata metadata, string name, int[] values, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not PicklistAttributeMetadata { OptionSet.Options: { } options } field)
        {
            blockers.Add($"{metadata.LogicalName}.{name} Choice shape 不符");
            return;
        }

        var actualValues = options.Select(option => option.Value).ToArray();
        if (actualValues.Any(value => !value.HasValue) ||
            !actualValues.Select(value => value.GetValueOrDefault()).Order().SequenceEqual(values.Order()) ||
            !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} Choice shape 不符");
    }

    /// <summary>只接受 UTC DateTime 型態，不接受 UserLocal／DateOnly 代替 claim 期限。</summary>
    private static void RequireUtcDateTime(EntityMetadata metadata, string name, bool required, List<string> blockers)
    {
        if (Field(metadata, name) is not DateTimeAttributeMetadata { DateTimeBehavior.Value: "UserLocal", Format: DateTimeFormat.DateAndTime } field ||
            !Required(field, required))
            blockers.Add($"{metadata.LogicalName}.{name} UTC DateTime shape 不符");
    }

    /// <summary>Alternate key 必須恰一把同名 Active key 並保留 Published 欄序。</summary>
    private static void RequireKey(EntityMetadata metadata, string logicalName, string[] attributes, List<string> blockers)
    {
        var keys = metadata.Keys?.Where(key => key?.LogicalName == logicalName).Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] ||
            !actual.SequenceEqual(attributes, StringComparer.Ordinal))
            blockers.Add($"{metadata.LogicalName}.{logicalName} 必須為精確 Active key 欄序");
    }

    /// <summary>重複或缺失欄位均回 null，供 fail-closed shape gate 統一拒絕。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string name)
    {
        var fields = metadata.Attributes?.Where(field => field?.LogicalName == name).Take(2).ToArray();
        return fields is [var field] ? field : null;
    }

    /// <summary>ApplicationRequired／SystemRequired 視為必填，None 才代表選填。</summary>
    private static bool Required(AttributeMetadata field, bool required) => required
        ? field.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired
        : field.RequiredLevel?.Value == AttributeRequiredLevel.None;
}

/// <summary>借入 F5 同一同步 SDK 租約，在固定測試教會範圍執行原子月額度帳本。</summary>
internal sealed class D365QuotaLedger(IOrganizationService service, Guid organizationId, TimeProvider clock) : IQuotaLedger
{
    private const string MonthTable = "new_quotamonth";
    private const string LedgerTable = "new_quotaledger";
    private const string OutboxTable = "new_quotaoutbox";
    private const int ReserveType = 100000000;
    private const int SettlementType = 100000001;
    private const int RefundType = 100000002;
    private const int PurchaseType = 100000003;
    private const int AdjustmentType = 100000004;
    private const int OperationalCategory = 100000000;
    private const int MarketingCategory = 100000001;
    private const int NormalMonth = 100000000;
    private const int ExhaustedMonth = 100000003;
    private const int PendingOutbox = 100000000;
    private const int MaximumLedgerRows = 20_000;
    private const int MaximumOutboxRows = 2;
    private const string Product = GoodShepherd2Product.Name;
    private static readonly ChurchClock TaipeiClock = new();

    /// <summary>同一 F5 send scope 的原同步 service；此 class 不接管 lease 並不在多個操作間保存資料列。</summary>
    private readonly IOrganizationService service = service ?? throw new ArgumentNullException(nameof(service));

    /// <summary>原子預扣；唯一事件鍵或月列 RowVersion 衝突時整筆交易失敗，不作程序鎖重試。</summary>
    public Task<QuotaReservation> ReserveAsync(QuotaDebit debit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var readiness = D365QuotaSchemaCapability.Read(service, organizationId);
        RequireLedgerReady(readiness);
        if (!ValidDebit(debit) || debit.OrganizationId != organizationId || debit.Product != Product)
            return Task.FromResult(new QuotaReservation(debit, QuotaReservationStatus.ScopeRejected, Guid.Empty, 0));

        var account = ReadTestTenant(debit.ChurchId, ct);
        if (account is null || !IsChannelAllocatedToTenant(debit.ChannelKey, debit.ChurchId, ct))
            return Task.FromResult(new QuotaReservation(debit, QuotaReservationStatus.ScopeRejected, Guid.Empty, 0));
        Guid channelId = ReadChannelReference(debit.ChannelKey).Id;

        var existing = FindLedgerByEvent(debit.EventKey, ReserveType, ct);
        if (existing is not null) return Task.FromResult(ExistingReservation(existing, debit, channelId));
        var legacy = FindLedgerByRetry(RetryKey(debit.RetryKey), ReserveType, ct);
        if (legacy is not null) return Task.FromResult(ExistingReservation(legacy, debit, channelId));

        var (monthNumber, monthKey) = CurrentMonth();
        var month = FindMonth(debit.ChurchId, monthKey, ct);
        if (month is null)
            return Task.FromResult(new QuotaReservation(debit, QuotaReservationStatus.Blocked, Guid.Empty, 0));
        if (!ReadMonth(month, debit.ChurchId, monthKey, out var allowance, out var status, out var fence))
            throw new InvalidOperationException("已發布月額度資料列格式不符。");
        if (status == ExhaustedMonth)
            return Task.FromResult(new QuotaReservation(debit, QuotaReservationStatus.Blocked, Guid.Empty, 0));
        if (status != NormalMonth && status is not (100000001 or 100000002))
            throw new InvalidOperationException("已發布月額度狀態不是可用值。");

        var entries = ReadMonthLedger(debit.ChurchId, monthKey, ct);
        var totals = Totals(entries);
        var effectiveAllowance = checked((long)allowance + totals.AllowanceAdjustment);
        if (effectiveAllowance < 0) throw new InvalidOperationException("月額度有效點數不得為負數。");
        var available = Math.Max(0, effectiveAllowance - totals.Settled - totals.Reserved);
        if (available < debit.Units)
            return Task.FromResult(new QuotaReservation(debit,
                QuotaLedgerService.Exhausted(debit.Category, allowMarketingApproval: false), Guid.Empty, 0));

        var nextFence = NextFence(fence);
        var reservationId = Guid.NewGuid();
        var transaction = new OrganizationRequestCollection
        {
            BuildMonthFenceUpdate(month, nextFence),
            new CreateRequest { Target = BuildLedgerEntry(reservationId, debit, channelId, monthKey, ReserveType, debit.Units, null) }
        };
        ct.ThrowIfCancellationRequested();
        _ = service.Execute(new ExecuteTransactionRequest { Requests = transaction, ReturnResponses = false });
        ct.ThrowIfCancellationRequested();
        var committed = service.Retrieve(LedgerTable, reservationId, LedgerColumns);
        if (!MatchesEntry(committed, debit, channelId, monthKey, ReserveType, debit.Units, null))
            throw new InvalidOperationException("額度預扣交易未能按原主鍵讀回。");
        return Task.FromResult(new QuotaReservation(debit, QuotaReservationStatus.Reserved, reservationId, monthNumber));
    }

    /// <summary>以預扣與月列兩個 RowVersion fence 同交易結算、退還及建唯一 70／90 待送 outbox。</summary>
    public Task SettleAsync(QuotaSettlement settlement, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var readiness = D365QuotaSchemaCapability.Read(service, organizationId);
        RequireLedgerReady(readiness);
        if (settlement?.Reservation is not { Status: QuotaReservationStatus.Reserved } reservation ||
            reservation.Debit.OrganizationId != organizationId || reservation.Debit.Product != Product ||
            reservation.EntryId == Guid.Empty || reservation.Debit.ChurchId == Guid.Empty ||
            settlement.Accepted < 0 || settlement.Refunded < 0 ||
            settlement.Accepted + settlement.Refunded != reservation.Debit.Units)
            throw new ArgumentException("額度結算候選與原預扣不符。", nameof(settlement));

        var debit = reservation.Debit;
        if (ReadTestTenant(debit.ChurchId, ct) is null || !IsChannelAllocatedToTenant(debit.ChannelKey, debit.ChurchId, ct))
            throw new InvalidOperationException("額度結算的教會或 F3 配發已失效。");
        Guid channelId = ReadChannelReference(debit.ChannelKey).Id;

        var existingSettlement = FindLedgerByRetry(RetryKey(debit.RetryKey), SettlementType, ct);
        var existingRefund = FindLedgerByRetry(RetryKey(debit.RetryKey), RefundType, ct);
        if (existingSettlement is not null || existingRefund is not null)
        {
            if (existingSettlement is null || existingRefund is null ||
                !MatchesEntry(existingSettlement, debit, channelId, MonthKey(reservation.Month), SettlementType, settlement.Accepted, reservation.EntryId) ||
                !MatchesEntry(existingRefund, debit, channelId, MonthKey(reservation.Month), RefundType, settlement.Refunded, reservation.EntryId))
                throw new InvalidOperationException("同一額度預扣已存在不同結算內容。");
            return Task.CompletedTask;
        }

        var reservationRow = service.Retrieve(LedgerTable, reservation.EntryId, LedgerColumns);
        if (!MatchesEntry(reservationRow, debit, channelId, MonthKey(reservation.Month), ReserveType, debit.Units, null) ||
            string.IsNullOrWhiteSpace(reservationRow.RowVersion))
            throw new InvalidOperationException("原額度預扣列主鍵、範圍或 RowVersion 不符。");

        var month = FindMonth(debit.ChurchId, MonthKey(reservation.Month), ct);
        if (month is null || !ReadMonth(month, debit.ChurchId, MonthKey(reservation.Month), out var allowance, out var monthStatus, out var fence) ||
            monthStatus == ExhaustedMonth || string.IsNullOrWhiteSpace(month.RowVersion))
            throw new InvalidOperationException("原額度月份列或併行 fence 無法確認。");

        var entries = ReadMonthLedger(debit.ChurchId, MonthKey(reservation.Month), ct);
        var totals = Totals(entries);
        var effectiveAllowance = checked((long)allowance + totals.AllowanceAdjustment);
        var availableBefore = Math.Max(0, effectiveAllowance - totals.Settled - totals.Reserved);
        if (availableBefore > effectiveAllowance)
            throw new InvalidOperationException("月額度結算總量不一致。");

        var threshold = QuotaThreshold.None;
        if (readiness.ThresholdOutboxReady)
        {
            var outboxRows = ReadThresholdOutbox(debit.ChurchId, month.Id, ct);
            var recorded = RecordedThresholds(outboxRows);
            threshold = QuotaThresholdNotifier.Pending(checked(totals.Settled + settlement.Accepted), effectiveAllowance, recorded);
        }
        else
        {
            threshold = QuotaThresholdNotifier.Pending(
                checked(totals.Settled + settlement.Accepted), effectiveAllowance, QuotaThreshold.None);
            if (threshold != QuotaThreshold.None)
                throw new InvalidOperationException("額度結算將跨越 70／90 通知門檻，但 Published outbox 尚未就緒。 " +
                    string.Join("；", readiness.ThresholdOutboxBlockers));
        }

        var transaction = new OrganizationRequestCollection
        {
            BuildMonthFenceUpdate(month, NextFence(fence)),
            BuildLedgerMutation(debit, channelId, MonthKey(reservation.Month), SettlementType, settlement.Accepted, reservation.EntryId),
            BuildLedgerMutation(debit, channelId, MonthKey(reservation.Month), RefundType, settlement.Refunded, reservation.EntryId)
        };
        if (threshold.HasFlag(QuotaThreshold.Seventy)) transaction.Add(BuildThresholdOutbox(debit, month.Id, monthKey: MonthKey(reservation.Month), threshold: 70));
        if (threshold.HasFlag(QuotaThreshold.Ninety)) transaction.Add(BuildThresholdOutbox(debit, month.Id, monthKey: MonthKey(reservation.Month), threshold: 90));

        ct.ThrowIfCancellationRequested();
        _ = service.Execute(new ExecuteTransactionRequest { Requests = transaction, ReturnResponses = false });
        ct.ThrowIfCancellationRequested();
        var settled = FindLedgerByRetry(RetryKey(debit.RetryKey), SettlementType, ct);
        var refunded = FindLedgerByRetry(RetryKey(debit.RetryKey), RefundType, ct);
        if (settled is null || refunded is null ||
            !MatchesEntry(settled, debit, channelId, MonthKey(reservation.Month), SettlementType, settlement.Accepted, reservation.EntryId) ||
            !MatchesEntry(refunded, debit, channelId, MonthKey(reservation.Month), RefundType, settlement.Refunded, reservation.EntryId))
            throw new InvalidOperationException("額度結算交易未能按原鍵完整讀回。");
        return Task.CompletedTask;
    }

    /// <summary>不可缺少共同 DataBindingId／截止點權威，故目前在任何業務資料列 I/O 前明確 fail closed。</summary>
    public Task<QuotaChurchBalanceReading?> ReadChurchBalanceFactsAsync(QuotaChurchBalanceQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        if (query.OrganizationId != organizationId || organizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("教會額度讀取組織範圍不符。");
        throw new InvalidOperationException("同世代額度讀取所需 DataBindingId 與共同截止點尚無已發布權威來源。");
    }

    private static readonly ColumnSet LedgerColumns = new(
        "new_quotaledgerid", "new_name", "new_tenantid", "new_monthkey", "new_entrytype", "new_points",
        "new_retrykey", "new_sendrecordkey", "new_eventkey", "new_operationhash", "new_channelid", "new_category", "new_reservationid", "versionnumber");

    private static readonly ColumnSet MonthColumns = new(
        "new_quotamonthid", "new_name", "new_tenantid", "new_monthkey", "new_allowance", "new_quotastatus", "new_fence", "versionnumber");

    private static readonly ColumnSet OutboxColumns = new(
        "new_quotaoutboxid", "new_tenantid", "new_monthid", "new_threshold", "new_operationid", "new_status", "new_attemptcount", "versionnumber");

    private static readonly ColumnSet TestTenantColumns = new("new_product", "statecode", "new_istenant", "new_istesttenant", "new_channelslot");

    private static readonly ColumnSet ChannelSlotColumns = new("new_tenant", "new_channel", "new_slotstatus", "versionnumber");

    private static readonly ColumnSet LineChannelColumns = new("new_product", "new_channelid", "new_channelstatus", "statecode");

    private Entity? ReadTestTenant(Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", tenantId, TestTenantColumns);
        ct.ThrowIfCancellationRequested();
        return account is { LogicalName: "account" } && account.Id == tenantId &&
               account.GetAttributeValue<string>("new_product") == Product &&
               account.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
               account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
               account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001
            ? account : null;
    }

    private bool IsChannelAllocatedToTenant(string channelKey, Guid tenantId, CancellationToken ct)
    {
        var channelQuery = new QueryExpression("new_linechannel") { ColumnSet = LineChannelColumns, TopCount = 2 };
        channelQuery.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        channelQuery.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelKey);
        var channels = service.RetrieveMultiple(channelQuery).Entities;
        ct.ThrowIfCancellationRequested();
        if (channels is null || channels.Count != 1) return false;
        var channel = channels[0];
        if (channel is not { LogicalName: "new_linechannel" } ||
            channel.GetAttributeValue<string>("new_product") != Product ||
            channel.GetAttributeValue<string>("new_channelid") != channelKey ||
            channel.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            channel.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value is not (100000001 or 100000002))
            return false;

        var slotQuery = new QueryExpression("new_channelslot") { ColumnSet = ChannelSlotColumns, TopCount = 2 };
        slotQuery.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, tenantId);
        slotQuery.Criteria.AddCondition("new_channel", ConditionOperator.Equal, channel.Id);
        slotQuery.Criteria.AddCondition("new_slotstatus", ConditionOperator.Equal, 100000001);
        var slots = service.RetrieveMultiple(slotQuery).Entities;
        ct.ThrowIfCancellationRequested();
        return slots is { Count: 1 } && slots[0] is { LogicalName: "new_channelslot" } slot && slot.Id != Guid.Empty &&
               Reference(slot, "new_tenant", "account") == tenantId &&
               Reference(slot, "new_channel", "new_linechannel") == channel.Id &&
               slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value == 100000001;
    }

    private Entity? FindMonth(Guid tenantId, string monthKey, CancellationToken ct)
    {
        var query = new QueryExpression(MonthTable) { ColumnSet = MonthColumns, TopCount = 2 };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_monthkey", ConditionOperator.Equal, monthKey);
        var rows = service.RetrieveMultiple(query).Entities;
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.Count > 1) throw new InvalidOperationException("月額度唯一鍵查詢結果重複或缺失。");
        return rows.Count == 0 ? null : rows[0];
    }

    private Entity? FindLedgerByRetry(string key, int entryType, CancellationToken ct)
    {
        var query = new QueryExpression(LedgerTable) { ColumnSet = LedgerColumns, TopCount = 2 };
        query.Criteria.AddCondition("new_retrykey", ConditionOperator.Equal, key);
        query.Criteria.AddCondition("new_entrytype", ConditionOperator.Equal, entryType);
        var rows = service.RetrieveMultiple(query).Entities;
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.Count > 1) throw new InvalidOperationException("額度帳本 retry／type 唯一鍵讀回重複。");
        return rows.Count == 0 ? null : rows[0];
    }

    private Entity? FindLedgerByEvent(string eventKey, int entryType, CancellationToken ct)
    {
        var query = new QueryExpression(LedgerTable) { ColumnSet = LedgerColumns, TopCount = 2 };
        query.Criteria.AddCondition("new_eventkey", ConditionOperator.Equal, eventKey);
        query.Criteria.AddCondition("new_entrytype", ConditionOperator.Equal, entryType);
        var rows = service.RetrieveMultiple(query).Entities;
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.Count > 1) throw new InvalidOperationException("額度帳本事件唯一鍵讀回重複。");
        return rows.Count == 0 ? null : rows[0];
    }

    private List<Entity> ReadMonthLedger(Guid tenantId, string monthKey, CancellationToken ct)
    {
        const int size = 5000;
        var query = new QueryExpression(LedgerTable) { ColumnSet = LedgerColumns, PageInfo = new PagingInfo { Count = size, PageNumber = 1 } };
        query.AddOrder("new_quotaledgerid", OrderType.Ascending);
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_monthkey", ConditionOperator.Equal, monthKey);
        var rows = new List<Entity>();
        var ids = new HashSet<Guid>();
        // 月列版本在寫入交易時再次比對。頁面游標及已讀主鍵僅供這次操作，不跨教會重用。
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page.Entities.Count > size || rows.Count + page.Entities.Count > MaximumLedgerRows ||
                page.Entities.Any(row => row.Id == Guid.Empty || !ids.Add(row.Id)))
                throw new InvalidOperationException("月額度帳本超出容量或主鍵重複。");
            rows.AddRange(page.Entities);
            if (!page.MoreRecords) return rows;
            if (query.PageInfo.PageNumber >= MaximumLedgerRows / size || page.Entities.Count == 0 ||
                string.IsNullOrEmpty(page.PagingCookie) || query.PageInfo.PagingCookie == page.PagingCookie)
                throw new InvalidOperationException("月額度帳本超出分頁上限或游標異常。");
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    private List<Entity> ReadThresholdOutbox(Guid tenantId, Guid monthId, CancellationToken ct)
    {
        var query = new QueryExpression(OutboxTable) { ColumnSet = OutboxColumns, TopCount = MaximumOutboxRows + 1 };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_monthid", ConditionOperator.Equal, monthId);
        var rows = service.RetrieveMultiple(query).Entities;
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.Count > MaximumOutboxRows)
            throw new InvalidOperationException("月額度門檻待送列超過唯一門檻數量。");
        return rows.ToList();
    }

    private static QuotaReservation ExistingReservation(Entity row, QuotaDebit debit, Guid channelId)
    {
        if (row.LogicalName != LedgerTable || row.Id == Guid.Empty ||
            !string.Equals(row.GetAttributeValue<string>("new_eventkey"), debit.EventKey, StringComparison.Ordinal) ||
            !string.Equals(row.GetAttributeValue<string>("new_operationhash"), debit.OperationHash, StringComparison.Ordinal) ||
            Reference(row, "new_tenantid", "account") != debit.ChurchId ||
            Reference(row, "new_channelid", "new_linechannel") != channelId ||
            !string.Equals(row.GetAttributeValue<string>("new_retrykey"), RetryKey(debit.RetryKey), StringComparison.Ordinal) ||
            !TryMonth(row.GetAttributeValue<string>("new_monthkey"), out var month) ||
            !row.GetAttributeValue<int?>("new_points").HasValue || row.GetAttributeValue<int>("new_points") != debit.Units ||
            row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value != ReserveType ||
            row.GetAttributeValue<OptionSetValue>("new_category")?.Value != CategoryValue(debit.Category))
            return new QuotaReservation(debit, QuotaReservationStatus.Conflict, Guid.Empty, 0);
        return new QuotaReservation(debit, QuotaReservationStatus.Reserved, row.Id, month);
    }

    private static bool MatchesEntry(Entity? row, QuotaDebit debit, Guid channelId, string monthKey, int entryType, int points, Guid? reservationId)
    {
        if (row is not { LogicalName: LedgerTable, Id: var id } || id == Guid.Empty ||
            Reference(row, "new_tenantid", "account") != debit.ChurchId ||
            !string.Equals(row.GetAttributeValue<string>("new_monthkey"), monthKey, StringComparison.Ordinal) ||
            row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value != entryType ||
            !row.GetAttributeValue<int?>("new_points").HasValue || row.GetAttributeValue<int>("new_points") != points ||
            !string.Equals(row.GetAttributeValue<string>("new_retrykey"), RetryKey(debit.RetryKey), StringComparison.Ordinal) ||
            !string.Equals(row.GetAttributeValue<string>("new_eventkey"), debit.EventKey, StringComparison.Ordinal) ||
            !string.Equals(row.GetAttributeValue<string>("new_operationhash"), debit.OperationHash, StringComparison.Ordinal) ||
            Reference(row, "new_channelid", "new_linechannel") != channelId ||
            row.GetAttributeValue<OptionSetValue>("new_category")?.Value != CategoryValue(debit.Category))
            return false;
        var actualReservation = Reference(row, "new_reservationid", LedgerTable);
        return reservationId.HasValue ? actualReservation == reservationId.Value : actualReservation == Guid.Empty;
    }

    private static Entity BuildLedgerEntry(Guid id, QuotaDebit debit, Guid channelId, string monthKey, int entryType, int points, Guid? reservationId)
    {
        var row = new Entity(LedgerTable, id)
        {
            ["new_name"] = $"{monthKey}-{entryType}-{debit.RetryKey:N}",
            ["new_tenantid"] = new EntityReference("account", debit.ChurchId),
            ["new_monthkey"] = monthKey,
            ["new_entrytype"] = new OptionSetValue(entryType),
            ["new_points"] = points,
            ["new_retrykey"] = RetryKey(debit.RetryKey),
            ["new_eventkey"] = debit.EventKey,
            ["new_operationhash"] = debit.OperationHash,
            ["new_channelid"] = new EntityReference("new_linechannel", channelId),
            ["new_category"] = new OptionSetValue(CategoryValue(debit.Category))
        };
        if (reservationId is Guid reference) row["new_reservationid"] = new EntityReference(LedgerTable, reference);
        return row;
    }

    private EntityReference ReadChannelReference(string channelKey)
    {
        var query = new QueryExpression("new_linechannel")
        {
            ColumnSet = new ColumnSet("new_product", "new_channelid"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelKey);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows is not { Count: 1 } || rows[0] is not { LogicalName: "new_linechannel", Id: var id } || id == Guid.Empty)
            throw new InvalidOperationException("原 F3 Channel 不能唯一讀回。");
        return new EntityReference("new_linechannel", id);
    }

    private static UpdateRequest BuildMonthFenceUpdate(Entity month, string nextFence)
    {
        if (string.IsNullOrWhiteSpace(month.RowVersion)) throw new InvalidOperationException("月額度 RowVersion 缺失。");
        var update = new Entity(MonthTable, month.Id) { RowVersion = month.RowVersion, ["new_fence"] = nextFence };
        return new UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    private static CreateRequest BuildLedgerMutation(QuotaDebit debit, Guid channelId, string monthKey, int entryType, int points, Guid reservationId) =>
        new() { Target = BuildLedgerEntry(Guid.NewGuid(), debit, channelId, monthKey, entryType, points, reservationId) };

    private static CreateRequest BuildThresholdOutbox(QuotaDebit debit, Guid monthId, string monthKey, int threshold)
    {
        var operation = Guid.NewGuid();
        return new CreateRequest
        {
            Target = new Entity(OutboxTable, Guid.NewGuid())
            {
                ["new_name"] = $"{monthKey}-{threshold}",
                ["new_tenantid"] = new EntityReference("account", debit.ChurchId),
                ["new_monthid"] = new EntityReference(MonthTable, monthId),
                ["new_threshold"] = new OptionSetValue(threshold == 70 ? 100000000 : 100000001),
                ["new_operationid"] = operation.ToString("D", CultureInfo.InvariantCulture),
                ["new_status"] = new OptionSetValue(PendingOutbox),
                ["new_attemptcount"] = 0
            }
        };
    }

    private static TotalsReading Totals(IReadOnlyCollection<Entity> entries)
    {
        var reservations = new Dictionary<Guid, Entity>();
        var settlements = new Dictionary<Guid, Entity>();
        var refunds = new Dictionary<Guid, Entity>();
        long allowanceAdjustment = 0;
        foreach (var row in entries)
        {
            if (row is not { LogicalName: LedgerTable } || row.Id == Guid.Empty ||
                Reference(row, "new_tenantid", "account") == Guid.Empty ||
                row.GetAttributeValue<string>("new_monthkey") is not { Length: 7 } ||
                !row.GetAttributeValue<int?>("new_points").HasValue)
                throw new InvalidOperationException("月額度帳本列格式無法確認。");
            int type = row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value ?? -1;
            int points = row.GetAttributeValue<int>("new_points");
            var reservationId = Reference(row, "new_reservationid", LedgerTable);
            if (type == ReserveType)
            {
                if (points < 1 || !reservations.TryAdd(row.Id, row)) throw new InvalidOperationException("預扣列主鍵或點數重複／無效。");
            }
            else if (type == SettlementType)
            {
                if (reservationId == Guid.Empty || points < 0 || !settlements.TryAdd(reservationId, row))
                    throw new InvalidOperationException("結算列的預扣關聯重複或無效。");
            }
            else if (type == RefundType)
            {
                if (reservationId == Guid.Empty || points < 0 || !refunds.TryAdd(reservationId, row))
                    throw new InvalidOperationException("退還列的預扣關聯重複或無效。");
            }
            else if (type is PurchaseType or AdjustmentType)
            {
                allowanceAdjustment = checked(allowanceAdjustment + points);
            }
            else throw new InvalidOperationException("月額度帳本含未支援的帳目類型。");
        }
        foreach (var reservationId in settlements.Keys)
            if (!reservations.ContainsKey(reservationId)) throw new InvalidOperationException("結算列找不到原預扣。");
        foreach (var reservationId in refunds.Keys)
            if (!reservations.ContainsKey(reservationId) || !settlements.ContainsKey(reservationId))
                throw new InvalidOperationException("退還列找不到已結算的原預扣。");

        long settled = 0;
        long reserved = 0;
        foreach (var (id, reservation) in reservations)
        {
            if (settlements.TryGetValue(id, out var settlement))
            {
                int accepted = settlement.GetAttributeValue<int>("new_points");
                int refunded = refunds.TryGetValue(id, out var refund) ? refund.GetAttributeValue<int>("new_points") : 0;
                if ((long)accepted + refunded != reservation.GetAttributeValue<int>("new_points"))
                    throw new InvalidOperationException("結算與退還數未等於原預扣。");
                settled = checked(settled + accepted);
            }
            else reserved = checked(reserved + reservation.GetAttributeValue<int>("new_points"));
        }
        return new TotalsReading(settled, reserved, allowanceAdjustment);
    }

    private readonly record struct TotalsReading(long Settled, long Reserved, long AllowanceAdjustment);

    private static QuotaThreshold RecordedThresholds(List<Entity> rows)
    {
        var recorded = QuotaThreshold.None;
        foreach (var row in rows)
        {
            int value = row.GetAttributeValue<OptionSetValue>("new_threshold")?.Value ?? -1;
            recorded |= value switch
            {
                100000000 => QuotaThreshold.Seventy,
                100000001 => QuotaThreshold.Ninety,
                _ => throw new InvalidOperationException("額度門檻 outbox 選項值不符。")
            };
        }
        if (rows.Count != ((recorded.HasFlag(QuotaThreshold.Seventy) ? 1 : 0) + (recorded.HasFlag(QuotaThreshold.Ninety) ? 1 : 0)))
            throw new InvalidOperationException("額度門檻 outbox 同月有重複 threshold。");
        return recorded;
    }

    private static bool ReadMonth(Entity row, Guid tenantId, string monthKey, out int allowance, out int status, out string fence)
    {
        allowance = 0; status = -1; fence = string.Empty;
        if (row is not { LogicalName: MonthTable } || row.Id == Guid.Empty ||
            Reference(row, "new_tenantid", "account") != tenantId ||
            !string.Equals(row.GetAttributeValue<string>("new_monthkey"), monthKey, StringComparison.Ordinal) ||
            !row.GetAttributeValue<int?>("new_allowance").HasValue ||
            row.GetAttributeValue<OptionSetValue>("new_quotastatus") is not { } option ||
            !TryFence(row.GetAttributeValue<string>("new_fence"), out fence) || string.IsNullOrWhiteSpace(row.RowVersion)) return false;
        allowance = row.GetAttributeValue<int>("new_allowance"); status = option.Value;
        return allowance >= 0;
    }

    private (int Month, string Key) CurrentMonth()
    {
        DateTime taipei = TaipeiClock.ToChurchTime(clock.GetUtcNow().UtcDateTime, "Asia/Taipei");
        return (taipei.Year * 100 + taipei.Month, string.Create(CultureInfo.InvariantCulture, $"{taipei.Year:D4}-{taipei.Month:D2}"));
    }

    private static string MonthKey(int month) => month is >= 101 and <= 999912 && month % 100 is >= 1 and <= 12
        ? string.Create(CultureInfo.InvariantCulture, $"{month / 100:D4}-{month % 100:D2}")
        : throw new InvalidOperationException("原額度月份不是有效 YYYYMM。");

    private static bool TryMonth(string? monthKey, out int month)
    {
        month = 0;
        if (monthKey is not { Length: 7 } || !int.TryParse(monthKey.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            monthKey[4] != '-' || !int.TryParse(monthKey.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var monthPart) ||
            year is < 1 or > 9999 || monthPart is < 1 or > 12) return false;
        month = year * 100 + monthPart;
        return true;
    }

    private static bool TryFence(string? value, out string fence)
    {
        fence = string.Empty;
        if (value is not { Length: 19 } || value.Any(character => character is < '0' or > '9') ||
            !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0) return false;
        fence = value;
        return true;
    }

    private static string NextFence(string current)
    {
        if (!TryFence(current, out _) || !long.TryParse(current, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number == long.MaxValue)
            throw new InvalidOperationException("月額度 fence 缺失或已達上限。");
        return checked(number + 1).ToString("D19", CultureInfo.InvariantCulture);
    }

    private static bool ValidDebit(QuotaDebit? debit) => debit is not null && debit.OrganizationId != Guid.Empty &&
        debit.ChurchId != Guid.Empty && debit.RetryKey != Guid.Empty && debit.Units is >= 1 and <= 5000 &&
        debit.Category is MessageCategory.Operational or MessageCategory.Marketing &&
        IsChannel(debit.ChannelKey) && Hash(debit.EventKey) && Hash(debit.OperationHash);

    /// <summary>只接受 LINE Channel 的固定數字鍵，避免依賴另一組件的 internal 驗證器。</summary>
    private static bool IsChannel(string? value) => value is { Length: >= 1 and <= 20 } &&
        value.All(character => character is >= '0' and <= '9');

    private static int CategoryValue(MessageCategory category) => category switch
    {
        MessageCategory.Operational => OperationalCategory,
        MessageCategory.Marketing => MarketingCategory,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private static string RetryKey(Guid value) => value.ToString("D", CultureInfo.InvariantCulture);

    private static bool Hash(string? value) => value is { Length: 64 } && value.All(character =>
        character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static Guid Reference(Entity row, string field, string target) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var logicalName, Id: var id } reference &&
        logicalName == target && id != Guid.Empty ? id : Guid.Empty;

    private static void RequireLedgerReady(D365QuotaSchemaReadiness readiness)
    {
        if (!readiness.LedgerReady)
            throw new InvalidOperationException("G4-3 月額度／帳本 Published metadata 未通過。 " +
                string.Join("；", readiness.LedgerBlockers));
    }
}
