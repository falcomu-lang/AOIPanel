param([string]$SaperaManaged,[string]$Lsi8181Dll,[ValidatePattern('^[A-Za-z0-9_-]+$')][string]$OutputName='Release')
$ErrorActionPreference = 'Stop'
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = Get-ChildItem -Path "${env:ProgramFiles}\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\amd64\MSBuild.exe", "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\amd64\MSBuild.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (!$msbuild -and (Test-Path $locator)) {
    $msbuild = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}
if (!$msbuild) { throw 'Install Visual Studio MSBuild with .NET desktop tools and the 4.7.2 targeting pack.' }
$deviceProperties = @("/p:AoiOutputName=$OutputName")
if ($SaperaManaged) { $deviceProperties += '/p:SaperaManaged=' + (Resolve-Path -LiteralPath $SaperaManaged).Path }
if ($Lsi8181Dll) {
    if ([IO.Path]::GetFileName($Lsi8181Dll) -ine 'LSI8181_64.dll') { throw 'Specify the x64 LSI8181_64.dll.' }
    $deviceProperties += '/p:Lsi8181Dll=' + (Resolve-Path -LiteralPath $Lsi8181Dll).Path
}
& $msbuild (Join-Path $PSScriptRoot 'AOI.sln') /m:1 /nr:false /nologo /v:minimal /p:UseSharedCompilation=false /p:Configuration=Release /p:Platform=x64 @deviceProperties
exit $LASTEXITCODE
