<#
.SYNOPSIS
執行 M2 至 M5 第一輪離線彩排核心情境。
.DESCRIPTION
檔案整體說明
目的與定位：此腳本是 01C G5-1 驗收條件 Rehearsal_M2ToM5_AllSimulatedStepsPass 的可重現入口，
協調既有 Web 與 Core 測試專案中的 M2、M3、M4、M5 合成彩排測項。
主要功能與流程：以固定離線篩選逐個執行已存在的產品測試案例，使用核准的本機 GS2 與電子發票測試資料庫名稱，
將各專案輸出與 TRX 保存在新建的 ProgramData 證據目錄。每個 TRX 都必須至少含一個測項，且失敗及略過皆為零。
使用邊界與維護：篩選僅指向具名離線案例，不選取 LiveGS2、外部 LINE、沙箱金流或測試站部署測試；
子程序由 dotnet CLI 直接擁有，單一案例結束後才啟動下一個，避免同時爭用 LocalDB。
本腳本不建立或刪除 D365、LINE、付款或發票業務資料，不讀取秘密；完成或中斷時還原本程序修改的環境變數。
失敗處理與驗證：任何子程序非零、TRX 缺少、全略過、測項為零或有失敗都會列入總結，全部案例仍逐一執行，
最後以非零結束碼回報失敗；成功時輸出每份 TRX 的 SHA-256、測項數及離線彩排總結果。
.PARAMETER EvidenceRoot
指定證據根目錄。目錄不存在時建立，但本次執行資料夾必須為新路徑。
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $EvidenceRoot = 'C:\ProgramData\SpeechMessage\evidence\gs2\first-round\m2-m5-simulated-rehearsal'
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$runStamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$runDirectory = Join-Path $EvidenceRoot $runStamp
$previousGs2Database = [Environment]::GetEnvironmentVariable('GS2_TEST_DB', 'Process')
$previousInvoiceDatabase = [Environment]::GetEnvironmentVariable('EINVOICE_TEST_DB', 'Process')
$results = [System.Collections.Generic.List[object]]::new()

$cases = @(
    [pscustomobject]@{
        Name = 'M2-Web-Onboarding'
        Project = 'SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj'
        Filter = 'FullyQualifiedName~M2Step4ActivationTests|FullyQualifiedName~RegistrationRehearsalTests'
    },
    [pscustomobject]@{
        Name = 'M3-Web-CareAndCourse'
        Project = 'SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj'
        Filter = 'FullyQualifiedName~M3CareGreetingRehearsalTests|FullyQualifiedName~M3CourseRehearsalTests'
    },
    [pscustomobject]@{
        Name = 'M4-Core-Leave'
        Project = 'SpeechMessageProducts.GoodShepherd.Core.Tests\SpeechMessageProducts.GoodShepherd.Core.Tests.csproj'
        Filter = 'FullyQualifiedName~M4LeaveServiceProjectionTests'
    },
    [pscustomobject]@{
        Name = 'M4-Web-ServiceRoster'
        Project = 'SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj'
        Filter = 'FullyQualifiedName~M4ServiceRosterRehearsalTests'
    },
    [pscustomobject]@{
        Name = 'M5-Core-BillingAndTrial'
        Project = 'SpeechMessageProducts.GoodShepherd.Core.Tests\SpeechMessageProducts.GoodShepherd.Core.Tests.csproj'
        Filter = 'FullyQualifiedName~BillingTimelineTests|FullyQualifiedName~TrialLifecycleTests'
    },
    [pscustomobject]@{
        Name = 'M5-Web-BillingAndQuota'
        Project = 'SpeechMessageProducts.GoodShepherd2.Web.Tests\SpeechMessageProducts.GoodShepherd2.Web.Tests.csproj'
        Filter = 'FullyQualifiedName~BillingD1NotificationTests|FullyQualifiedName~QuotaReconcileScheduleTests'
    }
)

try {
    if (-not (Test-Path -LiteralPath $EvidenceRoot)) {
        New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
    }
    [void][System.IO.Directory]::CreateDirectory($runDirectory)
    if ((Get-ChildItem -LiteralPath $runDirectory -Force | Measure-Object).Count -ne 0) {
        throw 'Rehearsal evidence directory must be empty before execution.'
    }

    [Environment]::SetEnvironmentVariable('GS2_TEST_DB', 'GS2_LaneC_Test', 'Process')
    [Environment]::SetEnvironmentVariable('EINVOICE_TEST_DB', 'EInvoice_Audit_Test', 'Process')

    foreach ($case in $cases) {
        $projectPath = Join-Path $repositoryRoot $case.Project
        $logPath = Join-Path $runDirectory ($case.Name + '.log')
        $trxName = $case.Name + '.trx'
        $exitCode = 1

        Push-Location $repositoryRoot
        try {
            & dotnet test $projectPath -c Release --no-build --no-restore --filter $case.Filter `
                --results-directory $runDirectory --logger "trx;LogFileName=$trxName" *> $logPath
            $exitCode = $LASTEXITCODE
        }
        finally {
            Pop-Location
        }

        $trxPath = Join-Path $runDirectory $trxName
        $passed = 0
        $failed = 0
        $skipped = 0
        $executed = 0
        $trxHash = ''
        if (Test-Path -LiteralPath $trxPath) {
            [xml] $trx = [System.IO.File]::ReadAllText($trxPath)
            $counters = $trx.TestRun.ResultSummary.Counters
            $passed = [int] $counters.passed
            $failed = [int] $counters.failed
            $skipped = [int] $counters.notExecuted
            $executed = [int] $counters.executed
            $trxHash = (Get-FileHash -LiteralPath $trxPath -Algorithm SHA256).Hash
        }

        $ok = $exitCode -eq 0 -and $executed -gt 0 -and $failed -eq 0 -and $skipped -eq 0
        $results.Add([pscustomobject]@{
            Name = $case.Name
            ExitCode = $exitCode
            Passed = $passed
            Failed = $failed
            Skipped = $skipped
            Executed = $executed
            Trx = $trxName
            Sha256 = $trxHash
            PassedGate = $ok
        })
    }

    $totalPassed = ($results | Measure-Object -Property Passed -Sum).Sum
    $totalFailed = ($results | Measure-Object -Property Failed -Sum).Sum
    $totalSkipped = ($results | Measure-Object -Property Skipped -Sum).Sum
    $finished = (Get-Date).ToString("yyyy-MM-dd HH:mm 'Asia/Taipei' (UTC+08:00)")
    $summary = [System.Collections.Generic.List[string]]::new()
    $summary.Add('# M2–M5 第一輪離線彩排回執')
    $summary.Add('')
    $summary.Add("$finished｜Rehearsal_M2ToM5_AllSimulatedStepsPass")
    $summary.Add('')
    foreach ($result in $results) {
        $state = if ($result.PassedGate) { '通過' } else { '失敗' }
        $summary.Add("- $($result.Name)：通過 $($result.Passed)、失敗 $($result.Failed)、略過 $($result.Skipped)，TRX $($result.Trx)，SHA-256 $($result.Sha256)，$state")
    }
    $summary.Add('')
    $summary.Add("總計：$totalPassed 通過、$totalFailed 失敗、$totalSkipped 略過。")
    $summary.Add('此回執只涵蓋離線合成情境；D365、T01、測試站與正式資料來源均須以各自的實機回執判定。')
    [System.IO.File]::WriteAllLines((Join-Path $runDirectory 'summary.md'), $summary.ToArray(), [System.Text.UTF8Encoding]::new($false))

    $results | Format-Table Name, Passed, Failed, Skipped, PassedGate -AutoSize
    "Evidence: $runDirectory"
    if ($totalFailed -gt 0 -or $totalSkipped -gt 0 -or @($results | Where-Object { -not $_.PassedGate }).Count -gt 0) {
        exit 1
    }
}
finally {
    [Environment]::SetEnvironmentVariable('GS2_TEST_DB', $previousGs2Database, 'Process')
    [Environment]::SetEnvironmentVariable('EINVOICE_TEST_DB', $previousInvoiceDatabase, 'Process')
}
