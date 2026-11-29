param([string]$Output,[switch]$FullSize)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (!$Output) { $Output=Join-Path $repo ('TestRuns\dll-isolation-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')) }
$Output=[IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a new test output directory.' }
& (Join-Path $repo 'build.ps1')
if ($LASTEXITCODE) {exit $LASTEXITCODE}
& (Join-Path $repo 'Tools\DllEndurance\build.ps1')
if ($LASTEXITCODE) {exit $LASTEXITCODE}
$locator=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild=& $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
& $msbuild (Join-Path $PSScriptRoot 'FixtureAdapter.csproj') /t:Build /m:1 /nr:false /nologo /v:minimal /p:Configuration=Release /p:Platform=x64 /p:UseSharedCompilation=false
if ($LASTEXITCODE) {exit $LASTEXITCODE}
$app=(New-Item -ItemType Directory -Path (Join-Path $Output 'app') -Force).FullName
$release=Join-Path $repo 'AoiStation\bin\x64\Release'
Copy-Item -LiteralPath (Join-Path $release 'AoiStation.exe') -Destination $app
if(Test-Path (Join-Path $release 'AoiStation.exe.config')) {Copy-Item -LiteralPath (Join-Path $release 'AoiStation.exe.config') -Destination $app}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin\x64\Release\DetectorAdapter.dll') -Destination $app
$worker=Join-Path $repo 'Tools\DllEndurance\FixtureWorker\bin\x64\Release'
foreach ($file in 'FixtureWorker.exe','EnduranceFixture.dll','DllEndurance.exe','station-fixture.json') {
    Copy-Item -LiteralPath (Join-Path $worker $file) -Destination $app
}
$entry=if($FullSize){'--isolated-full'}else{'--isolated-station'}
& (Join-Path $repo 'Acceptance\bin\x64\Release\Acceptance.exe') $Output $entry 2>&1 | Tee-Object -FilePath (Join-Path $Output 'results.txt')
exit $LASTEXITCODE
