# Takes back everything install.ps1 did. Tailscale itself stays, because you may use it for other things.
param([string]$Tailscale = '', [switch]$Quiet)
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not (Test-Admin)) { Request-Admin $PSCommandPath @() }
try {
    if (-not $Quiet) {
        Write-Host 'This removes PC Remote: the services, the helper, the program, its copies of the AI models, the added phone, your chats with the AI, your reminders, your mail account in it and the log. Your emails themselves stay.'
        Write-Host 'Ollama and its models stay as they are.'
        if ((Read-Host 'Type yes to go on') -ne 'yes') { Write-Host 'Nothing was changed.'; Wait-Key; exit 0 }
    }
    if (-not $Tailscale) { $Tailscale = Find-Tailscale }
    if ($Tailscale) {
        $open = Invoke-Tool $Tailscale @('serve', 'status', '--json')
        if ($open.Out -match [regex]::Escape("http://127.0.0.1:$Port")) { Invoke-Checked $Tailscale @('serve', '--https=443', 'off') 'Closing the private address' | Out-Null }
    }
    Stop-Eyes
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
    Stop-Ours
    if (Test-Path -LiteralPath $Gateway) { $left = Invoke-Tool $Gateway @('leave'); if ($left.Out.Trim()) { Write-Host $left.Out.Trim() -ForegroundColor Yellow } }
    foreach ($name in $Services) { if (Get-Service -Name $name -ErrorAction SilentlyContinue) { Invoke-Checked (Get-Sc) @('delete', $name) 'Removing the service' | Out-Null } }
    if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName }
    foreach ($folder in @($ProgramFolder, "$ProgramFolder.before", $DataFolder)) { if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force } }
    Write-Host ''
    Write-Host 'PC Remote is gone. Tailscale is still installed: remove it in Windows Settings, Apps, if you do not want it.' -ForegroundColor Green
    Wait-Key -Quiet:$Quiet
    exit 0
}
catch {
    Write-Host ('STOPPED: ' + $_.Exception.Message) -ForegroundColor Red
    Wait-Key -Quiet:$Quiet
    exit 1
}
