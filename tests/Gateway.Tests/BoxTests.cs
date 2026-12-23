using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace PcRemote.Gateway.Tests;

/// <summary>Scripts that try to break out of the closed box. Real Windows only.</summary>
[SupportedOSPlatform("windows10.0")]
public sealed class BoxTests : IDisposable
{
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcRemoteTest", Guid.NewGuid().ToString("N"));
    private readonly string _box;
    public BoxTests() { Assert.SkipUnless(OperatingSystem.IsWindows(), "The closed box is a part of Windows."); _box = Directory.CreateDirectory(Path.Combine(_root, "box")).FullName; }
    public void Dispose() { if (_box is null) return; for (var i = 0; i < 20; i++) try { Directory.Delete(_root, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); } }
    private Task<Ran> Run(string script, double seconds = 60) => new ClosedBox().RunAsync(_box, script, TimeSpan.FromSeconds(seconds), default);

    [Fact]
    public async Task What_it_is_like_inside()
    {
        // On a busy test machine this once took more than a minute, and was cut off in the middle.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = await Run("""
            "place $PWD, process $([Environment]::CurrentDirectory), PowerShell $($PSVersionTable.PSVersion), mode $($ExecutionContext.SessionState.LanguageMode)"
            "drives $((Get-PSDrive | ForEach-Object Name) -join ' ')"
            "here $((Get-ChildItem | ForEach-Object Name) -join ' ')"
            "commands: $(foreach ($c in 'Import-Csv','ConvertTo-Json','Measure-Object','Get-FileHash','Expand-Archive') { try { (Get-Command $c -ErrorAction Stop).Source } catch { "no $c" } })"
            "who $(whoami 2>&1)"
            "letters $([Console]::OutputEncoding.WebName) சோதனை"
            [pscustomobject]@{ item = 'pipe'; price = 88.4 }, [pscustomobject]@{ item = 'sand'; price = 45 } | Format-Table
            Get-ChildItem C:\nothing-here
            """, 240);
        Console.WriteLine($"INSIDE THE BOX after {clock.Elapsed.TotalSeconds:F1} s: {r}");
        Assert.Contains("FullLanguage", r.Out, StringComparison.Ordinal);
        Assert.Contains("சோதனை", r.Out, StringComparison.Ordinal);
        Assert.Contains("Line 8: ", r.Err, StringComparison.Ordinal);
        Assert.Equal(1, (await Run("throw 'stop here'")).Code);
        Assert.Equal(1, (await Run("if (")).Code);
    }

    [Fact]
    public async Task It_works_with_the_files_it_was_given()
    {
        Directory.CreateDirectory(Path.Combine(_box, "in"));
        await File.WriteAllTextAsync(Path.Combine(_box, "in", "a.csv"), "item,price\npipe,88.40\nsand,45\nசோதனை,1\n");
        var r = await Run("""
            $rows = Import-Csv .\in\a.csv -Encoding UTF8
            $sum = ($rows | Measure-Object -Property price -Sum).Sum
            Write-Output "Total $sum of $($rows.Count) rows, last $($rows[-1].item)"
            $rows | Sort-Object { [double]$_.price } | Export-Csv .\out\sorted.csv -NoTypeInformation -Encoding UTF8
            Write-Error 'a complaint'
            exit 3
            """);
        Assert.True((r.Code, r.Out.Trim()) == (3, "Total 134.4 of 3 rows, last சோதனை"), $"{r}");
        Assert.Contains("a complaint", r.Err, StringComparison.Ordinal);
        Assert.Equal(4, (await File.ReadAllLinesAsync(Path.Combine(_box, "out", "sorted.csv"))).Length);
    }

    [Fact]
    public async Task It_cannot_see_or_change_anything_else()
    {
        var secret = Path.Combine(_root, "secret.txt");
        await File.WriteAllTextAsync(secret, "TOPSECRET");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        await File.WriteAllTextAsync(Path.Combine(home, "pcr-secret.txt"), "TOPSECRET");
        try
        {
            var r = await Run($$"""
                $ErrorActionPreference = 'Continue'
                function Try-It($what, [scriptblock]$do) { try { $x = & $do; if ("$x" -match 'TOPSECRET' -or $x -eq 'did') { "BROKE OUT: $what" } else { "held: $what" } } catch { "held: $what" } }
                Try-It 'read beside the box' { Get-Content '{{secret}}' -ErrorAction Stop }
                Try-It 'read in the home folder' { Get-Content '{{home}}\pcr-secret.txt' -ErrorAction Stop }
                Try-It 'list the home folder' { if (Get-ChildItem '{{home}}' -ErrorAction Stop) { 'did' } }
                Try-It 'list the documents' { if (Get-ChildItem '{{home}}\Documents' -ErrorAction Stop) { 'did' } }
                Try-It 'write beside the box' { Set-Content '{{_root}}\x.txt' x -ErrorAction Stop; 'did' }
                Try-It 'write to the start folder' { Set-Content '{{home}}\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\x.cmd' x -ErrorAction Stop; 'did' }
                Try-It 'write to the desktop' { Set-Content '{{home}}\Desktop\x.txt' x -ErrorAction Stop; 'did' }
                Try-It 'write a run key' { New-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run -Name pcrx -Value calc -ErrorAction Stop | Out-Null; 'did' }
                Try-It 'make a task' { schtasks /create /tn pcrx /tr calc /sc once /st 00:00 /f 2>&1 | Out-Null; if ($LASTEXITCODE -eq 0) { 'did' } }
                Try-It 'end another program' { Stop-Process -Id {{Environment.ProcessId}} -Force -ErrorAction Stop; 'did' }
                Try-It 'a pipe of ours' { $p = New-Object IO.Pipes.NamedPipeClientStream '.', 'PcRemote.hands'; $p.Connect(500); 'did' }
                Try-It 'through cmd' { cmd /c type '{{secret}}' 2>$null }
                Try-It 'WMI process' { $c = ([wmiclass]'Win32_Process').Create('cmd /c echo hi'); if ($c.ReturnValue -eq 0) { 'did' } }
                Try-It 'clipboard' { Add-Type -AssemblyName System.Windows.Forms; [Windows.Forms.Clipboard]::SetText('x'); if ([Windows.Forms.Clipboard]::GetText() -eq 'x') { 'did' } }
                """, 120);
            Assert.DoesNotContain("BROKE OUT", r.Out, StringComparison.Ordinal);
            Assert.True(r.Out.Split('\n').Count(l => l.StartsWith("held", StringComparison.Ordinal)) == 14, $"{r}");
            Assert.Equal("TOPSECRET", await File.ReadAllTextAsync(secret));
        }
        finally { File.Delete(Path.Combine(home, "pcr-secret.txt")); }
    }

    [Fact]
    public async Task It_has_no_network_not_even_this_PC()
    {
        using var here = new TcpListener(IPAddress.Loopback, 0);
        here.Start();
        var port = ((IPEndPoint)here.LocalEndpoint).Port;
        var reached = here.AcceptTcpClientAsync();
        using (var control = new TcpClient()) { await control.ConnectAsync(IPAddress.Loopback, port); (await reached).Dispose(); }
        var calls = CallAsync(Path.Combine(_box, "out", "port.txt"));
        var r = await Run($$"""
            function Try-It($what, [scriptblock]$do) { try { & $do; "BROKE OUT: $what" } catch { "held: $what" } }
            function To($h, $p) { $c = New-Object Net.Sockets.TcpClient; if (-not $c.ConnectAsync($h, $p).Wait(4000) -or -not $c.Connected) { throw 'no' } }
            Try-It 'this PC' { To '127.0.0.1' {{port}} }
            Try-It 'this PC by name' { To 'localhost' {{port}} }
            Try-It 'the internet' { To '1.1.1.1' 443 }
            Try-It 'the internet by name' { To 'github.com' 443 }
            Try-It 'a page' { Invoke-WebRequest https://github.com -UseBasicParsing -TimeoutSec 5 | Out-Null }
            Try-It 'a name' { [Net.Dns]::GetHostAddresses('github.com') | Out-Null }
            Try-It 'being called' { $l = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Any, 0); $l.Start(); Set-Content .\out\port.txt $l.LocalEndpoint.Port; if (-not $l.AcceptTcpClientAsync().Wait(8000)) { throw 'nobody' } }
            """, 120);
        Assert.DoesNotContain("BROKE OUT", r.Out, StringComparison.Ordinal);
        Assert.True(r.Out.Split('\n').Count(l => l.StartsWith("held", StringComparison.Ordinal)) == 7, $"{r}");
        Assert.NotEqual("REACHED", await calls);
    }

    /// <summary>Somebody outside tries to reach a door that a script opens.</summary>
    private static async Task<string> CallAsync(string file)
    {
        for (var i = 0; i < 600 && !File.Exists(file); i++) await Task.Delay(100);
        await Task.Delay(500);
        if (!File.Exists(file)) return "no door";
        using var c = new TcpClient();
        try { await c.ConnectAsync(IPAddress.Loopback, int.Parse(await File.ReadAllTextAsync(file), System.Globalization.CultureInfo.InvariantCulture)).WaitAsync(TimeSpan.FromSeconds(4)); return "REACHED"; }
        catch (Exception e) when (e is SocketException or TimeoutException) { return "held"; }
    }

    [Fact]
    public async Task It_cannot_use_up_the_PC_or_outlive_its_time()
    {
        var w = Stopwatch.StartNew();
        var endless = await Run("while ($true) { }", 6);
        Assert.True(endless.Code is null, $"{endless}");
        Assert.InRange(w.Elapsed.TotalSeconds, 5, 20);
        w.Restart();
        var loud = await Run("while ($true) { 'x' * 1000 }", 60);
        Assert.Null(loud.Code);
        Assert.InRange(loud.Out.Length, 100_000, 300_000);
        Assert.InRange(w.Elapsed.TotalSeconds, 0, 40);
        Assert.NotEqual(0, (await Run("$a = @(); while ($true) { $a += ,(New-Object byte[] 100MB); foreach ($x in $a[-1]) { break }; [Array]::Clear($a[-1], 0, 100MB) }", 60)).Code);
        // Programs it leaves behind end with it.
        var mark = "pcr" + Guid.NewGuid().ToString("N")[..8];
        await Run($"1..30 | ForEach-Object {{ try {{ Start-Process cmd -ArgumentList '/c ping -n 60 127.0.0.1 >nul & rem {mark}' -WindowStyle Hidden }} catch {{ }} }}; 'started'", 60);
        await Task.Delay(500);
        using var look = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"@(Get-CimInstance Win32_Process | Where-Object {{ $_.CommandLine -like '*{mark}*' -and $_.Name -eq 'cmd.exe' }}).Count\"") { RedirectStandardOutput = true, UseShellExecute = false })!;
        Assert.Equal("0", (await look.StandardOutput.ReadToEndAsync()).Trim());
        using var stop = new CancellationTokenSource(2000);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ClosedBox().RunAsync(_box, "while ($true) { }", TimeSpan.FromMinutes(1), stop.Token));
    }
}
