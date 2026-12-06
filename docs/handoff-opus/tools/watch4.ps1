param([int]$Seconds=40,[string]$Name="lum")
$root="$PSScriptRoot\..\out"; New-Item -ItemType Directory $root -Force | Out-Null
$out="$root\watch-$Name"; Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class Watch4 {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  // mean luma of the whole downscaled frame, 0..255
  public static double Mean(Bitmap small){
    var d=small.LockBits(new Rectangle(0,0,small.Width,small.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    byte[] buf=new byte[d.Stride*d.Height]; Marshal.Copy(d.Scan0,buf,0,buf.Length); small.UnlockBits(d);
    double sum=0; int n=0;
    for(int y=0;y<small.Height;y++) for(int x=0;x<small.Width;x++){ int i=y*d.Stride+x*4; sum+=(buf[i]*18+buf[i+1]*183+buf[i+2]*54)>>8; n++; }
    return sum/n;
  }
}
'@
[Watch4]::SetProcessDPIAware() | Out-Null
$b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp=New-Object System.Drawing.Bitmap $b.Width,$b.Height; $g=[System.Drawing.Graphics]::FromImage($bmp)
$small=New-Object System.Drawing.Bitmap 192,108; $sg=[System.Drawing.Graphics]::FromImage($small)
$means=New-Object System.Collections.Generic.List[double]; $times=New-Object System.Collections.Generic.List[double]; $keep=New-Object System.Collections.Generic.List[object]
$sw=[Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
  $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $sg.DrawImage($bmp,0,0,192,108)
  $means.Add([Watch4]::Mean($small)); $times.Add($sw.Elapsed.TotalMilliseconds); $keep.Add($small.Clone())
}
# flag frames whose mean is far below the median of the surrounding 40 frames
$flag=@()
for($i=20;$i -lt $means.Count-20;$i++){
  $win=$means[($i-20)..($i+20)] | Sort-Object; $med=$win[20]
  if($med -gt 20 -and $means[$i] -lt $med*0.7){ $flag+=$i }
}
$lowest=(0..($means.Count-1) | Sort-Object { $means[$_] } | Select-Object -First 12 | ForEach-Object { "$_@$([int]$times[$_])ms=$([int]$means[$_])" }) -join " "; "lowest: $lowest"; "frames=$($means.Count) flagged=$($flag.Count) idx=$($flag -join ',') meanRange=$([math]::Round(($means|Measure-Object -Minimum).Minimum,1))..$([math]::Round(($means|Measure-Object -Maximum).Maximum,1))"
if($flag.Count -gt 0){ $f=$flag[0]; for($i=[Math]::Max(0,$f-4);$i -le [Math]::Min($means.Count-1,$f+8);$i++){ $keep[$i].Save("$out\s$('{0:D4}' -f $i)_t$([int]$times[$i])_m$([int]$means[$i]).png") } }
