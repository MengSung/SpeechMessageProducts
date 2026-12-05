/*
 * 檔案整體說明
 * 目的與定位：C-040 專用憑證 owner，以獨立 Host 金鑰重建固定平台首張卡的 F9 明文憑證。
 * 主要功能與流程：HMAC-SHA256 綁定正式審核 ID、組織、平台、T00、正式案件與審核種類。F9 必須另外確認用途與範圍、既存摘要及效期。
 * 使用邊界與維護：只接受組合根傳入的固定頻道與 32 位元組配置，缺席時不提供恢復服務。用途前綴與核驗金鑰各自獨立，沒有預設秘密或記錄輸出。
 * 資源與失敗：以 stack buffer 解碼並立即清除原位元組。Host 擁有唯一金鑰複本，停止排空 F9 後 Dispose，計算與關閉互斥。明文輸出由當次 F9 作業清除。
 * 驗證方式：離線測試在合成資料庫中確認原待決憑證可重建，過期、錯版、跨範圍或摘要不符時不得送出。
 */
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Approvals;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>將平台專用配置轉為可重建 F9 憑證的 Host 密碼學 owner。</summary>
internal sealed class PlatformApprovalCardProtector : IPlatformApprovalCardProtector, IDisposable
{
    /// <summary>只由 Host 設定提供。與 C-029 的核驗金鑰有不同用途與生命週期。</summary>
    internal const string SigningKey = "GoodShepherd2:Onboarding:ApprovalCardRecoveryKey";
    private readonly object gate = new();
    private readonly string channel;
    private readonly byte[] key;
    private bool disposed;

    /// <summary>讀取標準 32 位元組配置，輸入緩衝在任何出口清除，只保留此實例的複本。</summary>
    internal PlatformApprovalCardProtector(IConfiguration configuration, string channel)
    {
        this.channel = channel;
        Span<byte> decoded = stackalloc byte[32];
        try
        {
            string? value = configuration[SigningKey];
            if (value is not { Length: 44 } || !Convert.TryFromBase64String(value, decoded, out int count) ||
                count != decoded.Length)
                throw new InvalidOperationException("Invalid platform approval card signing configuration.");
            key = decoded.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }

    /// <summary>以固定格式隔離各 Host 範圍及事件。輸出只交給已核對平台用途的 F9，不在此保存。</summary>
    public void Derive(Guid organizationId, Guid approvalId, ApprovalRequest request, Span<byte> credential)
    {
        string scope = FormattableString.Invariant(
            $"GoodShepherd2/platform-approval/v1/{organizationId:N}/{request.TenantId:N}/{channel}/{request.Type}/{request.SubjectEntity}/{request.SubjectId:N}/{request.ApproverFeature}/{approvalId:N}");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(scope), credential);
        }
    }

    /// <summary>排空工作後確定覆寫唯一持有的金鑰。重複處置安全，之後禁止重建。</summary>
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
