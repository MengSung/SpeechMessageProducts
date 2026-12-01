<#
.SYNOPSIS
檔案整體說明：線 A 的 M1 專用公開 Logo 跨機發佈與精確回收。
.DESCRIPTION
目的與定位：只對核定測試 VM 的公開圖片根執行 M1 單檔操作。
主要功能與流程：由 F7 既有的精確 ACL 函式載入器取得部署定義，包括部署遠端區塊內的私有目錄檢查；只取函式、不執行部署入口。依序借用三把 M1 鎖，核對本方案的確認 F12 清冊、正式主鍵、VM 所有權及 ACL。只接收合成 PNG 路徑、公開主鍵及摘要，不接受憑據、目標主機或任意遠端指令。
使用邊界與維護：單次工作階段由本腳本獨占；完成或失敗均先排空並移除工作階段，再反序關閉鎖與清冊把手。出錯不自動重送，也不刪除結果不明的檔案。上層先持久化發佈／回收意圖，並以公開讀回另行驗證。離線測試只驗證輸入及鎖隔離，不證明遠端操作成功。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Publish','Remove')][string]$Operation,
    [Parameter(Mandatory)][ValidateSet('c001','c002')][string]$Code,
    [Parameter(Mandatory)][string]$Tenant,
    [Parameter(Mandatory)][string]$FileName,
    [Parameter(Mandatory)][string]$Sha,
    [string]$Source = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-M1LogoLock {
    param([string]$Body)
    # 鎖只接受原有時間戳格式與明確的線 A／M1 所有權。
    $parts = @($Body.TrimStart([char]0xFEFF).Trim() -csplit '\s+')
    $start = @($parts | Where-Object { $_.StartsWith('start=', [StringComparison]::Ordinal) })
    $time = [DateTimeOffset]::MinValue
    if ($parts.Count -ne 3 -or $parts -cnotcontains 'lane=A' -or $parts -cnotcontains 'wp=M1' -or
        $start.Count -ne 1 -or -not [DateTimeOffset]::TryParseExact($start[0].Substring(6), 'O',
            [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$time)) {
        throw 'M1_FILE_LOCK_OWNER'
    }
}

function Assert-M1LogoManifest {
    param($Manifest, [string]$ExpectedCode, [string]$ExpectedTenant)
    # 檔名及呼叫端參數不能單獨授權；正式列須來自同一確認清冊，並拒絕重複主鍵。
    if ($ExpectedCode -cnotin @('c001','c002') -or $ExpectedTenant -cnotmatch '^[a-f0-9]{32}$' -or
        $ExpectedTenant -ceq '00000000000000000000000000000000' -or $null -eq $Manifest -or
        $Manifest.version -cne 2 -or $Manifest.organization -cne 'goodshepherd20' -or
        $Manifest.product -cne 'GoodShepherd2' -or $Manifest.code -cne $ExpectedCode -or
        $Manifest.creationOutcome -cne 'confirmed' -or $Manifest.records.Count -lt 2 -or $Manifest.records.Count -gt 256) {
        throw 'M1_FILE_MANIFEST_SCOPE'
    }
    $keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $accountCount = 0
    foreach ($row in $Manifest.records) {
        $id = [guid]::Empty
        if ($row.entity -cnotin @('account','contact','new_slotrequest','new_role','new_roleassignment','new_testinvite') -or
            -not [guid]::TryParseExact($row.id, 'D', [ref]$id) -or $id -eq [guid]::Empty -or
            -not $keys.Add($row.entity + ':' + $id.ToString('N'))) { throw 'M1_FILE_MANIFEST_SCOPE' }
        if ($row.entity -ceq 'account') {
            $accountCount++
            if ($id.ToString('N') -cne $ExpectedTenant) { throw 'M1_FILE_MANIFEST_SCOPE' }
        }
    }
    if ($accountCount -ne 1) { throw 'M1_FILE_MANIFEST_SCOPE' }
}

function Read-M1SharedDefinitions {
    param([string]$Path, [string[]]$Names)
    # 只載入固定版控檔中的指定函式，不執行另一工作包腳本入口或讀取它的鎖。
    $tokens = $null
    $errors = $null
    $code = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false, $true))
    $tree = [Management.Automation.Language.Parser]::ParseInput($code, [ref]$tokens, [ref]$errors)
    if ($errors.Count -ne 0) { throw 'M1_FILE_SHARED_PARSE' }
    foreach ($name in $Names) {
        $nodes = @($tree.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name}, $false))
        if ($nodes.Count -ne 1) { throw 'M1_FILE_SHARED_FUNCTION' }
        $nodes[0].Extent.Text
    }
}

function Read-M1LogoDefinitions {
    param([string]$Directory)
    # F7 的 ACL 載入器負責跨語法巢狀層級選取三個唯一的既定函式；兩案使用同一份審查邊界。
    $fromF7 = @(Read-M1SharedDefinitions (Join-Path $Directory 'Invoke-F7PublicLogoFile.ps1') @(
        'Assert-F7NoReparse','Assert-F7VmBinding','Get-F7BytesSha','Invoke-F7FixtureFile','Read-F7PublicFixture',
        'Read-F7DeploymentAclFunctions'))
    . ([scriptblock]::Create($fromF7[0]))
    . ([scriptblock]::Create($fromF7[5]))
    $acl = @(Read-F7DeploymentAclFunctions (Join-Path $Directory 'Deploy-GoodShepherd2Test.ps1'))
    if ($acl.Count -ne 3) { throw 'M1_FILE_SHARED_FUNCTION' }
    $fromF7[0..4]
    $acl
}

if ($env:SPEECHMESSAGE_3P_LIVE_WP -cne 'M1') { throw 'M1_FILE_NOT_ENABLED' }
if ($Code -cnotin @('c001','c002') -or $Tenant -cnotmatch '^[a-f0-9]{32}$' -or
    $FileName -cnotmatch '^[a-f0-9]{16}-[a-f0-9]{16}\.png$' -or $Sha -cnotmatch '^[a-f0-9]{64}$' -or
    $FileName.Substring(0,16) -cne $Sha.Substring(0,16)) { throw 'M1_FILE_SCOPE' }

# Windows PowerShell 可由上層以嚴格 UTF-8 載入 ScriptBlock；此時工作目錄固定為方案根。
$directory = if ($PSScriptRoot) { $PSScriptRoot } else { Join-Path (Get-Location).Path 'tools\GoodShepherd2Test' }
$definitions = @(Read-M1LogoDefinitions $directory)
foreach ($definition in $definitions[0..4]) { . ([scriptblock]::Create($definition)) }
$owners = [Collections.Generic.List[IO.FileStream]]::new(4)
$failures = [Collections.Generic.List[Exception]]::new()
$session = $null
$expected = if ($Operation -ceq 'Publish') { 'F7_LOGO_PUBLISHED' } else { 'F7_LOGO_REMOVED' }
try {
    $locks = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'SpeechMessage\locks'
    $legacy = Join-Path $locks 'test-env.lock'
    Assert-F7NoReparse $legacy
    if ([IO.File]::Exists($legacy) -or [IO.Directory]::Exists($legacy)) { throw 'M1_FILE_LEGACY_LOCK' }
    foreach ($resource in @('d365','sql','line')) {
        $lock = Join-Path $locks ('test-env-' + $resource + '.lock')
        Assert-F7NoReparse $lock
        $stream = [IO.FileStream]::new($lock, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $owners.Add($stream)
        if ($stream.Length -lt 1 -or $stream.Length -gt 4096) { throw 'M1_FILE_LOCK_SIZE' }
        $reader = [IO.StreamReader]::new($stream, [Text.UTF8Encoding]::new($false,$true), $false, 4096, $true)
        try { Assert-M1LogoLock $reader.ReadToEnd() }
        finally { $reader.Dispose() }
    }

    $repository = [IO.Path]::GetFullPath((Join-Path $directory '..\..'))
    $manifestPath = Join-Path $repository ('artifacts\test-tenants\' + $Code + '.json')
    Assert-F7NoReparse $manifestPath
    $manifestFile = [IO.File]::Open($manifestPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $owners.Add($manifestFile)
    if ($manifestFile.Length -lt 1 -or $manifestFile.Length -gt 65536) { throw 'M1_FILE_MANIFEST_SIZE' }
    $reader = [IO.StreamReader]::new($manifestFile, [Text.UTF8Encoding]::new($false,$true), $false, 4096, $true)
    try { Assert-M1LogoManifest (ConvertFrom-Json -InputObject ($reader.ReadToEnd())) $Code $Tenant }
    finally { $reader.Dispose() }
    [byte[]]$payload = $null
    if ($Operation -ceq 'Publish') {
        $payload = Read-F7PublicFixture $Source
        if ((Get-F7BytesSha $payload) -cne $Sha) { throw 'M1_FILE_SOURCE_HASH' }
    }
    elseif ($Source -cne '') { throw 'M1_FILE_EXTRA_ARGUMENT' }

    $options = New-PSSessionOption -OpenTimeout 30000 -OperationTimeout 30000 -CancelTimeout 10000 `
        -IdleTimeout 180000 -MaximumRedirection 0 -MaxConnectionRetryCount 0
    $session = New-PSSession -ComputerName '192.168.50.20' -Authentication Negotiate -SessionOption $options -ErrorAction Stop
    $inputData = [pscustomobject]@{ Stage=$Operation; Tenant=$Tenant; Name=$FileName; Hash=$Sha; Data=$payload; Functions=$definitions }
    $result = @(Invoke-Command -Session $session -ErrorAction Stop -ArgumentList $inputData -ScriptBlock {
        param($InputData)
        $ErrorActionPreference = 'Stop'
        Set-StrictMode -Version Latest
        foreach ($definition in $InputData.Functions) { . ([scriptblock]::Create($definition)) }
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $principal = [Security.Principal.WindowsPrincipal]::new($identity)
            $isAdministrator = $identity.IsAuthenticated -and
                $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        }
        finally { $identity.Dispose() }
        $deploymentRoot = 'C:\inetpub\GoodShepherd2Test'
        Assert-F7VmBinding $env:COMPUTERNAME $isAdministrator $deploymentRoot
        Assert-Gs2PrivateDirectoryAcl $deploymentRoot
        $root = Join-Path $deploymentRoot 'public-assets'
        Assert-F7NoReparse $root
        $sid = ([Security.Principal.NTAccount]::new('IIS APPPOOL\GoodShepherd2Test')).Translate([Security.Principal.SecurityIdentifier])
        Assert-Gs2PublicAssetsAcl (Get-Acl -LiteralPath $root) $sid
        Invoke-F7FixtureFile $root $InputData.Stage $InputData.Tenant $InputData.Name $InputData.Hash $InputData.Data
    })
    if ($result.Count -ne 1 -or $result[0] -cne $expected) { throw 'M1_FILE_REMOTE_RESULT' }
}
catch { $failures.Add($_.Exception) }
finally {
    if ($null -ne $session) {
        try { Remove-PSSession -Session $session -ErrorAction Stop }
        catch { $failures.Add($_.Exception) }
    }
    for ($index = $owners.Count - 1; $index -ge 0; $index--) {
        try { $owners[$index].Dispose() }
        catch { $failures.Add($_.Exception) }
    }
}
if ($failures.Count -ne 0) { throw [AggregateException]::new('M1_FILE_OPERATION_NOT_CONFIRMED', $failures.ToArray()) }
if ($Operation -ceq 'Publish') { 'M1_LOGO_PUBLISHED' } else { 'M1_LOGO_REMOVED' }
