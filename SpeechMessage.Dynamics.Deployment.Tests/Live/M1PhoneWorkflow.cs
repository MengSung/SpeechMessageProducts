/*
檔案整體說明
目的與定位：固定 M1 兩支手機與伺服器的交替驗收步驟，不決定授權或接收格式。
主要功能與流程：一般輪交付邀請並等待六個具名回覆；續跑輪只從 whoami 開始，取得同輪伺服器證據才允許審核發送，完全不執行邀請及教會推播。只有回覆通過才執行後續寫入，兩次審核讀回分開核對。正常、拒絕或取消均讓回復 owner 查已知範圍；只有全數通過且回復成功，呼叫端才可發布手機驗收成功。
使用邊界與維護：真實組合入口必須先核對原機器回合、線 B、鎖及測試端點。委派、狀態及期限只在單一呼叫期間借用，不建立背景工作、不保留秘密、手機識別或 QR。任何不明結果由實際回復操作封鎖，不重送。清理限期獨立於手機等待但受總期限約束。
*/
using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只執行一輪手機的固定步驟；沒有任何外部、共享或跨輪狀態。</summary>
internal static class M1PhoneWorkflow
{
    /// <summary>只有這六個明確而且依序的人工回覆可以前進，不用自由文字當作功能開關。</summary>
    internal enum Stage { Enroll, ChurchDisplay, WhoAmIIsolation, FirstApproval, SecondApproval, ButlerDisplay }

    /// <summary>
    /// 借用的伺服器動作須使用原證據並在交回前排空；Observe 只能接收本輪實際回覆。
    /// Restore 獨立核對已知寫入，未知部分保留原鎖及收據，不得把缺檔視作清理成功。
    /// </summary>
    internal sealed record Operations(Func<CancellationToken, Task> Prepare, Func<CancellationToken, Task> Invite,
        Func<CancellationToken, Task> SendChurch, Func<CancellationToken, Task> GiveWhoAmI,
        Func<CancellationToken, Task> SendApproval, Func<CancellationToken, Task> ReadFirstApproval,
        Func<CancellationToken, Task> ReadSecondApproval, Func<CancellationToken, Task> SendButler,
        Func<Stage, CancellationToken, Task<bool>> Observe, Func<CancellationToken, Task> Restore);

    /// <summary>
    /// 全程等待每個已開始的動作。手機失敗或取消不開始後續步驟；只在有剩餘總期限時讓
    /// 原 owner 回復可證實資料，兩種錯誤同時發生時保留原故障，不發布完成。
    /// </summary>
    internal static async Task RunAsync(Operations operations, CancellationToken phone, CancellationToken overall,
        Func<CancellationToken, Task>? verifyContinuationProbe = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        overall.ThrowIfCancellationRequested();
        phone.ThrowIfCancellationRequested();
        ExceptionDispatchInfo? incomplete = null;
        try
        {
            await Execute(operations.Prepare).ConfigureAwait(false);
            if (verifyContinuationProbe is null)
            {
                await Execute(operations.Invite).ConfigureAwait(false);
                await Observe(Stage.Enroll).ConfigureAwait(false);
                await Execute(operations.SendChurch).ConfigureAwait(false);
                await Observe(Stage.ChurchDisplay).ConfigureAwait(false);
            }
            await Execute(operations.GiveWhoAmI).ConfigureAwait(false);
            await Observe(Stage.WhoAmIIsolation).ConfigureAwait(false);
            if (verifyContinuationProbe is not null) await Execute(verifyContinuationProbe).ConfigureAwait(false);
            await Execute(operations.SendApproval).ConfigureAwait(false);
            await Observe(Stage.FirstApproval).ConfigureAwait(false);
            await Execute(operations.ReadFirstApproval).ConfigureAwait(false);
            await Observe(Stage.SecondApproval).ConfigureAwait(false);
            await Execute(operations.ReadSecondApproval).ConfigureAwait(false);
            await Execute(operations.SendButler).ConfigureAwait(false);
            await Observe(Stage.ButlerDisplay).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            incomplete = ExceptionDispatchInfo.Capture(failure);
        }

        try
        {
            using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(overall);
            cleanup.CancelAfter(TimeSpan.FromMinutes(8));
            cleanup.Token.ThrowIfCancellationRequested();
            await operations.Restore(cleanup.Token).ConfigureAwait(false);
            cleanup.Token.ThrowIfCancellationRequested();
        }
        catch (Exception cleanup) when (incomplete is not null)
        {
            throw new AggregateException("M1 phone acceptance and restoration were not confirmed.", incomplete.SourceException, cleanup);
        }
        incomplete?.Throw();
        return;

        Task Execute(Func<CancellationToken, Task> step)
        {
            overall.ThrowIfCancellationRequested();
            phone.ThrowIfCancellationRequested();
            return step(phone);
        }

        async Task Observe(Stage stage)
        {
            overall.ThrowIfCancellationRequested();
            phone.ThrowIfCancellationRequested();
            bool accepted = await operations.Observe(stage, phone).ConfigureAwait(false);
            overall.ThrowIfCancellationRequested();
            phone.ThrowIfCancellationRequested();
            if (!accepted) throw new IOException("M1 phone acceptance was not confirmed by the operator.");
        }
    }
}
