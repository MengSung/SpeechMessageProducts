/*
檔案整體說明
目的與定位：F7測試協調者的唯一VM檔案接線。使用既有受限PowerShell腳本，在固定VM作唯讀探測、單檔發佈或精確移除。
主要功能與流程：從已驗方案根解析腳本，明確建構階段及公開路徑的個別程序參數，不經shell拼字串或讀機密。只接收單一預期成功代碼；原始stdout/stderr不可進測試報告。
使用邊界與維護：外層須全程持B/F7三鎖並在遠端寫入前落盤；本檔不開D365或LINE。程序與管線只由當次呼叫擁有，有界期限後終止自己的程序並等待輸出排空。可能已生效的遠端動作仍應視為未知，不重送、不盲目移除。
*/
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只執行核定VM腳本，輸入來源為本輪產品產生的公開純值，不作上傳API。</summary>
internal static class F7VmLogoBridge
{
    /// <summary>驗身分及既有ACL，不會改遠端檔案。</summary>
    internal static Task ProbeAsync(string repository, CancellationToken ct) => RunAsync(repository, "Probe",
        "F7_LOGO_VM_READY", null, Guid.Empty, null, ct);

    /// <summary>只發佈這張已驗合成PNG，不覆寫既有資料；父程序必須在呼叫前保存本輪處置證據。</summary>
    internal static Task PublishAsync(string repository, PublicAsset asset, Guid tenant, string png, CancellationToken ct) =>
        RunAsync(repository, "Publish", "F7_LOGO_PUBLISHED", asset, tenant, png, ct);

    /// <summary>只清除該次已確認公開PNG；未知提交時不得呼叫。</summary>
    internal static Task RemoveAsync(string repository, PublicAsset asset, Guid tenant, CancellationToken ct) =>
        RunAsync(repository, "Remove", "F7_LOGO_REMOVED", asset, tenant, null, ct);

    /// <summary>啟動固定系統PowerShell及受版控腳本，等待固定結果或可診斷的失敗；不記錄路徑或原始程序輸出。</summary>
    private static async Task RunAsync(string repository, string stage, string expected, PublicAsset? asset, Guid tenant,
        string? source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string script = Path.GetFullPath(Path.Combine(repository, "tools", "GoodShepherd2Test", "Invoke-F7PublicLogoFile.ps1"));
        SchemaDeploymentCli.EnsureNoLinks(script);
        if (!File.Exists(script)) throw Rejected();
        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell)) throw Rejected();
        var settings = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = repository
        };
        // Windows PowerShell 5.1 的 -File 依系統字碼頁讀取無 BOM 腳本，固定啟動器改用嚴格 UTF-8 讀取。
        // 所有路徑、階段及公開識別透過子程序的專屬環境傳入，由啟動器逐項交給腳本參數，不形成可執行文字。
        const string launcher = "$ErrorActionPreference='Stop'; try { $utf=[Text.UTF8Encoding]::new($false,$true); " +
            "$source=[IO.File]::ReadAllText($env:SPEECHMESSAGE_F7_SCRIPT,$utf); " +
            "& ([scriptblock]::Create($source)) -Operation $env:SPEECHMESSAGE_F7_OPERATION " +
            "-Tenant $env:SPEECHMESSAGE_F7_TENANT -FileName $env:SPEECHMESSAGE_F7_FILE " +
            "-Sha $env:SPEECHMESSAGE_F7_SHA -Source $env:SPEECHMESSAGE_F7_SOURCE; exit 0 } catch { " +
            "[Console]::Error.WriteLine('F7_FILE_OPERATION_FAILED ' + $_.Exception.GetType().Name); exit 1 }";
        foreach (string item in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher)) })
            settings.ArgumentList.Add(item);
        settings.Environment["SPEECHMESSAGE_3P_LIVE_WP"] = "F7";
        settings.Environment["SPEECHMESSAGE_F7_SCRIPT"] = script;
        settings.Environment["SPEECHMESSAGE_F7_OPERATION"] = stage;
        settings.Environment["SPEECHMESSAGE_F7_TENANT"] = "";
        settings.Environment["SPEECHMESSAGE_F7_FILE"] = "";
        settings.Environment["SPEECHMESSAGE_F7_SHA"] = "";
        settings.Environment["SPEECHMESSAGE_F7_SOURCE"] = "";
        if (asset is not null)
        {
            string file = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
            settings.Environment["SPEECHMESSAGE_F7_TENANT"] = tenant.ToString("N");
            settings.Environment["SPEECHMESSAGE_F7_FILE"] = file;
            settings.Environment["SPEECHMESSAGE_F7_SHA"] = asset.Sha256;
        }
        if (source is not null)
        {
            string resolved = Path.GetFullPath(source);
            SchemaDeploymentCli.EnsureNoLinks(resolved);
            settings.Environment["SPEECHMESSAGE_F7_SOURCE"] = resolved;
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        using var child = Process.Start(settings) ?? throw Rejected();
        Task<string> stdout = DrainAsync(child.StandardOutput, capture: true);
        Task<string> stderr = DrainAsync(child.StandardError, capture: false);
        try
        {
            await child.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException failure)
        {
            // 客戶端離開不證明伺服器未修改；只收回此程序及管線，不指示遠端刪除未知候選。
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }
            await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("F7 VM file operation result is unknown.", failure);
        }
        finally { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }
        if (child.ExitCode != 0 || !string.Equals((await stdout.ConfigureAwait(false)).Trim(), expected, StringComparison.Ordinal))
            throw Rejected();
    }

    /// <summary>始終排空管線以防程序互等；最多保留512字元安全結果候選，stderr從不留存。</summary>
    private static async Task<string> DrainAsync(StreamReader reader, bool capture)
    {
        var output = new StringBuilder(capacity: 128, maxCapacity: 512);
        var buffer = new char[512];
        bool tooLong = false;
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0) break;
            if (!capture || tooLong) continue;
            if (output.Length + read > 512) { tooLong = true; output.Clear(); }
            else output.Append(buffer, 0, read);
        }
        return tooLong ? "" : output.ToString();
    }

    /// <summary>固定錯誤類別，原始外部診斷不得回顯到一般測試。</summary>
    private static InvalidDataException Rejected() => new("F7 VM file operation was not confirmed.");
}
