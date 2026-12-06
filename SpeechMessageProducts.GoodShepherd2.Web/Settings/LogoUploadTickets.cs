/*
檔案整體說明
目的與定位：由 G1-6 Host 核發短期 Logo 上傳票證，讓逾時後可沿用同一伺服器作業識別。
主要功能與流程：借用 ASP.NET Core Data Protection，以固定用途、部署組織及當前教會和 Contact
隔離票證。有效期內只解出原作業與識別卡版號；竄改、過期、用途或主體不符一律拒絕。
使用邊界與維護：金鑰由 Host 管理，同一部署重啟須沿用金鑰環。每次只處理有界票證，不保存
租戶資料、請求或背景工作。票證提供重試關聯，權限、版本及實際提交仍須由 Host 與平台帳核對。
*/
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>伺服器核發的原作業和編輯版號，僅從成功驗證的同主體票證取出。</summary>
internal readonly record struct LogoUploadOperation(Guid Id, int ExpectedVersion);

/// <summary>僅借用部署金鑰環及組織設定，任何操作者的資料只留在單次處理。</summary>
/// <param name="provider">Host 持有並管理金鑰生命週期的資料保護 provider。</param>
/// <param name="organizationId">固定測試部署組織。不同組織使用獨立的票證用途。</param>
internal sealed class LogoUploadTickets(IDataProtectionProvider provider, Guid organizationId)
{
    private const int PayloadSize = 20;

    /// <summary>授權後核發票證。作業由伺服器產生，編輯版本為當前有效版本。</summary>
    internal string Issue(LiffActor actor, int expectedVersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var bytes = new byte[PayloadSize];
        Guid.NewGuid().TryWriteBytes(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), expectedVersion);
        return WebEncoders.Base64UrlEncode(ForActor(actor).Protect(bytes, TimeSpan.FromMinutes(30)));
    }

    /// <summary>在原主體及有效時間內解析作業。拒絕時不輸出任何票證或辨識資料。</summary>
    internal LogoUploadOperation? Read(LiffActor actor, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 2048 })
            return null;

        try
        {
            var bytes = ForActor(actor).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _);
            if (bytes.Length != PayloadSize)
                return null;
            var id = new Guid(bytes.AsSpan(0, 16));
            var version = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
            return id != Guid.Empty && version > 0 ? new LogoUploadOperation(id, version) : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>以固定用途及已驗證的身分作為金鑰用途範圍，不將資料留在服務欄位。</summary>
    private ITimeLimitedDataProtector ForActor(LiffActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentOutOfRangeException.ThrowIfEqual(organizationId, Guid.Empty);
        return provider.CreateProtector("GoodShepherd2.ChurchLogo.Upload.v1",
            organizationId.ToString("N"), actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();
    }
}
