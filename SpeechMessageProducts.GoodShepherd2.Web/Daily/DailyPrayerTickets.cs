/*
檔案整體說明
目的與定位：G2-1 教會日常頁與 LIFF 代禱使用不同用途的短期票證，分別保護原頁面教會與原操作。
頁面在輸入資料前綁定目前教會，所有後續讀寫再驗；同一 LINE 主體換教會時不能把舊正文或名單帶入新教會。
主要功能與流程：核身後產生隨機作業 ID，以部署產品、組織、原 Messaging Channel、教會與
Contact 的固定 Data Protection 用途保護。再次核身取得同一 actor 才可取回該 ID。
使用邊界與維護：Host 擁有 Data Protection 環，服務不保存票證、正文、actor 或 HTTP 狀態。
原票最長十五分鐘，同票不得因選擇其他教會、換帳號或變更配置而成為新操作；端點仍須重新核身，
交易擁有者仍須驗權、判重與查回同一原案。拒絕不回顯票證、金鑰或其他人識別。
*/
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>以固定部署與當次 F6 actor 保護伺服器給定的原作業，沒有跨請求身分快照。</summary>
internal sealed class DailyPrayerTickets(IDataProtectionProvider provider, Guid organizationId, string channel)
{
    /// <summary>本產品固定的部署組織。端點建立正式範圍時不可使用 HTTP 值。</summary>
    internal Guid OrganizationId => organizationId;

    /// <summary>票證保護的部署 Channel；不是 request route 或表單欄位。</summary>
    internal string ChannelId => channel;

    /// <summary>以本次 actor 簽發一次意圖。對帳期間使用者仍須在有效票據內以同票重送。</summary>
    internal string Issue(LiffActor actor) => IssueTicket(actor, "prayer");

    /// <summary>輸入資料前建立當次頁面與教會的關聯。用途與代禱原操作分離。</summary>
    internal string IssueContext(LiffActor actor) => IssueTicket(actor, "context");

    /// <summary>只接受由同一 actor 在載入頁面時取得的 context 票，不能拿業務票替代。</summary>
    internal bool MatchesContext(LiffActor actor, string? ticket) => ReadTicket(actor, ticket, "context").HasValue;

    /// <summary>使用固定用途簽發十五分鐘的單次範圍，不留票證或 HttpContext。</summary>
    private string IssueTicket(LiffActor actor, string purpose)
    {
        if (organizationId == Guid.Empty || string.IsNullOrWhiteSpace(channel))
            throw new InvalidOperationException("代禱票證缺少固定部署。");
        return WebEncoders.Base64UrlEncode(Protector(actor, purpose).Protect(Guid.NewGuid().ToByteArray(),
            lifetime: TimeSpan.FromMinutes(15)));
    }

    /// <summary>只交付同原 actor 的有效原作業。異範圍、過期、格式或保護失敗一律回空。</summary>
    internal Guid? Read(LiffActor actor, string? ticket) => ReadTicket(actor, ticket, "prayer");

    /// <summary>僅取回與本次頁面或原作業指定用途一致的有效原識別。</summary>
    private Guid? ReadTicket(LiffActor actor, string? ticket, string purpose)
    {
        if (ticket is not { Length: > 0 and <= 2048 } || organizationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(channel))
            return null;
        try
        {
            var bytes = Protector(actor, purpose).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _);
            if (bytes.Length != 16)
                return null;
            var original = new Guid(bytes);
            return original != Guid.Empty ? original : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>跨教會、Contact、Channel 及部署使用不同保護用途。產物只在當次核發或解讀時借用。</summary>
    private ITimeLimitedDataProtector Protector(LiffActor actor, string purpose) => provider.CreateProtector(
        "GoodShepherd2.Daily.v2", purpose, organizationId.ToString("N"), channel,
        actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();
}
