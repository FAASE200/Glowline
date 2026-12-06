param([string]$Video="bg-f949737a78a3f6a93e70ff79.mp4",[double]$Speed=1,[string]$Extra="")
taskkill /F /IM Glowline.exe 2>$null | Out-Null
Start-Sleep -Milliseconds 600
$env:GLOWLINE_DATA_DIR='C:\Users\faaS\glowline-test'
python -I "$PSScriptRoot\variant.py" "BackgroundFile=`"$Video`"" "BackgroundSpeed=$Speed" BackgroundKind=3 | Out-Null
$exe="$PSScriptRoot\..\..\..\Glowline\bin\Debug\net10.0-windows10.0.19041.0\Glowline.exe"
if ($Extra) { Start-Process $exe -ArgumentList $Extra } else { Start-Process $exe }
Start-Sleep 7
& "$PSScriptRoot\front.ps1"
