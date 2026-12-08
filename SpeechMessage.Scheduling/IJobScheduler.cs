/*
檔案整體說明
目的與定位：F4跨產品排程服務、產品處理器及執行前重驗的公開契約，讓健康檢查與租戶清理只依賴中立純值。
主要功能與流程：同一工作鍵覆寫未執行候選；週期使用明確IANA時區；取消阻擋舊generation。每次工作建立獨立DI scope，重查租戶後呼叫同名handler；需細分工作權限的產品可另實作具名執行驗證介面。
使用邊界與維護：payload只能包含可重驗的有界JSON純值，不得放秘密、HttpContext或連線。具名驗證只借用當次JobKey及payload，不形成授權快取；handler仍須以BusinessKey實作資料庫原子冪等，程序中斷後不明外部副作用不能由本介面宣稱恰好一次。
*/
namespace SpeechMessage.Scheduling;

/// <summary>同一部署產品的持久化排程入口；SQL故障向上傳播，不能以記憶體後備冒充成功。</summary>
public interface IJobScheduler
{
    /// <summary>覆寫相同鍵的尚未執行工作；scope不同時拒絕，不覆蓋其他租戶。</summary>
    Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct);
    /// <summary>建立或更新明確時區的週期工作；錯過任意次僅補一次。</summary>
    Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson, CancellationToken ct);
    /// <summary>在同一SQL工作鎖內取消目前版本，已完成副作用不能以取消回復。</summary>
    Task CancelAsync(JobKey key, CancellationToken ct);
}

/// <summary>產品註冊的單次scoped處理器；借用依賴不能逃離本次執行或保留到下一租戶。</summary>
public interface IScheduledJobHandler
{
    /// <summary>固定有界ASCII處理器名稱，與JobKey.Name相同。</summary>
    string Name { get; }
    /// <summary>重驗通過後執行；正常取消應排空借入工作，失敗保留真實Exception。</summary>
    Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct);
}

/// <summary>每次執行向權威來源重查scope；查詢故障必須拋出，不能假裝租戶已停用。</summary>
public interface IScheduledJobScopeValidator
{
    /// <summary>只在固定產品、組織與可執行租戶皆一致時回true；false跳過且不執行handler。</summary>
    Task<bool> CanExecuteAsync(JobScope scope, CancellationToken ct);
}

/// <summary>需要依固定工作種類與原始純值本文收斂例外範圍的產品驗證器。</summary>
/// <remarks>一般排程器仍先執行產品、組織及租戶驗證；只有產品主動實作本介面時才收到完整工作識別。JobKey與本文僅存活於單次執行，不得快取成後續工作的授權。</remarks>
public interface IScheduledJobExecutionScopeValidator : IScheduledJobScopeValidator
{
    /// <summary>以權威租戶scope、固定伺服器工作鍵及已持久化本文判斷該次工作是否可進入handler。</summary>
    /// <param name="key">持久化工作原鍵，內含產品、固定handler名稱及穩定業務鍵。</param>
    /// <param name="scope">由持久化紀錄讀回的產品、組織及可選租戶純值。</param>
    /// <param name="payloadJson">已受共用排程器長度與深度限制的本文原文。</param>
    /// <param name="ct">當次工作取消訊號；所有同步資料來源仍須在返回前排空。</param>
    /// <returns>完整的工作身分與權威狀態符合產品政策時為true，預期拒絕時為false。</returns>
    Task<bool> CanExecuteAsync(JobKey key, JobScope scope, string payloadJson, CancellationToken ct);
}
