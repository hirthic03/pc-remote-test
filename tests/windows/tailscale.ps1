# The real Tailscale on a throwaway machine: installs silently, is found by our installer, answers in the shape we read, and asks for a sign-in.
. (Join-Path $PSScriptRoot '..\..\setup\common.ps1')
function Check([bool]$ok, [string]$what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "  ok   $what" }
Check ($null -eq (Find-Tailscale)) 'not there at the start'
$others = @(Get-NetTCPConnection -State Listen | Select-Object -ExpandProperty LocalPort -Unique)
$before = Get-NetRoute -DestinationPrefix '0.0.0.0/0' | Select-Object -ExpandProperty NextHop
$dns = (Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object ServerAddresses | ForEach-Object { $_.ServerAddresses }) -join ','

# A download that runs during the installation: does it survive?
$file = "$env:TEMP\big.zip"
$curl = Start-Process "$env:SystemRoot\System32\curl.exe" -NoNewWindow -PassThru -ArgumentList "-sS --fail --limit-rate 3M -o $file https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.100/dotnet-sdk-10.0.100-win-x64.zip"
$null = $curl.Handle
Start-Sleep -Seconds 3
$winget = Get-Command winget.exe -ErrorAction SilentlyContinue
Check ([bool]$winget) 'winget is there'
$clock = [Diagnostics.Stopwatch]::StartNew()
& $winget.Source install --id Tailscale.Tailscale --exact --source winget --silent --accept-package-agreements --accept-source-agreements | Out-Host
Write-Host "       took $([int]$clock.Elapsed.TotalSeconds) s"
$exe = Find-Tailscale
Check ([bool]$exe) "found at $exe"
Write-Host "       $((Invoke-Tool $exe @('version')).Out.Split("`n")[0])"
$net = $null; for ($i = 0; $i -lt 30 -and -not $net; $i++) { try { $net = (Invoke-Tool $exe @('status', '--json')).Out | ConvertFrom-Json } catch { }; if (-not $net) { Start-Sleep 1 } }
Check ((Get-Field $net 'BackendState') -in @('NeedsLogin', 'NoState', 'Stopped')) "before the sign-in it says $(Get-Field $net 'BackendState')"
$r = Invoke-Tool $exe @('serve', 'status', '--json'); Write-Host "       serve status --json: $($r.Code) $($r.Out.Trim()) $($r.Err.Trim())"
$up = Start-Process -FilePath $exe -ArgumentList 'up --unattended --hostname=pc --accept-dns=false --accept-routes=false --reset' -NoNewWindow -PassThru -RedirectStandardError "$env:TEMP\up.txt"
$link = ''; for ($i = 0; $i -lt 40 -and -not $link; $i++) { Start-Sleep 1; $link = Get-Field ((Invoke-Tool $exe @('status', '--json')).Out | ConvertFrom-Json) 'AuthURL' }
Start-Sleep 2; Write-Host "       up says: $((Get-Content "$env:TEMP\up.txt" -Raw) -replace '/a/\S+', '/a/...')"; Write-Host "       up has ended: $($up.HasExited) $(if ($up.HasExited) { $up.ExitCode })"; Write-Host "       link: $($link -replace '[0-9]', '9' -replace '(?<=/a/)[a-z]+', 'x')"; Write-Host "       state: $(((Invoke-Tool $exe @('status', '--json')).Out | ConvertFrom-Json | Select-Object BackendState, HaveNodeKey, Health | ConvertTo-Json -Compress))"
Check ($link -match '^https://login\.tailscale\.com/a/[0-9A-Za-z]+$') 'it gives the sign-in link that the installer opens'
Check (-not $up.HasExited) 'and it waits for you'; $up.Kill()
Check ((Get-Content "$env:TEMP\up.txt" -Raw) -notmatch 'flag provided but not defined|invalid value') 'it knows every setting we give it'
$now = Get-NetRoute -DestinationPrefix '0.0.0.0/0' | Select-Object -ExpandProperty NextHop; Check (($before -join ',') -eq ($now -join ',')) 'the way to the internet is unchanged'
$dnsNow = (Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object ServerAddresses | ForEach-Object { $_.ServerAddresses }) -join ','; Check ($dns -eq $dnsNow) 'the name servers are unchanged'
$open = @(Get-NetTCPConnection -State Listen | Where-Object { $_.LocalPort -notin $others -and $_.LocalAddress -notin @('127.0.0.1', '::1') } | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort) $((Get-Process -Id $_.OwningProcess).Name)" }); Write-Host "       new open ports before the sign-in: $(if ($open) { $open -join ', ' } else { 'none' })"
Write-Host "       a download running meanwhile: $([int]((Get-Item $file).Length / 1MB)) MB so far, ended: $($curl.HasExited)"
$curl.WaitForExit(240000) | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$z = [IO.Compression.ZipFile]::OpenRead($file); $n = $z.Entries.Count; $z.Dispose()
Check ($curl.ExitCode -eq 0 -and $n -gt 100) "a download that was running came through whole ($([int]((Get-Item $file).Length / 1MB)) MB, $n files in it)"
Write-Host 'Everything up to the sign-in works with the real Tailscale.'
