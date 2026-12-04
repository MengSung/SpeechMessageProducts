/*
 * 檔案整體說明
 * 目的與定位：依 C-029 為好牧人開通案的核驗按鈕簽章，讓伺服器還原案件、內容版次、項目、單項版次與明確目標。
 * 主要功能與流程：固定 ASCII 格式與 HMAC-SHA256 綁定所有欄位，驗證整段簽章後才釋出不可變動作。外層 Webhook 及營運角色由呼叫端重驗。
 * 使用邊界與維護：由單一 Host 持有 32 位元組金鑰，組態不得寫入日誌。輸入上限小於 LINE 的 300 位元組限制，任何格式歧義皆拒絕。
 * 資源與驗證：工作資料限單次操作，金鑰複製由此物件持有並於關閉時清除。簽章操作與關閉互斥，簽章比對使用固定時間。離線專項涵蓋變造、限制及關閉。
 */
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>已驗簽的伺服器動作。單項版次用於限制此按鈕寫入時的前置狀態。</summary>
internal readonly record struct SignedVerificationAction(Guid ApplicationId, int ReviewVersion, VerificationItem Item, bool Verified,
    int ItemRevision);

/// <summary>Host 專用核驗動作簽章器，獨占金鑰複本並確定性清除。</summary>
internal sealed class VerificationPostbackSigner : IDisposable
{
    internal const string Prefix = "gs2verify=";
    private readonly object gate = new();
    private readonly byte[] key;
    private bool disposed;

    /// <summary>借入固定長度的部署金鑰並建立此 Host 專用複本。</summary>
    internal VerificationPostbackSigner(ReadOnlySpan<byte> signingKey)
    {
        if (signingKey.Length != 32) throw new ArgumentException("Invalid verification signing key.", nameof(signingKey));
        key = signingKey.ToArray();
    }

    /// <summary>簽章固定案件、兩種版次與目標值，保持 LINE postback 資料長度有界。</summary>
    internal string Sign(SignedVerificationAction action)
    {
        if (action.ApplicationId == Guid.Empty || action.ReviewVersion is < 1 or > 999_999_999 ||
            action.Item is < VerificationItem.IdentityAndName or > VerificationItem.AuthorizedRepresentative ||
            action.ItemRevision < 0)
            throw new ArgumentException("Invalid verification action.", nameof(action));
        string payload = FormattableString.Invariant(
            $"{Prefix}{action.ApplicationId:N}.{action.ReviewVersion}.{(int)action.Item + 1}.{action.ItemRevision}.{(action.Verified ? 1 : 0)}");
        return payload + "." + WebEncoders.Base64UrlEncode(ComputeMac(payload));
    }

    /// <summary>固定時間核對完整 MAC，再以嚴格的伺服器格式解析全部欄位。</summary>
    internal bool TryVerify(string? data, out SignedVerificationAction action)
    {
        action = default;
        if (data is null || data.Length < Prefix.Length + 84 || data.Length > Prefix.Length + 101 ||
            !data.StartsWith(Prefix, StringComparison.Ordinal) ||
            data.Any(c => c > 0x7f) || data[^44] != '.') return false;
        string payload = data[..^44];
        string encodedMac = data[^43..];
        byte[] supplied;
        try { supplied = WebEncoders.Base64UrlDecode(encodedMac); }
        catch (FormatException) { return false; }
        if (supplied.Length != 32 || WebEncoders.Base64UrlEncode(supplied) != encodedMac ||
            !CryptographicOperations.FixedTimeEquals(supplied, ComputeMac(payload)))
            return false;

        string[] parts = payload[Prefix.Length..].Split('.');
        if (parts.Length != 5 || !Guid.TryParseExact(parts[0], "N", out Guid application) || application == Guid.Empty ||
            application.ToString("N", CultureInfo.InvariantCulture) != parts[0] ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int version) ||
            version is < 1 or > 999_999_999 || version.ToString(CultureInfo.InvariantCulture) != parts[1] ||
            parts[2] is not ("1" or "2" or "3") ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int itemRevision) ||
            itemRevision.ToString(CultureInfo.InvariantCulture) != parts[3] ||
            parts[4] is not ("0" or "1"))
            return false;
        action = new SignedVerificationAction(application, version, (VerificationItem)(parts[2][0] - '1'), parts[4] == "1",
            itemRevision);
        return true;
    }

    /// <summary>以 Host 金鑰計算單筆短資料的 MAC，關閉後拒絕再使用。</summary>
    private byte[] ComputeMac(string payload)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(payload));
        }
    }

    /// <summary>釋放唯一擁有的金鑰複本，重複關閉保持冪等。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
