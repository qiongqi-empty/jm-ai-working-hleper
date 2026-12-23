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
$save = Find-Setting $dialog 'SaveSettings'
$save.GetCurrentPattern($invoke).Invoke()
