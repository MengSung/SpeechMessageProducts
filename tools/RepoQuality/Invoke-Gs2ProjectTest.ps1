<#
檔案整體說明

目的與定位：提供好牧人 2.0 各線共用的專案層 VSTest 啟動入口，避免命令列誤用 TestCategory、漏排實機分類或用 OR、runsettings 擴張選取。
主要功能與流程：只接受本工作樹內的 csproj 和固定參數，依 02 §4 建立完整 Category 排除式，另排除通用 Live；定向時再以 AND 接單一測試名稱片段。LiveGS2 另要求明示旗標、goodshepherd20 和單一工作包，並僅把該工作包寫入子程序 GS2_D365_READBACK；離線執行會清除此變數。所有模式在啟動程序及取得鎖前，先檢查索引、工作檔衝突標記與兩層 Git 差異。實機執行先獨占 lanes/gs2 協作鎖並拒絕舊鎖衝突，列舉與離線免鎖。子程序退出後只移除本次識別相符的鎖。
使用邊界與維護：專案、分類與組織均先驗證，直接以 ArgumentList 傳給 dotnet，不解析任意 Shell 片段或轉送 MSBuild／VSTest 覆寫。停用 MSBuild 回應檔，子程序移除繼承的篩選及 runsettings 覆寫；保留同一工作樹與本輪測試組態。
生命週期與失敗處理：每次只擁有一個同步等待的測試子程序，不保存與分享任何測試識別、憑證或程序。中止時終止仍活躍的子程序樹、等待結束並釋放 handle；保留測試 exit code，無效參數先拒絕。
驗證：用啟動測試拒絕錯欄名、覆寫、正向實機篩選與錯組織；以僅列舉的真專案檢查合法定向及明示 LiveGS2 工作包，再以離線測試執行確認實際結果。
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
    throw 'GS2TEST003: Select a test project .csproj inside this worktree.'
}
for ($item = Get-Item -LiteralPath $projectPath; $item.FullName -ne $repoRoot; $item = Get-Item -LiteralPath (Split-Path -Parent $item.FullName)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'GS2TEST003: The project path cannot traverse a link or junction.'
    }
}

$offlineCategories = @('P7Live', 'P8Live', 'PaymentsLive', 'SqlIntegration', 'Live3P', 'LiveEI', 'LiveGS2', 'Live')
$legacyLiveCategories = @('P7Live', 'P8Live', 'PaymentsLive', 'SqlIntegration', 'Live3P', 'LiveEI', 'Live')
if ($Live) {
    if ($Organization -cne 'goodshepherd20' -or -not $WorkPackage -or $TestName) {
        throw 'GS2TEST003: Live tests require goodshepherd20 and exactly one work package.'
    }
    $conditions = @('Category=LiveGS2')
    if ($ReadbackOnly) { $conditions += 'Kind=D365Readback' }
    $conditions += "WP=$WorkPackage"
    $conditions += $legacyLiveCategories | ForEach-Object { "Category!=$_" }
} else {
    if ($Organization -or $WorkPackage -or $ReadbackOnly) {
        throw 'GS2TEST003: Organization, work package, and readback selection require -Live.'
    }
    $conditions = @()
    if ($TestName) { $conditions += "FullyQualifiedName~$TestName" }
    $conditions += $offlineCategories | ForEach-Object { "Category!=$_" }
}
$filter = $conditions -join '&'

Push-Location -LiteralPath $repoRoot
try {
    & python (Join-Path $PSScriptRoot 'check_conflict_markers.py')
    if ($LASTEXITCODE -ne 0) { throw 'GS2TEST005: Repository conflict or diff check failed.' }
} finally {
    Pop-Location
}

$dotnet = Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1
$start = [Diagnostics.ProcessStartInfo]::new($dotnet.Source)
$start.WorkingDirectory = $repoRoot
$start.UseShellExecute = $false
foreach ($name in @('VSTestTestCaseFilter', 'VSTestCLIRunSettings', 'VSTestSetting', 'RunSettingsFilePath')) {
    [void]$start.Environment.Remove($name)
}
[void]$start.Environment.Remove('GS2_D365_READBACK')
if ($Live) { $start.Environment['GS2_D365_READBACK'] = $WorkPackage }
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
$ownedLock = $null
try {
    if ($Live -and -not $ListTests) {
        $common = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'SpeechMessage'
        $directory = Join-Path $common 'lanes/gs2'
        foreach ($folder in @($common, (Join-Path $common 'lanes'), $directory)) {
            if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'GS2TEST004: Invalid coordination directory.'
            }
        }
        foreach ($legacy in @('locks/test-env.lock', 'locks/test-env-d365.lock', 'lanes/gs2/test-env.lock')) {
            if (Test-Path -LiteralPath (Join-Path $common $legacy)) { throw 'GS2TEST004: Existing environment lock.' }
        }
        $lockPath = Join-Path $directory 'test-env-d365.lock'
        $lane = switch (Split-Path $repoRoot -Leaf) {
            'gs2-lane-a' { 'A' }
            'gs2-lane-b' { 'B' }
            'gs2-lane-c' { 'C' }
            default { throw 'GS2TEST004: Live tests require a lane worktree.' }
        }
        $stamp = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Taipei Standard Time').ToString('yyyy-MM-dd HH:mm')
        $owner = "lane=$lane wp=$WorkPackage start=$stamp purpose=LiveGS2-$([Guid]::NewGuid().ToString('N'))"
        $stream = [IO.File]::Open($lockPath, 'CreateNew', 'Write', 'None')
        try {
            $stream.Write([Text.Encoding]::UTF8.GetBytes($owner))
            $stream.Flush($true)
            $ownedLock = $owner
        } catch {
            $stream.Dispose()
            [IO.File]::Delete($lockPath)
            throw
        } finally {
            $stream.Dispose()
        }
    }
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
} finally {
    if ($ownedLock -and [IO.File]::ReadAllText($lockPath) -ceq $ownedLock) {
        [IO.File]::Delete($lockPath)
    }
}
exit $exitCode
