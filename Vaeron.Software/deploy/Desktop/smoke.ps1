# Install test for one edition on a clean test VM (no network): install, open the platform, update over it, uninstall, install again.
# This script only does what a person at the machine would do. Whether each step worked is what the installer and the platform wrote into
# the platform's log (event_log.vw_event_log); the report is that log, the installer logs and a screenshot. The VM goes back to its clean checkpoint.
# Usage:  powershell -ExecutionPolicy Bypass -File smoke.ps1 -Product HelixStudio -Edition Win10-11-x64 -Vm HelixTest-Win11
param(
    [Parameter(Mandatory = $true)][string]$Product,
    [Parameter(Mandatory = $true)][string]$Edition,
    [Parameter(Mandatory = $true)][string]$Vm
)
# The VM is a machine from VM-Lab (lab.ps1): checkpoint "clean" with "tester" signed in; the password is the tester.secret of the template version its disk sits on.
$ErrorActionPreference = 'Stop'
$here   = Split-Path -Parent $MyInvocation.MyCommand.Path
$deploy = Split-Path -Leaf $here
$sln    = Split-Path -Parent (Split-Path -Parent $here)
$p      = Get-Content (Join-Path $sln "products\$Product\$deploy\installer.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$e      = $p.editions | Where-Object { $_.label -eq $Edition }
if (-not $e) { throw "$Product has no edition $Edition" }
$release = Join-Path $sln "out\release\$Product\$deploy"
$setup  = Get-ChildItem $release -Recurse -Filter "$Product-*-$Edition-Setup.exe" -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "^$([regex]::Escape($Product))-\d" } | Select-Object -First 1
if (-not $setup) { throw "no installer for $Product $Edition in $release (run dotnet run --project deploy\$deploy -- $Product first)" }
$report = Join-Path $sln "out\run\smoke-test\smoke-$Product-$Edition-$(Get-Date -Format yyyyMMdd-HHmmss)"
New-Item $report -ItemType Directory -Force | Out-Null
$template = Get-VHD (Get-VMHardDiskDrive -VMName $Vm | Select-Object -First 1).Path
while ($template.ParentPath) { $template = Get-VHD $template.ParentPath }
$secret = Join-Path (Split-Path -Parent $template.Path) 'tester.secret'
if (-not (Test-Path $secret)) { throw "no tester.secret next to $($template.Path)" }
$credential = New-Object PSCredential('tester', (ConvertTo-SecureString (Get-Content $secret -Raw).Trim() -AsPlainText -Force))

# The VM's screen, saved as a picture next to the report (Hyper-V hands back at most 640 x 480, 16-bit).
function Screen($name) {
    $service = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemManagementService
    $settings = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemSettingData -Filter "ElementName='$Vm' and VirtualSystemType='Microsoft:Hyper-V:System:Realized'"
    $shot = Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments @{ TargetSystem = $settings; WidthPixels = [uint16]640; HeightPixels = [uint16]480 }
    $bytes = [byte[]]$shot.ImageData
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 640, 480, ([Drawing.Imaging.PixelFormat]::Format16bppRgb565)
    $data = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, 640, 480), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bmp.PixelFormat)
    [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, [Math]::Min($bytes.Length, $data.Stride * 480))
    $bmp.UnlockBits($data)
    $bmp.Save((Join-Path $report "$name.png"))
}

# The VM at its clean checkpoint, running, reachable through PowerShell Direct.
Restore-VMCheckpoint -VMName $Vm -Name 'clean' -Confirm:$false
Start-VM -Name $Vm
$session = $null
$started = Get-Date
while (-not $session -and ((Get-Date) - $started).TotalMinutes -lt 10) {
    Start-Sleep 5
    $session = New-PSSession -VMName $Vm -Credential $credential -ErrorAction SilentlyContinue
}
if (-not $session) { throw "$Vm did not come up" }
Invoke-Command $session { New-Item C:\test -ItemType Directory -Force | Out-Null }
Copy-Item $setup.FullName -Destination "C:\test\$($setup.Name)" -ToSession $session

# Run a program on the signed-in operator desktop, the way a person double-clicks it there, and wait for it to finish.
# (Run from this remote session instead, Windows will not let the installer close a platform open on the desktop, and the update aborts.)
$onDesktop = {
    param($file, $arguments, $level, $wait)
    $how = @{ Execute = $file; WorkingDirectory = (Split-Path -Parent $file) }
    if ($arguments) { $how.Argument = $arguments }
    $action = New-ScheduledTaskAction @how
    $principal = New-ScheduledTaskPrincipal -UserId 'tester' -LogonType Interactive -RunLevel $level
    # a task of its own: a platform left open still runs under the task that opened it
    $name = "smoke-$([guid]::NewGuid())"
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName $name
    Start-Sleep 3
    while ($wait -and (Get-ScheduledTask -TaskName $name).State -eq 'Running') { Start-Sleep 2 }
}
$silent = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG='

# Install, open the platform, update over the open platform, uninstall, install again (a reinstall picks up the kept database).
Invoke-Command $session $onDesktop -ArgumentList "C:\test\$($setup.Name)", "${silent}C:\test\install.log", 'Highest', $true
# Where Windows says it is installed
$app = Invoke-Command $session {
    param($id)
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{$id}_is1", "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{$id}_is1" |
        Where-Object { Test-Path $_ } | ForEach-Object { (Get-ItemProperty $_).InstallLocation.TrimEnd('\') } | Select-Object -First 1
} -ArgumentList $p.appId
Invoke-Command $session $onDesktop -ArgumentList (Join-Path $app 'HelixStudio.exe'), '', 'Limited', $false
Start-Sleep 25
Screen 'platform'
Invoke-Command $session $onDesktop -ArgumentList "C:\test\$($setup.Name)", "${silent}C:\test\update.log", 'Highest', $true
Invoke-Command $session { param($app) Get-Process HelixStudio -ErrorAction SilentlyContinue | Stop-Process -Force } -ArgumentList $app
Invoke-Command $session $onDesktop -ArgumentList (Join-Path $app 'unins000.exe'), "${silent}C:\test\uninstall.log", 'Highest', $true
Invoke-Command $session $onDesktop -ArgumentList "C:\test\$($setup.Name)", "${silent}C:\test\reinstall.log", 'Highest', $true

# The report: the platform's log as the installer and the platform wrote it, and the installers' own logs.
Invoke-Command $session {
    param($p, $e, $app)
    $db = Join-Path $env:ProgramData "$($p.dataFolder)\db\$($e.pg)"
    $env:PGPASSWORD = (Get-Content (Join-Path $db 'db.key') -Raw).Trim()
    $env:PGCLIENTENCODING = 'UTF8'
    & (Join-Path $app 'pgsql\bin\psql.exe') -w -h localhost -p $p.port -U helix -d helix_studio -c "\copy (select created_text, event_type, function_name, message, stack_trace from event_log.vw_event_log where type = 'event' order by sort desc) to 'C:/test/log.csv' with (format csv, header, encoding 'UTF8')"
} -ArgumentList $p, $e, $app
'log.csv', 'install.log', 'update.log', 'uninstall.log', 'reinstall.log' | ForEach-Object { Copy-Item "C:\test\$_" -Destination (Join-Path $report $_) -FromSession $session -ErrorAction SilentlyContinue }

# Back to clean; the report stays.
Remove-PSSession $session
Stop-VM -Name $Vm -TurnOff -Force
Restore-VMCheckpoint -VMName $Vm -Name 'clean' -Confirm:$false
Write-Host "report: $report"
