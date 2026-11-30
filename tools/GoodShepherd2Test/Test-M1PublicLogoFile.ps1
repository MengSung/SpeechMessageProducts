<#
.SYNOPSIS
檔案整體說明：離線驗證 M1 圖片橋接只接受本輪確認的甲、乙教會。
.DESCRIPTION
目的與定位：檢查 M1 腳本的清冊範圍與共用函式載入，不執行圖片部署或 WinRM。
主要功能與流程：從方案腳本語法樹只載入指定函式。用合成鎖與清冊注入錯範圍或重複列，並用實際 F7 及部署腳本驗證完整橋接所需的定義，包括位於遠端區塊內的私有目錄 ACL 檢查。
使用邊界與維護：沒有可用實機識別、連線、背景程序或暫存檔所有者；所讀的版控函式只活在該次測試作用域。通過不能代替 VM 或手機驗收。
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$tokens = $null
$errors = $null
$directory = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$source = [IO.File]::ReadAllText((Join-Path $directory 'Invoke-M1PublicLogoFile.ps1'), [Text.UTF8Encoding]::new($false, $true))
$ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw 'M1_FILE_PARSE_FAILED' }
foreach ($name in @('Assert-M1LogoLock', 'Assert-M1LogoManifest', 'Read-M1SharedDefinitions', 'Read-M1LogoDefinitions')) {
    $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name }, $true)
    if ($null -eq $node) { throw 'M1_FILE_FUNCTION_MISSING' }
    . ([scriptblock]::Create($node.Extent.Text))
}

function Assert-M1Negative {
    param([scriptblock]$Scenario, [string]$Expected)
    # 固定分類對照，避免測試將未知例外誤判為預期拒絕。
    try { & $Scenario } catch {
        if ($_.Exception.Message -ceq $Expected) { return }
        throw
    }
    throw 'M1_FILE_NEGATIVE_DID_NOT_REJECT'
}

$stamp = '2026-11-30T23:15:00.0000000+08:00'
Assert-M1LogoLock "lane=A wp=M1 start=$stamp"
Assert-M1Negative { Assert-M1LogoLock "lane=B wp=F7 start=$stamp" } 'M1_FILE_LOCK_OWNER'
Assert-M1Negative { Assert-M1LogoLock "lane=A wp=M1 start=$stamp extra=true" } 'M1_FILE_LOCK_OWNER'
Assert-M1Negative { Assert-M1LogoLock 'lane=A wp=M1 start=unknown' } 'M1_FILE_LOCK_OWNER'
$tenant = [guid]::NewGuid()
$scope = [pscustomobject]@{
    version = 2; organization = 'goodshepherd20'; product = 'GoodShepherd2'; code = 'c001'; creationOutcome = 'confirmed'
    records = @([pscustomobject]@{ entity = 'account'; id = $tenant.ToString('D') },
        [pscustomobject]@{ entity = 'new_slotrequest'; id = [guid]::NewGuid().ToString('D') })
}
Assert-M1LogoManifest $scope 'c001' $tenant.ToString('N')
Assert-M1Negative { Assert-M1LogoManifest $scope 'c002' $tenant.ToString('N') } 'M1_FILE_MANIFEST_SCOPE'
Assert-M1Negative { Assert-M1LogoManifest $scope 'c001' ([guid]::NewGuid().ToString('N')) } 'M1_FILE_MANIFEST_SCOPE'
$scope.creationOutcome = 'unknown'
Assert-M1Negative { Assert-M1LogoManifest $scope 'c001' $tenant.ToString('N') } 'M1_FILE_MANIFEST_SCOPE'
$scope.creationOutcome = 'confirmed'
$scope.code = 'c002'
Assert-M1LogoManifest $scope 'c002' $tenant.ToString('N')
$scope.records += $scope.records[1]
Assert-M1Negative { Assert-M1LogoManifest $scope 'c002' $tenant.ToString('N') } 'M1_FILE_MANIFEST_SCOPE'
$scope.records[2] = [pscustomobject]@{ entity = 'account'; id = [guid]::NewGuid().ToString('D') }
Assert-M1Negative { Assert-M1LogoManifest $scope 'c002' $tenant.ToString('N') } 'M1_FILE_MANIFEST_SCOPE'
$scope.organization = 'construction'
Assert-M1Negative { Assert-M1LogoManifest $scope 'c002' $tenant.ToString('N') } 'M1_FILE_MANIFEST_SCOPE'
$shared = @(Read-M1LogoDefinitions $directory)
if ($shared.Count -ne 8 -or $shared[3] -cnotmatch '^function Invoke-F7FixtureFile\s*\{' -or
    $shared[5] -cnotmatch '^function Assert-Gs2PrivateDirectoryAcl\s*\{' -or
    $shared[6] -cnotmatch '^function New-Gs2PublicAssetsAcl\s*\{' -or
    $shared[7] -cnotmatch '^function Assert-Gs2PublicAssetsAcl\s*\{') { throw 'M1_FILE_SHARED_DEFINITIONS' }
Write-Output 'M1_PUBLIC_LOGO_SCOPE_PASS 14'
