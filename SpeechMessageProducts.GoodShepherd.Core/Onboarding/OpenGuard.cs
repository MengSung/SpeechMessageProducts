/*
 * 檔案整體說明
 *
 * 目的與定位：為 `new_tenantapplication.new_openguard` 建立穩定且有界的資料庫替代鍵值。
 * 同產品的未結案件以統編優先、否則以立案字號防止重複；案件駁回、撤回或啟用後，
 * guard 改為案件編號，使同一組織能在舊案件結案後另行申請。
 *
 * 主要功能與流程：Create 依狀態分類並建立明確帶型別前綴的 Ordinal 字串；ForOpenApplication
 * 僅供新送件建立查詢鍵。輸入只做首尾空白移除，不猜測統編或立案字號的語意等價；統編格式由
 * ApplyService 驗證。值最多 64 字元以符合資料欄位上限。
 *
 * 使用邊界與維護：OpenGuard 是不可變純值，不自行防重、不持有共享狀態或資源。它只有在
 * store 以 `(product,new_openguard)` 資料庫 alternate key 原子執行 create-if-absent 時才構成
 * 跨程序保證；程序內鎖只能做 fake 的原子性模擬，不能代替 Dataverse 唯一鍵。
 */
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>`new_openguard` alternate key 的不可變值物件。</summary>
public sealed class OpenGuard : IEquatable<OpenGuard>
{
    private OpenGuard(string value) => Value = value;

    /// <summary>以 application 狀態及核定識別欄位建立 guard，結案後改用案件編號。</summary>
    /// <param name="status">申請目前狀態。</param>
    /// <param name="caseNumber">伺服器正式案件編號，結案 guard 以此識別。</param>
    /// <param name="taxId">統編；未提供時使用立案字號。</param>
    /// <param name="registrationNumber">立案字號；僅在未提供統編時使用。</param>
    public static OpenGuard Create(ApplicationStatus status, string caseNumber, string? taxId,
        string? registrationNumber)
    {
#if NETFRAMEWORK
        if (caseNumber is null) throw new ArgumentNullException(nameof(caseNumber));
#else
        ArgumentNullException.ThrowIfNull(caseNumber);
#endif
#if NETFRAMEWORK
        if (!Enum.IsDefined(typeof(ApplicationStatus), status))
#else
        if (!Enum.IsDefined(status))
#endif
            throw new ArgumentOutOfRangeException(nameof(status));
        if (IsClosed(status))
        {
            var closedCaseNumber = caseNumber.Trim();
            if (closedCaseNumber.Length is < 4 or > 32)
                throw new ArgumentException("A valid case number is required.", nameof(caseNumber));
            return CreateValue("case:", closedCaseNumber);
        }

        return ForOpenApplication(taxId, registrationNumber);
    }

    /// <summary>建立新 open application 查詢用 guard；統編優先，否則使用立案字號。</summary>
    public static OpenGuard ForOpenApplication(string? taxId, string? registrationNumber)
    {
        var normalizedTaxId = taxId?.Trim();
        if (normalizedTaxId is not null && normalizedTaxId.Length > 0)
        {
            if (!IsValidTaxId(normalizedTaxId))
                throw new ArgumentException("Tax identifier is invalid.", nameof(taxId));
            return CreateValue("taxid:", normalizedTaxId);
        }

        var normalizedRegistrationNumber = registrationNumber?.Trim();
        if (normalizedRegistrationNumber is null || normalizedRegistrationNumber.Length == 0)
            throw new ArgumentException("A tax ID or registration number is required.");
        if (normalizedRegistrationNumber.Length > 50)
            throw new ArgumentException("Registration number is invalid.", nameof(registrationNumber));
        return CreateValue("registration:", normalizedRegistrationNumber);
    }

    /// <summary>取得完整 alternate key 值，供儲存 adapter 寫入及查詢。</summary>
    public string Value { get; }

    /// <summary>依固定狀態集合判定申請是否已離開 open-case 防重範圍。</summary>
    public static bool IsClosed(ApplicationStatus status) => status is ApplicationStatus.Rejected or
        ApplicationStatus.Withdrawn or ApplicationStatus.Activated;

    /// <summary>依 Ordinal 比較 guard，避免環境文化改變資料庫唯一鍵語意。</summary>
    public bool Equals(OpenGuard? other) => other is not null &&
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <summary>以純值語意比較 guard，避免外部採用參考身分判定唯一鍵。</summary>
    public override bool Equals(object? obj) => obj is OpenGuard other && Equals(other);

    /// <summary>產生與 Ordinal 相等判定一致的程序內雜湊值。</summary>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>不輸出可能含統編或立案字號的 guard 值，避免診斷字串洩漏申請識別資料。</summary>
    public override string ToString() => "OpenGuard";

    /// <summary>檢查前綴與識別值合併後仍符合 `new_openguard` 的 64 字元限制。</summary>
    private static OpenGuard CreateValue(string prefix, string identifier)
    {
        if (identifier.Length == 0 || prefix.Length + identifier.Length > 64)
            throw new ArgumentException("Open guard exceeds its bounded schema length.");
        return new OpenGuard(prefix + identifier);
    }

    /// <summary>統編使用固定八位 ASCII 數字語法，避免 Unicode 數字映射不一致。</summary>
    private static bool IsValidTaxId(string value)
    {
        if (value.Length != 8) return false;
        foreach (var character in value)
            if (character < '0' || character > '9') return false;
        return true;
    }
}
