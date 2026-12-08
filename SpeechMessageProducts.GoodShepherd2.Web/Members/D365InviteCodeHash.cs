/*
檔案整體說明
目的與定位：G1-7 邀請碼及使用者鎖定紀錄的純密碼學工具，不連線、不保存邀請明碼或 LINE userId。
主要功能與流程：由 CSPRNG 產生八碼候選；同一邀請碼以固定產品域 salt 與 200,000 次 PBKDF2
計算 32-byte 查詢摘要，輸出 64 位十六進位，
可作 `new_codehash` Active 鍵。鎖定摘要以不同固定域 SHA-256 對 canonical LINE userId 雜湊。
使用邊界與維護：邀請碼只有 40-bit 隨機外觀，資料庫只存慢雜湊；Host 需在雜湊前檢查鎖定，限制線上猜測。
發碼作業必須將明碼以受保護形式供同一作業續辦，不能由公開 OperationId 推導碼值。
輸入 byte buffer、隨機暫存與 PBKDF2 輸出在每次呼叫結束清除，沒有快取或長期可變狀態。
驗證方式：合成測試檢查碼值隨機性、格式、正規化及不同使用者的雜湊隔離。
*/
using System;
using System.Security.Cryptography;
using System.Text;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>為可查詢 D365 索引提供慢雜湊，明碼只在單次發碼或兌換呼叫中短暫存在。</summary>
internal static class D365InviteCodeHash
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int HashIterations = 200_000;
    private static readonly byte[] CodeSalt = Encoding.ASCII.GetBytes("GS2.Invite.Code.Index.v1");
    private static readonly byte[] SubjectSalt = Encoding.ASCII.GetBytes("GS2.Invite.Subject.Lockout.v1\0");

    /// <summary>以拒絕取樣產生均勻的八碼候選，不以可見作業識別衍生兌換憑證。</summary>
    internal static string DeriveCode(InviteIssueRequest request, int collisionAttempt)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OperationId == Guid.Empty || request.Scope.ChurchId == Guid.Empty ||
            request.Scope.ChannelId == Guid.Empty || collisionAttempt is < 0 or > 7)
            throw new ArgumentException("邀請碼原作業或範圍無效。", nameof(request));

        Span<byte> random = stackalloc byte[8];
        var characters = new char[8];
        try
        {
            var index = 0;
            while (index < characters.Length)
            {
                RandomNumberGenerator.Fill(random);
                foreach (var value in random)
                {
                    if (value >= 224)
                        continue;
                    characters[index++] = Alphabet[value & 31];
                    if (index == characters.Length)
                        break;
                }
            }
            return new string(characters);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(random);
            Array.Clear(characters, 0, characters.Length);
        }
    }

    /// <summary>計算 canonical 八碼的 64 字元摘要；任何格式錯誤皆拒絕，不回傳較弱 fallback。</summary>
    internal static string HashCode(string? code)
    {
        if (Normalize(code) is not { } normalized)
            throw new ArgumentException("邀請碼格式無效。", nameof(code));
        var input = Encoding.ASCII.GetBytes(normalized);
        byte[] digest;
        try
        {
            digest = Rfc2898DeriveBytes.Pbkdf2(input, CodeSalt, HashIterations,
                HashAlgorithmName.SHA256, 32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }

        try { return Convert.ToHexString(digest); }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }

    /// <summary>在單次查詢中以固定域雜湊 canonical LINE userId，不保留或寫入原識別。</summary>
    internal static string HashSubject(string? lineUserId)
    {
        if (!IsLineUser(lineUserId))
            throw new ArgumentException("LINE 主體格式無效。", nameof(lineUserId));
        var user = Encoding.ASCII.GetBytes(lineUserId!);
        var input = new byte[SubjectSalt.Length + user.Length];
        byte[]? digest = null;
        try
        {
            Buffer.BlockCopy(SubjectSalt, 0, input, 0, SubjectSalt.Length);
            Buffer.BlockCopy(user, 0, input, SubjectSalt.Length, user.Length);
            digest = SHA256.HashData(input);
            return Convert.ToHexString(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(user);
            CryptographicOperations.ZeroMemory(input);
            if (digest is not null)
                CryptographicOperations.ZeroMemory(digest);
        }
    }

    /// <summary>只接受不易混淆的固定八碼 ASCII alphabet，字母小寫折成同一 canonical code。</summary>
    internal static string? Normalize(string? code)
    {
        if (code is not { Length: 8 })
            return null;
        var normalized = code.ToUpperInvariant();
        foreach (var character in normalized)
            if (!char.IsAscii(character) || Alphabet.IndexOf(character, StringComparison.Ordinal) < 0)
                return null;
        return normalized;
    }

    /// <summary>形狀檢查不等於身分核驗，呼叫端仍須來自 LINE 已驗事件或 F6 actor。</summary>
    internal static bool IsLineUser(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U')
            return false;
        for (var index = 1; index < value.Length; index++)
            if (value[index] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}
