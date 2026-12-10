/*
檔案整體說明
目的與定位：供 G1-5 與 G1-7 從共用契約進行離線開發的邀請碼假服務。
主要功能與流程：以八碼隨機值發出測試邀請。記憶體以執行個體的獨立金鑰雜湊明碼與 LINE
主體，再依已驗 Channel、邀請保存的教會、原作業與原 Webhook 事件完成兌換、回讀或撤銷。也接受完整教會 scope 供離線呼叫者驗證。不同事件不能冒用同一作業讀回。現任管理員交接邀請七天到期，其餘十四天。第五次失敗起鎖十五分鐘。
使用邊界與維護：固定部署範圍由建立者負責。短鎖區內完成變更，不呼叫其他服務。邀請及
嘗試各有固定容量。邀請到期後只保留作業索引以防重發，沒有背景清理。擁有者在測試結束時 Dispose，
清空資料與金鑰。EventId、主體雜湊及邀請關聯最長保存到邀請到期，Dispose 時立即清除。此假服務的競爭及生命週期驗證只適用於單一程序，不提供正式持久性。
*/
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Invites;

/// <summary>有界、可控時鐘的一次性邀請記憶體假實作，只應由離線使用者建立與釋放。</summary>
public sealed class InMemoryInviteCodeService(Func<DateTimeOffset> utcNow) : IInviteCodeService, IDisposable
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int Capacity = 4096;
    private static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(15);
    private readonly object gate = new();
    private readonly Func<DateTimeOffset> clock = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> issuedByOperation = new();
    private readonly Dictionary<Guid, string> operations = new();
    private readonly Dictionary<(Guid Channel, string Subject), (int Count, DateTimeOffset Until)> failures = new();
    private readonly byte[] key = RandomBytes(32);
    private bool disposed;

    /// <summary>
    /// 在容量與已驗範圍內建立測試邀請，保存雜湊後才傳回明碼。交接限定現任管理員用途與正式發碼者，
    /// 原作業讀回比對完整命令，沿用已存期限，避免重試延長效期。
    /// </summary>
    public Task<IssuedInvite> IssueAsync(InviteIssueRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request is null || !Valid(request.Scope) || request.OperationId == Guid.Empty ||
            request.Purpose is not (InvitePurpose.Administrator or InvitePurpose.MemberBinding or InvitePurpose.ProxyRegistration) ||
            request.IssuerContactId == Guid.Empty || request.TargetContactId == Guid.Empty ||
            (request.Purpose == InvitePurpose.MemberBinding && request.TargetContactId is null) ||
            (request.IsAdministratorHandover &&
                (request.Purpose != InvitePurpose.Administrator || request.IssuerContactId is null)))
            throw new ArgumentException("發碼範圍或用途無效。", nameof(request));

        var now = clock();
        lock (gate)
        {
            Prepare(now, cancellationToken);
            if (issuedByOperation.TryGetValue(request.OperationId, out var saved))
            {
                if (!entries.TryGetValue(saved, out var existing) || existing.Request != request || existing.Revoked ||
                    existing.OperationId != Guid.Empty)
                    throw new InvalidOperationException("原發碼作業不可續用。");
                return Task.FromResult(new IssuedInvite(existing.Id, CodeFor(existing.Id), existing.ExpiresAt));
            }
            if (issuedByOperation.Count >= Capacity)
                throw new InvalidOperationException("離線邀請紀錄已達上限。");
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var id = Guid.NewGuid();
                var code = CodeFor(id);
                var digest = Digest(1, code);
                if (entries.ContainsKey(digest))
                    continue;
                var expiry = now.AddDays(request.IsAdministratorHandover ? 7 : 14);
                entries.Add(digest, new Entry(id, request, expiry));
                issuedByOperation.Add(request.OperationId, digest);
                return Task.FromResult(new IssuedInvite(id, code, expiry));
            }
            throw new InvalidOperationException("無法配置離線邀請碼。");
        }
    }

    /// <summary>以短鎖保護兌換與鎖定計數，同一已確認事件可回讀，其餘重放歸入一般拒絕。</summary>
    public Task<InviteRedemption?> RedeemAsync(InviteRedeemRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request is null || !ValidChannel(request.Scope) || request.OperationId == Guid.Empty || !ValidSubject(request.LineUserId))
            return Task.FromResult<InviteRedemption?>(null);

        var now = clock();
        lock (gate)
        {
            Prepare(now, cancellationToken);
            var subject = Digest(2, request.LineUserId);
            var bucket = (request.Scope.ChannelId, subject);
            var code = NormalizeCode(request.Code);
            var digest = code is null ? null : Digest(1, code);
            if (digest is not null && operations.TryGetValue(request.OperationId, out var saved) && saved == digest &&
                entries.TryGetValue(saved, out var previous) && ScopeMatches(previous.Request.Scope, request.Scope) &&
                previous.SubjectDigest == subject && previous.SourceWebhookEventId == request.SourceWebhookEventId)
                return Task.FromResult<InviteRedemption?>(previous.Receipt(request.LineUserId));

            if (failures.TryGetValue(bucket, out var failure) && failure.Count >= 5)
                return Task.FromResult<InviteRedemption?>(null);
            if (digest is not null && entries.TryGetValue(digest, out var entry) && ScopeMatches(entry.Request.Scope, request.Scope) &&
                !entry.Revoked && entry.OperationId == Guid.Empty && !operations.ContainsKey(request.OperationId))
            {
                operations.Add(request.OperationId, digest);
                entry.OperationId = request.OperationId;
                entry.SubjectDigest = subject;
                entry.SourceWebhookEventId = request.SourceWebhookEventId;
                failures.Remove(bucket);
                return Task.FromResult<InviteRedemption?>(entry.Receipt(request.LineUserId));
            }

            if (failures.Count == Capacity && failure.Count == 0)
                throw new InvalidOperationException("離線邀請失敗紀錄已達上限。");
            var attempts = failure.Count + 1;
            failures[bucket] = (attempts, attempts is 1 or 5 ? now.Add(AttemptWindow) : failure.Until);
            return Task.FromResult<InviteRedemption?>(null);
        }
    }

    /// <summary>只撤銷已授權範圍內仍未兌換的正式邀請。資料到期及清理仍由此假服務負責。</summary>
    public Task<bool> RevokeAsync(InviteScope scope, Guid inviteId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock();
        lock (gate)
        {
            Prepare(now, cancellationToken);
            foreach (var entry in entries.Values)
            {
                if (entry.Id != inviteId || entry.Request.Scope != scope || entry.OperationId != Guid.Empty)
                    continue;
                entry.Revoked = true;
                return Task.FromResult(true);
            }
        }
        return Task.FromResult(false);
    }

    /// <summary>在短鎖內停止接收新工作並清空獨立金鑰與所有記憶體紀錄。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            entries.Clear();
            issuedByOperation.Clear();
            operations.Clear();
            failures.Clear();
            Array.Clear(key, 0, key.Length);
        }
    }

    /// <summary>只在鎖內檢查擁有者狀態及期限，以有界清單清除到期紀錄與反向索引。</summary>
    private void Prepare(DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (disposed) throw new ObjectDisposedException(nameof(InMemoryInviteCodeService));
#else
        ObjectDisposedException.ThrowIf(disposed, this);
#endif
        List<string>? expired = null;
        foreach (var item in entries)
        {
            if (item.Value.ExpiresAt > now) continue;
            expired ??= new List<string>();
            expired.Add(item.Key);
        }
        if (expired is not null)
            foreach (var digest in expired)
            {
                operations.Remove(entries[digest].OperationId);
                entries.Remove(digest);
            }

        List<(Guid Channel, string Subject)>? ended = null;
        foreach (var item in failures)
        {
            if (item.Value.Until > now) continue;
            ended ??= new List<(Guid, string)>();
            ended.Add(item.Key);
        }
        if (ended is not null)
            foreach (var bucket in ended)
                failures.Remove(bucket);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>以不同用途位元隔離明碼與 LINE 主體，雜湊器在當次操作內釋放。</summary>
    private string Digest(byte kind, string value)
    {
        using var mac = new HMACSHA256(key);
        var bytes = new byte[value.Length + 1];
        try
        {
            bytes[0] = kind;
            Encoding.ASCII.GetBytes(value, 0, value.Length, bytes, 1);
            return Convert.ToBase64String(mac.ComputeHash(bytes));
        }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }

    /// <summary>以執行個體的獨立金鑰與原邀請 ID 導出固定八碼，以便測試原發碼續辦而不保留明碼。</summary>
    private string CodeFor(Guid id)
    {
        using var mac = new HMACSHA256(key);
        // 這個輸入固定 16 bytes，與兩種附用途前綴的文字雜湊輸入長度不同。
        var digest = mac.ComputeHash(id.ToByteArray());
        var chars = new char[8];
        try
        {
            for (var i = 0; i < chars.Length; i++)
                chars[i] = Alphabet[digest[i] & 31];
            return new string(chars);
        }
        finally
        {
            Array.Clear(digest, 0, digest.Length);
            Array.Clear(chars, 0, chars.Length);
        }
    }

    /// <summary>每次獨占系統亂數產生器，填滿指定的小型緩衝後即釋放。</summary>
    private static byte[] RandomBytes(int count)
    {
        using var random = RandomNumberGenerator.Create();
        var bytes = new byte[count];
        random.GetBytes(bytes);
        return bytes;
    }

    /// <summary>只接受八個受支援的 ASCII 字元，正規化 ASCII 小寫以共用同一雜湊鍵。</summary>
    private static string? NormalizeCode(string? code)
    {
        if (code is not { Length: 8 }) return null;
        foreach (var character in code)
        {
#if NETFRAMEWORK
            if (character > 127 || Alphabet.IndexOf(char.ToUpperInvariant(character)) < 0)
#else
            if (character > 127 || Alphabet.IndexOf(char.ToUpperInvariant(character), StringComparison.Ordinal) < 0)
#endif
                return null;
        }
        return code.ToUpperInvariant();
    }

    /// <summary>檢查已驗事件仍帶固定形狀的 LINE 主體，不把形狀當作核身。</summary>
    private static bool ValidSubject(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U') return false;
        for (var i = 1; i < value.Length; i++)
            if (value[i] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }

    /// <summary>發碼及撤銷需要完整正式範圍；新 Webhook 只有已驗 Channel 時另用 ValidChannel。</summary>
    private static bool Valid(InviteScope scope) => scope.ChurchId != Guid.Empty && ValidChannel(scope);

    /// <summary>只有持久邀請查詢才可補出空教會前置範圍，Channel 必須已由 Webhook resolver 驗證。</summary>
    private static bool ValidChannel(InviteScope scope) => scope.ChannelId != Guid.Empty;

    /// <summary>候選可不帶教會，但一旦呼叫端給定教會就必須與邀請正式 Lookup 完全相同。</summary>
    private static bool ScopeMatches(InviteScope stored, InviteScope requested) =>
        stored.ChannelId == requested.ChannelId &&
        (requested.ChurchId == Guid.Empty || stored.ChurchId == requested.ChurchId);

    /// <summary>在此執行個體的鎖內存活至到期的邀請，僅保留主體雜湊。</summary>
    private sealed class Entry(Guid id, InviteIssueRequest request, DateTimeOffset expiresAt)
    {
        /// <summary>供回讀或撤銷的正式識別。</summary>
        internal Guid Id { get; } = id;
        /// <summary>伺服器已授權的範圍和用途。</summary>
        internal InviteIssueRequest Request { get; } = request;
        /// <summary>到期後從兩份索引移除的截止時間。</summary>
        internal DateTimeOffset ExpiresAt { get; } = expiresAt;
        /// <summary>撤銷先於兌換時，保留拒絕狀態至到期。</summary>
        internal bool Revoked { get; set; }
        /// <summary>已確認兌換的原事件識別，只在鎖內寫一次。</summary>
        internal Guid OperationId { get; set; }
        /// <summary>已確認主體的執行個體雜湊，不保存明文。</summary>
        internal string? SubjectDigest { get; set; }
        /// <summary>已驗原 Webhook 識別，僅保留於本有界邀請列到期並移除。</summary>
        internal string? SourceWebhookEventId { get; set; }

        /// <summary>只在確認原主體後把本次輸入的 LINE 識別交給伺服器下游。</summary>
        internal InviteRedemption Receipt(string subject) =>
            new(Id, Request.Scope, Request.Purpose, subject, Request.TargetContactId)
            {
                OperationId = OperationId,
                SourceWebhookEventId = SourceWebhookEventId
            };
    }
}
