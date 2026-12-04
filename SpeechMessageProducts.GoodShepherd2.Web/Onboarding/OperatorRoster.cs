/*
 * 檔案整體說明
 * 目的與定位：將 G1-2 Core 的審核角色檢查轉接至 F8 即時權限 policy，固定使用 Host 設定的平台 account、GoodShepherd2 產品與營運審核 feature。
 * 主要功能與流程：每次呼叫以 F9 已解析的 Contact ID 建立當次 Actor 和 tenant-only DataScope，重新呼叫 IAccessPolicy。只有明確 Allowed 且範圍為 Tenant 才通過，空 Contact、Self／Group 範圍與預期拒絕一律 fail closed。
 * 信任與隔離：平台 account、產品及 feature 只由組合根設定，不讀 postback、LIFF、路由或申請資料；Contact ID 只在當次 webhook 操作使用，不快取角色或 Actor。
 * 資源與失敗：F8 policy 獨占每次 Dataverse lease，Web adapter 不保存 SDK／Entity，不建立背景工作；取消與真正 SDK 故障原樣傳遞，交由現有診斷邊界處理。
 * 驗證方式：Core ReviewServiceTests 以合成 roster 保護拒絕順序；Web 測試須再以真實 IAccessPolicy 接線及合成 SDK 驗 scope。此離線 adapter 不代表線 C 平台角色建立或 U1 手機驗收。
 */
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>依伺服器固定平台範圍即時判斷 F8 營運審核角色，不保存跨請求權限。</summary>
internal sealed class OperatorRoster : IReviewOperatorRoster
{
    private readonly IAccessPolicy accessPolicy;
    private readonly Guid platformTenantId;
    private readonly string product;
    private readonly string feature;

    /// <summary>建立固定平台審核範圍；scope 與 feature 無效時在 Host 組裝階段失敗。</summary>
    internal OperatorRoster(IAccessPolicy accessPolicy, Guid platformTenantId, string product, string feature)
    {
        this.accessPolicy = accessPolicy ?? throw new ArgumentNullException(nameof(accessPolicy));
        if (platformTenantId == Guid.Empty) throw new ArgumentException("Platform account is required.", nameof(platformTenantId));
        if (!ValidProduct(product) || feature != GoodShepherd2OnboardingFeatures.Review)
            throw new ArgumentException("F8 feature scope is invalid.");
        this.platformTenantId = platformTenantId;
        this.product = product;
        this.feature = feature;
    }

    /// <summary>每案依 F8 即時撤權結果重新授權；只接受整個固定平台 Tenant scope。</summary>
    public async Task<bool> IsOperatorAsync(Guid contactId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (contactId == Guid.Empty) return false;
        var actor = new Actor(contactId, platformTenantId, product);
        var target = new DataScope(platformTenantId, null, null);
        AccessDecision decision = await accessPolicy.AuthorizeAsync(actor, feature, AccessOperation.Update,
            target, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return decision.Allowed && decision.Scope == ScopeLevel.Tenant;
    }

    /// <summary>只允許固定 ASCII product 識別，不讓 caller 文字決定組織或功能授權。</summary>
    private static bool ValidProduct(string? value) => value is { Length: >= 1 and <= 32 } &&
        IsAsciiLetter(value[0]) && value.All(character => IsAsciiLetter(character) || character is >= '0' and <= '9' or '_');

    /// <summary>只接受 ASCII 英文字母作識別碼字元，避免文化相依字元進入固定 F8 scope。</summary>
    private static bool IsAsciiLetter(char character) => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}
