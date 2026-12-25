# Joins the parts of the package, checks that the result is exactly the tested one, unpacks it, and runs one of its scripts.
param([Parameter(Mandatory = $true)][string]$Run, [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest = @())
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$here = Join-Path $PSScriptRoot 'package'
$files = Join-Path $PSScriptRoot 'files'
$ready = Join-Path $files 'unpacked.txt'
try {
    $want = ([IO.File]::ReadAllText((Join-Path $here 'fingerprint.txt'))).Trim()
    if (-not (Test-Path -LiteralPath $ready) -or ([IO.File]::ReadAllText($ready)).Trim() -ne $want) {
        Write-Host 'Unpacking. This takes a moment.'
        $zip = Join-Path $here 'whole.zip'
        $all = [IO.File]::Create($zip)
        try {
            foreach ($part in Get-ChildItem -LiteralPath $here -Filter 'part-*.bin' | Sort-Object Name) {
                $in = [IO.File]::OpenRead($part.FullName)
                try { $in.CopyTo($all) } finally { $in.Dispose() }
            }
        } finally { $all.Dispose() }
        $in = [IO.File]::OpenRead($zip)
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $is = ([BitConverter]::ToString($sha.ComputeHash($in)) -replace '-', '').ToLowerInvariant() } finally { $in.Dispose(); $sha.Dispose() }
        if ($is -ne $want) { Remove-Item -LiteralPath $zip -Force; throw 'The package is damaged or not complete, so nothing was installed. Tell Claude about this message.' }
        if (Test-Path -LiteralPath $files) { Remove-Item -LiteralPath $files -Recurse -Force }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $files)
        Remove-Item -LiteralPath $zip -Force
        [IO.File]::WriteAllText($ready, $want)
    }
}
catch {
    Write-Host ('STOPPED: ' + $_.Exception.Message) -ForegroundColor Red
    if ($Rest -notcontains '-Quiet') { Read-Host 'Press Enter to close this window' | Out-Null }
    exit 1
}
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
& $powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $files "setup\$Run") @Rest
exit $LASTEXITCODE
