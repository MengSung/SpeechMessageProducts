/*
檔案整體說明
目的與定位：G4-4 營運儀表板的即時 F8 授權轉接，將端點已驗證的 SpeechMessage Login 身分重新解析成目前有效的 GoodShepherd2 Contact，再交既有 IAccessPolicy 決定專用讀取權限。
主要功能與流程：每次呼叫核對固定產品、Login Channel、營運平台 Account、feature、Read 操作及 token 到期時間；以 F6 ILiffActorResolver 重新查本人目前教會及角色，必須仍屬部署固定的平台 Account，再由 F8 IAccessPolicy 重新查當前角色與 Tenant 級權限。
使用邊界與維護：不接受呼叫端傳入 Contact／Tenant 權限，也不讀取快取或保存 token、HttpContext、角色或 D365 連線。F6 resolver 與 F8 policy 各自借用其既有 Host owner；本類只在當次 async scope 保留不可變純值，完整 await 後即釋放。預期無有效平台身份或明確拒絕回 null；真實來源故障保留原例外，不能降級放行。
驗證方式：合成測試覆蓋錯平台、錯 Login Channel、過期 token、失效 Contact、非 Tenant 權限及允許的專用 Read，並斷言拒絕時不發布 Contact 證據。離線測試不代表 goodshepherd20 的角色權限或 LiveGS2 已讀回。
*/
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Dashboard;

/// <summary>以固定 F6 audience、目前產品 Contact 解析及既有 F8 policy 執行當次營運範圍授權。</summary>
/// <param name="actors">本次重新查本人與目前租戶的產品 F6 resolver。</param>
/// <param name="access">每次重新讀取目前角色與權限的共用 F8 policy。</param>
/// <param name="options">由 Host 啟動快照建立的固定 Login／Messaging Channel 對應。</param>
/// <param name="clock">主機權威 UTC 時鐘，用來拒絕已到期的 F6 證據。</param>
internal sealed class DashboardAccessAuthority(ILiffActorResolver actors, IAccessPolicy access,
    LiffOptions options, TimeProvider clock) : IDashboardAccessAuthority
{
    private const string Feature = "operations.dashboard";

    /// <summary>依本次已驗 sub 重查本人及 F8，任何 caller 範圍不符均在讀取儀表板快照前拒絕。</summary>
    /// <param name="request">端點固定部署產生的當次授權候選，不包含 caller 可指定 Contact。</param>
    /// <param name="ct">原 HTTP 取消訊號；F6 與 F8 均須完整等待其借用資源歸還。</param>
    /// <returns>固定查詢對應的即時 F8 決策與平台 Contact；預期拒絕回 null。</returns>
    public async Task<DashboardOperatorReadback?> AuthorizeAsync(DashboardOperatorRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!options.IsConfigured || request.Scope.Product != GoodShepherd2Product.Name ||
            request.Scope.OrganizationId == Guid.Empty || request.Scope.PlatformAccountId == Guid.Empty ||
            request.LoginChannelId != options.LoginChannelId ||
            request.Subject is not { Length: > 0 and <= 128 } subject || subject.Any(char.IsControl) ||
            request.ExpiresAt <= clock.GetUtcNow() || request.Feature != Feature ||
            request.Operation != AccessOperation.Read)
            return null;

        var identity = new LiffIdentity(subject, null, request.ExpiresAt);
        var actor = await actors.ResolveAsync(identity, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (actor is null || actor.ContactId == Guid.Empty || actor.TenantId != request.Scope.PlatformAccountId)
            return null;

        var policyActor = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var target = new DataScope(request.Scope.PlatformAccountId, null, null);
        var decision = await access.AuthorizeAsync(policyActor, Feature, AccessOperation.Read, target, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!decision.Allowed || decision.Scope != ScopeLevel.Tenant)
            return null;

        return new DashboardOperatorReadback(request, actor.ContactId, decision);
    }
}
