<#
.SYNOPSIS
檔案整體說明：離線驗證好牧人二代測試部署的拒絕邊界。
.DESCRIPTION
目的與定位：本檔屬於線Ｂ的Ｆ２部署工具測試，只使用合成憑證與站台快照，保護乾跑不連線、
憑證精確選取、固定內容路徑、端口獨占、壓縮檔輸入，以及Development JSON與web.config
使用Encrypt=Strict和固定ServerCertificate公鑰釘選的契約，並不代表任何實機結果。
另驗證公開圖片路徑依既有站台順序產生，避免 PowerShell 程序改變部署指紋。
另以公開LIFF映射驗證部署不遺失已核定的三項識別，只白名單複製純值，缺項、錯型別、
未知鍵與app/login不符都拒絕；候選與來源不共用可變物件，不讀User Secrets或LINE。
另以合成CRM帳密驗證只取用精確組織；私有JSON測試覆蓋成對目錄鍵、排程同組織與可維護的
非公開路徑，例行部署保留上一版設定。對已提交快照注入錯誤指標、環境覆寫及不符的檔案讀回，
必須阻止啟動。回復測試證明上一版APPDATA及未受管環境鍵精準保留。所有秘密皆合成。
提交生命週期案例直接執行部署切換與失敗回復片段，讓合成IIS物件在Commit後拒絕再次修改，
涵蓋既有站台回復、未提交首次安裝候選不得落盤、既有集區AutoStart與啟動故障排空；
保護切換及回復都先釋放舊快照、重新核驗目標再啟動，不冒稱設定或原狀已恢復。
另以只接受原生字串的 IIS 邊界替身注入 0x80020005，驗證以 Join-Path 產生的 APPDATA 能原值通過；不存取 IIS。
ACL操作只用無磁碟副作用的替身，F7目錄初始化由替身驗證專用集區邊界；真實ACL另由Test-PublicAssetsDeployment保護。
測試owner在finally釋放全部合成管理器，不把IIS替身當成VM權限驗收。
冷啟動案例直接執行遠端Liveness片段，以28／000後200重現首次要求中斷、服務稍後啟動；
另驗三次硬上限、安全狀態記錄，以及TLS／連線失敗、非200立即拒絕。curl替身逐參數核對嚴格
SNI與憑證設定，只模擬原生程序結果，不連網；LASTEXITCODE及區域佇列由每案finally恢復或釋放。
主要功能與流程：先解析部署腳本，從語法樹載入純驗證函式，再注入同名不同身分、過期、
無私鑰、歧義、越界與端口衝突等案例；每例以接受或固定拒絕結果為決定性斷言。
使用邊界與維護：不執行套用、不啟動產品、不建立遠端連線或存取秘密。測試僅保留呼叫區域
的合成值，無檔案、背景工作或遠端資源需要清理；乾跑以會拋錯的遠端命令替身證明沒有連線。
另以合成保留模式驗證設定檔指紋、跨版本指標回執、原資源不初始化及嚴格就緒拒絕。
腳本與測試必須同時維持可執行語彙為純英文、繁中僅在註解，以及無ＢＯＭ的統一換行。
PSCredential由當案Dispose其SecureString；失敗只輸出型別與位置，不輸出原例外訊息。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$runnerPath = Join-Path $PSScriptRoot 'Deploy-GoodShepherd2Test.ps1'
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($runnerPath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -ne 0) { throw 'Deployment parser failed.' }
foreach ($name in @('Select-Gs2Certificate', 'Assert-Gs2Topology', 'Assert-Gs2ArchiveName', 'Assert-Gs2CrmUrl', 'Get-Gs2CrmEnvironment', 'Set-Gs2CrmEnvironment', 'Test-Gs2CrmEnvironmentSnapshot', 'Get-Gs2PlatformConnectionString', 'New-Gs2DevelopmentSettings')) {
    $definition = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    if ($null -eq $definition) { throw "Missing validator: $name" }
    . ([scriptblock]::Create($definition.Extent.Text))
}

function Assert-Condition {
    # 合成斷言只輸出固定測試名稱，不能將輸入憑證或快照全文帶進失敗訊息。
    param([bool]$Condition)
    if (-not $Condition) { throw 'Assertion failed.' }
}

function Assert-Rejected {
    # 拒絕必須來自被測函式；函式意外接受時，在 catch 區塊以外拋錯避免假陽性。
    param([scriptblock]$Action)
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Assert-Condition $rejected
}

$expectedPlatformSql = 'Server=D365APP01;Database=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict;TrustServerCertificate=False;ServerCertificate=C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer;'

function New-CertificateFixture {
    # 每次建立獨立快照，故障案例不共用可變陣列，也不存取本機憑證存放區。
    param([string]$Id = ('A' * 40))
    [pscustomobject]@{
        Thumbprint = $Id
        DnsNames = @('*.speechmessage.com.tw')
        HasSan = $true
        HasPrivateKey = $true
        ServerAuthentication = $true
        NotBeforeUtc = [datetime]::UtcNow.AddDays(-1)
        NotAfterUtc = [datetime]::UtcNow.AddDays(30)
        Hash = [byte[]]@(1, 2, 3)
    }
}

function New-SiteFixture {
    # 測試資料明列正式身分與顯示名稱，確保同名不能取代固定路徑與集區的所有權檢查。
    param()
    [pscustomobject]@{
        Name = 'GoodShepherd2Test'
        ApplicationCount = 1
        VirtualDirectories = @([pscustomobject]@{
            ApplicationPath = '/'
            Path = '/'
            Pool = 'GoodShepherd2Test'
            PhysicalPath = 'C:\inetpub\GoodShepherd2Test\releases\20261126T000000Z-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
        })
        Bindings = @([pscustomobject]@{
            Protocol = 'https'
            Port = 9443
            Information = '*:9443:gs2-test.speechmessage.com.tw'
            SslFlags = 1
        })
    }
}

function Invoke-LivenessFixture {
    # 直接執行遠端Liveness片段；curl替身只提供合成exit／status並核對完整嚴格參數。
    # 28／000重現實機Connection_Dropped後才啟動成功的首次冷啟動；不等待、不開程序或網路。
    # 每案擁有回應佇列與LASTEXITCODE快照，finally恢復，沒有跨案或背景資源。
    param([object[]]$Responses, [switch]$PreserveConfiguration)
    $assignment = $ast.Find({
        param($node)
        $node -is [Management.Automation.Language.AssignmentStatementAst] -and
        $node.Left.Extent.Text -ceq '$remoteDeployment'
    }, $true)
    $source = $assignment.Right.Extent.Text
    $start = $source.IndexOf('$remotePhase = ''Liveness''', [StringComparison]::Ordinal)
    $end = $source.IndexOf('$recordData.Phase = ''Completed''', $start, [StringComparison]::Ordinal)
    Assert-Condition ($start -ge 0 -and $end -gt $start)
    $definition = $assignment.Right.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -ceq 'Invoke-Gs2StrictLiveness'
    }, $true)
    if ($null -ne $definition) { . ([scriptblock]::Create($definition.Extent.Text)) }
    $queue = [Collections.Generic.Queue[object]]::new()
    foreach ($response in $Responses) { $queue.Enqueue($response) }
    $calls = [Collections.Generic.List[string]]::new()
    function curl.exe {
        $path = if ($PreserveConfiguration -and $calls.Count -gt 0) { 'ready' } else { 'live' }
        $expected = @('--silent','--noproxy','*','--connect-timeout','5','--max-time','20',
            '--resolve','gs2-test.speechmessage.com.tw:9443:127.0.0.1','--output','NUL',
            '--write-out','%{http_code}',('https://gs2-test.speechmessage.com.tw:9443/health/' + $path))
        Assert-Condition (($args -join '|') -ceq ($expected -join '|'))
        Assert-Condition ($queue.Count -gt 0)
        $response = $queue.Dequeue()
        $calls.Add('strict')
        $global:LASTEXITCODE = $response.Exit
        return $response.Status
    }
    $savedExit = Get-Variable -Name LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue
    $recordData = [ordered]@{}
    $failure = $null
    try {
        try { . ([scriptblock]::Create($source.Substring($start, $end - $start))) }
        catch { $failure = $_ }
        return [pscustomobject]@{ Failure=$failure; Calls=$calls.Count; Record=$recordData }
    }
    finally {
        if ($null -eq $savedExit) { Remove-Variable -Name LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue }
        else { $global:LASTEXITCODE = $savedExit.Value }
    }
}

$cases = [ordered]@{
    Liveness_ColdStartTimeoutThenHealthy_RequiresStrict200 = {
        $result = Invoke-LivenessFixture @(@{Exit=28;Status='000'}, @{Exit=0;Status='200'})
        if ($null -ne $result.Failure) {
            Assert-Condition ($result.Failure.Exception.Message -ceq 'GS2_STRICT_LIVENESS_FAILED')
            Write-Output 'Observed:GS2_STRICT_LIVENESS_FAILED'
        }
        Assert-Condition ($null -eq $result.Failure -and $result.Calls -eq 2)
        Assert-Condition ($result.Record.LivenessAttempts -eq 2 -and $result.Record.LivenessExitCode -eq 0 -and $result.Record.LivenessHttpStatus -ceq '200')
    }
    PreserveConfiguration_RequiresReadinessAndDoesNotMaskFailure = {
        $success = Invoke-LivenessFixture @(@{Exit=0;Status='200'}, @{Exit=0;Status='200'}) -PreserveConfiguration
        Assert-Condition ($null -eq $success.Failure -and $success.Calls -eq 2)
        Assert-Condition ($success.Record.LivenessHttpStatus -ceq '200' -and $success.Record.ReadinessHttpStatus -ceq '200')
        $unready = Invoke-LivenessFixture @(@{Exit=0;Status='200'}, @{Exit=0;Status='503'}) -PreserveConfiguration
        Assert-Condition ($unready.Failure.Exception.Message -ceq 'GS2_STRICT_READINESS_FAILED' -and $unready.Calls -eq 2)
        Assert-Condition ($unready.Record.ReadinessHttpStatus -ceq '503')
    }
    Liveness_ThreeTimeouts_StopAndPreserveSafeEvidence = {
        $result = Invoke-LivenessFixture @(@{Exit=28;Status='000'}, @{Exit=28;Status='000'}, @{Exit=28;Status='000'})
        Assert-Condition ($null -ne $result.Failure -and $result.Failure.Exception.Message -ceq 'GS2_STRICT_LIVENESS_FAILED' -and $result.Calls -eq 3)
        Assert-Condition ($result.Record.LivenessAttempts -eq 3 -and $result.Record.LivenessExitCode -eq 28 -and $result.Record.LivenessHttpStatus -ceq '000')
    }
    Liveness_TlsAndHttpFailures_AreNeverRetried = {
        foreach ($response in @(@{Exit=60;Status='000'}, @{Exit=7;Status='000'}, @{Exit=0;Status='503'}, @{Exit=28;Status='200'})) {
            $result = Invoke-LivenessFixture @($response)
            Assert-Condition ($null -ne $result.Failure -and $result.Failure.Exception.Message -ceq 'GS2_STRICT_LIVENESS_FAILED' -and $result.Calls -eq 1)
            Assert-Condition ($result.Record.LivenessAttempts -eq 1 -and $result.Record.LivenessExitCode -eq $response.Exit -and $result.Record.LivenessHttpStatus -ceq $response.Status)
        }
    }
    IisActivation_ReopensCommittedConfigurationBeforeChangingAutoStart = {
        $assignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        $source = $assignment.Right.Extent.Text
        $start = $source.IndexOf('$manager.CommitChanges()' + "`r`n" + '        $committed = $true',
            [StringComparison]::Ordinal)
        $end = $source.IndexOf('$remotePhase = ''Liveness''', $start, [StringComparison]::Ordinal)
        Assert-Condition ($start -ge 0 -and $end -gt $start)
        $release = 'C:\inetpub\GoodShepherd2Test\releases\20261126T000000Z-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
        $owners = [Collections.Generic.List[object]]::new()
        $savedAuto = @{ Pool=$false; Site=$false }
        $ownedEnvironmentKeys = @('APPDATA', 'CrmConnection__Username', 'CrmConnection__Password', 'Channels__OrganizationId',
            'LineChannels__TokenKey', 'Scheduling__OrganizationId')
        $PreserveConfiguration = $false
        $settingsFingerprint = 'same'
        $observedFingerprint = 'same'
        $previous = @{ Certificate = [Convert]::ToBase64String([byte[]](42)); Store = 'My' }
        $privatePaths = [pscustomobject]@{ AppData='synthetic-profile' }
        $profileWrites = [Collections.Generic.List[object]]::new()
        $poolAccount = [pscustomobject]@{ Value='IIS APPPOOL\GoodShepherd2Test' }
        $poolAccount | Add-Member ScriptMethod Translate { param($Type) [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545') }
        $configuration = @(@{ name='APPDATA'; value=$privatePaths.AppData })
        $candidateEnvironment = @{ APPDATA=$privatePaths.AppData }
        $candidateSecretsJson = '{"fixture":"expected"}'
        $persistedJson = $candidateSecretsJson
        function Initialize-Gs2PrivateProfile {
            param($Paths,$PoolSid,$Json)
            Assert-Condition ($Paths -eq $privatePaths)
            $profileWrites.Add($Paths)
        }
        function Get-Gs2ReleaseConfigurationFingerprint { param($Path) return $observedFingerprint }
        function Read-Gs2PrivateProfile { param($Paths,$PoolSid) return $persistedJson }
        function Assert-Gs2EnvironmentSources { param($Manager,$Pool) Assert-Condition (-not $Manager.Disposed) }
        function New-ActivationManagerFixture {
            # Commit後的組態只能讀；替身重現實機第二輪的失效快照，不建立站台或檔案。
            $poolFixture = [pscustomobject]@{ Committed=$false; AutoValue=$savedAuto.Pool; State='Stopped'; WorkerProcesses=@() }
            $poolFixture | Add-Member ScriptProperty AutoStart { $this.AutoValue } {
                param($value)
                if ($this.Committed) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                $this.AutoValue = $value
            }
            $poolFixture | Add-Member ScriptMethod Start { $this.State='Started' }
            $poolFixture | Add-Member NoteProperty DeploymentEnvironment $configuration
            $poolFixture | Add-Member ScriptMethod GetCollection {
                param($name)
                if ($name -cne 'environmentVariables') { throw 'UNEXPECTED_COLLECTION' }
                return $this.DeploymentEnvironment
            }
            $siteFixture = [pscustomobject]@{
                Committed=$false; AutoValue=$savedAuto.Site; State='Stopped'
                Bindings=@(@{ CertificateHash=[byte[]](42); CertificateStoreName='My' })
                Applications=@{ '/'=@{ VirtualDirectories=@{ '/'=@{ PhysicalPath=$release } } } }
            }
            $siteFixture | Add-Member ScriptProperty ServerAutoStart { $this.AutoValue } {
                param($value)
                if ($this.Committed) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                $this.AutoValue = $value
            }
            $siteFixture | Add-Member ScriptMethod Start { $this.State='Started' }
            $fixture = [pscustomobject]@{
                ApplicationPools=@{ GoodShepherd2Test=$poolFixture }
                Sites=@{ GoodShepherd2Test=$siteFixture }
                Disposed=$false
            }
            $fixture | Add-Member ScriptMethod CommitChanges {
                $savedAuto.Pool=$this.ApplicationPools.GoodShepherd2Test.AutoValue
                $savedAuto.Site=$this.Sites.GoodShepherd2Test.AutoValue
                $this.ApplicationPools.GoodShepherd2Test.Committed=$true
                $this.Sites.GoodShepherd2Test.Committed=$true
            }
            $fixture | Add-Member ScriptMethod Dispose { $this.Disposed=$true }
            $owners.Add($fixture)
            return $fixture
        }
        function New-Object {
            param([string]$TypeName)
            if ($TypeName -cne 'Microsoft.Web.Administration.ServerManager') { throw 'UNEXPECTED_FACTORY' }
            New-ActivationManagerFixture
        }
        function Get-Gs2Topology { param($Manager) Assert-Condition (-not $Manager.Disposed) }
        function Get-Acl {
            param($LiteralPath)
            $aclFixture = [pscustomobject]@{}
            $aclFixture | Add-Member ScriptMethod AddAccessRule { param($Rule) }
            return $aclFixture
        }
        $publicAssetsInitialized = $false
        function Initialize-Gs2PublicAssetsDirectory {
            param($PoolAccount)
            Assert-Condition ($PoolAccount.Value -ieq 'IIS APPPOOL\GoodShepherd2Test')
            Set-Variable -Name publicAssetsInitialized -Value $true -Scope 1
        }
        function Set-Acl { param($LiteralPath, $AclObject) }
        function Test-Path { param($LiteralPath) return $false }
        function New-Gs2PrivateDirectory { param($Path) }
        $manager = New-ActivationManagerFixture
        $pool = $manager.ApplicationPools['GoodShepherd2Test']
        $site = $manager.Sites['GoodShepherd2Test']
        try {
            . ([scriptblock]::Create($source.Substring($start, $end - $start)))
            Assert-Condition $publicAssetsInitialized
            Assert-Condition ($pool.State -ceq 'Started' -and $site.State -ceq 'Started')
            Assert-Condition ($pool.AutoStart -and $site.ServerAutoStart)
            Assert-Condition ($owners.Count -gt 1 -and $owners[0].Disposed)

            # 直接重跑真正啟用片段；錯誤指標、殘留覆寫與讀回不符，各自必須阻止AutoStart與執行期啟動。
            foreach ($fault in @('Pointer', 'Override', 'Readback')) {
                $savedAuto.Pool = $false
                $savedAuto.Site = $false
                $candidateEnvironment = @{ APPDATA=$privatePaths.AppData }
                $candidateSecretsJson = '{"fixture":"expected"}'
                $persistedJson = $candidateSecretsJson
                $configuration = @(@{ name='APPDATA'; value=$privatePaths.AppData })
                switch ($fault) {
                    'Pointer' { $configuration[0].value = 'wrong-profile' }
                    'Override' { $configuration += @{ name='LineChannels__TokenKey'; value='synthetic-legacy' } }
                    'Readback' { $persistedJson = '{"fixture":"different"}' }
                }
                $manager = New-ActivationManagerFixture
                $pool = $manager.ApplicationPools['GoodShepherd2Test']
                $site = $manager.Sites['GoodShepherd2Test']
                $failure = $null
                try { . ([scriptblock]::Create($source.Substring($start, $end - $start))) }
                catch { $failure = $_.Exception.Message }
                Assert-Condition ($failure -ceq 'GS2_TEST_POOL_ENVIRONMENT_NOT_PERSISTED')
                Assert-Condition (-not $savedAuto.Pool -and -not $savedAuto.Site)
                Assert-Condition ($pool.State -ceq 'Stopped' -and $site.State -ceq 'Stopped')
                $candidateEnvironment.Clear()
            }

            # 既有設定模式必須跳過新 profile 與公共根初始化，公開設定漂移不可啟動新候選。
            $PreserveConfiguration = $true
            $writesBefore = $profileWrites.Count
            foreach ($fingerprint in @('same','drift')) {
                $savedAuto.Pool = $false
                $savedAuto.Site = $false
                $publicAssetsInitialized = $false
                $candidateEnvironment = @{ APPDATA=$privatePaths.AppData }
                $candidateSecretsJson = '{"fixture":"expected"}'
                $persistedJson = $candidateSecretsJson
                $configuration = @(@{ name='APPDATA'; value=$privatePaths.AppData })
                $observedFingerprint = $fingerprint
                $manager = New-ActivationManagerFixture
                $pool = $manager.ApplicationPools['GoodShepherd2Test']
                $site = $manager.Sites['GoodShepherd2Test']
                $activation = [scriptblock]::Create($source.Substring($start, $end - $start))
                if ($fingerprint -ceq 'same') {
                    . $activation
                    Assert-Condition ($pool.State -ceq 'Started' -and $site.State -ceq 'Started')
                } else {
                    $failure = $null
                    try { . $activation } catch { $failure = $_.Exception.Message }
                    Assert-Condition ($failure -ceq 'GS2_PRESERVED_PUBLISHED_CONFIGURATION_MISMATCH')
                    Assert-Condition ($pool.State -ceq 'Stopped' -and $site.State -ceq 'Stopped')
                }
                Assert-Condition ($profileWrites.Count -eq $writesBefore -and -not $publicAssetsInitialized)
            }
        }
        finally {
            foreach ($owner in $owners) { $owner.Dispose() }
        }
    }
    Rollback_RestoresPreviousStartedStateFromFreshManager = {
        # 直接執行部署腳本的真實失敗catch；只有IIS管理器邊界以合成owner替代。
        $remoteAssignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        Assert-Condition ($null -ne $remoteAssignment)
        $rollbackCatch = $remoteAssignment.Right.Find({
            param($node)
            $node -is [Management.Automation.Language.CatchClauseAst] -and
            $node.Body.Extent.Text.Contains('$failureType') -and
            $node.Body.Extent.Text.Contains('GS2_REMOTE_FAILED')
        }, $true)
        Assert-Condition ($null -ne $rollbackCatch)
        $rollbackScenario = [scriptblock]::Create(
            "try { throw [System.InvalidOperationException]::new('Synthetic liveness failure.') }`r`n" +
            $rollbackCatch.Extent.Text)
        foreach ($variant in @('strict', 'pool-fail', 'cx033', 'cx033-drift', 'cx033-unready', 'g54', 'g54-drift', 'g54-unready')) {
        $failPoolStart = $variant -ceq 'pool-fail'
        $ApplyCx033TrialValues = $variant -clike 'cx033*'
        $ApplyG54ReadySources = $variant -clike 'g54*'
        $script:rollbackFixtureState = @{
            SitePath='C:\inetpub\GoodShepherd2Test\releases\20261127T000000Z-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
            SiteState='Started'; PoolState='Started'; Managers=[Collections.Generic.List[object]]::new()
            Events=[Collections.Generic.List[string]]::new()
            CommittedManagers=[Collections.Generic.List[int]]::new()
            CertificateHash=[byte[]]@(1,2,3); CertificateStoreName='My'
            SiteAutoStart=$true; PoolAutoStart=$true
            FailPoolStart=$failPoolStart
            Environment=[Collections.ArrayList]::new()
        }
        $iis = $script:rollbackFixtureState
        $events = $iis.Events
        Add-Member -InputObject $iis.Environment -MemberType ScriptMethod -Name CreateElement -Value { param($Kind) return @{} }
        $iis.Environment.Add(@{ name='APPDATA'; value='candidate-profile' }) | Out-Null
        $iis.Environment.Add(@{ name='Unrelated'; value='retain' }) | Out-Null
        function New-RollbackManagerFixture {
            $managerNumber = $script:rollbackFixtureState.Managers.Count + 1
            $virtualDirectory = [pscustomobject]@{}
            $virtualDirectory | Add-Member ScriptProperty PhysicalPath { $script:rollbackFixtureState.SitePath } { param($value) $script:rollbackFixtureState.SitePath=$value }
            $binding = [pscustomobject]@{ ManagerNumber=$managerNumber }
            $binding | Add-Member ScriptProperty CertificateHash { [byte[]]$script:rollbackFixtureState.CertificateHash } { param($value) if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }; $script:rollbackFixtureState.CertificateHash=[byte[]]$value }
            $binding | Add-Member ScriptProperty CertificateStoreName { $script:rollbackFixtureState.CertificateStoreName } { param($value) if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }; $script:rollbackFixtureState.CertificateStoreName=$value }
            $site = [pscustomobject]@{
                Id=501; ManagerNumber=$managerNumber
                Applications=@{ '/'=@{ VirtualDirectories=@{ '/'=$virtualDirectory } } }
                Bindings=@($binding)
            }
            $site | Add-Member ScriptProperty ServerAutoStart { [bool]$script:rollbackFixtureState.SiteAutoStart } { param($value) if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }; $script:rollbackFixtureState.SiteAutoStart=[bool]$value }
            $site | Add-Member ScriptProperty State {
                if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                $script:rollbackFixtureState.SiteState
            } { param($value) $script:rollbackFixtureState.SiteState=$value }
            $site | Add-Member ScriptMethod Stop { $script:rollbackFixtureState.SiteState='Stopped'; $script:rollbackFixtureState.Events.Add('site.stop') }
            $site | Add-Member ScriptMethod Start {
                if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                $script:rollbackFixtureState.SiteState='Started'; $script:rollbackFixtureState.Events.Add('site.start')
            }
            $pool = [pscustomobject]@{ ManagerNumber=$managerNumber; WorkerProcesses=@() }
            $pool | Add-Member ScriptMethod GetCollection {
                param($Name)
                if ($Name -cne 'environmentVariables') { throw 'UNEXPECTED_COLLECTION' }
                return ,$script:rollbackFixtureState.Environment
            }
            $pool | Add-Member ScriptProperty AutoStart { [bool]$script:rollbackFixtureState.PoolAutoStart } { param($value) if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }; $script:rollbackFixtureState.PoolAutoStart=[bool]$value }
            $pool | Add-Member ScriptProperty State {
                if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                $script:rollbackFixtureState.PoolState
            } { param($value) $script:rollbackFixtureState.PoolState=$value }
            $pool | Add-Member ScriptMethod Stop { $script:rollbackFixtureState.PoolState='Stopped'; $script:rollbackFixtureState.Events.Add('pool.stop') }
            $pool | Add-Member ScriptMethod Start {
                if ($script:rollbackFixtureState.CommittedManagers.Contains($this.ManagerNumber)) { throw 'COMMITTED_CONFIGURATION_IS_READ_ONLY' }
                if ($script:rollbackFixtureState.FailPoolStart -and $this.ManagerNumber -eq 3) { throw 'SYNTHETIC_POOL_START_FAILURE' }
                $script:rollbackFixtureState.PoolState='Started'; $script:rollbackFixtureState.Events.Add(('pool.start.manager-' + $this.ManagerNumber))
            }
            $manager = [pscustomobject]@{
                Id=$managerNumber; Disposed=$false
                Sites=@{ GoodShepherd2Test=$site }; ApplicationPools=@{ GoodShepherd2Test=$pool }
            }
            $manager | Add-Member ScriptMethod CommitChanges {
                $script:rollbackFixtureState.CommittedManagers.Add($this.Id)
                $script:rollbackFixtureState.Events.Add(('commit.manager-' + $this.Id))
            }
            $manager | Add-Member ScriptMethod Dispose { $this.Disposed=$true; $script:rollbackFixtureState.Events.Add(('dispose.manager-' + $this.Id)) }
            $script:rollbackFixtureState.Managers.Add($manager)
            return $manager
        }
        function New-Object {
            param([string]$TypeName)
            if ($TypeName -cne 'Microsoft.Web.Administration.ServerManager') { throw 'UNEXPECTED_MANAGER_TYPE' }
            New-RollbackManagerFixture
        }
        function Get-Gs2Topology { param($Manager) if ($Manager.Disposed) { throw 'DISPOSED_MANAGER_USED' } }
        function Wait-Gs2PoolStopped { if ($script:rollbackFixtureState.PoolState -cne 'Stopped') { throw 'POOL_NOT_DRAINED' } }

        $manager = New-RollbackManagerFixture
        $site = $manager.Sites['GoodShepherd2Test']
        $pool = $manager.ApplicationPools['GoodShepherd2Test']
        $changed = $true
        $committed = $true
        $release = $iis.SitePath
        $previousCrmEnvironment = @{ APPDATA='previous-profile' }
        $ownedEnvironmentKeys = @('APPDATA','CrmConnection__Username','CrmConnection__Password','Channels__OrganizationId',
            'LineChannels__TokenKey','Scheduling__OrganizationId')
        $previousPath = 'C:\inetpub\GoodShepherd2Test\releases\20261126T000000Z-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
        $previous = [ordered]@{
            SiteExists=$true; PoolExists=$true; SiteStarted=$true; PoolStarted=$true
            PhysicalPath=$previousPath; Certificate=[Convert]::ToBase64String([byte[]]@(4,5,6)); Store='My'
            SiteAutoStart=$true; PoolAutoStart=$true; SiteId=501
        }
        $hasRecord = $false
        $recordData = [ordered]@{ RunId='fixture'; Phase='Liveness'; Result='Pending'; Rollback='Failed' }
        $remotePhase = 'Liveness'
        $id = '20261127T000000Z-cccccccccccccccccccccccccccccccc'
        $remoteFailure = ''
        $originalSettingsFingerprint = 'before'
        function Get-Gs2ReleaseConfigurationFingerprint {
            param($Path)
            Assert-Condition ($Path -ceq $previousPath)
            if ($variant -in @('cx033-drift', 'g54-drift')) { return 'wrong' }
            return 'before'
        }
        function Invoke-Gs2StrictLiveness {
            param($Record, [switch]$Readiness)
            if ($Readiness) {
                $events.Add('rollback.ready')
                if ($variant -in @('cx033-unready', 'g54-unready')) { throw 'SYNTHETIC_PREVIOUS_RELEASE_UNREADY' }
            }
            else { $events.Add('rollback.live') }
        }
        $expectedRollback = if ($failPoolStart -or $variant -in @('cx033-drift', 'cx033-unready', 'g54-drift', 'g54-unready')) {
            'PreviousConfigurationRestoredActivationIncomplete'
        }
        else { 'PreviousStateRestored' }
        try { & $rollbackScenario }
        catch { $remoteFailure = $_.Exception.Message }
        try {
            Assert-Condition ($remoteFailure -match ('rollback=' + $expectedRollback))
            Assert-Condition ($iis.SitePath -ceq $previousPath)
            Assert-Condition (($iis.Environment | Where-Object name -CEQ 'APPDATA').value -ceq 'previous-profile')
            Assert-Condition (($iis.Environment | Where-Object name -CEQ 'Unrelated').value -ceq 'retain')
            if ($failPoolStart) {
                Assert-Condition ($iis.SiteState -ceq 'Stopped' -and $iis.PoolState -ceq 'Stopped')
            }
            else { Assert-Condition ($iis.SiteState -ceq 'Started' -and $iis.PoolState -ceq 'Started') }
            Assert-Condition ($iis.Managers.Count -eq 3)
            Assert-Condition ($iis.Managers[0].Disposed -and $iis.Managers[1].Disposed -and -not $iis.Managers[2].Disposed)
            Assert-Condition ([Convert]::ToBase64String([byte[]]$iis.CertificateHash) -ceq $previous.Certificate -and $iis.CertificateStoreName -ceq $previous.Store)
            Assert-Condition ($iis.SiteAutoStart -eq $previous.SiteAutoStart -and $iis.PoolAutoStart -eq $previous.PoolAutoStart)
            if (-not $failPoolStart) { Assert-Condition ($events.Contains('pool.start.manager-3') -and $events.Contains('site.start')) }
            Assert-Condition ($events.IndexOf('commit.manager-2') -lt $events.IndexOf('dispose.manager-2'))
            $expectedProbes = $variant -in @('cx033', 'cx033-unready', 'g54', 'g54-unready')
            Assert-Condition ($events.Contains('rollback.live') -eq $expectedProbes -and
                $events.Contains('rollback.ready') -eq $expectedProbes)
        }
        finally {
            try { foreach ($owner in $iis.Managers) { $owner.Dispose() } }
            finally { $script:rollbackFixtureState=$null }
        }
        }
    }
    Rollback_UncommittedFirstInstallDoesNotCommitCandidate = {
        # 第一次安裝的站台／集區候選只存在失敗管理器；重開後應看不到它們且不得Commit。
        $remoteAssignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        Assert-Condition ($null -ne $remoteAssignment)
        $rollbackCatch = $remoteAssignment.Right.Find({
            param($node)
            $node -is [Management.Automation.Language.CatchClauseAst] -and
            $node.Body.Extent.Text.Contains('$failureType') -and
            $node.Body.Extent.Text.Contains('GS2_REMOTE_FAILED')
        }, $true)
        Assert-Condition ($null -ne $rollbackCatch)
        $rollbackScenario = [scriptblock]::Create(
            "try { throw [System.InvalidOperationException]::new('Synthetic pre-commit failure.') }`r`n" +
            $rollbackCatch.Extent.Text)
        $script:uncommittedRollbackState = @{
            Managers=[Collections.Generic.List[object]]::new()
            Events=[Collections.Generic.List[string]]::new()
        }
        function New-UncommittedRollbackManager {
            $number=$script:uncommittedRollbackState.Managers.Count+1
            $sites=@{}; $pools=@{}
            if($number -eq 1){
                $sites['GoodShepherd2Test']=[pscustomobject]@{ Candidate=$true }
                $pools['GoodShepherd2Test']=[pscustomobject]@{ Candidate=$true }
            }
            $manager=[pscustomobject]@{ Id=$number; Disposed=$false; Sites=$sites; ApplicationPools=$pools }
            $manager | Add-Member ScriptMethod CommitChanges { $script:uncommittedRollbackState.Events.Add(('commit.manager-'+$this.Id)) }
            $manager | Add-Member ScriptMethod Dispose { $this.Disposed=$true; $script:uncommittedRollbackState.Events.Add(('dispose.manager-'+$this.Id)) }
            $script:uncommittedRollbackState.Managers.Add($manager)
            return $manager
        }
        function New-Object { param([string]$TypeName) if($TypeName -cne 'Microsoft.Web.Administration.ServerManager'){throw 'UNEXPECTED_MANAGER_TYPE'}; New-UncommittedRollbackManager }
        function Get-Gs2Topology { param($Manager) if($Manager.Disposed){throw 'DISPOSED_MANAGER_USED'} }
        function Wait-Gs2PoolStopped { $script:uncommittedRollbackState.Events.Add('pool.drain.confirmed') }
        $manager=New-UncommittedRollbackManager
        $changed=$true; $committed=$false; $release='C:\inetpub\GoodShepherd2Test\releases\synthetic-release'
        $previous=[ordered]@{ SiteExists=$false; PoolExists=$false; SiteStarted=$false; PoolStarted=$false; PhysicalPath=''; Certificate=''; Store='My'; SiteAutoStart=$false; PoolAutoStart=$false; SiteId=0 }
        $previousCrmEnvironment=$null; $hasRecord=$false
        $recordData=[ordered]@{ RunId='fixture'; Phase='Switch'; Result='Pending'; Rollback='Failed' }
        $remotePhase='Switch'; $id='20261127T000000Z-dddddddddddddddddddddddddddddd'; $failureType=''; $failureLine=0
        $remoteFailure=''
        $ApplyCx033TrialValues = $false
        $ApplyG54ReadySources = $false
        try { & $rollbackScenario } catch { $remoteFailure=$_.Exception.Message }
        try {
            Assert-Condition ($remoteFailure -match 'rollback=NoChangeCommitted')
            Assert-Condition ($recordData.Rollback -ceq 'NoChangeCommitted')
            Assert-Condition ($script:uncommittedRollbackState.Managers.Count -eq 2)
            Assert-Condition ($script:uncommittedRollbackState.Managers[0].Disposed -and -not $script:uncommittedRollbackState.Managers[1].Disposed)
            Assert-Condition ($script:uncommittedRollbackState.Events -notcontains 'commit.manager-2')
        }
        finally {
            try { foreach($owner in $script:uncommittedRollbackState.Managers){$owner.Dispose()} }
            finally { $script:uncommittedRollbackState=$null }
        }
    }
    Rollback_UncommittedFirstInstallRestoresExistingPoolWithoutCommit = {
        # 站台未存在但專用集區原已存在時，只還原被停止的集區，不提交新站台候選或改變AutoStart。
        $remoteAssignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        Assert-Condition ($null -ne $remoteAssignment)
        $rollbackCatch = $remoteAssignment.Right.Find({
            param($node)
            $node -is [Management.Automation.Language.CatchClauseAst] -and
            $node.Body.Extent.Text.Contains('$failureType') -and
            $node.Body.Extent.Text.Contains('GS2_REMOTE_FAILED')
        }, $true)
        Assert-Condition ($null -ne $rollbackCatch)
        $rollbackScenario = [scriptblock]::Create(
            "try { throw [System.InvalidOperationException]::new('Synthetic pre-commit pool failure.') }`r`n" +
            $rollbackCatch.Extent.Text)
        $script:uncommittedPoolRollbackState=@{
            PoolState='Stopped'; PoolAutoStart=$true; Managers=[Collections.Generic.List[object]]::new()
            Events=[Collections.Generic.List[string]]::new()
        }
        function New-UncommittedPoolRollbackManager {
            $number=$script:uncommittedPoolRollbackState.Managers.Count+1
            $pool=[pscustomobject]@{ ManagerNumber=$number; WorkerProcesses=@() }
            $pool | Add-Member ScriptProperty AutoStart { [bool]$script:uncommittedPoolRollbackState.PoolAutoStart } { param($value) $script:uncommittedPoolRollbackState.PoolAutoStart=[bool]$value }
            $pool | Add-Member ScriptProperty State { $script:uncommittedPoolRollbackState.PoolState } { param($value) $script:uncommittedPoolRollbackState.PoolState=$value }
            $pool | Add-Member ScriptMethod Stop { $script:uncommittedPoolRollbackState.PoolState='Stopped'; $script:uncommittedPoolRollbackState.Events.Add('pool.stop') }
            $pool | Add-Member ScriptMethod Start { $script:uncommittedPoolRollbackState.PoolState='Started'; $script:uncommittedPoolRollbackState.Events.Add(('pool.start.manager-'+$this.ManagerNumber)) }
            $pool | Add-Member ScriptMethod GetCollection { param($name) @() }
            $sites=@{}
            if($number -eq 1){$sites['GoodShepherd2Test']=[pscustomobject]@{Candidate=$true}}
            $manager=[pscustomobject]@{Id=$number;Disposed=$false;Sites=$sites;ApplicationPools=@{GoodShepherd2Test=$pool}}
            $manager | Add-Member ScriptMethod CommitChanges { $script:uncommittedPoolRollbackState.Events.Add(('commit.manager-'+$this.Id)) }
            $manager | Add-Member ScriptMethod Dispose { $this.Disposed=$true; $script:uncommittedPoolRollbackState.Events.Add(('dispose.manager-'+$this.Id)) }
            $script:uncommittedPoolRollbackState.Managers.Add($manager)
            return $manager
        }
        function New-Object { param([string]$TypeName) if($TypeName -cne 'Microsoft.Web.Administration.ServerManager'){throw 'UNEXPECTED_MANAGER_TYPE'}; New-UncommittedPoolRollbackManager }
        function Get-Gs2Topology { param($Manager) if($Manager.Disposed){throw 'DISPOSED_MANAGER_USED'} }
        function Wait-Gs2PoolStopped { if($script:uncommittedPoolRollbackState.PoolState -cne 'Stopped'){throw 'POOL_NOT_DRAINED'} }
        $manager=New-UncommittedPoolRollbackManager
        $pool=$manager.ApplicationPools['GoodShepherd2Test']
        $changed=$true; $committed=$false; $release='C:\inetpub\GoodShepherd2Test\releases\synthetic-release'
        $previous=[ordered]@{SiteExists=$false;PoolExists=$true;SiteStarted=$false;PoolStarted=$true;PhysicalPath='';Certificate='';Store='My';SiteAutoStart=$false;PoolAutoStart=$true;SiteId=0}
        $previousCrmEnvironment=@{}; $hasRecord=$false
        $ownedEnvironmentKeys=@('CrmConnection__Username', 'CrmConnection__Password')
        $recordData=[ordered]@{RunId='fixture';Phase='BeforeSwitch';Result='Pending';Rollback='Failed'}
        $remotePhase='BeforeSwitch'; $id='20261127T000000Z-ffffffffffffffffffffffffffffffff'; $failureType=''; $failureLine=0
        $remoteFailure=''
        $ApplyCx033TrialValues = $false
        $ApplyG54ReadySources = $false
        try { & $rollbackScenario } catch { $remoteFailure=$_.Exception.Message }
        try {
            Assert-Condition ($remoteFailure -match 'rollback=PreviousStateRestored')
            Assert-Condition ($recordData.Rollback -ceq 'PreviousStateRestored')
            Assert-Condition ($script:uncommittedPoolRollbackState.PoolState -ceq 'Started' -and $script:uncommittedPoolRollbackState.PoolAutoStart)
            Assert-Condition ($script:uncommittedPoolRollbackState.Managers.Count -eq 2)
            Assert-Condition ($script:uncommittedPoolRollbackState.Managers[0].Disposed -and -not $script:uncommittedPoolRollbackState.Managers[1].Disposed)
            Assert-Condition ($script:uncommittedPoolRollbackState.Events -notcontains 'commit.manager-2')
        }
        finally {
            try { foreach($owner in $script:uncommittedPoolRollbackState.Managers){$owner.Dispose()} }
            finally { $script:uncommittedPoolRollbackState=$null }
        }
    }
    Rollback_NewSitePreservesExistingPoolAutoStart = {
        # 首次安裝已Commit但失敗時，保留停止的新站台並還原先存集區的AutoStart與執行狀態。
        $remoteAssignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        Assert-Condition ($null -ne $remoteAssignment)
        $rollbackCatch = $remoteAssignment.Right.Find({
            param($node)
            $node -is [Management.Automation.Language.CatchClauseAst] -and
            $node.Body.Extent.Text.Contains('$failureType') -and
            $node.Body.Extent.Text.Contains('GS2_REMOTE_FAILED')
        }, $true)
        Assert-Condition ($null -ne $rollbackCatch)
        $rollbackScenario = [scriptblock]::Create(
            "try { throw [System.InvalidOperationException]::new('Synthetic post-commit failure.') }`r`n" +
            $rollbackCatch.Extent.Text)
        $script:newSiteRollbackState=@{
            SitePath='C:\inetpub\GoodShepherd2Test\releases\synthetic-release'; SiteState='Started'; PoolState='Started'
            SiteAutoStart=$false; PoolAutoStart=$false; Managers=[Collections.Generic.List[object]]::new()
            Events=[Collections.Generic.List[string]]::new()
        }
        function New-NewSiteRollbackManager {
            $number=$script:newSiteRollbackState.Managers.Count+1
            $virtual=[pscustomobject]@{}
            $virtual | Add-Member ScriptProperty PhysicalPath { $script:newSiteRollbackState.SitePath } { param($value) $script:newSiteRollbackState.SitePath=$value }
            $site=[pscustomobject]@{ Id=501; ManagerNumber=$number; Applications=@{'/'=@{VirtualDirectories=@{'/'=$virtual}}}; Bindings=@([pscustomobject]@{CertificateHash=[byte[]]@(1,2,3);CertificateStoreName='My'}) }
            $site | Add-Member ScriptProperty ServerAutoStart { [bool]$script:newSiteRollbackState.SiteAutoStart } { param($value) $script:newSiteRollbackState.SiteAutoStart=[bool]$value }
            $site | Add-Member ScriptProperty State { $script:newSiteRollbackState.SiteState } { param($value) $script:newSiteRollbackState.SiteState=$value }
            $site | Add-Member ScriptMethod Stop { $script:newSiteRollbackState.SiteState='Stopped'; $script:newSiteRollbackState.Events.Add('site.stop') }
            $site | Add-Member ScriptMethod Start { $script:newSiteRollbackState.SiteState='Started'; $script:newSiteRollbackState.Events.Add('site.start') }
            $pool=[pscustomobject]@{ ManagerNumber=$number; WorkerProcesses=@() }
            $pool | Add-Member ScriptProperty AutoStart { [bool]$script:newSiteRollbackState.PoolAutoStart } { param($value) $script:newSiteRollbackState.PoolAutoStart=[bool]$value }
            $pool | Add-Member ScriptProperty State { $script:newSiteRollbackState.PoolState } { param($value) $script:newSiteRollbackState.PoolState=$value }
            $pool | Add-Member ScriptMethod Stop { $script:newSiteRollbackState.PoolState='Stopped'; $script:newSiteRollbackState.Events.Add('pool.stop') }
            $pool | Add-Member ScriptMethod Start { $script:newSiteRollbackState.PoolState='Started'; $script:newSiteRollbackState.Events.Add(('pool.start.manager-'+$this.ManagerNumber)) }
            $pool | Add-Member ScriptMethod GetCollection { param($name) @() }
            $manager=[pscustomobject]@{ Id=$number; Disposed=$false; Sites=@{GoodShepherd2Test=$site}; ApplicationPools=@{GoodShepherd2Test=$pool} }
            $manager | Add-Member ScriptMethod CommitChanges { $script:newSiteRollbackState.Events.Add(('commit.manager-'+$this.Id)) }
            $manager | Add-Member ScriptMethod Dispose { $this.Disposed=$true; $script:newSiteRollbackState.Events.Add(('dispose.manager-'+$this.Id)) }
            $script:newSiteRollbackState.Managers.Add($manager)
            return $manager
        }
        function New-Object { param([string]$TypeName) if($TypeName -cne 'Microsoft.Web.Administration.ServerManager'){throw 'UNEXPECTED_MANAGER_TYPE'}; New-NewSiteRollbackManager }
        function Get-Gs2Topology { param($Manager) if($Manager.Disposed){throw 'DISPOSED_MANAGER_USED'} }
        function Wait-Gs2PoolStopped { if($script:newSiteRollbackState.PoolState -cne 'Stopped'){throw 'POOL_NOT_DRAINED'} }
        function Set-Gs2CrmEnvironment { param($Variables,$Values) }
        function Get-Gs2CrmEnvironment { param($Variables) return @{} }
        $manager=New-NewSiteRollbackManager
        $site=$manager.Sites['GoodShepherd2Test']; $pool=$manager.ApplicationPools['GoodShepherd2Test']
        $changed=$true; $committed=$true; $release=$script:newSiteRollbackState.SitePath
        $previous=[ordered]@{ SiteExists=$false; PoolExists=$true; SiteStarted=$false; PoolStarted=$true; PhysicalPath=''; Certificate=''; Store='My'; SiteAutoStart=$false; PoolAutoStart=$true; SiteId=0 }
        $previousCrmEnvironment=@{}; $hasRecord=$false
        $ownedEnvironmentKeys=@('CrmConnection__Username', 'CrmConnection__Password')
        $recordData=[ordered]@{ RunId='fixture'; Phase='Liveness'; Result='Pending'; Rollback='Failed' }
        $remotePhase='Liveness'; $id='20261127T000000Z-eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee'; $failureType=''; $failureLine=0
        $remoteFailure=''
        $ApplyCx033TrialValues = $false
        $ApplyG54ReadySources = $false
        try { & $rollbackScenario } catch { $remoteFailure=$_.Exception.Message }
        try {
            Assert-Condition ($remoteFailure -match 'rollback=NewSiteKeptStopped')
            Assert-Condition ($recordData.Rollback -ceq 'NewSiteKeptStopped')
            Assert-Condition ($script:newSiteRollbackState.SitePath -ceq $release -and $script:newSiteRollbackState.SiteState -ceq 'Stopped')
            Assert-Condition ($script:newSiteRollbackState.SiteAutoStart -eq $false -and $script:newSiteRollbackState.PoolAutoStart -eq $true)
            Assert-Condition ($script:newSiteRollbackState.PoolState -ceq 'Started')
            Assert-Condition ($script:newSiteRollbackState.Managers.Count -eq 3)
            Assert-Condition ($script:newSiteRollbackState.Managers[1].Disposed -and -not $script:newSiteRollbackState.Managers[2].Disposed)
        }
        finally {
            try { foreach($owner in $script:newSiteRollbackState.Managers){$owner.Dispose()} }
            finally { $script:newSiteRollbackState=$null }
        }
    }
    IisAnonymousSection_IsNotReadBeforeSiteCandidateExists = {
        $definition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'Get-Gs2AnonymousSection'
        }, $true)
        Assert-Condition ($null -ne $definition)
        . ([scriptblock]::Create($definition.Extent.Text))
        $manager = [pscustomobject]@{}
        $manager | Add-Member ScriptMethod GetApplicationHostConfiguration { throw 'No site context exists.' }
        Assert-Condition ($null -eq (Get-Gs2AnonymousSection $manager $null))
        # 真正IIS已另以未Commit候選驗證可讀；此替身只保護首次安裝不可先存取不存在路徑。
    }
    CrmCredential_ExactOrganizationOnlyAndNoFallback = {
        $definition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'Get-Gs2CrmCredential'
        }, $true)
        Assert-Condition ($null -ne $definition)
        . ([scriptblock]::Create($definition.Extent.Text))
        $settings = [pscustomobject]@{
            'Deployment:Organizations:goodshepherd20:OrganizationUrl' = 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
            'Deployment:Organizations:goodshepherd20:Username' = 'fixture-service'
            'Deployment:Organizations:goodshepherd20:Password' = 'fixture-password'
            'Deployment:Organizations:goodshepherdback:Username' = 'foreign-service'
            'Deployment:Organizations:goodshepherdback:Password' = 'foreign-password'
        }
        $url = $settings.'Deployment:Organizations:goodshepherd20:OrganizationUrl'
        $credential = Get-Gs2CrmCredential $settings $url
        try {
            Assert-Condition ($credential -is [Management.Automation.PSCredential])
            Assert-Condition ($credential.UserName -ceq 'fixture-service')
            Assert-Condition ($credential.GetNetworkCredential().Password -ceq 'fixture-password')
        }
        finally { $credential.Password.Dispose() }
        foreach ($field in @('OrganizationUrl', 'Username', 'Password')) {
            $copy = $settings | Select-Object *
            $copy.PSObject.Properties.Remove('Deployment:Organizations:goodshepherd20:' + $field)
            Assert-Rejected { Get-Gs2CrmCredential $copy $url }
        }
        $settings.'Deployment:Organizations:goodshepherd20:OrganizationUrl' = 'https://goodshepherdback.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        Assert-Rejected { Get-Gs2CrmCredential $settings $url }
    }
    CrmEnvironment_RoundTripRestoresOnlyOwnedKeysWithoutOutput = {
        foreach ($name in @('Get-Gs2CrmEnvironment', 'Set-Gs2CrmEnvironment')) {
            $definition = $ast.Find({
                param($node)
                $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        # 替身只模擬IIS集合API；保護產品可觀察的異動／回復邊界，不連線或保存真實秘密。
        $variables = [Collections.ArrayList]::new()
        Add-Member -InputObject $variables -MemberType ScriptMethod -Name CreateElement -Value { param($kind) return @{} }
        $variables.Add(@{ name='Unrelated'; value='unchanged' }) | Out-Null
        $variables.Add(@{ name='CrmConnection__Username'; value='old-service' }) | Out-Null
        $before = Get-Gs2CrmEnvironment $variables
        $candidate = @{ CrmConnection__Username='new-service'; CrmConnection__Password='fixture-password' }
        $output = @(Set-Gs2CrmEnvironment $variables $candidate)
        Assert-Condition ($output.Count -eq 0 -and $variables.Count -eq 3)
        Assert-Condition (($variables | Where-Object { $_.name -ceq 'CrmConnection__Username' }).value -ceq 'new-service')
        Assert-Condition (($variables | Where-Object { $_.name -ceq 'CrmConnection__Password' }).value -ceq 'fixture-password')
        Set-Gs2CrmEnvironment $variables $before
        Assert-Condition ($variables.Count -eq 2)
        Assert-Condition (($variables | Where-Object { $_.name -ceq 'CrmConnection__Username' }).value -ceq 'old-service')
        Assert-Condition (($variables | Where-Object { $_.name -ceq 'Unrelated' }).value -ceq 'unchanged')
    }
    PoolEnvironment_WindowsAutomationValueCrossesNativeStringBoundary = {
        # 以原始部署路徑產生被 PowerShell 包裝的字串；替身對 PSObject 注入實機相同的 0x80020005。
        # 只驗傳入的型別及確切值。替身不呼叫 IIS 或檔案系統，唯一集合在當案 finally 清除。
        if ($null -eq ('Gs2StrictNativeEnvironmentTestElement' -as [type])) {
            $references = @([Management.Automation.PSObject].Assembly.Location)
            if ($PSVersionTable.PSEdition -eq 'Core') {
                $references += @('System.Runtime', 'System.Runtime.InteropServices')
            }
            $fixture = [string]::Join([Environment]::NewLine, @(
                'using System;',
                'using System.Management.Automation;',
                'using System.Runtime.InteropServices;',
                'public sealed class Gs2StrictNativeEnvironmentTestElement {',
                '    private object name;',
                '    private object value;',
                '    public object this[string key] {',
                '        get { return key == "name" ? name : value; }',
                '        set {',
                '            if (key == "name") { name = value; return; }',
                '            if (!(value is string)) throw new COMException("Synthetic IIS type mismatch.", unchecked((int)0x80020005));',
                '            this.value = value;',
                '        }',
                '    }',
                '}'
            ))
            Add-Type -TypeDefinition $fixture -ReferencedAssemblies $references -ErrorAction Stop
        }
        $values = @{ APPDATA=(Join-Path 'C:\SyntheticFixture' 'profile') }
        $variables = [Collections.ArrayList]::new()
        Add-Member -InputObject $variables -MemberType ScriptMethod -Name CreateElement -Value {
            param($kind)
            return [Gs2StrictNativeEnvironmentTestElement]::new()
        }
        try {
            Set-Gs2CrmEnvironment $variables $values -Names @('APPDATA')
            Assert-Condition ($variables.Count -eq 1)
            Assert-Condition ($variables[0]['name'] -ceq 'APPDATA' -and $variables[0]['value'] -ceq 'C:\SyntheticFixture\profile')
        }
        finally { $values.Clear(); $variables.Clear() }
    }
    ChannelTokenKey_ExactTestOrganizationAndCanonicalOnly = {
        foreach ($name in @('Assert-Gs2ChannelTokenKey', 'Get-Gs2ChannelTokenKey')) {
            $definition = $ast.Find({
                param($node)
                $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $url = 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        $key = [Convert]::ToBase64String([byte[]](1..64))
        $settings = [pscustomobject]@{
            'Deployment:Organizations:goodshepherd20:OrganizationUrl' = $url
            'Deployment:Organizations:goodshepherd20:TokenKey' = $key
            'Deployment:Organizations:goodshepherdback:TokenKey' = [Convert]::ToBase64String([byte[]](65..128))
        }
        $candidate = Get-Gs2ChannelTokenKey $settings $url
        try {
            Assert-Condition ($candidate -is [Security.SecureString] -and $candidate.IsReadOnly())
            Assert-Condition ([Net.NetworkCredential]::new('', $candidate).Password -ceq $key)
        }
        finally { $candidate.Dispose() }
        # 對另一個組織同名欄位、錯誤綁定與尾端非 canonical 位元進行故障注入。
        $settings.PSObject.Properties.Remove('Deployment:Organizations:goodshepherd20:TokenKey')
        Assert-Rejected { Get-Gs2ChannelTokenKey $settings $url }
        $settings | Add-Member -NotePropertyName 'Deployment:Organizations:goodshepherd20:TokenKey' -NotePropertyValue $key
        $settings.'Deployment:Organizations:goodshepherd20:OrganizationUrl' = 'https://goodshepherdback.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        Assert-Rejected { Get-Gs2ChannelTokenKey $settings $url }
        foreach ($invalid in @('', $null, 64, ($key + ' '), ('!' + $key.Substring(1)),
            ($key.Substring(0, 85) + 'B=='), [Convert]::ToBase64String([byte[]]::new(64)))) {
            $settings.'Deployment:Organizations:goodshepherd20:OrganizationUrl' = $url
            $settings.'Deployment:Organizations:goodshepherd20:TokenKey' = $invalid
            Assert-Rejected { Get-Gs2ChannelTokenKey $settings $url }
        }
    }
    PoolEnvironment_OptionalChannelKeysRollbackToExactPriorState = {
        foreach ($name in @('Get-Gs2CrmEnvironment', 'Set-Gs2CrmEnvironment', 'Test-Gs2CrmEnvironmentSnapshot')) {
            $definition = $ast.Find({
                param($node)
                $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $variables = [Collections.ArrayList]::new()
        Add-Member -InputObject $variables -MemberType ScriptMethod -Name CreateElement -Value { param($kind) return @{} }
        $variables.Add(@{ name='Scheduling__OrganizationId'; value='untouched' }) | Out-Null
        $variables.Add(@{ name='LineChannels__TokenKey'; value='prior-key-fixture' }) | Out-Null
        $owned = @('CrmConnection__Username', 'CrmConnection__Password', 'Channels__OrganizationId', 'LineChannels__TokenKey')
        $before = Get-Gs2CrmEnvironment $variables -Names $owned
        $candidate = @{ Channels__OrganizationId='test-fixture'; LineChannels__TokenKey='new-key-fixture' }
        try {
            Assert-Condition ($before.Count -eq 1 -and $before['LineChannels__TokenKey'] -ceq 'prior-key-fixture')
            Assert-Condition (@(Set-Gs2CrmEnvironment $variables $candidate -Names $owned).Count -eq 0)
            Assert-Condition (Test-Gs2CrmEnvironmentSnapshot $variables $candidate -Names $owned)
            Set-Gs2CrmEnvironment $variables $before -Names $owned
            Assert-Condition (Test-Gs2CrmEnvironmentSnapshot $variables $before -Names $owned)
            Assert-Condition ($variables.Count -eq 2)
            Assert-Condition (($variables | Where-Object name -CEQ 'Scheduling__OrganizationId').value -ceq 'untouched')
            $variables.Add(@{ name='linechannels__tokenkey'; value='duplicate' }) | Out-Null
            Assert-Rejected { Get-Gs2CrmEnvironment $variables -Names $owned }
        }
        finally { $before.Clear(); $candidate.Clear(); $variables.Clear() }
    }
    DeploymentPrivateSecrets_UsesOnlyOwnedReleaseAndStandardUserSecrets = {
        $definition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Get-Gs2UserSecretsPaths'
        }, $true)
        Assert-Condition ($null -ne $definition)
        . ([scriptblock]::Create($definition.Extent.Text))
        $run = '20261129T110000Z-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
        $release = Join-Path 'C:\inetpub\GoodShepherd2Test\releases' $run
        $paths = Get-Gs2UserSecretsPaths $release
        Assert-Condition ($paths.AppData -ceq (Join-Path 'C:\inetpub\GoodShepherd2Test\private-profiles' $run))
        Assert-Condition ($paths.File -ceq (Join-Path $paths.AppData 'Microsoft\UserSecrets\SpeechMessage.GoodShepherd2.Web\secrets.json'))
        foreach ($invalid in @($release + '\..', 'C:\inetpub\Default Web Site\releases\' + $run,
            '\\private-share\inetpub\GoodShepherd2Test\releases\' + $run,
            'C:\inetpub\GoodShepherd2Test\releases\' + $run + '\extra')) {
            Assert-Rejected { Get-Gs2UserSecretsPaths $invalid }
        }
    }
    PrivateSecrets_ExactCredentialKeysAndPairedTestOptions = {
        foreach ($name in @('Assert-Gs2ChannelTokenKey', 'ConvertFrom-Gs2PrivateSettings')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $id = [guid]::NewGuid().ToString('D')
        $settings = @{
            'CrmConnection:Username'='synthetic-service'
            'CrmConnection:Password'='synthetic-password'
            'Channels:OrganizationId'=$id
            'LineChannels:TokenKey'=[Convert]::ToBase64String([byte[]](1..64))
            'Scheduling:OrganizationId'=$id
        }
        $expected = $settings | ConvertTo-Json -Compress
        $actual = ConvertFrom-Gs2PrivateSettings $expected
        Assert-Condition ($actual.Count -eq 5 -and $actual['Scheduling:OrganizationId'] -ceq $id)
        $actual.Clear()
        $settings['Scheduling:OrganizationId'] = [guid]::NewGuid().ToString('D')
        Assert-Rejected { ConvertFrom-Gs2PrivateSettings ($settings | ConvertTo-Json -Compress) }
        $settings.Remove('Scheduling:OrganizationId')
        $settings.Remove('LineChannels:TokenKey')
        Assert-Rejected { ConvertFrom-Gs2PrivateSettings ($settings | ConvertTo-Json -Compress) }
        $settings.Remove('Channels:OrganizationId')
        $updated = ConvertFrom-Gs2PrivateSettings ($settings | ConvertTo-Json -Compress)
        Assert-Condition ($updated.Count -eq 2 -and -not $updated.ContainsKey('Channels:OrganizationId'))
        $updated.Clear()
        $settings['Unexpected'] = 'synthetic'
        Assert-Rejected { ConvertFrom-Gs2PrivateSettings ($settings | ConvertTo-Json -Compress) }
        Assert-Rejected { ConvertFrom-Gs2PrivateSettings (' ' * 65537) }
        Assert-Rejected { ConvertFrom-Gs2PrivateSettings '[]' }
    }
    PrivateProfile_NoOptionRedeployRetainsPreviousChannelAndScheduling = {
        foreach ($name in @('Assert-Gs2ChannelTokenKey', 'Get-Gs2UserSecretsPaths', 'ConvertFrom-Gs2PrivateSettings', 'Resolve-Gs2ExistingProfile', 'Get-Gs2ProfileCandidate')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $priorRelease = 'C:\inetpub\GoodShepherd2Test\releases\20261129T110000Z-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
        $priorPaths = Get-Gs2UserSecretsPaths $priorRelease
        $priorId = [guid]::NewGuid().ToString('D')
        $priorKey = [Convert]::ToBase64String([byte[]](1..64))
        $priorSettings = @{
            'CrmConnection:Username'='prior-user'; 'CrmConnection:Password'='prior-password'
            'Channels:OrganizationId'=$priorId; 'LineChannels:TokenKey'=$priorKey; 'Scheduling:OrganizationId'=$priorId
        }
        function Read-Gs2PrivateProfile {
            param($Paths, $PoolSid)
            Assert-Condition ($Paths.File -ceq $priorPaths.File)
            return ($priorSettings | ConvertTo-Json -Compress)
        }
        $secret = ConvertTo-SecureString 'synthetic-replacement' -AsPlainText -Force
        $crmCredential = [Management.Automation.PSCredential]::new('next-service', $secret)
        $poolAccount = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545').Translate([Security.Principal.NTAccount])
        $testChannelsRequested = $false
        $TestOrganizationId = [guid]::Empty
        $EnableTestScheduling = $false
        $ChannelTokenKey = $null
        $actual = $null
        try {
            $actual = Get-Gs2ProfileCandidate $priorRelease @{APPDATA=$priorPaths.AppData} $poolAccount
            Assert-Condition ($actual['CrmConnection:Username'] -ceq 'next-service' -and $actual['CrmConnection:Password'] -ceq 'synthetic-replacement')
            Assert-Condition ($actual['LineChannels:TokenKey'] -ceq $priorKey -and $actual['Scheduling:OrganizationId'] -ceq $priorId)
            Assert-Rejected { Get-Gs2ProfileCandidate $priorRelease @{APPDATA='other-profile'} $poolAccount }
            Assert-Rejected { Get-Gs2ProfileCandidate $priorRelease @{APPDATA=$priorPaths.AppData; LineChannels__TokenKey='legacy'} $poolAccount }
            Assert-Rejected { Get-Gs2ProfileCandidate $priorRelease @{Scheduling__OrganizationId=$priorId} $poolAccount }
            $testChannelsRequested = $true
            $TestOrganizationId = [guid]::NewGuid()
            Assert-Rejected { Get-Gs2ProfileCandidate $priorRelease @{APPDATA=$priorPaths.AppData} $poolAccount }
        }
        finally {
            if ($null -ne $actual) { $actual.Clear() }
            $priorSettings.Clear()
            $secret.Dispose()
        }
    }
    DeploymentSetters_KeepSecretValuesOutOfIisConfigurationAndBackupCommand = {
        $assignment = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.AssignmentStatementAst] -and
            $node.Left.Extent.Text -ceq '$remoteDeployment'
        }, $true)
        $source = $assignment.Right.Extent.Text
        Assert-Condition ($source -notmatch "add\s+backup")
        Assert-Condition ($source -notmatch "\x24candidateEnvironment\s*\[\s*'LineChannels__TokenKey'\s*\]\s*=")
        Assert-Condition ($source -notmatch 'CrmConnection__Password\s*=\s*\x24CrmCredential')
        Assert-Condition ($source -match "candidateEnvironment\s*\[\s*'APPDATA'\s*\]")
    }
    DryRun_TestChannelAndSchedulingPlanHasNoSecretsOrNetwork = {
        function New-PSSession { throw 'Dry-run attempted remoting.' }
        function Invoke-Command { throw 'Dry-run attempted remote execution.' }
        function ConvertTo-SecureString { throw 'Dry-run attempted secret conversion.' }
        $organization = [guid]::NewGuid()
        $plan = & $runnerPath -Apply -WhatIf -TestOrganizationId $organization -EnableTestScheduling
        Assert-Condition ($plan.Mode -eq 'DryRun' -and $plan.TestChannelsRequested -and $plan.TestSchedulingRequested)
        Assert-Condition (($plan | ConvertTo-Json -Compress) -notmatch [regex]::Escape($organization.ToString('D')))
        $plan = & $runnerPath -TestOrganizationId $organization
        Assert-Condition ($plan.TestChannelsRequested -and -not $plan.TestSchedulingRequested)
        Assert-Rejected { & $runnerPath -EnableTestScheduling }
        Assert-Rejected { & $runnerPath -TestOrganizationId ([guid]::Empty) }
        Assert-Rejected { & $runnerPath -TestOrganizationId $organization -ComputerName 'other-vm' }
    }
    DryRun_PreserveConfigurationRequiresVerifiedIntegratingCommit = {
        function New-PSSession { throw 'Dry-run attempted remoting.' }
        function Copy-Item { throw 'Dry-run attempted transfer.' }
        $sha = 'a' * 40
        $result = & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -Apply -WhatIf
        Assert-Condition ($result.Mode -ceq 'DryRun' -and $result.PreserveConfiguration -and $result.ExpectedCommit -ceq $sha)
        Assert-Rejected { & $runnerPath -PreserveConfiguration }
        Assert-Rejected { & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -EnableDevEnrollment }
        Assert-Rejected { & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -TestOrganizationId ([guid]::NewGuid()) }
        Assert-Rejected { & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -CertificateThumbprint ('A' * 40) }
        Assert-Rejected { & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -CrmServerUrl 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc' }
        Assert-Rejected { & $runnerPath -ExpectedCommit $sha }
    }
    PreserveConfiguration_ProfilePointerMustMatchCompletedReceipt = {
        foreach ($name in @('Get-Gs2UserSecretsPaths', 'Resolve-Gs2ExistingProfile', 'Assert-Gs2NoReparse')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $root = Join-Path ([IO.Path]::GetTempPath()) ('gs2-profile-' + [guid]::NewGuid().ToString('N'))
        $records = Join-Path $root 'records'
        $source = '20261129T110000Z-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
        $current = '20261205T110000Z-cccccccccccccccccccccccccccccccc'
        $releaseRoot = 'C:\inetpub\GoodShepherd2Test\releases'
        $currentRelease = Join-Path $releaseRoot $current
        $expectedPaths = Get-Gs2UserSecretsPaths (Join-Path $releaseRoot $source)
        $receiptPath = Join-Path $records ($current + '.json')
        function Assert-Gs2PrivateDirectoryAcl {
            param($Path)
            Assert-Condition ($Path -ceq $records)
        }
        $state = @{ APPDATA = $expectedPaths.AppData }
        try {
            [IO.Directory]::CreateDirectory($records) | Out-Null
            Assert-Rejected { Resolve-Gs2ExistingProfile $currentRelease $state }
            $receipt = @{ RunId=$current; Phase='Completed'; Result='LivenessPassed'; ProfileRelease=$source }
            [IO.File]::WriteAllText($receiptPath, ($receipt | ConvertTo-Json -Compress))
            $actual = Resolve-Gs2ExistingProfile $currentRelease $state
            Assert-Condition ($actual.AppData -ceq $expectedPaths.AppData -and $actual.File -ceq $expectedPaths.File)
            $receipt.ProfileRelease = $current
            [IO.File]::WriteAllText($receiptPath, ($receipt | ConvertTo-Json -Compress))
            Assert-Rejected { Resolve-Gs2ExistingProfile $currentRelease $state }
            $receipt.ProfileRelease = $source
            $receipt.Result = 'Failed'
            [IO.File]::WriteAllText($receiptPath, ($receipt | ConvertTo-Json -Compress))
            Assert-Rejected { Resolve-Gs2ExistingProfile $currentRelease $state }
        }
        finally {
            [IO.File]::Delete($receiptPath)
            if ([IO.Directory]::Exists($records)) { [IO.Directory]::Delete($records) }
            if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root) }
        }
    }
    PreserveConfiguration_RequiresIdenticalBoundedPublishedSettings = {
        foreach ($name in @('Assert-Gs2NoReparse', 'Get-Gs2ReleaseConfigurationFingerprint')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $fixture = Join-Path ([IO.Path]::GetTempPath()) ('gs2-config-' + [guid]::NewGuid().ToString('N'))
        $one = Join-Path $fixture 'one'
        $two = Join-Path $fixture 'two'
        try {
            [IO.Directory]::CreateDirectory($one) | Out-Null
            [IO.Directory]::CreateDirectory($two) | Out-Null
            foreach ($path in @($one,$two)) {
                [IO.File]::WriteAllText((Join-Path $path 'web.config'), '<configuration/>')
                [IO.File]::WriteAllText((Join-Path $path 'appsettings.json'), '{}')
                [IO.File]::WriteAllText((Join-Path $path 'appsettings.Development.json'), '{"environment":1}')
                [IO.File]::WriteAllText((Join-Path $path 'program.dll'), $path)
            }
            $baseline = Get-Gs2ReleaseConfigurationFingerprint $one
            Assert-Condition ($baseline -cmatch '^[A-F0-9]{64}$')
            Assert-Condition ((Get-Gs2ReleaseConfigurationFingerprint $two) -ceq $baseline)
            $additional = Join-Path $two 'appsettings.GS2LaneB.json'
            [IO.File]::WriteAllText($additional, '{}')
            Assert-Condition ((Get-Gs2ReleaseConfigurationFingerprint $two) -cne $baseline)
            [IO.File]::Delete($additional)
            [IO.File]::WriteAllText((Join-Path $two 'appsettings.Development.json'), '{"environment":2}')
            Assert-Condition ((Get-Gs2ReleaseConfigurationFingerprint $two) -cne $baseline)
            [IO.File]::WriteAllText((Join-Path $two 'appsettings.Development.json'), ('x' * 65537))
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $two }
            [IO.File]::Delete((Join-Path $two 'web.config'))
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $two }
        }
        finally {
            # 每案唯一暫存根，僅清除此案例建立的兩組合成檔案。
            foreach ($path in @($one,$two)) {
                if ([IO.Directory]::Exists($path)) {
                    foreach ($owned in [IO.Directory]::GetFiles($path)) { [IO.File]::Delete($owned) }
                    [IO.Directory]::Delete($path)
                }
            }
            if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
        }
    }
    Cx033_AllowsOnlyThePinnedBeforeAndAfterFile = {
        foreach ($name in @('Assert-Gs2NoReparse', 'Get-Gs2ReleaseConfigurationFingerprint')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $fixture = Join-Path ([IO.Path]::GetTempPath()) ('gs2-cx033-' + [guid]::NewGuid().ToString('N'))
        $one = Join-Path $fixture 'before'
        $two = Join-Path $fixture 'candidate'
        try {
            foreach ($folder in @($one, $two)) {
                [IO.Directory]::CreateDirectory($folder) | Out-Null
                [IO.File]::WriteAllText((Join-Path $folder 'web.config'), '<configuration/>')
                [IO.File]::WriteAllText((Join-Path $folder 'appsettings.json'), '{}')
                [IO.File]::WriteAllText((Join-Path $folder 'appsettings.Development.json'), '{}')
            }
            $prior = Join-Path $one 'appsettings.GS2LaneA.json'
            $next = Join-Path $two 'appsettings.GS2LaneA.json'
            $approved = Join-Path (Split-Path $PSScriptRoot -Parent | Split-Path -Parent) 'SpeechMessageProducts.GoodShepherd2.Web/appsettings.GS2LaneA.json'
            [IO.File]::WriteAllText($prior, ('{}' + [char]13 + [char]10))
            [IO.File]::WriteAllBytes($next, [IO.File]::ReadAllBytes($approved))
            $fullBefore = Get-Gs2ReleaseConfigurationFingerprint $one
            $fullAfter = Get-Gs2ReleaseConfigurationFingerprint $two
            Assert-Condition ($fullBefore -cne $fullAfter)
            $baseline = Get-Gs2ReleaseConfigurationFingerprint $one -Cx033Role Installed
            Assert-Condition ($baseline -ceq (Get-Gs2ReleaseConfigurationFingerprint $two -Cx033Role Candidate))
            Assert-Condition ($baseline -ceq (Get-Gs2ReleaseConfigurationFingerprint $two -Cx033Role Installed))
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $one -Cx033Role Candidate }
            [IO.File]::WriteAllText((Join-Path $two 'appsettings.Development.json'), '{"unapproved":true}')
            Assert-Condition ($baseline -cne (Get-Gs2ReleaseConfigurationFingerprint $two -Cx033Role Candidate))
            $candidateText = [IO.File]::ReadAllText($next)
            foreach ($invalid in @($candidateText.Replace('30','"30"'),
                    $candidateText.Replace('true','1'), $candidateText.Replace('30','31'),
                    $candidateText.Replace('"TrialDays": 30,','"TrialDays": 30, "TrialDays": 30,'),
                    $candidateText.Replace('"TrialDays": 30,','"TrialDays": 30, "Other": 0,'))) {
                [IO.File]::WriteAllText($next, $invalid)
                Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $two -Cx033Role Candidate }
            }
            [IO.File]::Delete($next)
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $two -Cx033Role Candidate }
        }
        finally {
            foreach ($folder in @($one, $two)) {
                if ([IO.Directory]::Exists($folder)) {
                    foreach ($file in [IO.Directory]::GetFiles($folder)) { [IO.File]::Delete($file) }
                    [IO.Directory]::Delete($folder)
                }
            }
            if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
        }
    }
    G54_AllowsOnlyThePinnedReadySourcesChange = {
        foreach ($name in @('Assert-Gs2NoReparse', 'Get-Gs2ReleaseConfigurationFingerprint')) {
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
            }, $true)
            Assert-Condition ($null -ne $definition)
            . ([scriptblock]::Create($definition.Extent.Text))
        }
        $fixture = Join-Path ([IO.Path]::GetTempPath()) ('gs2-g54-' + [guid]::NewGuid().ToString('N'))
        $before = Join-Path $fixture 'before'
        $after = Join-Path $fixture 'after'
        try {
            foreach ($folder in @($before, $after)) {
                [IO.Directory]::CreateDirectory($folder) | Out-Null
                [IO.File]::WriteAllText((Join-Path $folder 'web.config'), '<configuration/>')
                [IO.File]::WriteAllText((Join-Path $folder 'appsettings.json'), '{}')
                [IO.File]::WriteAllText((Join-Path $folder 'appsettings.Development.json'), '{}')
            }
            $file = 'appsettings.GS2LaneB.json'
            $approvedPath = Join-Path (Split-Path $PSScriptRoot -Parent | Split-Path -Parent) "SpeechMessageProducts.GoodShepherd2.Web/$file"
            $approved = [IO.File]::ReadAllText($approvedPath)
            $prefix = '  "ReadyMonitoring": {'
            $start = $approved.IndexOf($prefix, [StringComparison]::Ordinal)
            $close = $approved.IndexOf('  },', $start, [StringComparison]::Ordinal)
            $end = $approved.IndexOf([char]10, $close) + 1
            Assert-Condition ($start -ge 0 -and $close -gt $start -and $end -gt $close)
            $previous = $approved.Remove($start, $end - $start)
            $beforeFile = Join-Path $before $file
            $afterFile = Join-Path $after $file
            [IO.File]::WriteAllText($beforeFile, $previous)
            [IO.File]::WriteAllText($afterFile, $approved)
            Assert-Condition ((Get-Gs2ReleaseConfigurationFingerprint $before) -cne (Get-Gs2ReleaseConfigurationFingerprint $after))
            $expected = Get-Gs2ReleaseConfigurationFingerprint $before -G54Role Installed
            Assert-Condition ($expected -ceq (Get-Gs2ReleaseConfigurationFingerprint $after -G54Role Candidate))
            Assert-Condition ($expected -ceq (Get-Gs2ReleaseConfigurationFingerprint $after -G54Role Installed))
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $before -G54Role Candidate }
            [IO.File]::WriteAllText((Join-Path $after 'appsettings.json'), '{"Extra":true}')
            Assert-Condition ($expected -cne (Get-Gs2ReleaseConfigurationFingerprint $after -G54Role Candidate))
            [IO.File]::WriteAllText($afterFile, $approved.Replace('127.0.0.1', '192.0.2.1'))
            Assert-Rejected { Get-Gs2ReleaseConfigurationFingerprint $after -G54Role Candidate }
        }
        finally {
            foreach ($folder in @($before, $after)) {
                if ([IO.Directory]::Exists($folder)) {
                    foreach ($path in [IO.Directory]::GetFiles($folder)) { [IO.File]::Delete($path) }
                    [IO.Directory]::Delete($folder)
                }
            }
            if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
        }
    }
    G54_DryRunRequiresPreservation = {
        $sha = 'a' * 40
        $result = & $runnerPath -Apply -WhatIf -PreserveConfiguration -ExpectedCommit $sha -ApplyG54ReadySources
        Assert-Condition ($result.Mode -ceq 'DryRun' -and $result.ApplyG54ReadySources)
        Assert-Rejected { & $runnerPath -ApplyG54ReadySources }
        Assert-Rejected { & $runnerPath -PreserveConfiguration -ExpectedCommit $sha -ApplyG54ReadySources -ApplyCx033TrialValues }
    }
    Cx033_DryRunRequiresPreservation = {
        $sha = 'a' * 40
        $result = & $runnerPath -Apply -WhatIf -PreserveConfiguration -ExpectedCommit $sha -ApplyCx033TrialValues
        Assert-Condition ($result.Mode -ceq 'DryRun' -and $result.PreserveConfiguration -and $result.ApplyCx033TrialValues)
        Assert-Rejected { & $runnerPath -ApplyCx033TrialValues }
        Assert-Rejected { & $runnerPath -ApplyCx033TrialValues -PreserveConfiguration -ExpectedCommit $sha -EnableDevEnrollment }
    }
    DryRun_NoRemoteOrPublish = {
        function New-PSSession { throw 'Dry-run attempted remoting.' }
        function Invoke-Command { throw 'Dry-run attempted remote execution.' }
        function Copy-Item { throw 'Dry-run attempted transfer.' }
        $result = & $runnerPath
        Assert-Condition ($result.Mode -eq 'DryRun' -and $result.Port -eq 9443)
        Assert-Condition (-not $result.TestChannelsRequested -and -not $result.TestSchedulingRequested)
        Assert-Condition ($result.SiteName -eq 'GoodShepherd2Test' -and $result.RemoteValidation -eq 'Pending')
        Assert-Condition ($result.Environment -eq 'Development' -and $result.BackupRequired)
    }
    WhatIf_NoRemoteOrPublish = {
        function New-PSSession { throw 'WhatIf attempted remoting.' }
        function Invoke-Command { throw 'WhatIf attempted remote execution.' }
        function Copy-Item { throw 'WhatIf attempted transfer.' }
        $result = & $runnerPath -WhatIf
        Assert-Condition ($result.Mode -eq 'DryRun' -and $result.RemoteValidation -eq 'Pending')
    }
    CrmUrl_ExactTestHost = {
        Assert-Gs2CrmUrl 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        foreach ($url in @(
            'https://goodshepherdback.speechmessage.com.tw/XRMServices/2011/Organization.svc',
            'https://goodshepherd20.speechmessage.com.tw.evil.example/XRMServices/2011/Organization.svc',
            'http://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc',
            'https://goodshepherd20.speechmessage.com.tw:9443/XRMServices/2011/Organization.svc',
            'https://user@goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc',
            'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc?x=1',
            'https://goodshepherd20.speechmessage.com.tw/'
        )) { Assert-Rejected { Assert-Gs2CrmUrl $url } }
    }
    Certificate_ExactWildcard = {
        $cert = New-CertificateFixture
        Assert-Condition ((Select-Gs2Certificate @($cert) '').Thumbprint -eq ('A' * 40))
        $cert.DnsNames = @('gs2-test.speechmessage.com.tw')
        Assert-Rejected { Select-Gs2Certificate @($cert) '' }
        $cert.DnsNames = @('*.speechmessage.com.tw.evil.example')
        Assert-Rejected { Select-Gs2Certificate @($cert) '' }
    }
    Certificate_AmbiguityRejected_ExplicitSelectionAllowed = {
        $a = New-CertificateFixture
        $b = New-CertificateFixture ('B' * 40)
        Assert-Rejected { Select-Gs2Certificate @($a, $b) '' }
        Assert-Condition ((Select-Gs2Certificate @($a, $b) ('b' * 40)).Thumbprint -eq ('B' * 40))
        Assert-Rejected { Select-Gs2Certificate @($a, $b) ('C' * 40) }
        Assert-Rejected { Select-Gs2Certificate @() '' }
    }
    Certificate_ExplicitThumbprintCannotBypassValidation = {
        foreach ($field in @('HasSan', 'HasPrivateKey', 'ServerAuthentication')) {
            $cert = New-CertificateFixture
            $cert.$field = $false
            Assert-Rejected { Select-Gs2Certificate @($cert) ('A' * 40) }
        }
        $cert = New-CertificateFixture
        $cert.NotAfterUtc = [datetime]::UtcNow.AddSeconds(-1)
        Assert-Rejected { Select-Gs2Certificate @($cert) ('A' * 40) }
        $cert = New-CertificateFixture
        $cert.NotBeforeUtc = [datetime]::UtcNow.AddDays(1)
        Assert-Rejected { Select-Gs2Certificate @($cert) ('A' * 40) }
    }
    Topology_NewOrOwnedSiteAllowed = {
        Assert-Gs2Topology @() $null @()
        $pool = [pscustomobject]@{ IdentityType = 4; Runtime = ''; Pipeline = 0; Enable32Bit = $false }
        Assert-Gs2Topology @((New-SiteFixture)) $pool @(9443)
    }
    Topology_ConflictingPortOrListenerRejected = {
        Assert-Rejected { Assert-Gs2Topology @() $null @(9443) }
        $site = New-SiteFixture
        $site.Name = 'CRM'
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
        $site.Bindings[0].Port = 443
        $site.Bindings[0].Information = '*:443:crm.example'
        $site.VirtualDirectories[0].PhysicalPath = 'C:\CRM'
        $site.VirtualDirectories[0].Pool = 'CRMAppPool'
        Assert-Gs2Topology @($site) $null @(443)
    }
    Topology_SameNameDoesNotAuthorizeForeignContent = {
        $site = New-SiteFixture
        $site.VirtualDirectories[0].PhysicalPath = 'C:\CRM'
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
        $site = New-SiteFixture
        $site.VirtualDirectories[0].PhysicalPath = 'C:\inetpub\GoodShepherd2Test\releases-evil\anything'
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
    }
    Topology_SharedPoolAndOverlappingContentRejected = {
        $site = New-SiteFixture
        $site.Name = 'OtherSite'
        $site.Bindings = @()
        $site.VirtualDirectories[0].PhysicalPath = 'C:\OtherSite'
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
        $site.VirtualDirectories[0].Pool = 'OtherPool'
        $site.VirtualDirectories[0].PhysicalPath = 'C:\inetpub'
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
    }
    Topology_ExtraApplicationsOrBindingsRejected = {
        $site = New-SiteFixture
        $site.ApplicationCount = 2
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
        $site = New-SiteFixture
        $site.Bindings += [pscustomobject]@{ Protocol='https'; Port=443; Information='*:443:example'; SslFlags=1 }
        Assert-Rejected { Assert-Gs2Topology @($site) $null @() }
        $pool = [pscustomobject]@{ IdentityType = 3; Runtime = ''; Pipeline = 0; Enable32Bit = $false }
        Assert-Rejected { Assert-Gs2Topology @((New-SiteFixture)) $pool @() }
    }
    Archive_TraversalAndSecretFilesRejected = {
        foreach ($name in @('../escape', '/absolute', 'C:/file', 'folder\file', 'folder/../escape', 'folder/./file', 'secrets.json', 'key.pfx', 'folder/key.pem', 'x:y', 'a//b')) {
            Assert-Rejected { Assert-Gs2ArchiveName $name }
        }
        Assert-Gs2ArchiveName 'SpeechMessageProducts.GoodShepherd2.Web.dll'
        Assert-Gs2ArchiveName 'runtimes/win-x64/native/library.dll'
        Assert-Gs2ArchiveName 'wwwroot/'
    }
    WebConfig_DevelopmentAndIntegratedSqlAreExplicit = {
        $template = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and
            $node.Value.StartsWith('<?xml version=')
        }, $true)
        Assert-Condition ($null -ne $template)
        Assert-Condition $template.Value.Contains('__GS2_PLATFORM_CONNECTION_STRING__')
        $connectionDefinition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'Get-Gs2PlatformConnectionString'
        }, $true)
        Assert-Condition ($null -ne $connectionDefinition)
        . ([scriptblock]::Create($connectionDefinition.Extent.Text))
        $actualSql = Get-Gs2PlatformConnectionString
        $rendered = $template.Value.Replace('__GS2_CRM_URL__', 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc').Replace(
            '__GS2_PLATFORM_CONNECTION_STRING__', [Security.SecurityElement]::Escape($actualSql))
        $document = [xml]$rendered
        $hosting = $document.configuration.location.'system.webServer'.aspNetCore
        Assert-Condition ($hosting.processPath -ceq 'dotnet' -and $hosting.hostingModel -ceq 'inprocess')
        Assert-Condition ($hosting.stdoutLogEnabled -ceq 'false')
        $variables = @{}
        foreach ($variable in $hosting.environmentVariables.environmentVariable) { $variables.Add($variable.name, $variable.value) }
        Assert-Condition ($variables['DOTNET_ENVIRONMENT'] -ceq 'Development' -and $variables['ASPNETCORE_ENVIRONMENT'] -ceq 'Development')
        Assert-Condition ($variables['CrmConnection__ServerUrl'] -ceq 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc')
        Assert-Condition ($variables['GoodShepherd2__AllowedDevelopmentOrganizations__0'] -ceq 'goodshepherd20.speechmessage.com.tw')
        $sql = $variables['ConnectionStrings__Platform']
        Assert-Condition ($sql -ceq $expectedPlatformSql -and $sql -ceq $actualSql)
        Assert-Condition ($sql -match 'Encrypt=Strict')
        Assert-Condition ($sql -match 'ServerCertificate=C:\\ProgramData\\SpeechMessage\\certs\\d365-9\.1-sql-strict-pin\.cer')
        Assert-Condition ($sql -notmatch '(?i)TrustServerCertificate\s*=\s*true')
    }
    PlatformSql_DevelopmentJsonAndWebConfigUseStrictPinnedCertificate = {
        $source = [IO.File]::ReadAllText($runnerPath)
        Assert-Condition $source.Contains($expectedPlatformSql)
        Assert-Condition (-not $source.Contains('Server=D365APP01;Database=GoodShepherd2Platform;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;'))
        $connectionDefinition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'Get-Gs2PlatformConnectionString'
        }, $true)
        $settingsDefinition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'New-Gs2DevelopmentSettings'
        }, $true)
        Assert-Condition ($null -ne $connectionDefinition -and $null -ne $settingsDefinition)
        . ([scriptblock]::Create($connectionDefinition.Extent.Text))
        . ([scriptblock]::Create($settingsDefinition.Extent.Text))
        $actualSql = Get-Gs2PlatformConnectionString
        $settings = New-Gs2DevelopmentSettings 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        $json = $settings | ConvertTo-Json -Depth 4
        $parsed = $json | ConvertFrom-Json
        Assert-Condition ($actualSql -ceq $expectedPlatformSql)
        Assert-Condition ($parsed.ConnectionStrings.Platform -ceq $expectedPlatformSql -and $parsed.ConnectionStrings.Platform -ceq $actualSql)
        Assert-Condition ($parsed.ConnectionStrings.Platform -match 'Encrypt=Strict')
        Assert-Condition ($parsed.ConnectionStrings.Platform -match 'ServerCertificate=C:\\ProgramData\\SpeechMessage\\certs\\d365-9\.1-sql-strict-pin\.cer')
        Assert-Condition ($parsed.ConnectionStrings.Platform -notmatch '(?i)TrustServerCertificate\s*=\s*true')
    }
    DevelopmentSettings_PublicAssetsUsesInstalledByteOrder = {
        # 公開路徑以既有測試站順序序列化，部署指紋才能跨 PowerShell 程序逐位元組等值。
        # 以合成輸入執行生成器，先要求明確順序的集合，再核對實際 JSON 中兩個屬性的輸出順序。
        $settings = New-Gs2DevelopmentSettings 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        Assert-Condition ($settings.PublicAssets -is [Collections.Specialized.OrderedDictionary])
        $published = ($settings | ConvertTo-Json -Depth 4) | ConvertFrom-Json
        Assert-Condition (($published.PublicAssets.PSObject.Properties.Name -join ',') -ceq 'PublicBaseUrl,RootPath')
    }
    DevelopmentSettings_PreservesDetachedPublicLiffMapping = {
        $source = [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='2012804957'; LiffId='2012805181-synthetic' }
        $settings = New-Gs2DevelopmentSettings 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc' -LiffSettings $source
        Assert-Condition ($null -ne $settings.Liff)
        $source.LiffId = '2012805181-mutated'
        $parsed = ($settings | ConvertTo-Json -Depth 4) | ConvertFrom-Json
        Assert-Condition ($parsed.Liff.LoginChannelId -ceq '2012805181')
        Assert-Condition ($parsed.Liff.MessagingChannelKey -ceq '2012804957')
        Assert-Condition ($parsed.Liff.LiffId -ceq '2012805181-synthetic')
        Assert-Condition (@($parsed.Liff.PSObject.Properties).Count -eq 3)
        Assert-Condition ($parsed.ConnectionStrings.Platform -ceq $expectedPlatformSql)
    }
    DevelopmentSettings_EnrollmentIsExplicitAndRequiresLiff = {
        # 合成的部署開關不得預設開啟，選用時只在已核定公開映射齊全的測試設定新增一鍵。
        $url = 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc'
        $source = [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='2012804957'; LiffId='2012805181-synthetic' }
        $off = New-Gs2DevelopmentSettings $url -LiffSettings $source
        Assert-Condition (-not $off.GoodShepherd2.ContainsKey('DevEnrollment'))
        $on = New-Gs2DevelopmentSettings $url -LiffSettings $source -EnableDevEnrollment
        Assert-Condition ($on.GoodShepherd2.DevEnrollment.Enabled -eq $true)
        Assert-Condition (@($on.GoodShepherd2.DevEnrollment.Keys).Count -eq 1)
        Assert-Condition ($on.ConnectionStrings.Platform -ceq $off.ConnectionStrings.Platform)
        Assert-Rejected { New-Gs2DevelopmentSettings $url -EnableDevEnrollment }
    }
    DevelopmentSettings_InvalidPublicLiffMapping_IsRejected = {
        $bad = @(
            $null,
            [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='2012804957' },
            [pscustomobject]@{ LoginChannelId=2012805181; MessagingChannelKey='2012804957'; LiffId='2012805181-synthetic' },
            [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='../channel'; LiffId='2012805181-synthetic' },
            [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='2012804957'; LiffId='other-synthetic' },
            [pscustomobject]@{ LoginChannelId='2012805181'; MessagingChannelKey='2012804957'; LiffId='2012805181-synthetic'; Token='synthetic-canary' }
        )
        foreach ($source in $bad) {
            Assert-Rejected { New-Gs2DevelopmentSettings 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc' -LiffSettings $source }
        }
    }
    SessionRemoval_IsInsideFinally = {
        $tryStatement = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.TryStatementAst] -and
            $null -ne $node.Finally -and $node.Finally.Extent.Text -match 'Remove-PSSession'
        }, $true)
        Assert-Condition ($null -ne $tryStatement)
        $opening = $tryStatement.Body.Find({
            param($node)
            $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -ceq 'New-PSSession'
        }, $true)
        Assert-Condition ($null -ne $opening)
    }
    Source_NoUnsafeCommandsOrTlsBypass = {
        $commands = @($ast.FindAll({
            param($node)
            $node -is [System.Management.Automation.Language.CommandAst]
        }, $true) | ForEach-Object { $_.GetCommandName() })
        foreach ($forbidden in @('Remove-Item', 'Remove-Website', 'Remove-WebAppPool', 'Set-ExecutionPolicy', 'Set-ItemProperty', 'Start-Job', 'Start-ThreadJob', 'Invoke-Sqlcmd', 'Set-PSSessionConfiguration')) {
            Assert-Condition ($commands -notcontains $forbidden)
        }
        $code = ($tokens | Where-Object Kind -ne Comment | ForEach-Object Text) -join ' '
        Assert-Condition ($code -notmatch 'SkipCertificateCheck|ServerCertificateValidationCallback|TrustServerCertificate=True|CredSSP|TrustedHosts')
        Assert-Condition ($code -match 'Remove-PSSession')
        foreach ($token in $tokens) {
            if ($token.Kind -ne 'Comment') { Assert-Condition ($token.Text -notmatch '[^\x00-\x7F]') }
        }
    }
}

$failed = 0
foreach ($entry in $cases.GetEnumerator()) {
    try { & $entry.Value; Write-Output ('PASS ' + $entry.Key) }
    catch {
        $failed++
        Write-Output ('FAIL ' + $entry.Key + ' line=' + $_.InvocationInfo.ScriptLineNumber +
            ' type=' + $_.Exception.GetType().FullName)
        Write-Output $_.ScriptStackTrace
    }
}
Write-Output ('Deployment offline tests: ' + ($cases.Count - $failed) + '/' + $cases.Count)
if ($failed -ne 0) { exit 1 }
