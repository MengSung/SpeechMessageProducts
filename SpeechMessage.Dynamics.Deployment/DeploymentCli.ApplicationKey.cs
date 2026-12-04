/*
 * 檔案整體說明
 * 目的與定位：提供 C-032 替代鍵前置檢查的部署工具唯讀入口。
 * 主要功能與流程：只允許核准測試組織與固定語法，向共用 connector 借單次租約，盤點完成後
 * 輸出空值、非空值、重複數及索引狀態。只有成功完成盤點才輸出結果。
 * 使用邊界與維護：租約先依同步 I/O 歸還，再處理故障。只輸出固定文字及計數，不保存識別、
 * 密碼、請求、SDK 或背景狀態，不建立寫鎖或進行套用。實機須按既有環境放行條件操作。
 */
using System;
using System.IO;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment;

internal static partial class DeploymentCli
{
    /// <summary>校驗命令與組織後執行唯讀盤點，固定回報狀態，例外走共用診斷。</summary>
    private static int RunApplicationKeyInspection(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, CancellationToken cancellationToken)
    {
        if (target.Kind != "test" || target.Name != ApplicationKeyReadiness.Organization ||
            args is not [ApplicationKeyReadiness.Command, "--org", ApplicationKeyReadiness.Organization])
        {
            output.WriteLine("Application key inspection requires the approved test organization and read-only syntax.");
            return 2;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var lease = connector.Connect(target.Name);
            var result = ApplicationKeyReadiness.Inspect(lease.Service, cancellationToken);
            output.WriteLine(FormattableString.Invariant(
                $"Application key: rows={result.Total} empty={result.Empty} populated={result.Populated} duplicates={result.Duplicates} index={result.IndexStatus} decision={result.Decision}"));
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteLine("Application key inspection cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("Application key inspection diagnostic reporting failed."); } catch { } }
            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine($"Application key inspection failed ({exception.GetType().Name}).");
            return 1;
        }
    }
}
