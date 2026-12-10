/*
檔案整體說明
目的與定位：供 G1-7 的受信任入口保存已核對的教會、Channel 與伺服器送審作業識別。
主要功能與流程：核發端先完成教會配發驗證，再以固定部署及已驗 LIFF 主體保護短期票證。
送審端重新核身後可沿原票證取回同一作業。代註冊續作票證另保護已驗 ProxyRegistration 邀請、原 Webhook 事件及 OperationId，供 LIFF 表單將同一業務意圖送交持久交易 owner。兩種票證有效期最多十五分鐘，且不超過核發時的身分期限。
使用邊界與維護：Host 管理 Data Protection 金鑰，測試站重啟須沿用部署專用的金鑰環。
本類只保留部署選項、時鐘及金鑰提供者，主體、票證及解出的識別僅在單次操作存在。
異人、異部署、過期及竄改時回空。票證解析後，保存草稿的服務仍須重新驗證實際配發與身分。
*/
using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Buffers;
using System.Text;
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
    private const byte InvitePayloadVersion = 1;
    private const int InvitePayloadHeaderSize = 67;
    private const int MaximumWebhookEventIdLength = 128;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly SearchValues<char> LineUserHex = SearchValues.Create("0123456789abcdef");

    /// <summary>僅由已驗證教會配發及本人身分的伺服器端呼叫，輸入不得直接取自未查證的表單。</summary>
    internal string Issue(InviteScope verifiedScope, LiffIdentity identity)
    {
        var now = clock.GetUtcNow();
        if (verifiedScope.ChurchId == Guid.Empty || verifiedScope.ChannelId == Guid.Empty || !IdentityValid(identity, now))
            throw new InvalidOperationException("無法確認送審票證的範圍。");
        return Protect(verifiedScope, identity, now);
    }

    /// <summary>
    /// 只為原 Webhook 已驗證且尚待用途交易完成的 ProxyRegistration 回執核發 LIFF 續作票證。
    /// 票證資料使用獨立 Data Protection 用途，綁定固定部署與原 LINE 主體，保存原邀請、範圍、OperationId 及 Webhook 事件識別。
    /// </summary>
    /// <param name="redemption">邀請資料 owner 回傳、用途為 ProxyRegistration 且尚未消耗的原事件回執。</param>
    /// <returns>最多十五分鐘且不超過部署身分期限的 Base64Url 密文。</returns>
    internal string IssueInvite(InviteRedemption redemption)
    {
        var now = clock.GetUtcNow();
        if (organizationId == Guid.Empty || !liff.IsConfigured || redemption is null ||
            redemption.Purpose != InvitePurpose.ProxyRegistration || redemption.InviteId == Guid.Empty ||
            redemption.Scope.ChurchId == Guid.Empty || redemption.Scope.ChannelId == Guid.Empty ||
            redemption.TargetContactId.HasValue || redemption.OperationId == Guid.Empty ||
            !IsLineSubject(redemption.LineUserId) || !IsValidWebhookEventId(redemption.SourceWebhookEventId))
            throw new InvalidOperationException("無法確認代註冊續作票證的原邀請範圍。");

        byte[] eventBytes;
        try
        {
            eventBytes = StrictUtf8.GetBytes(redemption.SourceWebhookEventId!);
        }
        catch (EncoderFallbackException exception)
        {
            throw new InvalidOperationException("原 Webhook 事件識別格式無效。", exception);
        }

        var payload = new byte[InvitePayloadHeaderSize + eventBytes.Length];
        try
        {
            payload[0] = InvitePayloadVersion;
            redemption.Scope.ChurchId.TryWriteBytes(payload.AsSpan(1, 16));
            redemption.Scope.ChannelId.TryWriteBytes(payload.AsSpan(17, 16));
            redemption.InviteId.TryWriteBytes(payload.AsSpan(33, 16));
            redemption.OperationId.TryWriteBytes(payload.AsSpan(49, 16));
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(65, 2), (ushort)eventBytes.Length);
            eventBytes.CopyTo(payload.AsSpan(InvitePayloadHeaderSize));

            var protectedBytes = ForInviteSubject(redemption.LineUserId).Protect(payload, now.AddMinutes(15));
            try
            {
                return WebEncoders.Base64UrlEncode(protectedBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(eventBytes);
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    /// <summary>
    /// 依同一 LIFF 身分還原短期 ProxyRegistration 續作回執。未知格式、異人、異部署、到期、竄改或欄位不完整均回空，
    /// 不把密文、邀請識別或事件資料寫入診斷。D365 owner 仍須重新讀取及驗證邀請列與原 Channel 配發。
    /// </summary>
    /// <param name="identity">本次由固定 Login Channel 驗證的 LIFF 身分。</param>
    /// <param name="ticket">由 webhook 事件 owner 核發的有界密文。</param>
    /// <returns>與原事件相同的用途回執；不符合時為 null。</returns>
    internal InviteRedemption? ReadInvite(LiffIdentity identity, string? ticket)
    {
        if (ticket is not { Length: > 0 and <= 2048 } || !IdentityValid(identity, clock.GetUtcNow()))
            return null;

        byte[]? payload = null;
        try
        {
            payload = ForInviteSubject(identity.UserId).Unprotect(WebEncoders.Base64UrlDecode(ticket), out var expiry);
            var now = clock.GetUtcNow();
            if (expiry <= now || identity.ExpiresAt <= now || payload.Length < InvitePayloadHeaderSize ||
                payload.Length > InvitePayloadHeaderSize + MaximumWebhookEventIdLength ||
                payload[0] != InvitePayloadVersion)
                return null;

            var eventLength = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(65, 2));
            if (eventLength is < 1 or > MaximumWebhookEventIdLength ||
                payload.Length != InvitePayloadHeaderSize + eventLength)
                return null;

            var church = new Guid(payload.AsSpan(1, 16));
            var channel = new Guid(payload.AsSpan(17, 16));
            var inviteId = new Guid(payload.AsSpan(33, 16));
            var operationId = new Guid(payload.AsSpan(49, 16));
            var sourceEvent = StrictUtf8.GetString(payload.AsSpan(InvitePayloadHeaderSize, eventLength));
            if (church == Guid.Empty || channel == Guid.Empty || inviteId == Guid.Empty || operationId == Guid.Empty ||
                !IsValidWebhookEventId(sourceEvent))
                return null;

            return new InviteRedemption(inviteId, new InviteScope(church, channel),
                InvitePurpose.ProxyRegistration, identity.UserId, null)
            {
                OperationId = operationId,
                SourceWebhookEventId = sourceEvent
            };
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
        catch (DecoderFallbackException) { return null; }
        finally
        {
            if (payload is not null)
                CryptographicOperations.ZeroMemory(payload);
        }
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
        IsLineSubject(subject) &&
        identity.ExpiresAt > now;

    /// <summary>建立與普通送審票證分離的用途保護器，避免一種票證被另一種入口解讀。</summary>
    private ITimeLimitedDataProtector ForInviteSubject(string subject) =>
        provider.CreateProtector("GoodShepherd2.Registration.ProxyInvite.v1", organizationId.ToString("N"),
            liff.LoginChannelId, liff.MessagingChannelKey, subject).ToTimeLimitedDataProtector();

    /// <summary>部署及主體是票證用途的一部分，僅在當次核發或解讀時取得保護器。</summary>
    private ITimeLimitedDataProtector ForSubject(string subject) =>
        provider.CreateProtector("GoodShepherd2.Registration.Submission.v1", organizationId.ToString("N"),
            liff.LoginChannelId, liff.MessagingChannelKey, subject).ToTimeLimitedDataProtector();

    /// <summary>LINE 主體只接受伺服器登入或原 Webhook 已驗證後的固定 canonical 形狀。</summary>
    private static bool IsLineSubject(string? subject) =>
        subject is { Length: 33 } && subject[0] == 'U' &&
        subject.AsSpan(1).IndexOfAnyExcept(LineUserHex) < 0;

    /// <summary>原事件識別只用於重播對帳，限長且不含空白或控制字元。</summary>
    private static bool IsValidWebhookEventId(string? eventId) =>
        eventId is { Length: >= 1 and <= MaximumWebhookEventIdLength } &&
        !eventId.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));
}
