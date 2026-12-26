# Runs only on a fresh GitHub-hosted Windows VM, with no user installation.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This test is for a disposable GitHub-hosted runner.'
}
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWorkAssistant'
$defaultExe = Join-Path $env:LOCALAPPDATA 'Programs\AIWorkAssistant\AIWorkAssistant.exe'
if ((Test-Path $registry) -or (Test-Path $defaultExe)) { throw 'Expected a clean machine.' }

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Wizard {
    private delegate bool Visitor(IntPtr h, IntPtr data);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr h, Visitor callback, IntPtr data);
    [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr h, uint msg, UIntPtr w, IntPtr l);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
    public static IntPtr Control(IntPtr parent, int id) {
        if (parent == IntPtr.Zero) return IntPtr.Zero;
        IntPtr result = IntPtr.Zero;
        EnumChildWindows(parent, (child,unused) => {
            if (GetDlgCtrlID(child)==id && IsWindowVisible(child) && IsWindowEnabled(child)) {
                result = child;
                return false;
            }
            return true;
        },IntPtr.Zero);
        return result;
    }
    public static void Click(IntPtr button) {
        if (!PostMessage(button,0xF5,UIntPtr.Zero,IntPtr.Zero)) throw new Exception("BM_CLICK failed");
    }
    public static void Directory(IntPtr edit,string value) {
        if (SendMessage(edit,0xC,IntPtr.Zero,value)==IntPtr.Zero) throw new Exception("WM_SETTEXT failed");
    }
}
'@

function Wait-ForResult([string]$Description, [scriptblock]$Check) {
    $limit = [DateTime]::UtcNow.AddSeconds(75)
    do {
        Start-Sleep -Milliseconds 300
        $value = & $Check
        if ($value) {
            Write-Host "PASS $Description"
            return $value
        }
    } while ([DateTime]::UtcNow -lt $limit)
    throw "Timed out waiting for $Description"
}

$parent = if (Test-Path 'D:\') { 'D:\' } else { $env:RUNNER_TEMP }
$folder = Join-Path $parent "AI 助手测试 $([guid]::NewGuid())"
$exe = Join-Path $folder 'AIWorkAssistant.exe'
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$setup = Start-Process -FilePath ".\dist\AIWorkAssistant-v$version-Setup-x64.exe" -PassThru
$next = Wait-ForResult 'welcome page' {
    $setup.Refresh()
    $h = [Wizard]::Control($setup.MainWindowHandle,1)
    if ($h -ne [IntPtr]::Zero) { $h }
}
if ($setup.MainWindowTitle -notlike "*v$version*") { throw 'Installer version missing.' }
[Wizard]::Click($next)
$edit = Wait-ForResult 'directory page before installation' {
    $h = [Wizard]::Control($setup.MainWindowHandle,1019)
    if ($h -ne [IntPtr]::Zero) { $h }
}
if ((Test-Path $registry) -or (Test-Path $defaultExe)) { throw 'Installed before confirmation.' }
Write-Host "Selecting $folder"
[Wizard]::Directory($edit,$folder)
$install = Wait-ForResult 'install button' {
    $h = [Wizard]::Control($setup.MainWindowHandle,1)
    if ($h -ne [IntPtr]::Zero) { $h }
}
[Wizard]::Click($install)
$null = Wait-ForResult 'custom installation location' {
    (Get-ItemPropertyValue -Path $registry -Name InstallLocation -ErrorAction SilentlyContinue) -eq $folder
}
if ((Test-Path $defaultExe) -or !(Test-Path $exe)) { throw 'Unexpected program location.' }
$finish = Wait-ForResult 'finish button' {
    $h = [Wizard]::Control($setup.MainWindowHandle,1)
    if ($h -ne [IntPtr]::Zero) { $h }
}
# Synthetic project for the installed WPF picker. Use only on this disposable runner.
$studio = Join-Path $env:LOCALAPPDATA 'AIWorkAssistant\Studio'
New-Item -ItemType Directory -Path $studio -Force | Out-Null
$project = Join-Path $studio 'project.json'
@{
    TextBlocksOnly = $true
    Shots = @(@{ Episode = 1; Number = 1; Title = 'Test'; Source = 'ep1.md'; Prompt = '@青禾观景室礼装：角色' })
    Images = @('a/冬装.png', 'b/青禾观景厅礼服.png')
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $project -Encoding utf8
[Wizard]::Click($finish)
if (!$setup.WaitForExit(30000) -or $setup.ExitCode -ne 0) { throw 'Installer did not finish.' }
$app = Wait-ForResult 'launch from the custom folder' {
    Get-Process AIWorkAssistant -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $exe -and $_.MainWindowTitle -like "*AI工作助手*v$version*" } |
        Select-Object -First 1
}
powershell.exe -NoProfile -NonInteractive -File ./installer/check-settings.ps1 -MainHandle ($app.MainWindowHandle.ToInt64())
if ($LASTEXITCODE -ne 0) { throw 'Workflow settings check failed.' }
$null = Wait-ForResult 'manual binding persisted and original prompt intact' {
    $saved = Get-Content $project -Raw | ConvertFrom-Json
    $saved.Choices.'青禾观景室礼装' -eq 'b/青禾观景厅礼服.png' -and $saved.Shots[0].Prompt -eq '@青禾观景室礼装：角色'
}
$settings = Join-Path $env:LOCALAPPDATA 'AIWorkAssistant\Data\workflows.json'
$null = Wait-ForResult 'default popup timeout 3 seconds, saved 7 seconds without changing hotkeys' {
    $reference = Get-Content $settings -Raw | ConvertFrom-Json | Where-Object { $_.definition.id -eq 'jimeng.reference' }
    $reference.allowSingleOption -eq $false -and $reference.popupTimeoutSeconds -eq 7 -and $reference.key -eq 'F9' -and $reference.toggleKey -eq 'Ctrl+F9'
}
$bundled = @(Get-Content $settings -Raw | ConvertFrom-Json | Where-Object { $_.packManaged } | ForEach-Object { $_.definition.id })
if ('jimeng.reference' -notin $bundled -or 'jimeng.check' -notin $bundled) { throw 'Missing bundled workflows.' }
if (!$app.CloseMainWindow() -or !$app.WaitForExit(20000)) { throw 'App did not close.' }
$env:AssistantHome = $folder
dotnet run --project installer/PopupTest -c Release
if ($LASTEXITCODE -ne 0) { throw 'Installed model or popup selection check failed.' }
Start-Process -FilePath (Join-Path $folder 'Uninstall.exe') -ArgumentList '/S' -Wait
$null = Wait-ForResult 'uninstall' { !(Test-Path $exe) -and !(Test-Path $registry) }
