param([string]$Output)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
& (Join-Path $PSScriptRoot 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Endurance tool build failed.' }
$exe = Join-Path $PSScriptRoot 'FixtureWorker\bin\x64\Release\DllEndurance.exe'
if (!$Output) { $Output = Join-Path $PSScriptRoot ('..\..\TestRuns\endurance-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')) }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new verification output directory.' }
New-Item -ItemType Directory -Path $Output | Out-Null
Write-Host "Evidence: $Output"
. (Join-Path $PSScriptRoot 'FixtureImages.ps1')
$images = @(New-FixtureImages $Output)

function Test-Run($Name,$Count,$Faults,$Expected,$Tags,$Exit,$Finished,$Streak) {
    $recipe = "$Name-recipe.json"
    $Faults | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $Output $recipe)
    $plan = @{Provider='Fixture'; Calls=$Count; TimeoutMs=250; AbortAfterMs=2000; Recipe=$recipe; Images=$images}
    $planPath = Join-Path $Output "$Name-plan.json"
    $plan | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $planPath -Encoding utf8
    $run = Join-Path $Output $Name
    & $exe $planPath $run
    if ($LASTEXITCODE -ne $Exit) { throw "$Name unexpected supervisor exit $LASTEXITCODE" }
    $s=Get-Content (Join-Path $run 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $errors=@(Get-Content (Join-Path $run 'anomalies.jsonl') -Encoding utf8 | ForEach-Object { $_ | ConvertFrom-Json })
    $attempts=if($Exit -eq 3){$Expected[-1]}else{$Count}
    if ($s.attempted -ne $attempts -or $s.finished -ne $Finished -or $s.planned -ne $Count -or
        $s.abnormal -ne $Expected.Count -or $errors.Count -ne $Expected.Count -or
        [math]::Abs([double]$s.abnormalPercent - (100.0*$Expected.Count/$attempts)) -gt 1e-9 -or
        $s.longestConsecutive -ne $Streak -or $s.completed -ne ($Exit -ne 3)) { throw "$Name count or rate mismatch" }
    if ($s.unexpectedWorkerExits -ne [int]($Name -eq 'exit') -or $s.watchdogStops -ne [int]($Name -eq 'hang')) {throw "$Name process count mismatch"}
    if ($Expected.Count -gt 0) {
        if($s.firstAnomaly.call -ne $Expected[0] -or $s.lastAnomaly.call -ne $Expected[-1]){throw "$Name first/last mismatch"}
    } elseif($null -ne $s.firstAnomaly -or $null -ne $s.lastAnomaly){throw "$Name false positive"}
    for ($i=0;$i -lt $Expected.Count;$i++) {
        $row=$errors[$i]
        if ($row.call -ne $Expected[$i] -or ($row.reasons -join '+') -ne $Tags[$i] -or
            [datetimeoffset]$row.observedUtc -lt [datetimeoffset]$row.startUtc) { throw "$Name anomaly $i mismatch" }
        foreach($reason in $row.reasons) {
            if ($s.byReason.$reason -ne @($Tags | Where-Object { ($_ -split '\+') -contains $reason }).Count) {throw "$Name reason count mismatch"}
        }
    }
    $inst=Get-Content (Join-Path $run 'instance.json') -Raw -Encoding utf8 | ConvertFrom-Json
    if ($inst.core -ne 'EnduranceFixture/1' -or !$inst.instanceId) {throw "$Name fixture identity missing"}
    Write-Host "PASS $Name -- $($s.attempted) calls, $($s.abnormal) abnormal, $($s.abnormalPercent)%"
}

Test-Run 'repeated' 100000 @{'17'='error';'37482'='throw';'37483'='flip';'68000'='slow';'100000'='error'} @(17,37482,37483,68000,100000) @('DllError','Exception','VerdictMismatch','Timeout','DllError') 2 100000 2
Test-Run 'clean' 100 @{} @() @() 0 100 0
Test-Run 'late-error' 5 @{'3'='slow-error'} @(3) @('Timeout+DllError') 2 5 1
Test-Run 'exit' 100 @{'13'='exit'} @(13) @('WorkerExit') 3 12 1
Test-Run 'hang' 100 @{'11'='hang'} @(11) @('WatchdogTimeout') 3 10 1
$realPlan=Get-Content (Join-Path $Output 'clean-plan.json') -Raw -Encoding utf8 | ConvertFrom-Json
$realPlan.Provider='VisionAuto'
$wrongPlan=Join-Path $Output 'wrong-provider.json'
$realPlan | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $wrongPlan -Encoding utf8
$wrongRun=Join-Path $Output 'wrong-provider'
& $exe $wrongPlan $wrongRun (Join-Path (Split-Path $exe) 'FixtureWorker.exe')
if ($LASTEXITCODE -ne 3){throw 'Fixture unexpectedly accepted a production plan'}
$wrong=Get-Content (Join-Path $wrongRun 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
if($wrong.initialized -or $wrong.attempted -ne 0 -or $null -ne $wrong.abnormalPercent){throw 'Startup failure miscounted as a call'}
Write-Host 'PASS production plan rejected by fixture; zero attempts and no rate.'
exit 0
