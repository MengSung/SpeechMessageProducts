/*
檔案整體說明
目的與定位：定義電子發票後台健康摘要所需的純量資料與門檻，供核心讀取服務及 API 投影共用。
主要功能與流程：儲存層只按已驗證賣方回傳待存證、未知、被拒、字軌及憑證日期等量測；服務以呼叫端明確配置的門檻和注入時鐘計算燈號，再交由端點轉成安全 DTO。
使用邊界與維護：模型不執行查詢、不保存買方資料、秘密、Session、連線或可變集合。所有門檻必須明確注入，不提供未核定的預設值；時間以 UTC 瞬間表示，期限轉換由服務依臺灣時區規則處理。以假時鐘邊界測試與服務層隔離測試驗證。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>後台可用的健康燈號；不代表平台已完成存證或官方驗證。</summary>
public enum InvoicingHealthLight
{
    /// <summary>目前量測未達警示門檻。</summary>
    Green = 0,
    /// <summary>量測已達需留意門檻。</summary>
    Yellow = 1,
    /// <summary>量測已達立即處理門檻。</summary>
    Red = 2
}

/// <summary>同一已驗證賣方的健康計數候選；不包含買受人、來源或秘密欄位。</summary>
/// <param name="PendingDepositCount">尚未確認存證的已開立發票數。</param>
/// <param name="NextDepositDueAtUtc">最早未存證發票的存證截止 UTC 時間。</param>
/// <param name="UnknownCount">結果未知且待查詢的發票數。</param>
/// <param name="NeedsFixCount">已明確被拒且待修正的發票數。</param>
/// <param name="TrackNumbersRemaining">目前有效字軌範圍可用號碼總數。</param>
/// <param name="CredentialExpiresAtUtc">該賣方目前憑證到期 UTC 時間；未設定時為空。</param>
/// <param name="VoidCutoffAtUtc">目前期別的作廢截止 UTC 時間；未提供可靠期別時為空。</param>
public sealed record InvoiceHealthCounts(
    int PendingDepositCount,
    DateTimeOffset? NextDepositDueAtUtc,
    int UnknownCount,
    int NeedsFixCount,
    long TrackNumbersRemaining,
    DateTimeOffset? CredentialExpiresAtUtc,
    DateTimeOffset? VoidCutoffAtUtc);

/// <summary>由部署／呼叫端明確提供的健康警示界線，不含默認或未核定數值。</summary>
/// <param name="UnknownYellowAt">未知件數達此值開始黃燈。</param>
/// <param name="UnknownRedAt">未知件數達此值開始紅燈。</param>
/// <param name="NeedsFixYellowAt">被拒件數達此值開始黃燈。</param>
/// <param name="NeedsFixRedAt">被拒件數達此值開始紅燈。</param>
/// <param name="TrackYellowAt">剩餘字軌不大於此值開始黃燈。</param>
/// <param name="TrackRedAt">剩餘字軌不大於此值開始紅燈。</param>
/// <param name="CredentialYellowBefore">憑證距到期不多於此時間開始黃燈。</param>
/// <param name="CredentialRedBefore">憑證距到期不多於此時間開始紅燈。</param>
/// <param name="VoidCutoffYellowBefore">作廢截止距今不多於此時間開始黃燈。</param>
/// <param name="VoidCutoffRedBefore">作廢截止距今不多於此時間開始紅燈。</param>
public sealed record InvoicingHealthThresholds(
    int UnknownYellowAt,
    int UnknownRedAt,
    int NeedsFixYellowAt,
    int NeedsFixRedAt,
    long TrackYellowAt,
    long TrackRedAt,
    TimeSpan CredentialYellowBefore,
    TimeSpan CredentialRedBefore,
    TimeSpan VoidCutoffYellowBefore,
    TimeSpan VoidCutoffRedBefore)
{
    /// <summary>驗證所有數值門檻為正且紅燈不寬於黃燈，避免錯誤設定倒置警示。</summary>
    public void Validate()
    {
        if (UnknownYellowAt <= 0 || UnknownRedAt < UnknownYellowAt ||
            NeedsFixYellowAt <= 0 || NeedsFixRedAt < NeedsFixYellowAt ||
            TrackYellowAt < 0 || TrackRedAt < 0 || TrackRedAt > TrackYellowAt ||
            CredentialYellowBefore <= TimeSpan.Zero || CredentialRedBefore <= TimeSpan.Zero ||
            CredentialRedBefore > CredentialYellowBefore ||
            VoidCutoffYellowBefore <= TimeSpan.Zero || VoidCutoffRedBefore <= TimeSpan.Zero ||
            VoidCutoffRedBefore > VoidCutoffYellowBefore)
        {
            throw new ArgumentOutOfRangeException(nameof(InvoicingHealthThresholds),
                "Invoicing health thresholds must be positive and ordered.");
        }
    }
}

/// <summary>不含買受人或秘密的單一賣方健康摘要。</summary>
/// <param name="Overall">所有已配置量測中的最嚴重燈號。</param>
/// <param name="PendingDepositCount">待存證件數。</param>
/// <param name="NextDepositDueAtUtc">最早的待存證截止 UTC 時間。</param>
/// <param name="UnknownCount">未知結果件數。</param>
/// <param name="NeedsFixCount">明確被拒待修正件數。</param>
/// <param name="TrackNumbersRemaining">有效字軌的剩餘數量。</param>
/// <param name="CredentialExpiresAtUtc">目前憑證到期時間。</param>
/// <param name="VoidCutoffAtUtc">本期作廢截止時間。</param>
public sealed record InvoicingHealthSnapshot(
    InvoicingHealthLight Overall,
    int PendingDepositCount,
    DateTimeOffset? NextDepositDueAtUtc,
    int UnknownCount,
    int NeedsFixCount,
    long TrackNumbersRemaining,
    DateTimeOffset? CredentialExpiresAtUtc,
    DateTimeOffset? VoidCutoffAtUtc);
