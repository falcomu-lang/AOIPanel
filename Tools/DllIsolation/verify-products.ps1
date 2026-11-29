param([string]$Output,[switch]$FullSize,[switch]$HistoryWindow)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (!$Output) { $Output=Join-Path $repo ('TestRuns\product-isolation-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')) }
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $Output){throw 'Use a new output directory.'}
if($FullSize -and $HistoryWindow){throw 'Use -HistoryWindow with the three small fault cases.'}
& (Join-Path $repo 'build.ps1')
if($LASTEXITCODE){exit $LASTEXITCODE}
$locator=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild=& $locator -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
& $msbuild (Join-Path $PSScriptRoot 'ProductFixture.csproj') /nologo /v:minimal /nr:false /m:1 /p:Configuration=Release /p:Platform=x64 /p:UseSharedCompilation=false /p:BuildProjectReferences=false
if($LASTEXITCODE){exit $LASTEXITCODE}
$app=(New-Item -ItemType Directory -Path (Join-Path $Output 'app') -Force).FullName
foreach($file in 'AoiStation.exe','ProductDetector.dll','SeamFixture.dll'){
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "bin\product\Release\$file") -Destination $app
}
$arguments=@('--product-isolation')
$cases=@('crash','hang','late')
if($FullSize){$arguments+='--full';$cases=@('crash','hang')}
if(!$FullSize){
    $legacy=(New-Item -ItemType Directory -Path (Join-Path $Output 'legacy-app')).FullName
    foreach($file in 'AoiStation.exe','SeamFixture.dll'){Copy-Item -LiteralPath (Join-Path $app $file) -Destination $legacy}
    Copy-Item -LiteralPath (Join-Path $app 'ProductDetector.dll') -Destination (Join-Path $legacy 'DetectorAdapter.dll')
}
$priorFault=$env:AOI_PRODUCT_TEST_FAULT
try {
    foreach($case in $cases){
        $env:AOI_PRODUCT_TEST_FAULT=$case
        $dir=(New-Item -ItemType Directory -Path (Join-Path $Output $case)).FullName
        & (Join-Path $repo 'Acceptance\bin\x64\Release\Acceptance.exe') $dir @arguments | Tee-Object -FilePath (Join-Path $dir 'log.txt')
        if($LASTEXITCODE){exit $LASTEXITCODE}
        $deadline=[DateTime]::UtcNow.AddSeconds(10)
        do {
            $live=@(Get-ChildItem -LiteralPath (Join-Path $dir 'trace') -Filter '*.worker' | ForEach-Object {
                Get-Process -Id ([int]$_.BaseName) -ErrorAction SilentlyContinue | Where-Object ProcessName -eq 'AoiStation'
            })
            if($live.Count){Start-Sleep -Milliseconds 100}
        } while($live.Count -and [DateTime]::UtcNow -lt $deadline)
        if($live.Count){throw "Inspector processes still alive after station exit: $($live.Id)"}
        Add-Content -LiteralPath (Join-Path $dir 'log.txt') -Value 'PASS station exited; zero surviving inspection workers.'
    }
    if($HistoryWindow){
        & (Join-Path $repo 'Acceptance\bin\x64\Release\Acceptance.exe') $Output --product-history | Tee-Object -FilePath (Join-Path $Output 'history-window.txt')
        if($LASTEXITCODE){exit $LASTEXITCODE}
    }
} finally { $env:AOI_PRODUCT_TEST_FAULT=$priorFault }
