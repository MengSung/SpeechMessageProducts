/*
檔案整體說明
目的與定位：供 G1-7 的受信任入口保存已核對的教會、Channel 與伺服器送審作業識別。
主要功能與流程：核發端先完成教會配發驗證，再以固定部署及已驗 LIFF 主體保護短期票證。
送審端重新核身後可沿原票證取回同一作業。有效期最多十五分鐘，且不超過核發時的身分期限。
使用邊界與維護：Host 管理 Data Protection 金鑰，測試站重啟須沿用部署專用的金鑰環。
本類只保留部署選項、時鐘及金鑰提供者，主體、票證及解出的識別僅在單次操作存在。
異人、異部署、過期及竄改時回空。票證解析後，保存草稿的服務仍須重新驗證實際配發與身分。
*/
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>驗證後的送審範圍及原作業，供同一次請求保存待審草稿。</summary>
/// <param name="Scope">伺服器確認的教會及正式 Channel。</param>
/// <param name="OperationId">核發時生成，原票證重送沿用。</param>
internal sealed record RegistrationSubmissionOperation(InviteScope Scope, Guid OperationId);

/// <summary>借用 Host 金鑰環與固定 LIFF 映射來保護同一次業務意圖。</summary>
internal sealed class RegistrationSubmissionTickets(IDataProtectionProvider provider, Guid organizationId,
    LiffOptions liff, TimeProvider clock)
{
    private const int PayloadSize = 48;

    /// <summary>僅由已驗證教會配發及本人身分的伺服器端呼叫，輸入不得直接取自未查證的表單。</summary>
    internal string Issue(InviteScope verifiedScope, LiffIdentity identity)
    {
        var now = clock.GetUtcNow();
        if (verifiedScope.ChurchId == Guid.Empty || verifiedScope.ChannelId == Guid.Empty || !IdentityValid(identity, now))
            throw new InvalidOperationException("無法確認送審票證的範圍。");
        return Protect(verifiedScope, identity, now);
    }

    /// <summary>只接受已驗證的主體與同部署配發，保護同作業的正式識別。</summary>
    private string Protect(InviteScope verifiedScope, LiffIdentity identity, DateTimeOffset now)
    {
        var deadline = now.AddMinutes(15);
        var bytes = new byte[PayloadSize];
        verifiedScope.ChurchId.TryWriteBytes(bytes);
        verifiedScope.ChannelId.TryWriteBytes(bytes.AsSpan(16));
        Guid.NewGuid().TryWriteBytes(bytes.AsSpan(32));
        return WebEncoders.Base64UrlEncode(ForSubject(identity.UserId).Protect(bytes,
            identity.ExpiresAt < deadline ? identity.ExpiresAt : deadline));
    }

    /// <summary>長時間配發讀取回來後，用同一次時刻再次確認身分仍有效才核發票證。</summary>
    internal string? IssueIfCurrent(InviteScope verifiedScope, LiffIdentity identity)
    {
        var now = clock.GetUtcNow();
        return IdentityValid(identity, now) ? Protect(verifiedScope, identity, now) : null;
    }

    /// <summary>已核身主體只能解析自己的票證。拒絕時不交付識別，也不回顯來源值。</summary>
    internal RegistrationSubmissionOperation? Read(LiffIdentity identity, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 2048 } || !IdentityValid(identity, clock.GetUtcNow()))
            return null;

        try
        {
            var bytes = ForSubject(identity.UserId).Unprotect(WebEncoders.Base64UrlDecode(ticket), out var expiry);
            var now = clock.GetUtcNow();
            if (bytes.Length != PayloadSize || expiry <= now || identity.ExpiresAt <= now)
                return null;
            var church = new Guid(bytes.AsSpan(0, 16));
            var channel = new Guid(bytes.AsSpan(16, 16));
            var operation = new Guid(bytes.AsSpan(32, 16));
            return church == Guid.Empty || channel == Guid.Empty || operation == Guid.Empty
                ? null : new RegistrationSubmissionOperation(new InviteScope(church, channel), operation);
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    /// <summary>核對固定部署及合乎 LINE 形狀的當次身分，期限使用同一 Host UTC 時鐘。</summary>
    private bool IdentityValid(LiffIdentity? identity, DateTimeOffset now) =>
        organizationId != Guid.Empty && liff.IsConfigured && identity is { UserId: { Length: 33 } subject } &&
        subject[0] == 'U' && subject.Skip(1).All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        identity.ExpiresAt > now;

    /// <summary>部署及主體是票證用途的一部分，僅在當次核發或解讀時取得保護器。</summary>
    private ITimeLimitedDataProtector ForSubject(string subject) =>
        provider.CreateProtector("GoodShepherd2.Registration.Submission.v1", organizationId.ToString("N"),
            liff.LoginChannelId, liff.MessagingChannelKey, subject).ToTimeLimitedDataProtector();
}
