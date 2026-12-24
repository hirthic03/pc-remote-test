# Installs PC Remote, or updates it. Everything it changes is listed in README.txt, and uninstall.ps1 takes all of it back.
param(
    [string]$Owner = "$env:USERDOMAIN\$env:USERNAME",
    [string]$Heartbeat = '',
    # The next four are only used by the automatic test.
    [string]$Tailscale = '',
    [string]$Models = '',
    [switch]$AnyAnswer,
    [switch]$Quiet
)
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not (Test-Admin)) {
    $pass = @('-Owner', ('"{0}"' -f $Owner))
    if ($Heartbeat) { $pass += @('-Heartbeat', ('"{0}"' -f $Heartbeat)) }
    Request-Admin $PSCommandPath $pass
}

$package = Split-Path -Parent $PSScriptRoot
$sc = Get-Sc
function Say([string]$text) { Write-Host ('  ' + $text) }
function Step([string]$text) { Write-Host ''; Write-Host $text -ForegroundColor Cyan }

try {
    Step '1 of 8  Checking this package and this PC'
    $listed = @{}
    foreach ($line in Get-Content -LiteralPath (Join-Path $package 'SHA256SUMS.txt')) {
        if ($line -match '^([0-9a-f]{64})  (.+)$') { $listed[$Matches[2]] = $Matches[1] }
    }
    if ($listed.Count -lt 10) { throw 'The list of fingerprints is damaged.' }
    foreach ($name in $listed.Keys) {
        $file = Join-Path $package ($name -replace '/', '\')
        if (-not (Test-Path -LiteralPath $file)) { throw "A file is missing from the package: $name" }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -ne $listed[$name]) { throw "A file is not the one that was tested: $name" }
    }
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $package 'app') -Recurse -File) {
        $name = $file.FullName.Substring($package.Length + 1) -replace '\\', '/'
        if (-not $listed.ContainsKey($name)) { throw "There is a file that does not belong here: $name" }
    }
    Say ("All {0} files are exactly the tested ones." -f $listed.Count)
    # The one big program in here that is not our own must carry the signature of its makers.
    $node = Get-AuthenticodeSignature -LiteralPath (Join-Path $package 'app\gateway\think\node.exe')
    if ($node.Status -ne 'Valid' -or $node.SignerCertificate.Subject -notmatch 'OpenJS Foundation') { throw "node.exe is not signed by its makers ($($node.Status)). Nothing was changed." }

    if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Build -lt 19041) { throw 'This needs 64-bit Windows 11, or Windows 10 from version 2004 on.' }
    if ($env:PROCESSOR_ARCHITEW6432 -eq 'ARM64' -or $env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { Say 'This PC has an ARM processor. PC Remote was never tested on one. It may work, but nobody has seen it.' }
    $policy = Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -Name 'VerifiedAndReputablePolicyState' -ErrorAction SilentlyContinue
    if ($policy -and $policy.VerifiedAndReputablePolicyState -eq 1) {
        throw 'Smart App Control is on. It blocks every program without a paid signature, this one included. Nothing was changed. Tell Claude about this message.'
    }
    $ownerSid = (New-Object Security.Principal.NTAccount($Owner)).Translate([Security.Principal.SecurityIdentifier]).Value
    $ours = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $ours -and (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)) { throw "Another program already uses port $Port. Nothing was changed." }
    if (-not $Heartbeat) { $Heartbeat = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'settings.json') -Raw | ConvertFrom-Json).heartbeat }
    Say 'This PC is fine.'

    Step '2 of 8  Tailscale, the private network between your phone and this PC'
    $testing = [bool]$Tailscale
    if (-not $Tailscale) { $Tailscale = Find-Tailscale }
    if (-not $Tailscale) {
        Say 'Tailscale is not on this PC yet. It is free for personal use.'
        Say 'It adds one Windows service and one network adapter. Existing connections are not changed.'
        Say 'If a big download is running on this PC, it is safer to let it finish first.'
        $answer = Read-Host '  Install Tailscale now and accept its terms (tailscale.com/terms)? Type yes'
        if ($answer -ne 'yes') { throw 'Tailscale was not installed. Nothing was changed.' }
        $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
        if ($winget) {
            & $winget.Source install --id Tailscale.Tailscale --exact --source winget --silent --accept-package-agreements --accept-source-agreements | Out-Host
        }
        $Tailscale = Find-Tailscale
        if (-not $Tailscale) {
            & explorer.exe 'https://tailscale.com/download/windows'
            throw 'Tailscale could not be installed from here. Its download page is open now: install it from there, then start this installer again.'
        }
    }

    function Get-Net {
        $r = Invoke-Tool $Tailscale @('status', '--json')
        try { return $r.Out | ConvertFrom-Json } catch { return $null }
    }
    $net = $null
    for ($i = 0; $i -lt 30 -and -not $net; $i++) { $net = Get-Net; if (-not $net) { Start-Sleep -Seconds 1 } }
    if (-not $net) { throw 'Tailscale does not answer. Restart it from the Start menu, then start this installer again.' }
    if ((Get-Field $net 'BackendState') -ne 'Running') {
        Say 'Your browser opens now. Sign in with a personal account (Google, Apple, Microsoft or GitHub).'
        Say 'Do not use a nightworks.net address: Tailscale treats those as a business. Remember which account you use, the phone needs the same one.'
    }
    # Also run when it is signed in already, so that these settings are certain. unattended: it works before anyone signs in to Windows.
    # The name of this PC must never change later, because the key on the phone belongs to it. So an update takes the name from before.
    $wanted = 'pc'
    $known = Join-Path $Private 'config.json'
    if (Test-Path -LiteralPath $known) { $label = ((Get-Content -LiteralPath $known -Raw | ConvertFrom-Json).host -split '\.')[0]; if ($label -match '^[a-z0-9-]+$') { $wanted = $label } }
    $up = Start-Process -FilePath $Tailscale -ArgumentList "up --unattended --hostname=$wanted --accept-dns=false --accept-routes=false --reset" -NoNewWindow -PassThru
    $opened = $false
    $until = (Get-Date).AddMinutes(10)
    while ($true) {
        $net = Get-Net
        if ($net -and (Get-Field $net 'BackendState') -eq 'Running' -and (Get-Field $net.Self 'DNSName')) { break }
        $link = if ($net) { Get-Field $net 'AuthURL' } else { $null }
        if (-not $opened -and $link -like 'https://login.tailscale.com/*') { & explorer.exe $link; $opened = $true; Say "If no browser opened, go to $link" }
        if ((Get-Date) -gt $until) { if (-not $up.HasExited) { $up.Kill() }; throw 'The sign-in to Tailscale was not finished within ten minutes. Start this installer again when you are ready.' }
        Start-Sleep -Seconds 2
    }
    if (-not $up.WaitForExit(20000)) { $up.Kill() }
    # Another PC of yours is called "pc" already. This one then gets the name that Windows gave it, which tells you more than "pc-1".
    if ($wanted -eq 'pc' -and $net.Self.DNSName -match '^pc-\d+\.') {
        $own = ("$env:COMPUTERNAME".ToLowerInvariant() -replace '[^a-z0-9-]', '-').Trim('-')
        if ($own) {
            Invoke-Checked $Tailscale @('set', "--hostname=$own") 'Naming this PC' | Out-Null
            for ($i = 0; $i -lt 60; $i++) { $net = Get-Net; if ($net -and (Get-Field $net.Self 'DNSName') -like "$own*") { break }; Start-Sleep -Seconds 1 }
        }
    }
    $hostName = $net.Self.DNSName.TrimEnd('.').ToLowerInvariant()
    $login = $net.User.PSObject.Properties[[string]$net.Self.UserID].Value.LoginName
    if (-not $login -or $hostName -notmatch '^[a-z0-9-]+(\.[a-z0-9-]+)+$') { throw 'Tailscale did not say who you are or what this PC is called.' }
    Say "Signed in as $login. This PC is $hostName."

    Step '3 of 8  Copying the program'
    Stop-Ours
    Stop-Eyes
    $before = "$ProgramFolder.before"
    if (Test-Path -LiteralPath $before) { Remove-Item -LiteralPath $before -Recurse -Force }
    if (Test-Path -LiteralPath $ProgramFolder) { Move-Item -LiteralPath $ProgramFolder -Destination $before }
    New-Item -ItemType Directory -Path $ProgramFolder | Out-Null
    Copy-Item -Path (Join-Path $package 'app\*') -Destination $ProgramFolder -Recurse
    # The AI server for the graphics card is the same as the other one plus one file. It is kept once in the package.
    Copy-Item -Path (Join-Path $ProgramFolder 'llama-cpu\*') -Destination (Join-Path $ProgramFolder 'llama-card')
    Say $ProgramFolder

    Step '4 of 8  The gateway: a Windows service with almost no rights'
    # Its own account, made by Windows for this service alone. It is no administrator and cannot open your files.
    function Set-Ours([string]$name, [string]$verb, [string]$title, [string]$about) {
        if (-not (Get-Service -Name $name -ErrorAction SilentlyContinue)) { New-Service -Name $name -BinaryPathName ('"{0}" {1}' -f $Gateway, $verb) -DisplayName $title -Description $about -StartupType Automatic | Out-Null }
        Invoke-Checked $sc @('config', $name, 'obj=', "NT SERVICE\$name", 'start=', 'delayed-auto') 'Setting the account' | Out-Null
        Invoke-Checked $sc @('sidtype', $name, 'unrestricted') 'Setting the account' | Out-Null
        Invoke-Checked $sc @('privs', $name, 'SeChangeNotifyPrivilege') 'Taking rights away' | Out-Null
        Invoke-Checked $sc @('failure', $name, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000') 'Setting the restart rule' | Out-Null
    }
    Set-Ours $ServiceName 'run' 'PC Remote gateway' 'Lets your own phone see this PC over your private network.'
    # The only part with administrator rights. It does nothing until you allow it at the PC, and then only with your face or finger over the exact command.
    if (-not (Get-Service -Name $AdminName -ErrorAction SilentlyContinue)) { New-Service -Name $AdminName -BinaryPathName ('"{0}" admin' -f $Gateway) -DisplayName 'PC Remote administrator' -Description 'Carries out administrator commands that were signed on the phone with Face ID or fingerprint.' -StartupType Automatic | Out-Null }
    Invoke-Checked $sc @('config', $AdminName, 'obj=', 'LocalSystem', 'start=', 'delayed-auto') 'Setting the account' | Out-Null
    Invoke-Checked $sc @('failure', $AdminName, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000') 'Setting the restart rule' | Out-Null
    Set-Ours $BrainName 'brain' 'PC Remote AI' 'Runs the local AI for PC Remote. It leaves the graphics card to other work.'
    if (-not [Diagnostics.EventLog]::SourceExists($ServiceName)) { New-EventLog -LogName Application -Source $ServiceName }

    # The private folder: Windows itself, administrators and the gateway. Nobody else, you without administrator rights included.
    # The inbox: the helper in your session writes, the gateway only reads.
    foreach ($folder in @($DataFolder, $Private, $Inbox, $Brain, (Join-Path $Brain 'log'), (Join-Path $DataFolder 'admin'))) { if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null } }
    function Set-Rights([string]$folder, [hashtable]$rights) {
        $acl = New-Object Security.AccessControl.DirectorySecurity
        $acl.SetOwner((New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'))
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($who in $rights.Keys) {
            $id = if ($who -like 'S-1-*') { New-Object Security.Principal.SecurityIdentifier $who } else { New-Object Security.Principal.NTAccount $who }
            $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($id, $rights[$who], 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
        }
        Set-Acl -LiteralPath $folder -AclObject $acl
        # Whatever was in the folder before takes over exactly these rights.
        Get-ChildItem -LiteralPath $folder -Force | ForEach-Object { Invoke-Checked (Join-Path $env:SystemRoot 'System32\icacls.exe') @($_.FullName, '/reset', '/T', '/C', '/L', '/Q') 'Setting folder rights' | Out-Null }
    }
    $service = "NT SERVICE\$ServiceName"
    $thinker = "NT SERVICE\$BrainName"
    Set-Rights $DataFolder @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl'; $service = 'ReadAndExecute'; $thinker = 'ReadAndExecute'; $ownerSid = 'ReadAndExecute' }
    Set-Rights $Private @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl'; $service = 'Modify' }
    Set-Rights $Inbox @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl'; $service = 'ReadAndExecute'; $thinker = 'ReadAndExecute'; $ownerSid = 'Modify' }
    # Which phone may sign administrator commands, and their log. Not even the gateway can look in here.
    Set-Rights (Join-Path $DataFolder 'admin') @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl' }
    # The AI can read its models and settings, and write only what it said when it failed.
    Set-Rights $Brain @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl'; $thinker = 'ReadAndExecute' }
    Set-Rights (Join-Path $Brain 'log') @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl'; $thinker = 'Modify' }

    $config = @{ host = $hostName; ownerLogin = $login; port = $Port; ownerSid = $ownerSid } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText((Join-Path $Private 'config.json'), $config, (New-Object Text.UTF8Encoding $false))

    $alive = $false
    $began = Get-Date
    try {
        Start-Service -Name $ServiceName
        for ($i = 0; $i -lt 60 -and -not $alive; $i++) {
            Start-Sleep -Milliseconds 500
            $alive = [bool](Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
        }
    } catch { Say $_.Exception.Message }
    if (-not $alive) {
        $why = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $began } -ErrorAction SilentlyContinue |
            Where-Object { $_.ProviderName -in @($ServiceName, '.NET Runtime') -and $_.Level -in @(1, 2) } | Select-Object -First 1
        if (Test-Path -LiteralPath $before) {
            Stop-Ours
            Remove-Item -LiteralPath $ProgramFolder -Recurse -Force
            Move-Item -LiteralPath $before -Destination $ProgramFolder
            Start-Ours
            Say 'The version from before is back and running.'
        }
        throw ('The gateway did not start. ' + $(if ($why) { $why.Message.Substring(0, [Math]::Min(800, $why.Message.Length)) }))
    }
    $listening = @(Get-NetTCPConnection -LocalPort $Port -State Listen | Select-Object -ExpandProperty LocalAddress -Unique)
    if ($listening.Count -ne 1 -or $listening[0] -ne '127.0.0.1') { Stop-Ours; throw "The gateway can be reached from outside this PC ($($listening -join ', ')). It was stopped." }
    if (Test-Path -LiteralPath $before) { Remove-Item -LiteralPath $before -Recurse -Force }
    Say 'It runs, and it can only be reached from this PC itself.'

    Step '5 of 8  The helper in your own Windows session'
    # Which folders the AI may look into and change. Where they are is read from your own Windows settings, because OneDrive may have moved them.
    $userFolder = (Get-ItemProperty -LiteralPath "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$ownerSid").ProfileImagePath
    $shell = Get-Item -LiteralPath "Registry::HKEY_USERS\$ownerSid\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders" -ErrorAction SilentlyContinue
    $names = [ordered]@{}
    foreach ($f in @(@('documents', 'Personal', 'Documents'), @('desktop', 'Desktop', 'Desktop'), @('downloads', '{374DE290-123F-4565-9164-39C4925E467B}', 'Downloads'), @('pictures', 'My Pictures', 'Pictures'), @('videos', 'My Video', 'Videos'), @('music', 'My Music', 'Music'), @('dev', '', 'Dev'), @('onedrive', '', 'OneDrive'))) {
        $at = if ($shell -and $f[1]) { $shell.GetValue($f[1], $null, 'DoNotExpandEnvironmentNames') } else { $null }
        $at = if ($at) { $at -replace '%USERPROFILE%', $userFolder.Replace('$', '$$') } else { Join-Path $userFolder $f[2] }
        if ($at -notmatch '%' -and (Test-Path -LiteralPath $at)) { $names[$f[0]] = $at }
    }
    $look = @($userFolder) + @($names.Values | Where-Object { $_ -notlike "$userFolder\*" })
    $change = @($names.Keys | Where-Object { $_ -ne 'onedrive' } | ForEach-Object { $names[$_] })
    # The Night and Buddy work: the AI may read it and never change it. Folders called night-... or buddy-... are covered by the program itself.
    $keep = @('owner-briefs', 'writers-out', 'review10-out' | ForEach-Object { Join-Path $(if ($names.Contains('desktop')) { $names['desktop'] } else { $userFolder }) $_ })
    $keep += @((Join-Path $(if ($names.Contains('documents')) { $names['documents'] } else { $userFolder }) 'Codex'), (Join-Path $userFolder 'Dev\pc-remote'), (Split-Path -Parent (Split-Path -Parent $Heartbeat)))
    $rules = @{ names = $names; look = $look; change = $change; keep = @($keep | Where-Object { $_ }); closed = @() } | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText((Join-Path $DataFolder 'folders.json'), $rules, (New-Object Text.UTF8Encoding $false))
    Say ('The AI may look into ' + ($look -join ' and ') + '.')
    Say 'Passwords, keys, browser data and program settings are closed to it, whatever it is asked.'
    $arguments = '--heartbeat "{0}" --inbox "{1}" --tailscale "{2}" --hands "{3}"' -f $Heartbeat, $Inbox, $Tailscale, $Gateway
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 10 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $TaskName -Force -Action (New-ScheduledTaskAction -Execute $Eyes -Argument $arguments) -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $Owner) `
        -Principal (New-ScheduledTaskPrincipal -UserId $Owner -LogonType Interactive -RunLevel Limited) -Settings $settings -Description 'The part of PC Remote that works in your own session, with your normal rights.' | Out-Null
    Start-ScheduledTask -TaskName $TaskName
    $note = Join-Path $Inbox 'night.json'
    for ($i = 0; $i -lt 40 -and -not (Test-Path -LiteralPath $note); $i++) { Start-Sleep -Milliseconds 500 }
    if (Test-Path -LiteralPath $note) {
        Say 'It runs with your normal rights.'
        for ($i = 0; $i -lt 20; $i++) { $hands = Invoke-Tool $Gateway @('ask-hands', 'list_folder', '{"folder":"documents"}'); if ($hands.Code -eq 0) { break }; Start-Sleep -Milliseconds 500 }
        if ($hands.Code -eq 0) { Say 'It can look into your folders.' } else { Say "NOT READY: it cannot look into your folders. $($hands.Out.Trim())" }
    } else { Say 'NOT RUNNING YET. It starts when you next sign in to Windows. Until then the phone shows no Night status.' }

    Step '6 of 8  The AI on this PC'
    # A problem here never stops the rest: the phone still shows the PC, and tells what is wrong with the AI.
    $aiProblem = $null
    try {
        $system = Join-Path $env:SystemRoot 'System32'
        if (@('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'vcomp140.dll') | Where-Object { -not (Test-Path -LiteralPath (Join-Path $system $_)) }) {
            Say 'The AI needs Microsoft''s free "Visual C++ Redistributable" (about 25 MB), which this PC does not have yet.'
            if ($Quiet -or (Read-Host '  Install it now from Microsoft? Type yes') -ne 'yes') { throw 'The Visual C++ Redistributable is missing.' }
            & winget.exe install --id Microsoft.VCRedist.2015+.x64 --exact --source winget --silent --accept-package-agreements --accept-source-agreements | Out-Host
        }
        if (-not $Models) { $Models = [Environment]::GetEnvironmentVariable('OLLAMA_MODELS', 'User') }
        if (-not $Models) { $Models = [Environment]::GetEnvironmentVariable('OLLAMA_MODELS', 'Machine') }
        if (-not $Models) { $Models = Join-Path $env:USERPROFILE '.ollama\models' }
        # If Ollama's file cannot be used: the same model from its public page, checked against the fingerprint seen when this was built.
        $choices = @(
            @{ name = 'qwen3.5:4b'; file = 'small.gguf'; gb = '2.7'; sum = '00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4'; url = 'https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/main/Qwen3.5-4B-Q4_K_M.gguf' }
            @{ name = 'qwen3.5:9b'; file = 'main.gguf'; gb = '5.7'; sum = '03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8'; url = 'https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/main/Qwen3.5-9B-Q4_K_M.gguf' }
        )
        # Loads a file, goes on where an earlier try stopped, and keeps it only if it is exactly the expected one.
        function Get-File([string]$Url, [string]$To, [string]$Sum, [double]$Gb) {
            $drive = Get-PSDrive -Name ([IO.Path]::GetPathRoot($To).Substring(0, 1))
            $have = if (Test-Path -LiteralPath "$To.part") { (Get-Item -LiteralPath "$To.part").Length / 1GB } else { 0 }
            if ($drive.Free / 1GB -lt $Gb - $have + 2) { Say ('There is not enough room on drive {0}: {1:N1} GB free, and it needs {2:N1} GB more and 2 GB to spare. Nothing was loaded.' -f $drive.Name, ($drive.Free / 1GB), ($Gb - $have)); return $false }
            & (Join-Path $system 'curl.exe') -L --fail --retry 5 -C - -o "$To.part" $Url | Out-Host
            $broke = $LASTEXITCODE -ne 0
            $right = (Test-Path -LiteralPath "$To.part") -and (Get-FileHash -LiteralPath "$To.part" -Algorithm SHA256).Hash.ToLowerInvariant() -eq $Sum
            if ($broke -and -not $right) { Say 'The download broke off. Start this installer again and it goes on where it stopped.'; return $false }
            if (-not $right) { Remove-Item -LiteralPath "$To.part" -Force; Say 'The downloaded file is not the expected one. It was thrown away.'; return $false }
            Move-Item -LiteralPath "$To.part" -Destination $To -Force
            [IO.File]::WriteAllText("$To.from", $Sum)
            return $true
        }
        function Get-Model($m) {
            $to = Join-Path $Brain $m.file
            Say "$($m.name): making our own copy from Ollama's folder. Ollama's file is only read."
            $r = Invoke-Tool $Gateway @('prepare-model', $Models, $m.name, $to) 1800
            Say $r.Out.Trim()
            if ($r.Code -eq 0) { return $to }
            if ((Test-Path -LiteralPath $to) -and (Test-Path -LiteralPath "$to.from") -and ([IO.File]::ReadAllText("$to.from") -eq $m.sum)) { Say 'The downloaded copy from last time is used.'; return $to }
            if ($Quiet -or (Read-Host "  Download it instead ($($m.gb) GB, free, from huggingface.co)? Type yes") -ne 'yes') { return $null }
            if (@(Get-File $m.url $to $m.sum ([double]$m.gb))[-1]) { return $to } else { return $null }
        }
        # The main AI needs a graphics card of NVIDIA with 8 GB. A laptop without one is not made to load it for nothing.
        $card = 0
        $smi = Join-Path $system 'nvidia-smi.exe'
        if (Test-Path -LiteralPath $smi) { $m = [regex]::Match((Invoke-Tool $smi @('--query-gpu=memory.total', '--format=csv,noheader,nounits')).Out, '\d+'); if ($m.Success) { $card = [int]$m.Value } }
        $memory = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
        if ($memory -lt 12) { Say "This PC has $memory GB of memory. The AI takes about 4 GB while it works, so close large programs then, or say no below. Everything but the AI works without it." }
        $small = @(Get-Model $choices[0])[-1]
        $main = if ($card -ge 7500 -or $AnyAnswer) { @(Get-Model $choices[1])[-1] } else { Say 'This PC has no graphics card for the main AI. The small one does all the work.'; $null }
        $brains = @{}
        if ($small) { $brains.small = @{ name = 'qwen3.5:4b'; exe = (Join-Path $ProgramFolder 'llama-cpu\llama-server.exe'); model = $small; context = 16384; threads = 4 } }
        if ($main) { $brains.main = @{ name = 'qwen3.5:9b'; exe = (Join-Path $ProgramFolder 'llama-card\llama-server.exe'); model = $main; context = 16384; threads = 4; card = $true; needMiB = 6000; extra = @('--device', 'Vulkan0') } }
        # What writes down his voice. Free models from their public pages, each checked against the fingerprint seen when this was built.
        $ears = @(
            @{ file = 'ears.bin'; gb = 0.6; sum = '394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2'; url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v3-turbo-q5_0.bin' }
            @{ file = 'ears-guess.bin'; gb = 0.1; sum = '422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898'; url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin' }
            @{ file = 'ears-tamil.bin'; gb = 0.2; sum = '227e8a3b257de6e49a62c736708f89812573b6a39142f831cb9e7815a57dbfa2'; url = 'https://huggingface.co/Pomni/whisper-tamil-small-ggml-allquants/resolve/88610226515fc2163154a0e87ccd4a72ce0ca652/ggml-tamil-small-q5_1.bin' }
        )
        $open = @($ears | Where-Object { $to = Join-Path $Brain $_.file; -not ((Test-Path -LiteralPath $to) -and (Test-Path -LiteralPath "$to.from") -and ([IO.File]::ReadAllText("$to.from") -eq $_.sum)) })
        if ($open.Count -gt 0) {
            Say 'Your voice: to write down what you say into the phone, the PC needs three free speech models from huggingface.co, 0.8 GB together.'
            Say 'They work on this PC only. Nothing that you say goes to anybody else.'
            if (-not $Quiet -and (Read-Host '  Download them now? Type yes') -eq 'yes') {
                foreach ($e in $open) { if (-not @(Get-File $e.url (Join-Path $Brain $e.file) $e.sum $e.gb)[-1]) { break } }
            } else { Say 'Without them, the microphone button in the app stays silent. Start this installer again whenever you want them.' }
        }
        if (Test-Path -LiteralPath (Join-Path $Brain 'ears.bin')) {
            $cores = [int](Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum
            $brains.ears = @{ model = (Join-Path $Brain 'ears.bin'); guess = (Join-Path $Brain 'ears-guess.bin'); tamil = (Join-Path $Brain 'ears-tamil.bin'); threads = [Math]::Max(2, [Math]::Min(8, $cores)) }
        }
        [IO.File]::WriteAllText((Join-Path $Brain 'brain.json'), ($brains | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))
        if ($brains.ContainsKey('ears')) {
            $wav = Join-Path $env:TEMP 'pc-remote-voice.wav'
            try {
                # Windows speaks a sentence into a file, and the ears have to understand it.
                Add-Type -AssemblyName System.Speech
                $voice = New-Object Speech.Synthesis.SpeechSynthesizer
                $voice.SetOutputToWaveFile($wav, (New-Object Speech.AudioFormat.SpeechAudioFormatInfo(16000, [Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [Speech.AudioFormat.AudioChannel]::Mono)))
                $voice.Speak('Copy the report from Monday to my desktop.')
                $voice.Dispose()
                Say 'Letting the PC listen to a sentence.'
                Say (Invoke-Tool $Gateway @('try-ears', $wav, 'report') 400).Out.Trim()
            } catch { Say "The voice could not be tried here: $($_.Exception.Message)" }
            finally { if (Test-Path -LiteralPath $wav) { Remove-Item -LiteralPath $wav -Force } }
        }
        if (-not $small) { throw 'This PC has no AI model. The screen, the files and everything else on the phone work without it.' }
        Say 'Asking the small AI a sum. This takes up to a minute.'
        $r = Invoke-Tool $Gateway @('try-brain', 'small') 400
        Say $r.Out.Trim()
        if ($r.Code -ne 0 -and -not ($AnyAnswer -and $r.Code -eq 6)) { throw 'The small AI did not pass its test.' }
        if (-not $main) { Say 'The small AI does all the work.' }
        else { Say 'The main AI uses the graphics card, so it is only tried when nothing else needs the card. The phone shows how it goes.' }
    } catch { $aiProblem = $_.Exception.Message; Say "NOT READY: $aiProblem Everything else goes on. Start this installer again to repeat this step." }
    Start-Service -Name $BrainName
    Start-Service -Name $AdminName

    Step '7 of 8  The private address'
    $open = Invoke-Tool $Tailscale @('serve', 'status', '--json')
    $now = try { $open.Out | ConvertFrom-Json } catch { $null }
    $web = if ($now) { $now.PSObject.Properties['Web'] } else { $null }
    if ($web) {
        foreach ($site in $web.Value.PSObject.Properties) {
            foreach ($handler in $site.Value.Handlers.PSObject.Properties) {
                $proxy = $handler.Value.PSObject.Properties['Proxy']
                if ($site.Name -like '*:443' -and (-not $proxy -or $proxy.Value -ne "http://127.0.0.1:$Port")) { throw 'Tailscale already serves something else at this address. It was left as it is. Tell Claude about this message.' }
            }
        }
    }
    Say 'The first time, Tailscale may show a link here. Open it and allow HTTPS, then this goes on by itself.'
    if ($testing) { Invoke-Checked $Tailscale @('serve', '--bg', '--https=443', "http://127.0.0.1:$Port") 'Opening the private address' | Out-Null }
    else {
        & $Tailscale serve --bg --https=443 "http://127.0.0.1:$Port" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Tailscale could not open the private address. Everything else is installed. Start this installer again to repeat this step.' }
    }
    $open = Invoke-Checked $Tailscale @('serve', 'status', '--json') 'Reading the private address'
    if ($open -match '"AllowFunnel"\s*:\s*\{[^}]*true') { Invoke-Tool $Tailscale @('serve', '--https=443', 'off') | Out-Null; throw 'Tailscale would have opened this to the internet. The address was closed again. Tell Claude about this message.' }
    if ($open -notmatch [regex]::Escape("http://127.0.0.1:$Port")) { throw 'Tailscale did not keep the private address.' }
    Say "https://$hostName is open, only inside your private network."

    Step '8 of 8  Your phone'
    & $Gateway check | Out-Host
    Write-Host "Sleep     $(Get-SleepNote)"
    $code = Invoke-Tool $Gateway @('new-code')
    if ($code.Code -eq 0) {
        Write-Host ''
        Write-Host '  1. On your phone, install the Tailscale app and sign in with the same account.'
        Write-Host "  2. Open  https://$hostName  in Safari (iPhone) or Chrome (Android)."
        Write-Host "     Is this your second PC or laptop? Then open PC Remote on your phone as always: page PC, Add a PC or laptop."
        Write-Host "  3. Type this code:  $($code.Out.Trim())   (it works for 20 minutes)" -ForegroundColor Green
        Write-Host '  4. Add the page to your Home Screen, open it from there, and turn on alerts on the page PC.'
        Write-Host '  5. Then double-click "Allow admin" here. The live screen, your files and administrator commands need it.'
    } else { Say 'Your phone from before still works. Nothing to do there.' }
    Write-Host ''
    if ($aiProblem) { Write-Host "Done, but the AI is not ready: $aiProblem" -ForegroundColor Yellow } else { Write-Host 'Done.' -ForegroundColor Green }
    Wait-Key -Quiet:$Quiet
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('STOPPED: ' + $_.Exception.Message) -ForegroundColor Red
    if ($Quiet) { Write-Host $_.ScriptStackTrace }
    Wait-Key -Quiet:$Quiet
    exit 1
}
