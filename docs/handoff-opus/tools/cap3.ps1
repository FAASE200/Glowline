param([int]$Seconds=14)
$root="$PSScriptRoot\..\out"; New-Item -ItemType Directory $root -Force | Out-Null; $out="$root\cap3"; Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System.Runtime.InteropServices;
public static class D3 { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
'@
[D3]::SetProcessDPIAware() | Out-Null
$b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp=New-Object System.Drawing.Bitmap $b.Width,$b.Height; $g=[System.Drawing.Graphics]::FromImage($bmp)
$small=New-Object System.Drawing.Bitmap 480,270; $sg=[System.Drawing.Graphics]::FromImage($small)
$frames=New-Object System.Collections.Generic.List[object]; $times=New-Object System.Collections.Generic.List[int]
$sw=[Diagnostics.Stopwatch]::StartNew()
while($sw.Elapsed.TotalSeconds -lt $Seconds){ $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $sg.DrawImage($bmp,0,0,480,270); $frames.Add($small.Clone()); $times.Add([int]$sw.Elapsed.TotalMilliseconds) }
for($i=0;$i -lt $frames.Count;$i++){ $frames[$i].Save("$out\f$('{0:D4}' -f $i)_$($times[$i]).png") }
"frames $($frames.Count)"
