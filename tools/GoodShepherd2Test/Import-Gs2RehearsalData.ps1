<#
檔案整體說明
目的與定位：在 M2 彩排準備期間，呼叫測試站的 G1-8 核心載入 20 位合成會友。
主要流程：核對固定 HTTPS 測試站及 F12 教會代碼，以單一唯讀檔案控制代碼取得最多 2 MiB 的版控範本。
關閉檔案後比對核定的範本 SHA-256，再透過公開測試閘道預覽並
確認回傳雜湊及筆數，只有帶 ConfirmImport 才送原檔和短效預覽憑證以執行交易。
使用邊界與維護：伺服器確認教會代碼、測試旗標與 LIFF 操作者。禁止重新導向，憑證使用
SecureString，遠端錯誤只回固定步驟與 HTTP 狀態。原檔位元組在 finally 清除，不寫其他檔案。
上傳與結果均只經同一測試站和既有 G1-8 API。清理與資源基線依 M2 腳本另行核對。
#>
#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^g0(?:0[1-9]|[1-4][0-9])$')]
    [string] $ChurchCode,

    [Parameter(Mandatory)]
    [securestring] $IdToken,

    [switch] $ConfirmImport
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$origin = 'https://gs2-test.speechmessage.com.tw'
$file = [IO.Path]::Combine($PSScriptRoot, 'RehearsalData', 'members-template.csv')
$approvedTemplateHash = '76B725099F57BCFEB7636763BBC5848241D46B20B5230BE9F7261B9144C683AF'
$bytes = $null
try {
    # 以同一控制代碼量測與讀取，避免檔案在大小檢查後被換成無界來源。
    $stream = [IO.File]::OpenRead($file)
    try {
        $size = $stream.Length
        if ($size -le 0 -or $size -gt 2MB) { throw 'The rehearsal template has an invalid file size.' }
        $bytes = [byte[]]::new([int]$size)
        $stream.ReadExactly($bytes)
        if ($stream.ReadByte() -ne -1) { throw 'The rehearsal template has an invalid read size.' }
    }
    finally {
        $stream.Dispose()
    }

    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if ($hash -cne $approvedTemplateHash) {
        throw 'The local file does not match the approved rehearsal template.'
    }
    $request = @{
        Method = 'POST'
        ContentType = 'text/csv'
        Authentication = 'Bearer'
        Token = $IdToken
        Body = $bytes
        MaximumRedirection = 0
        ConnectionTimeoutSeconds = 15
        OperationTimeoutSeconds = 120
    }
    $headers = @{ 'X-Import-Rehearsal-Church' = $ChurchCode }
    $operation = 'preview'
    try {
        $preview = Invoke-RestMethod -Uri "$origin/api/gs2/import/preview" -Headers $headers @request
        if ($preview.fileSha256 -cne $hash -or $preview.acceptedCount -ne 20 -or
            $preview.previewReceipt -isnot [string] -or
            $preview.previewReceipt.Length -eq 0 -or $preview.previewReceipt.Length -gt 1024) {
            throw 'The rehearsal preview receipt does not match the file or row count.'
        }
        if (!$ConfirmImport) {
            [pscustomobject]@{ Mode = 'Preview'; Church = $ChurchCode; RowCount = 20; FileSha256 = $hash }
            return
        }

        $operation = 'confirm'
        $headers['X-Import-Preview'] = $preview.previewReceipt
        $result = Invoke-RestMethod -Uri "$origin/api/gs2/import/confirm" -Headers $headers @request
        $jobId = $result.jobId -as [Guid]
        if ($result.fileSha256 -cne $hash -or $jobId -in @($null, [Guid]::Empty) -or
            ($result.createdCount + $result.updatedCount + $result.skippedCount) -ne 20) {
            throw 'The rehearsal import receipt does not match the file, job, or row count.'
        }
        [pscustomobject]@{
            Mode = 'Confirm'; Church = $ChurchCode; FileSha256 = $hash; JobId = $result.jobId
            Created = $result.createdCount; Updated = $result.updatedCount; Skipped = $result.skippedCount
            Replay = $result.isReplay
        }
    }
    catch {
        $status = if ($_.Exception -is [Microsoft.PowerShell.Commands.HttpResponseException]) { [int]$_.Exception.Response.StatusCode } else { 'unknown' }
        throw "The rehearsal import $operation has no verified result (HTTP $status)."
    }
}
finally {
    if ($null -ne $bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
}
