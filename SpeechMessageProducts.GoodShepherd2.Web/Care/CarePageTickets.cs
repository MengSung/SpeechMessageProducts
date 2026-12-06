/*
檔案整體說明
目的與定位：保護好牧人 2.0 G2-3 關懷 LIFF 原頁面的教會及操作者範圍，即使同一 LINE 登入從
另一頁改選教會，舊頁也不能取到新教會清冊或送出原頁的結果。
主要功能與流程：權威清冊完整驗證後，以部署組織、原 Messaging Channel、F6 解析的教會與 Contact
建立獨立 Data Protection 用途，簽發十五分鐘的頁面票。後續請求重新核身及比對票證，F8 和指派授權
仍由正式擁有者逐次查驗。格式錯誤、竄改、過期及跨範圍皆回相同失配結果。
使用邊界與維護：借用 Host 的 Data Protection 金鑰環及可選的核發時鐘。只保留共同部署設定，
不保存 actor、票證、HTTP 狀態或業務資料，無連線、計時器、快取或背景資源。頁面票只用於隔離舊頁，
不作為寫入交易鍵，也不能替代其他用途票證。離線測試驗證教會、操作者、Channel、組織及效期的拒絕。
*/
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>簽發及比對只對固定部署與同一 F6 操作者有效的短期頁面票。</summary>
/// <param name="provider">Host 唯一持有的資料保護金鑰環。</param>
/// <param name="organizationId">可信部署組態的組織識別。</param>
/// <param name="channel">可信部署組態設定的原 Messaging Channel。</param>
/// <param name="clock">核發時計算 UTC 到期時間的來源，測試可注入固定時間。</param>
internal sealed class CarePageTickets(
    IDataProtectionProvider provider, Guid organizationId, string channel, TimeProvider? clock = null)
{
    /// <summary>原頁票只允許從指定 HTTP 標頭取得，重複值必須拒絕。</summary>
    internal const string HeaderName = "X-GS2-Care-Page";

    /// <summary>固定部署的組織識別，用來在查閱前對照資料擁有者的組織。</summary>
    internal Guid OrganizationId => organizationId;

    /// <summary>部署只接受 Host 已配置的非空組織與原 Channel。</summary>
    internal bool IsConfigured => organizationId != Guid.Empty && !string.IsNullOrWhiteSpace(channel);

    /// <summary>由端點在權威清冊完整驗證後核發，短期記號不授予任何業務權限。</summary>
    internal string Issue(LiffActor actor)
    {
        if (!IsConfigured || actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty)
            throw new InvalidOperationException("關懷頁面票缺少已驗的部署或操作者範圍。");

        return WebEncoders.Base64UrlEncode(Protector(actor)
            .Protect([1], (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(15)));
    }

    /// <summary>只核對目前已驗操作者、頁面用途及效期，任何失配均不應觸及關懷清冊或交易。</summary>
    internal bool Matches(LiffActor actor, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 512 } || !IsConfigured ||
            actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty)
            return false;

        try { return Protector(actor).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _) is [1]; }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
    }

    /// <summary>使用獨立用途及完整可信範圍隔離部署、教會、操作者和其他產品票證。</summary>
    private ITimeLimitedDataProtector Protector(LiffActor actor) =>
        provider.CreateProtector("GoodShepherd2.Care.Page.v1", organizationId.ToString("N"), channel,
            actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();
}
