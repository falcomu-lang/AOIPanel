param(
    [Parameter(Mandatory=$true)][string]$SdkDirectory,
    [string]$Output,
    [switch]$Windows,
    [switch]$FullImage
)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$sdk=(Resolve-Path -LiteralPath $SdkDirectory).Path
if(!(Test-Path -LiteralPath (Join-Path $sdk 'VisionAuto.Sdk.dll') -PathType Leaf)){
    throw 'Select the SDK_模擬版 folder that contains VisionAuto.Sdk.dll.'
}
if(Test-Path -LiteralPath (Join-Path $sdk 'VisionAuto.Core.dll')){
    throw 'This build accepts only the VisionAuto SDK STUB distribution.'
}
if(!$Output){$Output=Join-Path $repo ('TestRuns\visionauto-sdk-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))}
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $Output){throw 'Use a new output directory.'}
$locator=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild=& $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if(!$msbuild){throw 'Install Visual Studio MSBuild x64 and the .NET Framework 4.7.2 targeting pack.'}
$buildName='VisionAutoSdkDemo'
& (Join-Path $repo 'build.ps1') -OutputName $buildName
if($LASTEXITCODE -ne 0){exit $LASTEXITCODE}

$app=(New-Item -ItemType Directory -Path (Join-Path $Output 'app')).FullName
$outputFolder=Join-Path $repo "AoiStation\bin\x64\$buildName"
Copy-Item -LiteralPath (Join-Path $outputFolder 'AoiStation.exe') -Destination $app
$config=Join-Path $outputFolder 'AoiStation.exe.config'
if(Test-Path -LiteralPath $config){Copy-Item -LiteralPath $config -Destination $app}
$project=Join-Path $repo 'Integration\VisionAutoSdk\VisionAutoSdkAdapter.csproj'
& $msbuild $project /nologo /m:1 /nr:false /v:minimal /p:UseSharedCompilation=false /p:Configuration=Release /p:Platform=x64 "/p:StationExe=$app\AoiStation.exe" "/p:OutputPath=$app" "/p:VisionAutoSdkDir=$sdk"
if($LASTEXITCODE -ne 0){exit $LASTEXITCODE}

foreach($file in Get-ChildItem -LiteralPath $sdk -File -Filter '*.dll'){
    $copy=Join-Path $app $file.Name
    if((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $copy).Hash){
        throw "SDK copy differs: $($file.Name)"
    }
}
$recipeDir=(New-Item -ItemType Directory -Path (Join-Path $Output 'recipe')).FullName
Copy-Item -LiteralPath (Join-Path $sdk 'examples\stub_recipe.json') -Destination (Join-Path $recipeDir 'stub_recipe.json')
$acceptance=Join-Path $repo "Acceptance\bin\x64\$buildName\Acceptance.exe"
$testArgs=@($Output)
if($FullImage){$testArgs+='--visionauto-sdk-full'}
else {
    $testArgs+='--visionauto-sdk'
    if($Windows){$testArgs+='--windows'}
}
$previousConfig=$env:VISIONAUTO_STUB_CONFIG
try {
    $env:VISIONAUTO_STUB_CONFIG=Join-Path $app 'VisionAuto.Sdk.Stub.json'
    & $acceptance @testArgs | Tee-Object -FilePath (Join-Path $Output 'results.txt')
    $exitCode=$LASTEXITCODE
} finally {
    $env:VISIONAUTO_STUB_CONFIG=$previousConfig
}
if($exitCode -eq 0){Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'OpenSdkDemo.cmd') -Destination $Output}
exit $exitCode
