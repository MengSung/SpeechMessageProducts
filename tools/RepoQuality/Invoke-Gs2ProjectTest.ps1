<#
檔案整體說明

目的與定位：提供好牧人 2.0 各線共用的專案層 VSTest 啟動入口，避免命令列誤用 TestCategory、漏排實機分類或用 OR、runsettings 擴張選取。
主要功能與流程：只接受本工作樹內的 csproj 和固定參數，依 02 §4 建立完整 Category 排除式，另排除通用 Live；定向時再以 AND 接單一測試名稱片段。LiveGS2 另要求明示旗標、goodshepherd20 和單一工作包；需持有的操作鎖與測試資料前置仍由各案例查驗。安全入口不接受任意 shell 片段，所有篩選都以 ArgumentList 逐項傳入。
信任邊界：專案、分類與組織均先驗證，直接以 ArgumentList 傳給 dotnet，不解析任意 Shell 片段或轉送 MSBuild／VSTest 覆寫。停用 MSBuild 回應檔，子程序移除繼承的篩選及 runsettings 覆寫；保留同一工作樹與本輪測試組態。
資源生命週期：每次只擁有一個同步等待的測試子程序，不保存與分享任何測試識別、憑證或程序。中止時終止仍活躍的子程序樹、等待結束並釋放 handle；保留測試 exit code，無效參數先拒絕。
驗證與維護：用啟動測試拒絕錯欄名、覆寫、正向實機篩選與錯組織；以僅列舉的真專案檢查合法定向及明示 LiveGS2 工作包，再以離線測試執行確認實際結果。測試輸出由呼叫端保存，入口本身不保存帳號、Token、User Secrets、連線字串或跨租戶資料。
#>
#requires -Version 7.0


[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)][string] $Project,
    [ValidateSet('Debug', 'Release')][string] $Configuration = 'Release',
    [ValidatePattern('\A[A-Za-z0-9_.]+\z')][string] $TestName,
    [switch] $Live,
    [ValidateSet('goodshepherd20')][string] $Organization,
    [ValidatePattern('\A[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*\z')][string] $WorkPackage,
    [switch] $ReadbackOnly,
    [switch] $NoBuild,
    [switch] $ListTests,
    [string] $ResultsDirectory
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot, '..', '..'))
$projectPath = [IO.Path]::GetFullPath($Project, $repoRoot)
$projectRelative = [IO.Path]::GetRelativePath($repoRoot, $projectPath)
if ([IO.Path]::IsPathRooted($projectRelative) -or $projectRelative -eq '..' -or
    $projectRelative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal) -or
    [IO.Path]::GetExtension($projectPath) -ne '.csproj' -or -not [IO.File]::Exists($projectPath)) {
    throw 'GS2TEST003: project must be a csproj inside this worktree.'
}
for ($item = Get-Item -LiteralPath $projectPath; $item.FullName -ne $repoRoot; $item = Get-Item -LiteralPath (Split-Path -Parent $item.FullName)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'GS2TEST003: project path must not cross a link or junction.'
    }
}

$offlineCategories = @('P7Live', 'P8Live', 'PaymentsLive', 'SqlIntegration', 'Live3P', 'LiveEI', 'LiveGS2', 'Live')
$legacyLiveCategories = @('P7Live', 'P8Live', 'PaymentsLive', 'SqlIntegration', 'Live3P', 'LiveEI', 'Live')
if ($Live) {
    if ($Organization -cne 'goodshepherd20' -or -not $WorkPackage -or $TestName) {
        throw 'GS2TEST003: live mode requires goodshepherd20 and one work package.'
    }
    $conditions = @('Category=LiveGS2')
    if ($ReadbackOnly) { $conditions += 'Kind=D365Readback' }
    $conditions += "WP=$WorkPackage"
    $conditions += $legacyLiveCategories | ForEach-Object { "Category!=$_" }
} else {
    if ($Organization -or $WorkPackage -or $ReadbackOnly) {
        throw 'GS2TEST003: live organization, work package and readback require -Live.'
    }
    $conditions = @()
    if ($TestName) { $conditions += "FullyQualifiedName~$TestName" }
    $conditions += $offlineCategories | ForEach-Object { "Category!=$_" }
}
$filter = $conditions -join '&'

$dotnet = Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1
$start = [Diagnostics.ProcessStartInfo]::new($dotnet.Source)
$start.WorkingDirectory = $repoRoot
$start.UseShellExecute = $false
foreach ($name in @('VSTestTestCaseFilter', 'VSTestCLIRunSettings', 'VSTestSetting', 'RunSettingsFilePath')) {
    [void]$start.Environment.Remove($name)
}
foreach ($argument in @('test', $projectPath, '-c', $Configuration, '--filter', $filter, '-noAutoResponse')) {
    $start.ArgumentList.Add($argument)
}
if ($NoBuild) { $start.ArgumentList.Add('--no-build') }
if ($ListTests) { $start.ArgumentList.Add('--list-tests') }
if ($ResultsDirectory) {
    foreach ($argument in @('--results-directory', [IO.Path]::GetFullPath($ResultsDirectory, $repoRoot), '--logger', 'trx;LogFilePrefix=tests')) {
        $start.ArgumentList.Add($argument)
    }
}

[Console]::WriteLine("GS2 test project $projectRelative")
[Console]::WriteLine("Effective filter $filter")
$process = [Diagnostics.Process]::Start($start)
try {
    while (-not $process.WaitForExit(250)) {
        # 定期回到 PowerShell，讓中止能進入 finally 清理實際啟動的程序樹。
    }
    $exitCode = $process.ExitCode
} finally {
    try {
        if (-not $process.HasExited) {
            $process.Kill($true)
            $process.WaitForExit()
        }
    } finally {
        $process.Dispose()
    }
}
exit $exitCode
