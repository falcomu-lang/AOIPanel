param([switch]$LogicOnly,[switch]$LargeImages,[switch]$Soak,[ValidatePattern('^[A-Za-z0-9_-]+$')][string]$OutputName='Release')
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1') -OutputName $OutputName
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$run = Join-Path $PSScriptRoot ('TestRuns\' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))
New-Item -Path $run -ItemType Directory | Out-Null
$arguments = @($run)
if ($Soak -and ($LargeImages -or $LogicOnly)) { throw '請單獨執行 -Soak' }
if ($Soak) { $arguments += '--soak' }
elseif ($LargeImages) { $arguments += '--large-images' }
elseif (!$LogicOnly) { $arguments += '--windows' }
$exe = Join-Path $PSScriptRoot "Acceptance\bin\x64\$OutputName\Acceptance.exe"
& $exe @arguments 2>&1 | Tee-Object -FilePath (Join-Path $run 'results.txt')
if ($LargeImages -and $LASTEXITCODE -eq 0) {
    & $exe $run --large-equipment 2>&1 | Tee-Object -FilePath (Join-Path $run 'equipment-results.txt')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $exe $run --large-tuning 2>&1 | Tee-Object -FilePath (Join-Path $run 'tuning-results.txt')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $exe $run --large-noise 2>&1 | Tee-Object -FilePath (Join-Path $run 'noise-results.txt')
}
exit $LASTEXITCODE
