# Invoked by smoke.ps1 with Windows PowerShell and the .NET Framework UIA client.
param([Parameter(Mandatory)][long]$MainHandle)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Use only on a disposable GitHub-hosted runner.'
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SettingsWindow {
    public delegate bool Visitor(IntPtr handle, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, Visitor visit, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    public static IntPtr[] Windows(IntPtr main) {
        var result = new System.Collections.Generic.List<IntPtr>();
        EnumThreadWindows(GetWindowThreadProcessId(main, IntPtr.Zero), (h, data) => {
            if (IsWindowVisible(h)) result.Add(h);
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr handle, uint cmd);
}
'@

function Find-Setting([IntPtr]$Window, [string]$Id) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($Window)
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    for ($i = 0; $i -lt 50; $i++) {
        $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 200
    }
    throw "Missing settings control $Id"
}

$main = [IntPtr]$MainHandle
$invoke = [System.Windows.Automation.InvokePattern]::Pattern
foreach ($id in @('ScriptTab','BoardTab','InboxTab','GroupName')) { $null = Find-Setting $main $id }
$button = Find-Setting $main 'WorkflowSettings'
$button.GetCurrentPattern($invoke).Invoke()
for ($i = 0; $i -lt 50; $i++) {
    Start-Sleep -Milliseconds 200
    $dialog = [SettingsWindow]::GetWindow($main, 6) # GW_ENABLEDPOPUP
    if ($dialog -ne $main -and $dialog -ne [IntPtr]::Zero) { break }
}
$edit = Find-Setting $dialog 'PopupTimeout'
$value = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
if ($value.Current.IsReadOnly -or $value.Current.Value -ne '3') { throw 'Expected editable three-second default.' }
$value.SetValue('7')
$single = (Find-Setting $dialog 'SingleOption').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($single.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { throw 'Single option mode not enabled.' }
$single.Toggle()
$save = Find-Setting $dialog 'SaveSettings'
$save.GetCurrentPattern($invoke).Invoke()

# WPF Popup has its own HWND. Restrict discovery to this app's UI thread.
function Find-Suggestion {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'BindSuggestion')
    for ($i = 0; $i -lt 50; $i++) {
        Start-Sleep -Milliseconds 200
        foreach ($hwnd in [SettingsWindow]::Windows($main)) {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
            $row = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if ($row) { return $row }
        }
    }
    throw 'Missing asset suggestion'
}
for ($i = 0; $i -lt 50 -and [SettingsWindow]::GetWindow($main, 6) -ne $main; $i++) { Start-Sleep -Milliseconds 200 }
(Find-Setting $main 'OpenGroup').GetCurrentPattern($invoke).Invoke()
$null = Find-Setting $main 'ShotProblem'
if ((Find-Setting $main 'AssetStatus').Current.Name -ne '!') { throw 'Missing asset warning expected.' }
(Find-Setting $main 'PickAsset').GetCurrentPattern($invoke).Invoke()
(Find-Suggestion).GetCurrentPattern($invoke).Invoke()
for ($i = 0; $i -lt 50; $i++) {
    Start-Sleep -Milliseconds 200
    if ((Find-Setting $main 'AssetStatus').Current.Name -eq [string][char]0x2713) { break }
}
if ($i -ge 50) { throw 'Binding did not clear the warning.' }
Write-Host 'PASS installed storyboard badge and suggestion popup'
