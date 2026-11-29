<#
.SYNOPSIS
檔案整體說明：驗證F7唯一測試Logo的發佈與清理，不建立WinRM或操作IIS。
.DESCRIPTION
目的與定位：以隔離暫存根及合成內容執行正式檔案函式，核對精確租戶／檔名／SHA、先落候選及不可覆寫。
主要功能與流程：透過語法樹只載入目標檔案函式，以強制候選檢查、異常輸入、既有檔與非空租戶目錄測試fail-closed。
使用邊界與維護：僅操作本程序建立的Temp根；finally核對目標仍在原根後確定清理。沒有認證、產品資料、伺服器或背景工作。
失敗與驗證：輸出固定測試名及例外類型；任何未確認清理均不報通過。結果只代表離線檔案生命週期。
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$tokens = $null
$errors = $null
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Invoke-F7PublicLogoFile.ps1'), [Text.UTF8Encoding]::new($false, $true))
$ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw 'F7_FILE_PARSE_FAILED' }
foreach ($name in @('Assert-F7NoReparse', 'Get-F7BytesSha', 'Invoke-F7FixtureFile')) {
    $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name }, $true)
    if ($null -eq $node) { throw 'F7_FILE_FUNCTION_MISSING' }
    . ([scriptblock]::Create($node.Extent.Text))
}

function Assert-Condition {
    param([bool]$Condition)
    # 測試失敗只輸出固定代碼，避免回顯完整路徑或內容。

    if (-not $Condition) { throw 'F7_FILE_ASSERTION_FAILED' }
}

function Assert-Rejected {
    param([scriptblock]$Action)
    # 明確確認例外，而非假設未出現點檢成功就代表舊檔無變動。

    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Assert-Condition $rejected
}

$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = [IO.Path]::GetFullPath((Join-Path $temp ('f7-fixture-' + [guid]::NewGuid().ToString('N'))))
$tenant = [guid]::NewGuid().ToString('N')
[byte[]]$bytes = @(137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3)
$hashStream = [IO.MemoryStream]::new($bytes)
try { $sha = (Get-FileHash -InputStream $hashStream -Algorithm SHA256).Hash.ToLowerInvariant() }
finally { $hashStream.Dispose() }
$file = $sha.Substring(0, 16) + '-0123456789abcdef.png'
$tenantPath = Join-Path (Join-Path $root 'GoodShepherd2') $tenant
$target = Join-Path $tenantPath $file
$failures = 0
$cases = [ordered]@{
    PublishAndRemove_OnlyExactFileChanges = {
        Assert-Condition ((Invoke-F7FixtureFile $root 'Publish' $tenant $file $sha $bytes) -ceq 'F7_LOGO_PUBLISHED')
        Assert-Condition ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $sha)
        Assert-Condition (@(Get-ChildItem -LiteralPath $tenantPath -Force).Count -eq 1)
        Assert-Condition ((Invoke-F7FixtureFile $root 'Remove' $tenant $file $sha $null) -ceq 'F7_LOGO_REMOVED')
        Assert-Condition (-not [IO.Directory]::Exists($tenantPath))
    }
    ExistingTenant_IsNotTakenOver = {
        [IO.Directory]::CreateDirectory($tenantPath) | Out-Null
        [IO.File]::WriteAllText($target, 'original')
        try {
            Assert-Rejected { Invoke-F7FixtureFile $root 'Publish' $tenant $file $sha $bytes }
            Assert-Condition ([IO.File]::ReadAllText($target) -ceq 'original')
            Assert-Rejected { Invoke-F7FixtureFile $root 'Remove' $tenant $file $sha $null }
            Assert-Condition ([IO.File]::ReadAllText($target) -ceq 'original')
        }
        finally { [IO.File]::Delete($target); [IO.Directory]::Delete($tenantPath, $false) }
    }
    BadFilenameOrHash_DoesNotCreateTenant = {
        Assert-Rejected { Invoke-F7FixtureFile $root 'Publish' $tenant '../escape.png' $sha $bytes }
        Assert-Rejected { Invoke-F7FixtureFile $root 'Publish' $tenant $file $sha ([byte[]]@(1,2,3)) }
        Assert-Rejected { Invoke-F7FixtureFile $root 'Publish' '00000000000000000000000000000000' $file $sha $bytes }
        Assert-Condition (-not [IO.Directory]::Exists($tenantPath))
    }
    ChangedOrWideCleanup_LeavesNeighborAndOwner = {
        Assert-Condition ((Invoke-F7FixtureFile $root 'Publish' $tenant $file $sha $bytes) -ceq 'F7_LOGO_PUBLISHED')
        $neighbor = Join-Path $tenantPath 'other.png'
        [IO.File]::WriteAllText($neighbor, 'not ours')
        try {
            Assert-Rejected { Invoke-F7FixtureFile $root 'Remove' $tenant $file $sha $null }
            Assert-Condition ([IO.File]::Exists($target) -and [IO.File]::ReadAllText($neighbor) -ceq 'not ours')
        }
        finally { [IO.File]::Delete($neighbor) }
        Assert-Condition ((Invoke-F7FixtureFile $root 'Remove' $tenant $file $sha $null) -ceq 'F7_LOGO_REMOVED')
    }
}
try {
    [IO.Directory]::CreateDirectory($root) | Out-Null
    foreach ($entry in $cases.GetEnumerator()) {
        try { & $entry.Value; Write-Output ('PASS ' + $entry.Key) }
        catch { $failures++; Write-Output ('FAIL ' + $entry.Key + ' type=' + $_.Exception.GetType().Name) }
    }
}
finally {
    $absolute = [IO.Path]::GetFullPath($root)
    if (-not $absolute.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($absolute) -cnotmatch '^f7-fixture-[a-f0-9]{32}$') { throw 'F7_LOCAL_CLEANUP_SCOPE' }
    if ([IO.Directory]::Exists($absolute)) { [IO.Directory]::Delete($absolute, $true) }
}
Write-Output ('F7 file operation offline: ' + ($cases.Count - $failures) + '/' + $cases.Count)
if ($failures -ne 0) { exit 1 }
