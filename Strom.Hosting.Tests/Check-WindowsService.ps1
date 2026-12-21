#Requires -RunAsAdministrator
<#
.SYNOPSIS
Checks H7 with a real Windows service (doc/strom_running.md): that Windows restarts a server that has to be restarted.

.DESCRIPTION
Installs the test program as a temporary service with a name of its own, and makes it stop because of H7: once with
"Enable actions for stops with errors" turned on, after which Windows has to restart it, and once without, after which it has
to stay stopped. It is also stopped as an operator would stop it, after which it has to stay stopped too.

The service runs as a restricted account of its own (NT SERVICE\<name>), not as SYSTEM, in a new folder under ProgramData.
Its port is open to this computer only. The service and the folder are removed at the end, also after a failure or Ctrl+C.
The service is started only by this script and by its recovery actions, and not when the computer starts.

It takes about a minute. The result is also written to bin\windows-service.txt, beside this script.
Build the solution first, without administrator rights: dotnet build Strom.slnx

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Strom.Hosting.Tests\Check-WindowsService.ps1
#>
param([string] $Configuration = 'Debug')

$ErrorActionPreference = 'Stop'
$name = 'StromCheck-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$folder = Join-Path $env:ProgramData $name
$server = Join-Path $folder 'server'
$built = Join-Path $PSScriptRoot "bin\$Configuration\net10.0"
$report = Join-Path $PSScriptRoot 'bin\windows-service.txt'
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$lines = New-Object System.Collections.ArrayList
$failed = 0
$complete = $false
$began = Get-Date

function Say([string] $text) {
    [void] $lines.Add($text)
    Write-Host $text
}

function Check([string] $what, [bool] $passed) {
    if (-not $passed) { $script:failed++ }
    Say ("{0}  {1}" -f $(if ($passed) { 'passed' } else { 'FAILED' }), $what)
}

function Invoke-Tool([string] $tool, [string[]] $arguments) {
    $output = & $tool @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "$tool $($arguments -join ' ') failed with $LASTEXITCODE. $output" }
}

function Get-Installed { Get-CimInstance Win32_Service -Filter "Name='$name'" }

# How often the server has started.
function Get-Starts {
    $file = Join-Path $server 'started.txt'
    if (Test-Path $file) { @(Get-Content $file).Count } else { 0 }
}

function Wait-Until([scriptblock] $happened, [int] $seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while (-not (& $happened)) {
        if ((Get-Date) -gt $until) { return $false }
        Start-Sleep -Milliseconds 200
    }
    $true
}

function Start-Server {
    $expected = (Get-Starts) + 1
    Start-Service $name
    if (-not (Wait-Until { (Get-Starts) -eq $expected } 30)) { throw 'The server did not start within 30 s.' }
}

# H7: the disk stores a commit and reports a failure, so the next commit is refused and the server stops.
function Set-DiskFailure { [void] (New-Item (Join-Path $server 'fail') -ItemType File) }

if (-not (Test-Path (Join-Path $built 'Strom.Hosting.Tests.dll'))) { throw "There is no build in $built. Run: dotnet build Strom.slnx" }
if (-not (Test-Path $dotnet)) { throw "$dotnet does not exist." }

Say "Service $name in $folder, $($began.ToString('yyyy-MM-dd HH:mm')), $([Environment]::OSVersion.VersionString)"
Write-Host "If this window is closed before the end, remove them with: sc.exe delete $name; Remove-Item -Recurse '$folder'"
try {
    foreach ($part in 'server\data', 'server\keys', 'server\backups') { [void] (New-Item (Join-Path $folder $part) -ItemType Directory -Force) }
    Copy-Item $built (Join-Path $folder 'app') -Recurse
    $program = '"{0}" "{1}" service "{2}"' -f $dotnet, (Join-Path $folder 'app\Strom.Hosting.Tests.dll'), $server
    [void] (New-Service -Name $name -BinaryPathName $program -StartupType Manual -Description 'A temporary check of Strom. It can be deleted.')
    Invoke-Tool 'sc.exe' @('config', $name, 'obj=', "NT SERVICE\$name")
    # administrators and SYSTEM: everything; the service: reads the program, and writes to the server's folder
    Invoke-Tool 'icacls.exe' @($folder, '/inheritance:r', '/grant:r', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', "NT SERVICE\${name}:(OI)(CI)RX")
    Invoke-Tool 'icacls.exe' @($server, '/grant', "NT SERVICE\${name}:(OI)(CI)M")

    # the two commands of the recipe, with a shorter delay
    Invoke-Tool 'sc.exe' @('failure', $name, 'reset=', '86400', 'actions=', 'restart/1000/restart/1000/restart/1000')
    Invoke-Tool 'sc.exe' @('failureflag', $name, '1')

    Start-Server
    $first = (Get-Installed).ProcessId
    $failing = Get-Date
    Set-DiskFailure
    $restarted = Wait-Until { (Get-Starts) -eq 2 } 40
    $took = ((Get-Date) - $failing).TotalSeconds
    $now = Get-Installed
    Check ('After H7, with actions for stops with errors, Windows restarts the server ({0:F0} s, process {1}, then {2}).' -f $took, $first, $now.ProcessId) ($restarted -and $now.State -eq 'Running' -and $now.ProcessId -ne $first)
    if (-not $restarted) { throw 'The other checks need a server that was restarted.' }
    $patience = [int] [Math]::Max(10, 3 * $took)   # after which a service that is still stopped was not restarted

    Stop-Service $name
    $stopped = Get-Installed
    Start-Sleep $patience
    Check ("An ordinary stop reports {0} (0 expected), and the server stays stopped." -f $stopped.ExitCode) ($stopped.ExitCode -eq 0 -and (Get-Installed).State -eq 'Stopped' -and (Get-Starts) -eq 2)

    Invoke-Tool 'sc.exe' @('failureflag', $name, '0')
    Start-Server
    Set-DiskFailure
    $ended = Wait-Until { (Get-Installed).State -eq 'Stopped' } 40
    $stopped = Get-Installed
    Start-Sleep $patience
    Check ("After H7, without that setting, the service reports {0} (1 expected), and stays stopped." -f $stopped.ExitCode) ($ended -and $stopped.ExitCode -eq 1 -and (Get-Installed).State -eq 'Stopped' -and (Get-Starts) -eq 3)
    $complete = $true
}
catch {
    $failed++
    Say "FAILED  $_"
}
finally {
    $errors = Join-Path $server 'errors.txt'
    if (Test-Path $errors) {
        $why = @(Get-Content $errors | Where-Object { $_ -match '^\S.*Exception' })
        Say "The server ended $($why.Count) times with an exception:"
        $why | Select-Object -Unique | ForEach-Object { Say "  $_" }
    }
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $began } -ErrorAction SilentlyContinue | Where-Object { $_.Message -like "*$name*" -and $_.Level -le 3 })
    Say "Windows logged $($events.Count) errors or warnings about the service:"
    $events | Sort-Object TimeCreated | ForEach-Object { Say ("  {0:HH:mm:ss} {1}: {2}" -f $_.TimeCreated, $_.Id, ($_.Message -replace '\s+', ' ')) }

    $service = Get-Installed
    if ($service) {
        & sc.exe failureflag $name 0 | Out-Null   # nothing restarts it now
        if ($service.State -ne 'Stopped') { Stop-Service $name -Force -ErrorAction SilentlyContinue }
        & sc.exe delete $name | Out-Null
    }
    if (Test-Path $folder) {
        # its process may still be ending
        [void] (Wait-Until { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue; -not (Test-Path $folder) } 20)
    }
    if ((Get-Installed) -or (Test-Path $folder)) { Say "NOT REMOVED: look for the service $name and the folder $folder." }
    else { Say 'The service and its folder have been removed.' }
    Say $(if ($failed) { "$failed FAILED" } elseif (-not $complete) { 'INTERRUPTED: not every check was made.' } else { 'All checks passed.' })
    Set-Content $report $lines
}
exit $failed
