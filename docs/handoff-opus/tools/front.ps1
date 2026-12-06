# Brings Glowline to the front so screen captures see it.
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Fg { [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int c); [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f); }
'@
$p=Get-Process Glowline -ErrorAction SilentlyContinue | Select-Object -First 1
if ($p) { [Fg]::ShowWindow($p.MainWindowHandle,9) | Out-Null; [Fg]::SetWindowPos($p.MainWindowHandle,[IntPtr](-1),0,0,0,0,3) | Out-Null; [Fg]::SetForegroundWindow($p.MainWindowHandle) | Out-Null }
