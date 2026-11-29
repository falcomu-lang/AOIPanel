$ErrorActionPreference = 'Stop'
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Install Visual Studio MSBuild and the .NET Framework 4.7.2 targeting pack.' }
& $msbuild (Join-Path $PSScriptRoot 'FixtureWorker\FixtureWorker.csproj') /t:Build /m:1 /nr:false /nologo /v:minimal /p:Configuration=Release /p:Platform=x64 /p:UseSharedCompilation=false
exit $LASTEXITCODE
