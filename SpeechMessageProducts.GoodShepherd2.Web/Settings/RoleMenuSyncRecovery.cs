/*
檔案整體說明
目的與定位：為 G1-6 在沒有新管理請求時找回已提交而未派送的角色宮格同步意圖。
主要功能與流程：Host 啟動以固定組織鍵登記每分鐘的 F4 工作。每輪使用已核對 WhoAmI 的租約，
按正式設定主鍵查詢測試教會仍啟用的待辦，最多八頁、每頁六十四筆。整批識別及頁面通過驗證才派工。
所有工作沿用原事件與教會的 F4 鍵，由既有工作重新授權並進入該教會的 Channel 閘門。
使用邊界與維護：不取得 LINE 憑證或寫入 D365。SDK 完整返回並歸還後才呼叫 F4，每次只順序派送，
避免共用鎖與資料租約重疊。斷線保留原意圖，排程器拒絕結果不明的終態，由維運對帳。
只保留當輪有界識別及分頁資料，停止由 F4 排空，沒有自建計時器、背景佇列或跨輪快取。
*/
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>註冊固定組織的持久週期工作。工作與 SQL 的唯一擁有者仍是原 Host 的 F4。</summary>
internal sealed class RoleMenuSyncRecoveryRegistration(SchedulingOptions deployment, IJobScheduler scheduler) : IHostedService
{
    /// <summary>只註冊一次穩定工作鍵。啟動錯誤向 Host 傳播，避免把失敗登記視為已監控。</summary>
    public Task StartAsync(CancellationToken cancellationToken) => scheduler.ScheduleRecurringAsync(
        new JobKey(deployment.Product, RoleMenuSyncRecovery.HandlerName, "pending"), "* * * * *", "Asia/Taipei",
        new JobScope(deployment.Product, deployment.OrganizationId, null), "{}", cancellationToken);

    /// <summary>本服務只負責啟動登記；週期定義由 F4 持久保存，停止時由 F4 排空執行。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>以固定產品及已驗組織發現受限的候選；原作業仍須由租戶級 F4 工作重新授權。</summary>
internal sealed class RoleMenuSyncRecovery(SchedulingOptions deployment, IDataverseConnectionManager manager,
    RoleMenuSyncSchedule schedule, ExceptionDiagnostics diagnostics) : IScheduledJobHandler
{
    /// <summary>恢復工作使用固定名稱，與教會級實際切換工作分開驗證範圍。</summary>
    internal const string HandlerName = "role-menu-recovery";

    /// <summary>F4 以固定名稱定位本次工作，本文不指定其他處理器或教會。</summary>
    public string Name => HandlerName;

    /// <summary>
    /// 先在短租約讀回測試教會待辦，再依正式鍵逐筆續派。個別派工失敗保留回執並繼續其他事件。
    /// 整輪只向共用診斷呈報第一個實際派工例外，避免大量相同故障淹沒告警。
    /// </summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.Product != deployment.Product ||
            scope.OrganizationId == Guid.Empty || scope.OrganizationId != deployment.OrganizationId ||
            scope.TenantId is not null || payloadJson != "{}")
            throw new InvalidOperationException("宮格同步恢復工作範圍無效。");

        var pending = GoodShepherd2SchedulingCrmLease.Execute(manager, scope.OrganizationId,
            service => RoleMenuSyncIntentStore.ReadRecoveryCandidates(service, ct), ct);
        Exception? firstFailure = null;
        foreach (var intent in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await schedule.EnqueueAsync(scope.OrganizationId, intent.ChurchId, intent.ContactId, intent.EventId, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        if (firstFailure is not null)
            diagnostics.Report(firstFailure, "GoodShepherd2.RoleMenuRecovery.Enqueue", ct);
    }
}
