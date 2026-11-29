param([string]$Output,[switch]$Windows)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if(!$Output){$Output=Join-Path $repo ('TestRuns\visionauto-contract-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))}
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $Output){throw 'Use a new test directory.'}
& (Join-Path $repo 'build.ps1')
if($LASTEXITCODE){exit $LASTEXITCODE}
$locator=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild=& $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
$compiler=Join-Path (Split-Path (Split-Path $msbuild)) 'Roslyn\csc.exe'
$framework=Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2'
$release=Join-Path $repo 'AoiStation\bin\x64\Release\AoiStation.exe'
$app=(New-Item -ItemType Directory -Path "$Output\app" -Force).FullName
$libs=(New-Item -ItemType Directory -Path "$Output\mock-libs").FullName
$ref=(New-Item -ItemType Directory -Path "$libs\ref").FullName
$template=(New-Item -ItemType Directory -Path "$Output\mock-template").FullName
$stage=(New-Item -ItemType Directory -Path "$Output\staged").FullName
$adapter=Join-Path $repo 'Integration\VisionAuto\VisionAutoAdapter.cs'
$core=Join-Path $PSScriptRoot 'TestLargeImage.cs'
$mock=Join-Path $PSScriptRoot 'TestInspector.cs'
function CompileTest([string]$file,[string[]]$sources,[string[]]$references){
    $refs=@($references|ForEach-Object {"/reference:$_"})
    & $compiler /nologo /target:library /platform:x64 /langversion:7.3 "/out:$file" @refs @sources
    if($LASTEXITCODE){throw "Fixture compilation failed: $file"}
}
CompileTest "$ref\VisionAuto.Core.dll" @($core) @()
Set-Content -LiteralPath "$template\Empty.cs" -Value 'internal class Empty {}'
CompileTest "$libs\OpenCvSharp.dll" @("$template\Empty.cs") @()
# Unreadable as managed metadata, to catch a regression to referencing the runtime binary.
foreach($name in 'VisionAuto.Core.dll','OpenCvSharpExtern.dll','ExtraFixture.dll'){
    [IO.File]::WriteAllText("$libs\$name","TEST DEPLOYMENT SENTINEL $name")
}
Copy-Item -LiteralPath $mock -Destination "$template\VisionAutoInspector.cs"
$project=Join-Path $repo 'AoiStation\AoiStation.csproj'
& $msbuild $project /nologo /m:1 /nr:false /v:minimal /p:UseSharedCompilation=false /p:Configuration=Release /p:Platform=x64 "/p:OutputPath=$stage" "/p:VisionAutoLibs=$libs" "/p:VisionAutoTemplate=$template"
if($LASTEXITCODE){exit $LASTEXITCODE}
if(!(Test-Path -LiteralPath "$stage\DetectorAdapter.dll")){throw 'Missing staged adapter.'}
foreach($file in Get-ChildItem -LiteralPath $libs -File -Filter '*.dll'){
    if((Get-FileHash $file.FullName).Hash -ne (Get-FileHash (Join-Path $stage $file.Name)).Hash){throw "Deployment mismatch: $($file.Name)"}
}
$probe=Start-Process -FilePath "$stage\AoiStation.exe" -ArgumentList '--product-worker',$PID -WindowStyle Hidden -PassThru
try {
    if(!$probe.WaitForExit(5000)){throw 'Staged runtime started an unauthenticated worker.'}
    if($probe.ExitCode -ne 2){throw "Unexpected worker startup code: $($probe.ExitCode)"}
} finally {if(!$probe.HasExited){$probe.Kill();$probe.WaitForExit()};$probe.Dispose()}
'PASS protected-core layout: compiled against ref, runtime and all sibling DLLs deployed verbatim; staged worker refused before authentication.' | Tee-Object -FilePath "$Output\deployment.txt"
Copy-Item -LiteralPath $release -Destination $app
CompileTest "$app\DetectorAdapter.dll" @($adapter,$core,$mock) @($release,"$framework\PresentationCore.dll","$framework\WindowsBase.dll")
& (Join-Path $repo 'Acceptance\bin\x64\Release\Acceptance.exe') $Output --visionauto-contract | Tee-Object -FilePath "$Output\results.txt"
if($LASTEXITCODE){exit $LASTEXITCODE}
if($Windows){
    $offline=(New-Item -ItemType Directory -Path "$Output\offline").FullName
    Copy-Item -LiteralPath $release -Destination $offline
    & (Join-Path $repo 'Acceptance\bin\x64\Release\Acceptance.exe') $Output --visionauto-startup | Tee-Object -FilePath "$Output\startup.txt"
}
exit $LASTEXITCODE
