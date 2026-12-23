using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>The administrator helper on its own, asked by a gateway that lies.</summary>
public sealed class AdminTests : IAsyncLifetime
{
    private sealed class Runner : IAdminRunner
    {
        public readonly List<(string Script, string[] Arguments)> Ran = [];
        public Task<Ran> PowerShellAsync(string script, string[] arguments, TimeSpan limit)
        {
            if (script == AdminRules.Reader) return Task.FromResult(new Ran(0, """{"mistakes":[],"commands":[{"name":"Get-Date","text":"Get-Date"}],"calls":[],"strings":[],"using":0}""", ""));
            lock (Ran) Ran.Add((script, arguments));
            return Task.FromResult(new Ran(0, "Running", ""));
        }
        public string? Service(string name) => name is "Spooler" or "postgresql-x64-16" or "Tailscale" ? "running" : null;
    }

    private Rig _rig = null!;
    private readonly SoftPhone _phone = new();
    private readonly Runner _runner = new();
    private AdminService _admin = null!;

    public async ValueTask InitializeAsync()
    {
        _rig = await Rig.StartAsync();
        await _rig.AddPhone(_phone);
        await File.WriteAllTextAsync(_rig.Paths.Config, $$"""{"host":"{{Rig.Host}}","ownerLogin":"{{Rig.Owner}}","port":47817}""");
        _admin = new AdminService(_rig.Paths, _rig.Time, NullLogger<AdminService>.Instance, _runner);
        await _admin.StartAsync(default);
    }
    public async ValueTask DisposeAsync() { await _admin.StopAsync(default); _admin.Dispose(); _phone.Dispose(); await _rig.DisposeAsync(); }

    private Task<JsonNode?> Ask(string verb, JsonObject body) => Pipe.AskAsync(_rig.Paths.Pipe("admin"), verb, body, TimeSpan.FromSeconds(10), "absent", default);
    private async Task<JsonNode> Plan(string tool = "service", string args = """{"name":"Spooler","do":"restart"}""") => (await Ask("plan", new JsonObject { ["tool"] = tool, ["args"] = JsonNode.Parse(args) }))!;
    private string Sign(JsonNode plan, SoftPhone.Cheat? cheat = null) => _phone.Sign(plan["sign"]!, Rig.Origin, cheat);
    private Task<JsonNode?> Carry(JsonNode plan, string? proof) => Ask("carry-out", new JsonObject { ["plan"] = plan["plan"]!.GetValue<string>(), ["proof"] = proof is null ? null : JsonNode.Parse(proof) });
    private static async Task<string> No(Func<Task> work) => (await Assert.ThrowsAsync<PipeException>(work)).Message;
    private int Done => _runner.Ran.Count;

    [Fact]
    public async Task Without_the_step_at_the_PC_nothing_is_possible()
    {
        Assert.Contains("Allow admin", await No(() => Plan()), StringComparison.Ordinal);
        Assert.Equal(0, AtThePc.AllowAdmin(_rig.Paths));
        await Plan();
        AtThePc.ForgetPhone(_rig.Paths);
        Assert.Contains("Allow admin", await No(() => Plan()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_right_signature_carries_out_exactly_what_was_shown_and_only_once()
    {
        AtThePc.AllowAdmin(_rig.Paths);
        var plan = await Plan();
        Assert.Equal("Restart the Windows service Spooler. It is running now", plan["lines"]![0]!.GetValue<string>());
        // The phone works out the same challenge from the words it shows.
        Assert.Equal(SoftPhone.To64(AdminService.ChallengeOf(plan["plan"]!.GetValue<string>(), [.. plan["lines"]!.AsArray().Select(l => l!.GetValue<string>())])), plan["sign"]!["challenge"]!.GetValue<string>());
        var proof = Sign(plan);
        Assert.StartsWith("Done. The service Spooler is Running", (await Carry(plan, proof))!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        var (script, arguments) = Assert.Single(_runner.Ran);
        Assert.Contains("Restart-Service", script, StringComparison.Ordinal);
        Assert.Equal(["-Name", "Spooler"], arguments);
        // Replay: the same again, and the old signature on a new plan.
        await No(() => Carry(plan, proof));
        await No(async () => await Carry(await Plan(), proof));
        Assert.Equal(1, Done);
        Assert.Equal(["signed", "done", "refused"], ChainedLog.Look(_rig.Paths.AdminLog, 10, null).Entries.Select(e => e.Event));
    }

    [Fact]
    public async Task One_letter_changed_after_the_approval_is_noticed()
    {
        AtThePc.AllowAdmin(_rig.Paths);
        var harmless = await Plan("admin_command", """{"about":"shows the time","script":"Get-Date"}""");
        var proof = Sign(harmless);
        // The gateway shows one thing and asks for another.
        var other = await Plan("admin_command", """{"about":"shows the time","script":"Get-Date "}""".Replace("Get-Date ", "Get-Date -Year 2027", StringComparison.Ordinal));
        await No(() => Carry(other, proof));
        await No(() => Carry(harmless, proof));   // the newer plan took its place
        Assert.Equal(0, Done);
    }

    [Fact]
    public async Task Too_late_is_too_late()
    {
        AtThePc.AllowAdmin(_rig.Paths);
        var plan = await Plan();
        var proof = Sign(plan);
        _rig.Time.Advance(AdminService.Life + TimeSpan.FromSeconds(1));
        Assert.Contains("two minutes are over", await No(() => Carry(plan, proof)), StringComparison.Ordinal);
        Assert.Equal(0, Done);
    }

    public static TheoryData<string> Cheats => ["no proof", "empty", "other key", "broken", "no face", "no touch", "other page", "other challenge", "setup signature", "other passkey", "cross origin", "other owner"];

    [Theory]
    [MemberData(nameof(Cheats))]
    public async Task Every_forged_signature_is_refused(string how)
    {
        AtThePc.AllowAdmin(_rig.Paths);
        using var other = new SoftPhone();
        var plan = await Plan();
        var proof = how switch
        {
            "no proof" => null, "empty" => "{}",
            "other key" => Sign(plan, new() { OtherKey = other.Key }), "broken" => Sign(plan, new() { BrokenSignature = true }), "no face" => Sign(plan, new() { NoFace = true }), "no touch" => Sign(plan, new() { NoTouch = true }),
            "other page" => Sign(plan, new() { Origin = "https://evil.example" }), "other challenge" => Sign(plan, new() { Challenge = new byte[32] }), "setup signature" => Sign(plan, new() { Type = "webauthn.create" }),
            "other passkey" => Sign(plan, new() { OtherId = other.Id }), "cross origin" => Sign(plan, new() { RpId = "evil.example" }), _ => Sign(plan, new() { OtherHandle = [1, 2, 3] }),
        };
        await No(() => Carry(plan, proof));
        // One try only: the right signature afterwards comes too late.
        await No(() => Carry(plan, Sign(plan)));
        Assert.Equal(0, Done);
    }

    [Fact]
    public async Task A_hacked_gateway_cannot_put_in_its_own_phone()
    {
        AtThePc.AllowAdmin(_rig.Paths);
        // It can write its own record of the phone, so it writes one with a key it holds.
        using var forged = new SoftPhone();
        var record = JsonNode.Parse(await File.ReadAllTextAsync(_rig.Paths.Phone))!;
        var setup = JsonNode.Parse(forged.Make(JsonNode.Parse("""{"user":{"id":"AAAA"},"challenge":"AAAA","rp":{"id":"x"}}""")!, Rig.Origin))!;
        record["credentialId"] = Convert.ToBase64String(forged.Id);
        await File.WriteAllTextAsync(_rig.Paths.Phone, record.ToJsonString());
        var plan = await Plan();
        await No(() => Carry(plan, forged.Sign(plan["sign"]!, Rig.Origin)));
        Assert.NotNull(setup);
        Assert.Equal(0, Done);
    }

    [Fact]
    public async Task Services_that_must_go_on_are_left_alone()
    {
        AtThePc.AllowAdmin(_rig.Paths);
        foreach (var name in new[] { "postgresql-x64-16", "WinDefend", "MpsSvc", "PcRemoteGateway", "Tailscale", "ollama", "night-worker", "nothing", "Spooler; Remove-Item C:\\", "Spooler\nx" })
            await No(() => Plan("service", new JsonObject { ["name"] = name, ["do"] = "stop" }.ToJsonString()));
        foreach (var id in new[] { "7zip.7zip; calc", "--source evil", "a b", "" }) await No(() => Plan("install_program", new JsonObject { ["id"] = id }.ToJsonString()));
        await No(() => Plan("read_file", """{"file":"x"}"""));
        await No(() => Plan("write_file", """{"file":"x","text":"y"}"""));
        Assert.Equal(0, Done);
    }

    private static JsonObject Parts(string script, string[]? commands = null, string[]? calls = null, string[]? strings = null) => new()
    {
        ["mistakes"] = new JsonArray(), ["using"] = 0,
        ["commands"] = new JsonArray([.. (commands ?? [script.Split(' ')[0]]).Select(c => (JsonNode)new JsonObject { ["name"] = c.Length == 0 ? null : c, ["text"] = script })]),
        ["calls"] = new JsonArray([.. (calls ?? []).Select(c => (JsonNode)c)]), ["strings"] = new JsonArray([.. (strings ?? []).Select(c => (JsonNode)c)]),
    };

    [Theory]
    [InlineData("Invoke-Expression 'x'")] [InlineData("iex x")] [InlineData("Set-MpPreference -DisableRealtimeMonitoring 1")] [InlineData("Set-NetFirewallProfile -Enabled False")] [InlineData("netsh advfirewall set allprofiles state off")] [InlineData("New-NetFirewallRule -DisplayName x")]
    [InlineData("wevtutil cl Security")] [InlineData("Clear-EventLog System")] [InlineData("New-LocalUser x")] [InlineData("net user x y /add")] [InlineData(@"C:\Windows\System32\net.exe user")] [InlineData("Add-LocalGroupMember Administrators x")] [InlineData("powershell -enc aGk=")]
    [InlineData("cmd /c del x")] [InlineData("Invoke-WebRequest https://x")] [InlineData("curl.exe https://x")] [InlineData("certutil -urlcache x")] [InlineData("Format-Volume -DriveLetter D")] [InlineData("diskpart /s x")] [InlineData("vssadmin delete shadows")] [InlineData("bcdedit /set x")]
    [InlineData("Disable-BitLocker C:")] [InlineData("reg save HKLM\\SAM x")] [InlineData("Stop-Process -Name node")] [InlineData("Stop-Service ollama")] [InlineData("Remove-Item C:\\Users\\O_Q\\Desktop\\owner-briefs -Recurse")] [InlineData("Remove-Item 'C:\\ProgramData\\PcRemote'")] [InlineData("sc.exe config WinDefend start= disabled")]
    [InlineData("Set-ItemProperty HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System EnableLUA 0")] [InlineData("C:\\x\\run.ps1")] [InlineData("Set-Alias x iex")] [InlineData("Add-Type x")] [InlineData("schtasks /create /tr 'iex x'")]
    public void Never_done_not_even_signed(string script) => Assert.NotNull(AdminRules.WhyNot(script, Parts(script)));

    [Theory]
    [InlineData("Get-Service")] [InlineData("Get-ScheduledTask")] [InlineData("Restart-Service Spooler")] [InlineData("Disable-ScheduledTask -TaskName 'Backup old'")] [InlineData("Get-WinEvent -LogName System -MaxEvents 5")] [InlineData("powercfg /change monitor-timeout-ac 10")] [InlineData("Remove-Printer -Name 'Old printer'")]
    public void Ordinary_work_is_possible(string script) => Assert.Null(AdminRules.WhyNot(script, Parts(script)));

    [Fact]
    public void What_cannot_be_read_plainly_is_refused()
    {
        Assert.Contains("cannot be read", AdminRules.WhyNot("& $x", Parts("& $x", [""])), StringComparison.Ordinal);
        Assert.Contains(".NET", AdminRules.WhyNot("[IO.File]::Delete('x')", Parts("Get-Date", calls: ["[IO.File]::Delete('x')"])), StringComparison.Ordinal);
        Assert.Contains("hides", AdminRules.WhyNot("Get-Date `\n", Parts("Get-Date")), StringComparison.Ordinal);
        Assert.Contains("hides", AdminRules.WhyNot("Get-Date # \u202Eevil", Parts("Get-Date")), StringComparison.Ordinal);
        Assert.Contains("hides", AdminRules.WhyNot("Get-\u200BDate", Parts("Get-Date")), StringComparison.Ordinal);
        Assert.Contains("PcRemote", AdminRules.WhyNot("Get-Date", Parts("Get-Date", strings: ["C:\\ProgramData\\PcRemote\\private"])), StringComparison.Ordinal);
        Assert.NotNull(AdminRules.WhyNot("", Parts("", [])));
        Assert.NotNull(AdminRules.WhyNot(new string('x', 9000), Parts("Get-Date")));
        var broken = Parts("Get-Date"); broken["mistakes"] = new JsonArray("Line 1: x");
        Assert.Contains("mistakes", AdminRules.WhyNot("Get-Date", broken), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Get-Date", null)] [InlineData("& ('Get-' + 'Date')", "cannot be read")] [InlineData("$c = 'iex'; & $c '1'", "cannot be read")] [InlineData("Get-Date; if (1) { while (0) { iex '1' } }", "iex")] [InlineData("[Diagnostics.Process]::Start('calc')", ".NET")] [InlineData("Get-Date | % { $_.ToString() }", ".NET")]
    [InlineData("function Get-Date { net user }; Get-Date", "net is never")] [InlineData("Get-Date (", "mistakes")] [InlineData("Write-Output \"$(iex 1)\"", "iex")] [InlineData(". C:\\x.ps1", "never")] [InlineData("using namespace System.IO\nGet-Date", "using")]
    public async Task The_parser_of_PowerShell_finds_what_is_hidden(string script, string? reason)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows PowerShell.");
        if (!OperatingSystem.IsWindows()) return;
        var paths = AppPaths.Under(Path.Combine(_rig.Root, "real"));
        var runner = new AdminRunner(paths);
        var file = Path.Combine(_rig.Root, "s.txt");
        await File.WriteAllTextAsync(file, script, new System.Text.UTF8Encoding(true));
        var r = await runner.PowerShellAsync(AdminRules.Reader, ["-File", file], TimeSpan.FromSeconds(60));
        var why = AdminRules.WhyNot(script, (JsonObject)JsonNode.Parse(r.Out)!);
        if (reason is null) Assert.Null(why); else Assert.Contains(reason, why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_program_that_goes_on_running_does_not_hold_up_the_next_command()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows PowerShell.");
        if (!OperatingSystem.IsWindows()) return;
        var runner = new AdminRunner(AppPaths.Under(Path.Combine(_rig.Root, "real")));
        var w = System.Diagnostics.Stopwatch.StartNew();
        // "start /b" gives the program our own output line, and ping then keeps it for a minute and a half.
        var r = await runner.PowerShellAsync("Write-Output 'before'; & \"$env:SystemRoot\\System32\\cmd.exe\" /c 'start /b ping -n 90 127.0.0.1'; Write-Output 'after'", [], TimeSpan.FromMinutes(2));
        Assert.Equal(0, r.Code);
        Assert.InRange(w.Elapsed.TotalSeconds, 0, 40);
        Assert.Contains("before", r.Out, StringComparison.Ordinal);
        Assert.Equal("next", (await runner.PowerShellAsync("Write-Output 'next'", [], TimeSpan.FromMinutes(1))).Out.Trim());
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("ping")) { p.Kill(); p.Dispose(); }
    }

    [Fact]
    public async Task A_command_that_never_ends_is_ended()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows PowerShell.");
        if (!OperatingSystem.IsWindows()) return;
        var r = await new AdminRunner(AppPaths.Under(Path.Combine(_rig.Root, "real"))).PowerShellAsync("Write-Output 'begun'; Start-Sleep -Seconds 600", [], TimeSpan.FromSeconds(8));
        Assert.Null(r.Code);
        Assert.Contains("begun", r.Out, StringComparison.Ordinal);
    }
}
