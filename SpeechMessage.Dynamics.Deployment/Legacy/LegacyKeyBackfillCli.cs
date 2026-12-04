/*
 * 檔案整體說明
 *
 * 目的與定位：將 G2-0 舊列鍵值盤點與補值接至共同部署入口。參數僅允許正式白名單的
 * goodshepherd20 測試組織。
 * 主要功能與流程：預設只讀，須明確指定 --apply 才能取得組織寫入鎖。
 * 套用前依計畫由操作者持協作環境鎖；本命令另取得部署工具共用的機器層級組織鎖。
 * 核心查證實際連線與已發布欄位。輸出只含六組固定實體／欄位名稱及計數，不顯示業務原值。
 *
 * 使用邊界與維護：每一命令獨占一個同步 SDK 租約。成功、故障或取消時先歸還租約再釋放寫鎖，
 * 所有租約釋放後才交共用診斷入口。沒有重試、背景工作、連線快取或跨組織可變狀態。
 * 版本衝突、傳輸故障及取消須重新盤點實際筆數。由合成 CLI 測試驗證目標限制、寫入範圍及租約歸還。
 */
using System;
using System.IO;
using System.Threading;

namespace SpeechMessage.Dynamics.Deployment.Legacy;

/// <summary>僅允許對核准的 1.5 測試複本執行六表盤點與條件式補鍵。</summary>
internal static class LegacyKeyBackfillCli
{
    internal const string CommandName = "backfill-legacy-keys";

    /// <summary>
    /// 先驗證命令與目標，再使用單一合規租約執行。衝突回 1 並保留各表計數，
    /// 取消回 130，未授權的目標或參數回 2 且不建立租約。
    /// </summary>
    internal static int Run(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string sharedLockDirectory, string? artifactRoot,
        TimeSpan? writeLockTimeout, CancellationToken cancellationToken)
    {
        if (target.Kind != "test" || target.Name != LegacyKeyBackfill.Organization ||
            args is not ([CommandName, "--org", LegacyKeyBackfill.Organization] or
                [CommandName, "--org", LegacyKeyBackfill.Organization, "--apply"]))
        {
            output.WriteLine("Legacy key backfill arguments are invalid or outside the approved test scope.");
            return 2;
        }

        var apply = args.Length == 4;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var writeLock = apply
                ? AcquireWriteLock(target.Name, sharedLockDirectory, artifactRoot, writeLockTimeout, cancellationToken)
                : null;
            cancellationToken.ThrowIfCancellationRequested();
            using var lease = connector.Connect(target.Name);
            var counts = LegacyKeyBackfill.Run(lease.Service, apply, cancellationToken);
            var hasConflict = false;
            foreach (var count in counts)
            {
                hasConflict |= count.Conflicts != 0;
                output.WriteLine(FormattableString.Invariant(
                    $"{count.Entity}.{count.Field} rows={count.TotalRows} empty={count.EmptyRows} conflicts={count.Conflicts} filled={count.FilledRows}"));
            }

            return hasConflict ? 1 : 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Command cancelled.");
            return 130;
        }
        catch (Exception failure)
        {
            try { report(failure); }
            catch { try { Console.Error.WriteLine("Legacy key backfill diagnostic reporting failed."); } catch { } }
            output.WriteLine("Legacy key backfill failed (" + failure.GetType().Name + "). Reinspect the counts before continuing.");
            DeploymentCli.WriteSupplementalFailureDiagnostics(failure, output);
            return 1;
        }
    }

    /// <summary>套用時使用既有雙層組織寫鎖，產品根與合成測試根均由共同入口提供。</summary>
    private static OrganizationWriteLock AcquireWriteLock(string organization, string sharedLockDirectory,
        string? artifactRoot, TimeSpan? writeLockTimeout, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(artifactRoot ?? Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts", "d365"));
        var organizationRoot = Path.Combine(root, organization);
        Schema.SchemaDeploymentCli.EnsureNoLinks(organizationRoot);
        return OrganizationWriteLock.Acquire(organizationRoot, writeLockTimeout ?? TimeSpan.FromMinutes(5),
            sharedLockDirectory, cancellationToken);
    }
}
