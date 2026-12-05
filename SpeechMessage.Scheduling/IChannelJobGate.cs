/*
檔案整體說明
目的與定位：C-012 的可選 F4 序列契約，供需要同一 Channel 連續完成數個供應商動作的產品工作借用。
主要功能與流程：依目前已重驗的 F4 產品／組織及伺服器權威 Channel 範圍執行一次非同步回呼；其他
Channel 可並行。取得逾時或回呼的 F4 期限取消轉為有界延期，等待回呼完成釋放後才返回。張數預留仍須由
資料庫自己的原子契約處理。
使用邊界與維護：Channel 必須來自產品權威目錄，不能以 HTTP／postback／payload 的欄位直接取得鎖。
此契約不包含連線、Session、秘密、待執行工作或使用者資料；鎖連線唯一 owner 是 F4 scoped 實作。
回呼應傳遞工作權杖、使用有期限的外部 I/O 並完整等待，不可另啟背景工作或忽略已取消的操作。
*/
namespace SpeechMessage.Scheduling;

/// <summary>只供明確向 F4 註冊且已重驗的工作使用，讓同一 Channel 的換版順序不互相交錯。</summary>
public interface IChannelJobGate
{
    /// <summary>
    /// 以經伺服器核對的 Channel 執行工作。回傳 true 表示執行完成，false 表示 F4 已登記延期，
    /// 呼叫端應立即退出 handler。正常停止傳遞呼叫端取消，真正故障傳遞原例外。
    /// </summary>
    /// <param name="scope">當次 dispatcher 已通過重驗的純值範圍。</param>
    /// <param name="channelId">從權威範圍重新驗證後得到的 Channel 正式識別。</param>
    /// <param name="work">遵守期限並等待全部 I/O 的單次工作回呼。</param>
    /// <param name="cancellationToken">F4 當次中止訊號。</param>
    Task<bool> RunAsync(JobScope scope, Guid channelId, Func<CancellationToken, Task> work,
        CancellationToken cancellationToken);
}
