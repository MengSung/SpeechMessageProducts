/*
檔案整體說明
目的與定位：提供 G1-6 現任教會管理員發起管理權交接的受保護 HTTP 入口，使用線 B 既有邀請碼服務及 F6、F8、F3 權威。
主要功能與流程：GET 先以已驗 LIFF Actor、教會級 F8 Create 及當前 F3 配發核對操作者，簽發十分鐘、綁定操作者／教會／Channel 的資料保護操作憑據。POST 重驗同一權威範圍後，將固定七天交接邀請命令交給持久邀請服務，待寫入完成再重驗權限及配發才回傳一次性邀請碼；接手者兌換並取得有效管理員資格前，此入口不移除原管理員。
信任邊界與生命週期：不接受請求本文提供的 Contact、教會、Channel、用途或效期；F6/F8/F3 解析由共用 Host 與線 B 權威負責。操作憑據只存在於 no-store 回應及單次 POST 標頭，不寫入 URL 或診斷。D365 租約、Data Protection 金鑰環及邀請持久狀態各由注入的 Host owner 管理，本檔不建立連線、快取、背景工作或持久資料。
失敗與驗證：缺失或失效的服務回 503，身份／權限／配發不符回 403，操作憑據限定十分鐘並與一般第二管理員發碼使用不同資料保護用途。取消沿用 RequestAborted；邀請服務負責原作業冪等、七天期限及單次兌換。Host 組合測試驗證用途隔離、同範圍發碼及重送；它不代替測試站資料讀回或 T01 實機驗收。
*/
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>管理員交接發碼入口；權限與 Channel 即時核對委派給既有第二管理員權威流程。</summary>
internal static class AdminHandoverEndpoints
{
    private const string OperationHeader = "X-Admin-Handover-Operation";
    private const string ProtectorPurpose = "GoodShepherd2.AdminHandover.Operation.v1";

    /// <summary>映射只供 LIFF 已驗操作者使用的憑據準備及交接邀請路由。</summary>
    /// <param name="endpoints">Lane B 所屬的 WebApplication endpoint builder。</param>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/onboarding/admin-handover/operation", PrepareAsync)
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/onboarding/admin-handover", IssueAsync)
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>只有已通過 F6、F8、F3 即時查核的同一 Actor 才可取得短期作業憑據。</summary>
    /// <param name="context">當次由 LIFF 驗證 filter 建立的請求內容。</param>
    /// <param name="protection">Host 管理的資料保護 provider。</param>
    /// <returns>十分鐘限時憑據或不含敏感資料的授權拒絕結果。</returns>
    private static async Task<IResult> PrepareAsync(HttpContext context, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (identity, rejection) = await SecondAdminEndpoints.ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (identity is null)
            return rejection!;

        var operationId = Guid.NewGuid().ToString("D");
        var operation = SecondAdminEndpoints.ForScope(protection, identity, ProtectorPurpose)
            .Protect(operationId, TimeSpan.FromMinutes(10));
        return Results.Json(new { operation });
    }

    /// <summary>以原作業重送七天單次邀請，並在公開明碼前重新確認同一 Actor 和目前配發。</summary>
    /// <param name="context">當次由 LIFF 驗證 filter 建立的請求內容。</param>
    /// <param name="protection">Host 管理的資料保護 provider。</param>
    /// <returns>成功時回傳原邀請碼與保存效期；權限或範圍改變時拒絕交付。</returns>
    private static async Task<IResult> IssueAsync(HttpContext context, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (identity, rejection) = await SecondAdminEndpoints.ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (identity is null)
            return rejection!;

        var headers = context.Request.Headers[OperationHeader];
        if (headers.Count != 1 || !SecondAdminEndpoints.TryReadOperation(protection, identity, headers[0],
                ProtectorPurpose, out var operationId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var invites = context.RequestServices.GetRequiredService<IInviteCodeService>();
        var request = InviteIssueRequest.ForAdministratorHandover(identity.Scope, operationId, identity.ContactId);
        var invite = await invites.IssueAsync(request, context.RequestAborted).ConfigureAwait(false);

        var (current, currentRejection) = await SecondAdminEndpoints.ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (current is null)
            return currentRejection!;
        if (current != identity)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (invite.InviteId == Guid.Empty || invite.Code is not { Length: 8 } ||
            !invite.Code.All(char.IsAsciiLetterOrDigit) || invite.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The administrator handover invitation could not be confirmed.");

        return Results.Json(new { code = invite.Code, expiresAt = invite.ExpiresAt });
    }
}
