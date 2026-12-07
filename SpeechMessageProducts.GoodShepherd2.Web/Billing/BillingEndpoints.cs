/*
 * 檔案整體說明
 * 目的與定位：G4-1 本人付款讀取、F10 原單查證、虛擬帳號補繳及帳單聯絡人管理 HTTP 邊界。
 * 主要功能與流程：F6 取得本人與教會，權威服務重查同教會帳單、應收及原單狀態；
 * Unknown 或 timeout 只查同訂單。缺明示幣別、訂單關聯／金額不符時不入帳，不執行重送。
 * 使用邊界與維護：profile、金額、訂單及收件聯絡人由服務端指定；無權威 adapter 時 fail closed。綁定卡背景扣款不實作。
 * 傳輸及失敗：JSON/ID 有界、response no-store。銀行 exception 由共用安全告警捕捉，不回原交易細節或臆測拒絕。
 * 守門 Kestrel 模擬傳輸、CAS、缺幣別、原單重播及異教會隔離，不代表沙箱實機。
 */
using System.Text.Json.Serialization;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>把核定主機的帳務權威只提供本次已驗教會及本人。</summary>
internal static class BillingEndpoints
{
    /// <summary>只讀取得本人已保存帳單摘要，未知只顯示查詢狀態。</summary>
    private const string RouteRoot = "/api/billing";

    /// <summary>依同一根路由登錄 no-store 和 F6。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup(RouteRoot)
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        routes.MapGet("/current", (Delegate)ReadCurrentAsync);
        routes.MapPost("/bills/{billId:guid}/payment-status", (Delegate)CheckAsync);
        routes.MapPost("/bills/{billId:guid}/virtual-account", (Delegate)VirtualAccountAsync);
        routes.MapGet("/contacts", (Delegate)ContactsAsync);
        routes.MapPost("/contacts", (Delegate)ContactsAsync);
    }

    /// <summary>由已驗 F6 身分建立本次本人範圍。權威資料端另驗固定組織及財務能力。</summary>
    private static Actor? Scope(HttpContext context) =>
        context.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty
            ? new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name) : null;

    /// <summary>缺部署權威服務時回 503，不以不完整資料組成應收或銀行訂單。</summary>
    private static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    /// <summary>只顯示本人摘要。第一次開帳需帳期權威已存在，不能依 GET 自動新建帳單。</summary>
    private static async Task<IResult> ReadCurrentAsync(HttpContext context)
    {
        if (Scope(context) is not { } scope) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<IBillingReadStore>() is not { } bills) return Unavailable();
        var current = await bills.ReadMineAsync(scope, context.RequestAborted).ConfigureAwait(false);
        return ReadBill(current, scope);
    }

    /// <summary>只用本人已保存帳單及該次原商戶訂單續查；權威回應僅提供正規化狀態。</summary>
    private static async Task<IResult> CheckAsync(Guid billId, HttpContext context)
    {
        if (Scope(context) is not { } scope) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (billId == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IBillingReadStore>() is not { } bills) return Unavailable();
        var order = await bills.ReconcileOriginalAsync(scope, billId, context.RequestAborted).ConfigureAwait(false);
        return ReadBill(order, scope, billId);
    }

    /// <summary>補繳依固定組織的權威帳單。未知結果不可分配新帳號或提示再次付款。</summary>
    private static async Task<IResult> VirtualAccountAsync(Guid billId, HttpContext context)
    {
        if (Scope(context) is not { } scope) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (billId == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IVirtualAccountBilling>() is not { } service) return Unavailable();
        var account = await service.ReadOriginalAsync(scope, billId, context.RequestAborted).ConfigureAwait(false);
        if (account is not null && (account.BillId != billId || account.TenantId != scope.TenantId || account.ContactId != scope.ContactId))
            throw new InvalidOperationException("The virtual account belongs to a different invoice.");
        return account is null ? Results.Accepted() : Results.Ok(account);
    }

    /// <summary>比對權威回傳的本人、教會及原單，防止資料端錯置時發布私有帳務摘要。</summary>
    private static IResult ReadBill(BillingReadModel? bill, Actor scope, Guid? original = null)
    {
        if (bill is null) return Results.NotFound();
        if (bill.TenantId != scope.TenantId || bill.ContactId != scope.ContactId ||
            bill.BillId == Guid.Empty || (original.HasValue && bill.BillId != original))
            throw new InvalidOperationException("The billing projection is outside the current scope.");
        return Results.Ok(bill);
    }

    /// <summary>收件人設定只能在本人教會內編輯少數有效聯絡人，讀取與儲存各自重驗 F8。</summary>
    private static async Task<IResult> ContactsAsync(HttpContext context)
    {
        if (Scope(context) is not { } scope) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<IBillingContactAdministration>() is not { } contacts)
            return Unavailable();
        if (context.Request.Method == HttpMethods.Get)
        {
            if (!await contacts.CanReadAsync(scope, context.RequestAborted).ConfigureAwait(false))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await contacts.ReadAsync(scope, context.RequestAborted).ConfigureAwait(false);
            if (rows is null || rows.Count > 3)
                throw new InvalidOperationException("Invalid billing contacts projection.");
            var snapshot = rows.ToArray();
            var seen = new HashSet<Guid>();
            foreach (var row in snapshot)
            {
                if (row is null || row.TenantId != scope.TenantId || row.ContactId == Guid.Empty || !seen.Add(row.ContactId))
                    throw new InvalidOperationException("Invalid billing contact scope or identity.");
            }
            return Results.Ok(snapshot);
        }
        if (!await contacts.CanEditAsync(scope, context.RequestAborted).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var (input, failure) = await SettingsEndpoints.ReadEditAsync<BillingContactsInput>(context, 1024).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (input?.ContactIds is null || input.ContactIds.Count is < 1 or > 3 ||
            input.ContactIds.Any(id => id == Guid.Empty) || input.ContactIds.Distinct().Count() != input.ContactIds.Count)
            return Results.BadRequest();
        var saved = await contacts.SaveAsync(scope, input.ContactIds, context.RequestAborted).ConfigureAwait(false);
        return saved ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

}

/// <summary>同教會本人收費讀取與原單補查核心契約。權威層以固定主機 scope 及即時權限拒絕越界。</summary>
internal interface IBillingReadStore
{
    /// <summary>只讀本人同教會帳單，缺資料或無權限時回 null。</summary>
    Task<BillingReadModel?> ReadMineAsync(Actor actor, CancellationToken ct);

    /// <summary>只按權威已保存原商戶單號核對，同人同教會之外不接銀行。</summary>
    Task<BillingReadModel?> ReconcileOriginalAsync(Actor actor, Guid billId, CancellationToken ct);
}

/// <summary>供本人顯示的帳單及當下是否允許補繳。</summary>
/// <param name="BillId">已保存正式帳單唯一鍵。</param>
/// <param name="Period">臺北帳期月份標籤。</param>
/// <param name="Amount">核定應收金額與幣別。</param>
/// <param name="DueDate">依權威資料保存的截止日。</param>
/// <param name="Status">付款顯示狀態；不由使用者輸入推斷。</param>
/// <param name="CanUseVirtualAccount">只有經權威確定可補繳的原帳單持有。</param>
/// <param name="TenantId">權威回執的到期帳單教會主鍵，只在伺服器核對。</param>
/// <param name="ContactId">本回執所授權的正式聯絡人，只在伺服器核對。</param>
internal sealed record BillingReadModel(Guid BillId, string Period, Money Amount,
    DateOnly DueDate, string Status, bool CanUseVirtualAccount,
    [property: JsonIgnore] Guid TenantId, [property: JsonIgnore] Guid ContactId);

/// <summary>補繳讀回權威的固定原帳單虛擬帳號，不得在 Unknown 時發新的金流請求。</summary>
internal interface IVirtualAccountBilling
{
    /// <summary>重驗本次授權及同教會原案，只有既有可補繳狀態傳回有期限的資訊。</summary>
    Task<VirtualAccountReadback?> ReadOriginalAsync(Actor actor, Guid billId, CancellationToken ct);
}

/// <summary>同一正式帳單限定的補繳說明；不持有可跨教會的帳務憑證。</summary>
/// <param name="BillId">相符的原帳單 ID。</param>
/// <param name="BankCode">原銀行代碼。</param>
/// <param name="Account">本次權威回傳的補繳號碼，只存在本次本人回覆。</param>
/// <param name="ExpiresAt">權威期限，前端不得延長。</param>
/// <param name="TenantId">權威原帳單的已核實教會，JSON 忽略。</param>
/// <param name="ContactId">當次獲准閱覽的正式帳務聯絡人，JSON 忽略。</param>
internal sealed record VirtualAccountReadback(Guid BillId, string BankCode, string Account, DateTimeOffset ExpiresAt,
    [property: JsonIgnore] Guid TenantId, [property: JsonIgnore] Guid ContactId)
{
    /// <summary>輸出診斷時不展開虛擬帳號。</summary>
    public override string ToString() => nameof(VirtualAccountReadback);
}

/// <summary>只提供 F8 驗證後的有限帳務聯絡人資料。</summary>
internal interface IBillingContactAdministration
{
    /// <summary>即時核對當前 F8 讀取權。</summary>
    Task<bool> CanReadAsync(Actor scope, CancellationToken ct);
    /// <summary>即時核對當前 F8 更新權。</summary>
    Task<bool> CanEditAsync(Actor scope, CancellationToken ct);
    /// <summary>只保存屬同一教會且已驗為正式帳務聯絡人的 1 到 3 位聯絡人。</summary>
    Task<bool> SaveAsync(Actor scope, IReadOnlyList<Guid> contactIds, CancellationToken ct);
    /// <summary>以穩定身份及名稱讀取有限收件人，不發布私人其他教會資料。</summary>
    Task<IReadOnlyList<BillingContactRow>> ReadAsync(Actor scope, CancellationToken ct);
}
/// <summary>正式帳務聯絡人的摘要。</summary>
internal sealed record BillingContactRow(Guid ContactId, string DisplayName, [property: JsonIgnore] Guid TenantId);
/// <summary>只可指定有限正式識別集合的請求。</summary>
internal sealed record BillingContactsInput(IReadOnlyList<Guid> ContactIds);
