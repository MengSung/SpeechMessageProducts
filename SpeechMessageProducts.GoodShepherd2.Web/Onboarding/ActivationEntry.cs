/*
 * 檔案整體說明
 * 目的與定位：提供 C-044 的 3a 啟用入口，讓宮格與核准通知共用經核身的正式案件查找。
 * 主要流程：先以固定 SpeechMessage Login Channel 核身，再按已驗申請人與可選的正式案件提示查詢。只發布相符案件的主鍵。
 * 信任與隔離：通知提示不能取得他案，沒有提示時查詢須有唯一核准案件；拒絕後不改以其他案件回應。查得的產品、本人及核准稽核須再檢查。
 * 資源與驗證：HTTP 回應禁止快取，查詢傳遞呼叫者取消並由既有 store 歸還租約。沒有使用者暫存、背景工作或獨立容器。以 Kestrel 合成雙人測試驗證交換提示遭拒。
 */
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>只接受已核身的申請人查找鍵與選填提示；資料層按產品及本人限制候選並拒絕多筆。</summary>
internal interface IActivationApplicationLookup
{
    /// <summary>回傳唯一且完整分離的核准候選，無符合者回 null，多筆時不得選任一案。</summary>
    Task<TenantApplication?> FindApprovedAsync(string applicantId, Guid? applicationId, CancellationToken cancellationToken);
}

/// <summary>將 LINE 宮格和通知的啟用操作導向相同的權威本人查詢。</summary>
internal static class ActivationEntry
{
    /// <summary>重用固定組織的案件存放層。測試可在 Host 內換成自己的合成查詢。</summary>
    internal static void Add(IServiceCollection services) =>
        services.TryAddSingleton<IActivationApplicationLookup, D365TenantApplicationStore>();

    /// <summary>只註冊唯讀入口，付款提交和結果查詢維持既有單次授權。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/onboarding/activate/entry", ResolveAsync);

    /// <summary>以核身結果選取候選並重驗本人。任何提供的 GUID 只能縮小查找範圍。</summary>
    private static async Task<IResult> ResolveAsync(HttpContext context, IConfiguration configuration,
        LiffIdTokenVerifier verifier, IActivationApplicationLookup lookup)
    {
        context.Response.Headers.CacheControl = "no-store";
        var applicant = await ApplyEndpoints.VerifyApplicantAsync(context, configuration, verifier).ConfigureAwait(false);
        if (applicant.Result is not null) return applicant.Result;
        if (applicant.Identity is not { } identity) return Results.Unauthorized();

        Guid? hint = null;
        var query = context.Request.Query;
        if (query.TryGetValue("applicationId", out var values))
        {
            if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out Guid id) || id == Guid.Empty)
                return Results.BadRequest();
            hint = id;
        }

        var application = await lookup.FindApprovedAsync(identity.UserId, hint, context.RequestAborted).ConfigureAwait(false);
        if (application is null || application.Id == Guid.Empty || hint is { } expected && application.Id != expected ||
            application.Product != GoodShepherd2Product.Name ||
            !string.Equals(application.ApplicantLineUserId, identity.UserId, StringComparison.Ordinal) ||
            application.Status != ApplicationStatus.Approved || !application.VerificationChecklist.IsComplete ||
            application.ReviewerContactId is null || application.ReviewedAtUtc is null)
            return Results.NotFound();

        return Results.Json(new { applicationId = application.Id });
    }
}
