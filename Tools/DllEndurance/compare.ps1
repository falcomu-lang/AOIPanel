param([string]$Output)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
& (Join-Path $PSScriptRoot 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Endurance tool build failed.' }
. (Join-Path $PSScriptRoot 'FixtureImages.ps1')
$exe=Join-Path $PSScriptRoot 'FixtureWorker\bin\x64\Release\DllEndurance.exe'
if (!$Output) { $Output=Join-Path $PSScriptRoot ('..\..\TestRuns\parallel-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')) }
$Output=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new output directory.' }
New-Item -ItemType Directory -Path $Output | Out-Null
Write-Host "Evidence: $Output"
$images=@(New-FixtureImages $Output)
$checks=@{}
$hashes=@()
foreach ($image in $images) {
    $path=Join-Path $Output $image.File
    $checks[$image.ExpectedGrade.ToLowerInvariant()+'Sum']=[string](([IO.File]::ReadAllBytes($path) | Measure-Object -Sum).Sum)
    $hashes+=(Get-FileHash -LiteralPath $path).Hash
}
function Save-Json($name,$value) {
    $value | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output $name) -Encoding UTF8
}
function Read-Json($path) { Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json }
Save-Json 'clean.json' $checks
$metrics=@()
foreach ($controlled in @($false,$true)) {
    foreach ($per in 1..3) {
        $n=3*$per
        $count=100000
        $recipe='clean.json'
        $name="clean-$n"
        if ($controlled) {
            $name="control-$n"
            $recipe="$name-recipe.json"
            $count=$n*16
            $faults=$checks.Clone()
            $faults['probeFirst']='true'
            foreach ($slot in 1..$per) {
                $faults["C1I$slot/7"]='error'
                $faults["C2I$slot/7"]='throw'
                $faults["C3I$slot/7"]='flip'
            }
            Save-Json $recipe $faults
        }
        $recipeHash=(Get-FileHash -LiteralPath (Join-Path $Output $recipe)).Hash
        Save-Json "$name-plan.json" @{Provider='Fixture';Calls=$count;InspectorsPerCamera=$per;Recipe=$recipe;Images=$images;TimeoutMs=250;AbortAfterMs=5000}
        $run=Join-Path $Output $name
        & $exe (Join-Path $Output "$name-plan.json") $run
        if ($LASTEXITCODE -ne (2*[int]$controlled)) { throw "$name unexpected exit $LASTEXITCODE" }
        $s=Read-Json (Join-Path $run 'summary.json')
        $f=Read-Json (Join-Path $run 'fixture-counters.json')
        $errors=@(Get-Content -LiteralPath (Join-Path $run 'anomalies.jsonl') -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
        $expectedErrors=$n*[int]$controlled
        if (!$s.completed -or $s.finished -ne $count -or $s.attempted -ne $count -or $s.abnormal -ne $expectedErrors -or
            $s.abnormalPercent -ne (100*$expectedErrors/$count) -or $errors.Count -ne $expectedErrors -or
            $f.constructed -ne $n -or $f.active -ne 0 -or $f.peak -gt $n -or $f.peak -lt 1 -or
            $s.lanes.Count -ne $n -or @($s.lanes.instanceId | Sort-Object -Unique).Count -ne $n -or
            $s.seconds -le 0 -or (!$controlled -and $s.sampledPeakPrivateBytes -le 0)) { throw "$name totals or identity mismatch" }
        $offset=0
        $workerPid=0
        for ($i=0;$i -lt $n;$i++) {
            $cam=1+$i%3
            $slot=1+[math]::Floor($i/3)
            $lane=$s.lanes[$i]
            $instance=Read-Json (Join-Path $run "cam$cam-inspector$slot\instance.json")
            $native=@($f.lanes | Where-Object { $_.camera -eq $cam -and $_.slot -eq $slot })
            $local=[int][math]::Floor($count/$n)+[int]($i -lt ($count%$n))
            if ($i -eq 0) { $workerPid=$instance.processId }
            if (!$lane.completed -or $lane.finished -ne $local -or $lane.attempted -ne $local -or
                $native.Count -ne 1 -or $native[0].calls -ne $local -or $lane.camera -ne $cam -or $lane.slot -ne $slot -or
                $instance.instanceId -ne $lane.instanceId -or $instance.processId -ne $workerPid -or
                $instance.recipeSha256 -ne $recipeHash -or ($instance.images.sha256 -join ',') -ne ($hashes -join ',') -or
                $f.peakCameras[$cam-1] -gt $per) { throw "$name CAM $cam instance $slot mismatch" }
            if ($controlled) {
                $row=@($errors | Where-Object { $_.instanceId -eq $lane.instanceId })
                $expectedTag=@('DllError','Exception','VerdictMismatch')[$cam-1]
                if ($f.peak -ne $n -or $f.peakCameras[$cam-1] -ne $per -or $row.Count -ne 1 -or
                    $row[0].camera -ne $cam -or $row[0].slot -ne $slot -or $row[0].call -ne 7 -or
                    $row[0].workloadId -ne ($offset+7) -or ($row[0].reasons -join '+') -ne $expectedTag -or
                    !$row[0].returnedUtc -or [datetimeoffset]$row[0].observedUtc -lt [datetimeoffset]$row[0].startUtc) { throw "$name fault attribution mismatch" }
            }
            $offset+=$local
        }
        if (!$controlled) {
            $metrics += [pscustomobject]@{PerCamera=$per;Inspectors=$n;Calls=$count;Seconds=$s.seconds;CallsPerSecond=$s.callsPerSecond;
                PeakPrivateMiB=$s.sampledPeakPrivateBytes/1MB;ObservedPeak=$f.peak;Abnormal=$s.abnormal;AbnormalPercent=$s.abnormalPercent}
        }
        Write-Host "PASS $name -- $count calls, $expectedErrors anomalies, measured overlap $($f.peak)"
    }
}
$metrics | Export-Csv (Join-Path $Output 'comparison.csv') -NoTypeInformation -Encoding UTF8
$metrics | Format-Table -AutoSize

# A stuck call must remain attributed even after every other inspector has finished.
$hangRecipe=$checks.Clone()
$hangRecipe['C2I2/16']='hang'
Save-Json 'hang-recipe.json' $hangRecipe
Save-Json 'hang-plan.json' @{Provider='Fixture';Calls=144;InspectorsPerCamera=3;Recipe='hang-recipe.json';Images=$images;TimeoutMs=250;AbortAfterMs=2000}
$run=Join-Path $Output 'one-hung'
& $exe (Join-Path $Output 'hang-plan.json') $run
if ($LASTEXITCODE -ne 3) {throw 'Expected watchdog exit.'}
$s=Read-Json (Join-Path $run 'summary.json')
$row=Read-Json (Join-Path $run 'anomalies.jsonl')
$lane=@($s.lanes | Where-Object { !$_.completed })
if ($s.completed -or $s.attempted -ne 144 -or $s.finished -ne 143 -or $s.abnormal -ne 1 -or $s.watchdogStops -ne 1 -or
    $lane.Count -ne 1 -or $row.instanceId -ne $lane[0].instanceId -or $row.camera -ne 2 -or $row.slot -ne 2 -or
    $row.call -ne 16 -or $row.workloadId -ne 80 -or $row.returnedUtc -or ($row.reasons -join '+') -ne 'WatchdogTimeout') {
    throw 'A stalled worker or healthy peer was incorrectly accounted for.'
}
Write-Host 'PASS one-hung -- CAM2 inspector 2 call 16 stalled; all eight peers completed.'
exit 0
