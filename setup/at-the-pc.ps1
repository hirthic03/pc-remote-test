# The things that can only be done by someone sitting at this PC.
param([Parameter(Mandatory = $true)][ValidateSet('new-code', 'forget-phone', 'allow-admin', 'deny-admin', 'open-door', 'new-log', 'check')][string]$Do, [switch]$Quiet)
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not (Test-Admin)) { Request-Admin $PSCommandPath @('-Do', $Do) }
$code = 1
try {
    if (-not (Test-Path -LiteralPath $Gateway)) { throw 'PC Remote is not installed.' }
    if ($Do -eq 'new-log') { Stop-Ours @($ServiceName) }
    & $Gateway $Do | Out-Host
    $code = $LASTEXITCODE
    if ($Do -eq 'new-code' -and $code -eq 0) {
        $config = Get-Content -LiteralPath (Join-Path $Private 'config.json') -Raw | ConvertFrom-Json
        Write-Host "Open https://$($config.host) on your phone and type the code above. It works for 20 minutes."
    }
    if ($Do -eq 'check') { Write-Host "Sleep     $(Get-SleepNote)" }
    if ($Do -eq 'check') { foreach ($name in $Services) { $s = Get-Service -Name $name -ErrorAction SilentlyContinue; Write-Host ("{0,-10}{1}" -f $(switch ($name) { $BrainName { 'AI' } $AdminName { 'Adminhelp' } default { 'Service' } }), $(if ($s) { $s.Status } else { 'not installed' })) } }
}
catch { Write-Host ('STOPPED: ' + $_.Exception.Message) -ForegroundColor Red }
finally { if ($Do -eq 'new-log') { Start-Service -Name $ServiceName } }
Wait-Key -Quiet:$Quiet
exit $code
