/*
檔案整體說明
目的與定位：G2-1 代禱 LIFF 使用此短期票證來保留原操作鍵，避免回覆不明時建立新操作。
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

    /// <summary>以本次 actor 簽發一次意圖。對帳期間使用者仍須在有效票據內以同票重送。</summary>
    internal string Issue(LiffActor actor)
    {
        if (organizationId == Guid.Empty || string.IsNullOrWhiteSpace(channel))
            throw new InvalidOperationException("代禱票證缺少固定部署。");
        return WebEncoders.Base64UrlEncode(Protector(actor).Protect(Guid.NewGuid().ToByteArray(),
            lifetime: TimeSpan.FromMinutes(15)));
    }

    /// <summary>只交付同原 actor 的有效原作業。異範圍、過期、格式或保護失敗一律回空。</summary>
    internal Guid? Read(LiffActor actor, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 2048 } || organizationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(channel))
            return null;
        try
        {
            var bytes = Protector(actor).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _);
            return bytes.Length == 16 && new Guid(bytes) is var original && original != Guid.Empty ? original : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>跨教會、Contact、Channel 及部署使用不同保護用途。產物只在當次核發或解讀時借用。</summary>
    private ITimeLimitedDataProtector Protector(LiffActor actor) => provider.CreateProtector(
        "GoodShepherd2.Daily.Prayer.v1", organizationId.ToString("N"), channel,
        actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();
}
