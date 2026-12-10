/*
 * 檔案整體說明
 *
 * 目的與定位：以同教會及用量月份唯一鍵建立 G4-1 月結快照和同一原商戶訂單，並公開唯一鍵純值供資料 adapter 核對。
 * 主要功能與流程：價格、幣別及月底綁定人數由已驗權威提供，首次出帳保存純值與固定時區，後續重送讀原案。
 * 使用邊界與維護：不計算價格、不接觸會員名冊、不保存 Session 或借入交易。跨教會或商店資料拒絕發布。
 * 失敗與驗證：未知提交仍以同一帳期讀回，實作者須以唯一鍵處理競爭；離線測試驗多次建立只有一張。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>用量所屬的教會本地月份，沒有主機時區，D1 到 D12 在下一個月份。</summary>
/// <param name="Year">教會本地西元年。</param>
/// <param name="Month">教會本地月份。</param>
public readonly record struct BillingMonth(int Year, int Month)
{
    /// <summary>建立次月日期前先限制月份範圍，避免最大年溢位及錯誤帳期。</summary>
    internal DateTime FirstDay()
    {
        if (Year is < 2000 or > 9998 || Month is < 1 or > 12)
            throw new ArgumentException("Invalid billing period.");
        return new DateTime(Year, Month, 1);
    }
}

/// <summary>權威計價器完成的單月結算輸入，請求 body 不能決定方案、金額或稽核快照。</summary>
/// <param name="Period">月底用量所屬月份。</param>
/// <param name="PlanCode">已核定有版本的方案代碼。</param>
/// <param name="BillableContacts">固定截止時點的有效 LINE 綁定人數。</param>
/// <param name="Due">已算出的精確應收與顯式幣別。</param>
/// <param name="TimeZoneId">教會權威時區，採固定 IANA 身分。</param>
public readonly record struct BillingCycleInput(BillingMonth Period, string PlanCode, int BillableContacts, Money Due, string TimeZoneId)
{
    /// <summary>檢查可發布的月份、業務代碼、人數及有效正值應收；零價方案留在核定計價邊界。</summary>
    internal void Validate()
    {
        _ = Period.FirstDay();
        if (!BillingTenantScope.ValidIdentifier(PlanCode) || BillableContacts < 0 ||
            Due.Amount <= 0 || string.IsNullOrEmpty(TimeZoneId) || TimeZoneId.Length > 80)
            throw new ArgumentException("Invalid billing cycle snapshot.");
        _ = Due.Currency;
    }
}

/// <summary>不可變月底結算及應收資料，查詢與背景只用正式帳期 ID。</summary>
/// <param name="Id">教會及帳期衍生的正式案單 ID。</param>
/// <param name="Scope">生效教會與商店。</param>
/// <param name="Input">首次出帳確認的固定內容。</param>
/// <param name="OrderNo">該應收唯一的原商戶訂單號。</param>
public readonly record struct BillingCycleSnapshot(Guid Id, BillingTenantScope Scope, BillingCycleInput Input, string OrderNo)
{
    /// <summary>在服務讀回權威案單後核對範圍及穩定索引。</summary>
    internal void Validate(BillingTenantScope scope, Guid id)
    {
        if (Id != id || Scope != scope || !BillingTenantScope.ValidIdentifier(OrderNo))
            throw new InvalidOperationException("The billing authority returned an invalid cycle.");
        Input.Validate();
    }
}

/// <summary>建立單一權威帳期及唯一原商戶訂單，只有明確交易可寫入。</summary>
public sealed class BillingCycleService
{
    private readonly IBillingAuthority authority;

    /// <summary>借用由組合根固定及管理的單次帳務交易。</summary>
    public BillingCycleService(IBillingAuthority authority) =>
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));

    /// <summary>讀出首次不可變月底快照；若尚未建立才以同教會及月份的唯一鍵建立。</summary>
    public Task<BillingCycleSnapshot> CreateAsync(BillingTenantScope scope, BillingCycleInput input,
        CancellationToken cancellationToken = default)
    {
        scope.Validate();
        input.Validate();
        return authority.ExecuteAsync(scope, transaction =>
        {
            ChargeService.ValidateScope(transaction, scope);
            return Create(transaction, scope, input);
        }, cancellationToken);
    }

    /// <summary>
    /// 以固定產品域、教會主鍵及用量月份衍生跨程序穩定帳期 ID。鍵不包含金額、方案或商店，
    /// 因此同月重送不能建立第二張帳單；資料 adapter 使用同一純函式防止建立與讀回採用不同主鍵。
    /// 本方法不授權呼叫者、讀取資料或持有任何租戶狀態。
    /// </summary>
    /// <param name="scope">伺服器已驗證的教會與商店純值。</param>
    /// <param name="period">正式帳期月份。</param>
    /// <returns>同一教會及月份永久相同的帳期識別。</returns>
    public static Guid StableId(BillingTenantScope scope, BillingMonth period)
    {
        scope.Validate();
        _ = period.FirstDay();
        return DeterministicGuid.Create("goodshepherd.billing.cycle", scope.TenantId, period.Year, period.Month);
    }

    /// <summary>交易內先查唯一帳期再新增，資料庫必須用正式唯一鍵處理程序間競爭。</summary>
    internal static BillingCycleSnapshot Create(IBillingTransaction transaction, BillingTenantScope scope, BillingCycleInput input)
    {
        var id = StableId(scope, input.Period);
        if (transaction.FindCycle(id) is { } existing)
        {
            existing.Validate(scope, id);
            if (existing.Input.Period != input.Period)
                throw new InvalidOperationException("The billing authority returned a different period.");
            return existing;
        }

        var snapshot = new BillingCycleSnapshot(id, scope, input, id.ToString("N"));
        transaction.CreateCycle(snapshot);
        return snapshot;
    }
}
