# A plain window for the test of the live screen. It writes down what really arrives in Windows: words, clicks, the wheel, and dragging.
param([string]$Out)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Note([string]$what) { [IO.File]::AppendAllText($Out, "$what`n", [Text.UTF8Encoding]::new($false)) }
$f = New-Object Windows.Forms.Form
$f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'; $f.Location = '60,60'; $f.Size = '620,420'; $f.TopMost = $true; $f.BackColor = [Drawing.Color]::FromArgb(27, 79, 114); $f.Text = 'pcr test window'
$t = New-Object Windows.Forms.TextBox; $t.Multiline = $true; $t.Location = '20,20'; $t.Size = '420,120'; $t.Font = New-Object Drawing.Font('Segoe UI', 12)
# Text fields of this old kind do not know Ctrl+A by themselves. Every ordinary program does.
$t.Add_KeyDown({ param($x, $e) if ($e.Control -and $e.KeyCode -eq 'A') { $t.SelectAll(); $e.SuppressKeyPress = $true } })
$b = New-Object Windows.Forms.Button; $b.Text = 'Save'; $b.Location = '20,160'; $b.Size = '140,50'; $b.BackColor = [Drawing.Color]::FromArgb(154, 160, 166); $b.FlatStyle = 'Flat'
$b.Add_Click({ Note ('text ' + $t.Text.Replace("`r`n", '\n')); $b.BackColor = [Drawing.Color]::FromArgb(30, 142, 62) })
$p = New-Object Windows.Forms.Panel; $p.Location = '20,230'; $p.Size = '420,160'; $p.BackColor = [Drawing.Color]::FromArgb(244, 180, 0)
$p.Add_MouseDown({ param($x, $e) Note "down $($e.Button) $($e.X),$($e.Y)"; $p.Focus() }); $p.Add_MouseUp({ param($x, $e) Note "up $($e.Button) $($e.X),$($e.Y)" }); $p.Add_MouseDoubleClick({ param($x, $e) Note "double $($e.Button)" }); $p.Add_MouseWheel({ param($x, $e) Note "wheel $($e.Delta)" })
$film = New-Object Windows.Forms.Label; $film.Location = '460,20'; $film.Size = '140,370'; $film.BackColor = 'Black'; $n = 0
$c = New-Object Windows.Forms.Timer; $c.Interval = 15; $c.Add_Tick({ if (Test-Path "$Out.film") { $script:n++; $film.BackColor = [Drawing.Color]::FromArgb(($script:n * 37) % 256, ($script:n * 91) % 256, ($script:n * 13) % 256) }; if (Test-Path "$Out.end") { $f.Close() } }); $c.Start()
$f.KeyPreview = $true; $f.Add_KeyDown({ param($x, $e) Note "key $($e.KeyData)" })
$f.Controls.AddRange(@($t, $b, $p, $film)); $f.Add_Shown({ $f.Activate(); $t.Focus(); Note 'ready' })
[Windows.Forms.Application]::Run($f)
