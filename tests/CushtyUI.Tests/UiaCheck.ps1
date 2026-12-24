param([int]$ProcessId, [string]$Title)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -ReferencedAssemblies UIAutomationClient,UIAutomationTypes,WindowsBase -TypeDefinition @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Windows.Automation;
public static class Ev { public static List<string> Names = new List<string>();
  public static void OnFocus(object s, AutomationFocusChangedEventArgs e) { try { lock (Names) Names.Add(((AutomationElement)s).Current.Name); } catch (Exception) { } } }
public static class Win { [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }
"@
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$fail = @()
function Check($ok, $what) { if (-not $ok) { $script:fail += $what; "FAIL: $what" } }
function Prop($p, $v) { New-Object System.Windows.Automation.PropertyCondition $p, $v }
$win = $null
for ($i = 0; $i -lt 40 -and -not $win; $i++) { $win = $AE::RootElement.FindFirst($TS::Children, (New-Object System.Windows.Automation.AndCondition (Prop $AE::ProcessIdProperty $ProcessId), (Prop $AE::NameProperty $Title))); if (-not $win) { Start-Sleep -Milliseconds 250 } }
if (-not $win) { "FAIL: no window named '$Title' of process $ProcessId over UI Automation"; exit 1 }
Check ($win.Current.FrameworkId -eq 'CushtyUI') "framework id is CushtyUI"
Check ($win.Current.ControlType -eq $CT::Window) "the root is a window"
$culture = $win.GetCurrentPropertyValue($AE::CultureProperty)
Check ($null -ne $culture -and $culture.Name.Length -gt 0) "the window says the language it shows ($culture)"
[Win]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle) | Out-Null; Start-Sleep -Milliseconds 800
$tabs = $win.FindAll($TS::Descendants, (Prop $AE::ControlTypeProperty $CT::TabItem)); $names = @(); foreach ($t in $tabs) { $names += $t.Current.Name }
Check ($names.Count -ge 20) "the sidebar has its pages as tabs ($($names.Count))"
$elements = 0; $unnamed = 0
# A page slides in over some hundred ms, longer on a busy machine, and elements of the one leaving are gone as it is
# walked: wait until the count of elements is the same twice, and walk again if one vanished under the walk.
function Settled() { $last = -1; for ($k = 0; $k -lt 40; $k++) { try { $c = $win.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition).Count } catch { $c = -2 }; if ($c -eq $last -and $c -gt 0) { return }; $last = $c; Start-Sleep -Milliseconds 250 } }
foreach ($n in $names) {
  $tab = $win.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition (Prop $AE::NameProperty $n), (Prop $AE::ControlTypeProperty $CT::TabItem)))
  try { $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { Check $false "page $n selects"; continue }
  $un = $null
  for ($attempt = 0; $attempt -lt 4 -and $null -eq $un; $attempt++) {
    Settled
    try {
      $all = $win.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition); $found = @()
      foreach ($e in $all) { $t = $e.Current.ControlType; if ($t -notin $CT::Pane, $CT::Group, $CT::Text, $CT::Custom -and [string]::IsNullOrWhiteSpace($e.Current.Name)) { $found += "$($t.ProgrammaticName) on page $n at $([int]$e.Current.BoundingRectangle.X),$([int]$e.Current.BoundingRectangle.Y)" } }
      $un = $found; $elements += $all.Count
    } catch { Start-Sleep -Milliseconds 300 }   # an element went away under the walk: the page was still changing
  }
  if ($null -eq $un) { Check $false "page $n could be walked"; continue }
  $unnamed += $un.Count; $un | Select -First 3 | % { "unnamed $_" }
}
"pages $($names.Count), elements $elements, unnamed $unnamed"
Check ($unnamed -eq 0) "every control on every page is named"
# Toggle: a checkbox
$homeTab = $win.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition (Prop $AE::NameProperty 'Buttons and choices'), (Prop $AE::ControlTypeProperty $CT::TabItem)))
$homeTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 500
$cb = $win.FindFirst($TS::Descendants, (Prop $AE::ControlTypeProperty $CT::CheckBox))
if ($cb) { $tg = $cb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern); $before = $tg.Current.ToggleState; $tg.Toggle(); Start-Sleep -Milliseconds 500; $after = $tg.Current.ToggleState; $tg.Toggle(); Start-Sleep -Milliseconds 500
  Check ($before -ne $after -and $tg.Current.ToggleState -eq $before) "a checkbox toggles through UI Automation and back" } else { Check $false "a checkbox is there" }
# RangeValue: the width slider on Text
$win.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition (Prop $AE::NameProperty 'Text'), (Prop $AE::ControlTypeProperty $CT::TabItem))).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 500
$sl = $win.FindFirst($TS::Descendants, (Prop $AE::ControlTypeProperty $CT::Slider))
if ($sl) { $rv = $sl.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern); $rv.SetValue(300); Start-Sleep -Milliseconds 500; Check ([int]$rv.Current.Value -eq 300) "a slider is set through RangeValue ($($rv.Current.Value))" } else { Check $false "a slider is there" }
# Value, focus and its event, and hit testing
[System.Windows.Automation.Automation]::AddAutomationFocusChangedEventHandler([System.Windows.Automation.AutomationFocusChangedEventHandler]([Ev].GetMethod('OnFocus')).CreateDelegate([System.Windows.Automation.AutomationFocusChangedEventHandler])); Start-Sleep -Milliseconds 500
$edit = $win.FindFirst($TS::Descendants, (Prop $AE::NameProperty 'Search pages'))
$edit.SetFocus(); Start-Sleep -Milliseconds 1000
Check ($edit.Current.HasKeyboardFocus) "SetFocus puts the keyboard focus on the field"
Check ($AE::FocusedElement.Current.Name -eq 'Search pages') "UI Automation's focused element is the field"
$edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('slider'); Start-Sleep -Milliseconds 500
Check ($edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -eq 'slider') "a field's value is set and read back"
$pt = $AE::FromPoint((New-Object System.Windows.Point ($edit.Current.BoundingRectangle.X + 20), ($edit.Current.BoundingRectangle.Y + 10)))
Check ($pt.Current.Name -eq 'Search pages') "the element at a point is the field it is over"
# Events come from UI Automation's own threads, later when the machine is busy: wait for it.
for ($i = 0; $i -lt 32 -and -not ([Ev]::Names -contains 'Search pages'); $i++) { Start-Sleep -Milliseconds 250 }
Check ([Ev]::Names -contains 'Search pages') "a focus-changed event reached the client"
[System.Windows.Automation.Automation]::RemoveAllEventHandlers()
[Win]::PostMessage([IntPtr]$win.Current.NativeWindowHandle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null  # WM_CLOSE: the app's loop ends
if ($fail.Count -eq 0) { "OK"; exit 0 } else { exit 1 }