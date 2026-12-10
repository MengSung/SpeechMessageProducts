/*
 * 檔案整體說明
 *
 * 目的與定位：提供管理員邀請 API 所需的目前教會與 Channel 範圍，並實作 IAdminInviteCurrentScope。
 * 主要功能與流程：僅接受伺服器已驗證的 GoodShepherd2 Actor，以固定 goodshepherd20 組織建立 JobScope，
 * 呼叫 MenuJobChannelAuthority 重新讀取 F3 配發；成功後只交回不含 SDK 物件的 InviteScope 純值。
 * 使用邊界與維護：Actor 的 ChurchId 只能縮小本次 F3 查詢範圍，不能由呼叫端選 Channel 或變更固定產品、組織。
 * 本類不保存 request、租戶授權快照、Channel 或 SDK 連線，也不快取跨請求狀態；每次查詢使用既有短期租約。
 * 取消與失敗：進入 F3 查詢前及回傳前檢查原取消權杖。無有效配發回傳 null，實際 D365／租約故障保留原例外，
 * 並由 MenuJobChannelAuthority 所使用的租約 owner 負責標記故障與確定釋放。離線合成測試注入 SDK 歸屬錯誤、
 * 錯誤組織、取消及重複列，驗證不發布未核驗範圍且租約均回到基線。
 */
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>透過固定測試組織的 F3 權威查詢目前管理員邀請範圍，不保留任何跨請求授權狀態。</summary>
internal sealed class D365AdminInviteCurrentScope : IAdminInviteCurrentScope
{
    private readonly MenuJobChannelAuthority channels;

    /// <summary>借用由 Host 建立的 F3 Channel authority；本類不擁有或釋放其連線管理器。</summary>
    /// <param name="channels">會逐次取得短租約並核驗 goodshepherd20 身分、教會及目前 Channel 的 authority。</param>
    public D365AdminInviteCurrentScope(MenuJobChannelAuthority channels) =>
        this.channels = channels ?? throw new ArgumentNullException(nameof(channels));

    /// <summary>以 F6/F8 已驗的伺服器 Actor 重讀其目前 F3 Channel，僅返回同教會的純識別。</summary>
    /// <param name="actor">由登入與授權管線產生的 Actor；其教會只用作查詢範圍，不作 Channel 權威。</param>
    /// <param name="cancellationToken">當次 HTTP 請求的取消權杖，沿用至同步 SDK 操作的邊界。</param>
    /// <returns>唯一有效配發的教會及 Channel；身分形狀或配發不符時回傳 null。</returns>
    public Task<InviteScope?> ResolveAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.ContactId == Guid.Empty || actor.TenantId == Guid.Empty ||
            !string.Equals(actor.Product, GoodShepherd2Product.Name, StringComparison.Ordinal))
            return Task.FromResult<InviteScope?>(null);

        var scope = new JobScope(GoodShepherd2Product.Name,
            D365TenantApplicationAccountLookup.TestOrganizationId, actor.TenantId);
        var current = channels.ResolveCurrent(scope, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<InviteScope?>(current is { Id: var channelId } && channelId != Guid.Empty
            ? new InviteScope(actor.TenantId, channelId)
            : null);
    }
}
