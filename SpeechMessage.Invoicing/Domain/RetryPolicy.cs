/*
檔案整體說明
目的與定位：定義開立結果未知時的退避與上限，供工作者在持久化下次時間前使用。
主要功能與流程：根據同一操作已使用的次數回傳退避。呼叫端另外提供當前時間、首次持久化時間及存證界線；候選超過任一上限時轉入人工審查。
使用邊界與維護：本檔不擁有計時器、佇列、SQL 或外部通道，不建立可共享的工作狀態。查詢已明確不存在才有資格使用原編號重送。用指定的六段退避及恰好跨越上限案例驗證。
*/
namespace SpeechMessage.Invoicing.Domain;

/// <summary>純值重試規則，限制單一電子發票操作在記憶體外可重排的時間範圍。</summary>
public static class RetryPolicy
{
    /// <summary>包含首送及後續實際嘗試，每張發票最多自動處理八次。</summary>
    public const int MaximumAttempts = 8;

    /// <summary>短於兩日存證限期的處理時間上限。若實際存證截止更早，應採更早者。</summary>
    public static TimeSpan MaximumElapsed => TimeSpan.FromHours(6);

    /// <summary>取 1、2、4、8、16、30 分鐘，後續維持三十分鐘。</summary>
    /// <param name="attempt">從 1 起算的已完成嘗試次數，包含無法確認的通道查詢。</param>
    /// <returns>下一次嘗試前必須等待的時間。</returns>
    public static TimeSpan DelayAfter(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);
        return TimeSpan.FromMinutes(attempt >= 6 ? 30 : 1 << (attempt - 1));
    }

    /// <summary>計算送件或查詢的下次時間，超限時回空並由呼叫端原子改為人工審查。</summary>
    /// <param name="attempt">當前同原操作已完成的持久嘗試次數。</param>
    /// <param name="firstAttemptUtc">原操作開始追蹤的 UTC 時間。</param>
    /// <param name="nowUtc">工作者由時鐘取得的當前 UTC 時間。</param>
    /// <param name="depositDueUtc">發票權威開立後的存證截止時間，可未確認。</param>
    /// <returns>可持久化的下次嘗試時間，或已達任一上限的空值。</returns>
    public static DateTimeOffset? NextAttemptUtc(int attempt, DateTimeOffset firstAttemptUtc,
        DateTimeOffset nowUtc, DateTimeOffset? depositDueUtc)
    {
        var next = nowUtc.ToUniversalTime().Add(DelayAfter(attempt));
        return attempt < MaximumAttempts && next < firstAttemptUtc.Add(MaximumElapsed) &&
            (depositDueUtc is null || next < depositDueUtc) ? next : null;
    }
}
