function New-FixtureImages([string]$Directory) {
    foreach ($name in @('OK','NG')) {
        $pixels = New-Object byte[] (64*500)
        for ($i=0;$i -lt $pixels.Length;$i++) { $pixels[$i]=($i*7)%251 }
        $pixels[0] = [byte]($name -eq 'OK')
        [IO.File]::WriteAllBytes((Join-Path $Directory "$name.raw"),$pixels)
        @{ File="$name.raw"; Width=64; Height=500; Stride=64; Channels=1; ExpectedPass=($name -eq 'OK'); ExpectedGrade=$name }
    }
}
