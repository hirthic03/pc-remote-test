# Shared by every script in this folder. Written for Windows PowerShell 5.1, which every Windows 11 has.
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
# When started from a PowerShell 7 window, the list of modules points to the wrong place and basic commands are missing. This is Windows' own list.
$env:PSModulePath = "$env:ProgramFiles\WindowsPowerShell\Modules;$env:SystemRoot\System32\WindowsPowerShell\v1.0\Modules"
$ServiceName = 'PcRemoteGateway'
$BrainName = 'PcRemoteBrain'
$AdminName = 'PcRemoteAdmin'
# Every service of ours, in the order in which they are stopped.
$Services = @($ServiceName, $BrainName, $AdminName)
$TaskName = 'PcRemote Eyes'
$ProgramFolder = Join-Path $env:ProgramFiles 'PcRemote'
$DataFolder = Join-Path $env:ProgramData 'PcRemote'
$Private = Join-Path $DataFolder 'private'
$Inbox = Join-Path $DataFolder 'inbox'
$Brain = Join-Path $DataFolder 'brain'
$Gateway = Join-Path $ProgramFolder 'gateway\PcRemote.Gateway.exe'
$Eyes = Join-Path $ProgramFolder 'eyes\PcRemote.Eyes.exe'
$Port = 47817

function Test-Admin {
    $me = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Starts the same script again with administrator rights. Windows asks once.
function Request-Admin([string]$Script, [string[]]$Arguments) {
    $line = '-NoProfile -ExecutionPolicy Bypass -File "{0}" {1}' -f $Script, ($Arguments -join ' ')
    try { $p = Start-Process -FilePath (Get-PowerShell) -ArgumentList $line -Verb RunAs -PassThru -Wait }
    catch { Write-Host 'Windows was not given the yes it asked for, so nothing was changed.'; exit 1 }
    exit $p.ExitCode
}

function Get-PowerShell { return Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe' }

# Runs a program and gives back its exit code and words, without PowerShell turning its messages into errors.
function Invoke-Tool([string]$Exe, [string[]]$Arguments, [int]$Seconds = 60) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $Exe
    $info.Arguments = ($Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $p = [Diagnostics.Process]::Start($info)
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($Seconds * 1000)) { $p.Kill(); throw "$Exe did not finish within $Seconds seconds." }
    $p.WaitForExit()
    return New-Object PSObject -Property @{ Code = $p.ExitCode; Out = $out.Result; Err = $err.Result }
}

function Invoke-Checked([string]$Exe, [string[]]$Arguments, [string]$What) {
    $r = Invoke-Tool $Exe $Arguments
    if ($r.Code -ne 0) { throw ("{0} did not work (code {1}). {2} {3}" -f $What, $r.Code, $r.Out.Trim(), $r.Err.Trim()) }
    return $r.Out
}

# Reads a field that may not be there.
function Get-Field($Thing, [string]$Name) {
    $p = if ($null -ne $Thing) { $Thing.PSObject.Properties[$Name] } else { $null }
    if ($p) { return $p.Value }
    return $null
}

function Get-Sc { return Join-Path $env:SystemRoot 'System32\sc.exe' }

function Stop-Ours([string[]]$Names = $Services) {
    foreach ($name in $Names) {
        $s = Get-Service -Name $name -ErrorAction SilentlyContinue
        if ($s -and $s.Status -ne 'Stopped') {
            Stop-Service -Name $name -Force
            $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        }
    }
}

function Start-Ours { foreach ($name in $Services) { if (Get-Service -Name $name -ErrorAction SilentlyContinue) { Start-Service -Name $name } } }

# A PC that sleeps cannot be reached from the phone. The number is read, never changed.
function Get-SleepNote {
    $out = (Invoke-Tool (Join-Path $env:SystemRoot 'System32\powercfg.exe') @('/query', 'SCHEME_CURRENT', 'SUB_SLEEP', 'STANDBYIDLE')).Out
    $numbers = @([regex]::Matches($out, '0x([0-9a-fA-F]{8})\s') | ForEach-Object { [Convert]::ToInt64($_.Groups[1].Value, 16) })
    # The last two are the times when plugged in and on battery, in every language of Windows.
    if ($numbers.Count -lt 2) { return 'not known' }
    $seconds = $numbers[$numbers.Count - 2]
    if ($seconds -eq 0) { return 'never, as it should be' }
    return "after $([int]($seconds / 60)) minutes. A sleeping PC cannot be reached. Windows Settings, System, Power: set sleep to Never"
}
function Stop-Eyes {
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue }
    # Only our own helper and what it started, known by their full paths. No other program is ever stopped.
    # The services use the same file as the helper's second part, so they are left out here.
    $servicing = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'PcRemote%'" | ForEach-Object { $_.ProcessId })
    Get-Process -Name 'PcRemote.Eyes', 'PcRemote.Gateway' -ErrorAction SilentlyContinue | Where-Object { $_.Path -in @($Eyes, $Gateway) -and $_.Id -notin $servicing } | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(10000) | Out-Null }
}

function Find-Tailscale {
    $exe = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
    if (Test-Path -LiteralPath $exe) { return $exe }
    return $null
}

function Wait-Key([switch]$Quiet) { if (-not $Quiet) { Write-Host ''; Read-Host 'Press Enter to close this window' | Out-Null } }
