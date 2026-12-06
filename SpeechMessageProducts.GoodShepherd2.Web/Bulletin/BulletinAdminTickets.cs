/*
檔案整體說明
目的與定位：G1-9 公告管理操作的短期票證，使草稿、發布與下架在回覆遺失時沿原伺服器事件續辦。
主要功能與流程：將伺服器配置的事件 GUID 與申請內容的 SHA-256 一併保護。部署組織、已驗教會和
操作者 Contact 限定票證用途。送回的命令須與原摘要一致，每次提交再驗當下的授權與正式資料。
使用邊界與維護：借用 Host 金鑰環，寫入票證最久十五分鐘，同一事件另簽發一小時唯讀票證。原始公告內容只存在本次請求。
清除計算摘要使用的暫存位元，沒有背景工作、租約或跨請求身分快取。失效、竄改、改內容或跨範圍回空。頁面憑據另用固定用途，只證明本頁開啟時的同一教會，效期一小時。
*/
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Liff.AspNetCore;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>借用固定部署金鑰環，票證只提供原作業識別。授權由提交服務各自重驗。</summary>
internal sealed class BulletinAdminTickets(IDataProtectionProvider protection, Guid organization, TimeProvider? clock = null)
{
    private const int PayloadSize = 48;

    /// <summary>配置正式原事件並綁定這次已驗教會、操作者及命令摘要。公告本文不進票證。</summary>
    internal BulletinOperationTickets Issue(LiffActor actor, BulletinAdminCommand command)
    {
        Span<byte> payload = stackalloc byte[PayloadSize];
        Guid.NewGuid().TryWriteBytes(payload[..16]);
        WriteDigest(command, payload[16..]);
        var bytes = payload.ToArray();
        var issuedAt = (clock ?? TimeProvider.System).GetUtcNow();
        return new BulletinOperationTickets(
            WebEncoders.Base64UrlEncode(ForActor(actor).Protect(bytes, issuedAt.AddMinutes(15))),
            WebEncoders.Base64UrlEncode(ForActor(actor, reconciliation: true).Protect(bytes, issuedAt.AddHours(1))));
    }

    /// <summary>核對票證用途、長度、期限與命令摘要，只有完全相符時才還原原事件。</summary>
    internal Guid? Read(LiffActor actor, BulletinAdminCommand command, string? ticket, bool reconciliation = false)
    {
        if (ticket is not { Length: > 0 and <= 512 })
            return null;
        try
        {
            var payload = ForActor(actor, reconciliation).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _);
            if (payload.Length != PayloadSize)
                return null;
            Span<byte> digest = stackalloc byte[32];
            WriteDigest(command, digest);
            var operation = new Guid(payload.AsSpan(0, 16));
            return operation != Guid.Empty && CryptographicOperations.FixedTimeEquals(digest, payload.AsSpan(16))
                ? operation : null;
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>標記本頁開啟時的權威教會與 Contact，讓同一登入從另一頁切換教會也會失配。</summary>
    internal string IssuePageContext(LiffActor actor) =>
        WebEncoders.Base64UrlEncode(ForPage(actor).Protect([1], TimeSpan.FromHours(1)));

    /// <summary>頁面憑據只比對 F6 當次範圍，讀寫仍獨立重驗 F8，失配不透露另一教會資訊。</summary>
    internal bool MatchesPageContext(LiffActor actor, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 512 })
            return false;
        try
        {
            return ForPage(actor).Unprotect(WebEncoders.Base64UrlDecode(ticket), out _) is [1];
        }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
    }

    /// <summary>以獨立用途隔離頁面與作業票證，維護原作業票證的格式和效期。</summary>
    private ITimeLimitedDataProtector ForPage(LiffActor actor) =>
        protection.CreateProtector("GoodShepherd2.BulletinAdminPage.v1", organization.ToString("N"),
            actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();

    /// <summary>用固定產品、作業類別及權威主體界線建立保護用途，不使用瀏覽器聲稱的教會。</summary>
    private ITimeLimitedDataProtector ForActor(LiffActor actor, bool reconciliation = false) =>
        protection.CreateProtector(reconciliation ? "GoodShepherd2.BulletinAdminReadback.v1" : "GoodShepherd2.BulletinAdmin.v1",
            organization.ToString("N"),
            actor.TenantId.ToString("N"), actor.ContactId.ToString("N")).ToTimeLimitedDataProtector();

    /// <summary>只將當次命令轉成有界位元序列，摘要完成或例外時都清除該份序列。</summary>
    private static void WriteDigest(BulletinAdminCommand command, Span<byte> destination)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(command);
        try { SHA256.HashData(bytes, destination); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

/// <summary>同一伺服器事件的送出與唯讀憑證，用途及期限各自隔離。</summary>
internal sealed record BulletinOperationTickets(string Ticket, string ReconciliationTicket)
{
    /// <summary>顯示固定型別，避免將原作業票證加入診斷。</summary>
    public override string ToString() => nameof(BulletinOperationTickets);
}
