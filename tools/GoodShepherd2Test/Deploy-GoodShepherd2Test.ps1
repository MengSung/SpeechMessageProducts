<#
.SYNOPSIS
檔案整體說明：以預設乾跑方式規劃好牧人二代測試站的可重跑部署。
.DESCRIPTION
目的與定位：本檔是共通層計畫Ｆ２的主機部署入口。只部署專用的測試網站與應用程式集區，
不負責組織資料、平台資料庫建置、網域轉接、防火牆或手機驗收，也不修改本機電腦設定。
主要功能與流程：乾跑只回傳固定部署計畫，不發佈、不建立檔案或遠端連線。明確套用時，
先從部署工具既有User Secrets精確取用goodshepherd20帳密，再以有界子程序發佈專案，
產生無秘密的開發設定與網站設定；公開圖片區段使用與現行測試站一致的鍵序，以保留逐位元組指紋；僅明確選用且 LIFF 公開映射齊全才為固定測試站啟用邀請，預設維持停用；只從已發佈的開發JSON白名單複製LIFF三項公開識別，
提供已核對的測試組織ID時，從同一組織的部署User Secrets精確讀取測試Channel金鑰，
透過既有加密遠端會話以SecureString傳送，再建立專用集區的成對目錄欄位。首次啟用排程須
明確選用，與目錄共用同一組織ID；例行部署只從已驗證的上一版專用設定保留目錄及排程。
缺項、未知鍵、錯型別或app與Login不符時在封裝前拒絕，其他區段不複製；平台SQL固定使用Encrypt=Strict、TrustServerCertificate=False
與ProgramData中的公鑰憑證釘選路徑，憑證本身須由P0-2④在測試主機預先匯出，且不打包或複製。
打包並計算雜湊；遠端每次命令
先核對主機身分及系統管理員權限，再驗證固定內容根、獨占端口與精確萬用憑證。建立封閉的
證據目錄並取得獨占檔案鎖後，保留本次部署位置才上傳到不公開的套件目錄；完整解壓後
重新核對站台、逐項備份本次會改的本站設定並讀回，才停止專用集區並排空。
首次安裝先建立未Commit的站台候選，再解析本站匿名設定；切換到新的不可變發佈目錄，
每次Commit後釋放已封存的組態快照，重新取得管理器並核對本站路徑及停止狀態；
失敗回復也在設定Commit後重新取得管理器、核對舊路徑與憑證，再恢復原啟動狀態。
若舊設定已復原但啟動失敗，先安全停止並排空，紀錄「設定已復原、啟動未完成」，
不把它冒稱為完整復原。正常切換以虛擬帳號啟動，最後嚴格驗證本機HTTPS存活端點。
首次冷啟動僅在curl明確28且尚無HTTP回應時，最多三次各二十秒的同步檢查；
TLS、連線錯誤與非200立即拒絕，永不忽略憑證或把逾時當成功。每次只保存嘗試數、exit與三位狀態，
不保存回應本文或stderr；超出有界冷啟動預算仍走原精準回復，沒有背景probe或跨部署狀態。
使用邊界與維護：遠端唯一主機為部署前重新驗證的測試虛擬機。站台與集區名稱、網域、端口、
內容根與整合登入資料庫皆為固定值，不能以參數改成正式站台。CRM設定只接受核定測試主機
的完整HTTPS服務網址；本檔不呼叫CRM、SQL、LINE或就緒端點，也不讀憑證私鑰。
CRM帳密與選用的測試Channel金鑰只在Apply後從固定部署User Secrets讀取，透過現有Negotiate加密遠端Session
傳到VM，再交給位於非公開版本目錄的.NET Development User Secrets。IIS只保存APPDATA指標並移除
會覆蓋JSON的舊集區鍵，另拒絕同名機器或IIS預設覆寫。IIS 原生環境變數只接收已驗型別的純字串。私有JSON為明文，僅管理員、SYSTEM與
本站確切的虛擬集區可讀；該集區不可寫。指標與私有檔案均讀回相符後才能啟動。新值不進
publish、web.config、套件、IIS宿主設定、操作紀錄或輸出。管理員專用的IIS回復快照可能含
原有環境值，須以秘密資料管理，不能納入一般部署收據或發送。
憑證只能來自本機電腦個人存放區，須有精確萬用SAN、伺服器驗證用途、有效期及私鑰；不唯一
就拒絕，明確指紋也不能略過驗證。不新增四四三繫結、不更動CRM站台、不放寬TLS或驗證。
資源擁有權：單次呼叫擁有CRM與測試Channel的SecureString、發佈子程序、兩個丟棄輸出的串流工作及唯一遠端Session；子程序
三分鐘逾時即終止整棵程序樹，工作排空後Dispose；Session必定在finally移除。遠端提交的
檔案鎖、IIS管理器、憑證與壓縮串流均在同一命令finally釋放，沒有背景job或跨請求狀態。
僅全新目錄設定封閉ACL；集區取得候選發佈目錄讀取執行、其Logs子目錄及F7固定public-assets根修改權限。
F7固定公開網址為/assets/；圖片根獨立於release且跨部署保留，舊圖清理另案處理。既有根須精確符合
管理員／SYSTEM完整權限與本站專用集區修改權限，否則拒絕且不重寫ACL；不列目錄、不公開其他檔案。
備份與還原：原發佈、套件、使用者秘密及回復快照保留於各自私有根。iis-snapshots保存本站範圍內
的IIS原值與狀態，records只保存非秘密的路徑、階段及結果。快照為逐項回復資料，不可用作原生
IIS全機Restore。切換後的失敗依原路徑、環境鍵、憑證與啟停狀態復原；首次建立後失敗則保留
未啟用的站台供核對。維運回復與封存均先取得測試環境鎖；必須保留仍被站台指向的版本與上一版
必要證據，並以相同受限ACL保全秘密版本。每一遠端保留根及本機暫存發佈最多二十項，
達上限拒絕新增部署，包含失敗的未啟用候選。
維護與驗證：執行同目錄離線測試、PowerShell parser與文件及位元組守門。離線乾跑只代表
計畫可產生；VM身分、憑證鏈、Hosting Bundle、SQL授權、外部路由及實機就緒均仍須另驗。
.PARAMETER PreserveConfiguration
CX-007 專用部署模式。沿用目前測試網站的原集區、憑證及受限 User Secrets 指標，
候選與既有發佈的公開設定檔必須逐檔同值。此模式只接受既有正常啟動的測試站，
禁用任何設定覆寫參數，並要求 ExpectedCommit 等於遠端整合分支與乾淨工作樹的 HEAD。
不讀工作站秘密、不建立新的私有 profile，仍沿用原版本切換、存活驗證及復原程序。
.PARAMETER ExpectedCommit
本輪已驗證的四十位小寫整合 SHA。乾跑只檢查格式與參數，套用時公布前重新校對來源。
.PARAMETER Apply
明確啟用變更；套用主機需PowerShell七版以保證發佈程序樹可有界終止。省略或搭配WhatIf
只產生離線計畫，不會讀取秘密或接觸遠端主機。
.PARAMETER ComputerName
WinRM連線位址，可使用主機名稱或IP；遠端回報的主機名稱每次仍必須精確等於核定主機。
只使用現有Negotiate授權，不設定TrustedHosts、不讀取憑證檔或改用其他驗證機制。
.PARAMETER Credential
選用的既有PSCredential，由呼叫端持有；本檔不保存、列印或匯出其內容。
.PARAMETER ApplyG54ReadySources
只用於 GoodShepherd2Test 的保留組態部署。線 B 公開設定須精確符合已核定的 loopback 來源版本，
其餘設定依原指紋比對。從舊版遷移或重跑時保留前版原始指紋，供切換前與回復後重驗。
.PARAMETER ApplyCx033TrialValues
只可與 PreserveConfiguration 及當次整合 SHA 一併使用。允許 GoodShepherd2Test 公開設定中核定的三個精確值，
現行與候選公開檔必須符合事先核對的位元組 SHA-256，任何其餘設定差異照舊拒絕。
.PARAMETER CertificateThumbprint
選用的四十位十六進位憑證指紋；省略時有效的精確萬用憑證必須恰好一張。
.PARAMETER CrmServerUrl
僅供產生設定的核定測試組織服務網址，本部署工具不連線此網址。
.PARAMETER TestOrganizationId
F3 在 goodshepherd20 正式查得的組織ID。設定此值啟用測試目錄金鑰交接；套用方須先核對F3配發、
管理通道與IIS秘密保存權限，並持有D365測試鎖。IIS回讀僅證明新值持久化，T01另做實機驗收。
.PARAMETER EnableTestScheduling
僅在T01驗收後使用，與TestOrganizationId一併指定。套用方另持平台SQL測試鎖；
排程組織設定使用同一ID，不允許另行指定其他組織。
.EXAMPLE
.\Deploy-GoodShepherd2Test.ps1
只顯示乾跑計畫；遠端驗證明確標為尚未執行。
.EXAMPLE
pwsh -NoProfile -File .\Deploy-GoodShepherd2Test.ps1 -Apply -ComputerName D365APP01
已取得測試環境鎖及核准實機步驟後，使用現有身分套用；本檔不取得其他工作線的鎖。
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [switch]$Apply,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$')]
    [string]$ComputerName = 'D365APP01',
    [System.Management.Automation.PSCredential]$Credential,
    [ValidatePattern('^([A-Fa-f0-9]{40})?$')]
    [string]$CertificateThumbprint = '',
    [string]$CrmServerUrl = 'https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc',
    [guid]$TestOrganizationId = [guid]::Empty,
    [switch]$EnableTestScheduling,
    [switch]$EnableDevEnrollment,
    [switch]$PreserveConfiguration,
    [switch]$ApplyCx033TrialValues,
    [switch]$ApplyG54ReadySources,
    [ValidatePattern('\A[0-9a-f]{40}\z')]
    [string]$ExpectedCommit
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-Gs2CrmUrl {
    # 網址只作設定輸入；絕對網址、完整服務路徑及精確主機共同構成拒絕正式組織的邊界。
    param([string]$Value)
    $uri = $null
    if (-not [uri]::TryCreate($Value, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -cne 'https' -or
        $uri.DnsSafeHost -ine 'goodshepherd20.speechmessage.com.tw' -or
        $uri.Port -ne 443 -or $uri.UserInfo -ne '' -or $uri.Query -ne '' -or $uri.Fragment -ne '' -or
        $uri.AbsolutePath -cne '/XRMServices/2011/Organization.svc') {
        throw 'GS2_CRM_URL_REJECTED'
    }
}

function Get-Gs2PlatformConnectionString {
    # 連線目標與憑證檔路徑皆為核定測試環境常數；Strict使用TDS 8.0並驗證伺服器，禁止信任任意憑證。
    # 憑證由P0-2④在VM外部準備；本工具只輸出其固定路徑，不匯出、覆寫或封裝憑證內容。
    return 'Server=D365APP01;Database=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict;TrustServerCertificate=False;ServerCertificate=C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer;'
}

function New-Gs2DevelopmentSettings {
    # 只產生固定測試組織、無密碼平台連線、F7公開圖片設定及選用LIFF公開映射；不複製來源其他區段或秘密。
    # 來源只在本次封裝中借用；每項先驗型別、界限與完整性，再逐值建立獨立候選，無reload或共享狀態。
    param([Parameter(Mandatory)][string]$ServerUrl, [object]$LiffSettings, [switch]$EnableDevEnrollment)
    Assert-Gs2CrmUrl $ServerUrl
    $result = [ordered]@{
        CrmConnection = @{ ServerUrl=$ServerUrl }
        GoodShepherd2 = @{ AllowedDevelopmentOrganizations=@('goodshepherd20.speechmessage.com.tw') }
        ConnectionStrings = @{ Platform=(Get-Gs2PlatformConnectionString) }
        # 與現行測試站的部署指紋使用相同鍵序，避免普通雜湊表在不同程序產生不同位元組。
        PublicAssets = [ordered]@{
            PublicBaseUrl = 'https://gs2-test.speechmessage.com.tw/assets/'
            RootPath = 'C:\inetpub\GoodShepherd2Test\public-assets'
        }
    }
    if ($PSBoundParameters.ContainsKey('LiffSettings')) {
        $names = @('LoginChannelId', 'MessagingChannelKey', 'LiffId')
        if ($null -eq $LiffSettings -or @($LiffSettings.PSObject.Properties).Count -ne 3) {
            throw 'GS2_LIFF_PUBLIC_MAPPING_REJECTED'
        }
        $mapping = [ordered]@{}
        foreach ($name in $names) {
            $property = $LiffSettings.PSObject.Properties[$name]
            if ($null -eq $property -or $property.Value -isnot [string]) {
                throw 'GS2_LIFF_PUBLIC_MAPPING_REJECTED'
            }
            $mapping[$name] = [string]$property.Value
        }
        if ($mapping.LoginChannelId -cnotmatch '\A[0-9]{1,32}\z' -or
            $mapping.MessagingChannelKey -cnotmatch '\A[0-9]{1,32}\z' -or
            $mapping.LiffId.Length -gt 128 -or
            $mapping.LiffId -cnotmatch ('\A' + [regex]::Escape($mapping.LoginChannelId) + '-[A-Za-z0-9_-]{1,95}\z')) {
            throw 'GS2_LIFF_PUBLIC_MAPPING_REJECTED'
        }
        $result.Liff = $mapping
    }
    if ($EnableDevEnrollment) {
        if (-not $result.Contains("Liff")) { throw "GS2_DEV_ENROLLMENT_REQUIRES_LIFF" }
        $result.GoodShepherd2.DevEnrollment = @{ Enabled=$true }
    }
    return $result
}

function New-Gs2PublicAssetsAcl {
    # 公開圖片仍只能由專用worker修改；不把父目錄、套件或其他產品授權給該身分。
    # 回傳區域ACL候選，沒有磁碟副作用；管理員／SYSTEM保留唯一管理所有權。
    param([Security.Principal.SecurityIdentifier]$PoolSid)
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach ($sid in @('S-1-5-18', 'S-1-5-32-544', $PoolSid.Value)) {
        $rights = [Security.AccessControl.FileSystemRights]::FullControl
        if ($sid -ceq $PoolSid.Value) { $rights = [Security.AccessControl.FileSystemRights]::Modify }
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($sid), $rights,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
            [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
    }
    return $acl
}

function Assert-Gs2PublicAssetsAcl {
    # 既有根只核驗不重寫；其他主體、過大權限、繼承或不完整ACL都拒絕部署，不能藉重跑放寬。
    # 合法根跨發佈版本保留，回復站台不刪除圖片，避免破壞既有不可變URL。
    param([Security.AccessControl.DirectorySecurity]$Acl, [Security.Principal.SecurityIdentifier]$PoolSid)
    if (-not $Acl.AreAccessRulesProtected -or
        $Acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-18', 'S-1-5-32-544')) {
        throw 'GS2_PUBLIC_ASSETS_OWNER_CONFLICT'
    }
    $actual = @($Acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
    $expected = @((New-Gs2PublicAssetsAcl $PoolSid).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
    if ($actual.Count -ne $expected.Count) { throw 'GS2_PUBLIC_ASSETS_ACL_CONFLICT' }
    foreach ($rule in $expected) {
        $matched = @($actual | Where-Object {
            $_.IdentityReference.Value -ceq $rule.IdentityReference.Value -and
            $_.FileSystemRights -eq $rule.FileSystemRights -and $_.AccessControlType -eq $rule.AccessControlType -and
            $_.InheritanceFlags -eq $rule.InheritanceFlags -and $_.PropagationFlags -eq $rule.PropagationFlags -and
            -not $_.IsInherited
        })
        if ($matched.Count -ne 1) { throw 'GS2_PUBLIC_ASSETS_ACL_CONFLICT' }
    }
}

function Initialize-Gs2PublicAssetsDirectory {
    # 父目錄由部署器先驗管理員專用ACL；本函式僅處理固定根且每層拒絕reparse。
    # 既有根不重寫或刪除；首次建立失敗保留封閉候選供診斷，不覆蓋既有公開Logo。
    param([Security.Principal.NTAccount]$PoolAccount)
    if ($PoolAccount.Value -ine 'IIS APPPOOL\GoodShepherd2Test') { throw 'GS2_PUBLIC_ASSETS_POOL_CONFLICT' }
    $path = 'C:\inetpub\GoodShepherd2Test\public-assets'
    Assert-Gs2NoReparse $path
    $poolSid = $PoolAccount.Translate([Security.Principal.SecurityIdentifier])
    if (-not (Test-Path -LiteralPath $path)) {
        [IO.Directory]::CreateDirectory($path) | Out-Null
        Set-Acl -LiteralPath $path -AclObject (New-Gs2PublicAssetsAcl $poolSid)
    }
    elseif (-not (Get-Item -LiteralPath $path -Force).PSIsContainer) { throw 'GS2_PUBLIC_ASSETS_DIRECTORY_CONFLICT' }
    Assert-Gs2PublicAssetsAcl (Get-Acl -LiteralPath $path) $poolSid
}

function Get-Gs2CrmCredential {
    # 僅精確選取已授權組織；缺項不能回退至舊組織或其他產品。純轉換不連線、不輸出設定。
    param([object]$Settings, [string]$ExpectedUrl)
    Assert-Gs2CrmUrl $ExpectedUrl
    $prefix = 'Deployment:Organizations:goodshepherd20:'
    $values = @{}
    foreach ($name in @('OrganizationUrl', 'Username', 'Password')) {
        $property = $Settings.PSObject.Properties[$prefix + $name]
        if ($null -eq $property -or $property.Value -isnot [string] -or
            [string]::IsNullOrWhiteSpace($property.Value) -or $property.Value.Length -gt 4096 -or
            $property.Value -match '[\x00-\x1f\x7f]') { throw 'GS2_CRM_CREDENTIAL_MISSING_OR_INVALID' }
        $values[$name] = $property.Value
    }
    if ($values.OrganizationUrl -cne $ExpectedUrl) { throw 'GS2_CRM_CREDENTIAL_ORGANIZATION_MISMATCH' }
    $secure = ConvertTo-SecureString -String $values.Password -AsPlainText -Force
    try { return [Management.Automation.PSCredential]::new($values.Username, $secure) }
    catch { $secure.Dispose(); throw 'GS2_CRM_CREDENTIAL_INVALID' }
}

function Assert-Gs2ChannelTokenKey {
    # 驗證公開格式規則並清零解碼候選；不把原值或格式例外附加到輸出。
    param([object]$Value)
    if ($Value -isnot [string] -or $Value.Length -ne 88) { throw 'GS2_TEST_CHANNEL_KEY_INVALID' }
    try { $decoded = [Convert]::FromBase64String($Value) }
    catch [FormatException] { throw 'GS2_TEST_CHANNEL_KEY_INVALID' }
    try {
        if ($decoded.Length -ne 64 -or [Convert]::ToBase64String($decoded) -cne $Value -or
            $Value -ceq (('A' * 86) + '==')) { throw 'GS2_TEST_CHANNEL_KEY_INVALID' }
    }
    finally { [Array]::Clear($decoded, 0, $decoded.Length) }
}

function Get-Gs2UserSecretsPaths {
    # 只接受由本站部署器建出的單一release；秘密為同一run的非網站兄弟目錄。
    # 不接受連結、任意profile或外部路徑。實際磁碟的每層ACL與reparse另由讀寫端核驗。
    param([string]$Release)
    $prefix = 'C:\inetpub\GoodShepherd2Test\releases\'
    if (-not $Release.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        $Release.Substring($prefix.Length) -cnotmatch '\A[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}\z') {
        throw 'GS2_PRIVATE_RELEASE_PATH_INVALID'
    }
    $appData = Join-Path 'C:\inetpub\GoodShepherd2Test\private-profiles' $Release.Substring($prefix.Length)
    [pscustomobject]@{
        AppData = $appData
        File = Join-Path $appData 'Microsoft\UserSecrets\SpeechMessage.GoodShepherd2.Web\secrets.json'
    }
}

function ConvertFrom-Gs2PrivateSettings {
    # 專用profile只接受CRM帳密、同組織Channel成對欄位與選用排程。返回單次命令所有的可清空候選；
    # 失敗用固定理由，不傳遞JSON本文或解析器訊息。由讀取端先限制實際檔案位元組與信任邊界。
    param([string]$Json)
    if ($Json.Length -lt 2 -or $Json.Length -gt 65536) { throw 'GS2_PRIVATE_SETTINGS_REJECTED' }
    try { $object = ConvertFrom-Json -InputObject $Json -ErrorAction Stop }
    catch { throw 'GS2_PRIVATE_SETTINGS_REJECTED' }
    if ($object -isnot [Management.Automation.PSCustomObject] -or $Json.TrimStart()[0] -cne '{') {
        throw 'GS2_PRIVATE_SETTINGS_REJECTED'
    }
    $result = @{}
    try {
        foreach ($property in $object.PSObject.Properties) {
            if ($property.Name -cnotin @('CrmConnection:Username', 'CrmConnection:Password', 'Channels:OrganizationId',
                'LineChannels:TokenKey', 'Scheduling:OrganizationId') -or $property.Value -isnot [string] -or
                [string]::IsNullOrWhiteSpace($property.Value) -or $property.Value.Length -gt 4096 -or $property.Value -match '[\x00-\x1f\x7f]') {
                throw 'GS2_PRIVATE_SETTINGS_REJECTED'
            }
            $result.Add($property.Name, $property.Value)
        }
        if (-not $result.ContainsKey('CrmConnection:Username') -or -not $result.ContainsKey('CrmConnection:Password')) {
            throw 'GS2_PRIVATE_SETTINGS_REJECTED'
        }
        $organization = [guid]::Empty
        if ($result.ContainsKey('Channels:OrganizationId')) {
            if (-not [guid]::TryParseExact($result['Channels:OrganizationId'], 'D', [ref]$organization) -or $organization -eq [guid]::Empty) {
                throw 'GS2_PRIVATE_SETTINGS_REJECTED'
            }
            Assert-Gs2ChannelTokenKey $result['LineChannels:TokenKey']
        }
        elseif ($result.ContainsKey('LineChannels:TokenKey')) { throw 'GS2_PRIVATE_SETTINGS_REJECTED' }
        if ($result.ContainsKey('Scheduling:OrganizationId') -and
            ($organization -eq [guid]::Empty -or $result['Scheduling:OrganizationId'] -cne $result['Channels:OrganizationId'])) {
            throw 'GS2_PRIVATE_SETTINGS_REJECTED'
        }
        return $result
    }
    catch { $result.Clear(); throw }
}

function Get-Gs2ChannelTokenKey {
    # 只讀與CRM同一核定測試組織的部署金鑰；無環境、舊組織或另一產品的替代來源。
    param([object]$Settings, [string]$ExpectedUrl)
    Assert-Gs2CrmUrl $ExpectedUrl
    $prefix = 'Deployment:Organizations:goodshepherd20:'
    $url = $Settings.PSObject.Properties[$prefix + 'OrganizationUrl']
    $key = $Settings.PSObject.Properties[$prefix + 'TokenKey']
    if ($null -eq $url -or $url.Value -isnot [string] -or $url.Value -cne $ExpectedUrl -or $null -eq $key) {
        throw 'GS2_TEST_CHANNEL_CONFIGURATION_MISSING'
    }
    Assert-Gs2ChannelTokenKey $key.Value
    $secure = ConvertTo-SecureString -String $key.Value -AsPlainText -Force
    try { $secure.MakeReadOnly(); return $secure }
    catch { $secure.Dispose(); throw }
}

function Get-Gs2CrmEnvironment {
    # 只讀本輪管理的鍵；回復候選僅活於單次遠端命令範圍。
    param($Variables, [string[]]$Names = @('CrmConnection__Username', 'CrmConnection__Password'))
    $snapshot = @{}
    foreach ($variable in $Variables) {
        $name = [string]$variable['name']
        if ($name -in $Names) {
            if ($snapshot.ContainsKey($name)) { throw 'GS2_CRM_ENVIRONMENT_DUPLICATE' }
            $snapshot[$name] = [string]$variable['value']
        }
    }
    return $snapshot
}

function Set-Gs2CrmEnvironment {
    # 本輪管理的鍵若在快照中缺席才移除；未選用的鍵保留且不產生管線輸出。
    param($Variables, [hashtable]$Values, [string[]]$Names = @('CrmConnection__Username', 'CrmConnection__Password'))
    foreach ($name in $Names) {
        $existing = @($Variables | Where-Object { $_['name'] -ieq $name })
        if ($existing.Count -gt 1) { throw 'GS2_CRM_ENVIRONMENT_DUPLICATE' }
        foreach ($variable in $existing) { $Variables.Remove($variable) | Out-Null }
        if ($Values.ContainsKey($name)) {
            $element = $Variables.CreateElement('add')
            $element['name'] = $name
            # Join-Path 經 PowerShell 管線可留下 PSObject；原生 IIS 的 VARIANT 輸入只接受實際字串。
            # 驗型別後明確解除包裝，不能把非字串、$null 或任意物件隱式改寫為新的池設定值。
            $value = $Values[$name]
            if ($value -isnot [string]) { throw 'GS2_CRM_ENVIRONMENT_VALUE_INVALID' }
            $element['value'] = [string]$value
            $Variables.Add($element) | Out-Null
        }
    }
}

function Test-Gs2CrmEnvironmentSnapshot {
    # 比對本輪管理的鍵；實際值只留在呼叫範圍記憶體，完成或失敗立即清除。
    param($Variables, [hashtable]$Expected, [string[]]$Names = @('CrmConnection__Username', 'CrmConnection__Password'))
    $actual = Get-Gs2CrmEnvironment $Variables -Names $Names
    try {
        if ($actual.Count -ne $Expected.Count) { return $false }
        foreach ($name in $Expected.Keys) {
            if (-not $actual.ContainsKey($name) -or $actual[$name] -cne $Expected[$name]) { return $false }
        }
        return $true
    }
    finally {
        if ($null -ne $actual) { $actual.Clear(); $actual = $null }
    }
}

function Get-Gs2AnonymousSection {
    # IIS無法解析不存在站台的location。首次安裝先建立未Commit的站台候選，才讀取本站設定。
    # 候選仍由單次ServerManager擁有；本方法本身不建立、啟動、Commit或釋放任何資源。
    param($Manager, $Site)
    if ($null -eq $Site) { return $null }
    return $Manager.GetApplicationHostConfiguration().GetSection(
        'system.webServer/security/authentication/anonymousAuthentication', 'GoodShepherd2Test')
}

function Select-Gs2Certificate {
    # 純快照選取不存取私鑰；指定指紋與自動選取共用全部條件，不以最新或名稱近似來猜測。
    param([object[]]$Candidates, [string]$Thumbprint)
    $now = [datetime]::UtcNow
    $valid = @($Candidates | Where-Object {
        $_.HasSan -and $_.HasPrivateKey -and $_.ServerAuthentication -and
        $_.NotBeforeUtc -le $now -and $_.NotAfterUtc -gt $now -and
        @($_.DnsNames | Where-Object { $_ -ieq '*.speechmessage.com.tw' }).Count -gt 0 -and
        ([string]::IsNullOrEmpty($Thumbprint) -or $_.Thumbprint -ieq $Thumbprint)
    })
    if ($valid.Count -ne 1) { throw 'GS2_CERTIFICATE_NOT_UNIQUE_OR_INVALID' }
    return $valid[0]
}

function Assert-Gs2Topology {
    # 站台名稱不是所有權證據；固定單一應用、繫結、發佈路徑與專用集區必須同時吻合。
    param([object[]]$Sites, [object]$Pool, [int[]]$ListeningPorts)
    $root = 'C:\inetpub\GoodShepherd2Test'
    $ownedBinding = $false
    foreach ($site in $Sites) {
        $own = $site.Name -ieq 'GoodShepherd2Test'
        if ($own -and ($site.ApplicationCount -ne 1 -or @($site.VirtualDirectories).Count -ne 1 -or
            @($site.Bindings).Count -ne 1)) { throw 'GS2_SITE_SHAPE_CONFLICT' }
        foreach ($binding in $site.Bindings) {
            if ($own) {
                if ($binding.Protocol -cne 'https' -or $binding.Port -ne 9443 -or
                    $binding.Information -ine '*:9443:gs2-test.speechmessage.com.tw' -or
                    $binding.SslFlags -ne 1) { throw 'GS2_BINDING_CONFLICT' }
                $ownedBinding = $true
            }
            elseif ($binding.Port -eq 9443) { throw 'GS2_PORT_CONFLICT' }
        }
        foreach ($directory in $site.VirtualDirectories) {
            $path = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($directory.PhysicalPath)).TrimEnd('\')
            if ($own) {
                $releasePrefix = $root + '\releases\'
                if ($directory.ApplicationPath -cne '/' -or $directory.Path -cne '/' -or
                    $directory.Pool -ine 'GoodShepherd2Test' -or
                    -not $path.StartsWith($releasePrefix, [StringComparison]::OrdinalIgnoreCase) -or
                    $path.Substring($releasePrefix.Length) -cnotmatch '^[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}$') {
                    throw 'GS2_CONTENT_OWNERSHIP_CONFLICT'
                }
            }
            elseif ($directory.Pool -ieq 'GoodShepherd2Test' -or $path -ieq $root -or
                $path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or
                $root.StartsWith($path + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'GS2_SHARED_POOL_OR_CONTENT_CONFLICT'
            }
        }
    }
    if ($null -ne $Pool -and ($Pool.IdentityType -ne 4 -or $Pool.Runtime -ne '' -or
        $Pool.Pipeline -ne 0 -or $Pool.Enable32Bit)) { throw 'GS2_POOL_IDENTITY_CONFLICT' }
    if ($ListeningPorts -contains 9443 -and -not $ownedBinding) { throw 'GS2_LISTENER_CONFLICT' }
}

function Assert-Gs2ArchiveName {
    # 雜湊證明傳輸完整性，但仍逐筆防止解壓越界、替代資料流與意外發佈私鑰檔案。
    param([string]$Name)
    if ([string]::IsNullOrEmpty($Name) -or $Name.Length -gt 240 -or
        $Name -match '[\\:\x00-\x1f]' -or $Name.StartsWith('/') -or $Name -match '//|(^|/)\.{1,2}(/|$)' -or
        $Name -match '(^|/)(secrets\.json|[^/]+\.(pfx|p12|pem|key|user))$' -or
        $Name -match '[ .](/|$)') { throw 'GS2_ARCHIVE_NAME_REJECTED' }
}

function Assert-Gs2NoReparse {
    # 對每個既有祖先檢查連結屬性；路徑字串位於根內仍不足以防止junction跨越信任邊界。
    param([string]$Path)
    $current = [IO.Path]::GetFullPath($Path)
    while (-not [string]::IsNullOrEmpty($current)) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'GS2_REPARSE_PATH_REJECTED' }
        }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Get-Gs2ReleaseConfigurationFingerprint {
    # 只比較本站啟動設定，最多十六份根層 JSON 加 web.config，每份最多 64 KiB。
    # 檔名與 SHA-256 成對組成指紋，避免換檔、增刪欄位或以連結迴避。內容不出現在記錄中。
    param([string]$Release, [ValidateSet('', 'Installed', 'Candidate')][string]$Cx033Role = '',
        [ValidateSet('', 'Installed', 'Candidate')][string]$G54Role = '')
    Assert-Gs2NoReparse $Release
    $settings = @(Get-ChildItem -LiteralPath $Release -Filter 'appsettings*.json' -Force | Select-Object -First 17)
    if ($settings.Count -gt 16 -or 'appsettings.json' -notin $settings.Name -or
        'appsettings.Development.json' -notin $settings.Name) { throw 'GS2_PUBLISHED_CONFIGURATION_SET_INVALID' }
    $files = @($settings) + @(Get-Item -LiteralPath (Join-Path $Release 'web.config') -Force)
    $trialFile = 'appsettings.GS2LaneA.json'
    $readyFile = 'appsettings.GS2LaneB.json'
    if ($G54Role -and @($settings | Where-Object Name -CEQ $readyFile).Count -ne 1) {
        throw 'GS2_G54_READY_CONFIGURATION_FILE_REQUIRED'
    }
    if ($Cx033Role -and @($settings | Where-Object Name -CEQ $trialFile).Count -ne 1) {
        throw 'GS2_CX033_TRIAL_CONFIGURATION_FILE_REQUIRED'
    }
    $hashes = @(foreach ($file in ($files | Sort-Object Name)) {
        if ($file.PSIsContainer -or $file.Length -gt 65536 -or $file.Length -lt 1 -or
            ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'GS2_PUBLISHED_CONFIGURATION_FILE_INVALID' }
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        if ($Cx033Role -and $file.Name -ceq $trialFile) {
            # 已核對的空 JSON 與新版僅有三個核定葉欄。位元組釘選同時拒絕重複、額外欄與錯誤型別。
            # 逐位元組同候選可安全重入。其餘檔仍依原指紋比對。
            $before = 'E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F'
            $approved = '2F3791CA46AC52F2BDFD96933C2974F3CD9506AB73B9893798EC9A5B3844BF74'
            if ($hash -cne $approved -and ($Cx033Role -cne 'Installed' -or $hash -cne $before)) {
                throw 'GS2_CX033_TRIAL_CONFIGURATION_SHA_MISMATCH'
            }
            $hash = $approved
        }
        if ($G54Role -and $file.Name -ceq $readyFile) {
            # 固定已安裝位元組與核定的兩個 loopback 來源。其餘檔仍以完整指紋逐檔檢查。
            $before = '72C2E45DA549FB3B5C951ACB594D5F2B65AC61A60EE3D935F6A7F56FB0BA29F4'
            $approved = '760161DF80E58873B384652636C100DD0D2B99B68F0428F9FCFBFEAAD7A31B42'
            if ($hash -cne $approved -and ($G54Role -cne 'Installed' -or $hash -cne $before)) {
                throw 'GS2_G54_READY_CONFIGURATION_SHA_MISMATCH'
            }
            $hash = $approved
        }
        $file.Name.ToLowerInvariant() + '=' + $hash
    })
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($hashes -join [char]10))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Assert-Gs2IntegrationCommit {
    # 只核對固定整合分支與遠端 HEAD。編譯前及封包後重驗，避免待驗工作樹內容混入套件。
    param([string]$Repository, [string]$Commit)
    $branchName = '1.0.2.0.ImpletementGoodShepherd2.0.worktree'
    $branch = & git -C $Repository branch --show-current
    if ($LASTEXITCODE -ne 0 -or $branch -cne $branchName) { throw 'GS2_INTEGRATION_BRANCH_REQUIRED' }
    $head = & git -C $Repository rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cne $Commit) { throw 'GS2_INTEGRATION_HEAD_MISMATCH' }
    $dirty = & git -C $Repository status --porcelain=v1
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'GS2_INTEGRATION_TREE_NOT_CLEAN' }
    $reference = 'refs/heads/' + $branchName
    $remote = & git -C $Repository ls-remote --exit-code origin $reference 2>$null
    if ($LASTEXITCODE -ne 0 -or $remote -cne ($Commit + [char]9 + $reference)) { throw 'GS2_INTEGRATION_REMOTE_MISMATCH' }
}

Assert-Gs2CrmUrl $CrmServerUrl
$configurationOverrides = @('CertificateThumbprint', 'CrmServerUrl', 'TestOrganizationId', 'EnableTestScheduling', 'EnableDevEnrollment')
$requestedOverrides = @($configurationOverrides | Where-Object { $PSBoundParameters.ContainsKey($_) })
if ((($ApplyCx033TrialValues -or $ApplyG54ReadySources) -and -not $PreserveConfiguration) -or
    ($ApplyCx033TrialValues -and $ApplyG54ReadySources) -or
    [bool]$PreserveConfiguration -ne $PSBoundParameters.ContainsKey('ExpectedCommit') -or
    ($PreserveConfiguration -and ($ComputerName -notin @('D365APP01', '192.168.50.20') -or $requestedOverrides.Count -ne 0))) {
    throw 'GS2_PRESERVE_CONFIGURATION_ARGUMENTS_REJECTED'
}
$testChannelsRequested = $TestOrganizationId -ne [guid]::Empty
if (($PSBoundParameters.ContainsKey('TestOrganizationId') -and -not $testChannelsRequested) -or
    ($EnableTestScheduling -and -not $testChannelsRequested)) { throw 'GS2_TEST_ORGANIZATION_REQUIRED' }
if ($testChannelsRequested -and $ComputerName -notin @('D365APP01', '192.168.50.20')) {
    throw 'GS2_TEST_CHANNEL_MANAGEMENT_TARGET_REJECTED'
}
$plan = [pscustomobject][ordered]@{
    Mode = 'DryRun'
    SiteName = 'GoodShepherd2Test'
    ApplicationPool = 'GoodShepherd2Test'
    ExpectedMachine = 'D365APP01'
    Port = 9443
    HostName = 'gs2-test.speechmessage.com.tw'
    ContentRoot = 'C:\inetpub\GoodShepherd2Test'
    Environment = 'Development'
    PlatformAuthentication = 'WindowsIntegrated;Encrypted;CertificateValidated'
    BackupRequired = $true
    RemoteValidation = 'Pending'
    TestChannelsRequested = $testChannelsRequested
    TestSchedulingRequested = [bool]$EnableTestScheduling
    PreserveConfiguration = [bool]$PreserveConfiguration
    ApplyCx033TrialValues = [bool]$ApplyCx033TrialValues
    ApplyG54ReadySources = [bool]$ApplyG54ReadySources
    ExpectedCommit = $ExpectedCommit
}
if (-not $Apply -or $WhatIfPreference) { return $plan }
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'GS2_APPLY_REQUIRES_POWERSHELL_7' }
if (-not $PSCmdlet.ShouldProcess('D365APP01/GoodShepherd2Test:9443', 'Publish and deploy isolated test site')) { return $plan }

$runId = [datetime]::UtcNow.ToString('yyyyMMddTHHmmssZ', [Globalization.CultureInfo]::InvariantCulture) + '-' + [guid]::NewGuid().ToString('N')
$session = $null
$crmCredential = $null
$channelTokenKey = $null
$phase = 'Publish'

# 純驗證函式的來源只來自本檔固定函式，不接受外部程式碼；遠端與離線測試共用相同拒絕規則。
$validatorSources = @(
    'function Initialize-Gs2PublicAssetsDirectory {' + ${function:Initialize-Gs2PublicAssetsDirectory}.ToString() + '}'
    'function New-Gs2PublicAssetsAcl {' + ${function:New-Gs2PublicAssetsAcl}.ToString() + '}'
    'function Assert-Gs2PublicAssetsAcl {' + ${function:Assert-Gs2PublicAssetsAcl}.ToString() + '}'
    'function Assert-Gs2CrmUrl {' + ${function:Assert-Gs2CrmUrl}.ToString() + '}'
    'function Select-Gs2Certificate {' + ${function:Select-Gs2Certificate}.ToString() + '}'
    'function Assert-Gs2Topology {' + ${function:Assert-Gs2Topology}.ToString() + '}'
    'function Assert-Gs2ArchiveName {' + ${function:Assert-Gs2ArchiveName}.ToString() + '}'
    'function Assert-Gs2NoReparse {' + ${function:Assert-Gs2NoReparse}.ToString() + '}'
    'function Assert-Gs2ChannelTokenKey {' + ${function:Assert-Gs2ChannelTokenKey}.ToString() + '}'
    'function Get-Gs2UserSecretsPaths {' + ${function:Get-Gs2UserSecretsPaths}.ToString() + '}'
    'function ConvertFrom-Gs2PrivateSettings {' + ${function:ConvertFrom-Gs2PrivateSettings}.ToString() + '}'
    'function Get-Gs2CrmEnvironment {' + ${function:Get-Gs2CrmEnvironment}.ToString() + '}'
    'function Set-Gs2CrmEnvironment {' + ${function:Set-Gs2CrmEnvironment}.ToString() + '}'
    'function Test-Gs2CrmEnvironmentSnapshot {' + ${function:Test-Gs2CrmEnvironmentSnapshot}.ToString() + '}'
    'function Get-Gs2AnonymousSection {' + ${function:Get-Gs2AnonymousSection}.ToString() + '}'
    'function Get-Gs2ReleaseConfigurationFingerprint {' + ${function:Get-Gs2ReleaseConfigurationFingerprint}.ToString() + '}'
)

$remoteDeployment = {
    param([string]$Stage, [string]$Id, [string]$Thumbprint, [string]$PackageHash, [string[]]$Validators,
        [Management.Automation.PSCredential]$CrmCredential, [Security.SecureString]$ChannelTokenKey,
        [guid]$TestOrganizationId = [guid]::Empty, [bool]$EnableTestScheduling = $false,
        [bool]$PreserveConfiguration = $false, [string]$ExpectedCommit = '', [bool]$ApplyCx033TrialValues = $false,
        [bool]$ApplyG54ReadySources = $false)
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    # 每次遠端呼叫都重新驗證身分，不能把IP或前一次查詢視為永久授權。
    if ([Environment]::MachineName -ine 'D365APP01') { throw 'GS2_MACHINE_IDENTITY_REJECTED' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'GS2_REMOTE_ADMIN_REQUIRED'
        }
    }
    finally { $identity.Dispose() }
    foreach ($source in $Validators) { . ([scriptblock]::Create($source)) }
    if ($Stage -notin @('Prepare', 'Commit') -or $Id -cnotmatch '^[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}$') {
        throw 'GS2_REMOTE_INPUT_REJECTED'
    }
    if ((($ApplyCx033TrialValues -or $ApplyG54ReadySources) -and -not $PreserveConfiguration) -or
        ($ApplyCx033TrialValues -and $ApplyG54ReadySources)) {
        throw 'GS2_PRESERVE_CONFIGURATION_ARGUMENTS_REJECTED'
    }
    if ($PreserveConfiguration -and ($ExpectedCommit -cnotmatch '\A[0-9a-f]{40}\z' -or
        $null -ne $CrmCredential -or $null -ne $ChannelTokenKey -or
        $TestOrganizationId -ne [guid]::Empty -or $EnableTestScheduling -or $Thumbprint)) {
        throw 'GS2_PRESERVE_CONFIGURATION_ARGUMENTS_REJECTED'
    }
    if ($Stage -eq 'Commit' -and -not $PreserveConfiguration -and $null -eq $CrmCredential) {
        throw 'GS2_CRM_CREDENTIAL_REQUIRED'
    }
    $root = 'C:\inetpub\GoodShepherd2Test'
    $release = Join-Path $root ('releases\' + $Id)
    $package = Join-Path $root ('packages\' + $Id + '.zip')
    $record = Join-Path $root ('records\' + $Id + '.json')
    $backupName = $Id + '.json'
    $privatePaths = Get-Gs2UserSecretsPaths $release
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $manager = $null
    $lock = $null
    $previous = $null
    $previousCrmEnvironment = $null
    $candidateEnvironment = $null
    $candidateSettings = $null
    $candidateSecretsJson = $null
    $ownedEnvironmentKeys = @('APPDATA', 'CrmConnection__Username', 'CrmConnection__Password', 'Channels__OrganizationId',
        'LineChannels__TokenKey', 'Scheduling__OrganizationId')
    $testChannelsRequested = $TestOrganizationId -ne [guid]::Empty
    $changed = $false
    $committed = $false
    $hasRecord = $false
    $rollback = 'NotRequired'
    $remotePhase = 'Preflight'
    $recordData = [ordered]@{ RunId=$Id; Backup=''; Phase=$remotePhase; Result='Pending'; Rollback=$rollback }

    function Set-Gs2NewAdministrativeOwner {
        # 只用於本命令獨占新建的受限檔案或目錄；子項的建立者可能是當次管理員個人SID。
        # 固定Administrators為長期owner，維護會話結束後不把ACL修改權留給帳號本身。
        param([string]$Path)
        $acl = Get-Acl -LiteralPath $Path
        $owner = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne $owner.Value) {
            $acl.SetOwner($owner)
            Set-Acl -LiteralPath $Path -AclObject $acl
        }
    }

    function Assert-Gs2PrivateDirectoryAcl {
        # 所有權標記不能取代實際ACL；非管理員可寫父目錄時，雜湊後仍可能遭替換，必須拒絕。
        param([string]$Path)
        $acl = Get-Acl -LiteralPath $Path
        if (-not $acl.AreAccessRulesProtected -or
            $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-18', 'S-1-5-32-544')) {
            throw 'GS2_PRIVATE_DIRECTORY_OWNER_CONFLICT'
        }
        foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and
                $rule.IdentityReference.Value -notin @('S-1-5-18', 'S-1-5-32-544')) {
                throw 'GS2_PRIVATE_DIRECTORY_ACL_CONFLICT'
            }
        }
    }

    function New-Gs2PrivateDirectory {
        # 僅全新目錄套用封閉ACL，既有目錄不藉部署放寬權限；唯一寫入者為管理員與系統。
        param([string]$Path)
        Assert-Gs2NoReparse $Path
        if (-not (Test-Path -LiteralPath $Path)) {
            $directory = [IO.Directory]::CreateDirectory($Path)
            $acl = New-Object Security.AccessControl.DirectorySecurity
            $acl.SetAccessRuleProtection($true, $false)
            $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
            foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
                $rule = New-Object Security.AccessControl.FileSystemAccessRule(
                    [Security.Principal.SecurityIdentifier]::new($sid),
                    [Security.AccessControl.FileSystemRights]::FullControl,
                    [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
                    [Security.AccessControl.PropagationFlags]::None,
                    [Security.AccessControl.AccessControlType]::Allow)
                $acl.AddAccessRule($rule)
            }
            Set-Acl -LiteralPath $directory.FullName -AclObject $acl
        }
        elseif (-not (Get-Item -LiteralPath $Path -Force).PSIsContainer) { throw 'GS2_DIRECTORY_CONFLICT' }
        Assert-Gs2PrivateDirectoryAcl $Path
    }

    function Assert-Gs2ProfileAccess {
        # 工作者只有讀取執行；父目錄拒絕reparse，最內層每個讀取點也核對實際ACL及非目錄型別。
        # 只接受本站pool的SID；新檔於已保護的目錄內建立，避免先寫明文再收緊權限的窗口。
        param([string]$Path, [Security.Principal.SecurityIdentifier]$PoolSid, [switch]$Directory, [switch]$Protected)
        Assert-Gs2NoReparse $Path
        $item = Get-Item -LiteralPath $Path -Force
        $acl = Get-Acl -LiteralPath $Path
        if ($item.PSIsContainer -ne [bool]$Directory -or $acl.AreAccessRulesProtected -ne [bool]$Protected -or
            $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-18', 'S-1-5-32-544')) {
            throw 'GS2_PRIVATE_PROFILE_OWNER_CONFLICT'
        }
        $actual = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
        if ($actual.Count -ne 3) { throw 'GS2_PRIVATE_PROFILE_ACL_CONFLICT' }
        foreach ($sid in @('S-1-5-18', 'S-1-5-32-544', $PoolSid.Value)) {
            $rights = [Security.AccessControl.FileSystemRights]::FullControl
            if ($sid -ceq $PoolSid.Value) {
                $rights = [Security.AccessControl.FileSystemRights]'ReadAndExecute, Synchronize'
            }
            $inheritance = [Security.AccessControl.InheritanceFlags]::None
            if ($Directory) { $inheritance = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit' }
            $matches = @($actual | Where-Object {
                $_.IdentityReference.Value -ceq $sid -and $_.FileSystemRights -eq $rights -and
                $_.AccessControlType -eq 'Allow' -and $_.IsInherited -ne [bool]$Protected -and
                $_.InheritanceFlags -eq $inheritance -and $_.PropagationFlags -eq 'None'
            })
            if ($matches.Count -ne 1) { throw 'GS2_PRIVATE_PROFILE_ACL_CONFLICT' }
        }
    }

    function Write-Gs2PrivateText {
        # 呼叫端是已驗私有目錄的唯一寫入者；只在新版本執行獨占寫入，最多64 KiB。
        # 成功先flush並關閉，再以嚴格UTF-8讀回；記憶體位元組即時清零，內容不進輸出或例外。
        param([string]$Path, [string]$Text)
        Assert-Gs2NoReparse $Path
        $encoding = [Text.UTF8Encoding]::new($false, $true)
        if ($Text.Length -lt 1 -or $Text.Length -gt 65536 -or $encoding.GetByteCount($Text) -gt 65536) {
            throw 'GS2_PRIVATE_FILE_SIZE_REJECTED'
        }
        $bytes = $encoding.GetBytes($Text)
        try {
            $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) }
            finally { $stream.Dispose() }
            Set-Gs2NewAdministrativeOwner $Path
            if ((Get-Item -LiteralPath $Path).Length -ne $bytes.Length -or [IO.File]::ReadAllText($Path, $encoding) -cne $Text) {
                throw 'GS2_PRIVATE_FILE_READBACK_FAILED'
            }
        }
        finally { [Array]::Clear($bytes, 0, $bytes.Length) }
    }

    function Read-Gs2PrivateProfile {
        # 只讀由先前本站release推導的路徑；不接受外部設定檔。全鏈核驗後才讀有界UTF-8。
        param($Paths, [Security.Principal.SecurityIdentifier]$PoolSid)
        Assert-Gs2ProfileAccess $Paths.AppData $PoolSid -Directory -Protected
        $directory = [IO.Path]::GetDirectoryName($Paths.File)
        while ($directory -ine $Paths.AppData) {
            if ([string]::IsNullOrEmpty($directory) -or -not $directory.StartsWith($Paths.AppData + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'GS2_PRIVATE_RELEASE_PATH_INVALID'
            }
            Assert-Gs2ProfileAccess $directory $PoolSid -Directory
            $directory = [IO.Path]::GetDirectoryName($directory)
        }
        Assert-Gs2ProfileAccess $Paths.File $PoolSid
        $size = (Get-Item -LiteralPath $Paths.File).Length
        if ($size -lt 2 -or $size -gt 65536) { throw 'GS2_PRIVATE_FILE_SIZE_REJECTED' }
        return [IO.File]::ReadAllText($Paths.File, [Text.UTF8Encoding]::new($false, $true))
    }

    function Initialize-Gs2PrivateProfile {
        # APPDATA為不可變版本；集區沒有寫文件、修改ACL或修改其他版本的權限。
        # 中途失敗保留未啟用候選在受限目錄供查核；部署鎖與保留上限限制累積，回復按舊指標。
        param($Paths, [Security.Principal.SecurityIdentifier]$PoolSid, [string]$Json)
        if (Test-Path -LiteralPath $Paths.AppData) { throw 'GS2_PRIVATE_PROFILE_ALREADY_EXISTS' }
        New-Gs2PrivateDirectory $Paths.AppData
        $acl = Get-Acl -LiteralPath $Paths.AppData
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $PoolSid, [Security.AccessControl.FileSystemRights]::ReadAndExecute,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
            [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $Paths.AppData -AclObject $acl
        Assert-Gs2ProfileAccess $Paths.AppData $PoolSid -Directory -Protected
        $directory = $Paths.AppData
        foreach ($name in @('Microsoft', 'UserSecrets', 'SpeechMessage.GoodShepherd2.Web')) {
            $directory = Join-Path $directory $name
            [IO.Directory]::CreateDirectory($directory) | Out-Null
            Set-Gs2NewAdministrativeOwner $directory
            Assert-Gs2ProfileAccess $directory $PoolSid -Directory
        }
        Write-Gs2PrivateText $Paths.File $Json
        if ((Read-Gs2PrivateProfile $Paths $PoolSid) -cne $Json) { throw 'GS2_PRIVATE_PROFILE_READBACK_FAILED' }
    }

    function Backup-Gs2Iis {
        # 只保存本工具會變動的本站IIS設定與原執行狀態，包含舊環境鍵的存在性。
        # 系統與管理員才可讀；可能含既有CRM環境值，故不使用全機原生備份，也不把路徑內容混入公開紀錄。
        param([Collections.IDictionary]$State, [hashtable]$Environment, [string]$AnonymousUserName)
        $snapshot = [ordered]@{ RunId=$Id; Previous=$State; PoolEnvironment=$Environment; AnonymousUserName=$AnonymousUserName }
        $path = Join-Path $root ('iis-snapshots\' + $backupName)
        Write-Gs2PrivateText $path (($snapshot | ConvertTo-Json -Depth 5 -Compress) + [char]13 + [char]10)
        $acl = Get-Acl -LiteralPath $path
        $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne 'S-1-5-32-544' -or $rules.Count -ne 2) {
            throw 'GS2_PRIVATE_SNAPSHOT_ACL_CONFLICT'
        }
        foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
            if (@($rules | Where-Object { $_.IdentityReference.Value -eq $sid -and $_.IsInherited -and
                $_.AccessControlType -eq 'Allow' -and $_.FileSystemRights -eq 'FullControl' }).Count -ne 1) {
                throw 'GS2_PRIVATE_SNAPSHOT_ACL_CONFLICT'
            }
        }
    }

    function Assert-Gs2EnvironmentSources {
        # ASP.NET Core的環境設定可覆寫User Secrets；拒絕機器／IIS預設的相同鍵及其他拼法。
        # 機器APPDATA不含本站設定，由本池固定覆寫；其他鍵只核對名稱，不輸出任何值。
        param($Manager, $Pool)
        $defaultKeys = @($Manager.ApplicationPoolDefaults.GetCollection('environmentVariables') | ForEach-Object { [string]$_['name'] })
        $machineKeys = @([Environment]::GetEnvironmentVariables('Machine').Keys)
        foreach ($name in ($defaultKeys + $machineKeys)) {
            $normalized = ($name -replace '^(ASPNETCORE_|DOTNET_)', '').Replace(':', '__')
            if ($normalized -ne 'APPDATA' -and $normalized -in $ownedEnvironmentKeys) { throw 'GS2_INHERITED_CONFIGURATION_CONFLICT' }
        }
        if ($null -ne $Pool) {
            foreach ($entry in $Pool.GetCollection('environmentVariables')) {
                $name = [string]$entry['name']
                $normalized = ($name -replace '^(ASPNETCORE_|DOTNET_)', '').Replace(':', '__')
                if ($normalized -in $ownedEnvironmentKeys -and $name -notin $ownedEnvironmentKeys) {
                    throw 'GS2_POOL_CONFIGURATION_ALIAS_CONFLICT'
                }
            }
        }
    }

    function Resolve-Gs2ExistingProfile {
        # 跨版本指標只接受目前正常發佈的受限收據所記載來源，不接收呼叫端路徑。
        param([string]$PreviousRelease, [hashtable]$Environment)
        if ([string]::IsNullOrEmpty($PreviousRelease)) { throw 'GS2_PREVIOUS_PROFILE_WITHOUT_RELEASE' }
        $paths = Get-Gs2UserSecretsPaths $PreviousRelease
        if ($Environment.Count -ne 1 -or -not $Environment.ContainsKey('APPDATA')) {
            throw 'GS2_PREVIOUS_PROFILE_SOURCE_CONFLICT'
        }
        if ($Environment.APPDATA -ceq $paths.AppData) { return $paths }
        $prefix = 'C:\inetpub\GoodShepherd2Test\private-profiles\'
        if (-not ([string]$Environment.APPDATA).StartsWith($prefix, [StringComparison]::Ordinal) -or
            ([string]$Environment.APPDATA).Substring($prefix.Length) -cnotmatch '\A[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}\z') {
            throw 'GS2_PREVIOUS_PROFILE_SOURCE_CONFLICT'
        }
        $previousId = Split-Path -Leaf $PreviousRelease
        $receiptPath = Join-Path $root ('records\' + $previousId + '.json')
        Assert-Gs2NoReparse $receiptPath
        Assert-Gs2PrivateDirectoryAcl (Split-Path -Parent $receiptPath)
        if (-not (Test-Path -LiteralPath $receiptPath -PathType Leaf) -or
            (Get-Item -LiteralPath $receiptPath).Length -gt 4096) { throw 'GS2_PRESERVED_PROFILE_RECEIPT_REQUIRED' }
        $receipt = [IO.File]::ReadAllText($receiptPath) | ConvertFrom-Json
        $source = $receipt.PSObject.Properties['ProfileRelease']
        if ($receipt.RunId -cne $previousId -or $receipt.Phase -cne 'Completed' -or $receipt.Result -cne 'LivenessPassed' -or
            $null -eq $source -or $source.Value -cnotmatch '\A[0-9]{8}T[0-9]{6}Z-[a-f0-9]{32}\z') {
            throw 'GS2_PRESERVED_PROFILE_RECEIPT_REJECTED'
        }
        $paths = Get-Gs2UserSecretsPaths (Join-Path (Split-Path -Parent $PreviousRelease) $source.Value)
        if ($Environment.APPDATA -cne $paths.AppData) { throw 'GS2_PREVIOUS_PROFILE_SOURCE_CONFLICT' }
        return $paths
    }

    function Get-Gs2ProfileCandidate {
        # 預設重跑只從已驗本站上一版保留目錄與排程。若新交接的組織和已保存的不同，拒絕拼接。
        # CRM帳密本次固定由部署User Secrets提供；不沿用IIS舊值或提升其他pool權限。
        param([string]$PreviousRelease, [hashtable]$Environment, [Security.Principal.NTAccount]$PoolAccount)
        $candidate = @{}
        try {
            if ($Environment.ContainsKey('APPDATA')) {
                $priorPaths = Resolve-Gs2ExistingProfile $PreviousRelease $Environment
                $candidate = ConvertFrom-Gs2PrivateSettings (Read-Gs2PrivateProfile $priorPaths (
                    $PoolAccount.Translate([Security.Principal.SecurityIdentifier])))
            }
            elseif ($Environment.ContainsKey('Channels__OrganizationId') -or $Environment.ContainsKey('LineChannels__TokenKey') -or
                $Environment.ContainsKey('Scheduling__OrganizationId')) {
                throw 'GS2_LEGACY_CHANNEL_CONFIGURATION_CONFLICT'
            }
            $candidate['CrmConnection:Username'] = $CrmCredential.UserName
            $candidate['CrmConnection:Password'] = $CrmCredential.GetNetworkCredential().Password
            if ($testChannelsRequested) {
                $idText = $TestOrganizationId.ToString('D')
                if ($candidate.ContainsKey('Channels:OrganizationId') -and $candidate['Channels:OrganizationId'] -cne $idText) {
                    throw 'GS2_TEST_ORGANIZATION_CHANGE_REJECTED'
                }
                $candidate['Channels:OrganizationId'] = $idText
                $candidate['LineChannels:TokenKey'] = [Net.NetworkCredential]::new('', $ChannelTokenKey).Password
            }
            if ($EnableTestScheduling) { $candidate['Scheduling:OrganizationId'] = $TestOrganizationId.ToString('D') }
            return $candidate
        }
        catch { $candidate.Clear(); throw }
    }

    function Get-Gs2Topology {
        # 只投影判斷所有權必要的IIS中繼資料，絕不讀取集區密碼、連線字串或其他站台設定內容。
        param($Manager)
        $sites = @(foreach ($site in $Manager.Sites) {
            $directories = @(foreach ($app in $site.Applications) {
                foreach ($dir in $app.VirtualDirectories) {
                    [pscustomobject]@{ ApplicationPath=$app.Path; Path=$dir.Path; Pool=$app.ApplicationPoolName; PhysicalPath=$dir.PhysicalPath }
                }
            })
            $bindings = @(foreach ($binding in $site.Bindings) {
                $port = -1
                $sslFlags = 0
                if ($binding.Protocol -in @('http', 'https')) { $port = $binding.EndPoint.Port }
                if ($binding.Protocol -eq 'https') { $sslFlags = [int]$binding.SslFlags }
                [pscustomobject]@{ Protocol=$binding.Protocol; Port=$port; Information=$binding.BindingInformation; SslFlags=$sslFlags }
            })
            [pscustomobject]@{ Name=$site.Name; ApplicationCount=$site.Applications.Count; VirtualDirectories=$directories; Bindings=$bindings }
        })
        $pool = $Manager.ApplicationPools['GoodShepherd2Test']
        $poolState = $null
        if ($null -ne $pool) {
            $poolState = [pscustomobject]@{
                IdentityType=[int]$pool.ProcessModel.IdentityType; Runtime=$pool.ManagedRuntimeVersion
                Pipeline=[int]$pool.ManagedPipelineMode; Enable32Bit=$pool.Enable32BitAppOnWin64
            }
        }
        $ports = @([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() | ForEach-Object Port)
        Assert-Gs2Topology $sites $poolState $ports
    }

    function Get-Gs2Certificate {
        # 憑證物件只活在本次讀取；回傳雜湊與純值後全部Dispose，不存取或匯出私鑰。
        $certificates = @(Get-ChildItem -LiteralPath 'Cert:\LocalMachine\My')
        try {
            $snapshots = @(foreach ($cert in $certificates) {
                $eku = @($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
                $serverAuth = $false
                if ($eku.Count -eq 1) {
                    $serverAuth = @($eku[0].EnhancedKeyUsages | Where-Object { $_.Value -eq '1.3.6.1.5.5.7.3.1' }).Count -gt 0
                }
                [pscustomobject]@{
                    Thumbprint=$cert.Thumbprint; Hash=$cert.GetCertHash()
                    HasSan=(@($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' }).Count -eq 1)
                    DnsNames=@($cert.DnsNameList | ForEach-Object { $_.Unicode })
                    HasPrivateKey=$cert.HasPrivateKey; ServerAuthentication=$serverAuth
                    NotBeforeUtc=$cert.NotBefore.ToUniversalTime(); NotAfterUtc=$cert.NotAfter.ToUniversalTime()
                }
            })
            return (Select-Gs2Certificate $snapshots $Thumbprint)
        }
        finally { foreach ($cert in $certificates) { $cert.Dispose() } }
    }

    function Wait-Gs2PoolStopped {
        # 停止與排空有三十秒上限；每次取得的管理器立即Dispose，不把狀態輪詢變成常駐工作。
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            $probe = New-Object Microsoft.Web.Administration.ServerManager
            try {
                $pool = $probe.ApplicationPools['GoodShepherd2Test']
                if ($null -eq $pool -or ($pool.State.ToString() -eq 'Stopped' -and $pool.WorkerProcesses.Count -eq 0)) { return }
            }
            finally { $probe.Dispose() }
            Start-Sleep -Milliseconds 250
        } while ($watch.Elapsed.TotalSeconds -lt 30)
        throw 'GS2_POOL_DRAIN_TIMEOUT'
    }

    function Invoke-Gs2StrictLiveness {
        # IIS首次要求才啟動ANCM；實機HTTPERR證明原20秒要求已Connection_Dropped後，ANCM才成功啟動。
        # 每次保留相同SNI、Host、嚴格憑證及20秒硬期限，只有28／000容許下一次同步觀測。
        # 三次為最多60秒的有界啟動檢查，不重送部署、不更動IIS設定；任何非200／TLS錯誤立即回復。
        # Record只屬本次部署，安全純值供失敗記錄；不保留curl本文、原始錯誤、credential或process。
        param([Parameter(Mandatory)][Collections.IDictionary]$Record, [switch]$Readiness)
        $probe = if ($Readiness) { 'Readiness' } else { 'Liveness' }
        $url = if ($Readiness) { 'https://gs2-test.speechmessage.com.tw:9443/health/ready' } else { 'https://gs2-test.speechmessage.com.tw:9443/health/live' }
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            $status = & curl.exe --silent --noproxy '*' --connect-timeout 5 --max-time 20 --resolve 'gs2-test.speechmessage.com.tw:9443:127.0.0.1' --output NUL --write-out '%{http_code}' $url 2>$null
            $exitCode = $LASTEXITCODE
            $Record[$probe + 'Attempts'] = $attempt
            $Record[$probe + 'ExitCode'] = $exitCode
            $Record[$probe + 'HttpStatus'] = 'invalid'
            if ($status -is [string] -and $status -cmatch '\A[0-9]{3}\z') {
                $Record[$probe + 'HttpStatus'] = $status
            }
            if ($exitCode -eq 0 -and $status -is [string] -and $status -ceq '200') { return }
            if ($exitCode -ne 28 -or $status -isnot [string] -or $status -cne '000') { break }
        }
        if ($Readiness) { throw 'GS2_STRICT_READINESS_FAILED' }
        throw 'GS2_STRICT_LIVENESS_FAILED'
    }

    function Write-Gs2Record {
        # 僅固定階段、型別、路徑與雜湊，無例外訊息或其他站台資料；紀錄與套件受管理員ACL保護。
        param([object]$Data)
        Assert-Gs2NoReparse $record
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($Data | ConvertTo-Json -Depth 5) + "`r`n")
        $stream = [IO.File]::Open($record, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) }
        finally { $stream.Dispose() }
    }

    try {
        if ($testChannelsRequested -ne ($null -ne $ChannelTokenKey) -or
            ($EnableTestScheduling -and -not $testChannelsRequested) -or
            ($Stage -eq 'Prepare' -and $testChannelsRequested)) { throw 'GS2_TEST_CHANNEL_INPUT_REJECTED' }
        Assert-Gs2NoReparse $root
        if (-not (Test-Path -LiteralPath $appcmd -PathType Leaf)) { throw 'GS2_IIS_NOT_INSTALLED' }
        Add-Type -Path (Join-Path $env:windir 'System32\inetsrv\Microsoft.Web.Administration.dll')
        $manager = New-Object Microsoft.Web.Administration.ServerManager
        Get-Gs2Topology $manager
        $certificate = Get-Gs2Certificate
        $globalModules = $manager.GetApplicationHostConfiguration().GetSection('system.webServer/globalModules').GetCollection()
        if (@($globalModules | Where-Object { $_.GetAttributeValue('name') -eq 'AspNetCoreModuleV2' }).Count -ne 1) {
            throw 'GS2_HOSTING_BUNDLE_REQUIRED'
        }
        if ($null -eq (Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue)) {
            throw 'GS2_CURL_REQUIRED_FOR_STRICT_LOCAL_TLS_PROBE'
        }
        $marker = Join-Path $root '.deployment-owner'
        if (Test-Path -LiteralPath $root) {
            Assert-Gs2NoReparse $marker
            Assert-Gs2PrivateDirectoryAcl $root
            if (-not (Test-Path -LiteralPath $marker -PathType Leaf) -or
                (Get-Item -LiteralPath $marker).Length -gt 128 -or
                [IO.File]::ReadAllText($marker) -cne "GoodShepherd2Test/D365APP01/v1`r`n") {
                throw 'GS2_ROOT_OWNERSHIP_CONFLICT'
            }
        }
        # 封閉證據根與獨占鎖不變更IIS；上傳前保留槽位，切換前才保存最新的本站回復快照。
        New-Gs2PrivateDirectory $root
        if (-not (Test-Path -LiteralPath $marker)) {
            $markerStream = [IO.File]::Open($marker, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try {
                $bytes = [Text.Encoding]::ASCII.GetBytes("GoodShepherd2Test/D365APP01/v1`r`n")
                $markerStream.Write($bytes, 0, $bytes.Length)
                $markerStream.Flush($true)
            }
            finally { $markerStream.Dispose() }
        }
        foreach ($name in @('releases', 'packages', 'records', 'private-profiles', 'iis-snapshots')) {
            New-Gs2PrivateDirectory (Join-Path $root $name)
        }
        Assert-Gs2NoReparse (Join-Path $root 'deployment.lock')
        $lock = [IO.File]::Open((Join-Path $root 'deployment.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        foreach ($name in @('releases', 'packages', 'records', 'private-profiles', 'iis-snapshots')) {
            $retained = @(Get-ChildItem -LiteralPath (Join-Path $root $name) -Force | Select-Object -First 21).Count
            if ($retained -gt 20 -or ($Stage -eq 'Prepare' -and $retained -ge 20)) { throw 'GS2_RETENTION_LIMIT_ARCHIVE_EVIDENCE_FIRST' }
        }
        if ($Stage -eq 'Prepare') {
            if ((Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath $record)) { throw 'GS2_PACKAGE_ALREADY_EXISTS' }
            $recordData.PreserveConfiguration = $PreserveConfiguration
            $recordData.ApplyCx033TrialValues = $ApplyCx033TrialValues
            $recordData.ApplyG54ReadySources = $ApplyG54ReadySources
            $recordData.SourceCommit = $ExpectedCommit
            # 鎖內先保留記錄槽再允許上傳，並行Prepare也不能超過二十次證據上限。
            $recordData.Phase = 'Prepared'
            $recordData.Result = 'PendingTransfer'
            Write-Gs2Record $recordData
            $hasRecord = $true
            return [pscustomobject]@{ PackagePath=$package }
        }
        Assert-Gs2NoReparse $record
        if (-not (Test-Path -LiteralPath $record -PathType Leaf) -or (Get-Item -LiteralPath $record).Length -gt 4096) {
            throw 'GS2_DEPLOYMENT_RESERVATION_MISSING'
        }
        $reservation = [IO.File]::ReadAllText($record) | ConvertFrom-Json
        # 舊版 Prepare 無旗標且只能以嚴格原模式提交；新例外要求同一次 Prepare 已明確綁定。
        $preparedTrialOption = $reservation.PSObject.Properties['ApplyCx033TrialValues']
        $preparedReadyOption = $reservation.PSObject.Properties['ApplyG54ReadySources']
        if ($reservation.RunId -cne $Id -or $reservation.Phase -cne 'Prepared' -or $reservation.Result -cne 'PendingTransfer' -or
            $reservation.PreserveConfiguration -isnot [bool] -or $reservation.PreserveConfiguration -ne $PreserveConfiguration -or
            $reservation.SourceCommit -cne $ExpectedCommit -or
            ($null -eq $preparedReadyOption -and $ApplyG54ReadySources) -or
            ($null -ne $preparedReadyOption -and
                ($preparedReadyOption.Value -isnot [bool] -or $preparedReadyOption.Value -ne $ApplyG54ReadySources)) -or
            ($null -eq $preparedTrialOption -and $ApplyCx033TrialValues) -or
            ($null -ne $preparedTrialOption -and
                ($preparedTrialOption.Value -isnot [bool] -or $preparedTrialOption.Value -ne $ApplyCx033TrialValues))) {
            throw 'GS2_DEPLOYMENT_RESERVATION_INVALID'
        }
        $hasRecord = $true
        $remotePhase = 'Package'
        Assert-Gs2NoReparse $package
        if ($PackageHash -cnotmatch '^[A-Fa-f0-9]{64}$' -or
            -not (Test-Path -LiteralPath $package -PathType Leaf) -or
            (Get-Item -LiteralPath $package).Length -gt 536870912 -or
            (Test-Path -LiteralPath $release) -or (Test-Path -LiteralPath $privatePaths.AppData)) { throw 'GS2_PACKAGE_REJECTED' }
        Add-Type -AssemblyName System.IO.Compression
        $archiveStream = [IO.File]::Open($package, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actualHash = [BitConverter]::ToString($sha.ComputeHash($archiveStream)).Replace('-', '') }
            finally { $sha.Dispose() }
            if ($actualHash -ine $PackageHash) { throw 'GS2_PACKAGE_HASH_MISMATCH' }
            $archiveStream.Position = 0
            $archive = [IO.Compression.ZipArchive]::new($archiveStream, [IO.Compression.ZipArchiveMode]::Read, $true)
            try {
                if ($archive.Entries.Count -eq 0 -or $archive.Entries.Count -gt 4096) { throw 'GS2_PACKAGE_ENTRY_LIMIT' }
                $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                $total = [long]0
                foreach ($entry in $archive.Entries) {
                    Assert-Gs2ArchiveName $entry.FullName
                    if ($PreserveConfiguration -and $entry.FullName -imatch '/web\.config$') { throw 'GS2_NESTED_CONFIGURATION_REJECTED' }
                    if ($entry.FullName -imatch '^Logs(/|$)') { throw 'GS2_PACKAGE_LOGS_DIRECTORY_RESERVED' }
                    if (-not $seen.Add($entry.FullName.TrimEnd('/'))) { throw 'GS2_PACKAGE_DUPLICATE_PATH' }
                    $total += $entry.Length
                    if ($total -gt 1073741824) { throw 'GS2_PACKAGE_SIZE_LIMIT' }
                }
                foreach ($required in @('SpeechMessageProducts.GoodShepherd2.Web.dll', 'SpeechMessageProducts.GoodShepherd2.Web.runtimeconfig.json', 'web.config', 'appsettings.Development.json')) {
                    if (-not $seen.Contains($required)) { throw 'GS2_PACKAGE_REQUIRED_FILE_MISSING' }
                }
                New-Gs2PrivateDirectory $release
                foreach ($entry in $archive.Entries) {
                    $target = [IO.Path]::GetFullPath((Join-Path $release $entry.FullName))
                    if (-not $target.StartsWith($release + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'GS2_EXTRACTION_ESCAPE' }
                    if ($entry.FullName.EndsWith('/')) { [IO.Directory]::CreateDirectory($target) | Out-Null; continue }
                    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                    $inputStream = $entry.Open()
                    try {
                        $outputStream = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
                        try {
                            $buffer = New-Object byte[] 81920
                            $copied = [long]0
                            while (($read = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                                $copied += $read
                                if ($copied -gt $entry.Length) { throw 'GS2_ARCHIVE_LENGTH_MISMATCH' }
                                $outputStream.Write($buffer, 0, $read)
                            }
                            if ($copied -ne $entry.Length) { throw 'GS2_ARCHIVE_LENGTH_MISMATCH' }
                            $outputStream.Flush($true)
                        }
                        finally { $outputStream.Dispose() }
                    }
                    finally { $inputStream.Dispose() }
                }
            }
            finally { $archive.Dispose() }
        }
        finally { $archiveStream.Dispose() }

        $remotePhase = 'Switch'
        # 套件上傳與解壓期間可能有其他管理操作，停止集區前用全新快照再次核驗並備份。
        $manager.Dispose()
        $manager = New-Object Microsoft.Web.Administration.ServerManager
        Get-Gs2Topology $manager
        $certificate = Get-Gs2Certificate
        $site = $manager.Sites['GoodShepherd2Test']
        $pool = $manager.ApplicationPools['GoodShepherd2Test']
        $anonymous = Get-Gs2AnonymousSection $manager $site
        if ($null -ne $site -and $anonymous.GetAttributeValue('userName') -ne '') { throw 'GS2_EXISTING_ANONYMOUS_IDENTITY_CONFLICT' }
        $previous = [ordered]@{
            SiteExists=($null -ne $site); PoolExists=($null -ne $pool)
            SiteStarted=$false; PoolStarted=$false; PhysicalPath=''; Certificate=''; Store='My'
            SiteAutoStart=$false; PoolAutoStart=$false; SiteId=0
        }
        if ($null -ne $site) {
            $previous.SiteStarted = $site.State.ToString() -eq 'Started'
            $previous.SiteAutoStart = $site.ServerAutoStart
            $previous.SiteId = $site.Id
            $previous.PhysicalPath = $site.Applications['/'].VirtualDirectories['/'].PhysicalPath
            $previous.Certificate = [Convert]::ToBase64String($site.Bindings[0].CertificateHash)
            $previous.Store = $site.Bindings[0].CertificateStoreName
            Assert-Gs2NoReparse $previous.PhysicalPath
        }
        if ($null -ne $pool) {
            $previous.PoolStarted = $pool.State.ToString() -eq 'Started'
            $previous.PoolAutoStart = $pool.AutoStart
        }
        $poolAccount = [Security.Principal.NTAccount]::new('IIS APPPOOL\GoodShepherd2Test')
        Assert-Gs2EnvironmentSources $manager $pool
        $previousCrmEnvironment = @{}
        if ($null -ne $pool) {
            $previousCrmEnvironment = Get-Gs2CrmEnvironment ($pool.GetCollection('environmentVariables')) -Names $ownedEnvironmentKeys
        }
        $settingsFingerprint = $null
        $originalSettingsFingerprint = $null
        if ($PreserveConfiguration) {
            if (-not $previous.SiteStarted -or -not $previous.PoolStarted -or
                -not $previous.SiteAutoStart -or -not $previous.PoolAutoStart -or
                $previous.Certificate -cne [Convert]::ToBase64String([byte[]]$certificate.Hash) -or
                $previous.Store -cne 'My') { throw 'GS2_PRESERVE_CONFIGURATION_REQUIRES_ACTIVE_ORIGINAL_TOPOLOGY' }
            $assetsPath = Join-Path $root 'public-assets'
            Assert-Gs2NoReparse $assetsPath
            if (-not (Test-Path -LiteralPath $assetsPath -PathType Container)) { throw 'GS2_EXISTING_PUBLIC_ASSETS_REQUIRED' }
            $poolSid = $poolAccount.Translate([Security.Principal.SecurityIdentifier])
            Assert-Gs2PublicAssetsAcl (Get-Acl -LiteralPath $assetsPath) $poolSid
            $originalSettingsFingerprint = Get-Gs2ReleaseConfigurationFingerprint $previous.PhysicalPath
            $settingsFingerprint = Get-Gs2ReleaseConfigurationFingerprint $release
            if ($ApplyCx033TrialValues) {
                $originalAllowed = Get-Gs2ReleaseConfigurationFingerprint $previous.PhysicalPath -Cx033Role Installed
                $candidateAllowed = Get-Gs2ReleaseConfigurationFingerprint $release -Cx033Role Candidate
                if ($candidateAllowed -cne $originalAllowed) { throw 'GS2_PRESERVED_PUBLISHED_CONFIGURATION_MISMATCH' }
                $recordData.ApplyCx033TrialValues = $true
                $recordData.PreviousConfigurationSha256 = $originalSettingsFingerprint
            }
            elseif ($ApplyG54ReadySources) {
                $originalAllowed = Get-Gs2ReleaseConfigurationFingerprint $previous.PhysicalPath -G54Role Installed
                $candidateAllowed = Get-Gs2ReleaseConfigurationFingerprint $release -G54Role Candidate
                if ($candidateAllowed -cne $originalAllowed) { throw 'GS2_PRESERVED_PUBLISHED_CONFIGURATION_MISMATCH' }
                $recordData.ApplyG54ReadySources = $true
                $recordData.PreviousConfigurationSha256 = $originalSettingsFingerprint
            }
            elseif ($settingsFingerprint -cne $originalSettingsFingerprint) {
                throw 'GS2_PRESERVED_PUBLISHED_CONFIGURATION_MISMATCH'
            }
            $privatePaths = Resolve-Gs2ExistingProfile $previous.PhysicalPath $previousCrmEnvironment
            $candidateSecretsJson = Read-Gs2PrivateProfile $privatePaths $poolSid
            $candidateSettings = ConvertFrom-Gs2PrivateSettings $candidateSecretsJson
            if ($candidateSettings['Channels:OrganizationId'] -cne 'ec4d281b-bbe7-f111-8cce-00155d007916') {
                throw 'GS2_PRESERVED_CHANNEL_ORGANIZATION_MISMATCH'
            }
            $recordData.ProfileRelease = Split-Path -Leaf $privatePaths.AppData
            $recordData.ConfigurationSha256 = $settingsFingerprint
            $recordData.SourceCommit = $ExpectedCommit
        }
        else {
            $candidateSettings = Get-Gs2ProfileCandidate $previous.PhysicalPath $previousCrmEnvironment $poolAccount
            $candidateSecretsJson = ($candidateSettings | ConvertTo-Json -Depth 3 -Compress) + [char]13 + [char]10
            $candidateSettings.Clear()
            $candidateSettings = ConvertFrom-Gs2PrivateSettings $candidateSecretsJson
        }
        $candidateSettings.Clear()
        $candidateSettings = $null
        $recordData.Previous = $previous
        $recordData.PackageSha256 = $PackageHash
        $recordData.Phase = 'BeforeSwitch'
        Backup-Gs2Iis $previous $previousCrmEnvironment ''
        $recordData.Backup = 'iis-snapshots\' + $backupName
        Write-Gs2Record $recordData
        if (($ApplyCx033TrialValues -or $ApplyG54ReadySources) -and
            ((Get-Gs2ReleaseConfigurationFingerprint $previous.PhysicalPath) -cne $originalSettingsFingerprint -or
             (Get-Gs2ReleaseConfigurationFingerprint $release) -cne $settingsFingerprint)) {
            if ($ApplyG54ReadySources) { throw 'GS2_G54_CONFIGURATION_DRIFT_BEFORE_ACTIVATION' }
            throw 'GS2_CX033_CONFIGURATION_DRIFT_BEFORE_ACTIVATION'
        }
        $changed = $true
        if ($null -ne $site -and $site.State.ToString() -ne 'Stopped') { $site.Stop() | Out-Null }
        if ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped') { $pool.Stop() | Out-Null }
        Wait-Gs2PoolStopped
        if ($null -eq $pool) {
            $pool = $manager.ApplicationPools.Add('GoodShepherd2Test')
            $pool.ManagedRuntimeVersion = ''
            $pool.ManagedPipelineMode = 0
            $pool.Enable32BitAppOnWin64 = $false
            $pool.ProcessModel.IdentityType = 4
        }
        $pool.AutoStart = $false
        # IIS僅記錄本站APPDATA路徑；舊環境鍵一併移除，以免覆寫已驗的User Secrets。
        # 只有停止且已排空的本池才能切換，回復使用先前精確鍵集合，與其他站台無關。
        $candidateEnvironment = @{}
        $candidateEnvironment['APPDATA'] = $privatePaths.AppData
        if (-not $PreserveConfiguration) {
            Set-Gs2CrmEnvironment ($pool.GetCollection('environmentVariables')) $candidateEnvironment -Names $ownedEnvironmentKeys
        }
        if ($null -eq $site) {
            $site = $manager.Sites.Add('GoodShepherd2Test', 'https', '*:9443:gs2-test.speechmessage.com.tw', $release)
        }
        $site.ServerAutoStart = $false
        $site.Applications['/'].ApplicationPoolName = 'GoodShepherd2Test'
        $site.Applications['/'].VirtualDirectories['/'].PhysicalPath = $release
        if (-not $PreserveConfiguration) {
            $site.Bindings[0].CertificateHash = [byte[]]$certificate.Hash
            $site.Bindings[0].CertificateStoreName = 'My'
            $site.Bindings[0].SslFlags = 1
            # 首次安裝到此才有未提交的站台，設定匿名檔案存取使用專用集區身分。
            $anonymous = Get-Gs2AnonymousSection $manager $site
            $anonymous.SetAttributeValue('userName', '')
        }
        $manager.CommitChanges()
        $committed = $true
        $poolSid = $poolAccount.Translate([Security.Principal.SecurityIdentifier])
        if (-not $PreserveConfiguration) { Initialize-Gs2PrivateProfile $privatePaths $poolSid $candidateSecretsJson }
        $releaseAcl = Get-Acl -LiteralPath $release
        $releaseAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $poolSid, [Security.AccessControl.FileSystemRights]::ReadAndExecute,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
            [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $release -AclObject $releaseAcl
        $logs = Join-Path $release 'Logs'
        if (Test-Path -LiteralPath $logs) { throw 'GS2_PACKAGE_LOGS_DIRECTORY_RESERVED' }
        New-Gs2PrivateDirectory $logs
        $logsAcl = Get-Acl -LiteralPath $logs
        $logsAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $poolSid, [Security.AccessControl.FileSystemRights]::Modify,
            [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
            [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $logs -AclObject $logsAcl
        if (-not $PreserveConfiguration) { Initialize-Gs2PublicAssetsDirectory $poolAccount }
        # Commit後的ConfigurationElement已封存，不可沿用舊pool／site修改AutoStart。
        # ACL完成後重開唯一管理器，重新核對所有權與排空狀態才允許啟用；失敗仍走既有精準回復。
        $manager.Dispose()
        $manager = New-Object Microsoft.Web.Administration.ServerManager
        Get-Gs2Topology $manager
        $site = $manager.Sites['GoodShepherd2Test']
        $pool = $manager.ApplicationPools['GoodShepherd2Test']
        if ($null -eq $site -or $null -eq $pool -or
            $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release -or
            $site.State.ToString() -ne 'Stopped' -or $pool.State.ToString() -ne 'Stopped' -or
            $pool.WorkerProcesses.Count -ne 0) { throw 'GS2_ACTIVATION_OWNERSHIP_OR_STATE_CONFLICT' }
        Assert-Gs2EnvironmentSources $manager $pool
        if (-not (Test-Gs2CrmEnvironmentSnapshot ($pool.GetCollection('environmentVariables')) $candidateEnvironment -Names $ownedEnvironmentKeys) -or
            (Read-Gs2PrivateProfile $privatePaths $poolSid) -cne $candidateSecretsJson) {
            throw 'GS2_TEST_POOL_ENVIRONMENT_NOT_PERSISTED'
        }
        if ($PreserveConfiguration -and ((Get-Gs2ReleaseConfigurationFingerprint $release) -cne $settingsFingerprint -or
            [Convert]::ToBase64String($site.Bindings[0].CertificateHash) -cne $previous.Certificate -or
            $site.Bindings[0].CertificateStoreName -cne $previous.Store)) {
            throw 'GS2_PRESERVED_PUBLISHED_CONFIGURATION_MISMATCH'
        }
        $candidateEnvironment.Clear()
        $candidateEnvironment = $null
        $candidateSecretsJson = $null
        $pool.AutoStart = $true
        $site.ServerAutoStart = $true
        $manager.CommitChanges()
        # 執行期啟動也只消費新的已提交快照，避免把組態寫入與服務控制混在失效物件上。
        $manager.Dispose()
        $manager = New-Object Microsoft.Web.Administration.ServerManager
        Get-Gs2Topology $manager
        $site = $manager.Sites['GoodShepherd2Test']
        $pool = $manager.ApplicationPools['GoodShepherd2Test']
        if ($null -eq $site -or $null -eq $pool -or
            $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release) {
            throw 'GS2_ACTIVATION_OWNERSHIP_OR_STATE_CONFLICT'
        }
        if ($pool.State.ToString() -ne 'Started') { $pool.Start() | Out-Null }
        if ($site.State.ToString() -ne 'Started') { $site.Start() | Out-Null }
        $remotePhase = 'Liveness'
        Invoke-Gs2StrictLiveness -Record $recordData
        if ($PreserveConfiguration) {
            $remotePhase = 'Readiness'
            Invoke-Gs2StrictLiveness -Record $recordData -Readiness
        }
        $recordData.Phase = 'Completed'
        $recordData.Result = 'LivenessPassed'
        Write-Gs2Record $recordData
        return [pscustomobject]@{ RunId=$Id; Result='LivenessPassed'; Backup=$recordData.Backup; Record=$record; Release=$release
            SourceCommit=$ExpectedCommit; ConfigurationSha256=$settingsFingerprint; OriginalProfilePreserved=$PreserveConfiguration
            PreviousConfigurationSha256=$originalSettingsFingerprint; ApplyCx033TrialValues=$ApplyCx033TrialValues
            ApplyG54ReadySources=$ApplyG54ReadySources }
    }
    catch {
        $failureType = $_.Exception.GetType().FullName
        $failureLine = $_.InvocationInfo.ScriptLineNumber
        if ($changed -and $null -ne $previous) {
            $rollback = 'Failed'
            try {
                if ($null -ne $manager) { $manager.Dispose(); $manager = $null }
                $manager = New-Object Microsoft.Web.Administration.ServerManager
                Get-Gs2Topology $manager
                $site = $manager.Sites['GoodShepherd2Test']
                $pool = $manager.ApplicationPools['GoodShepherd2Test']
                if (-not $committed) {
                    # 初次設定尚未Commit時，丟棄舊管理器即可捨棄記憶體候選；不可再Commit它們。
                    # 只有原先存在的站台／集區才可能需要恢復執行狀態，未提交的新物件不得被留下。
                    if ([bool]$previous.SiteExists -ne ($null -ne $site) -or
                        [bool]$previous.PoolExists -ne ($null -ne $pool)) {
                        throw 'GS2_ROLLBACK_UNCOMMITTED_RESOURCE_CONFLICT'
                    }
                    if ($previous.SiteExists -and
                        ($site.Id -ne $previous.SiteId -or
                         $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $previous.PhysicalPath -or
                         [Convert]::ToBase64String([byte[]]$site.Bindings[0].CertificateHash) -cne $previous.Certificate -or
                         $site.Bindings[0].CertificateStoreName -cne $previous.Store -or
                         [bool]$site.ServerAutoStart -ne [bool]$previous.SiteAutoStart)) {
                        throw 'GS2_ROLLBACK_UNCOMMITTED_SITE_CONFIGURATION_CONFLICT'
                    }
                    if ($previous.PoolExists -and
                        ([bool]$pool.AutoStart -ne [bool]$previous.PoolAutoStart -or
                         ($null -ne $previousCrmEnvironment -and
                          -not (Test-Gs2CrmEnvironmentSnapshot ($pool.GetCollection('environmentVariables')) $previousCrmEnvironment -Names $ownedEnvironmentKeys)))) {
                        throw 'GS2_ROLLBACK_UNCOMMITTED_POOL_CONFIGURATION_CONFLICT'
                    }
                    if (-not $previous.SiteExists -and -not $previous.PoolExists) {
                        $rollback = 'NoChangeCommitted'
                    }
                    else {
                        $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                        try {
                            if ($previous.PoolExists -and $previous.PoolStarted -and $pool.State.ToString() -ne 'Started') { $pool.Start() | Out-Null }
                            if ($previous.SiteExists -and $previous.SiteStarted -and $site.State.ToString() -ne 'Started') { $site.Start() | Out-Null }
                            $expectedPoolState = if ($previous.PoolStarted) { 'Started' } else { 'Stopped' }
                            $expectedSiteState = if ($previous.SiteStarted) { 'Started' } else { 'Stopped' }
                            if (($previous.PoolExists -and $pool.State.ToString() -cne $expectedPoolState) -or
                                ($previous.SiteExists -and $site.State.ToString() -cne $expectedSiteState)) {
                                throw 'GS2_ROLLBACK_UNCOMMITTED_RUNTIME_STATE_CONFLICT'
                            }
                            $rollback = 'PreviousStateRestored'
                        }
                        catch {
                            if ($null -ne $site -and $site.State.ToString() -ne 'Stopped') { $site.Stop() | Out-Null }
                            if ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped') { $pool.Stop() | Out-Null }
                            Wait-Gs2PoolStopped
                            if (($null -ne $site -and $site.State.ToString() -ne 'Stopped') -or
                                ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped')) {
                                throw 'GS2_ROLLBACK_UNCOMMITTED_ACTIVATION_DRAIN_FAILED'
                            }
                            $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                        }
                    }
                }
                else {
                # 人工作業若已切到另一個合法版本，也不得先停站再判斷；回復前先驗證本次所有權。
                if ($previous.SiteExists) {
                    $expectedPath = $previous.PhysicalPath
                    if ($committed) { $expectedPath = $release }
                    if ($null -eq $site -or $site.Id -ne $previous.SiteId -or
                        $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $expectedPath) {
                        throw 'GS2_ROLLBACK_OWNERSHIP_CONFLICT'
                    }
                }
                elseif ($null -ne $site -and $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release) {
                    throw 'GS2_ROLLBACK_OWNERSHIP_CONFLICT'
                }
                if ($null -ne $site -and $site.State.ToString() -ne 'Stopped') { $site.Stop() | Out-Null }
                if ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped') { $pool.Stop() | Out-Null }
                Wait-Gs2PoolStopped
                if ($previous.SiteExists) {
                    if ($null -eq $site -or $site.Id -ne $previous.SiteId -or
                        ($committed -and $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release)) {
                        throw 'GS2_ROLLBACK_OWNERSHIP_CONFLICT'
                    }
                    $site.Applications['/'].VirtualDirectories['/'].PhysicalPath = $previous.PhysicalPath
                    $site.Bindings[0].CertificateHash = [Convert]::FromBase64String($previous.Certificate)
                    $site.Bindings[0].CertificateStoreName = $previous.Store
                    $site.ServerAutoStart = $previous.SiteAutoStart
                }
                elseif ($null -ne $site) {
                    if ($site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release) { throw 'GS2_ROLLBACK_OWNERSHIP_CONFLICT' }
                    $site.ServerAutoStart = $false
                }
                if ($null -ne $pool) {
                    $pool.AutoStart = $previous.PoolAutoStart
                    if ($null -ne $previousCrmEnvironment) {
                        Set-Gs2CrmEnvironment ($pool.GetCollection('environmentVariables')) $previousCrmEnvironment -Names $ownedEnvironmentKeys
                    }
                }
                $manager.CommitChanges()
                # CommitChanges會封存本管理器持有的ConfigurationElement；舊pool/site不可再啟動。
                # 先釋放快照，再由新管理器確認已提交的舊路徑、憑證及自動啟動設定。
                $manager.Dispose()
                $manager = $null
                $manager = New-Object Microsoft.Web.Administration.ServerManager
                Get-Gs2Topology $manager
                $site = $manager.Sites['GoodShepherd2Test']
                $pool = $manager.ApplicationPools['GoodShepherd2Test']
                if ($previous.SiteExists) {
                    if ($null -eq $site -or $null -eq $pool -or $site.Id -ne $previous.SiteId -or
                        $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $previous.PhysicalPath -or
                        [Convert]::ToBase64String([byte[]]$site.Bindings[0].CertificateHash) -cne $previous.Certificate -or
                        $site.Bindings[0].CertificateStoreName -cne $previous.Store -or
                        [bool]$site.ServerAutoStart -ne [bool]$previous.SiteAutoStart -or
                        [bool]$pool.AutoStart -ne [bool]$previous.PoolAutoStart) {
                        throw 'GS2_ROLLBACK_COMMITTED_CONFIGURATION_CONFLICT'
                    }
                    if ($null -ne $previousCrmEnvironment -and
                        -not (Test-Gs2CrmEnvironmentSnapshot ($pool.GetCollection('environmentVariables')) $previousCrmEnvironment -Names $ownedEnvironmentKeys)) {
                        throw 'GS2_ROLLBACK_COMMITTED_POOL_ENVIRONMENT_CONFLICT'
                    }
                    # 到此已證明舊組態持久化。啟動是獨立階段，失敗不得回報完整恢復。
                    $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                    try {
                        if ($previous.PoolStarted -and $pool.State.ToString() -ne 'Started') { $pool.Start() | Out-Null }
                        if ($previous.SiteStarted -and $site.State.ToString() -ne 'Started') { $site.Start() | Out-Null }
                        if (($site.State.ToString() -eq 'Started') -ne [bool]$previous.SiteStarted -or
                            ($pool.State.ToString() -eq 'Started') -ne [bool]$previous.PoolStarted) {
                            throw 'GS2_ROLLBACK_PREVIOUS_RUNTIME_STATE_CONFLICT'
                        }
                        $rollback = 'PreviousStateRestored'
                    }
                    catch {
                        # 啟動只恢復到一半時盡量回到停止且已排空的安全狀態；若無法證實，外層記Failed。
                        if ($null -ne $site -and $site.State.ToString() -ne 'Stopped') { $site.Stop() | Out-Null }
                        if ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped') { $pool.Stop() | Out-Null }
                        Wait-Gs2PoolStopped
                        if (($null -ne $site -and $site.State.ToString() -ne 'Stopped') -or
                            ($null -ne $pool -and $pool.State.ToString() -ne 'Stopped')) {
                            throw 'GS2_ROLLBACK_ACTIVATION_DRAIN_FAILED'
                        }
                        $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                    }
                }
                else {
                    if ($null -eq $site -or $null -eq $pool -or
                        $site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ine $release -or
                        $site.State.ToString() -ne 'Stopped' -or $pool.State.ToString() -ne 'Stopped' -or
                        [bool]$site.ServerAutoStart -or [bool]$pool.AutoStart -ne [bool]$previous.PoolAutoStart) {
                        throw 'GS2_ROLLBACK_NEW_SITE_STOPPED_STATE_CONFLICT'
                    }
                    if ($null -ne $previousCrmEnvironment -and
                        -not (Test-Gs2CrmEnvironmentSnapshot ($pool.GetCollection('environmentVariables')) $previousCrmEnvironment -Names $ownedEnvironmentKeys)) {
                        throw 'GS2_ROLLBACK_NEW_SITE_POOL_ENVIRONMENT_CONFLICT'
                    }
                    $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                    try {
                        if ($previous.PoolExists -and $previous.PoolStarted -and $pool.State.ToString() -ne 'Started') { $pool.Start() | Out-Null }
                        $expectedPoolState = if ($previous.PoolStarted) { 'Started' } else { 'Stopped' }
                        if ($site.State.ToString() -cne 'Stopped' -or $pool.State.ToString() -cne $expectedPoolState) {
                            throw 'GS2_ROLLBACK_NEW_SITE_RUNTIME_STATE_CONFLICT'
                        }
                        $rollback = 'NewSiteKeptStopped'
                    }
                    catch {
                        if ($site.State.ToString() -ne 'Stopped') { $site.Stop() | Out-Null }
                        if ($pool.State.ToString() -ne 'Stopped') { $pool.Stop() | Out-Null }
                        Wait-Gs2PoolStopped
                        if ($site.State.ToString() -ne 'Stopped' -or $pool.State.ToString() -ne 'Stopped') {
                            throw 'GS2_ROLLBACK_NEW_SITE_ACTIVATION_DRAIN_FAILED'
                        }
                        $rollback = 'PreviousConfigurationRestoredActivationIncomplete'
                    }
                }
                }
            }
            catch { $rollback = 'Failed' }
            if (($ApplyCx033TrialValues -or $ApplyG54ReadySources) -and $rollback -ceq 'PreviousStateRestored') {
                try {
                    if ((Get-Gs2ReleaseConfigurationFingerprint $previous.PhysicalPath) -cne $originalSettingsFingerprint) {
                        if ($ApplyG54ReadySources) { throw 'GS2_G54_ROLLBACK_CONFIGURATION_MISMATCH' }
                        throw 'GS2_CX033_ROLLBACK_CONFIGURATION_MISMATCH'
                    }
                    Invoke-Gs2StrictLiveness -Record $recordData
                    Invoke-Gs2StrictLiveness -Record $recordData -Readiness
                }
                catch { $rollback = 'PreviousConfigurationRestoredActivationIncomplete' }
            }
        }
        $recordData.Phase = $remotePhase
        $recordData.Result = 'Failed'
        $recordData.Rollback = $rollback
        $recordData.ExceptionType = $failureType
        $recordData.FailureLine = $failureLine
        if ($hasRecord) {
            try { Write-Gs2Record $recordData }
            catch { [Console]::Error.WriteLine('GS2_RECORD_WRITE_FAILED') }
        }
        throw ('GS2_REMOTE_FAILED phase=' + $remotePhase + ' run=' + $Id + ' rollback=' + $rollback + ' type=' + $failureType)
    }
    finally {
        if ($null -ne $candidateEnvironment) { $candidateEnvironment.Clear() }
        if ($null -ne $candidateSettings) { $candidateSettings.Clear() }
        $candidateSecretsJson = $null
        if ($null -ne $ChannelTokenKey) { $ChannelTokenKey.Dispose() }
        if ($null -ne $previousCrmEnvironment) { $previousCrmEnvironment.Clear(); $previousCrmEnvironment = $null }
        if ($null -ne $CrmCredential) { $CrmCredential.Password.Dispose(); $CrmCredential = $null }
        try { if ($null -ne $manager) { $manager.Dispose() } }
        finally { if ($null -ne $lock) { $lock.Dispose() } }
    }
}

try {
    $repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
    if ($PreserveConfiguration) { Assert-Gs2IntegrationCommit $repo $ExpectedCommit }
    else {
        $phase = 'CrmCredential'
        # 只讀固定User Secrets且限制檔案大小／連結；不接受命令列密碼、不複製到發佈目錄。
        $secretPath = Join-Path $env:APPDATA 'Microsoft\UserSecrets\SpeechMessage.Dynamics.Deployment.P0\secrets.json'
        Assert-Gs2NoReparse $secretPath
        if (-not (Test-Path -LiteralPath $secretPath -PathType Leaf) -or
            (Get-Item -LiteralPath $secretPath).Length -gt 1048576) { throw 'GS2_DEPLOYMENT_USER_SECRETS_REQUIRED' }
        $secretSettings = $null
        try {
            $secretSettings = [IO.File]::ReadAllText($secretPath, [Text.UTF8Encoding]::new($false, $true)) | ConvertFrom-Json
            $crmCredential = Get-Gs2CrmCredential $secretSettings $CrmServerUrl
            if ($testChannelsRequested) { $channelTokenKey = Get-Gs2ChannelTokenKey $secretSettings $CrmServerUrl }
        }
        finally { $secretSettings = $null }
    }
    $phase = 'Publish'
    $project = Join-Path $repo 'SpeechMessageProducts.GoodShepherd2.Web\SpeechMessageProducts.GoodShepherd2.Web.csproj'
    if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw 'GS2_PROJECT_NOT_FOUND' }
    $localRoot = Join-Path ([IO.Path]::GetTempPath()) 'SpeechMessage-GoodShepherd2Test'
    Assert-Gs2NoReparse $localRoot
    $localRun = Join-Path $localRoot $runId
    $publish = Join-Path $localRun 'publish'
    [IO.Directory]::CreateDirectory($localRoot) | Out-Null
    Assert-Gs2NoReparse (Join-Path $localRoot 'deployment.lock')
    $localLock = [IO.File]::Open((Join-Path $localRoot 'deployment.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        if (@(Get-ChildItem -LiteralPath $localRoot -Directory -Force).Count -ge 20) {
            throw 'GS2_LOCAL_RETENTION_LIMIT_ARCHIVE_EVIDENCE_FIRST'
        }
        [IO.Directory]::CreateDirectory($publish) | Out-Null
    }
    finally { $localLock.Dispose() }
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $dotnet
    $startInfo.WorkingDirectory = $repo
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in @('publish', $project, '--configuration', 'Release', '--framework', 'net10.0', '--output', $publish,
        '--self-contained', 'false', '--disable-build-servers', '-m:1', '-nr:false', '-p:UseAppHost=false', '-p:UseSharedCompilation=false')) {
        $startInfo.ArgumentList.Add($argument)
    }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $stdout = $null
    $stderr = $null
    try {
        if (-not $process.Start()) { throw 'GS2_PUBLISH_START_FAILED' }
        # 兩條串流直接排入Null，固定緩衝且不累積原生命令輸出，避免錯誤包含設定或秘密。
        $stdout = $process.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null, 4096)
        $stderr = $process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null, 4096)
        if (-not $process.WaitForExit(180000)) { throw 'GS2_PUBLISH_TIMEOUT' }
        if ($process.ExitCode -ne 0) { throw 'GS2_PUBLISH_FAILED' }
    }
    finally {
        try {
            if ($process.Id -gt 0 -and -not $process.HasExited) { $process.Kill($true) }
            if ($process.Id -gt 0 -and -not $process.WaitForExit(10000)) { throw 'GS2_PUBLISH_DRAIN_FAILED' }
            foreach ($task in @($stdout, $stderr)) {
                if ($null -ne $task) {
                    if (-not $task.Wait(10000)) { throw 'GS2_PUBLISH_OUTPUT_DRAIN_FAILED' }
                    $task.GetAwaiter().GetResult() | Out-Null
                    $task.Dispose()
                }
            }
        }
        finally { $process.Dispose() }
    }
    $utf8 = [Text.UTF8Encoding]::new($false)
    # 已發佈設定來自本工作樹；只讀有界JSON並擷取公開LIFF白名單，不攜出其他區段。
    $publishedSettingsPath = Join-Path $publish 'appsettings.Development.json'
    if ((Get-Item -LiteralPath $publishedSettingsPath).Length -gt 65536) { throw 'GS2_PUBLIC_SETTINGS_TOO_LARGE' }
    $publishedSettings = [IO.File]::ReadAllText($publishedSettingsPath) | ConvertFrom-Json
    $liffProperty = $publishedSettings.PSObject.Properties['Liff']
    if ($null -eq $liffProperty) {
        $development = New-Gs2DevelopmentSettings $CrmServerUrl -EnableDevEnrollment:$EnableDevEnrollment
    } else {
        $development = New-Gs2DevelopmentSettings $CrmServerUrl -EnableDevEnrollment:$EnableDevEnrollment -LiffSettings $liffProperty.Value
    }
    $platformConnectionString = [string]$development.ConnectionStrings.Platform
    [IO.File]::WriteAllText((Join-Path $publish 'appsettings.Development.json'), (($development | ConvertTo-Json -Depth 4) + "`r`n"), $utf8)
    $webConfig = @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <location path="." inheritInChildApplications="false">
    <system.webServer>
      <handlers>
        <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
      </handlers>
      <aspNetCore processPath="dotnet" arguments=".\SpeechMessageProducts.GoodShepherd2.Web.dll" stdoutLogEnabled="false" hostingModel="inprocess">
        <environmentVariables>
          <environmentVariable name="DOTNET_ENVIRONMENT" value="Development" />
          <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Development" />
          <environmentVariable name="ASPNETCORE_DETAILEDERRORS" value="false" />
          <environmentVariable name="CrmConnection__ServerUrl" value="__GS2_CRM_URL__" />
          <environmentVariable name="GoodShepherd2__AllowedDevelopmentOrganizations__0" value="goodshepherd20.speechmessage.com.tw" />
          <environmentVariable name="ConnectionStrings__Platform" value="__GS2_PLATFORM_CONNECTION_STRING__" />
        </environmentVariables>
      </aspNetCore>
    </system.webServer>
  </location>
</configuration>
'@
    $webConfig = $webConfig.Replace('__GS2_CRM_URL__', [Security.SecurityElement]::Escape($CrmServerUrl)).Replace(
        '__GS2_PLATFORM_CONNECTION_STRING__', [Security.SecurityElement]::Escape($platformConnectionString))
    [IO.File]::WriteAllText((Join-Path $publish 'web.config'), ($webConfig.Replace("`r`n", "`n").Replace("`n", "`r`n") + "`r`n"), $utf8)
    $phase = 'Package'
    # 先逐層列舉並限制個數／容量，不遞迴追蹤連結；壓縮只消費本次publish私有目錄。
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($publish)
    $count = 0
    $bytes = [long]0
    while ($pending.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            $count++
            if ($count -gt 4096 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'GS2_LOCAL_PACKAGE_LIMIT_OR_LINK' }
            $relative = $item.FullName.Substring($publish.Length + 1).Replace('\', '/')
            Assert-Gs2ArchiveName $relative
            if ($item.PSIsContainer) { $pending.Push($item.FullName) }
            else {
                $bytes += $item.Length
                if ($bytes -gt 1073741824) { throw 'GS2_LOCAL_PACKAGE_SIZE_LIMIT' }
            }
        }
    }
    $archivePath = Join-Path $localRun 'package.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $archivePath, [IO.Compression.CompressionLevel]::Optimal, $false)
    if ((Get-Item -LiteralPath $archivePath).Length -gt 536870912) { throw 'GS2_COMPRESSED_PACKAGE_SIZE_LIMIT' }
    $packageHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
    if ($PreserveConfiguration) { Assert-Gs2IntegrationCommit $repo $ExpectedCommit }
    $phase = 'Connect'
    $options = New-PSSessionOption -OpenTimeout 30000 -OperationTimeout 180000 -CancelTimeout 10000 -IdleTimeout 180000 -MaximumRedirection 0 -MaxConnectionRetryCount 0
    $connection = @{ ComputerName=$ComputerName; Authentication='Negotiate'; SessionOption=$options; ErrorAction='Stop' }
    if ($null -ne $Credential) { $connection.Credential = $Credential }
    $session = New-PSSession @connection
    $phase = 'Prepare'
    $prepared = Invoke-Command -Session $session -ScriptBlock $remoteDeployment -ArgumentList @('Prepare', $runId, $CertificateThumbprint, '', $validatorSources, $null, $null, [guid]::Empty, $false, [bool]$PreserveConfiguration, $ExpectedCommit, [bool]$ApplyCx033TrialValues, [bool]$ApplyG54ReadySources) -ErrorAction Stop
    $phase = 'Transfer'
    Copy-Item -LiteralPath $archivePath -Destination $prepared.PackagePath -ToSession $session -ErrorAction Stop
    $phase = 'Commit'
    $result = Invoke-Command -Session $session -ScriptBlock $remoteDeployment -ArgumentList @('Commit', $runId, $CertificateThumbprint, $packageHash, $validatorSources, $crmCredential, $channelTokenKey, $TestOrganizationId, [bool]$EnableTestScheduling, [bool]$PreserveConfiguration, $ExpectedCommit, [bool]$ApplyCx033TrialValues, [bool]$ApplyG54ReadySources) -ErrorAction Stop
    $plan.Mode = 'Applied'
    $plan.RemoteValidation = if ($PreserveConfiguration) { 'LivenessPassed;ReadinessPassed' } else { 'LivenessPassed;ReadinessNotChecked' }
    $plan | Add-Member -NotePropertyName Deployment -NotePropertyValue $result
    $plan
}
catch {
    # 原始錯誤可能包含建置來源或設定值；保持失敗與關聯編號，詳細安全階段由遠端紀錄追查。
    throw ('GS2_DEPLOYMENT_FAILED phase=' + $phase + ' run=' + $runId + ' type=' + $_.Exception.GetType().FullName)
}
finally {
    try { if ($null -ne $session) { Remove-PSSession -Session $session -ErrorAction Stop } }
    finally {
        if ($null -ne $channelTokenKey) { $channelTokenKey.Dispose() }
        if ($null -ne $crmCredential) { $crmCredential.Password.Dispose(); $crmCredential = $null }
    }
}
