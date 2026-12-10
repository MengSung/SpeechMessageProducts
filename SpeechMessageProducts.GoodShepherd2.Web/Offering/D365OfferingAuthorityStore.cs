/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 奉獻資料端的 Dataverse 邊界，負責在固定 goodshepherd20 環境中承接付款原單及財務操作。
 * 目前 CR-A-010 仍是【暫定】且新意圖／代登旁表未發布，本類先以 RetrieveAsIfPublished=false 做嚴格結構守門。
 *
 * 主要流程：每次操作借用一個短期 Dataverse lease、驗證 WhoAmI 所屬組織，再檢查所有需用的已發布欄位與 Active key；
 * 只有完成完整 metadata 驗證後才可進行後續資料操作。回呼入口只接受固定 profile 與伺服器格式的原商戶鍵，
 * 且 CR-A-010 結構未發布前不讀任何意圖列。
 *
 * 使用邊界與維護：呼叫端身分僅作候選範圍，資料層必須重新核對教會與 Contact。任何未知付款只允許沿原訂單讀回，
 * 不可改單或重建。F8 沒有可與代登／核銷同交易的權限 fence，相關寫入在此契約補齊前一律拒絕。
 * 本類不保存 Entity、身分、權限、Token、銀行回應或 SDK lease；每次同步操作於結束、取消或故障時確定歸還 lease。
 *
 * 失敗處理與驗證：缺表、缺欄、非 Active key、錯組織、取消與 SDK 故障均拒絕並讓 lease helper 淘汰故障租約。
 * 測試只使用合成 SDK 證明 fail-closed 與資源釋放，不能代替 schema 發布讀回、LiveGS2 或銀行實機結果。
 */
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>尚待 CR-A-010 欄鍵及 F8 原子守門讀回的奉獻權威 adapter。</summary>
internal sealed class D365OfferingAuthorityStore(IDataverseConnectionManager manager, IAccessPolicy accessPolicy) :
    IOfferingAuthorityStore, IOfferingCurrentDraft, IOfferingCashDrafts, IOfferingCallbackOrderLookup
{
    private const string IntentTable = "new_gs2offeringintent";
    private const string ContractUnavailable = "The published offering persistence contract is unavailable.";

    /// <summary>在任何資料列操作前以已發布 metadata 驗證意圖表及原單唯一鍵。</summary>
    public Task<OfferingCardOrder> PrepareCardAsync(OfferingCardOrder candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();
        _ = GoodShepherd2SchedulingCrmLease.Execute<bool>(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                return true;
            }, cancellationToken);
        throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>未有已發布的完整意圖欄鍵契約時不以主鍵讀取或洩漏奉獻資料。</summary>
    public Task<OfferingCardOrder?> FindCardByDraftAsync(OfferingActor actor, Guid draftId, CancellationToken cancellationToken) =>
        FailClosed<OfferingCardOrder?>(cancellationToken);

    /// <summary>未知付款只可沿已驗 profile 與原訂單查詢，無已發布鍵時拒絕查找。</summary>
    public Task<OfferingCardOrder?> FindCardByOrderAsync(Guid churchId, string merchantProfile, string orderNumber,
        CancellationToken cancellationToken) => FailClosed<OfferingCardOrder?>(cancellationToken);

    /// <summary>匿名回跳只可查固定商店的原商戶鍵；契約未發布時經 metadata gate 後拒絕讀取資料列。</summary>
    public Task<OfferingCardOrder?> FindCallbackOrderAsync(string merchantProfile, string orderNumber,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (merchantProfile != OfferingEndpoints.Profile || !OfferingCallbackHandler.IsCanonicalOrder(orderNumber))
            return Task.FromResult<OfferingCardOrder?>(null);

        _ = GoodShepherd2SchedulingCrmLease.Execute<bool>(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                return true;
            }, cancellationToken);
        throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>缺已發布 RowVersion CAS 欄鍵或同一原單約束時，不授予銀行建單權。</summary>
    public Task<OfferingCardOrder?> TryBeginCardAsync(OfferingCardOrder expected, CancellationToken cancellationToken) =>
        FailClosed<OfferingCardOrder?>(cancellationToken);

    /// <summary>缺已發布付款收費關聯及同交易讀回時，拒絕建立正式收費列。</summary>
    public Task<bool> TryConfirmCardAsync(OfferingCardOrder expected, DateTimeOffset paidAt,
        CancellationToken cancellationToken) => FailClosed<bool>(cancellationToken);

    /// <summary>沒有 F8 當次權限與資料寫入同交易的 fence，故目前不允許任何代登。</summary>
    public Task<Guid?> RecordCashAsync(OfferingCashEntry entry, CancellationToken cancellationToken) =>
        FailClosed<Guid?>(cancellationToken);

    /// <summary>每次依當前 F8 操作權重新判斷，不保留登入或角色快照。</summary>
    public async Task<OfferingAccess> ReadAccessAsync(OfferingActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        var subject = new Actor(actor.ContactId, actor.ChurchId, GoodShepherd2Product.Name);
        var scope = new DataScope(actor.ChurchId, null, null);
        var finance = await accessPolicy.AuthorizeAsync(subject, "offerings.cash", AccessOperation.Create, scope,
            cancellationToken).ConfigureAwait(false);
        if (finance is { Allowed: true, Scope: ScopeLevel.Tenant }) return OfferingAccess.Finance;
        var statistics = await accessPolicy.AuthorizeAsync(subject, "offerings.statistics", AccessOperation.Read, scope,
            cancellationToken).ConfigureAwait(false);
        return statistics is { Allowed: true, Scope: ScopeLevel.Tenant }
            ? OfferingAccess.Statistics : OfferingAccess.None;
    }

    /// <summary>F8 與正式收費欄位尚未完成讀回時，不讀取會友付款明細。</summary>
    public Task<OfferingFeeForReconciliation?> FindFeeForReconciliationAsync(OfferingActor actor, Guid feeId,
        CancellationToken cancellationToken) => FailClosed<OfferingFeeForReconciliation?>(cancellationToken);

    /// <summary>核銷與稽核沒有可驗證的共同 F8 fence 時拒絕交易。</summary>
    public Task<OfferingReconciliation> TryReconcileAsync(OfferingActor actor, OfferingFeeForReconciliation expected,
        DateTimeOffset reconciledAt, CancellationToken cancellationToken) => FailClosed<OfferingReconciliation>(cancellationToken);

    /// <summary>收費欄位及 F8 明細權限未完成已發布讀回，故不公開任何年度資料。</summary>
    public Task<IReadOnlyList<OfferingReceiptRow>> ReadReconciledFeesAsync(OfferingActor actor,
        DateTimeOffset fromInclusiveUtc, DateTimeOffset beforeExclusiveUtc, CancellationToken cancellationToken) =>
        FailClosed<IReadOnlyList<OfferingReceiptRow>>(cancellationToken);

    /// <summary>沒有已發布的付款意圖表時不猜測目前原單或建立新的原單。</summary>
    public Task<Guid?> FindAsync(OfferingActor actor, CancellationToken ct) => FailClosed<Guid?>(ct);

    /// <summary>原代登草稿旁表尚未發布前，不由呼叫端提供主鍵推導會友、金額或付款形式。</summary>
    public Task<OfferingCashEntry?> ReadAsync(OfferingActor actor, Guid id, CancellationToken ct) =>
        FailClosed<OfferingCashEntry?>(ct);

    /// <summary>檢查 metadata 回應是否含同一已發布實體與啟用中的原單唯一鍵。</summary>
    private static void RequireIntentMetadata(Microsoft.Xrm.Sdk.IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = IntentTable,
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity |
                Microsoft.Xrm.Sdk.Metadata.EntityFilters.Attributes | Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        };
        var response = service.Execute(request) as Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is not { LogicalName: IntentTable } ||
            metadata.Keys?.Any(key => key is { LogicalName: "new_ak_gs2offeringintent_business" } &&
                key.EntityKeyIndexStatus.ToString() == "Active" &&
                key.KeyAttributes is { Length: 1 } attributes && attributes[0] == "new_businesskey") != true ||
            metadata.Keys?.Any(key => key is { LogicalName: "new_ak_gs2offeringintent_merchant" } &&
                key.EntityKeyIndexStatus.ToString() == "Active" &&
                key.KeyAttributes is { Length: 1 } attributes && attributes[0] == "new_merchantkey") != true)
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>取消原樣傳遞；其餘尚未發布或驗證的契約一致 fail closed。</summary>
    private static Task<T> FailClosed<T>(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(ContractUnavailable);
    }
}
