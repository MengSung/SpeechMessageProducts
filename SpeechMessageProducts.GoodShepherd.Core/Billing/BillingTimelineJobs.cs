/*
 * 檔案整體說明
 *
 * 目的與定位：承接 G4-1 D1 出帳、D5 初次、D8／D11 重試及 D12 欠費的 F4 工作契約，並提供同次聯絡人唯讀投影純值。
 * 主要功能與流程：權威時鐘及教會 IANA 設定計算未來 UTC 時槽，帳期、收件人與工作同一交易保存；D1 同時凍結原 Channel 主鍵及教會／Contact RowVersion 組成的綁定世代。
 * 使用邊界與維護：核心只保留型別化工作意圖及無資源的租約契約，無 Timer、queue、連線或自訂背景服務。D1 消費端須匹配原 F4 owner、Channel 與綁定世代，不能在重綁後改送新收件人。
 * F4 adapter 以 D365 RowVersion 與有限 lease owner／expiry 控制多程序 claim；租約到期的同鍵工作可以安全恢復。
 * BillingContact 的 ContactId 是穩定身分，DisplayName 只為當次 UI 顯示，不能作替代鍵或合併依據。
 * 失敗與驗證：時間未到拒絕提早執行，D12 只有已驗的明確拒絕才進欠費；結果未知或待人工核對時保留原權限。作業重送不重複。離線測試使用假時鐘。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>由權威資料層給出的個別教會聯絡人，只有生效的帳務聯絡人才可接收帳務通知。</summary>
/// <param name="TenantId">權威 Contact 的教會。</param>
/// <param name="ContactId">正式 Contact ID，不用名稱、LINE ID 或排序辨識。</param>
/// <param name="IsBillingContact">權威帳務聯絡人旗標。</param>
/// <param name="IsActive">權威啟用狀態。</param>
/// <param name="ChannelId">D1 通知建立時已核對的原 LINE Channel 主鍵。</param>
/// <param name="BindingVersion">D1 通知建立時讀回的教會與 Contact 綁定世代快照。</param>
public readonly record struct BillingContact(Guid TenantId, Guid ContactId, bool IsBillingContact, bool IsActive,
    Guid? ChannelId = null, string? BindingVersion = null)
{
    /// <summary>同次權威 Contact 讀回的顯示名稱，只供當次本人管理介面，不作穩定列識別。</summary>
    public string DisplayName { get; init; } = string.Empty;
}

/// <summary>固定帳期時鐘的工作類別，值即教會本地帳款月的對應日期。</summary>
public enum BillingTimelineStage
{
    /// <summary>建立原應收、通知及未來工作。</summary>
    Day1 = 1,

    /// <summary>允許第一次 REGULAR 作業意圖。</summary>
    Day5 = 5,

    /// <summary>第一個同號對帳重試時槽。</summary>
    Day8 = 8,

    /// <summary>第二個同號對帳重試時槽。</summary>
    Day11 = 11,

    /// <summary>查本期付款狀態及評估欠費。</summary>
    Day12 = 12
}

/// <summary>F4 耐久意圖只含該次帳期、教會、時槽及單一必要收件人。</summary>
/// <param name="Id">正式工作唯一鍵。</param>
/// <param name="Scope">核定教會與商店。</param>
/// <param name="CycleId">正式帳單主鍵。</param>
/// <param name="Stage">執行日或 D1 通知種類。</param>
/// <param name="DueAtUtc">以權威時區計算，只有 UTC。</param>
/// <param name="BillingContactId">只用於 D1 通知。消費前須重驗目前聯絡人授權及 scope。</param>
/// <param name="BillingChannelId">D1 工作建立時凍結的原測試 Channel 主鍵。</param>
/// <param name="BillingBindingVersion">D1 工作建立時凍結的教會及 Contact 綁定世代。</param>
public readonly record struct BillingJobIntent(Guid Id, BillingTenantScope Scope, Guid CycleId,
    BillingTimelineStage Stage, DateTimeOffset DueAtUtc, Guid? BillingContactId = null,
    Guid? BillingChannelId = null, string? BillingBindingVersion = null);

/// <summary>已由耐久資料端以原列 RowVersion 領取的 F4 工作；租約只授權一個短期執行者處理原業務鍵。</summary>
/// <param name="Intent">由原 D365 工作列重建的不可變排程意圖。</param>
/// <param name="LeaseOwner">此次執行者隨機產生的 fence ID，不是人員或 Host 身分憑證。</param>
/// <param name="LeaseExpiresAtUtc">有限的 UTC 到期點；逾時後另一程序可用新 owner 及 RowVersion 重新領取。</param>
/// <param name="AttemptCount">已領取次數，超過本地核定上限會轉為待人工核對，不無限重試。</param>
/// <param name="RowVersion">領取交易讀回的 Dataverse CAS 版本；確認或釋放都必須使用此版本與同一 owner。</param>
public readonly record struct BillingTimelineJobClaim(BillingJobIntent Intent, Guid LeaseOwner,
    DateTimeOffset LeaseExpiresAtUtc, int AttemptCount, string RowVersion);

/// <summary>F4 對同一耐久工作原鍵進行限量領取、讀回及確認的核心端口。</summary>
public interface IBillingTimelineJobStore
{
    /// <summary>從固定測試組織領取已到期工作；資料端以 RowVersion 競爭更新及有限租約阻擋雙程序同時執行。</summary>
    Task<IReadOnlyList<BillingTimelineJobClaim>> ClaimDueAsync(DateTimeOffset nowUtc, int maximumCount,
        TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>依原 job GUID 及 lease owner 重讀 claim；已被接手、已完成或逾時的舊工作回 null。</summary>
    Task<BillingTimelineJobClaim?> ReadClaimAsync(Guid jobId, Guid leaseOwner, DateTimeOffset nowUtc,
        CancellationToken cancellationToken);

    /// <summary>只在原 RowVersion 與 lease owner 仍相符時確認完成，重播回傳 false。</summary>
    Task<bool> CompleteAsync(BillingTimelineJobClaim claim, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>以固定安全碼延後重試或達上限轉待人工核對；不得保存 exception、付款或個人資料原文。</summary>
    Task<bool> RetryAsync(BillingTimelineJobClaim claim, string safeErrorCode, DateTimeOffset nowUtc,
        int maximumAttempts, CancellationToken cancellationToken);
}

/// <summary>無預設背景傳輸的帳期排程候選；F4 依保存的唯一鍵交回本服務執行。</summary>
public sealed class BillingTimelineJobs
{
    private readonly IBillingAuthority authority;
    private readonly IClock clock;
    private readonly ChurchClock churchClock;
    private readonly PaymentAttemptService attempts;

    /// <summary>借用權威交易、F4 查詢規則與時鐘，核心不保留 queue、request 或租約。</summary>
    public BillingTimelineJobs(IBillingAuthority authority, IClock clock, PaymentAttemptService attempts)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.attempts = attempts ?? throw new ArgumentNullException(nameof(attempts));
        churchClock = new ChurchClock(clock);
    }

    /// <summary>D1 到時才原子建立唯一應收、最多三位帳務聯絡人通知及剩餘日期的 F4 工作。</summary>
    public Task<BillingCycleSnapshot> OpenAsync(BillingTenantScope scope, BillingCycleInput input,
        CancellationToken cancellationToken = default)
    {
        scope.Validate();
        input.Validate();
        return authority.ExecuteAsync(scope, transaction =>
        {
            ChargeService.ValidateScope(transaction, scope);
            var cycle = BillingCycleService.Create(transaction, scope, input);
            EnsureDue(cycle.Input, BillingTimelineStage.Day1);
            if (!transaction.TryMarkTimelineOpened(cycle.Id)) return cycle;
            foreach (var contact in ReadRecipients(transaction, scope.TenantId))
                transaction.StageJob(Intent(scope, cycle, BillingTimelineStage.Day1, contact));
            transaction.StageJob(Intent(scope, cycle, BillingTimelineStage.Day5));
            transaction.StageJob(Intent(scope, cycle, BillingTimelineStage.Day8));
            transaction.StageJob(Intent(scope, cycle, BillingTimelineStage.Day11));
            transaction.StageJob(Intent(scope, cycle, BillingTimelineStage.Day12));
            return cycle;
        }, cancellationToken);
    }

    /// <summary>重查權威帳期和執行時間，再轉入當日工作。此入口只供已驗 F4 消費者呼叫。</summary>
    public async Task<BillingPaymentStatus> ExecuteAsync(BillingTenantScope scope, Guid cycleId, BillingTimelineStage stage,
        CancellationToken cancellationToken = default)
    {
        scope.Validate();
        if (cycleId == Guid.Empty || stage is not (BillingTimelineStage.Day5 or BillingTimelineStage.Day8 or
            BillingTimelineStage.Day11 or BillingTimelineStage.Day12))
            throw new ArgumentException("Invalid billing job.");

        var cycle = await authority.ExecuteSettlementAsync(scope, transaction =>
        {
            ChargeService.ValidateScope(transaction, scope);
            var stored = transaction.FindCycle(cycleId) ?? throw new InvalidOperationException("The billing job has no matching cycle.");
            stored.Validate(scope, cycleId);
            EnsureDue(stored.Input, stage);
            return stored;
        }, cancellationToken, stage).ConfigureAwait(false);

        return await attempts.ProcessAsync(scope, cycle, stage, DueAt(cycle.Input, BillingTimelineStage.Day12),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>完整驗證來源名單後回傳本次有效收件人，已解除角色或停用的人不會進入工作。</summary>
    private static List<BillingContact> ReadRecipients(IBillingTransaction transaction, Guid tenantId)
    {
        var source = transaction.ReadBillingContacts();
        if (source is null || source.Count > 128)
            throw new InvalidOperationException("Invalid billing contact data.");
        var identities = new HashSet<Guid>();
        var result = new List<BillingContact>(3);
        foreach (var contact in source)
        {
            if (contact.TenantId != tenantId || contact.ContactId == Guid.Empty || !identities.Add(contact.ContactId))
                throw new InvalidOperationException("Invalid billing contact scope or identity.");
            if (!contact.IsBillingContact || !contact.IsActive) continue;
            if (contact.ChannelId is not { } channelId || channelId == Guid.Empty ||
                contact.BindingVersion is not { Length: > 0 and <= 64 } bindingVersion ||
                bindingVersion.Any(char.IsControl))
                throw new InvalidOperationException("The D1 recipient has no durable Channel binding snapshot.");
            result.Add(contact);
        }

        if (result.Count is < 1 or > 3)
            throw new InvalidOperationException("The bill requires one to three active billing contacts.");
        return result;
    }

    /// <summary>按本地次月指定日的午夜計算 UTC；未知或不合法時區不得猜測。</summary>
    private DateTimeOffset DueAt(BillingCycleInput input, BillingTimelineStage stage)
    {
        var local = input.Period.FirstDay().AddMonths(1).AddDays((int)stage - 1);
        return new DateTimeOffset(churchClock.ToUtc(new LocalDateTimeOfChurch(local, input.TimeZoneId)));
    }

    /// <summary>只用權威現在時間，F4 工作提早投遞時拒絕觸發任何資料異動。</summary>
    private void EnsureDue(BillingCycleInput input, BillingTimelineStage stage)
    {
        if (clock.UtcNow < DueAt(input, stage))
            throw new InvalidOperationException("The billing job is not due.");
    }

    /// <summary>以同帳期固定日期和可選收件正式 ID 產生永久 F4 唯一鍵。</summary>
    private BillingJobIntent Intent(BillingTenantScope scope, BillingCycleSnapshot cycle, BillingTimelineStage stage,
        BillingContact? contact = null)
    {
        Guid? contactId = contact?.ContactId;
        Guid? channelId = contact?.ChannelId;
        string? bindingVersion = contact?.BindingVersion;
        var id = DeterministicGuid.Create("goodshepherd.billing.job", scope.TenantId, cycle.Id, (int)stage, contactId ?? Guid.Empty);
        return new BillingJobIntent(id, scope, cycle.Id, stage, DueAt(cycle.Input, stage), contactId, channelId, bindingVersion);
    }
}
