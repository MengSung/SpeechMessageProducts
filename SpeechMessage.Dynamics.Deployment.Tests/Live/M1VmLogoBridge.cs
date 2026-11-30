/*
檔案整體說明
目的與定位：讓線 A／M1 用同一驗收程序發佈及精確回收甲、乙教會公開 Logo。
主要功能與流程：透過固定的 Windows PowerShell 路徑與版控腳本，將同輪確認 F12 清冊、合成 PNG 路徑與公開雜湊轉為單次操作。參數經專屬子程序環境傳遞，不拼接為指令；橋接腳本另重驗三鎖、清冊、VM 及 ACL。
使用邊界與維護：呼叫者必須先保存該次意圖並持有有效 M1 三鎖。程序及輸出管線歸本次呼叫獨占；不保留原始輸出，不傳帳密、會友值或 LINE 設定。逾時或取消只終結本機程序並排空已啟動工作，不能推定遠端已回復，也不重做。
失敗與驗證：合成測試檢查固定程式規格、清冊與參數邊界，不開子程序或 VM。真實驗收須以公開 HTTP 和獨立資料讀回確認。
*/
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單次 M1 圖片程序 owner；無跨租戶共享的程序、憑據或緩衝。</summary>
internal static class M1VmLogoBridge
{
    // Windows PowerShell 5.1 的 -File 使用本機預設字碼頁；只對固定方案腳本使用明確 UTF-8。
    private const string Launch = "$ErrorActionPreference='Stop'; try { $utf=[Text.UTF8Encoding]::new($false,$true); " +
        "$code=[IO.File]::ReadAllText($env:SPEECHMESSAGE_M1_LOGO_SCRIPT,$utf); " +
        "& ([scriptblock]::Create($code)) -Operation $env:SPEECHMESSAGE_M1_LOGO_OPERATION -Code $env:SPEECHMESSAGE_M1_LOGO_CODE " +
        "-Tenant $env:SPEECHMESSAGE_M1_LOGO_TENANT -FileName $env:SPEECHMESSAGE_M1_LOGO_NAME " +
        "-Sha $env:SPEECHMESSAGE_M1_LOGO_SHA -Source $env:SPEECHMESSAGE_M1_LOGO_SOURCE; exit 0 " +
        "} catch { [Console]::Error.WriteLine('M1_LOGO_OPERATION_FAILED ' + $_.Exception.GetType().Name); exit 1 }";

    /// <summary>純建立程序規格，核對本輪已確認租戶、精確核定網址及發佈／清理的互斥輸入。</summary>
    internal static ProcessStartInfo BuildStart(string repository, TestTenantManifest manifest, PublicAsset asset, bool publish, string? png)
    {
        if (!Path.IsPathFullyQualified(repository) || repository.StartsWith("\\\\", StringComparison.Ordinal) ||
            manifest is not { Organization: "goodshepherd20", Product: "GoodShepherd2", Code: "c001" or "c002",
                CreationOutcome: TestTenantCreationOutcome.Confirmed } || publish != (png is not null) ||
            (png is not null && (!Path.IsPathFullyQualified(png) || png.StartsWith("\\\\", StringComparison.Ordinal))))
            throw Rejected();

        repository = Path.GetFullPath(repository);
        string file = F7PublicLogoProbe.RequirePublishedPath(asset, manifest.TenantId);
        string script = Path.Combine(repository, "tools", "GoodShepherd2Test", "Invoke-M1PublicLogoFile.ps1");
        SchemaDeploymentCli.EnsureNoLinks(script);
        string? source = png is null ? null : Path.GetFullPath(png);
        if (source is not null) SchemaDeploymentCli.EnsureNoLinks(source);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            WorkingDirectory = repository, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(Launch)) }) start.ArgumentList.Add(argument);
        start.Environment["SPEECHMESSAGE_3P_LIVE_WP"] = "M1";
        start.Environment["SPEECHMESSAGE_M1_LOGO_SCRIPT"] = script;
        start.Environment["SPEECHMESSAGE_M1_LOGO_OPERATION"] = publish ? "Publish" : "Remove";
        start.Environment["SPEECHMESSAGE_M1_LOGO_CODE"] = manifest.Code;
        start.Environment["SPEECHMESSAGE_M1_LOGO_TENANT"] = manifest.TenantId.ToString("N");
        start.Environment["SPEECHMESSAGE_M1_LOGO_NAME"] = file;
        start.Environment["SPEECHMESSAGE_M1_LOGO_SHA"] = asset.Sha256;
        start.Environment["SPEECHMESSAGE_M1_LOGO_SOURCE"] = source ?? "";
        return start;
    }

    /// <summary>以仍有效的 M1 租約執行一次。僅接受符合操作的固定成功訊息；遠端結果未知時由原意圖對帳。</summary>
    internal static async Task RunAsync(string repository, TestTenantManifest manifest, PublicAsset asset, bool publish,
        string? png, F5PushLiveLockLease window, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        window.RequireActiveM1();
        var start = BuildStart(repository, manifest, asset, publish, png);
        if (!File.Exists(start.FileName) || !File.Exists(start.Environment["SPEECHMESSAGE_M1_LOGO_SCRIPT"])) throw Rejected();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        deadline.Token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw Rejected();
        var stdout = DrainAsync(child.StandardOutput, capture: true);
        var stderr = DrainAsync(child.StandardError, capture: false);
        try
        {
            await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException failure)
        {
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }
            await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("M1 logo operation result is unknown.", failure);
        }
        finally { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }

        string expected = publish ? "M1_LOGO_PUBLISHED" : "M1_LOGO_REMOVED";
        if (child.ExitCode != 0 || (await stdout.ConfigureAwait(false)).Trim() != expected) throw Rejected();
    }

    /// <summary>排空兩條管線；stdout 只保留上限內的固定回覆候選，stderr 從不保留。</summary>
    private static async Task<string> DrainAsync(StreamReader reader, bool capture)
    {
        const int limit = 512;
        var buffer = new char[limit];
        var output = new StringBuilder(capacity: 64, maxCapacity: limit);
        bool exceeded = false;
        while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) is var count && count > 0)
        {
            if (!capture || exceeded) continue;
            if (count > limit - output.Length) { exceeded = true; output.Clear(); }
            else output.Append(buffer, 0, count);
        }
        return exceeded ? "" : output.ToString();
    }

    /// <summary>固定拒絕分類，不帶外部程序輸出、路徑或資料。</summary>
    private static InvalidDataException Rejected() => new("M1 public logo operation was not confirmed.");
}
