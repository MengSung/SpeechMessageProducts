/*
檔案整體說明
目的與定位：依已驗證賣方讀取電子發票營運指標，並使用明確注入的門檻與假時鐘計算後台燈號。
主要功能與流程：呼叫核心 read store 取得單次聚合量測，驗證計數與 UTC 時間，再計算待存證、未知、被拒、字軌餘額、憑證到期與作廢截止的燈號；輸出僅含量測，不讀取買受人或秘密。
使用邊界與維護：服務不保存跨呼叫狀態、Session、連線或賣方快照；賣方範圍必須由主機解析後傳入，每次查詢仍由儲存層完整核對。SQL 資源由 store 在當次操作釋放，取消原樣傳遞。門檻沒有默認值，配置錯誤即 fail closed。以假時鐘及跨賣方讀取測試驗證。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>以已驗證賣方範圍計算健康量測，不把燈號作為發票成功或平台存證證據。</summary>
/// <param name="store">每次查詢都按完整賣方範圍讀取並確定釋放 SQL 資源的核心讀取儲存。</param>
/// <param name="timeProvider">由 Host 擁有的 UTC 時間來源；本服務不建立計時器。</param>
/// <param name="thresholds">組合根明確供應且不可變的警示門檻。</param>
/// <param name="voidCutoff">若有，由主機提供與作廢命令一致的期間政策。本服務不自行推定官方截止。</param>
public sealed class InvoicingHealthService(
    IInvoiceReadStore store,
    TimeProvider timeProvider,
    InvoicingHealthThresholds thresholds,
    VoidCutoffPolicy? voidCutoff = null)
{
    /// <summary>驗證同賣方量測後，按當前 UTC 時鐘產生一份完整健康摘要。</summary>
    /// <param name="scope">只可由主機解析的本次賣方範圍。</param>
    /// <param name="cancellationToken">取消本次 SQL 讀取與純值計算。</param>
    /// <returns>可安全顯示的量測與最嚴重燈號。</returns>
    public async Task<InvoicingHealthSnapshot> GetAsync(SellerScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        thresholds.Validate();

        var counts = await store.GetHealthCountsAsync(scope, cancellationToken).ConfigureAwait(false);
        if (counts.PendingDepositCount < 0 || counts.UnknownCount < 0 || counts.NeedsFixCount < 0 ||
            counts.TrackNumbersRemaining < 0)
        {
            throw new InvalidOperationException("Invoicing health data contains an invalid count.");
        }

        var now = timeProvider.GetUtcNow();
        var cutoff = counts.VoidCutoffAtUtc ?? voidCutoff?.Deadline(now);
        var lights = new List<InvoicingHealthLight>(6)
        {
            DepositLight(counts, now),
            CountLight(counts.UnknownCount, thresholds.UnknownYellowAt, thresholds.UnknownRedAt),
            CountLight(counts.NeedsFixCount, thresholds.NeedsFixYellowAt, thresholds.NeedsFixRedAt),
            TrackLight(counts.TrackNumbersRemaining),
            DeadlineLight(counts.CredentialExpiresAtUtc, now,
                thresholds.CredentialYellowBefore, thresholds.CredentialRedBefore),
            DeadlineLight(cutoff, now,
                thresholds.VoidCutoffYellowBefore, thresholds.VoidCutoffRedBefore)
        };

        return new InvoicingHealthSnapshot(lights.Max(), counts.PendingDepositCount, counts.NextDepositDueAtUtc,
            counts.UnknownCount, counts.NeedsFixCount, counts.TrackNumbersRemaining,
            counts.CredentialExpiresAtUtc, cutoff);
    }

    /// <summary>將待存證截止換成現有核定 24／6 小時規則，沒有待辦時保持綠燈。</summary>
    private static InvoicingHealthLight DepositLight(InvoiceHealthCounts counts, DateTimeOffset now)
    {
        if (counts.PendingDepositCount == 0 || counts.NextDepositDueAtUtc is null)
        {
            return InvoicingHealthLight.Green;
        }

        var remaining = counts.NextDepositDueAtUtc.Value - now;
        return remaining <= TimeSpan.FromHours(6)
            ? InvoicingHealthLight.Red
            : remaining <= TimeSpan.FromHours(24)
                ? InvoicingHealthLight.Yellow
                : InvoicingHealthLight.Green;
    }

    /// <summary>計數越過紅線時優先回紅燈，否則越過黃線回黃燈。</summary>
    private static InvoicingHealthLight CountLight(int count, int yellowAt, int redAt) =>
        count >= redAt ? InvoicingHealthLight.Red :
        count >= yellowAt ? InvoicingHealthLight.Yellow : InvoicingHealthLight.Green;

    /// <summary>字軌數量低於門檻時警示；零號碼立即紅燈。</summary>
    private InvoicingHealthLight TrackLight(long remaining) =>
        remaining <= thresholds.TrackRedAt ? InvoicingHealthLight.Red :
        remaining <= thresholds.TrackYellowAt ? InvoicingHealthLight.Yellow : InvoicingHealthLight.Green;

    /// <summary>期限已過或進入紅／黃時間窗時警示，未設定期限不推測狀態。</summary>
    private static InvoicingHealthLight DeadlineLight(DateTimeOffset? deadline, DateTimeOffset now,
        TimeSpan yellowBefore, TimeSpan redBefore)
    {
        if (deadline is null)
        {
            return InvoicingHealthLight.Green;
        }

        var remaining = deadline.Value - now;
        return remaining <= redBefore
            ? InvoicingHealthLight.Red
            : remaining <= yellowBefore ? InvoicingHealthLight.Yellow : InvoicingHealthLight.Green;
    }
}
