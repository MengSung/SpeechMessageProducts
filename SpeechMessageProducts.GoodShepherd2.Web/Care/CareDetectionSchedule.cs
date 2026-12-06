/*
檔案整體說明
目的與定位：G2-3 將受權教會的原定關懷週期交給共用 F4 一次性工作。排程的來源仍由 Host 及權威教會資料提供。
主要功能與流程：確認固定組織、產品、教會與台北週一 06:00，將原 UTC 瞬間保存到固定單欄 JSON，以
同教會同週的伺服器鍵向 F4 排程。晚到或同一期重送不能把實際發起時間當成原定期次。
使用邊界與維護：本服務只借用無請求狀態的時鐘與 F4。資料在當次排程呼叫結束後無保留，不建立
計時器、背景工作、連線或後備佇列。資料範圍由呼叫端先核身與確認，F4 消費端開始工作前重新授權。
錯組織、非教會、錯期次或取消在排程前拒絕；F4 呼叫保留原故障及取消。合成測試只驗命令和資料隔離。
*/
using System.Globalization;
using System.Text.Json;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>為已核對的教會登記一次原定週一的關懷作業。沒有靜態執行時間或回呼狀態。</summary>
internal sealed class CareDetectionSchedule(Guid organizationId, IChurchClock clock, IJobScheduler scheduler)
{
    /// <summary>同一週重送沿同一 F4 鍵。明確保留原 UTC 瞬間，排程請求時間不參與業務鍵。</summary>
    internal Task ScheduleAsync(JobScope scope, DateTimeOffset scheduledFor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        var instant = scheduledFor.ToUniversalTime();
        if (organizationId == Guid.Empty || scope.OrganizationId != organizationId ||
            scope.Product != GoodShepherd2Product.Name || scope.TenantId is not { } tenant || tenant == Guid.Empty ||
            CareDetectionJob.GetTriggerWeek(clock, instant) is not DateTime week)
            throw new ArgumentException("關懷偵測的原期次或教會不符固定部署。", nameof(scope));

        var key = new JobKey(scope.Product, CareDetectionHandler.HandlerName,
            FormattableString.Invariant($"{tenant:N}.{week:yyyyMMdd}"));
        var payload = JsonSerializer.Serialize(new
        {
            scheduledForUtc = instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
        });
        return scheduler.ScheduleAsync(key, instant, scope, payload, ct);
    }
}
