/*
檔案整體說明
目的與定位：固定 M1 機器預演的五步順序，集中整輪寫前意圖與成功證據。
主要功能與流程：先確認兩組原始基線與回合，再原子寫入整輪意圖；依序等待建立、Logo、好牧人推播、好管家推播、審核單。步驟本身負責正式鍵與資料讀回，全部完成且未取消才寫成功證據。
使用邊界與維護：只借用這次驗收的委派，不保留 SDK、LINE 憑據、手機值或審核明文。真實入口另做相依與三鎖核對。故障後保留原意圖、不盲目重入、等待已開始的操作排空；合成測試不等於實機結果。
*/
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>管理機器預演的整輪證據；不接觸外部資源或手機流程。</summary>
internal static class M1MachineRun
{
    /// <summary>將五個明確且有獨立讀回的步驟排成單輪；中途失敗不會啟動後續步驟或寫入成功收據。</summary>
    internal static async Task ExecuteAsync(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        Func<CancellationToken, Task> setup, Func<CancellationToken, Task> logos, Func<CancellationToken, Task> shepherdPush,
        Func<CancellationToken, Task> butlerPush, Func<CancellationToken, Task> approval, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(logos);
        ArgumentNullException.ThrowIfNull(shepherdPush);
        ArgumentNullException.ThrowIfNull(butlerPush);
        ArgumentNullException.ThrowIfNull(approval);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw new InvalidDataException("M1 machine run scope was refused.");
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);
        var receipt = new MachineReceipt(run, shepherd.OrganizationId, butler.OrganizationId, shepherd.Channel, butler.Channel);
        _ = SchemaFiles.WriteNew(root, $"{run:N}.machine-intent.json", receipt);
        await Step(setup).ConfigureAwait(false);
        await Step(logos).ConfigureAwait(false);
        await Step(shepherdPush).ConfigureAwait(false);
        await Step(butlerPush).ConfigureAwait(false);
        await Step(approval).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(root, $"{run:N}.machine-confirmed.json", receipt);

        Task Step(Func<CancellationToken, Task> action)
        {
            ct.ThrowIfCancellationRequested();
            return action(ct);
        }
    }

    /// <summary>只保存回合、核定組織及公開 Channel；不保存人的識別、訊息、卡片資料或外部憑據。</summary>
    private sealed record MachineReceipt(Guid Run, Guid ShepherdOrganization, Guid ButlerOrganization,
        string ShepherdChannel, string ButlerChannel);
}
