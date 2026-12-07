param([string]$Exe,[int]$Seconds=20,[string]$Extra="")
# Only test builds: the user's installed Glowline stays open.
Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force
Start-Sleep -Milliseconds 800
$env:GLOWLINE_DATA_DIR='C:\Users\faaS\glowline-test'
$sw=[Diagnostics.Stopwatch]::StartNew()
$p= if ($Extra) { Start-Process $Exe -ArgumentList $Extra -PassThru } else { Start-Process $Exe -PassThru }
Start-Sleep 12
& "$PSScriptRoot\front.ps1" | Out-Null
Start-Sleep 2
$p.Refresh(); $c0=$p.TotalProcessorTime.TotalMilliseconds; $t0=[Diagnostics.Stopwatch]::StartNew()
$gpu=@()
for($i=0;$i -lt $Seconds;$i++){
  try { $s=(Get-Counter "\GPU Engine(pid_$($p.Id)*engtype_3D)\Utilization Percentage" -ErrorAction Stop).CounterSamples | Measure-Object CookedValue -Sum; $gpu+=$s.Sum } catch { Start-Sleep 1 }
}
$p.Refresh(); $c1=$p.TotalProcessorTime.TotalMilliseconds
$cpu=($c1-$c0)/$t0.Elapsed.TotalMilliseconds/[Environment]::ProcessorCount*100
"{0}: CPU {2:0.0}% | GPU3D {3:0.0}% | WS {4:0} MB | private {5:0} MB" -f (Split-Path $Exe -Leaf),0,$cpu,(($gpu|Measure-Object -Average).Average),($p.WorkingSet64/1MB),($p.PrivateMemorySize64/1MB)
