<#
.SYNOPSIS
檔案整體說明：F7 c123 合成Logo在固定測試VM的單檔發佈與精確回收。
.DESCRIPTION
目的與定位：只提供方案內F7實機測試的檔案接線；不開公開上傳、不初始化IIS、不連D365或LINE。
主要功能與流程：透過固定 WinRM 位址使用現有 Windows 身分，以單一遠端命令依序驗證 VM 名稱、管理權限、部署所有權標記及既有 ACL，才用本輪 GUID 與內容 SHA 寫入不可覆寫的 PNG。回收只處理本輪確認發布的檔案。
使用邊界與維護：呼叫端擁有三把實機鎖；本檔只借用讀取把手。單次 WinRM 不接受轉址或重連，不載入個別憑證。橋接程序另有三分鐘外層期限。遠端檔案狀態不明時保留證據，禁止自動重送或刪除；本檔於 finally 關閉工作階段，再釋放借用把手。
失敗與驗證：輸出僅固定結果，不回顯秘密、路徑或原始本文；離線暫存案例不等於VM發佈。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Probe','Publish','Remove')][string]$Operation,
    [string]$Tenant = '',
    [string]$FileName = '',
    [string]$Sha = '',
    [string]$Source = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-F7NoReparse {
    # 既有祖先與實體檔都拒絕reparse，避免離開固定根。
    param([string]$Path)
    $candidate = [IO.Path]::GetFullPath($Path)
    while ($null -ne $candidate) {
        try { $attributes = [IO.File]::GetAttributes($candidate) }
        catch [IO.FileNotFoundException] { $attributes = 0 }
        catch [IO.DirectoryNotFoundException] { $attributes = 0 }
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'F7_FILE_REPARSE' }
        $candidate = [IO.Path]::GetDirectoryName($candidate)
    }
}

function Assert-F7VmBinding {
    param([string]$MachineName, [bool]$IsAdministrator, [string]$DeploymentRoot)
    # 所有權標記必須是部署建立的精確位元組；同一把手限制大小且禁止同時改寫。
    if ($MachineName -ine 'D365APP01' -or -not $IsAdministrator) { throw 'F7_FILE_VM_IDENTITY' }
    $marker = Join-Path $DeploymentRoot '.deployment-owner'
    Assert-F7NoReparse $marker
    $expected = [Text.Encoding]::ASCII.GetBytes("GoodShepherd2Test/D365APP01/v1`r`n")
    $reader = [IO.File]::Open($marker, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($reader.Length -ne $expected.Length) { throw 'F7_FILE_VM_OWNER' }
        foreach ($value in $expected) {
            if ($reader.ReadByte() -ne $value) { throw 'F7_FILE_VM_OWNER' }
        }
    }
    finally { $reader.Dispose() }
}

function Get-F7BytesSha {
    # 雜湊只處理已識別的公開合成PNG，不將來源位元組輸出。
    param([byte[]]$Bytes)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($Bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $algorithm.Dispose() }
}

function Invoke-F7FixtureFile {
    # 純檔案流程由固定VM根或離線隔離Temp呼叫；無連線、快取或認證，候選與handle只屬本次。
    param([string]$Root, [string]$Stage, [string]$Tenant, [string]$Name, [string]$Hash, [byte[]]$Bytes)
    if ($Stage -cnotin @('Publish','Remove') -or $Tenant -cnotmatch '^[a-f0-9]{32}$' -or
        $Tenant -ceq '00000000000000000000000000000000' -or $Name -cnotmatch '^[a-f0-9]{16}-[a-f0-9]{16}\.png$' -or
        $Hash -cnotmatch '^[a-f0-9]{64}$' -or $Name.Substring(0,16) -cne $Hash.Substring(0,16) -or
        -not [IO.Path]::IsPathRooted($Root) -or $Root.StartsWith('\\', [StringComparison]::Ordinal)) { throw 'F7_FILE_SCOPE' }
    $rootPath = [IO.Path]::GetFullPath($Root)
    if (-not [IO.Directory]::Exists($rootPath)) { throw 'F7_FILE_ROOT_MISSING' }
    $product = Join-Path $rootPath 'GoodShepherd2'
    $scope = Join-Path $product $Tenant
    $target = Join-Path $scope $Name
    Assert-F7NoReparse $target
    if ($Stage -ceq 'Remove') {
        if ($null -ne $Bytes -or -not [IO.Directory]::Exists($scope) -or -not [IO.File]::Exists($target) -or
            (Get-Item -LiteralPath $target -Force).Length -gt 307200 -or
            (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() -cne $Hash) { throw 'F7_FILE_REMOVE_SCOPE' }
        $contents = @([IO.Directory]::EnumerateFileSystemEntries($scope) | Select-Object -First 2)
        if ($contents.Count -ne 1 -or $contents[0] -cne $target) { throw 'F7_FILE_REMOVE_NEIGHBOR' }
        Assert-F7NoReparse $target
        [IO.File]::Delete($target)
        [IO.Directory]::Delete($scope, $false)
        return 'F7_LOGO_REMOVED'
    }
    if ($null -eq $Bytes -or $Bytes.Length -lt 8 -or $Bytes.Length -gt 307200 -or
        [BitConverter]::ToString($Bytes, 0, 8) -cne '89-50-4E-47-0D-0A-1A-0A' -or
        (Get-F7BytesSha $Bytes) -cne $Hash) { throw 'F7_FILE_PNG' }
    if ([IO.Directory]::Exists($scope) -or [IO.File]::Exists($scope)) { throw 'F7_FILE_SCOPE_EXISTS' }
    $candidate = Join-Path $scope ('.f7-' + [guid]::NewGuid().ToString('N') + '.tmp')
    $ownsCandidate = $false
    $ownsScope = $false
    try {
        [IO.Directory]::CreateDirectory($scope) | Out-Null
        $ownsScope = $true
        Assert-F7NoReparse $candidate
        $stream = [IO.FileStream]::new($candidate, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write,
            [IO.FileShare]::None, 4096, [IO.FileOptions]::WriteThrough)
        $ownsCandidate = $true
        try { $stream.Write($Bytes, 0, $Bytes.Length); $stream.Flush($true) }
        finally { $stream.Dispose() }
        Assert-F7NoReparse $target
        [IO.File]::Move($candidate, $target)
        $ownsCandidate = $false
        $ownsScope = $false
        return 'F7_LOGO_PUBLISHED'
    }
    catch {
        $primary = $_.Exception
        try {
            if ($ownsCandidate) { Assert-F7NoReparse $candidate; [IO.File]::Delete($candidate) }
            if ($ownsScope) { Assert-F7NoReparse $scope; [IO.Directory]::Delete($scope, $false) }
        }
        catch { throw [AggregateException]::new('F7_FILE_CLEANUP_FAILED', [Exception[]]@($primary, $_.Exception)) }
        throw
    }
}

function Hold-F7EnvironmentLocks {
    param([Collections.Generic.List[IO.FileStream]]$Owners)
    # 入口不依賴呼叫端聲稱已持鎖；借入同機B/F7三個有效讀取handle，並保留到PSSession已排空。

    $directory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'SpeechMessage\locks'
    $legacy = Join-Path $directory 'test-env.lock'
    Assert-F7NoReparse $legacy
    if (Test-Path -LiteralPath $legacy) { throw 'F7_FILE_LEGACY_LOCK' }
    foreach ($resource in @('d365','sql','line')) {
        $path = Join-Path $directory ('test-env-' + $resource + '.lock')
        Assert-F7NoReparse $path
        $stream = [IO.FileStream]::new($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $Owners.Add($stream)
        if ($stream.Length -lt 1 -or $stream.Length -gt 4096) { throw 'F7_FILE_LOCK_SIZE' }
        $reader = [IO.StreamReader]::new($stream, [Text.UTF8Encoding]::new($false,$true), $false, 4096, $true)
        try { $body = $reader.ReadToEnd().TrimStart([char]0xFEFF).Trim() }
        finally { $reader.Dispose() }
        $items = @($body -csplit '\s+')
        $start = [DateTimeOffset]::MinValue
        $startValue = @($items | Where-Object { $_.StartsWith('start=', [StringComparison]::Ordinal) })
        if ($items.Count -ne 3 -or $items -cnotcontains 'lane=B' -or $items -cnotcontains 'wp=F7' -or
            $startValue.Count -ne 1 -or -not [DateTimeOffset]::TryParseExact($startValue[0].Substring(6), 'O',
                [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$start)) {
            throw 'F7_FILE_LOCK_OWNER'
        }
    }
}

function Read-F7PublicFixture {
    param([string]$Path)
    # 只借用固定本輪合成輸出，不接受UNC或links；最多300KiB，返回前關閉唯一來源handle。

    if (-not [IO.Path]::IsPathRooted($Path) -or $Path.StartsWith('\\', [StringComparison]::Ordinal)) { throw 'F7_FILE_SOURCE_SCOPE' }
    Assert-F7NoReparse $Path
    $reader = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($reader.Length -lt 8 -or $reader.Length -gt 307200) { throw 'F7_FILE_SOURCE_SIZE' }
        $buffer = [byte[]]::new([int]$reader.Length)
        $used = 0
        while ($used -lt $buffer.Length) {
            $count = $reader.Read($buffer, $used, $buffer.Length - $used)
            if ($count -eq 0) { throw 'F7_FILE_SOURCE_INCOMPLETE' }
            $used += $count
        }
        if ($reader.ReadByte() -ne -1) { throw 'F7_FILE_SOURCE_CHANGED' }
        return ,$buffer
    }
    finally { $reader.Dispose() }
}

function Read-F7DeploymentAclFunctions {
    param([string]$Path)
    # 只移交本站根及公開資料夾的既有權限檢查，不執行整支部署腳本。

    Assert-F7NoReparse $Path
    $codes = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false,$true))
    $tokens = $null
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput($codes, [ref]$tokens, [ref]$errors)
    if ($errors.Count -ne 0) { throw 'F7_FILE_ACL_PARSE' }
    foreach ($functionName in @('Assert-Gs2PrivateDirectoryAcl','New-Gs2PublicAssetsAcl','Assert-Gs2PublicAssetsAcl')) {
        $matches = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq $functionName }, $true))
        if ($matches.Count -ne 1) { throw 'F7_FILE_ACL_FUNCTION' }
        $matches[0].Extent.Text
    }
}

if ($env:SPEECHMESSAGE_3P_LIVE_WP -cne 'F7') { throw 'F7_FILE_NOT_ENABLED' }
$owners = [Collections.Generic.List[IO.FileStream]]::new(3)
$session = $null
$primary = $null
$failure = [Collections.Generic.List[Exception]]::new()
$reply = $null
try {
    Hold-F7EnvironmentLocks $owners
    [byte[]]$payload = $null
    if ($Operation -ceq 'Publish') {
        $payload = Read-F7PublicFixture $Source
        if ($Sha -cnotmatch '^[a-f0-9]{64}$' -or (Get-F7BytesSha $payload) -cne $Sha) { throw 'F7_FILE_SOURCE_HASH' }
    }
    elseif ($Source -cne '' -or ($Operation -ceq 'Probe' -and ($Tenant -cne '' -or $FileName -cne '' -or $Sha -cne ''))) {
        throw 'F7_FILE_EXTRA_ARGUMENT'
    }
    # 5.1 以嚴格 UTF-8 載入時，ScriptBlock 沒有 PSScriptRoot。使用已核對的方案子目錄。

    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptDirectory = Join-Path (Get-Location).Path 'tools\GoodShepherd2Test'
    }
    $definitions = @(
        'function Assert-F7NoReparse {' + ${function:Assert-F7NoReparse}.ToString() + '}'
        'function Assert-F7VmBinding {' + ${function:Assert-F7VmBinding}.ToString() + '}'
        'function Get-F7BytesSha {' + ${function:Get-F7BytesSha}.ToString() + '}'
        'function Invoke-F7FixtureFile {' + ${function:Invoke-F7FixtureFile}.ToString() + '}'
    ) + @(Read-F7DeploymentAclFunctions (Join-Path $scriptDirectory 'Deploy-GoodShepherd2Test.ps1'))
    # 固定現有測試 VM 的 WinRM 路徑，不接受端點覆寫或安全設定降級。
    $options = New-PSSessionOption -OpenTimeout 30000 -OperationTimeout 30000 -CancelTimeout 10000 `
        -IdleTimeout 180000 -MaximumRedirection 0 -MaxConnectionRetryCount 0
    $session = New-PSSession -ComputerName '192.168.50.20' -Authentication Negotiate -SessionOption $options -ErrorAction Stop
    $argsForVm = [pscustomobject]@{ Stage=$Operation; Tenant=$Tenant; Name=$FileName; Hash=$Sha; Data=$payload; Functions=$definitions }
    $result = @(Invoke-Command -Session $session -ErrorAction Stop -ArgumentList $argsForVm -ScriptBlock {
        param($InputData)
        $ErrorActionPreference = 'Stop'
        Set-StrictMode -Version Latest
        foreach ($text in $InputData.Functions) { . ([scriptblock]::Create($text)) }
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
        if ($InputData.Stage -ceq 'Probe') { return 'F7_LOGO_VM_READY' }
        Invoke-F7FixtureFile $root $InputData.Stage $InputData.Tenant $InputData.Name $InputData.Hash $InputData.Data
    })
    $expected = switch -CaseSensitive ($Operation) { 'Probe' { 'F7_LOGO_VM_READY' }; 'Publish' { 'F7_LOGO_PUBLISHED' }; 'Remove' { 'F7_LOGO_REMOVED' } }
    if ($result.Count -ne 1 -or $result[0] -cne $expected) { throw 'F7_FILE_REMOTE_RESULT' }
    $reply = $expected
}
catch { $primary = $_.Exception }
finally {
    if ($null -ne $session) {
        try { Remove-PSSession -Session $session -ErrorAction Stop }
        catch { $failure.Add($_.Exception) }
    }
    for ($index = $owners.Count - 1; $index -ge 0; $index--) {
        try { $owners[$index].Dispose() }
        catch { $failure.Add($_.Exception) }
    }
}
if ($null -ne $primary -or $failure.Count -ne 0) {
    if ($null -ne $primary) { $failure.Insert(0, $primary) }
    throw [AggregateException]::new('F7_FILE_OPERATION_FAILED', $failure.ToArray())
}
Write-Output $reply
