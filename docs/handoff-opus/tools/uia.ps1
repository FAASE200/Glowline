param([string]$Action="list",[int]$Index=0,[int]$Delay=0,[string]$Name="")
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$A=[System.Windows.Automation.AutomationElement]
$p=(Get-Process Glowline).Id
$w=$A::RootElement.FindFirst("Children",(New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty,$p)))
Add-Type @"
using System.Runtime.InteropServices;public static class M{[DllImport("user32.dll")]public static extern bool SetCursorPos(int x,int y);}
"@
if($Action -eq "open"){ [M]::SetCursorPos(900,500); Start-Sleep -Milliseconds 300; [M]::SetCursorPos(960,540); Start-Sleep -Milliseconds 700;  $b=$w.FindFirst("Descendants",(New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty,"SettingsButton"))); $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); exit }
$type= if($Action -like "*radio*"){[System.Windows.Automation.ControlType]::RadioButton}else{[System.Windows.Automation.ControlType]::CheckBox}
$cbs=$w.FindAll("Descendants",(New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty,$type)))
$vis=@($cbs | Where-Object { -not $_.Current.IsOffscreen -and $_.Current.BoundingRectangle.Width -gt 0 })
if($Action -like "list*"){ $i=0; foreach($c in $vis){ $r=$c.Current.BoundingRectangle; "{0} {1} {2},{3} {4}x{5}" -f $i,$c.Current.Name,$r.X,$r.Y,$r.Width,$r.Height; $i++ }; exit }
Start-Sleep -Milliseconds $Delay
$t= if($Name){ $vis | Where-Object { $_.Current.Name -eq $Name } | Select-Object -First 1 } else { $vis[$Index] }
if($Action -like "*radio*"){ $t.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } else { $t.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
