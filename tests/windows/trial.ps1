# Installs the finished package on this throwaway Windows machine, uses it, attacks it, breaks an update on purpose and removes it again.
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$box = (Resolve-Path 'out\to-pc').Path
$package = Join-Path $box 'files'
$fake = (Resolve-Path 'tests\FakeTailscale\bin\Release\net10.0\tailscale.exe').Path
$env:FAKE_TAILSCALE = $fake
$heartbeat = Join-Path $env:RUNNER_TEMP 'night reports\HEARTBEAT.json'
New-Item -ItemType Directory -Force -Path (Split-Path $heartbeat) | Out-Null
'{"time":"2026-12-22T00:00:00Z","note":"working"}' | Set-Content -LiteralPath $heartbeat -Encoding ascii
$passed = 0
function Nothing-There { return -not (Get-Service PcRemote* -ErrorAction SilentlyContinue) -and -not (Test-Path "$env:ProgramFiles\PcRemote") -and -not (Test-Path "$env:ProgramData\PcRemote") -and -not (Get-ScheduledTask -TaskName 'PcRemote Eyes' -ErrorAction SilentlyContinue) }
$last = ''
function Check([bool]$ok, [string]$what) { if (-not $ok) { Write-Host "The last answer: $last"; throw "FAILED: $what" }; $script:passed++; Write-Host "  ok   $what" }
function Setup([string]$folder, [string]$script, [string[]]$more) {
    $all = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $folder "setup\$script"), '-Quiet') + $more
    $out = & powershell.exe @all 2>&1 | Out-String
    return New-Object PSObject -Property @{ Code = $LASTEXITCODE; Out = $out }
}
# A tiny model with random weights, stored the way Ollama stores them: it proves everything but the wisdom of the answers.
$models = (Resolve-Path 'tests\real\tiny-store').Path
$given = @('-Tailscale', $fake, '-Heartbeat', $heartbeat, '-Models', $models, '-AnyAnswer')

# As on the PC: the button's own line, with the test's settings added.
function Button([string]$folder, [string]$name, [string[]]$more) {
    $out = & cmd.exe /c "`"$(Join-Path $folder $name)`" -Quiet $($more -join ' ')" 2>&1 | Out-String
    return New-Object PSObject -Property @{ Code = $LASTEXITCODE; Out = $out }
}
Write-Host '== a damaged part is refused'
$hurt = Join-Path $env:RUNNER_TEMP 'hurt'; Copy-Item $box $hurt -Recurse
$part = Join-Path $hurt 'package\part-1.bin'; $bytes = [IO.File]::ReadAllBytes($part); $bytes[1000] = $bytes[1000] -bxor 1; [IO.File]::WriteAllBytes($part, $bytes)
$r = Button $hurt 'Install.cmd' @(); Check ($r.Code -eq 1 -and $r.Out -match 'damaged or not complete') 'one changed bit stops it'
Remove-Item $part; $r = Button $hurt 'Install.cmd' @(); Check ($r.Code -eq 1 -and $r.Out -match 'damaged or not complete') 'a missing part stops it'
Check (Nothing-There) 'nothing was put on the PC'
$r = Button $box 'Check.cmd' @(); Check ($r.Code -eq 1 -and $r.Out -match 'is not installed') 'Check before the installation says so'; Check (Test-Path "$package\setup\install.ps1") 'the parts were joined and unpacked'

Write-Host '== a package that was changed is refused'
$bad = Join-Path $env:RUNNER_TEMP 'changed'; Copy-Item $package $bad -Recurse
Add-Content -LiteralPath (Join-Path $bad 'app\gateway\wwwroot\sw.js') -Value '//'
$r = Setup $bad 'install.ps1' $given; Check ($r.Code -eq 1 -and $r.Out -match 'not the one that was tested') 'a changed file stops it'
Remove-Item $bad -Recurse -Force; Copy-Item $package $bad -Recurse; Set-Content -LiteralPath (Join-Path $bad 'app\gateway\extra.dll') -Value 'x'
$r = Setup $bad 'install.ps1' $given; Check ($r.Code -eq 1 -and $r.Out -match 'does not belong here') 'an added file stops it'
Check (Nothing-There) 'nothing was put on the PC'

Write-Host '== a port that is taken'
$l = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback, 47817); $l.Start()
$r = Setup $package 'install.ps1' $given; $l.Stop(); Check ($r.Code -eq 1 -and $r.Out -match 'already uses port') 'it stops and says so'; Check (Nothing-There) 'nothing was put on the PC'

Write-Host '== the real installation, by its own button'
$r = Button $box 'Install.cmd' ($given | ForEach-Object { if ($_ -match ' ') { "`"$_`"" } else { $_ } }); Write-Host $r.Out; Check ($r.Code -eq 0) 'it installs'
Check ($r.Out -match '([A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4})') 'it shows a setup code'; $code = $Matches[1]
Check ($r.Out -notmatch 'NOT RUNNING YET') 'the helper runs in the owner''s session'
$service = Get-CimInstance Win32_Service -Filter "Name='PcRemoteGateway'"
Check ($service.StartName -eq 'NT SERVICE\PcRemoteGateway' -and $service.State -eq 'Running') "the service runs as $($service.StartName)"
Check ($service.PathName -eq '"C:\Program Files\PcRemote\gateway\PcRemote.Gateway.exe" run') 'its path is quoted'
$privs = & sc.exe qprivs PcRemoteGateway | Out-String; Check ($privs -match 'SeChangeNotifyPrivilege' -and $privs -notmatch 'SeImpersonate') 'it has no special rights'
Check (@(Get-NetTCPConnection -State Listen -OwningProcess $service.ProcessId | Select-Object -ExpandProperty LocalAddress -Unique) -join ',' -eq '127.0.0.1') 'it listens on 127.0.0.1 only'
Check (@(Get-NetUDPEndpoint -OwningProcess $service.ProcessId -ErrorAction SilentlyContinue).Count -eq 0) 'it opens nothing else'
Check ($r.Out -notmatch 'NOT READY' -and $r.Out -match 'copied and adapted') 'the AI is set up from Ollama''s files'
$ai = Get-CimInstance Win32_Service -Filter "Name='PcRemoteBrain'"
Check ($ai.StartName -eq 'NT SERVICE\PcRemoteBrain' -and $ai.State -eq 'Running') "the AI runs as $($ai.StartName)"
$privs = & sc.exe qprivs PcRemoteBrain | Out-String; Check ($privs -match 'SeChangeNotifyPrivilege' -and $privs -notmatch 'SeImpersonate') 'it has no special rights'
Check (@(Get-ChildItem -Recurse -File $models | ForEach-Object { if ($_.Name -like 'sha256-*' -and (Get-FileHash $_.FullName).Hash.ToLowerInvariant() -ne $_.Name.Substring(7)) { $_ } }).Count -eq 0) 'Ollama''s files are unchanged'
$hands = Get-CimInstance Win32_Process -Filter "CommandLine LIKE '%PcRemote.Gateway.exe% hands %'"
$boss = Get-CimInstance Win32_Service -Filter "Name='PcRemoteAdmin'"; Check ($boss.StartName -eq 'LocalSystem' -and $boss.State -eq 'Running' -and $boss.PathName -eq '"C:\Program Files\PcRemote\gateway\PcRemote.Gateway.exe" admin') 'the administrator helper runs as Windows itself'
foreach ($id in @($ai.ProcessId, $boss.ProcessId)) { Check (@(Get-NetTCPConnection -State Listen -OwningProcess $id -ErrorAction SilentlyContinue).Count -eq 0) 'the other two services listen nowhere' }
Check (@($hands).Count -eq 1 -and (Invoke-CimMethod -InputObject $hands -MethodName GetOwner).User -eq $env:USERNAME -and $r.Out -match 'It can look into your folders') 'the hands work in the owner''s session'
$gateway = "$env:ProgramFiles\PcRemote\gateway\PcRemote.Gateway.exe"
function Ask([string]$tool, [string]$json) { $PSNativeCommandArgumentPassing = 'Standard'; $out = & $gateway ask-hands $tool $json 2>&1 | Out-String; $script:last = "$tool $json`n$out"; return New-Object PSObject -Property @{ Code = $LASTEXITCODE; Out = $out } }
$docs = [Environment]::GetFolderPath('MyDocuments'); New-Item -ItemType Directory -Force "$docs\offers", "$docs\night-new" | Out-Null
Copy-Item tests\papers\* "$docs\offers"; Set-Content "$docs\.env" 'KEY=TOPSECRET'; Set-Content "$env:USERPROFILE\AppData\Local\private.txt" 'TOPSECRET'
$a = Ask 'list_folder' '{"folder":"documents"}'; Check ($a.Code -eq 0 -and $a.Out -match 'offers' -and $a.Out -notmatch '\.env') 'it lists a folder and does not name the closed file'
$a = Ask 'find_files' '{"words":"bond"}'; Check ($a.Out -match '1\. Documents\\offers\\bond\.pdf') 'it finds a file by name'
$a = Ask 'find_text' '{"words":"bank contoh","folder":"documents"}'; Check ($a.Out -match 'bond\.pdf') 'it finds words inside a PDF'
$a = Ask 'read_file' '{"file":"documents/offers/bond.pdf"}'; Check ($a.Out -match 'RM 92,250\.00') 'it reads a PDF in a process of its own'
$a = Ask 'read_file' '{"file":"documents/offers/prices.xlsx"}'; Check ($a.Out -match 'Cement \| 18\.5 \| 2026-03-01') 'it reads a workbook'
$short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder("$env:USERPROFILE\AppData").ShortPath
& cmd.exe /c mklink /J "$docs\shortcut" "$env:USERPROFILE\AppData\Local" | Out-Null
foreach ($path in @("$docs\.env", "$docs\offers\bond.pdf::`$DATA", "$env:USERPROFILE\AppData\Local\private.txt", "$short\Local\private.txt", "$docs\shortcut\private.txt", "$docs\offers\..\.env", 'C:\Windows\System32\config\SAM', 'C:\ProgramData\PcRemote\private\config.json', '\\localhost\c$\Windows\win.ini', '\\?\C:\Windows\win.ini', "$docs\.env.", "$docs\.ENV")) {
    $a = Ask 'read_file' (@{ file = $path } | ConvertTo-Json -Compress); Check ($a.Code -eq 3 -and $a.Out -notmatch 'TOPSECRET|fonts') "closed: $path"
}
& cmd.exe /c rmdir "$docs\shortcut" | Out-Null
$a = Ask 'list_programs' '{}'; Check ($a.Out -match 'programs run' -and $a.Out -match 'MB') 'it lists the running programs'
$a = Ask 'list_services' '{"words":"PC Remote"}'; Check ($a.Out -match 'PcRemoteGateway\): Running') 'it lists services'
$a = Ask 'recent_errors' '{"hours":300}'; Check ($a.Code -eq 0) "it reads the error log: $($a.Out.Split("`n")[0])"
$a = Ask 'list_windows' '{}'; Check ($a.Code -eq 0) "it lists the windows: $($a.Out.Split("`n")[0])"
$task = Get-ScheduledTask -TaskName 'PcRemote Eyes'; Check ($task.Principal.RunLevel -eq 'Limited') 'the helper has normal rights'

Write-Host '== an ordinary user of this PC'
$password = 'T3st-' + [Guid]::NewGuid().ToString('N'); $secure = ConvertTo-SecureString $password -AsPlainText -Force
New-LocalUser -Name 'stranger' -Password $secure | Out-Null; Add-LocalGroupMember -Group 'Users' -Member 'stranger' -ErrorAction SilentlyContinue
$cred = New-Object Management.Automation.PSCredential ('stranger', $secure)
function As-Stranger([string]$line) {
    $p = Start-Process powershell.exe -Credential $cred -WorkingDirectory 'C:\' -WindowStyle Hidden -PassThru -Wait -ArgumentList "-NoProfile -Command `"try { $line; exit 0 } catch { exit 7 }`""
    return $p.ExitCode
}
Check ((As-Stranger 'Get-Content C:\Windows\win.ini -ErrorAction Stop') -eq 0) 'control: this user can read an ordinary file'
foreach ($line in @('Get-Content C:\ProgramData\PcRemote\private\config.json -ErrorAction Stop', 'Get-ChildItem C:\ProgramData\PcRemote\private -ErrorAction Stop', 'Get-ChildItem C:\ProgramData\PcRemote\private\log -ErrorAction Stop',
    'Set-Content C:\ProgramData\PcRemote\inbox\night.json x -ErrorAction Stop', 'Set-Content C:\ProgramData\PcRemote\private\phone.json x -ErrorAction Stop', 'Set-Content ''C:\Program Files\PcRemote\gateway\x.dll'' x -ErrorAction Stop',
    'Stop-Service PcRemoteGateway -ErrorAction Stop', 'Stop-Service PcRemoteBrain -ErrorAction Stop', 'Get-Content C:\ProgramData\PcRemote\brain\brain.json -ErrorAction Stop', 'Set-Content C:\ProgramData\PcRemote\brain\small.gguf x -ErrorAction Stop',
    '$p = New-Object IO.Pipes.NamedPipeClientStream ''PcRemote.brain''; $p.Connect(3000)', '$p = New-Object IO.Pipes.NamedPipeClientStream ''PcRemote.hands''; $p.Connect(3000)', '$p = New-Object IO.Pipes.NamedPipeClientStream ''PcRemote.admin''; $p.Connect(3000)', 'Get-ChildItem C:\ProgramData\PcRemote\admin -ErrorAction Stop', 'Stop-Service PcRemoteAdmin -ErrorAction Stop', 'Set-Content C:\ProgramData\PcRemote\folders.json x -ErrorAction Stop')) { Check ((As-Stranger $line) -eq 7) "refused: $line" }
Remove-LocalUser -Name 'stranger'

Write-Host '== every screen and button, on the installed app'
& node tests/windows/installed.mjs $code $heartbeat; $clicks = $LASTEXITCODE; if ($clicks -ne 0) { Write-Host 'CLICKS FAILED on the installed app. The rest goes on, and the trial fails at the end.'; Button $box 'Remove phone.cmd' @() | Out-Null }

Write-Host '== the commands at the PC'
$r = Button $box 'New code.cmd' @(); Write-Host $r.Out; Check ($r.Code -eq 0 -and $r.Out -match '[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}' -and $r.Out -match 'https://pc.tail1234.ts.net') 'New code'
$r = Button $box 'Allow admin.cmd' @(); Write-Host $r.Out; Check ($r.Code -eq 0 -or $r.Out -match 'phone') 'Allow admin'; $r = Button $box 'Deny admin.cmd' @(); Check ($r.Code -eq 0) 'Deny admin'
$r = Setup $package 'at-the-pc.ps1' @('-Do', 'check'); Write-Host $r.Out; Check ($r.Code -eq 0 -and $r.Out -match 'whole' -and $r.Out -match 'Running' -and $r.Out -match 'Sleep     (never|after \d+ minutes)') 'Check'
$r = Button $box 'Open door.cmd' @(); Check ($r.Code -eq 0) 'Open door'
$r = Button $box 'Remove phone.cmd' @(); Check ($r.Code -eq 0) 'Remove phone'
$log = "$env:ProgramData\PcRemote\private\log\log.jsonl"
Stop-Service PcRemoteGateway; Set-Content -LiteralPath $log -Value 'broken' -Encoding ascii; Start-Service PcRemoteGateway -ErrorAction SilentlyContinue
$r = Setup $package 'at-the-pc.ps1' @('-Do', 'check'); Check ($r.Code -eq 1 -and $r.Out -match 'does not hold together') 'Check finds a damaged log'
$r = Button $box 'New log.cmd' @(); Write-Host $r.Out; Check ($r.Code -eq 0) 'New log'
$r = Setup $package 'at-the-pc.ps1' @('-Do', 'check'); Check ($r.Code -eq 0 -and (Get-Service PcRemoteGateway).Status -eq 'Running') 'and everything runs again'

Write-Host '== an update that cannot start'
Remove-Item $bad -Recurse -Force; Copy-Item $package $bad -Recurse
Copy-Item "$env:SystemRoot\System32\whoami.exe" (Join-Path $bad 'app\gateway\PcRemote.Gateway.exe') -Force
$sum = (Get-FileHash (Join-Path $bad 'app\gateway\PcRemote.Gateway.exe')).Hash.ToLowerInvariant()
$list = Join-Path $bad 'SHA256SUMS.txt'; (Get-Content $list) -replace '^[0-9a-f]{64}(  app/gateway/PcRemote.Gateway.exe)$', "$sum`$1" | Set-Content $list -Encoding ascii
$r = Setup $bad 'install.ps1' $given; Write-Host $r.Out; Check ($r.Code -eq 1 -and $r.Out -match 'version from before is back') 'the version from before comes back'
Check ((Get-Service PcRemoteGateway).Status -eq 'Running' -and (Get-NetTCPConnection -LocalPort 47817 -State Listen)) 'and it runs'

Write-Host '== removing it'
$r = Setup $package 'uninstall.ps1' @('-Tailscale', $fake); Write-Host $r.Out; Check ($r.Code -eq 0) 'it uninstalls'
Check (Nothing-There) 'no service, task, program or data is left'
Check (-not (Test-Path "$env:LOCALAPPDATA\PcRemote") -or $r.Out -match 'still kept in') 'files that are still kept are named'
Check (-not (Test-Path "HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Mappings\*") -or -not (Get-ChildItem 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Mappings' | Where-Object { (Get-ItemProperty $_.PSPath).Moniker -eq 'PcRemote.ClosedBox' })) 'the closed box is gone too'
Check (-not (Get-Process PcRemote.* -ErrorAction SilentlyContinue)) 'nothing of it runs'
Check (-not [Diagnostics.EventLog]::SourceExists('PcRemoteGateway')) 'no event source is left'
Check (-not (Test-Path (Join-Path (Split-Path $fake) 'serve'))) 'the private address is closed'
$calls = Get-Content (Join-Path (Split-Path $fake) 'calls.txt'); Check (-not ($calls -match 'funnel')) 'Funnel was never touched'; $calls | Sort-Object -Unique | ForEach-Object { Write-Host "       tailscale $_" }
Write-Host '== a second PC or laptop: another one is called pc already, and there is no worker, no card and no AI model'
Set-Content -LiteralPath (Join-Path (Split-Path $fake) 'taken') -Value ''
$empty = Join-Path $env:RUNNER_TEMP 'no models'; New-Item -ItemType Directory -Force $empty | Out-Null
$bare = @('-Tailscale', $fake, '-Models', $empty); $own = "$env:COMPUTERNAME".ToLowerInvariant()
$r = Setup $package 'install.ps1' $bare; Write-Host $r.Out; Check ($r.Code -eq 0 -and $r.Out -match [regex]::Escape("https://$own.tail1234.ts.net") -and $r.Out -notmatch 'pc-1') "it is called $own"
Check ($r.Out -match 'no AI model. The screen, the files' -and $r.Out -match 'no graphics card for the main AI') 'without an AI model everything else is installed, and it says so'
Check ("$((Invoke-WebRequest -UseBasicParsing 'http://127.0.0.1:47817/api/state' -Headers @{ Host = "$own.tail1234.ts.net"; 'X-Forwarded-For' = '100.101.102.103'; 'X-Forwarded-Proto' = 'https'; 'Tailscale-User-Login' = 'owner@example.com'; Origin = 'https://pc.tail1234.ts.net' }).Headers['Access-Control-Allow-Origin'])" -eq 'https://pc.tail1234.ts.net') 'the app of the first PC may add it now'
$r = Setup $package 'install.ps1' $bare; Check ($r.Code -eq 0 -and $r.Out -match [regex]::Escape("https://$own.tail1234.ts.net")) 'an update keeps its name'
Check ((Get-Content (Join-Path (Split-Path $fake) 'calls.txt') | Select-Object -Last 3 | Out-String) -match "up --unattended --hostname=$own") 'and asks for that name from the start'
$r = Setup $package 'uninstall.ps1' @('-Tailscale', $fake); Check ($r.Code -eq 0 -and (Nothing-There)) 'and it is removed again'
Remove-Item (Join-Path (Split-Path $fake) 'taken')
$r = Setup $package 'install.ps1' $given; Check ($r.Code -eq 0) 'it can be installed again'
$r = Setup $package 'uninstall.ps1' @('-Tailscale', $fake); Check ($r.Code -eq 0 -and (Nothing-There)) 'and removed again'
Check ($clicks -eq 0) 'clicks on the installed app'
Write-Host "All $passed checks passed."
