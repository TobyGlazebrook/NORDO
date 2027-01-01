# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Installs an older NordoBMS on a clean build machine, updates it, checks the overlay on a real desktop, then uninstalls it.
# Don't run this on your own PC: it replaces your NordoBMS settings.
param([Parameter(Mandatory)][string]$Older, [Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Pictures)

$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This replaces NordoBMS settings, so it only runs on a build machine.' }

Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win {
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string type, string title);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
}
'@
New-Item -ItemType Directory -Force $Pictures | Out-Null

function Wait-For([string]$What, [scriptblock]$Ready) {
    foreach ($i in 1..60) { if ($found = & $Ready) { return $found }; Start-Sleep -Milliseconds 500 }
    throw "Gave up waiting for $What"
}
function Assert-That([string]$What, $Actual) {
    if (-not $Actual) { throw "FAILED: $What" }
    Write-Host "ok: $What"
}
function Save-Picture([string]$Name) {
    $screen = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = New-Object Drawing.Bitmap $screen.Width, $screen.Height
    [Drawing.Graphics]::FromImage($image).CopyFromScreen($screen.Location, [Drawing.Point]::Empty, $screen.Size)
    $image.Save((Join-Path (Resolve-Path $Pictures) "$Name.png"))
}
function Get-Button([string]$Name) {
    $condition = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $Name
    $window = [Windows.Automation.AutomationElement]::FromHandle($script:main)
    Wait-For "button '$Name'" { $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition) }
}
function Invoke-Button([string]$Name) {
    (Get-Button $Name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Seconds 2
}

trap {
    Save-Picture 'failed'
    Get-Content (Join-Path $env:LOCALAPPDATA 'NordoBMS-Data\nordo.log') -ErrorAction SilentlyContinue
    break
}

# A pilot who has already been through setup.
$data = Join-Path $env:LOCALAPPDATA 'NordoBMS-Data'
$bms = Join-Path $env:RUNNER_TEMP 'Falcon BMS 4.38'
$ini = Join-Path $bms 'Bin\x64\IVC\IVC Client.ini'
New-Item -ItemType Directory -Force (Split-Path $ini), (Join-Path $bms 'User'), (Join-Path $data 'models') | Out-Null
[IO.File]::WriteAllText($ini, "tone = 0`r`noffset = 2`r`ncapture = CABLE Output (VB-Audio Virtual Cable)`r`n")
'x' | Set-Content (Join-Path $data 'models\part.bin')
@{ version = 1; setupComplete = $true; bmsFolder = $bms; ivcOriginalOffset = '#offset = 0'
   ivcMicrophone = @{ value = 'CABLE Output (VB-Audio Virtual Cable)'; original = 'capture = Headset'; file = $ini } } | ConvertTo-Json | Set-Content (Join-Path $data 'settings.json')

function Get-InstalledVersion { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NordoBMS').DisplayVersion }
function Get-PackageVersion { ([xml](Get-Content (Join-Path $env:LOCALAPPDATA 'NordoBMS\current\sq.version') -Raw)).package.metadata.version }
$exe = Join-Path $env:LOCALAPPDATA 'NordoBMS\current\NordoBMS.exe'
Start-Process $Older -ArgumentList '--silent' -Wait
Assert-That 'the installer put the app in place' (Test-Path $exe)
Assert-That "Windows lists the older version ($(Get-InstalledVersion))" ((Get-InstalledVersion) -eq '0.0.1')

# Running the new installer while the old version is open, as a pilot would.
$running = Start-Process $exe -PassThru
Wait-For 'the older version to open' { [Win]::FindWindow([NullString]::Value, 'NordoBMS') -ne 0 } | Out-Null
Start-Process $Setup -ArgumentList '--silent' -Wait
Assert-That 'the installer closed the running version' $running.HasExited
Assert-That "the new version is in place ($(Get-PackageVersion))" ((Get-PackageVersion) -eq $Version)
# The installer leaves out the part after the dash here.
Assert-That "Windows lists the new version ($(Get-InstalledVersion))" ((Get-InstalledVersion) -eq $Version.Split('-')[0])
Assert-That 'only one version is installed' (@(Get-ChildItem $env:LOCALAPPDATA -Directory -Filter 'NordoBMS*' | Where-Object Name -ne 'NordoBMS-Data').Count -eq 1)
$kept = Get-Content (Join-Path $data 'settings.json') -Raw | ConvertFrom-Json
Assert-That 'updating kept the settings' ($kept.setupComplete -and $kept.bmsFolder -eq $bms -and $kept.ivcOriginalOffset -eq '#offset = 0')
Assert-That 'updating kept the speech model' (Test-Path (Join-Path $data 'models\part.bin'))
Assert-That "updating left IVC's settings alone" ([IO.File]::ReadAllText($ini).Contains('offset = 2'))
Assert-That 'there is a Start menu shortcut' (Get-ChildItem ([Environment]::GetFolderPath('Programs')) -Recurse -Filter 'NordoBMS*.lnk')

Get-Process NordoBMS -ErrorAction SilentlyContinue | Stop-Process -Force
$app = Start-Process $exe -PassThru
$main = Wait-For 'the main window' { $app.Refresh(); if ($app.HasExited) { throw "The app closed with code $($app.ExitCode)" }; $h = [Win]::FindWindow([NullString]::Value, 'NordoBMS'); if ($h -ne 0) { $h } }
$overlay = Wait-For 'the overlay' { $h = [Win]::FindWindow([NullString]::Value, 'NordoBMS captions'); if ($h -ne 0) { $h } }
Start-Sleep -Seconds 3
Save-Picture 'home'

$passThrough = 0x20; $toolWindow = 0x80; $noActivate = 0x8000000; $topmost = 0x8
$style = [long][Win]::GetWindowLongPtr($overlay, -20)
Assert-That 'the overlay lets clicks through' ($style -band $passThrough)
Assert-That 'the overlay never takes focus' ($style -band $noActivate)
Assert-That 'the overlay stays out of Alt+Tab' ($style -band $toolWindow)
Assert-That 'the overlay is always on top' ($style -band $topmost)
Assert-That 'the app runs below normal priority' ((Get-Process -Id $app.Id).PriorityClass -eq 'BelowNormal')

Invoke-Button 'Move or resize the overlay'

# A bright full-screen window stands in for the game.
$game = New-Object Windows.Forms.Form -Property @{ FormBorderStyle = 'None'; WindowState = 'Maximized'; BackColor = 'Magenta' }
$game.Show()
$game.Activate()
foreach ($i in 1..30) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 100 }
Save-Picture 'overlay-moving'
$style = [long][Win]::GetWindowLongPtr($overlay, -20)
Assert-That 'the overlay can be dragged while moving it' (-not ($style -band $passThrough))
$rect = New-Object Win+Rect
[void][Win]::GetWindowRect($overlay, [ref]$rect)
Assert-That "the overlay is big enough to read ($($rect.Right - $rect.Left) x $($rect.Bottom - $rect.Top))" (($rect.Bottom - $rect.Top) -gt 120)

$picture = [Drawing.Bitmap]::FromFile((Resolve-Path (Join-Path $Pictures 'overlay-moving.png')))
$clear = 0; $tinted = 0; $solid = 0
for ($x = $rect.Left + 10; $x -lt $rect.Right - 10; $x += 3) {
    for ($y = $rect.Top + 4; $y -lt $rect.Bottom - 4; $y++) {
        $c = $picture.GetPixel($x, $y)
        if ($c.R -gt 240 -and $c.B -gt 240 -and $c.G -lt 15) { $clear++ }
        elseif ($c.R -gt 50 -and $c.R -lt 100 -and $c.B -gt 50 -and $c.B -lt 110 -and $c.G -lt 40) { $tinted++ }
        elseif ($c.R -lt 30 -and $c.B -lt 50) { $solid++ }
    }
}
$picture.Dispose()
Assert-That "the game shows between captions ($clear clear points)" ($clear -gt 500)
Assert-That "the game shows through the caption background ($tinted tinted points, $solid solid)" ($tinted -gt 10000 -and $tinted -gt 2 * $solid)

# Drag each side with the real mouse, the way a person would.
function Move-Side([int]$From, [int]$By) {
    $y = [int](($rect.Top + $rect.Bottom) / 2)
    [void][Win]::SetCursorPos($From, $y); Start-Sleep -Milliseconds 200
    [Win]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
    foreach ($i in 1..10) { [void][Win]::SetCursorPos($From + [int]($By * $i / 10), $y); Start-Sleep -Milliseconds 50 }
    [Win]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 500
    $after = New-Object Win+Rect
    [void][Win]::GetWindowRect($overlay, [ref]$after)
    $after
}
$wider = Move-Side ($rect.Right - 6) 100
Assert-That "dragging the right side widens it ($($rect.Left)-$($rect.Right) to $($wider.Left)-$($wider.Right))" ([Math]::Abs($wider.Right - $rect.Right - 100) -le 3 -and $wider.Left -eq $rect.Left)
$narrower = Move-Side ($wider.Left + 6) 60
Assert-That "dragging the left side narrows it ($($narrower.Left)-$($narrower.Right))" ([Math]::Abs($narrower.Left - $wider.Left - 60) -le 3 -and [Math]::Abs($narrower.Right - $wider.Right) -le 3)
$saved = (Get-Content (Join-Path $data 'settings.json') -Raw | ConvertFrom-Json).overlay.width
Assert-That "the new width is saved ($saved)" ([Math]::Abs($saved - 660) -le 6)
$game.Close()
Assert-That 'the overlay did not take focus' ([Win]::GetForegroundWindow() -ne $overlay)

Invoke-Button 'Done'

# Print a briefing the way BMS does, while the app is running.
New-Item -ItemType Directory -Force (Join-Path $bms 'User\Briefings') | Out-Null
Copy-Item (Join-Path $PSScriptRoot '..\..\spike\samples\briefing.txt') (Join-Path $bms 'User\Briefings\briefing.txt')
(Get-Item (Join-Path $bms 'User\Briefings\briefing.txt')).LastWriteTime = Get-Date
[void](Get-Button ([char]0x2713 + ' Briefing printed for Mako5'))
Write-Host 'ok: the app noticed the printed briefing'
Save-Picture 'briefing'

$style = [long][Win]::GetWindowLongPtr($overlay, -20)
Assert-That 'clicks go through again afterwards' ($style -band $passThrough)

Stop-Process -Id $app.Id -Force
Get-Content (Join-Path $data 'nordo.log')
Assert-That 'the app says which version it is' (Select-String -Path (Join-Path $data 'nordo.log') -SimpleMatch "NordoBMS $Version started")

Start-Process (Join-Path $env:LOCALAPPDATA 'NordoBMS\Update.exe') -ArgumentList '--uninstall', '--silent' -Wait
Wait-For 'the app to be removed' { -not (Test-Path $exe) } | Out-Null
Assert-That "uninstalling put IVC's settings back" ([IO.File]::ReadAllText($ini) -eq "tone = 0`r`n#offset = 0`r`ncapture = Headset`r`n")
Assert-That 'uninstalling removed the speech model' (-not (Test-Path (Join-Path $data 'models')))
