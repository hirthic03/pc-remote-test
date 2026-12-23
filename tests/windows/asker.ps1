# A program of an ordinary administrator that needs administrator rights when its button is tapped, like an installer. It runs under another account, so it writes only into the public folder.
param([string]$At)
& whoami.exe /groups | Set-Content "$At\pcr-before.txt" -Encoding utf8
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$f = New-Object Windows.Forms.Form
$f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'; $f.Location = '60,500'; $f.Size = '620,120'; $f.TopMost = $true; $f.BackColor = [Drawing.Color]::FromArgb(192, 57, 43); $f.Text = 'pcr asks for rights'
$f.Add_MouseUp({
    try { Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -ArgumentList "-NoProfile -Command whoami /groups | Set-Content $At\pcr-elevated.txt -Encoding utf8" -ErrorAction Stop; Add-Content "$At\pcr-asked.txt" 'yes' } catch { Add-Content "$At\pcr-asked.txt" "no: $($_.Exception.Message)" }
})
$c = New-Object Windows.Forms.Timer; $c.Interval = 300; $c.Add_Tick({ if (Test-Path "$At\pcr-end.txt") { $f.Close() } }); $c.Start()
[Windows.Forms.Application]::Run($f)
