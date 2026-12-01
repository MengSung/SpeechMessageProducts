<#
.SYNOPSIS
檔案整體說明：驗證F7唯一測試Logo的發佈與清理，不建立WinRM或操作IIS。
.DESCRIPTION
目的與定位：以隔離暫存根及合成內容執行正式檔案函式，核對精確租戶／檔名／SHA、先落候選及不可覆寫。
主要功能與流程：透過語法樹核對單一固定連線、逾時選項與拒絕重連，抽出目標身分檢查及檔案函式，以合成主機、標記及檔案驗證拒絕錯誤目標和越界清理。
使用邊界與維護：只操作本程序建立的暫存根，注入合成的管理者判斷；不開遠端工作階段。finally 核對目標仍在暫存根，清理本輪檔案與目錄。
失敗與驗證：輸出固定測試名及例外類型；任何未確認清理均不報通過。結果只代表離線的目標防護與檔案生命週期；實際 WinRM 認證與 VM ACL 須另行讀回。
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
    VmBridge_OnlyFixedIntegratedNegotiate = {
        $session = @($ast.FindAll({
            param($node)
            $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -ceq 'New-PSSession'
        }, $true))
        Assert-Condition ($session.Count -eq 1)
        Assert-Condition ($session[0].Extent.Text -match "-ComputerName '192\.168\.50\.20'\s+-Authentication Negotiate\s+-SessionOption")
        $code = ($tokens | Where-Object Kind -ne Comment | ForEach-Object Text) -join ' '
        Assert-Condition ($code -notmatch 'Get-VM|Import-Clixml|-VMId|-Credential|TrustedHosts|SkipCACheck|SkipCNCheck|SkipRevocationCheck')
        Assert-Condition ($code -match '-OpenTimeout 30000' -and $code -match '-OperationTimeout 30000' -and
            $code -match '-CancelTimeout 10000' -and $code -match '-MaximumRedirection 0' -and
            $code -match '-MaxConnectionRetryCount 0' -and $code -match 'Remove-PSSession')
        Assert-Condition ($code -notmatch '-NoEncryption')
    }
    VmBinding_RequiresExactMachineIdentityAndOwnedMarker = {
        $node = $ast.Find({
            param($item)
            $item -is [Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -ceq 'Assert-F7VmBinding'
        }, $true)
        Assert-Condition ($null -ne $node)
        . ([scriptblock]::Create($node.Extent.Text))
        $marker = Join-Path $root '.deployment-owner'
        $expected = 'GoodShepherd2Test/D365APP01/v1' + [char]13 + [char]10
        try {
            Assert-Rejected { Assert-F7VmBinding 'D365APP01' $true $root }
            [IO.File]::WriteAllText($marker, $expected)
            Assert-Condition (@(Assert-F7VmBinding 'D365APP01' $true $root).Count -eq 0)
            Assert-Rejected { Assert-F7VmBinding 'OTHER-VM' $true $root }
            Assert-Rejected { Assert-F7VmBinding 'D365APP01' $false $root }
            [IO.File]::WriteAllText($marker, ('x' * 129))
            Assert-Rejected { Assert-F7VmBinding 'D365APP01' $true $root }
            [IO.File]::WriteAllText($marker, $expected.Replace([string][char]13, ''))
            Assert-Rejected { Assert-F7VmBinding 'D365APP01' $true $root }
            [IO.File]::WriteAllText($marker, 'wrong-owner')
            Assert-Rejected { Assert-F7VmBinding 'D365APP01' $true $root }
        }
        finally { if ([IO.File]::Exists($marker)) { [IO.File]::Delete($marker) } }
    }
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
