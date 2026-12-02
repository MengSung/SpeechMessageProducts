/*
檔案整體說明
目的與定位：以主機共用排程掃描存證紅燈。排程只持久化固定產品、組織的有界識別，由處理器當輪重讀同一賣方。
主要功能與流程：按小時執行同一工作鍵，使用主機提供的可信賣方範圍與排程授權，要求 SQL 原子保存去重事件，逐筆交給共用診斷。
使用邊界與維護：沒有請求或密鑰投入工作資料。排程器建立 DI scope 並擁有排空，本處理器只在有界掃描借用 SQL、診斷及時鐘。不保存收件資料、計時器、取消註冊或永續工作集合。發生 SQL 例外時往上傳回原例外，由共用排程失敗邊界處理。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Scheduling;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.AspNetCore.Outbox;

/// <summary>同一產品及部署組織的存證紅燈排程，只允許可信組合根註冊的賣方。</summary>
/// <param name="seller">主機已授權的完整賣方範圍。</param>
/// <param name="jobScope">由主機驗證的產品及排程組織範圍。</param>
/// <param name="profiles">每次在資料庫核對同一賣方設定。</param>
/// <param name="store">收集本次已持久化的紅燈事件。</param>
/// <param name="diagnostics">由主機擁有的共用告警入口，處理器不保存通知工作。</param>
/// <param name="clock">主機提供的 UTC 時鐘。</param>
public sealed class InvoiceDepositDeadlineJob(SellerScope seller, JobScope jobScope, ISellerProfileStore profiles,
    SqlDepositDeadlineStore store, ExceptionDiagnostics diagnostics, TimeProvider clock) : IScheduledJobHandler
{
    /// <summary>排程器註冊及處理一致的固定名稱。</summary>
    public const string HandlerName = "InvoiceDepositDeadline";

    /// <summary>供共用排程器比對註冊的處理器名稱。</summary>
    public string Name => HandlerName;

    /// <summary>在已驗證組合根中註冊每小時一次的同賣方檢查；工作內容只有固定空物件。</summary>
    /// <param name="scheduler">部署產品擁有的共用排程。</param>
    /// <param name="seller">只由部署設定給出，非 HTTP 或外部日誌輸入。</param>
    /// <param name="scope">排程組織與產品的權威識別。</param>
    /// <param name="cancellationToken">組合根取消本次持久化註冊。</param>
    public static Task ScheduleAsync(IJobScheduler scheduler, SellerScope seller, JobScope scope,
        CancellationToken cancellationToken)
    {
        if (seller.Product != scope.Product || seller.TenantId != scope.TenantId)
        {
            throw new ArgumentException("The invoice deadline schedule scope does not match the seller.");
        }
        return scheduler.ScheduleRecurringAsync(new JobKey(scope.Product, HandlerName, seller.SellerId.ToString("N")),
            "0 * * * *", "Asia/Taipei", scope, "{}", cancellationToken);
    }

    /// <summary>重新驗證部署與賣方範圍後，運行一次有界掃描並交付已有唯一識別的事件。</summary>
    /// <param name="scope">共用排程器重新驗證的持久工作範圍。</param>
    /// <param name="payloadJson">只接受固定空物件，拒絕所有外部指定的 seller 或秘密。</param>
    /// <param name="ct">通知取消尚未提交的掃描。已持久化事件須依正常流程回報。</param>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        if (scope != jobScope || payloadJson != "{}" || scope.Product != seller.Product || scope.TenantId != seller.TenantId)
        {
            return;
        }

        var verified = await profiles.FindByScopeAsync(seller, ct).ConfigureAwait(false);
        if (verified?.Scope != seller)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var incidents = await store.CollectRedAsync(verified.Scope, now, ct).ConfigureAwait(false);
        foreach (var incident in incidents)
        {
            await store.PublishPendingAsync(verified.Scope, incident.EventId,
                pending => diagnostics.ReportInvoiceDeadline(pending.EventId, pending.SellerId, pending.OccurredAtUtc),
                ct).ConfigureAwait(false);
        }
    }
}
