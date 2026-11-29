/*
檔案整體說明
目的與定位：以合成 PowerShell 腳本驗證 F7 檔案橋接的 Windows 程序邊界，不開啟 WinRM、SQL、D365 或 LINE。
主要功能與流程：將 UTF-8 無 BOM 腳本置於帶空格、引號與繁中文字的獨立暫存方案根，經正式橋接呼叫探測、發佈及移除，子程序逐一比對公開參數。
故障注入與斷言：以大量標準錯誤證明管線持續排空，再注入多餘輸出與非零結束碼，確認即使含預期成功代碼仍拒絕模糊結果。取消案例等到子程序確實持有合成檔案，再取消並獨占重開確認程序已排空。
使用邊界與維護：每案只有自己建立的暫存目錄、腳本及檔案，測試時限由呼叫者管理，正在執行的子程序由橋接收回後才刪除目錄。合成結果只保護本機參數、編碼與程序釋放。
*/
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以實際 Windows PowerShell 子程序驗證橋接的啟動、輸出拒絕及取消路徑。</summary>
public sealed class F7VmLogoBridgeTests
{
    private const string ParamBlock = """
        param([string]$Operation,[string]$Tenant,[string]$FileName,[string]$Sha,[string]$Source)
        $ErrorActionPreference = 'Stop'
        Set-StrictMode -Version Latest
        """;

    /// <summary>固定啟動器須保存繁中腳本、方案工作目錄與拆開的參數。大量標準錯誤仍應能排空，且不可污染成功訊號。</summary>
    [Fact]
    public async Task PassesStrictUtf8AndSeparateArguments_AndDrainsErrorPipe()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var fixture = new BridgeFixture("""
            if (-not (Test-Path -LiteralPath './tools/GoodShepherd2Test/編碼探測.txt')) { throw 'working directory or UTF-8 lost' }
            if ($env:SPEECHMESSAGE_3P_LIVE_WP -cne 'F7') { throw 'wrong work package' }
            if (($Operation -ceq 'Publish') -ne ($Source -cne '')) { throw 'unexpected source' }
            if ($Operation -ceq 'Probe') {
                if ($Tenant -cne '' -or $FileName -cne '' -or $Sha -cne '') { throw 'unexpected probe values' }
            } else {
                $expected = ('a' * 64)
                if ($Tenant -cne '11111111111111111111111111111111' -or $Sha -cne $expected -or
                    $FileName -cne 'aaaaaaaaaaaaaaaa-0123456789abcdef.png') { throw 'incorrect asset values' }
                if ($Operation -ceq 'Publish' -and
                    [IO.File]::ReadAllText($Source, [Text.Encoding]::UTF8) -cne '合成圖片') { throw 'incorrect source path' }
            }
            [Console]::Error.WriteLine(('e' * 98304))
            switch -CaseSensitive ($Operation) {
                'Probe' { 'F7_LOGO_VM_READY' }
                'Publish' { 'F7_LOGO_PUBLISHED' }
                'Remove' { 'F7_LOGO_REMOVED' }
                default { throw 'unknown stage' }
            }
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var tenant = Guid.ParseExact("11111111111111111111111111111111", "N");
        const string file = "aaaaaaaaaaaaaaaa-0123456789abcdef.png";
        var asset = new PublicAsset(new Uri($"https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/{tenant:N}/{file}"),
            new string('a', 64));

        await F7VmLogoBridge.ProbeAsync(fixture.Root, timeout.Token);
        await F7VmLogoBridge.PublishAsync(fixture.Root, asset, tenant, fixture.Source, timeout.Token);
        await F7VmLogoBridge.RemoveAsync(fixture.Root, asset, tenant, timeout.Token);
    }

    /// <summary>輸出數量超限或離開碼非零時，子程序的成功字串不能掩蓋真實失敗。</summary>
    [Theory]
    [InlineData("'F7_LOGO_VM_READY'; 'another output'")]
    [InlineData("'F7_LOGO_VM_READY'; ('X' * 1024)")]
    [InlineData("'F7_LOGO_VM_READY'; exit 4")]
    public async Task RejectsAmbiguousOrUnsuccessfulResult(string body)
    {
        if (!OperatingSystem.IsWindows()) return;

        using var fixture = new BridgeFixture(body);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Assert.ThrowsAsync<InvalidDataException>(() => F7VmLogoBridge.ProbeAsync(fixture.Root, timeout.Token));
    }

    /// <summary>等到合成程序拿到檔案控制權才取消，等待橋接返回並立即獨占檔案，避免以固定等待推測是否已關閉。</summary>
    [Fact]
    public async Task CancelAfterChildStarts_ReleasesProcessOwnedHandle()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var fixture = new BridgeFixture("""
            $hold = [IO.File]::Open((Join-Path (Get-Location).Path 'held.txt'), 'CreateNew', 'Write', 'None')
            try {
                [IO.File]::WriteAllText((Join-Path (Get-Location).Path 'armed.txt'), 'armed')
                Start-Sleep -Seconds 60
            } finally { $hold.Dispose() }
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task operation = F7VmLogoBridge.ProbeAsync(fixture.Root, timeout.Token);
        try
        {
            while (!File.Exists(Path.Combine(fixture.Root, "armed.txt")) && !operation.IsCompleted)
                await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
            Assert.True(File.Exists(Path.Combine(fixture.Root, "armed.txt")));
        }
        finally
        {
            await timeout.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        }
        using var exclusive = File.Open(Path.Combine(fixture.Root, "held.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>唯一擁有全部合成檔，建立與處置都限於由同一測試建立的暫存子樹。</summary>
    private sealed class BridgeFixture : IDisposable
    {
        /// <summary>帶特殊字元的方案根，驗證不經字串拼接解析命令。</summary>
        internal string Root { get; }

        /// <summary>發佈案例的合成來源，子程序讀取後即關閉。</summary>
        internal string Source { get; }

        /// <summary>產生不呼叫外部系統的腳本及兩個帶繁中文字的輸入。</summary>
        internal BridgeFixture(string body)
        {
            Root = Directory.CreateTempSubdirectory("F7 測試 '").FullName;
            Source = Path.Combine(Root, "合成 '目標.png");
            try
            {
                string tools = Directory.CreateDirectory(Path.Combine(Root, "tools", "GoodShepherd2Test")).FullName;
                File.WriteAllText(Path.Combine(tools, "編碼探測.txt"), "", Encoding.UTF8);
                File.WriteAllText(Path.Combine(tools, "Invoke-F7PublicLogoFile.ps1"), ParamBlock + Environment.NewLine + body,
                    new UTF8Encoding(false, true));
                File.WriteAllText(Source, "合成圖片", new UTF8Encoding(false, true));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>只在橋接已排空後移除自有目錄，連結或目錄邊界改變則拒絕清理。</summary>
        public void Dispose()
        {
            SchemaDeploymentCli.EnsureNoLinks(Root);
            if (!string.Equals(Path.GetDirectoryName(Root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("F7 fixture root changed.");
            Directory.Delete(Root, recursive: true);
        }
    }
}
