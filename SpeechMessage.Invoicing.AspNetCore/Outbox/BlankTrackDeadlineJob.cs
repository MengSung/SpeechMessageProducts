/*
檔案整體說明
目的與定位：由共用排程在雙月期終了後檢查同賣方空白字軌並提醒期限。
主要功能與流程：次期第九日上午，以可信產品及組織授權讀取上期未使用區間。只有非空才由共用診斷送出固定提醒。實際 E0402 交由核定通道。
使用邊界與維護：只借用主機排程、時計及短 SQL 工作，排程負責取消、排空及依賴釋放。發票資料、買方、秘密和字軌不進診斷，也不向平台傳輸。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.AspNetCore.Outbox;

/// <summary>對同一部署及賣方的已結束期別安排到期提示。</summary>
/// <param name="seller">主機授權的完整賣方。</param>
/// <param name="jobScope">共用排程的固定組織及產品。</param>
/// <param name="profiles">同賣方現況重驗。</param>
/// <param name="tracks">前期空白區間資料。</param>
/// <param name="clock">同部署時計。</param>
public sealed class BlankTrackDeadlineJob(SellerScope seller, JobScope jobScope, ISellerProfileStore profiles,
    SqlBlankTrackReader tracks, TimeProvider clock) : IScheduledJobHandler
{
    /// <summary>同部署與賣方的固定用途處理器。</summary>
    public const string HandlerName = "InvoiceBlankTrackDeadline";

    /// <summary>交給共用排程配對的固定用途名稱。</summary>
    public string Name => HandlerName;

    /// <summary>在次期 10 日前安排臺灣時間第九日上午。</summary>
    public static Task ScheduleAsync(IJobScheduler scheduler, SellerScope seller, JobScope scope,
        CancellationToken cancellationToken)
    {
        if (seller.Product != scope.Product || seller.TenantId != scope.TenantId)
        {
            throw new ArgumentException("The blank track reminder scope does not match the seller.");
        }
        return scheduler.ScheduleRecurringAsync(new JobKey(scope.Product, HandlerName, seller.SellerId.ToString("N")),
            "0 9 9 1,3,5,7,9,11 *", "Asia/Taipei", scope, "{}", cancellationToken);
    }

    /// <summary>重驗工作與賣方，查得待處理區間時以固定無個資訊息提醒。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        if (scope != jobScope || payloadJson != "{}" ||
            (await profiles.FindByScopeAsync(seller, ct).ConfigureAwait(false)) is not
                { Environment: InvoicingEnvironment.Test } verified || verified.Scope != seller)
        {
            return;
        }
        var taiwan = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");
        var localNow = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), taiwan);
        var previousPeriod = PeriodRules.YearMonth(localNow.AddMonths(-2));
        if (!(await tracks.FindAsync(seller, previousPeriod, ct).ConfigureAwait(false)).IsEmpty)
        {
            ExceptionReporting.Report(new InvalidOperationException("Unused invoice track ranges require review."),
                "Invoicing.BlankTrackDeadline", ct);
        }
    }
}
