/*
 * 檔案整體說明
 * 只傳回原查詢已驗證的幣別，P／C 終態與明確拒絕衝突時一律維持未知。
 *
 * 目的與定位：本檔屬於 GoodShepherd2 Web/Billing，提供 G4-2 試用原付款單的永豐維護轉接並實作 Core 的 ITrialMaintenanceGateway。
 * 主要功能與流程：先重驗固定 goodshepherd20、JesusTest／Sinopac／Sandbox 設定、設定中的付款設定主鍵、
 * 原 claim、期限與原商戶單；只送一次 claim 指定的 P 或 C，之後只用同 profile、同原單及原金額查證結果。
 * 付款成功只在原單查詢完整驗證商店、訂單、卡別、金額與明示 TWD，且回傳已請款狀態後才發布 Captured。
 * 取消同樣要求原單明示 TWD。缺幣別只容許已知明確拒絕，逾時及不明狀態維持 Unknown。
 * 使用邊界與隔離：claim 來自已完成 F4／F8／F9 權威檢查的產品流程，不是付款 profile、教會或原單的授權來源；
 * 每次呼叫都重新檢查 server-owned 組態並比對 claim.PaymentProfileId，服務不保存 claim、教會、token 或訂單狀態。
 * 只有固定 JesusTest profile 名稱、Sinopac、Sandbox、HTTPS sandbox.sinopac.com、測試 ShopNo 與 goodshepherd20
 * 組態全部一致時才允許 I/O；缺少任何設定即回 null，讓呼叫端維持 Unknown。
 * 資源與失敗處理：本檔不建立 HttpClient、timer、queue 或背景工作，付款與商戶查詢均由 SpeechMessage.Payments
 * 擁有單次 HTTP 資源。caller 明確取消時原樣傳遞；非 caller 的 timeout／transport 不重送 P/C，只查同一原商戶單。
 * 驗證方式：單元測試只使用 strict payment/query fakes 與記憶體組態，斷言無銀行連線、P/C 至多一次、原單查詢
 * 不改單號、未驗 TWD 不發布成功，且缺設定或租約過期時銀行 I/O 次數為零。
 */
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>
/// 以固定 JesusTest Sandbox profile 維護原試用付款單。P／C 操作只執行一次，所有終態仍須由同商戶原單讀回證明。
/// </summary>
internal sealed class SinopacTrialMaintenanceGateway : ITrialMaintenanceGateway
{
    private const string ProfileName = "JesusTest";
    private const string ExpectedProvider = "Sinopac";
    private const string ExpectedEnvironment = "Sandbox";
    private const string ExpectedSandboxHost = "sandbox.sinopac.com";
    private const string ExpectedCurrency = "TWD";
    private const string ExpectedPaymentType = "C";
    private const string PaymentProfileIdConfigurationKey = "GoodShepherd2:TrialMaintenance:PaymentProfileId";
    private const string KnownRejectionE0602 = "E0602";
    private const string KnownRejectionE0300 = "E0300";
    private const string CapturedStatus = "1C400";
    private const string CancelledStatus = "1C351";

    private readonly IPaymentGateway payments;
    private readonly IPaymentMerchantOrderQueryGateway originalOrderQuery;
    private readonly IConfiguration configuration;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// 建立無跨請求狀態的 gateway。付款 gateway 與 merchant-order query gateway 由共用付款 Host 擁有，
    /// configuration 提供固定 JesusTest Sandbox 與 PaymentProfileId 對照，TimeProvider 供期限檢查及假時鐘測試。
    /// </summary>
    /// <param name="payments">共用 provider-neutral 付款入口，只執行這次 claim 指定的單次 P 或 C。</param>
    /// <param name="originalOrderQuery">唯讀原商戶單查詢入口，用於驗證同一訂單及其明示幣別與金額。</param>
    /// <param name="configuration">Host 組態；僅允許固定 JesusTest、Sinopac Sandbox 與明確設定的 profile 主鍵。</param>
    /// <param name="timeProvider">Host 時鐘；submit 必須在 claim lease 到期前開始。</param>
    public SinopacTrialMaintenanceGateway(IPaymentGateway payments,
        IPaymentMerchantOrderQueryGateway originalOrderQuery, IConfiguration configuration, TimeProvider timeProvider)
    {
        this.payments = payments ?? throw new ArgumentNullException(nameof(payments));
        this.originalOrderQuery = originalOrderQuery ?? throw new ArgumentNullException(nameof(originalOrderQuery));
        this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// 僅當 claim、lease 與固定測試付款設定相符時送出一次 P 或 C，隨後讀同一原單。
    /// 非 caller 取消的 timeout 或 transport 中斷不重送維護命令，而是改做同原單唯讀查詢。
    /// </summary>
    /// <param name="claim">權威儲存層原子保留的試用命令、原單、付款 profile、期限與 fencing token。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，原樣傳遞至維護操作與原單查詢。</param>
    /// <returns>經已驗原單確認的證據；未設定、未驗證或狀態不明時為 null。</returns>
    public async Task<TrialBankEvidence?> SubmitAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryValidateClaim(claim, requireActiveLease: true, out Guid profileId)) return null;

        PaymentStatusResult? maintenanceResult;
        try
        {
            var request = new OrderMaintenanceRequest
            {
                ProfileName = ProfileName,
                ProviderHint = PaymentProviderKind.Sinopac,
                OrderNo = claim.Trial.OriginalOrderNumber
            };
            maintenanceResult = claim.Action switch
            {
                TrialMaintenanceAction.Capture => await payments.CaptureNowAsync(request, cancellationToken)
                    .ConfigureAwait(false),
                TrialMaintenanceAction.Cancel => await payments.CancelAuthorizationAsync(request, cancellationToken)
                    .ConfigureAwait(false),
                _ => null
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return await ReadOriginalOrderAsync(claim, profileId, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return await ReadOriginalOrderAsync(claim, profileId, cancellationToken).ConfigureAwait(false);
        }

        var readback = await ReadOriginalOrderAsync(claim, profileId, cancellationToken).ConfigureAwait(false);
        if (readback is null) return null;

        if (IsKnownRejection(maintenanceResult, claim))
        {
            // 原單有請款或取消訊號時，即使缺幣別而無法確認成功，也不能降為拒絕。
            if (readback.ProviderStatus is CapturedStatus or CancelledStatus ||
                readback.Currency is not (null or ExpectedCurrency))
                return readback with { State = TrialBankState.Unknown };
            return readback with
            {
                State = TrialBankState.ExplicitlyRejected,
                KnownRejection = true,
                ProviderStatus = "F",
                ProviderCode = maintenanceResult!.Error.Code,
                ProviderMessage = null
            };
        }

        return readback;
    }

    /// <summary>恢復時只以固定 profile 及相同原商戶訂單做唯讀查詢，不呼叫 P/C、不產生新單。</summary>
    /// <param name="claim">權威儲存層提供的原 claim，包含不可變教會、試用世代、profile 與商戶訂單。</param>
    /// <param name="cancellationToken">呼叫端及 Host 的取消權杖。</param>
    /// <returns>已驗原單、金額、商店與付款類型才回傳證據；缺幣別時狀態為未知。</returns>
    public async Task<TrialBankEvidence?> QueryAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return TryValidateClaim(claim, requireActiveLease: false, out Guid profileId)
            ? await ReadOriginalOrderAsync(claim, profileId, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// 對固定原商戶單執行一次已驗 query。請款或取消成功均須明示幣別與原單幣別相符。
    /// 其他已驗狀態、含幣別缺失的請款狀態一律維持 Unknown。
    /// </summary>
    /// <param name="claim">資料層保存的原商戶單與期待金額，不從呼叫者輸入產生查詢對象。</param>
    /// <param name="profileId">每次重新核對的 Host 設定 profile ID。</param>
    /// <param name="cancellationToken">原樣傳遞至唯讀付款查詢。</param>
    /// <returns>已驗原單狀態及可空的銀行幣別；無法驗證原單或狀態格式時為 null。</returns>
    private async Task<TrialBankEvidence?> ReadOriginalOrderAsync(TrialMaintenanceClaim claim, Guid profileId,
        CancellationToken cancellationToken)
    {
        var trial = claim.Trial;
        var result = await originalOrderQuery.QueryByMerchantOrderAsync(new PaymentMerchantOrderQueryRequest(
            ProfileName, trial.OriginalOrderNumber, ExpectedPaymentType, new Money(trial.Amount, trial.Currency)),
            cancellationToken).ConfigureAwait(false);
        if (!result.Verified || !IsSafeProviderStatus(result.ProviderStatus)) return null;

        var state = result.ProviderStatus switch
        {
            CapturedStatus when string.Equals(result.VerifiedCurrency, trial.Currency, StringComparison.Ordinal) =>
                TrialBankState.Captured,
            CancelledStatus when result.VerifiedCurrency == trial.Currency => TrialBankState.Cancelled,
            _ => TrialBankState.Unknown
        };
        return new TrialBankEvidence(true, trial.OriginalOrderNumber, claim.Action, trial.Amount, result.VerifiedCurrency,
            state, ProviderStatus: result.ProviderStatus)
        {
            PaymentProfileId = profileId
        };
    }

    /// <summary>只接受付款核心在已驗簽且同一原單／命令關聯後映射出的固定拒絕代碼。</summary>
    /// <param name="result">單次 P/C 回覆。</param>
    /// <param name="claim">同一原 claim。</param>
    /// <returns>只有固定 E0602／E0300、ProviderRejected 與原單識別全吻合時為 true。</returns>
    private static bool IsKnownRejection(PaymentStatusResult? result, TrialMaintenanceClaim claim) =>
        result is { Status: PaymentStatus.Failed, ProductOrderId: var order } &&
        string.Equals(order, claim.Trial.OriginalOrderNumber, StringComparison.Ordinal) &&
        result.Error.Kind == PaymentErrorKind.ProviderRejected &&
        result.Error.Code is KnownRejectionE0602 or KnownRejectionE0300;

    /// <summary>狀態只接受付款核心原單查詢已清理的短 ASCII provider code，拒絕空值與控制字元。</summary>
    private static bool IsSafeProviderStatus(string? value) => value is { Length: >= 1 and <= 16 } &&
        value.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// 每次呼叫重新驗證 Host 設定與 claim，不快取付款設定或租戶狀態。查詢允許 lease 已到期，
    /// 因其唯一副作用是唯讀查詢；P/C 送出則必須仍在 lease 有效期間內。
    /// </summary>
    private bool TryValidateClaim(TrialMaintenanceClaim claim, bool requireActiveLease, out Guid profileId)
    {
        profileId = Guid.Empty;
        if (claim is null || !TryReadSandboxProfileId(configuration, out profileId) ||
            claim.Trial.PaymentProfileId != profileId || !claim.Trial.Scope.IsValid ||
            claim.Trial.Scope.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            claim.Trial.TrialId == Guid.Empty || claim.Trial.SlotId == Guid.Empty || claim.Trial.ChannelId == Guid.Empty ||
            claim.ClaimId == Guid.Empty || claim.OperationId == Guid.Empty || claim.Generation <= 0 ||
            claim.Generation != claim.Trial.Generation || claim.Fence <= 0 ||
            claim.Action is not (TrialMaintenanceAction.Capture or TrialMaintenanceAction.Cancel) ||
            claim.Trial.State is not (TrialLifecycleState.Trial or TrialLifecycleState.MaintenancePending) ||
            claim.Trial.OriginalOrderNumber is not { Length: >= 1 and <= 100 } orderNumber ||
            !orderNumber.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ||
            claim.Trial.Amount <= 0 || claim.Trial.Amount > int.MaxValue / 100m ||
            decimal.Truncate(claim.Trial.Amount * 100m) != claim.Trial.Amount * 100m ||
            !string.Equals(claim.Trial.Currency, ExpectedCurrency, StringComparison.Ordinal) ||
            claim.Trial.TrialEndsAtUtc == default || claim.Trial.TrialEndsAtUtc.Offset != TimeSpan.Zero ||
            claim.LeaseExpiresAtUtc == default || claim.LeaseExpiresAtUtc.Offset != TimeSpan.Zero)
            return false;

        return !requireActiveLease || claim.LeaseExpiresAtUtc > timeProvider.GetUtcNow().ToUniversalTime();
    }

    /// <summary>
    /// 僅讀固定設定快照，不接受 query、claim 或呼叫者提供的 profile 名稱、provider、endpoint、商店或幣別。
    /// sandbox host 精確比對可阻擋名稱仍叫 JesusTest、實際 endpoint 卻指向其他環境的組態漂移。
    /// </summary>
    /// <param name="configuration">由 Host 持有的測試組態。新試用意圖與維護查詢共用相同商戶驗證。</param>
    /// <param name="profileId">server-owned JesusTest profile 對應的固定 GUID。</param>
    /// <returns>所有測試環境限制通過且 profile ID 明確設定時為 true。</returns>
    internal static bool TryReadSandboxProfileId(IConfiguration configuration, out Guid profileId)
    {
        profileId = Guid.Empty;
        if (!Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            !Guid.TryParseExact(configuration[PaymentProfileIdConfigurationKey], "D", out profileId) ||
            profileId == Guid.Empty ||
            !string.Equals(configuration["Payment:Profiles:JesusTest:Provider"], ExpectedProvider, StringComparison.Ordinal) ||
            !string.Equals(configuration["Payment:Profiles:JesusTest:Environment"], ExpectedEnvironment, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(configuration["Payment:Profiles:JesusTest:Credentials:ShopNo"]) ||
            !Uri.TryCreate(configuration["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"], UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || endpoint.Port != 443 ||
            !string.Equals(endpoint.DnsSafeHost, ExpectedSandboxHost, StringComparison.OrdinalIgnoreCase))
        {
            profileId = Guid.Empty;
            return false;
        }

        return true;
    }
}
