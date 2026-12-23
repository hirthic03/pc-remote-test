using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Fido2NetLib;
using Fido2NetLib.Objects;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>The phone that may sign administrator commands. A copy of its own, set at the PC, because the gateway could change the other one.</summary>
public sealed record AdminPin([property: JsonPropertyName("phone")] Phone Phone, [property: JsonPropertyName("host")] string Host, [property: JsonPropertyName("since")] DateTimeOffset Since);

public interface IAdminRunner
{
    Task<Ran> PowerShellAsync(string script, string[] arguments, TimeSpan limit);
    /// <summary>State of a service, or null when there is none of that name.</summary>
    string? Service(string name);
}

/// <summary>
/// The only part with administrator rights. It does one thing at a time, and only with a passkey signature over exactly the words that were shown.
/// It trusts nobody: it makes the words itself, checks the signature itself with its own copy of the phone's key, has its own list of what is never done, and its own log.
/// </summary>
public sealed partial class AdminService(AppPaths paths, TimeProvider time, ILogger<AdminService> logger, IAdminRunner runner) : BackgroundService
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(2);
    public IReadOnlyList<string> MayConnect { get; init; } = [ServiceSid.Of(GatewayHost.ServiceName)];
    /// <summary>Shows the screen on the phone. Null: this Windows cannot do that.</summary>
    public ILiveLauncher? Live { get; init; }
    public static readonly TimeSpan LiveLongest = TimeSpan.FromHours(12);
    /// <summary>Sends the phone an alert that does not come from the gateway. It holds a code that the phone also works out from the words it shows.</summary>
    public Func<string, Task>? Alert { get; init; }

    private sealed record Pending(string Id, IReadOnlyList<string> Lines, byte[] Challenge, DateTimeOffset Until, Func<Task<string>> Do);
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _one = new(1, 1);
    private Pending? _pending;
    private ChainedLog _log = null!;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log = new ChainedLog(paths.AdminLog, time);
        return Pipe.ServeAsync(paths.Pipe("admin"), MayConnect, AnswerAsync, logger, stoppingToken);
    }

    /// <summary>What the phone signs. The page on the phone works it out again from the words it shows.</summary>
    public static byte[] ChallengeOf(string id, IReadOnlyList<string> lines) => SHA256.HashData(Encoding.UTF8.GetBytes($"PC Remote administrator command, version 1\n{id}\n{string.Join('\n', lines)}"));

    /// <summary>Four digits to compare with the alert, which comes from here and not from the gateway.</summary>
    public static string CodeOf(byte[] challenge) => (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(challenge) % 10000).ToString("D4", CultureInfo.InvariantCulture);

    private AdminPin Pin()
    {
        try { if (AtomicFile.ReadOrNull(paths.AdminPin) is { } b && JsonSerializer.Deserialize(b, GatewayJson.Default.AdminPin) is { } p) return p; }
        catch (JsonException e) { logger.LogError(e, "The record of the phone that may sign is damaged."); }
        throw new RefusedException("Administrator commands are off. To allow them for this phone, run \"Allow admin\" once at the PC.");
    }

    private async Task<JsonNode?> AnswerAsync(string verb, JsonObject body, CancellationToken stop)
    {
        try
        {
            return verb switch
            {
                "plan" => await PrepareAsync(ToolBook.Check(body["tool"]?.GetValue<string>(), body["args"] as JsonObject)),
                "carry-out" => await CarryOutAsync(body["plan"]?.GetValue<string>() ?? "", body["proof"] as JsonObject),
                "phone-plan" => PreparePhone(body["phone"]),
                "phone-move" => await MovePhoneAsync(body["plan"]?.GetValue<string>() ?? "", body["proof"] as JsonObject),
                "live-plan" => PrepareLive(),
                "live-start" => await StartLiveAsync(body["plan"]?.GetValue<string>() ?? "", body["proof"] as JsonObject),
                "live-stop" => StopLive(),
                "live-attention" => await AttentionAsync(),
                "live-state" => LiveState(),
                _ => throw new RefusedException("The administrator helper does not know that."),
            };
        }
        catch (RefusedException e) { throw new PipeException(e.Message); }
    }

    private async Task<JsonObject> PrepareAsync(ToolCall call)
    {
        if (call.Tool is not { Where: "admin", Level: 3 }) throw new RefusedException("That is not done here.");
        var pin = Pin();
        var (lines, deed) = call.Tool.Name switch
        {
            "service" => Service(call.Text("name")!.Trim(), call.Text("do")!),
            "restart_pc" => Restart(call.Text("do")!),
            "install_program" => Install(call.Text("id")!.Trim()),
            "admin_command" => await CommandAsync(call.Text("about")!, call.Text("script")!.ReplaceLineEndings("\n").Trim()),
            _ => throw new RefusedException("The administrator helper cannot do that."),
        };
        var (asked, challenge) = Wait(pin, lines, deed);
        if (Alert is { } alert) _ = Task.Run(async () => { try { await alert($"Code {CodeOf(challenge)}. An administrator command waits for your face or finger."); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { logger.LogWarning(e, "The code could not be sent."); } });
        return asked;
    }

    private (JsonObject Asked, byte[] Challenge) Wait(AdminPin pin, IReadOnlyList<string> lines, Func<Task<string>> deed)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var challenge = ChallengeOf(id, lines);
        // A new one takes the place of the last one, so there is never more than one thing that a signature could mean.
        lock (_gate) _pending = new Pending(id, lines, challenge, time.GetUtcNow() + Life, deed);
        return (new JsonObject
        {
            ["plan"] = id, ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)l)]),
            ["sign"] = new JsonObject { ["challenge"] = System.Buffers.Text.Base64Url.EncodeToString(challenge), ["rpId"] = pin.Host, ["credential"] = System.Buffers.Text.Base64Url.EncodeToString(pin.Phone.CredentialId), ["seconds"] = (int)Life.TotalSeconds },
        }, challenge);
    }

    private const string LiveWords = "Open this PC for this phone: its live screen, mouse, keyboard and all files";

    /// <summary>The live screen reaches everything on the PC, so it needs the same signature as an administrator command.</summary>
    private JsonObject PrepareLive()
    {
        if (Live is null) throw new RefusedException("The live screen only works on Windows.");
        return Wait(Pin(), [LiveWords, "Also windows that ask for administrator rights, the sign-in screen, and files that are protected", $"Until you stop it, and at the latest after {LiveLongest.TotalHours:F0} hours"], () => Live.StartAsync(time.GetUtcNow() + LiveLongest)).Asked;
    }

    /// <summary>A new phone takes the place of this one. The words hold the fingerprint of its key, so what is signed cannot be used for another phone.</summary>
    private JsonObject PreparePhone(JsonNode? said)
    {
        Phone? phone;
        try { phone = said.Deserialize(GatewayJson.Default.Phone); } catch (JsonException) { phone = null; }
        if (phone is null || phone.PublicKey.Length == 0 || phone.CredentialId.Length == 0) throw new RefusedException("That is not the record of a phone.");
        var pin = Pin();
        return Wait(pin, MoveTicket.Words(phone), () =>
        {
            AtomicFile.Write(paths.AdminPin, JsonSerializer.SerializeToUtf8Bytes(new AdminPin(phone, phone.Host ?? pin.Host, time.GetUtcNow()), GatewayJson.Default.AdminPin));
            return Task.FromResult("Done.");
        }).Asked;
    }

    private async Task<JsonObject> MovePhoneAsync(string id, JsonObject? proof)
    {
        var p = await SignedPendingAsync(id, proof);
        if (!p.Lines[0].StartsWith("Move this PC to the new phone", StringComparison.Ordinal)) throw new RefusedException("That signature was meant for something else. Nothing was done.");
        _log.Write("signed", string.Join(" / ", p.Lines));
        await p.Do();
        if (Live is { Running: true }) Live.Stop();
        return [];
    }

    private async Task<JsonObject> StartLiveAsync(string id, JsonObject? proof)
    {
        var p = await SignedPendingAsync(id, proof);
        if (p.Lines[0] != LiveWords) throw new RefusedException("That signature was meant for something else. Nothing was done.");
        _log.Write("signed", LiveWords);
        var pipe = await p.Do();
        _log.Write("live", "the PC is open for the phone");
        return new JsonObject { ["pipe"] = pipe };
    }

    private JsonObject StopLive()
    {
        if (Live is { Running: true }) { Live.Stop(); _log.Write("live", "the PC was closed for the phone"); }
        return LiveState();
    }

    private async Task<JsonObject> AttentionAsync()
    {
        // Only while the owner has the screen open.
        if (Live is not { Running: true }) throw new RefusedException("The live screen is not open.");
        await Task.Run(Live.Attention);
        return LiveState();
    }

    private JsonObject LiveState()
    {
        string? why = Live is null ? "The live screen only works on Windows." : null;
        try { if (why is null) Pin(); } catch (RefusedException) { why = "Run \"Allow admin\" once at the PC. Then this phone may show the screen and use mouse and keyboard."; }
        return new JsonObject { ["open"] = Live?.Running == true, ["why"] = why ?? Live?.Why };
    }

    /// <summary>What the signature is for, once it is proved to be right. There is one try.</summary>
    private async Task<Pending> SignedPendingAsync(string id, JsonObject? proof)
    {
        Pending p;
        lock (_gate)
        {
            // Whatever comes, right or wrong, uses it up: there is one try.
            var waiting = _pending;
            _pending = null;
            if (waiting is null || waiting.Id != id) throw new RefusedException("That command does not wait here any more. Ask again.");
            p = waiting;
        }
        var what = string.Join(" / ", p.Lines).ReplaceLineEndings(" ");
        if (p.Until < time.GetUtcNow()) { _log.Write("refused", $"too late: {Cut(what)}"); throw new RefusedException("The two minutes are over. Nothing was done. Ask again."); }
        var pin = Pin();
        if (await SignedAsync(pin, p.Challenge, proof) is not { } count) { _log.Write("refused", $"wrong signature: {Cut(what)}"); throw new RefusedException("The signature is not right for this command. Nothing was done."); }
        if (count != pin.Phone.SignCount) AtomicFile.Write(paths.AdminPin, JsonSerializer.SerializeToUtf8Bytes(pin with { Phone = pin.Phone with { SignCount = count } }, GatewayJson.Default.AdminPin));
        return p;
    }

    private async Task<JsonObject> CarryOutAsync(string id, JsonObject? proof)
    {
        var p = await SignedPendingAsync(id, proof);
        if (p.Lines[0] == LiveWords || p.Lines[0].StartsWith("Move this PC to the new phone", StringComparison.Ordinal)) throw new RefusedException("That signature was meant for something else. Nothing was done.");
        if (!await _one.WaitAsync(0)) throw new RefusedException("Another administrator command is still running.");
        try
        {
            // No log, no action.
            _log.Write("signed", Cut(string.Join(" / ", p.Lines).ReplaceLineEndings(" ")));
            var said = await p.Do();
            _log.Write("done", Cut(said.ReplaceLineEndings(" ")));
            return new JsonObject { ["text"] = said, ["brief"] = said.StartsWith("Done", StringComparison.Ordinal) ? "done" : "it did not go well" };
        }
        finally { _one.Release(); }
    }

    private static string Cut(string s) => s.Length <= 900 ? s : s[..900] + "…";

    /// <summary>Returns the new counter of the passkey, or null when anything is wrong.</summary>
    internal static async Task<uint?> SignedAsync(AdminPin pin, byte[] challenge, JsonObject? proof)
    {
        if (proof is null) return null;
        try
        {
            var fido = new Fido2(new Fido2Configuration { RPID = pin.Host, RPName = "PC Remote", Origins = new HashSet<string> { $"https://{pin.Host}" }, ChallengeSize = 32 }, metadataService: null!);
            var options = fido.GetAssertionOptions(new GetAssertionOptionsParams { AllowedCredentials = [new PublicKeyCredentialDescriptor(pin.Phone.CredentialId)], UserVerification = UserVerificationRequirement.Required });
            options.Challenge = challenge;
            var reply = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(proof.ToJsonString());
            if (reply?.RawId is null || !reply.RawId.AsSpan().SequenceEqual(pin.Phone.CredentialId)) return null;
            var r = await fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = reply, OriginalOptions = options, StoredPublicKey = pin.Phone.PublicKey, StoredSignatureCounter = pin.Phone.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (p, _) => Task.FromResult(p.UserHandle.AsSpan().SequenceEqual(pin.Phone.UserHandle) && p.CredentialId.AsSpan().SequenceEqual(pin.Phone.CredentialId)),
            });
            return r.SignCount;
        }
        catch (Exception e) when (Passkeys.IsBadReply(e)) { return null; }
    }

    private string? Worker() => NightGuard.Interrupted(paths, time.GetUtcNow());

    private (IReadOnlyList<string>, Func<Task<string>>) Restart(string how)
    {
        var lines = new List<string> { how switch { "restart" => "Restart the PC, one minute after your yes", "shutdown" => "Shut the PC down, one minute after your yes. You cannot switch it on again from your phone", _ => "Call off a restart or shutdown that is waiting" } };
        if (how != "cancel")
        {
            lines.Add("Programs that are open are asked to close. What is not saved may be lost.");
            if (Worker() is { } busy) lines.Add(busy);
            if (how == "restart") lines.Add("After the restart you can look at the PC from your phone. Files, windows and the AI's hands work again when you have signed in to Windows at the PC.");
        }
        return (lines, async () =>
        {
            var r = await runner.PowerShellAsync($"& \"$env:SystemRoot\\System32\\shutdown.exe\" {how switch { "restart" => "/r /t 60", "shutdown" => "/s /t 60", _ => "/a" }}; exit $LASTEXITCODE", [], TimeSpan.FromSeconds(30));
            return r.Code == 0 ? how switch { "restart" => "Done. The PC restarts in one minute. It can still be called off.", "shutdown" => "Done. The PC shuts down in one minute. It can still be called off.", _ => "Done. It was called off." } : $"Windows did not take it. {r.Out.Trim()} {r.Err.Trim()}";
        });
    }

    [GeneratedRegex(@"^[\w .$@()-]{1,100}$")] private static partial Regex ServiceName();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_-]{1,120}$")] private static partial Regex PackageId();

    private (IReadOnlyList<string>, Func<Task<string>>) Service(string name, string what)
    {
        if (!ServiceName().IsMatch(name)) throw new RefusedException("That is not the name of a service.");
        if (AdminRules.WhyNotNamed(name) is { } why) throw new RefusedException(why);
        if (runner.Service(name) is not { } state) throw new RefusedException($"There is no service called \"{name}\". Use list_services to find its name, the one in brackets.");
        if (name.StartsWith("Tailscale", StringComparison.OrdinalIgnoreCase)) throw new RefusedException("Without Tailscale this phone could not reach the PC any more, so its service is not touched from here.");
        var command = what switch { "start" => "Start-Service", "stop" => "Stop-Service", _ => "Restart-Service" };
        return ([$"{char.ToUpperInvariant(what[0])}{what[1..]} the Windows service {name}. It is {state} now"], async () =>
        {
            // The name goes along as a value and never as part of the command. Services that depend on it are not dragged along without a word: Windows then refuses.
            var r = await runner.PowerShellAsync($"param($Name) {command} -Name $Name -ErrorAction Stop; (Get-Service -Name $Name).Status", ["-Name", name], TimeSpan.FromMinutes(2));
            return r.Code == 0 && r.Err.Trim().Length == 0 ? $"Done. The service {name} is {r.Out.Trim()} now." : $"It did not work. {First(r)}";
        });
    }

    private static string First(Ran r) => (r.Err.Trim().Length > 0 ? r.Err : r.Out).Trim() is { Length: > 1500 } s ? s[..1500] + "…" : (r.Err.Trim().Length > 0 ? r.Err : r.Out).Trim();

    private (IReadOnlyList<string>, Func<Task<string>>) Install(string id)
    {
        if (!PackageId().IsMatch(id)) throw new RefusedException("Give the exact id from the Windows package list, for example 7zip.7zip.");
        if (AdminRules.WhyNotNamed(id) is { } why) throw new RefusedException(why);
        return ([$"Install or update the program with the id {id}, for all users of this PC", "It comes from Microsoft's public package list (winget), and its licence is accepted for you."], async () =>
        {
            var r = await runner.PowerShellAsync("""
                param($Id)
                $exe = Get-ChildItem "$env:ProgramFiles\WindowsApps\Microsoft.DesktopAppInstaller_*_x64__8wekyb3d8bbwe\winget.exe" -ErrorAction SilentlyContinue | Sort-Object { [version]($_.Directory.Name -split '_')[1] } | Select-Object -Last 1
                if (-not $exe) { Write-Error 'Windows has no winget here.'; exit 2 }
                & $exe.FullName install --id $Id --exact --source winget --scope machine --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
                exit $LASTEXITCODE
                """, ["-Id", id], TimeSpan.FromMinutes(20));
            var said = string.Join('\n', r.Out.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 3 && !l.Contains('█', StringComparison.Ordinal) && !l.Contains('▒', StringComparison.Ordinal)).TakeLast(6));
            return r.Code == 0 ? $"Done. {id} is installed.\n{said}" : $"It did not work (code {r.Code?.ToString(CultureInfo.InvariantCulture) ?? "none, it took too long"}).\n{said}\n{r.Err.Trim()}".Trim();
        });
    }

    private async Task<(IReadOnlyList<string>, Func<Task<string>>)> CommandAsync(string about, string script)
    {
        var file = Path.Combine(paths.AdminWork, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + ".txt");
        Directory.CreateDirectory(paths.AdminWork);
        JsonObject parts;
        try
        {
            await File.WriteAllTextAsync(file, script, new UTF8Encoding(true));
            var r = await runner.PowerShellAsync(AdminRules.Reader, ["-File", file], TimeSpan.FromSeconds(60));
            parts = r.Code == 0 && JsonNode.Parse(r.Out) is JsonObject o ? o : throw new RefusedException("The script could not be checked, so it is not run.");
        }
        catch (JsonException) { throw new RefusedException("The script could not be checked, so it is not run."); }
        finally { File.Delete(file); }
        if (AdminRules.WhyNot(script, parts) is { } why) throw new RefusedException(why);
        var lines = new List<string> { $"Run with administrator rights: {about.ReplaceLineEndings(" ").Trim()}", $"The script, word for word:\n{script}" };
        if (Regex.IsMatch(script, @"\b(Restart|Stop)-Computer\b|\bshutdown\b", RegexOptions.IgnoreCase) && Worker() is { } busy) lines.Add(busy);
        return (lines, async () =>
        {
            var r = await runner.PowerShellAsync($"$ErrorActionPreference = 'Stop'\n{script}\n", [], TimeSpan.FromMinutes(10));
            return r.Code == 0 && r.Err.Trim().Length == 0 ? $"Done.{(r.Out.Trim().Length > 0 ? $" It wrote:\n{Short(r.Out)}" : " It wrote nothing.")}"
                : $"{(r.Code is null ? "It was stopped after ten minutes." : $"It ended with an error (code {r.Code}).")}{(r.Out.Trim().Length > 0 ? $"\nIt wrote:\n{Short(r.Out)}" : "")}\nThe error:\n{First(r)}";
        });
    }

    private static string Short(string s) => s.Trim() is { Length: > 5000 } t ? t[..5000] + "\n… (cut)" : s.Trim();
}

/// <summary>Runs PowerShell with the rights of this service.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class AdminRunner(AppPaths paths) : IAdminRunner
{
    public string? Service(string name)
    {
        var all = System.ServiceProcess.ServiceController.GetServices();
        try { return all.FirstOrDefault(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Status switch { null => null, System.ServiceProcess.ServiceControllerStatus.Running => "running", var other => other.ToString()!.ToLowerInvariant() }; }
        finally { foreach (var s in all) s.Dispose(); }
    }

    public async Task<Ran> PowerShellAsync(string script, string[] arguments, TimeSpan limit)
    {
        // The folder belongs to administrators only, so nobody can change the file between writing and running.
        Directory.CreateDirectory(paths.AdminWork);
        var file = Path.Combine(paths.AdminWork, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + ".ps1");
        await File.WriteAllTextAsync(file, script, new UTF8Encoding(true));
        try
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var info = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"), ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file, .. arguments])
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = system,
                Environment = { ["PSModulePath"] = $"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)}\\WindowsPowerShell\\Modules;{system}\\WindowsPowerShell\\v1.0\\Modules" },
            };
            using var p = Process.Start(info) ?? throw new RefusedException("PowerShell did not start.");
            ChildGuard.Tie(p);
            p.StandardInput.Close();
            var (said, wrong) = (new StringBuilder(), new StringBuilder());
            var reading = Task.WhenAll(ReadAsync(p.StandardOutput, said), ReadAsync(p.StandardError, wrong));
            using var time = new CancellationTokenSource(limit);
            int? code;
            try { await p.WaitForExitAsync(time.Token); code = p.ExitCode; }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or AggregateException or System.ComponentModel.Win32Exception) { /* It just ended, or a part of it cannot be ended. */ }
                code = null;
            }
            // A program that the command has started can go on running and hold the other end of the output for as long as it lives. The next command must not wait for that.
            await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(3)));
            _ = reading.ContinueWith(static t => t.Exception, TaskScheduler.Default);
            return new Ran(code, Text(said), Text(wrong));
        }
        finally { File.Delete(file); }
    }

    private static string Text(StringBuilder s) { lock (s) return s.ToString(); }
    private static async Task ReadAsync(StreamReader r, StringBuilder s)
    {
        var buffer = new char[4096];
        for (int n; (n = await r.ReadAsync(buffer)) > 0;) lock (s) if (s.Length < 200_000) s.Append(buffer, 0, n);
    }
}
