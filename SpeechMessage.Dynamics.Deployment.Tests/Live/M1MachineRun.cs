/*
檔案整體說明
目的與定位：固定 M1 機器預演及單獨清理的執行順序，集中整輪寫前意圖與成功證據。
主要功能與流程：先核兩組基線和回合，再原子寫入原意圖，接著驗建立、Logo、雙產品推播及審核。單獨清理只接受本輪已確認的機器收據，從待審單、雙產品發送紀錄、Logo 到 F12 租戶逐步清除。最後一步必須驗回兩組織及宮格原基線，才保存整輪清理確認。
使用邊界與維護：只借當次同步或非同步委派，不保留 SDK、LINE 憑據、手機值或審核明文。真實入口負責核相依、三鎖與非手機階段。中斷保留各步精確收據，等已開始的工作排空；不得以重新提交取代唯讀對帳。收據讀取有界並立即關閉；合成測試不是實機結果。
*/
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>管理機器預演的整輪證據；不接觸外部資源或手機流程。</summary>
internal static class M1MachineRun
{
    /// <summary>精確對帳須有原來的全部欄位；未知、重複、缺少欄位皆拒絕。</summary>
    private static readonly JsonSerializerOptions ReceiptJson = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// 只在預演完整返回後，用獨立的清理期限承接已確認結果。清理與外側總期限連動，
    /// 但不受準備逾時的遲到取消影響；不以此重做未完成或結果不明的準備。
    /// </summary>
    internal static async Task CompleteWithinSeparateCleanupBudgetAsync<TResult>(Func<CancellationToken, Task<TResult>> prepare,
        Func<TResult, CancellationToken, Task> cleanup, CancellationToken preparation, CancellationToken overall)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(cleanup);
        overall.ThrowIfCancellationRequested();
        preparation.ThrowIfCancellationRequested();
        var result = await prepare(preparation).ConfigureAwait(false);
        using var cleanupDeadline = CancellationTokenSource.CreateLinkedTokenSource(overall);
        cleanupDeadline.CancelAfter(TimeSpan.FromMinutes(6));
        cleanupDeadline.Token.ThrowIfCancellationRequested();
        await cleanup(result, cleanupDeadline.Token).ConfigureAwait(false);
    }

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
        var receipt = CreateReceipt(root, run, shepherd, butler);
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

    /// <summary>
    /// 機器預演成功後才能啟動非手機清理。先以原回合及兩個產品正式鍵核對機器意圖與確認，
    /// 再發布不可覆寫的清理意圖。委派各自核實正式列與擁有權；任一步不明即保留證據且不發布成功。
    /// </summary>
    internal static async Task FinishMachineOnlyAsync(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler,
        Func<CancellationToken, Task> approval, Func<CancellationToken, Task> shepherdPush, Func<CancellationToken, Task> butlerPush,
        Func<CancellationToken, Task> logos, Func<CancellationToken, Task> tenantsAndBaselines, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(shepherdPush);
        ArgumentNullException.ThrowIfNull(butlerPush);
        ArgumentNullException.ThrowIfNull(logos);
        ArgumentNullException.ThrowIfNull(tenantsAndBaselines);
        ct.ThrowIfCancellationRequested();
        var receipt = CreateReceipt(root, run, shepherd, butler);
        var intent = $"{run:N}.machine-cleanup-intent.json";
        var confirmed = $"{run:N}.machine-cleanup-confirmed.json";
        if (M1TenantCleanupBinding.Exists(Path.Combine(root, intent)) ||
            M1TenantCleanupBinding.Exists(Path.Combine(root, confirmed))) throw Rejected();
        if (ReadReceipt(root, $"{run:N}.machine-intent.json") != receipt ||
            ReadReceipt(root, $"{run:N}.machine-confirmed.json") != receipt) throw Rejected();
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(root, intent, receipt);
        await Step(approval).ConfigureAwait(false);
        await Step(shepherdPush).ConfigureAwait(false);
        await Step(butlerPush).ConfigureAwait(false);
        await Step(logos).ConfigureAwait(false);
        await Step(tenantsAndBaselines).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _ = SchemaFiles.WriteNew(root, confirmed, receipt);

        Task Step(Func<CancellationToken, Task> action)
        {
            ct.ThrowIfCancellationRequested();
            return action(ct);
        }

    }

    /// <summary>用原先四個不可覆寫的收據驗一輪已完全清理；不把收據檔案的存在等同成功。</summary>
    internal static void RequireClosedMachineRun(string root, Guid run)
    {
        var receipt = ReadReceipt(root, $"{run:N}.machine-intent.json");
        if (receipt.Run != run || receipt.ShepherdOrganization == Guid.Empty || receipt.ButlerOrganization == Guid.Empty ||
            receipt.ShepherdOrganization == receipt.ButlerOrganization || receipt.ShepherdChannel != "2012804957" ||
            receipt.ButlerChannel != "1578694838" ||
            ReadReceipt(root, $"{run:N}.machine-confirmed.json") != receipt ||
            ReadReceipt(root, $"{run:N}.machine-cleanup-intent.json") != receipt ||
            ReadReceipt(root, $"{run:N}.machine-cleanup-confirmed.json") != receipt) throw Rejected();
    }

    /// <summary>核對從原基線重組的精確回合，回復證據不可取代原機器意圖。</summary>
    internal static MachineReceipt RequireOriginalMachineIntent(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        var expected = CreateReceipt(root, run, shepherd, butler);
        return ReadReceipt(root, $"{run:N}.machine-intent.json") == expected ? expected : throw Rejected();
    }

    /// <summary>只驗收據之間對應的已清理失敗；此狀態不能被手機流程當作機器預演成功。</summary>
    internal static void RequireRecoveredFirstLogoRun(string root, Guid run)
    {
        var (shepherd, butler) = M1CleanupBaseline.LoadBefore(root, run);
        var original = RequireOriginalMachineIntent(root, run, shepherd, butler);
        if (ReadReceipt(root, $"{run:N}.first-logo-recovery-intent.json") != original ||
            ReadReceipt(root, $"{run:N}.first-logo-recovery-confirmed.json") != original ||
            !M1TenantCleanupBinding.Exists(Path.Combine(root, $"{run:N}.f12-cleanup-after.json")))
            throw Rejected();
    }

    /// <summary>有界讀取單一正式收據，不重建缺檔、不接受未驗欄位或連結，離開即歸還檔案。</summary>
    private static MachineReceipt ReadReceipt(string root, string name)
    {
        var path = Path.Combine(root, name);
        if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 1024) throw Rejected();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 3, AllowDuplicateProperties = false });
            return json.RootElement.Deserialize<MachineReceipt>(ReceiptJson) ?? throw Rejected();
        }
        catch (JsonException) { throw Rejected(); }
    }

    /// <summary>只從已驗證的原始雙基線建立回合收據，格式錯誤在任何步驟前拒絕。</summary>
    private static MachineReceipt CreateReceipt(string root, Guid run, M1CleanupBaseline shepherd, M1CleanupBaseline butler)
    {
        if (!Path.IsPathFullyQualified(root) || run == Guid.Empty) throw Rejected();
        M1CleanupBaseline.RequireRestored(shepherd, butler, shepherd, butler);
        return new(run, shepherd.OrganizationId, butler.OrganizationId, shepherd.Channel, butler.Channel);
    }

    /// <summary>固定拒絕文字，不回顯收據、租戶或檔案位置。</summary>
    private static InvalidDataException Rejected() => new("M1 machine run scope or cleanup evidence was refused.");

    /// <summary>只保存回合、核定組織及公開 Channel；不保存人的識別、訊息、卡片資料或外部憑據。</summary>
    internal sealed record MachineReceipt(Guid Run, Guid ShepherdOrganization, Guid ButlerOrganization,
        string ShepherdChannel, string ButlerChannel);
}
