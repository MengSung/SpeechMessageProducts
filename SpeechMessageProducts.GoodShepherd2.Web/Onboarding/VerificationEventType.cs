/*
 * 檔案整體說明
 * 目的與定位：定義 G1-2 F9 最終審核事件的固定 new_type 編碼，將審核內容版本保存於權威 F9 列。
 * 主要功能與流程：一般審核事件使用 tenantapplication_v<version>，只接受一至九位 ASCII 正整數。
 * 使用邊界與維護：版本在 F9 建立前從權威案件取得。F9 驗證憑證後才信任該列。此檔沒有使用者資料、I/O、共享可變狀態或資源。
 * 失敗與驗證：不符固定格式或超界即拒絕，呼叫端不得猜測版本。ReviewFlexBuilderTests 驗證限制。
 */
using System.Globalization;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>只含固定識別碼的 F9 type 建立與解析器。</summary>
internal static class VerificationEventType
{
    private const string ReviewPrefix = "tenantapplication_v";

    /// <summary>建立綁定案件內容版次的一般審核事件型別。</summary>
    internal static string CreateReview(int reviewVersion)
    {
        ValidateReviewVersion(reviewVersion);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reviewVersion, 999_999_999);
        return ReviewPrefix + reviewVersion.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>只讀一般審核事件的正整數版本，最多九位 ASCII 數字，不接受前導零或核驗項目字尾。</summary>
    internal static bool TryParseReview(string? type, out int reviewVersion)
    {
        reviewVersion = 0;
        if (type is null || !type.StartsWith(ReviewPrefix, StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> digits = type.AsSpan(ReviewPrefix.Length);
        if (digits.Length is < 1 or > 9 || digits[0] == '0') return false;
        foreach (char digit in digits)
            if (digit is < '0' or > '9') return false;
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out reviewVersion);
    }

    /// <summary>審核內容版次由 Dataverse WholeNumber 表示，必須為正整數。</summary>
    private static void ValidateReviewVersion(int reviewVersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reviewVersion);
    }
}
